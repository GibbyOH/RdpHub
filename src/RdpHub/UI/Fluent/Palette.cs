namespace RdpHub.UI.Fluent;

/// <summary>Colour tokens modelled on the Windows 11 (Fluent 2) light and dark themes.</summary>
public sealed record Palette(
    bool IsDark,
    Color Base,            // Window background (behind the nav pane and tabs).
    Color Layer,           // Main content surface.
    Color LayerAlt,        // Slightly raised strips (command bar, footers).
    Color Card,
    Color CardHover,
    Color CardPressed,
    Color Stroke,          // Card and control borders.
    Color StrokeStrong,
    Color Divider,
    Color Control,         // Standard button / input fill.
    Color ControlHover,
    Color ControlPressed,
    Color Subtle,          // Transparent buttons on hover.
    Color SubtlePressed,
    Color Text,
    Color TextSecondary,
    Color TextTertiary,
    Color TextDisabled,
    Color Accent,
    Color AccentHover,
    Color AccentPressed,
    Color AccentText,      // Text on accent fills.
    Color AccentSoft,      // Selection tint.
    Color Flyout,          // Menus and popups.
    Color Success,
    Color Caution,
    Color Critical,
    Color Offline)
{
    public static Palette Dark(Color accent) => new(
        IsDark: true,
        Base: Rgb(0x20, 0x20, 0x20),
        Layer: Rgb(0x28, 0x28, 0x28),
        LayerAlt: Rgb(0x2C, 0x2C, 0x2C),
        Card: Rgb(0x2D, 0x2D, 0x2D),
        CardHover: Rgb(0x34, 0x34, 0x34),
        CardPressed: Rgb(0x2A, 0x2A, 0x2A),
        Stroke: Rgb(0x3A, 0x3A, 0x3A),
        StrokeStrong: Rgb(0x55, 0x55, 0x55),
        Divider: Rgb(0x33, 0x33, 0x33),
        Control: Rgb(0x37, 0x37, 0x37),
        ControlHover: Rgb(0x3D, 0x3D, 0x3D),
        ControlPressed: Rgb(0x32, 0x32, 0x32),
        Subtle: Color.FromArgb(0x0F, 255, 255, 255),
        SubtlePressed: Color.FromArgb(0x0A, 255, 255, 255),
        Text: Rgb(0xFF, 0xFF, 0xFF),
        TextSecondary: Rgb(0xC5, 0xC5, 0xC5),
        TextTertiary: Rgb(0x9A, 0x9A, 0x9A),
        TextDisabled: Rgb(0x6E, 0x6E, 0x6E),
        Accent: Lighten(accent, 0.35),
        AccentHover: Lighten(accent, 0.25),
        AccentPressed: Lighten(accent, 0.15),
        AccentText: Rgb(0x00, 0x00, 0x00),
        AccentSoft: Color.FromArgb(0x33, Lighten(accent, 0.35)),
        Flyout: Rgb(0x2C, 0x2C, 0x2C),
        Success: Rgb(0x6C, 0xCB, 0x5F),
        Caution: Rgb(0xFC, 0xE1, 0x00),
        Critical: Rgb(0xFF, 0x99, 0xA4),
        Offline: Rgb(0x7A, 0x7A, 0x7A));

    public static Palette Light(Color accent) => new(
        IsDark: false,
        Base: Rgb(0xF3, 0xF3, 0xF3),
        Layer: Rgb(0xF9, 0xF9, 0xF9),
        LayerAlt: Rgb(0xF6, 0xF6, 0xF6),
        Card: Rgb(0xFF, 0xFF, 0xFF),
        CardHover: Rgb(0xF6, 0xF6, 0xF6),
        CardPressed: Rgb(0xF0, 0xF0, 0xF0),
        Stroke: Rgb(0xE5, 0xE5, 0xE5),
        StrokeStrong: Rgb(0xC5, 0xC5, 0xC5),
        Divider: Rgb(0xEA, 0xEA, 0xEA),
        Control: Rgb(0xFB, 0xFB, 0xFB),
        ControlHover: Rgb(0xF5, 0xF5, 0xF5),
        ControlPressed: Rgb(0xEE, 0xEE, 0xEE),
        Subtle: Color.FromArgb(0x0A, 0, 0, 0),
        SubtlePressed: Color.FromArgb(0x06, 0, 0, 0),
        Text: Rgb(0x1A, 0x1A, 0x1A),
        TextSecondary: Rgb(0x5F, 0x5F, 0x5F),
        TextTertiary: Rgb(0x8A, 0x8A, 0x8A),
        TextDisabled: Rgb(0xA0, 0xA0, 0xA0),
        Accent: accent,
        AccentHover: Darken(accent, 0.1),
        AccentPressed: Darken(accent, 0.2),
        AccentText: Rgb(0xFF, 0xFF, 0xFF),
        AccentSoft: Color.FromArgb(0x24, accent),
        Flyout: Rgb(0xF9, 0xF9, 0xF9),
        Success: Rgb(0x0F, 0x7B, 0x0F),
        Caution: Rgb(0x9D, 0x5D, 0x00),
        Critical: Rgb(0xC4, 0x2B, 0x1C),
        Offline: Rgb(0x8A, 0x8A, 0x8A));

    private static Color Rgb(int r, int g, int b) => Color.FromArgb(r, g, b);

    private static Color Lighten(Color c, double amount) => Color.FromArgb(
        c.R + (int)((255 - c.R) * amount), c.G + (int)((255 - c.G) * amount), c.B + (int)((255 - c.B) * amount));

    private static Color Darken(Color c, double amount) => Color.FromArgb(
        (int)(c.R * (1 - amount)), (int)(c.G * (1 - amount)), (int)(c.B * (1 - amount)));
}
