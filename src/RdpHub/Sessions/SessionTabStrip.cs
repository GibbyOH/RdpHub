using RdpHub.UI.Fluent;

namespace RdpHub.Sessions;

/// <summary>
/// Windows 11 style tab strip: the selected tab merges into the content below it, others are flat with a
/// hover tint. A fixed "Home" tab comes first, then one closable tab per session.
/// </summary>
public sealed class SessionTabStrip : Control
{
    private const int HeightDip = 40;
    private const int MaxTabWidthDip = 220;
    private const int MinTabWidthDip = 110;

    private readonly List<Tab> _tabs = new();
    private object _selected;
    private object? _hover;
    private object? _hoverClose;

    public SessionTabStrip(object homeKey)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Top;
        Height = Ui.Scale(this, HeightDip);
        Font = Ui.Body;
        _selected = homeKey;
        _tabs.Add(new Tab(homeKey, "Home", Glyph.Home, Closable: false, Status: null));
    }

    public event EventHandler<object>? TabClicked;

    public event EventHandler<object>? TabCloseClicked;

    public void AddTab(object key, string title, bool closable = true)
    {
        _tabs.Add(new Tab(key, title, null, closable, Ui.P.TextTertiary));
        Invalidate();
    }

    public void RemoveTab(object key)
    {
        _tabs.RemoveAll(t => Equals(t.Key, key));
        Invalidate();
    }

    public void SetSelected(object key)
    {
        _selected = key;
        Invalidate();
    }

    public void SetTitle(object key, string title)
    {
        var index = _tabs.FindIndex(t => Equals(t.Key, key));
        if (index >= 0)
        {
            _tabs[index] = _tabs[index] with { Title = title };
            Invalidate();
        }
    }

    public string? TitleOf(object key) => _tabs.Find(t => Equals(t.Key, key))?.Title;

    public void SetStatus(object key, Color color)
    {
        var index = _tabs.FindIndex(t => Equals(t.Key, key));
        if (index >= 0)
        {
            _tabs[index] = _tabs[index] with { Status = color };
            Invalidate();
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = Ui.Scale(this, HeightDip);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var (tab, close) = HitTest(e.Location);
        if (!Equals(tab, _hover) || !Equals(close, _hoverClose))
        {
            _hover = tab;
            _hoverClose = close;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        _hoverClose = null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var (tab, close) = HitTest(e.Location);
        if (tab is null)
        {
            return;
        }
        var closable = _tabs.First(t => Equals(t.Key, tab)).Closable;
        if ((close is not null || e.Button == MouseButtons.Middle) && closable)
        {
            TabCloseClicked?.Invoke(this, tab);
        }
        else if (e.Button == MouseButtons.Left)
        {
            TabClicked?.Invoke(this, tab);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(p.Base);
        foreach (var (tab, tabRect) in Arrange())
        {
            var rect = tabRect;
            var selected = Equals(tab.Key, _selected);
            var hover = Equals(tab.Key, _hover);
            var pill = new Rectangle(rect.X + 2, rect.Y + Ui.Scale(this, 2), rect.Width - 4, rect.Height - Ui.Scale(this, 8));
            if (selected || hover)
            {
                var tint = selected ? Color.FromArgb(Math.Min(255, p.Subtle.A * 2), p.Subtle) : p.Subtle;
                Ui.FillRounded(g, pill, Ui.ControlRadius, Ui.Blend(tint, p.Base));
            }
            if (selected)
            {
                var bar = new Rectangle(pill.X + pill.Width / 2 - Ui.Scale(this, 8), pill.Bottom - Ui.Scale(this, 3), Ui.Scale(this, 16), Ui.Scale(this, 3));
                Ui.FillRounded(g, bar, 1, p.Accent);
            }
            rect = pill;

            var x = rect.X + Ui.Scale(this, 12);
            if (tab.Glyph is not null)
            {
                Ui.DrawGlyph(g, tab.Glyph, new Rectangle(x, rect.Y, Ui.Scale(this, 16), rect.Height), p.Text, 10f);
                x += Ui.Scale(this, 24);
            }
            else if (tab.Status is { } status)
            {
                var d = Ui.Scale(this, 8);
                Ui.FillCircle(g, new Rectangle(x, rect.Y + (rect.Height - d) / 2, d, d), status);
                x += Ui.Scale(this, 16);
            }
            var closeWidth = tab.Closable ? Ui.Scale(this, 28) : 0;
            Ui.DrawText(g, tab.Title, selected ? Ui.BodyStrong : Ui.Body, new Rectangle(x, rect.Y, rect.Right - x - closeWidth - 4, rect.Height),
                selected ? p.Text : p.TextSecondary);
            if (tab.Closable && (selected || hover))
            {
                var close = CloseRect(rect);
                if (Equals(_hoverClose, tab.Key))
                {
                    Ui.FillRounded(g, close, Ui.ControlRadius, Ui.Blend(p.Subtle, p.Base));
                }
                Ui.DrawGlyph(g, Glyph.Close, close, p.TextSecondary, 8f);
            }
        }
    }

    private IEnumerable<(Tab Tab, Rectangle Rect)> Arrange()
    {
        var top = Ui.Scale(this, 6);
        var x = Ui.Scale(this, 8);
        var available = Width - x * 2;
        var widths = _tabs.Select(PreferredWidth).ToArray();
        var total = widths.Sum();
        if (total > available && _tabs.Count > 1)
        {
            // Shrink session tabs evenly (never below a readable minimum) when space runs out.
            var fixedWidth = widths[0];
            var each = Math.Max(Ui.Scale(this, MinTabWidthDip), (available - fixedWidth) / (_tabs.Count - 1));
            for (var i = 1; i < widths.Length; i++) widths[i] = Math.Min(widths[i], each);
        }
        for (var i = 0; i < _tabs.Count; i++)
        {
            yield return (_tabs[i], new Rectangle(x, top, widths[i], Height - top));
            x += widths[i] + Ui.Scale(this, 2);
        }
    }

    private int PreferredWidth(Tab tab)
    {
        var text = TextRenderer.MeasureText(tab.Title, Ui.BodyStrong).Width;
        var extra = Ui.Scale(this, 24) + Ui.Scale(this, 20) + (tab.Closable ? Ui.Scale(this, 28) : 0);
        return Math.Min(Ui.Scale(this, MaxTabWidthDip), text + extra);
    }

    private Rectangle CloseRect(Rectangle tab)
    {
        var size = Ui.Scale(this, 24);
        return new Rectangle(tab.Right - size - Ui.Scale(this, 6), tab.Y + (tab.Height - size) / 2, size, size);
    }

    private (object? Tab, object? Close) HitTest(Point point)
    {
        foreach (var (tab, rect) in Arrange())
        {
            if (rect.Contains(point))
            {
                return (tab.Key, tab.Closable && CloseRect(rect).Contains(point) ? tab.Key : null);
            }
        }
        return (null, null);
    }

    private sealed record Tab(object Key, string Title, string? Glyph, bool Closable, Color? Status);
}
