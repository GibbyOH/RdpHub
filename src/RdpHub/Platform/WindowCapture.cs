using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RdpHub.Platform;

/// <summary>Pictures a child window, such as a remote session's desktop.</summary>
public static class WindowCapture
{
    private const uint PwRenderFullContent = 0x00000002;
    private const uint GaRoot = 2;

    /// <summary>
    /// Captures <paramref name="window"/>'s area by asking Windows to draw its whole top-level window, which works while
    /// other windows cover it and never includes them. There's deliberately no fallback to copying the screen: that
    /// would picture whatever is on top, such as an approval prompt or a password manager. The window must not be minimized.
    /// </summary>
    public static Bitmap Capture(IntPtr window)
    {
        if (!GetWindowRect(window, out var area) || area.Width <= 0 || area.Height <= 0)
        {
            throw new InvalidOperationException("The session's window has no area to capture.");
        }
        var root = GetAncestor(window, GaRoot);
        if (root == IntPtr.Zero || !GetWindowRect(root, out var rootArea) || rootArea.Width <= 0 || rootArea.Height <= 0
            || !TryPrintWindow(root, rootArea, out var whole))
        {
            throw new InvalidOperationException("Windows couldn't draw the session's window to take a screenshot.");
        }
        using (whole)
        {
            var crop = Rectangle.Intersect(new Rectangle(area.Left - rootArea.Left, area.Top - rootArea.Top, area.Width, area.Height),
                new Rectangle(Point.Empty, whole.Size));
            if (crop.Width <= 0 || crop.Height <= 0)
            {
                throw new InvalidOperationException("The session's desktop isn't inside RDP Hub's window.");
            }
            return whole.Clone(crop, PixelFormat.Format32bppRgb);
        }
    }

    /// <summary>
    /// Has Windows start keeping a picture of a new off-screen top-level window. The first capture of one always comes
    /// out black, so this takes that one and drops it.
    /// </summary>
    public static void Prepare(IntPtr topLevelWindow)
    {
        if (GetWindowRect(topLevelWindow, out var area) && area.Width > 0 && area.Height > 0 && TryPrintWindow(topLevelWindow, area, out var blank))
        {
            blank.Dispose();
        }
    }

    /// <summary>Scales a capture down to <paramref name="size"/> (if smaller) and encodes it as PNG.</summary>
    public static byte[] ToPng(Bitmap image, Size size)
    {
        using var stream = new MemoryStream();
        if (size == image.Size)
        {
            image.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
        using var scaled = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, 0, 0, size.Width, size.Height);
        }
        scaled.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static bool TryPrintWindow(IntPtr root, Rect rootArea, out Bitmap whole)
    {
        whole = new Bitmap(rootArea.Width, rootArea.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(whole))
        {
            var dc = g.GetHdc();
            try
            {
                if (PrintWindow(root, dc, PwRenderFullContent))
                {
                    return true;
                }
            }
            finally
            {
                g.ReleaseHdc(dc);
            }
        }
        whole.Dispose();
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
}
