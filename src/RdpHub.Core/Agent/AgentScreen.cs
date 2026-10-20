namespace RdpHub.Core.Agent;

/// <summary>
/// The size session screenshots are sent to agents at, and how points on them map back to the remote desktop. Big
/// desktops are scaled down to what vision models read well; the agent then clicks in the picture's own pixels.
/// The scale depends only on the desktop size, so it's the same when the screenshot is taken and when it's clicked.
/// </summary>
public static class AgentScreen
{
    public const int MaxLongEdge = 1568;
    public const int MaxPixels = 1_150_000;

    /// <exception cref="ArgumentOutOfRangeException">The desktop has no area (it isn't drawn yet).</exception>
    public static double Scale(int desktopWidth, int desktopHeight)
    {
        if (desktopWidth <= 0 || desktopHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(desktopWidth), "The remote desktop has no size yet.");
        }
        var byEdge = (double)MaxLongEdge / Math.Max(desktopWidth, desktopHeight);
        var byArea = Math.Sqrt((double)MaxPixels / ((double)desktopWidth * desktopHeight));
        return Math.Min(1.0, Math.Min(byEdge, byArea));
    }

    public static (int Width, int Height) ImageSize(int desktopWidth, int desktopHeight)
    {
        var scale = Scale(desktopWidth, desktopHeight);
        return (Math.Max(1, (int)(desktopWidth * scale)), Math.Max(1, (int)(desktopHeight * scale)));
    }

    /// <summary>Turns a point on the screenshot into a point on the remote desktop.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The point isn't on the screenshot.</exception>
    public static (int X, int Y) ToDesktop(int x, int y, int desktopWidth, int desktopHeight)
    {
        var (width, height) = ImageSize(desktopWidth, desktopHeight);
        if (x < 0 || x >= width || y < 0 || y >= height)
        {
            throw new ArgumentOutOfRangeException(nameof(x), $"({x}, {y}) is outside the {width}×{height} screenshot.");
        }
        var scale = Scale(desktopWidth, desktopHeight);
        return (Math.Min(desktopWidth - 1, (int)Math.Round(x / scale)), Math.Min(desktopHeight - 1, (int)Math.Round(y / scale)));
    }
}
