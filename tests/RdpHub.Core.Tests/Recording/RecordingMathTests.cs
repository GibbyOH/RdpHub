using System.Drawing;
using RdpHub.Core.Recording;

namespace RdpHub.Core.Tests.Recording;

public sealed class RecordingMathTests
{
    [Theory]
    [InlineData(1344, 718, 1344, 718)]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(2560, 1266, 1920, 948)]
    [InlineData(3840, 2160, 1920, 1080)]
    [InlineData(1201, 801, 1200, 800)]
    public void VideoSize_FitsFullHd_KeepsTheShape_AndIsEven(int width, int height, int expectedWidth, int expectedHeight)
    {
        var size = RecordingMath.VideoSize(width, height);

        Assert.Equal(new Size(expectedWidth, expectedHeight), size);
        Assert.Equal(0, size.Width % 2);
        Assert.Equal(0, size.Height % 2);
    }

    [Fact]
    public void VideoSize_RefusesAnEmptyDesktop()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordingMath.VideoSize(0, 720));
    }

    [Fact]
    public void Fit_CentersAWiderPicture_WithBarsAboveAndBelow()
    {
        var area = RecordingMath.Fit(new Size(2000, 500), new Size(1000, 500));

        Assert.Equal(new Rectangle(0, 125, 1000, 250), area);
    }

    [Fact]
    public void Fit_FillsTheFrame_WhenTheShapesMatch()
    {
        Assert.Equal(new Rectangle(0, 0, 1920, 948), RecordingMath.Fit(new Size(2560, 1264), new Size(1920, 948)));
    }

    [Fact]
    public void Glide_StartsAndEndsOnTheGivenPoints_AndMovesForward()
    {
        var from = new Point(100, 100);
        var to = new Point(500, 300);

        Assert.Equal(from, RecordingMath.Glide(from, to, 0));
        Assert.Equal(to, RecordingMath.Glide(from, to, 1));
        var half = RecordingMath.Glide(from, to, 0.5);
        Assert.InRange(half.X, 101, 499);
        Assert.Equal(to, RecordingMath.Glide(from, to, 7)); // Clamped.
        var xs = Enumerable.Range(0, 11).Select(i => RecordingMath.Glide(from, to, i / 10.0).X).ToArray();
        Assert.Equal(xs.OrderBy(x => x), xs);
    }

    [Fact]
    public void Ripple_GrowsAndFades_ThenIsGone()
    {
        var early = RecordingMath.Ripple(TimeSpan.FromMilliseconds(50));
        var late = RecordingMath.Ripple(TimeSpan.FromMilliseconds(350));

        Assert.NotNull(early);
        Assert.NotNull(late);
        Assert.True(late!.Value.Radius > early!.Value.Radius);
        Assert.True(late.Value.Opacity < early.Value.Opacity);
        Assert.Null(RecordingMath.Ripple(RecordingMath.RippleLength));
        Assert.Null(RecordingMath.Ripple(TimeSpan.FromMilliseconds(-1)));
    }

    [Fact]
    public void FileName_IsSafe_AndSaysWhatAndWhen()
    {
        var name = RecordingMath.FileName("Exchange: \"Server\"/01?", new DateTime(2026, 10, 20, 16, 30, 5));

        Assert.Equal("RDP Hub - Exchange_ _Server__01_ - 2026-10-20 16-30-05.mp4", name);
        Assert.DoesNotContain(name, c => Path.GetInvalidFileNameChars().Contains(c));
    }

    [Fact]
    public void FileName_KeepsLongNamesShort()
    {
        var name = RecordingMath.FileName(new string('x', 300), new DateTime(2026, 10, 20, 16, 30, 5));

        Assert.True(name.Length < 120, name);
    }

    [Fact]
    public void Bitrate_GrowsWithTheFrame_WithinSensibleLimits()
    {
        Assert.InRange(RecordingMath.Bitrate(new Size(1920, 1080)), 6_000_000, 12_000_000);
        Assert.True(RecordingMath.Bitrate(new Size(1280, 720)) < RecordingMath.Bitrate(new Size(1920, 1080)));
        Assert.True(RecordingMath.Bitrate(new Size(64, 64)) >= 1_000_000);
    }
}
