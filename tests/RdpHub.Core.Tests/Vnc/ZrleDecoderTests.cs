using System.IO.Compression;
using RdpHub.Core.Vnc;

namespace RdpHub.Core.Tests.Vnc;

public sealed class ZrleDecoderTests
{
    private const int Red = 0xFF0000;
    private const int Green = 0x00FF00;
    private const int Blue = 0x0000FF;

    /// <summary>Compresses rectangles the way a server does: one zlib stream, flushed at the end of each rectangle.</summary>
    private sealed class ZrleWriter : IDisposable
    {
        private readonly MemoryStream _output = new();
        private readonly ZLibStream _zlib;

        public ZrleWriter() => _zlib = new ZLibStream(_output, CompressionLevel.Optimal, leaveOpen: true);

        public byte[] Rectangle(params byte[][] parts)
        {
            foreach (var part in parts)
            {
                _zlib.Write(part);
            }
            _zlib.Flush();
            var chunk = _output.ToArray();
            _output.SetLength(0);
            return chunk;
        }

        public void Dispose() => _zlib.Dispose();
    }

    private static byte[] Pixel(int color) => new[] { (byte)color, (byte)(color >> 8), (byte)(color >> 16) };

    private static byte[] Bytes(params int[] values) => values.Select(v => (byte)v).ToArray();

    [Fact]
    public void Decode_SolidTile_FillsRectangle()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();
        var framebuffer = new Framebuffer(8, 8);

        decoder.Decode(writer.Rectangle(Bytes(1), Pixel(Red)), framebuffer, 2, 2, 3, 3);

        Assert.Equal(Red, framebuffer.Pixels[2 * 8 + 2]);
        Assert.Equal(Red, framebuffer.Pixels[4 * 8 + 4]);
        Assert.Equal(0, framebuffer.Pixels[5 * 8 + 5]);
    }

    [Fact]
    public void Decode_KeepsOneZlibStreamAcrossRectangles()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();
        var framebuffer = new Framebuffer(4, 1);

        decoder.Decode(writer.Rectangle(Bytes(1), Pixel(Red)), framebuffer, 0, 0, 2, 1);
        decoder.Decode(writer.Rectangle(Bytes(1), Pixel(Blue)), framebuffer, 2, 0, 2, 1);

        Assert.Equal(new[] { Red, Red, Blue, Blue }, framebuffer.Pixels);
    }

    [Fact]
    public void Decode_RawTile_UsesThreeBytePixels()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();
        var framebuffer = new Framebuffer(2, 2);

        decoder.Decode(writer.Rectangle(Bytes(0), Pixel(Red), Pixel(Green), Pixel(Blue), Pixel(0x123456)), framebuffer, 0, 0, 2, 2);

        Assert.Equal(new[] { Red, Green, Blue, 0x123456 }, framebuffer.Pixels);
    }

    [Fact]
    public void Decode_PackedPalette_ReadsOneBitIndexesWithRowsOnByteBoundaries()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();
        var framebuffer = new Framebuffer(3, 2);

        // Row 0: 1,0,1 -> 101xxxxx; row 1: 0,1,1 -> 011xxxxx.
        decoder.Decode(writer.Rectangle(Bytes(2), Pixel(Red), Pixel(Blue), Bytes(0b1010_0000, 0b0110_0000)), framebuffer, 0, 0, 3, 2);

        Assert.Equal(new[] { Blue, Red, Blue, Red, Blue, Blue }, framebuffer.Pixels);
    }

    [Fact]
    public void Decode_PackedPalette_FourBitIndexes()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();
        var framebuffer = new Framebuffer(2, 1);
        var palette = Enumerable.Range(0, 5).SelectMany(i => Pixel(i * 10)).ToArray();

        decoder.Decode(writer.Rectangle(Bytes(5), palette, Bytes(0x41)), framebuffer, 0, 0, 2, 1);

        Assert.Equal(new[] { 40, 10 }, framebuffer.Pixels);
    }

    [Fact]
    public void Decode_PlainRle_HandlesLongRuns()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();
        var framebuffer = new Framebuffer(20, 20);

        // 300 red (1 + 255 + 44), then 100 blue (1 + 99).
        decoder.Decode(writer.Rectangle(Bytes(128), Pixel(Red), Bytes(255, 44), Pixel(Blue), Bytes(99)), framebuffer, 0, 0, 20, 20);

        Assert.Equal(300, framebuffer.Pixels.Count(p => p == Red));
        Assert.Equal(100, framebuffer.Pixels.Count(p => p == Blue));
        Assert.Equal(Blue, framebuffer.Pixels[300]);
    }

    [Fact]
    public void Decode_PaletteRle_MixesSinglePixelsAndRuns()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();
        var framebuffer = new Framebuffer(5, 1);

        // Palette of 2; index 0 once, then index 1 as a run of 4.
        decoder.Decode(writer.Rectangle(Bytes(130), Pixel(Red), Pixel(Green), Bytes(0, 0x81, 3)), framebuffer, 0, 0, 5, 1);

        Assert.Equal(new[] { Red, Green, Green, Green, Green }, framebuffer.Pixels);
    }

    [Fact]
    public void Decode_SplitsIntoSixtyFourPixelTiles()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();
        var framebuffer = new Framebuffer(70, 2);

        decoder.Decode(writer.Rectangle(Bytes(1), Pixel(Red), Bytes(1), Pixel(Blue)), framebuffer, 0, 0, 70, 2);

        Assert.Equal(Red, framebuffer.Pixels[63]);
        Assert.Equal(Blue, framebuffer.Pixels[64]);
        Assert.Equal(Blue, framebuffer.Pixels[70 + 69]);
    }

    [Theory]
    [InlineData(127)]
    [InlineData(129)]
    public void Decode_UnknownTileType_Throws(int kind)
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();

        Assert.Throws<VncProtocolException>(() => decoder.Decode(writer.Rectangle(Bytes(kind)), new Framebuffer(4, 4), 0, 0, 4, 4));
    }

    [Fact]
    public void Decode_RunPastTheTile_Throws()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();

        Assert.Throws<VncProtocolException>(() =>
            decoder.Decode(writer.Rectangle(Bytes(128), Pixel(Red), Bytes(10)), new Framebuffer(2, 2), 0, 0, 2, 2));
    }

    [Fact]
    public void Decode_TruncatedData_Throws()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();

        Assert.Throws<VncProtocolException>(() => decoder.Decode(writer.Rectangle(Bytes(0), Pixel(Red)), new Framebuffer(2, 2), 0, 0, 2, 2));
    }

    [Fact]
    public void Decode_RectangleOutsideScreen_Throws()
    {
        using var writer = new ZrleWriter();
        using var decoder = new ZrleDecoder();

        Assert.Throws<VncProtocolException>(() => decoder.Decode(writer.Rectangle(Bytes(1), Pixel(Red)), new Framebuffer(2, 2), 1, 1, 2, 2));
    }
}
