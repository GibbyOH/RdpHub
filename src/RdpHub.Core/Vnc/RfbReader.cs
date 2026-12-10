using System.Buffers.Binary;
using System.Text;

namespace RdpHub.Core.Vnc;

/// <summary>Big-endian reads from an RFB stream; a stream that ends early is a closed connection.</summary>
internal sealed class RfbReader
{
    /// <summary>Longest text (a reason, the desktop name, clipboard) accepted from the server.</summary>
    public const int MaxTextLength = 4 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly byte[] _scratch = new byte[8];

    public RfbReader(Stream stream)
    {
        _stream = stream;
    }

    public async Task ReadExactlyAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            await _stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            throw new VncConnectionClosedException();
        }
    }

    public async Task<byte[]> ReadBytesAsync(int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        await ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer;
    }

    public async Task<byte> ReadU8Async(CancellationToken cancellationToken)
    {
        await ReadExactlyAsync(_scratch.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        return _scratch[0];
    }

    public async Task<ushort> ReadU16Async(CancellationToken cancellationToken)
    {
        await ReadExactlyAsync(_scratch.AsMemory(0, 2), cancellationToken).ConfigureAwait(false);
        return BinaryPrimitives.ReadUInt16BigEndian(_scratch);
    }

    public async Task<uint> ReadU32Async(CancellationToken cancellationToken)
    {
        await ReadExactlyAsync(_scratch.AsMemory(0, 4), cancellationToken).ConfigureAwait(false);
        return BinaryPrimitives.ReadUInt32BigEndian(_scratch);
    }

    public async Task<int> ReadS32Async(CancellationToken cancellationToken) => unchecked((int)await ReadU32Async(cancellationToken).ConfigureAwait(false));

    public Task SkipAsync(int count, CancellationToken cancellationToken) => ReadBytesAsync(count, cancellationToken);

    /// <summary>Longest reason or desktop name kept for display; more is cut off, so a server can't flood the UI.</summary>
    public const int MaxDisplayLength = 300;

    /// <summary>A u32 length then that many bytes of text (Latin-1 per the spec, UTF-8 when it decodes cleanly).</summary>
    public async Task<string> ReadTextAsync(CancellationToken cancellationToken)
    {
        var length = await ReadU32Async(cancellationToken).ConfigureAwait(false);
        if (length > MaxTextLength)
        {
            throw new VncProtocolException($"The VNC server sent {length} bytes of text, more than RDP Hub accepts.");
        }
        return Decode(await ReadBytesAsync((int)length, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Server text for showing in RDP Hub: one line, no control characters, at most <see cref="MaxDisplayLength"/> characters.</summary>
    public static string ForDisplay(string text)
    {
        var clean = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return clean.Length <= MaxDisplayLength ? clean : clean[..MaxDisplayLength] + "…";
    }

    /// <summary>UTF-8 when the bytes are valid UTF-8 (macOS sends its name that way), otherwise Latin-1 as the spec says.</summary>
    public static string Decode(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}

/// <summary>The VNC server closed the connection.</summary>
public sealed class VncConnectionClosedException : Exception
{
    public VncConnectionClosedException() : base("The VNC server closed the connection.")
    {
    }
}
