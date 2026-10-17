namespace RdpHub.UI.Fluent;

public enum ButtonKind
{
    Standard,
    Accent,
    Subtle,
}

/// <summary>Windows 11 style button: rounded, optional leading icon and trailing chevron, hover/pressed states.</summary>
public class FluentButton : Button
{
    private bool _hover;
    private bool _pressed;
    private bool _toggled;
    private ButtonKind _kind;
    private string? _glyph;
    private string? _trailingGlyph;

    public FluentButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
        Font = Ui.Body;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(4, 0, 0, 0);
    }

    public ButtonKind Kind { get => _kind; set { _kind = value; Invalidate(); } }

    /// <summary>Segoe Fluent Icons glyph shown before the text (or alone for an icon button).</summary>
    public string? Glyph { get => _glyph; set { _glyph = value; RefreshSize(); } }

    /// <summary>Glyph after the text, typically a chevron for drop-down buttons.</summary>
    public string? TrailingGlyph { get => _trailingGlyph; set { _trailingGlyph = value; RefreshSize(); } }

    /// <summary>Selected state for segmented and toggle buttons.</summary>
    public bool IsToggled { get => _toggled; set { _toggled = value; Invalidate(); } }

    public static FluentButton Create(string text, string? glyph, EventHandler onClick, ButtonKind kind = ButtonKind.Standard, string? tooltip = null)
    {
        var button = new FluentButton { Text = text, Glyph = glyph, Kind = kind };
        button.Click += onClick;
        if (tooltip is not null)
        {
            button.AccessibleName = tooltip;
            Tooltips.Set(button, tooltip);
        }
        return button;
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var height = Ui.Scale(this, 32);
        if (string.IsNullOrEmpty(Text))
        {
            return new Size(Ui.Scale(this, 36), height);
        }
        var width = TextRenderer.MeasureText(Text, Font).Width + Ui.Scale(this, 28);
        if (_glyph is not null) width += Ui.Scale(this, 26);
        if (_trailingGlyph is not null) width += Ui.Scale(this, 22);
        return new Size(width, height);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        RefreshSize();
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }

    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs mevent) { _pressed = mevent.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(mevent); }

    protected override void OnMouseUp(MouseEventArgs mevent) { _pressed = false; Invalidate(); base.OnMouseUp(mevent); }

    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        RefreshSize(); // Sizes are in device pixels; recompute them for the new monitor.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? p.Layer);

        var (fill, stroke, text) = Colors(p);
        var bounds = new Rectangle(0, 0, Width, Height);
        Ui.FillRounded(g, bounds, Ui.ControlRadius, fill, stroke);
        if (_toggled && _kind != ButtonKind.Accent)
        {
            // Small accent underline marks the selected segment.
            var bar = new Rectangle(Width / 2 - Ui.Scale(this, 8), Height - Ui.Scale(this, 4), Ui.Scale(this, 16), Ui.Scale(this, 3));
            Ui.FillRounded(g, bar, 1, p.Accent);
        }

        var x = string.IsNullOrEmpty(Text) ? 0 : Ui.Scale(this, 12);
        if (_glyph is not null)
        {
            var iconWidth = string.IsNullOrEmpty(Text) ? Width : Ui.Scale(this, 20);
            Ui.DrawGlyph(g, _glyph, new Rectangle(x, 0, iconWidth, Height), text, 11f);
            x += iconWidth + Ui.Scale(this, 6);
        }
        if (!string.IsNullOrEmpty(Text))
        {
            var trailing = _trailingGlyph is null ? 0 : Ui.Scale(this, 20);
            Ui.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x - trailing - Ui.Scale(this, 10), Height), text);
            if (_trailingGlyph is not null)
            {
                Ui.DrawGlyph(g, _trailingGlyph, new Rectangle(Width - Ui.Scale(this, 28), 0, Ui.Scale(this, 20), Height), p.TextSecondary, 8f);
            }
        }

        if (Focused && ShowFocusCues)
        {
            Ui.FillRounded(g, Rectangle.Inflate(bounds, -1, -1), Ui.ControlRadius, Color.Transparent, p.Text, 2f);
        }
    }

    private (Color Fill, Color? Stroke, Color Text) Colors(Palette p)
    {
        if (!Enabled)
        {
            return _kind == ButtonKind.Subtle
                ? (Color.Transparent, null, p.TextDisabled)
                : (p.Control, p.Stroke, p.TextDisabled);
        }
        return _kind switch
        {
            ButtonKind.Accent => (_pressed ? p.AccentPressed : _hover ? p.AccentHover : p.Accent, null, p.AccentText),
            ButtonKind.Subtle => (_pressed ? p.SubtlePressed : _hover || _toggled ? p.Subtle : Color.Transparent, null,
                _pressed ? p.TextSecondary : p.Text),
            _ => (_pressed ? p.ControlPressed : _hover ? p.ControlHover : p.Control, p.Stroke, _pressed ? p.TextSecondary : p.Text),
        };
    }

    private void RefreshSize()
    {
        if (AutoSize)
        {
            Size = GetPreferredSize(Size.Empty);
        }
        Invalidate();
    }
}

/// <summary>One shared tooltip provider for icon buttons.</summary>
public static class Tooltips
{
    private static readonly ToolTip Tip = new() { InitialDelay = 400, ReshowDelay = 100 };

    public static void Set(Control control, string text)
    {
        Tip.SetToolTip(control, text);
        control.Disposed -= Release;
        control.Disposed += Release;
    }

    private static void Release(object? sender, EventArgs e)
    {
        if (sender is Control control)
        {
            Tip.SetToolTip(control, null);
        }
    }
}
