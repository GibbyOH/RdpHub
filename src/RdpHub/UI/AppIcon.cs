using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace RdpHub.UI;

/// <summary>Draws the monitor glyph used for the window icon and list items, so no image files are needed.</summary>
public static class AppIcon
{
    /// <summary>The app icon (Assets\RdpHub.ico, embedded), falling back to a drawn one if it can't be loaded.</summary>
    public static Icon Create()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("RdpHub.ico");
        if (stream is not null)
        {
            return new Icon(stream);
        }
        return Drawn();
    }

    private static Icon Drawn()
    {
        using var bitmap = DrawMonitor(32, RdpHub.UI.Fluent.Ui.P.Accent);
        var handle = bitmap.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public static ImageList MonitorImages(int size)
    {
        var list = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
        list.Images.Add(DrawMonitor(size, RdpHub.UI.Fluent.Ui.P.Accent));
        return list;
    }

    private static Bitmap DrawMonitor(int size, Color accent)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var unit = size / 16f;
        var screen = new RectangleF(1 * unit, 2 * unit, 14 * unit, 9.5f * unit);
        using (var fill = new SolidBrush(Color.FromArgb(40, accent)))
        {
            g.FillRectangle(fill, screen);
        }
        using (var pen = new Pen(accent, Math.Max(1f, unit * 1.2f)))
        {
            g.DrawRectangle(pen, screen.X, screen.Y, screen.Width, screen.Height);
            g.DrawLine(pen, 8 * unit, 11.5f * unit, 8 * unit, 13.5f * unit);
            g.DrawLine(pen, 5 * unit, 14 * unit, 11 * unit, 14 * unit);
        }
        return bitmap;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
