namespace RdpHub.Core.Vnc;

/// <summary>
/// A read-only stream of byte chunks appended over time. Reading returns what has been appended so far and 0 when
/// it has all been read, until more is appended. Feeds ZRLE's zlib stream, which runs across a whole connection.
/// </summary>
internal sealed class ChunkStream : Stream
{
    private readonly Queue<byte[]> _chunks = new();
    private int _offset;

    public void Append(byte[] chunk)
    {
        if (chunk.Length > 0)
        {
            _chunks.Enqueue(chunk);
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var total = 0;
        while (buffer.Length > 0 && _chunks.TryPeek(out var chunk))
        {
            var n = Math.Min(buffer.Length, chunk.Length - _offset);
            chunk.AsSpan(_offset, n).CopyTo(buffer);
            buffer = buffer[n..];
            total += n;
            _offset += n;
            if (_offset == chunk.Length)
            {
                _chunks.Dequeue();
                _offset = 0;
            }
        }
        return total;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
