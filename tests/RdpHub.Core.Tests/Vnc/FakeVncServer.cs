using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using RdpHub.Core.Vnc;

namespace RdpHub.Core.Tests.Vnc;

/// <summary>A one-connection VNC server on loopback that behaves like macOS Screen Sharing, for client tests.</summary>
internal sealed class FakeVncServer : IAsyncDisposable
{
    private static readonly byte[] Prime = Convert.FromHexString(
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
        "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE65381FFFFFFFFFFFFFFFF");

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private TcpClient? _client;

    public FakeVncServer()
    {
        _listener.Start();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public NetworkStream Stream => _client!.GetStream();

    public string Version { get; init; } = "RFB 003.889\n";

    public byte[] Offered { get; init; } = { 30, 33, 36, 35 };

    public string UserName { get; init; } = "josh";

    public string Password { get; init; } = "hunter2";

    public string? ClientVersion { get; private set; }

    public byte ChosenSecurity { get; private set; }

    /// <summary>Accepts the client, signs it in (or refuses with a reason) and sends a ServerInit of the given size.</summary>
    public async Task<bool> AcceptAsync(int width, int height, string name = "Josh's Mac mini")
    {
        _client = await _listener.AcceptTcpClientAsync();
        var s = Stream;
        await s.WriteAsync(Encoding.ASCII.GetBytes(Version));
        ClientVersion = Encoding.ASCII.GetString(await ReadAsync(12));
        await s.WriteAsync(new[] { (byte)Offered.Length }.Concat(Offered).ToArray());
        ChosenSecurity = (await ReadAsync(1))[0];
        var accepted = ChosenSecurity switch
        {
            30 => await ArdAsync(),
            2 => await VncPasswordAsync(),
            1 => true,
            _ => false,
        };
        if (!accepted)
        {
            await s.WriteAsync(U32(1).Concat(Text("Authentication failed")).ToArray());
            return false;
        }
        await s.WriteAsync(U32(0));
        await ReadAsync(1); // ClientInit
        var init = new byte[4 + PixelFormat.Size];
        BinaryPrimitives.WriteUInt16BigEndian(init, (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(init.AsSpan(2), (ushort)height);
        PixelFormat.Bgrx32.Write(init.AsSpan(4));
        await s.WriteAsync(init.Concat(Text(name)).ToArray());
        return true;
    }

    private async Task<bool> ArdAsync()
    {
        var p = new BigInteger(Prime, isUnsigned: true, isBigEndian: true);
        var secret = new BigInteger(RandomNumberGenerator.GetBytes(64), isUnsigned: true, isBigEndian: true);
        var header = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(header, 2);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), (ushort)Prime.Length);
        await Stream.WriteAsync(header.Concat(Prime).Concat(ArdAuth.ToFixed(BigInteger.ModPow(2, secret, p), Prime.Length)).ToArray());
        var encrypted = await ReadAsync(128);
        var clientKey = new BigInteger(await ReadAsync(Prime.Length), isUnsigned: true, isBigEndian: true);
        using var aes = Aes.Create();
        aes.Key = MD5.HashData(ArdAuth.ToFixed(BigInteger.ModPow(clientKey, secret, p), Prime.Length));
        var plain = aes.DecryptEcb(encrypted, PaddingMode.None);
        return Field(plain, 0) == UserName && Field(plain, 64) == Password;
    }

    private async Task<bool> VncPasswordAsync()
    {
        var challenge = RandomNumberGenerator.GetBytes(16);
        await Stream.WriteAsync(challenge);
        var response = await ReadAsync(16);
        return response.SequenceEqual(VncPasswordAuth.Respond(challenge, Password));
    }

    public async Task<byte[]> ReadAsync(int count)
    {
        var buffer = new byte[count];
        await Stream.ReadExactlyAsync(buffer);
        return buffer;
    }

    public static byte[] U16(int value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
        return bytes;
    }

    public static byte[] U32(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    public static byte[] Text(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return U32(bytes.Length).Concat(bytes).ToArray();
    }

    /// <summary>A rectangle header: x, y, width, height, encoding.</summary>
    public static byte[] Rect(int x, int y, int width, int height, int encoding) =>
        U16(x).Concat(U16(y)).Concat(U16(width)).Concat(U16(height)).Concat(U32(encoding)).ToArray();

    private static string Field(byte[] block, int offset)
    {
        var field = block.AsSpan(offset, 64);
        var end = field.IndexOf((byte)0);
        return end < 0 ? "" : Encoding.UTF8.GetString(field[..end]);
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _listener.Stop();
        await Task.CompletedTask;
    }
}
