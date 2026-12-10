using System.Diagnostics;
using System.Drawing;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace RdpHub.Core.Vnc;

/// <summary>The pointer's shape from the server: 0x00RRGGBB pixels plus a mask of which ones show (1 bit each, rows on bytes).</summary>
public sealed record VncCursor(int HotX, int HotY, int Width, int Height, int[] Pixels, byte[] Mask)
{
    public bool IsVisible(int x, int y) => (Mask[y * ((Width + 7) / 8) + x / 8] & (0x80 >> (x % 8))) != 0;
}

/// <summary>
/// A signed-in VNC connection: keeps <see cref="Framebuffer"/> up to date from the server's updates and sends the
/// keyboard, pointer and clipboard. <see cref="RunAsync"/> runs the receive loop; events are raised on its thread.
/// Sending is safe from any thread and never blocks on the network.
/// </summary>
public sealed class RfbClient : IDisposable
{
    /// <summary>Largest compressed rectangle accepted, so a bad length can't exhaust memory.</summary>
    private const int MaxZrleLength = 64 * 1024 * 1024;

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly IDisposable? _owner;
    private readonly RfbReader _reader;
    private readonly ZrleDecoder _zrle = new();
    private readonly Channel<byte[]> _outgoing = Channel.CreateUnbounded<byte[]>(); // Not SingleReader: that channel can't count what's queued, which flushing relies on.
    private readonly CancellationTokenSource _stop = new();
    private int _disposed;
    private int _started;
    private long _requestedAt;

    /// <param name="input">Read side, ideally buffered.</param>
    /// <param name="output">Write side (may be the same stream for a socket, which reads and writes independently).</param>
    /// <param name="owner">Closed on dispose, for example the socket.</param>
    public RfbClient(VncServerInit init, Stream input, Stream output, IDisposable? owner = null)
    {
        Init = init;
        _input = input;
        _output = output;
        _owner = owner;
        _reader = new RfbReader(input);
        Framebuffer = new Framebuffer(init.Width, init.Height);
    }

    public VncServerInit Init { get; }

    /// <summary>The encodings asked for when <see cref="RunAsync"/> starts, most preferred first.</summary>
    public IReadOnlyList<int> Encodings { get; set; } = RfbEncoding.Preferred;

    public Framebuffer Framebuffer { get; }

    /// <summary>Part of the screen changed (in framebuffer pixels). Raised once an update's rectangles are all drawn.</summary>
    public event Action<Rectangle>? Updated;

    /// <summary>The server's screen changed size; <see cref="Framebuffer"/> has the new size, all black until redrawn.</summary>
    public event Action? Resized;

    public event Action<VncCursor>? CursorChanged;

    public event Action<string>? ClipboardReceived;

    public event Action? Bell;

    /// <summary>Raised after each screen update with how it went (on the receive thread).</summary>
    public event Action<VncUpdateTiming>? UpdateTimed;

    /// <summary>Bytes received so far, when the client was made by <see cref="ConnectAsync"/>.</summary>
    public long BytesReceived => _counter?.BytesRead ?? 0;

    private CountingStream? _counter;

    /// <summary>Opens a TCP connection, signs in and returns the client, ready for <see cref="RunAsync"/>.</summary>
    public static async Task<RfbClient> ConnectAsync(string host, int port, VncCredentials credentials, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            // A quiet screen sends nothing, so without keepalives a Mac that slept or left the network would look connected.
            tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            tcp.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            tcp.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            tcp.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 4);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            await tcp.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
            var network = tcp.GetStream();
            var counter = new CountingStream(network);
            var buffered = new BufferedStream(counter, 64 * 1024);
            var init = await RfbHandshake.RunAsync(new DuplexStream(buffered, network), credentials, limit.Token).ConfigureAwait(false);
            return new RfbClient(init, buffered, network, tcp) { _counter = counter };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new TimeoutException($"{host} didn't answer on port {port} in time.");
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Asks for RDP Hub's pixel format and encodings and the whole screen, then applies updates until the connection
    /// closes (returns) or fails (throws). Dispose to stop it.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // The decoder is disposed by whichever runs last of this loop and Dispose, never while it is decoding.
        Interlocked.Exchange(ref _started, 1);
        if (Volatile.Read(ref _disposed) == 1)
        {
            _zrle.Dispose();
            return;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        var token = linked.Token;
        Send(RfbMessages.SetPixelFormat(PixelFormat.Bgrx32));
        Send(RfbMessages.SetEncodings(Encodings));
        RequestUpdate(incremental: false);
        var writer = WriteLoopAsync(token);
        try
        {
            while (true)
            {
                var type = await _reader.ReadU8Async(token).ConfigureAwait(false);
                await HandleMessageAsync(type, token).ConfigureAwait(false);
            }
        }
        catch (VncConnectionClosedException)
        {
            // The server hung up: a normal end.
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException && Volatile.Read(ref _disposed) == 1)
        {
            // Disposed: we hung up.
        }
        finally
        {
            _outgoing.Writer.TryComplete();
            try
            {
                await writer.ConfigureAwait(false);
            }
            finally
            {
                _zrle.Dispose();
            }
        }
    }

    public void SendKey(uint keySym, bool down) => Send(RfbMessages.KeyEvent(keySym, down));

    public void SendPointer(int x, int y, byte buttons) => Send(RfbMessages.PointerEvent(x, y, buttons));

    public void SendClipboard(string text) => Send(RfbMessages.ClientCutText(text));

    /// <summary>Asks for the whole screen again (non-incremental), or only what changed.</summary>
    public void RequestUpdate(bool incremental)
    {
        Interlocked.Exchange(ref _requestedAt, Stopwatch.GetTimestamp());
        Send(RfbMessages.FramebufferUpdateRequest(incremental, 0, 0, Framebuffer.Width, Framebuffer.Height));
    }

    private void Send(byte[] message) => _outgoing.Writer.TryWrite(message); // False only once closed: nothing to send to.

    private async Task WriteLoopAsync(CancellationToken token)
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                await _output.WriteAsync(message, token).ConfigureAwait(false);
                if (_outgoing.Reader.Count == 0)
                {
                    await _output.FlushAsync(token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The connection is closing; the read loop reports why.
        }
    }

    private async Task HandleMessageAsync(byte type, CancellationToken token)
    {
        switch (type)
        {
            case 0:
                await ReadUpdateAsync(token).ConfigureAwait(false);
                break;
            case 1: // SetColourMapEntries: unused with a true-colour format.
                await _reader.SkipAsync(1, token).ConfigureAwait(false);
                await _reader.ReadU16Async(token).ConfigureAwait(false);
                var colours = await _reader.ReadU16Async(token).ConfigureAwait(false);
                await _reader.SkipAsync(colours * 6, token).ConfigureAwait(false);
                break;
            case 2:
                Bell?.Invoke();
                break;
            case 3:
                await _reader.SkipAsync(3, token).ConfigureAwait(false);
                ClipboardReceived?.Invoke(await _reader.ReadTextAsync(token).ConfigureAwait(false));
                break;
            default:
                throw new VncProtocolException($"The VNC server sent a message RDP Hub doesn't understand (type {type}).");
        }
    }

    private async Task ReadUpdateAsync(CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        var requested = Interlocked.Read(ref _requestedAt);
        var bytesBefore = BytesReceived;
        var encodings = new Dictionary<int, int>();
        await _reader.SkipAsync(1, token).ConfigureAwait(false);
        var count = await _reader.ReadU16Async(token).ConfigureAwait(false);
        var dirty = Rectangle.Empty;
        var resized = false;
        for (var i = 0; i < count; i++)
        {
            var x = await _reader.ReadU16Async(token).ConfigureAwait(false);
            var y = await _reader.ReadU16Async(token).ConfigureAwait(false);
            var width = await _reader.ReadU16Async(token).ConfigureAwait(false);
            var height = await _reader.ReadU16Async(token).ConfigureAwait(false);
            var encoding = await _reader.ReadS32Async(token).ConfigureAwait(false);
            if (encoding == RfbEncoding.LastRect)
            {
                break;
            }
            if (encoding == RfbEncoding.DesktopSize)
            {
                Framebuffer.Resize(width, height);
                resized = true;
                dirty = Rectangle.Empty;
                continue;
            }
            if (encoding == RfbEncoding.Cursor)
            {
                await ReadCursorAsync(x, y, width, height, token).ConfigureAwait(false);
                continue;
            }
            await ReadRectangleAsync(encoding, x, y, width, height, token).ConfigureAwait(false);
            encodings[encoding] = encodings.GetValueOrDefault(encoding) + 1;
            var rect = new Rectangle(x, y, width, height);
            dirty = dirty.IsEmpty ? rect : Rectangle.Union(dirty, rect);
        }
        if (resized)
        {
            Resized?.Invoke();
            RequestUpdate(incremental: false);
            return;
        }
        if (!dirty.IsEmpty)
        {
            Updated?.Invoke(dirty);
        }
        UpdateTimed?.Invoke(new VncUpdateTiming(
            requested == 0 ? 0 : Stopwatch.GetElapsedTime(requested, started).TotalMilliseconds,
            Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            BytesReceived - bytesBefore,
            encodings.Values.Sum(),
            encodings));
        RequestUpdate(incremental: true);
    }

    private async Task ReadRectangleAsync(int encoding, int x, int y, int width, int height, CancellationToken token)
    {
        switch (encoding)
        {
            case RfbEncoding.Raw:
                Framebuffer.Check(x, y, width, height);
                // Row by row, so a full-screen rectangle doesn't need one huge buffer.
                var row = new byte[width * 4];
                for (var line = 0; line < height; line++)
                {
                    await _reader.ReadExactlyAsync(row, token).ConfigureAwait(false);
                    lock (Framebuffer.Sync)
                    {
                        Framebuffer.Put(x, y + line, width, 1, MemoryMarshal.Cast<byte, int>(row));
                    }
                }
                break;
            case RfbEncoding.CopyRect:
                var sourceX = await _reader.ReadU16Async(token).ConfigureAwait(false);
                var sourceY = await _reader.ReadU16Async(token).ConfigureAwait(false);
                lock (Framebuffer.Sync)
                {
                    Framebuffer.Copy(sourceX, sourceY, x, y, width, height);
                }
                break;
            case RfbEncoding.Zrle:
                var length = await _reader.ReadU32Async(token).ConfigureAwait(false);
                if (length > MaxZrleLength)
                {
                    throw new VncProtocolException($"The VNC server sent a {length}-byte rectangle, more than RDP Hub accepts.");
                }
                var compressed = await _reader.ReadBytesAsync((int)length, token).ConfigureAwait(false);
                lock (Framebuffer.Sync)
                {
                    _zrle.Decode(compressed, Framebuffer, x, y, width, height);
                }
                break;
            default:
                throw new VncProtocolException($"The VNC server used a screen encoding RDP Hub didn't ask for ({encoding}).");
        }
    }

    private async Task ReadCursorAsync(int hotX, int hotY, int width, int height, CancellationToken token)
    {
        if (width > 256 || height > 256)
        {
            throw new VncProtocolException($"The VNC server sent a {width}×{height} pointer, larger than RDP Hub accepts.");
        }
        var pixels = await _reader.ReadBytesAsync(width * height * 4, token).ConfigureAwait(false);
        var mask = await _reader.ReadBytesAsync((width + 7) / 8 * height, token).ConfigureAwait(false);
        if (width > 0 && height > 0)
        {
            CursorChanged?.Invoke(new VncCursor(hotX, hotY, width, height, MemoryMarshal.Cast<byte, int>(pixels).ToArray(), mask));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }
        _outgoing.Writer.TryComplete();
        _stop.Cancel(); // Not disposed: the loop may still be linking to it, and a timer-free token source holds nothing.
        _owner?.Dispose();
        _input.Dispose();
        _output.Dispose();
        if (Volatile.Read(ref _started) == 0)
        {
            _zrle.Dispose(); // The loop never ran; otherwise it disposes the decoder when it stops.
        }
    }
}
