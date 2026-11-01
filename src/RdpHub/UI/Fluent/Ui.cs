using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace RdpHub.UI.Fluent;

/// <summary>Segoe Fluent Icons code points used by the app.</summary>
public static class Glyph
{
    public const string Add = "";
    public const string Search = "";
    public const string Refresh = "";
    public const string Home = "";
    public const string Star = "";
    public const string StarFilled = "";
    public const string Recent = "";
    public const string Folder = "";
    public const string NewFolder = "";
    public const string Settings = "";
    public const string Monitor = "";
    public const string AllPcs = "";
    public const string Network = "";
    public const string Online = "";
    public const string Tiles = "";
    public const string ListView = "";
    public const string Details = "";
    public const string Sort = "";
    public const string Import = "";
    public const string More = "";
    public const string Close = "";
    public const string FullScreen = "";
    public const string ExitFullScreen = "";
    public const string Keyboard = "";
    public const string Disconnect = "";
    public const string Play = "";
    public const string Edit = "";
    public const string Delete = "";
    public const string Pin = "";
    public const string ChevronDown = "";
    public const string ChevronUp = "";
    public const string CheckMark = "";
    public const string Circle = "";
    public const string Clock = "";
    public const string Ungrouped = "";
    public const string Color = "";
    public const string Power = "";
    public const string Cancel = "";
    public const string People = "";
    public const string CommandPrompt = "";
    public const string Wake = "";
    public const string Message = "";
    public const string SignOut = "";
    public const string Copy = "";
    public const string Save = "";
    public const string Back = "";
    public const string Forward = "";
    public const string Remote ="";
    public const string Key = "";
}

/// <summary>Fonts and drawing helpers shared by the custom-painted controls.</summary>
public static class Ui
{
    private static readonly string IconFamily = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    private static readonly string TextFamily = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    private static readonly string DisplayFamily = FontExists("Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI";
    private static readonly Dictionary<float, Font> IconFonts = new();

    public static Font Body { get; } = new(TextFamily, 10f);
    public static Font BodyStrong { get; } = new(TextFamily, 10f, FontStyle.Bold);
    public static Font Caption { get; } = new(TextFamily, 8.5f);
    public static Font Subtitle { get; } = new(DisplayFamily, 14f, FontStyle.Bold);
    public static Font Title { get; } = new(DisplayFamily, 20f, FontStyle.Bold);

    /// <summary>Corner radius for controls (buttons, inputs) and for larger surfaces (cards, dialogs).</summary>
    public const int ControlRadius = 4;
    public const int CardRadius = 8;

    public static Palette P => ThemeManager.Current;

    public static Font IconFont(float size)
    {
        if (!IconFonts.TryGetValue(size, out var font))
        {
            font = new Font(IconFamily, size);
            IconFonts[size] = font;
        }
        return font;
    }

    /// <summary>
    /// TextRenderer draws with GDI, which ignores the Graphics transform and clip unless asked to keep them.
    /// Without these flags, text in a scrolled view stays put while everything else scrolls.
    /// </summary>
    private const TextFormatFlags KeepGraphicsState = TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping;

    public static void DrawGlyph(Graphics g, string glyph, Rectangle bounds, Color color, float size = 10.5f)
    {
        TextRenderer.DrawText(g, glyph, IconFont(size), bounds, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | KeepGraphicsState);
    }

    public static void DrawText(Graphics g, string text, Font font, Rectangle bounds, Color color,
        TextFormatFlags extra = TextFormatFlags.Left)
    {
        TextRenderer.DrawText(g, text, font, bounds, color,
            extra | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | KeepGraphicsState);
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Fills and optionally outlines a rounded rectangle with anti-aliasing.</summary>
    public static void FillRounded(Graphics g, Rectangle r, int radius, Color fill, Color? stroke = null, float strokeWidth = 1f)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // Inset by half a pixel so 1px strokes land on pixel centres and stay crisp.
        var rect = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
        using (var path = RoundedRect(rect, radius))
        {
            if (fill.A > 0)
            {
                using var brush = new SolidBrush(fill);
                g.FillPath(brush, path);
            }
            if (stroke is { A: > 0 } s)
            {
                using var pen = new Pen(s, strokeWidth);
                g.DrawPath(pen, path);
            }
        }
        g.SmoothingMode = smoothing;
    }

    /// <summary>Rectangle with only the top corners rounded (selected tabs).</summary>
    public static void FillRoundedTop(Graphics g, Rectangle r, int radius, Color fill)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var d = radius * 2;
        using var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
        path.CloseFigure();
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
        g.SmoothingMode = smoothing;
    }

    public static void FillCircle(Graphics g, Rectangle r, Color fill)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(fill);
        g.FillEllipse(brush, r);
        g.SmoothingMode = smoothing;
    }

    public static Color Blend(Color top, Color bottom)
    {
        var a = top.A / 255f;
        return Color.FromArgb(
            (int)(top.R * a + bottom.R * (1 - a)),
            (int)(top.G * a + bottom.G * (1 - a)),
            (int)(top.B * a + bottom.B * (1 - a)));
    }

    /// <summary>Double-buffered, user-painted control styles for flicker-free custom drawing.</summary>
    public static void EnableCustomPaint(Control control, Action<ControlStyles, bool> setStyle)
    {
        setStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
    }

    public static int Scale(Control control, int value) => (int)Math.Round(value * control.DeviceDpi / 96.0);

    private static bool FontExists(string family)
    {
        using var fonts = new InstalledFontCollection();
        return fonts.Families.Any(f => string.Equals(f.Name, family, StringComparison.OrdinalIgnoreCase));
    }
}
