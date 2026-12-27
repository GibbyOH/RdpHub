using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace RdpHub.BackgroundSessionTest;

/// <summary>Just enough of an RDP server (TLS, no NLA) for one local client: paints solid colours, logs input.</summary>
internal sealed class TinyRdpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _cert;
    private readonly object _write = new();
    private Stream? _tls;
    private ConcurrentQueue<string> Input { get; } = new();
    public ConcurrentQueue<string> Notes { get; } = new();
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public volatile bool IsActive;
    public int Width, Height;
    private const int User = 1007, Io = 1003;
    private uint _requested;

    public TinyRdpServer()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        _cert = X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
        _listener.Start();
        Task.Run(async () => { while (true) { var s = await _listener.AcceptTcpClientAsync(); _ = Task.Run(() => { try { Serve(s); } catch (Exception e) { IsActive = false; Notes.Enqueue("END " + e.GetType().Name + " " + e.Message); } }); } });
    }

    private void Serve(TcpClient tcp)
    {
        tcp.NoDelay = true;
        var net = tcp.GetStream();
        var cr = ReadPdu(net);
        _requested = 0;
        for (var i = 11; i + 8 <= cr.Length; i++) if (cr[i] == 1 && cr[i + 2] == 8 && cr[i + 3] == 0 && i + 8 == cr.Length || cr[i] == 1 && cr[i+1]==8 && cr[i+2]==8) { _requested = BitConverter.ToUInt32(cr, i + 4); break; }
        Notes.Enqueue($"CR protocols {_requested} {Convert.ToHexString(cr)}");
        var useTls = (_requested & 1) != 0;
        net.Write(new byte[] { 3, 0, 0, 19, 14, 0xD0, 0, 0, 0x12, 0x34, 0, 2, 0, 8, 0, (byte)(useTls ? 1 : 0), 0, 0, 0 });
        Stream tls = net;
        if (useTls) { var ssl = new SslStream(net); ssl.AuthenticateAsServer(_cert, false, SslProtocols.Tls12 | SslProtocols.Tls13, false); tls = ssl; }
        _tls = tls;
        var ci = ReadPdu(tls);
        var channels = 0;
        var d = Find(ci, "Duca"u8);
        var p = d + 4; p += (ci[p] & 0x80) != 0 ? 2 : 1;
        while (p + 4 <= ci.Length)
        {
            var type = BitConverter.ToUInt16(ci, p); var len = BitConverter.ToUInt16(ci, p + 2);
            if (type == 0xC001) { Width = BitConverter.ToUInt16(ci, p + 8); Height = BitConverter.ToUInt16(ci, p + 10); }
            if (type == 0xC003) channels = BitConverter.ToInt32(ci, p + 4);
            if (len < 4) break; p += len;
        }
        Notes.Enqueue($"MCS connect {Width}x{Height}, {channels} channels");
        SendX224(ConnectResponse(channels));
        while (true)
        {
            var pdu = ReadPdu(tls);
            if (pdu[0] != 3) { FastInput(pdu); continue; }
            var op = pdu[7] >> 2;
            if (op == 1) continue; // erect domain
            if (op == 10) { SendX224(new byte[] { 0x2E, 0, (User - 1001) >> 8, (User - 1001) & 255 }); continue; }
            if (op == 14) { SendX224(new byte[] { 0x3E, 0, pdu[8], pdu[9], pdu[10], pdu[11], pdu[10], pdu[11] }); continue; }
            if (op == 8) { Notes.Enqueue("MCS disconnect"); return; }
            if (op != 25) { Notes.Enqueue("MCS op " + op); continue; }
            var chan = pdu[10] << 8 | pdu[11];
            var o = 13; o += (pdu[o] & 0x80) != 0 ? 2 : 1;
            if (chan != Io) continue;
            var body = pdu[o..];
            if (BitConverter.ToUInt16(body, 0) == 0x40 || (body[0] & 0x40) != 0 && body[2] == 0 && BitConverter.ToUInt16(body, 0) != body.Length)
            {
                Notes.Enqueue("client info");
                SendIo(new byte[] { 0x80, 0, 0, 0, 0xFF, 3, 0x10, 0, 7, 0, 0, 0, 2, 0, 0, 0, 4, 0, 0, 0 });
                SendIo(DemandActive());
                continue;
            }
            var pduType = BitConverter.ToUInt16(body, 2) & 0xF;
            if (pduType == 3) { Notes.Enqueue("confirm active"); continue; }
            if (pduType != 7) { Notes.Enqueue("share type " + pduType); continue; }
            Data(body[14], body[18..]);
        }
    }

    private void Data(byte type2, byte[] b)
    {
        switch (type2)
        {
            case 31: SendData(31, new byte[] { 1, 0, 0xEA, 3 }); break;
            case 20:
                var action = BitConverter.ToUInt16(b, 0);
                if (action == 4) SendData(20, new byte[] { 4, 0, 0, 0, 0, 0, 0, 0 });
                else if (action == 1) SendData(20, new byte[] { 2, 0, User & 255, User >> 8, 0xEA, 3, 0, 0 });
                break;
            case 39:
                SendData(40, new byte[] { 0, 0, 0, 0, 3, 0, 4, 0 });
                var info = new byte[4 + 576]; info[0] = 2; SendData(38, info); // logon notification
                IsActive = true; Notes.Enqueue("ACTIVE"); break;
            case 35: Notes.Enqueue(b[0] == 0 ? "SUPPRESS output" : "ALLOW output"); break;
            case 33: Notes.Enqueue("refresh rect"); break;
            case 28: SlowInput(b); break;
            default: Notes.Enqueue("data pdu " + type2); break;
        }
    }

    private void SlowInput(byte[] b)
    {
        var n = BitConverter.ToUInt16(b, 0);
        for (var i = 0; i < n; i++)
        {
            var o = 4 + i * 12; var t = BitConverter.ToUInt16(b, o + 4); var f = BitConverter.ToUInt16(b, o + 6);
            if (t == 4) Key(BitConverter.ToUInt16(b, o + 8), (f & 0x8000) != 0, (f & 0x100) != 0);
            else if (t is 0x8001) Mouse(f, BitConverter.ToUInt16(b, o + 8), BitConverter.ToUInt16(b, o + 10));
            else Input.Enqueue("slow" + t);
        }
    }

    private void FastInput(byte[] b)
    {
        var n = (b[0] >> 2) & 15; var o = (b[1] & 0x80) != 0 ? 3 : 2;
        if (n == 0) n = b[o++];
        for (var i = 0; i < n && o < b.Length; i++)
        {
            var h = b[o++]; var flags = h & 31;
            switch (h >> 5)
            {
                case 0: Key(b[o++], (flags & 1) != 0, (flags & 2) != 0); break;
                case 1: Mouse(BitConverter.ToUInt16(b, o), BitConverter.ToUInt16(b, o + 2), BitConverter.ToUInt16(b, o + 4)); o += 6; break;
                case 2: Input.Enqueue("mousex"); o += 6; break;
                case 3: Input.Enqueue("sync"); break;
                case 4: Input.Enqueue("unicode" + BitConverter.ToUInt16(b, o)); o += 2; break;
                case 5: o += 6; break;
                case 6: o += 4; break;
            }
        }
    }
    private void Key(int sc, bool up, bool ext) => Input.Enqueue($"{(up ? "-" : "+")}{(ext ? "e" : "")}{sc:X2}");
    private void Mouse(int f, int x, int y) => Input.Enqueue(
        (f & 0x7000) != 0 ? $"{((f & 0x8000) != 0 ? "down" : "up")}{((f & 0x1000) != 0 ? 1 : (f & 0x2000) != 0 ? 2 : 3)} {x},{y}"
        : (f & 0x0200) != 0 ? $"wheel {f & 0x1FF:X}" : $"move {x},{y}");

    /// <summary>The input that arrived since the last call. Focus bookkeeping (a "sync", and releases of keys that weren't down) is left out.</summary>
    public string[] TakeInput()
    {
        var taken = new List<string>();
        var down = new HashSet<string>();
        while (Input.TryDequeue(out var item))
        {
            if (item == "sync" || item[0] == '-' && !down.Remove(item[1..])) continue;
            if (item[0] == '+') down.Add(item[1..]);
            taken.Add(item);
        }
        return taken.ToArray();
    }

    /// <summary>Paints the whole desktop in one colour (0xRRGGBB).</summary>
    public void Paint(int rgb)
    {
        const int tw = 64, th = 48;
        for (var y = 0; y < Height; y += th)
        for (var x = 0; x < Width; x += tw)
        {
            var u = new byte[4 + 18 + tw * th * 4]; var s = u.AsSpan();
            W(s, 0, 1); W(s, 2, 1); W(s, 4, x); W(s, 6, y); W(s, 8, Math.Min(x + tw, Width) - 1); W(s, 10, Math.Min(y + th, Height) - 1);
            W(s, 12, tw); W(s, 14, th); W(s, 16, 32); W(s, 18, 0); W(s, 20, tw * th * 4);
            for (var i = 22; i < u.Length; i += 4) BinaryPrimitives.WriteInt32LittleEndian(s[i..], rgb);
            var total = 3 + 3 + u.Length; var f = new byte[total];
            f[0] = 0; f[1] = (byte)(0x80 | total >> 8); f[2] = (byte)total; f[3] = 1; W(f, 4, u.Length); u.CopyTo(f, 6);
            Send(f);
        }
    }

    private byte[] DemandActive()
    {
        var caps = new List<byte[]>();
        byte[] Cap(int type, int len, params (int At, int V)[] v) { var c = new byte[len]; W(c, 0, type); W(c, 2, len); foreach (var (a, x) in v) W(c, a, x); caps.Add(c); return c; }
        var g = Cap(1, 24, (4, 1), (6, 3), (8, 0x200), (14, 0x001 | 0x004 | 0x400)); g[22] = 1; g[23] = 1;
        var bm = Cap(2, 28, (4, 32), (6, 1), (8, 1), (10, 1), (12, Width), (14, Height), (18, 1), (20, 1), (24, 1));
        var or = Cap(3, 88, (20, 1), (22, 20), (26, 1), (30, 0x0002 | 0x0008 | 0x20));
        Cap(8, 10, (4, 1), (6, 25), (8, 25));
        Cap(13, 88, (4, 1 | 4 | 0x10 | 0x20));
        Cap(9, 8, (4, 0x3EA)); Cap(20, 8); Cap(14, 8, (4, 1));
        var all = caps.SelectMany(c => c).ToArray();
        var b = new byte[6 + 4 + 2 + 2 + 4 + 4 + all.Length + 4]; var s = b.AsSpan();
        W(s, 0, b.Length); W(s, 2, 0x11); W(s, 4, 0x3EA); BinaryPrimitives.WriteUInt32LittleEndian(s[6..], 0x103EA);
        W(s, 10, 4); W(s, 12, all.Length + 4); "RDP\0"u8.CopyTo(s[14..]); W(s, 18, caps.Count); all.CopyTo(b, 22);
        return b;
    }

    private void SendData(int type2, byte[] payload)
    {
        var b = new byte[18 + payload.Length]; W(b, 0, b.Length); W(b, 2, 0x17); W(b, 4, 0x3EA);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(6), 0x103EA); b[11] = 1; W(b, 12, payload.Length + 4); b[14] = (byte)type2; payload.CopyTo(b, 18);
        SendIo(b);
    }
    private void SendIo(byte[] d)
    {
        var h = new List<byte> { 0x68, (User - 1001) >> 8, (User - 1001) & 255, Io >> 8, Io & 255, 0x70 };
        h.Add((byte)(0x80 | d.Length >> 8)); h.Add((byte)d.Length); h.AddRange(d); SendX224(h.ToArray());
    }
    private void SendX224(byte[] d) { var t = d.Length + 7; var b = new byte[t]; b[0] = 3; b[2] = (byte)(t >> 8); b[3] = (byte)t; b[4] = 2; b[5] = 0xF0; b[6] = 0x80; d.CopyTo(b, 7); Send(b); }
    private void Send(byte[] b) { lock (_write) { _tls!.Write(b); _tls.Flush(); } }

    private byte[] ConnectResponse(int channels)
    {
        var s = new List<byte>(); void U16(int v) { s.Add((byte)v); s.Add((byte)(v >> 8)); } void U32(uint v) { U16((int)(v & 0xFFFF)); U16((int)(v >> 16)); }
        U16(0x0C01); U16(12); U32(0x00080004); U32(_requested);
        U16(0x0C02); U16(12); U32(0); U32(0);
        U16(0x0C03); U16(8 + channels * 2 + (channels & 1) * 2); U16(Io); U16(channels); for (var i = 0; i < channels; i++) U16(1004 + 10 + i); if ((channels & 1) != 0) U16(0);
        var gcc = new List<byte> { 0, 5, 0, 0x14, 0x7C, 0, 1 };
        var inner = new List<byte> { 0x14, 0x76, 0x0A, 1, 1, 0, 1, 0xC0, 0 }; inner.AddRange("McDn"u8.ToArray());
        inner.Add((byte)(0x80 | s.Count >> 8)); inner.Add((byte)s.Count); inner.AddRange(s);
        gcc.Add(0x2A); gcc.AddRange(inner);
        var ber = new List<byte> { 0x0A, 1, 0, 2, 1, 0, 0x30, 0x1A, 2, 1, 34, 2, 1, 3, 2, 1, 0, 2, 1, 1, 2, 1, 0, 2, 1, 1, 2, 3, 0, 0xFF, 0xF8, 2, 1, 2, 4, 0x82, (byte)(gcc.Count >> 8), (byte)gcc.Count };
        ber.AddRange(gcc);
        var r = new List<byte> { 0x7F, 0x66, 0x82, (byte)(ber.Count >> 8), (byte)ber.Count }; r.AddRange(ber); return r.ToArray();
    }

    private static void W(Span<byte> s, int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(s[at..], (ushort)v);
    private static int Find(byte[] a, ReadOnlySpan<byte> x) => a.AsSpan().IndexOf(x);
    private static byte[] ReadPdu(Stream s)
    {
        var h = new byte[4]; s.ReadExactly(h, 0, 2); int len, have;
        if (h[0] == 3) { s.ReadExactly(h, 2, 2); len = h[2] << 8 | h[3]; have = 4; }
        else if ((h[1] & 0x80) != 0) { s.ReadExactly(h, 2, 1); len = (h[1] & 0x7F) << 8 | h[2]; have = 3; }
        else { len = h[1]; have = 2; }
        var b = new byte[len]; Array.Copy(h, b, have); s.ReadExactly(b, have, len - have); return b;
    }
    public void Dispose() { _listener.Stop(); _tls?.Dispose(); }
}
