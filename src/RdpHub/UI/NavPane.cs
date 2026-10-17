using RdpHub.UI.Fluent;

namespace RdpHub.UI;

public enum NavEntryKind
{
    Item,
    Header,
    Separator,
}

/// <param name="Key">Stable id the owner uses to identify the entry (for example a serialized group filter).</param>
public sealed record NavEntry(string Key, NavEntryKind Kind, string Text = "", string? Glyph = null, int? Count = null, bool AcceptsDrop = false)
{
    public static NavEntry Separator(string key) => new(key, NavEntryKind.Separator);

    public static NavEntry Header(string key, string text) => new(key, NavEntryKind.Header, text);
}

/// <summary>
/// Windows 11 style navigation pane: app header, selectable entries with icons and counts, section headers
/// with an optional "+" action, and footer entries pinned to the bottom (Settings).
/// </summary>
public sealed class NavPane : Control
{
    private const int ItemHeightDip = 36;
    private const int HeaderHeightDip = 36;
    private const int SeparatorHeightDip = 13;
    private const int AppHeaderHeightDip = 56;

    private IReadOnlyList<NavEntry> _entries = Array.Empty<NavEntry>();
    private IReadOnlyList<NavEntry> _footer = Array.Empty<NavEntry>();
    private string? _selectedKey;
    private string? _hoverKey;
    private string? _dropKey;
    private bool _hoverHeaderAction;
    private int _scroll;

    public NavPane()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Font = Ui.Body;
        AllowDrop = true;
        TabStop = true;
    }

    public event EventHandler<string>? SelectionChanged;

    /// <summary>The "+" on a section header was clicked; the argument is the header's key.</summary>
    public event EventHandler<string>? HeaderActionClicked;

    /// <summary>Header that shows a "+" action button, if any.</summary>
    public string? HeaderWithAction { get; set; }

    public string AppTitle { get; set; } = "RDP Hub";

    public string? SelectedKey => _selectedKey;

    public void SetEntries(IReadOnlyList<NavEntry> entries, IReadOnlyList<NavEntry> footer, string? selectedKey)
    {
        _entries = entries;
        _footer = footer;
        _selectedKey = selectedKey;
        ClampScroll();
        Invalidate();
    }

    /// <summary>The selectable entry under a client point (used for context menus and drag targets).</summary>
    public NavEntry? EntryAt(Point client)
    {
        foreach (var (entry, rect) in EntryRects())
        {
            if (entry.Kind == NavEntryKind.Item && rect.Contains(client))
            {
                return entry;
            }
        }
        return null;
    }

    /// <summary>Highlights a drop target while something is dragged over the pane.</summary>
    public void SetDropTarget(string? key)
    {
        if (_dropKey != key)
        {
            _dropKey = key;
            Invalidate();
        }
    }

    public void Select(string key)
    {
        if (_selectedKey == key)
        {
            return;
        }
        _selectedKey = key;
        Invalidate();
        SelectionChanged?.Invoke(this, key);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hover = EntryAt(e.Location)?.Key;
        var onAction = HeaderActionRect() is { } action && action.Contains(e.Location);
        if (hover != _hoverKey || onAction != _hoverHeaderAction)
        {
            _hoverKey = hover;
            _hoverHeaderAction = onAction;
            Cursor = hover is not null || onAction ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverKey = null;
        _hoverHeaderAction = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left && HeaderActionRect() is { } action && action.Contains(e.Location) && HeaderWithAction is { } key)
        {
            HeaderActionClicked?.Invoke(this, key);
            return;
        }
        // Right-click selects too, so a context menu acts on what was clicked.
        if (EntryAt(e.Location) is { } entry)
        {
            Select(entry.Key);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _scroll -= e.Delta / 120 * Ui.Scale(this, ItemHeightDip);
        ClampScroll();
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is not (Keys.Up or Keys.Down))
        {
            return;
        }
        var selectable = _entries.Concat(_footer).Where(x => x.Kind == NavEntryKind.Item).ToList();
        if (selectable.Count > 0)
        {
            var index = selectable.FindIndex(x => x.Key == _selectedKey);
            var next = Math.Clamp(index + (e.KeyCode == Keys.Down ? 1 : -1), 0, selectable.Count - 1);
            Select(selectable[next].Key);
        }
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }

    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ClampScroll();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(p.Base);

        // App header.
        var header = new Rectangle(0, 0, Width, Ui.Scale(this, AppHeaderHeightDip));
        Ui.DrawGlyph(g, Glyph.Monitor, new Rectangle(Ui.Scale(this, 14), 0, Ui.Scale(this, 28), header.Height), p.Accent, 14f);
        Ui.DrawText(g, AppTitle, Ui.BodyStrong, new Rectangle(Ui.Scale(this, 50), 0, Width - Ui.Scale(this, 50), header.Height), p.Text);

        foreach (var (entry, rect) in EntryRects())
        {
            var clip = entry.Kind != NavEntryKind.Item || _footer.Contains(entry) ? rect : Rectangle.Intersect(rect, ScrollArea());
            if (clip.Height <= 0)
            {
                continue;
            }
            switch (entry.Kind)
            {
                case NavEntryKind.Separator:
                    using (var pen = new Pen(p.Divider))
                    {
                        g.DrawLine(pen, rect.X + Ui.Scale(this, 12), rect.Y + rect.Height / 2, rect.Right - Ui.Scale(this, 12), rect.Y + rect.Height / 2);
                    }
                    break;
                case NavEntryKind.Header:
                    DrawHeader(g, entry, rect, p);
                    break;
                default:
                    DrawItem(g, entry, rect, p);
                    break;
            }
        }
    }

    private void DrawHeader(Graphics g, NavEntry entry, Rectangle rect, Palette p)
    {
        Ui.DrawText(g, entry.Text, Ui.Caption, new Rectangle(rect.X + Ui.Scale(this, 16), rect.Y, rect.Width - Ui.Scale(this, 56), rect.Height), p.TextSecondary);
        if (entry.Key == HeaderWithAction && HeaderActionRect() is { } action)
        {
            if (_hoverHeaderAction)
            {
                Ui.FillRounded(g, action, Ui.ControlRadius, Ui.Blend(p.Subtle, p.Base));
            }
            Ui.DrawGlyph(g, Glyph.Add, action, p.TextSecondary, 9f);
        }
    }

    private void DrawItem(Graphics g, NavEntry entry, Rectangle rect, Palette p)
    {
        var selected = entry.Key == _selectedKey;
        var hover = entry.Key == _hoverKey || entry.Key == _dropKey;
        var pill = Rectangle.Inflate(rect, -Ui.Scale(this, 6), -Ui.Scale(this, 2));
        if (selected || hover)
        {
            var fill = entry.Key == _dropKey ? p.AccentSoft : selected ? p.Subtle : Color.FromArgb(p.Subtle.A / 2, p.Subtle);
            Ui.FillRounded(g, pill, Ui.ControlRadius, Ui.Blend(fill, p.Base));
        }
        if (selected)
        {
            // The Fluent selection indicator: a short accent bar on the left edge.
            var bar = new Rectangle(pill.X, pill.Y + pill.Height / 2 - Ui.Scale(this, 8), Ui.Scale(this, 3), Ui.Scale(this, 16));
            Ui.FillRounded(g, bar, 2, p.Accent);
        }
        if (selected && Focused)
        {
            Ui.FillRounded(g, pill, Ui.ControlRadius, Color.Transparent, p.StrokeStrong);
        }

        var x = pill.X + Ui.Scale(this, 12);
        if (entry.Glyph is not null)
        {
            Ui.DrawGlyph(g, entry.Glyph, new Rectangle(x, pill.Y, Ui.Scale(this, 20), pill.Height), p.Text, 11f);
            x += Ui.Scale(this, 32);
        }
        var countWidth = entry.Count is null ? 0 : Ui.Scale(this, 40);
        Ui.DrawText(g, entry.Text, Font, new Rectangle(x, pill.Y, pill.Right - x - countWidth - Ui.Scale(this, 8), pill.Height), p.Text);
        if (entry.Count is { } count)
        {
            Ui.DrawText(g, count.ToString(), Ui.Caption, new Rectangle(pill.Right - countWidth - Ui.Scale(this, 10), pill.Y, countWidth, pill.Height),
                p.TextTertiary, TextFormatFlags.Right);
        }
    }

    private Rectangle ScrollArea()
    {
        var top = Ui.Scale(this, AppHeaderHeightDip);
        return new Rectangle(0, top, Width, Height - top - FooterHeight());
    }

    private int FooterHeight() => _footer.Sum(EntryHeight) + (_footer.Count > 0 ? Ui.Scale(this, 8) : 0);

    private int EntryHeight(NavEntry entry) => Ui.Scale(this, entry.Kind switch
    {
        NavEntryKind.Header => HeaderHeightDip,
        NavEntryKind.Separator => SeparatorHeightDip,
        _ => ItemHeightDip,
    });

    private IEnumerable<(NavEntry Entry, Rectangle Rect)> EntryRects()
    {
        var area = ScrollArea();
        var y = area.Y - _scroll;
        foreach (var entry in _entries)
        {
            var h = EntryHeight(entry);
            if (y + h > area.Y && y < area.Bottom)
            {
                yield return (entry, new Rectangle(0, y, Width, h));
            }
            y += h;
        }
        var footerY = ClientSize.Height - FooterHeight() + Ui.Scale(this, 4);
        foreach (var entry in _footer)
        {
            var h = EntryHeight(entry);
            yield return (entry, new Rectangle(0, footerY, Width, h));
            footerY += h;
        }
    }

    private Rectangle? HeaderActionRect()
    {
        foreach (var (entry, rect) in EntryRects())
        {
            if (entry.Kind == NavEntryKind.Header && entry.Key == HeaderWithAction)
            {
                var size = Ui.Scale(this, 28);
                return new Rectangle(rect.Right - size - Ui.Scale(this, 10), rect.Y + (rect.Height - size) / 2, size, size);
            }
        }
        return null;
    }

    private void ClampScroll()
    {
        var content = _entries.Sum(EntryHeight);
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, content - ScrollArea().Height));
    }
}
