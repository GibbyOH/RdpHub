using System.IO.Compression;

namespace RdpHub.Core.Vnc;

/// <summary>
/// Decodes ZRLE rectangles (RFC 6143 §7.7.6) into the framebuffer. One zlib stream runs across the whole connection,
/// so one decoder is kept per connection. Pixels arrive as 3-byte CPIXELs (B, G, R) for RDP Hub's 32-bit format.
/// </summary>
public sealed class ZrleDecoder : IDisposable
{
    private const int TileSize = 64;
    private readonly ChunkStream _input = new();
    private readonly ZLibStream _zlib;
    private readonly byte[] _buffer = new byte[64 * 1024];
    private readonly int[] _tile = new int[TileSize * TileSize];
    private readonly int[] _palette = new int[128];
    private int _position;
    private int _length;

    public ZrleDecoder()
    {
        _zlib = new ZLibStream(_input, CompressionMode.Decompress);
    }

    /// <summary>Decodes one rectangle's compressed data (the bytes after its length) into <paramref name="framebuffer"/>.</summary>
    public void Decode(byte[] compressed, Framebuffer framebuffer, int x, int y, int width, int height)
    {
        framebuffer.Check(x, y, width, height);
        _input.Append(compressed);
        for (var tileY = 0; tileY < height; tileY += TileSize)
        {
            var tileHeight = Math.Min(TileSize, height - tileY);
            for (var tileX = 0; tileX < width; tileX += TileSize)
            {
                var tileWidth = Math.Min(TileSize, width - tileX);
                DecodeTile(framebuffer, x + tileX, y + tileY, tileWidth, tileHeight);
            }
        }
        // Each rectangle's data ends with a zlib flush, so nothing of the next one is left over.
        _position = _length = 0;
    }

    private void DecodeTile(Framebuffer framebuffer, int x, int y, int width, int height)
    {
        var count = width * height;
        var tile = _tile.AsSpan(0, count);
        var kind = ReadByte();
        switch (kind)
        {
            case 0: // Raw CPIXELs.
                for (var i = 0; i < count; i++)
                {
                    tile[i] = ReadPixel();
                }
                break;
            case 1: // One colour.
                framebuffer.Fill(x, y, width, height, ReadPixel());
                return;
            case >= 2 and <= 16:
                ReadPalette(kind);
                ReadPacked(tile, width, height, kind);
                break;
            case 128:
                ReadPlainRuns(tile);
                break;
            case >= 130:
                ReadPalette(kind - 128);
                ReadPaletteRuns(tile, kind - 128);
                break;
            default:
                throw new VncProtocolException($"The VNC server sent an unknown ZRLE tile type ({kind}).");
        }
        framebuffer.Put(x, y, width, height, tile);
    }

    private void ReadPalette(int size)
    {
        for (var i = 0; i < size; i++)
        {
            _palette[i] = ReadPixel();
        }
    }

    /// <summary>Palette indexes packed 1, 2 or 4 bits each, most significant bits first, each row starting on a byte.</summary>
    private void ReadPacked(Span<int> tile, int width, int height, int paletteSize)
    {
        var bits = paletteSize == 2 ? 1 : paletteSize <= 4 ? 2 : 4;
        var mask = (1 << bits) - 1;
        for (var row = 0; row < height; row++)
        {
            var shift = -1;
            var current = 0;
            for (var column = 0; column < width; column++)
            {
                if (shift < 0)
                {
                    current = ReadByte();
                    shift = 8 - bits;
                }
                var index = (current >> shift) & mask;
                shift -= bits;
                tile[row * width + column] = index < paletteSize
                    ? _palette[index]
                    : throw new VncProtocolException("The VNC server sent a ZRLE palette index past the palette.");
            }
        }
    }

    private void ReadPlainRuns(Span<int> tile)
    {
        var i = 0;
        while (i < tile.Length)
        {
            var color = ReadPixel();
            var run = ReadRunLength(tile.Length - i);
            tile.Slice(i, run).Fill(color);
            i += run;
        }
    }

    private void ReadPaletteRuns(Span<int> tile, int paletteSize)
    {
        var i = 0;
        while (i < tile.Length)
        {
            var value = ReadByte();
            var index = value & 0x7F;
            if (index >= paletteSize)
            {
                throw new VncProtocolException("The VNC server sent a ZRLE palette index past the palette.");
            }
            var run = (value & 0x80) != 0 ? ReadRunLength(tile.Length - i) : 1;
            tile.Slice(i, run).Fill(_palette[index]);
            i += run;
        }
    }

    /// <summary>A run length: 1 plus the sum of bytes up to and including the first one that isn't 255.</summary>
    private int ReadRunLength(int remaining)
    {
        var run = 1;
        int value;
        do
        {
            value = ReadByte();
            run += value;
            if (run > remaining)
            {
                throw new VncProtocolException("The VNC server sent a ZRLE run longer than its tile.");
            }
        }
        while (value == 255);
        return run;
    }

    private int ReadPixel() => ReadByte() | (ReadByte() << 8) | (ReadByte() << 16);

    private int ReadByte()
    {
        if (_position == _length)
        {
            Fill();
        }
        return _buffer[_position++];
    }

    private void Fill()
    {
        int read;
        try
        {
            read = _zlib.Read(_buffer, 0, _buffer.Length);
        }
        catch (InvalidDataException ex)
        {
            throw new VncProtocolException($"The VNC server's compressed screen data is damaged: {ex.Message}");
        }
        if (read == 0)
        {
            throw new VncProtocolException("The VNC server's compressed screen data ended in the middle of a rectangle.");
        }
        _position = 0;
        _length = read;
    }

    /// <summary>Safe to call more than once.</summary>
    public void Dispose()
    {
        _zlib.Dispose();
        _input.Dispose();
    }
}
