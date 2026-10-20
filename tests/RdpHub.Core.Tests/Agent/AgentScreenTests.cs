using RdpHub.Core.Agent;

namespace RdpHub.Core.Tests.Agent;

public sealed class AgentScreenTests
{
    [Fact]
    public void SmallDesktops_AreSentAtFullSize()
    {
        Assert.Equal((1280, 720), AgentScreen.ImageSize(1280, 720));
        Assert.Equal(1.0, AgentScreen.Scale(1280, 720));
    }

    [Theory]
    [InlineData(2560, 1440)]
    [InlineData(3840, 2160)]
    [InlineData(1920, 1200)]
    [InlineData(1200, 3000)]
    public void LargeDesktops_AreScaledToFitTheLimits_KeepingTheShape(int width, int height)
    {
        var (w, h) = AgentScreen.ImageSize(width, height);

        Assert.True(Math.Max(w, h) <= AgentScreen.MaxLongEdge);
        Assert.True(w * h <= AgentScreen.MaxPixels);
        Assert.Equal((double)width / height, (double)w / h, 2);
    }

    [Fact]
    public void ImagePoints_MapBackToTheDesktop()
    {
        var scale = AgentScreen.Scale(2560, 1440);
        var (w, h) = AgentScreen.ImageSize(2560, 1440);

        Assert.Equal((0, 0), AgentScreen.ToDesktop(0, 0, 2560, 1440));
        Assert.Equal(((int)Math.Round(100 / scale), (int)Math.Round(50 / scale)), AgentScreen.ToDesktop(100, 50, 2560, 1440));
        var (x, y) = AgentScreen.ToDesktop(w - 1, h - 1, 2560, 1440);
        Assert.InRange(x, 2550, 2559);
        Assert.InRange(y, 1430, 1439);
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(10, -1)]
    [InlineData(1280, 10)]
    [InlineData(10, 720)]
    public void PointsOutsideTheImage_AreRefused(int x, int y)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AgentScreen.ToDesktop(x, y, 1280, 720));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 720)]
    [InlineData(1280, -1)]
    public void EmptyDesktops_AreRefused(int width, int height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AgentScreen.ImageSize(width, height));
        Assert.Throws<ArgumentOutOfRangeException>(() => AgentScreen.ToDesktop(0, 0, width, height));
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(3440, 1440)]
    [InlineData(2560, 1600)]
    public void EveryImagePoint_LandsOnTheDesktop_NearWhereItWasPictured(int width, int height)
    {
        var scale = AgentScreen.Scale(width, height);
        var (w, h) = AgentScreen.ImageSize(width, height);
        foreach (var (x, y) in new[] { (0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1), (w / 3, h / 2) })
        {
            var (dx, dy) = AgentScreen.ToDesktop(x, y, width, height);
            Assert.InRange(dx, 0, width - 1);
            Assert.InRange(dy, 0, height - 1);
            Assert.True(Math.Abs(dx * scale - x) <= 1 && Math.Abs(dy * scale - y) <= 1, $"({x}, {y}) went to ({dx}, {dy})");
        }
    }
}
