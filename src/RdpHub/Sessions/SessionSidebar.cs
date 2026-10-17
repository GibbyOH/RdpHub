using RdpHub.UI.Fluent;

namespace RdpHub.Sessions;

/// <param name="Thumbnail">Last captured picture of the session, if any. Not owned by the entry.</param>
public sealed record SidebarEntry(object Key, string Title, string Detail, Color Status, Image? Thumbnail = null);

/// <summary>
/// Quick switcher (Ctrl+F3) that slides over the right edge of the session area with a live-ish thumbnail
/// of each session. It overlays rather than docks, so opening it never resizes a remote desktop.
/// </summary>
public sealed class SessionSidebar : Control
{
    public const int PanelWidthDip = 320;
    private const int HeaderHeightDip = 52;
    private const int FooterHeightDip = 56;
    private const int HomeRowHeightDip = 60;

    private readonly string _hint;
    private IReadOnlyList<SidebarEntry> _entries = Array.Empty<SidebarEntry>();
    private int _selected;
    private int _hover = -1;
    private int _scroll;

    public SessionSidebar(string hint)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        _hint = hint;
        Visible = false;
        TabStop = true;
        Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Right;
    }

    public event EventHandler<object>? EntryChosen;

    public event EventHandler? DismissRequested;

    public int PanelWidth => Ui.Scale(this, PanelWidthDip);

    public void ShowOver(Control host, IReadOnlyList<SidebarEntry> entries, object? selectedKey)
    {
        _entries = entries;
        _selected = Math.Max(0, entries.ToList().FindIndex(e => Equals(e.Key, selectedKey)));
        _scroll = 0;
        Bounds = new Rectangle(host.ClientSize.Width - PanelWidth, 0, PanelWidth, host.ClientSize.Height);
        Visible = true;
        BringToFront();
        Focus();
        Reveal(_selected);
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Enter or Keys.Escape || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Up or Keys.Down:
                _selected = Math.Clamp(_selected + (e.KeyCode == Keys.Down ? 1 : -1), 0, _entries.Count - 1);
                Reveal(_selected);
                Invalidate();
                break;
            case Keys.Enter:
                Choose(_selected);
                break;
            case Keys.Escape:
                DismissRequested?.Invoke(this, EventArgs.Empty);
                break;
            case >= Keys.D1 and <= Keys.D9:
                Choose(e.KeyCode - Keys.D0); // Entry 0 is Home, so 1-9 are sessions.
                break;
            case >= Keys.NumPad1 and <= Keys.NumPad9:
                Choose(e.KeyCode - Keys.NumPad0);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hover = HitTest(e.Location);
        if (hover != _hover)
        {
            _hover = hover;
            Cursor = hover >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var index = HitTest(e.Location);
        if (index >= 0)
        {
            Choose(index);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _scroll = Math.Clamp(_scroll - e.Delta / 120 * Ui.Scale(this, 80), 0, MaxScroll());
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(p.Flyout);
        using (var edge = new Pen(p.Stroke))
        {
            g.DrawLine(edge, 0, 0, 0, Height);
        }

        Ui.DrawText(g, "Sessions", Ui.Subtitle, new Rectangle(Ui.Scale(this, 20), 0, Width, Ui.Scale(this, HeaderHeightDip)), p.Text);

        var listArea = ListArea();
        g.SetClip(listArea);
        foreach (var (index, rect) in Rows())
        {
            if (rect.Bottom >= listArea.Y && rect.Y <= listArea.Bottom)
            {
                DrawEntry(g, p, index, rect);
            }
        }
        g.ResetClip();

        var footer = new Rectangle(Ui.Scale(this, 20), Height - Ui.Scale(this, FooterHeightDip), Width - Ui.Scale(this, 40), Ui.Scale(this, FooterHeightDip));
        TextRenderer.DrawText(g, _hint, Ui.Caption, footer, p.TextTertiary,
            TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    private void DrawEntry(Graphics g, Palette p, int index, Rectangle rect)
    {
        var entry = _entries[index];
        var selected = index == _selected;
        var fill = selected ? Ui.Blend(p.AccentSoft, p.Flyout) : index == _hover ? Ui.Blend(p.Subtle, p.Flyout) : Color.Transparent;
        Ui.FillRounded(g, rect, Ui.CardRadius, fill, selected ? p.Accent : null);

        var pad = Ui.Scale(this, 10);
        var y = rect.Y + pad;
        if (index > 0)
        {
            var thumb = new Rectangle(rect.X + pad, y, rect.Width - pad * 2, (rect.Width - pad * 2) * 9 / 16);
            if (entry.Thumbnail is { } image)
            {
                var smoothing = g.InterpolationMode;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                try
                {
                    g.DrawImage(image, thumb);
                }
                catch (ArgumentException)
                {
                    // The thumbnail was replaced or freed while the switcher was open; show the placeholder.
                    Ui.FillRounded(g, thumb, Ui.ControlRadius, p.Card);
                    Ui.DrawGlyph(g, Glyph.Monitor, thumb, p.TextTertiary, 22f);
                }
                g.InterpolationMode = smoothing;
                Ui.FillRounded(g, thumb, Ui.ControlRadius, Color.Transparent, p.Stroke);
            }
            else
            {
                Ui.FillRounded(g, thumb, Ui.ControlRadius, p.Card, p.Stroke);
                Ui.DrawGlyph(g, Glyph.Monitor, thumb, p.TextTertiary, 22f);
            }
            y = thumb.Bottom + Ui.Scale(this, 8);
        }

        var dot = Ui.Scale(this, 8);
        var shortcut = index is > 0 and <= 9 ? $"{index}  " : "";
        var textX = rect.X + pad + (index == 0 ? Ui.Scale(this, 28) : dot + Ui.Scale(this, 8));
        if (index == 0)
        {
            Ui.DrawGlyph(g, Glyph.Home, new Rectangle(rect.X + pad, rect.Y, Ui.Scale(this, 20), rect.Height), p.Text, 12f);
            Ui.DrawText(g, entry.Title, Ui.BodyStrong, new Rectangle(textX, rect.Y + Ui.Scale(this, 8), rect.Right - textX, Ui.Scale(this, 22)), p.Text);
            Ui.DrawText(g, entry.Detail, Ui.Caption, new Rectangle(textX, rect.Y + Ui.Scale(this, 30), rect.Right - textX, Ui.Scale(this, 18)), p.TextSecondary);
            return;
        }
        Ui.FillCircle(g, new Rectangle(rect.X + pad, y + Ui.Scale(this, 7), dot, dot), entry.Status);
        Ui.DrawText(g, shortcut + entry.Title, Ui.BodyStrong, new Rectangle(textX, y, rect.Right - textX - pad, Ui.Scale(this, 22)), p.Text);
        Ui.DrawText(g, entry.Detail, Ui.Caption, new Rectangle(textX, y + Ui.Scale(this, 22), rect.Right - textX - pad, Ui.Scale(this, 18)), p.TextSecondary);
    }

    private Rectangle ListArea()
    {
        var top = Ui.Scale(this, HeaderHeightDip);
        return new Rectangle(0, top, Width, Height - top - Ui.Scale(this, FooterHeightDip));
    }

    private int RowHeight(int index)
    {
        if (index == 0)
        {
            return Ui.Scale(this, HomeRowHeightDip);
        }
        var inner = Width - Ui.Scale(this, 24) - Ui.Scale(this, 20);
        return inner * 9 / 16 + Ui.Scale(this, 70);
    }

    private IEnumerable<(int Index, Rectangle Rect)> Rows()
    {
        var area = ListArea();
        var y = area.Y - _scroll;
        for (var i = 0; i < _entries.Count; i++)
        {
            var h = RowHeight(i);
            yield return (i, new Rectangle(Ui.Scale(this, 12), y, Width - Ui.Scale(this, 24), h));
            y += h + Ui.Scale(this, 8);
        }
    }

    private int MaxScroll() => Math.Max(0, Rows().LastOrDefault().Rect.Bottom + _scroll - ListArea().Bottom);

    private void Reveal(int index)
    {
        var area = ListArea();
        var rect = Rows().FirstOrDefault(r => r.Index == index).Rect;
        if (rect.Y < area.Y) _scroll -= area.Y - rect.Y;
        else if (rect.Bottom > area.Bottom) _scroll += rect.Bottom - area.Bottom;
        _scroll = Math.Clamp(_scroll, 0, MaxScroll());
    }

    private int HitTest(Point point)
    {
        if (!ListArea().Contains(point)) return -1;
        foreach (var (index, rect) in Rows())
        {
            if (rect.Contains(point)) return index;
        }
        return -1;
    }

    private void Choose(int index)
    {
        if (index >= 0 && index < _entries.Count)
        {
            EntryChosen?.Invoke(this, _entries[index].Key);
        }
    }
}
