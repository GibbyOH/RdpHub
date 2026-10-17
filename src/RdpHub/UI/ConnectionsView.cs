using RdpHub.Core.Layout;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>Everything a card needs to draw one saved PC.</summary>
public sealed record ConnectionCard(Connection Connection, string GroupName, Reachability? Status, bool HasOpenSession);

public sealed record ConnectionSection(string? Title, IReadOnlyList<ConnectionCard> Items);

/// <summary>
/// The library view: Fluent cards, a compact list, or sortable details, all custom-drawn so they follow the
/// theme. Handles selection (click, Ctrl, Shift), keyboard navigation, scrolling and dragging PCs onto groups.
/// </summary>
public sealed partial class ConnectionsView : Control
{
    private const int DragThreshold = 6;
    private const int ScrollBarWidthDip = 12;

    private IReadOnlyList<ConnectionSection> _sections = Array.Empty<ConnectionSection>();
    private IReadOnlyList<ConnectionCard> _items = Array.Empty<ConnectionCard>();
    private LayoutResult _layout = ItemLayout.Compute(ItemLayoutMode.Cards, 1, Array.Empty<int>(), false, new LayoutMetrics());
    private readonly HashSet<Guid> _selected = new();
    private ItemLayoutMode _mode = ItemLayoutMode.Cards;
    private bool _showSectionHeaders = true;
    private int _scroll;
    private int _hover = -1;
    private int _focus = -1;
    private int _anchor = -1;
    private Point? _dragStart;

    // Rubber-band selection, in content coordinates (scroll included) so it survives auto-scrolling.
    private Point? _marqueeStart;
    private Point _marqueeEnd;
    private HashSet<Guid> _marqueeBase = new();
    private System.Windows.Forms.Timer? _autoScroll;
    private int _autoScrollStep;
    private bool _draggingThumb;
    private int _thumbGrabOffset;
    private bool _hoverScrollBar;
    private int _hoverColumn = -1;

    // A plain single click opens the item's menu, but only once the double-click time has passed without a
    // second click, so double-click still connects without the menu flashing up first.
    private System.Windows.Forms.Timer? _clickMenuTimer;
    private Point _clickMenuAt;
    private Guid _clickMenuItem;
    // WinForms raises a double-click before the second click's mouse up, so that mouse up must not schedule a menu.
    private bool _suppressClickMenu;
    private bool _plainClick;

    public ConnectionsView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Font = Ui.Body;
    }

    public event EventHandler<Connection>? ItemActivated;

    public event EventHandler? SelectionChanged;

    public event EventHandler? DeleteRequested;

    public event EventHandler? EditRequested;

    /// <summary>A details column header was clicked.</summary>
    public event EventHandler<SortField>? SortRequested;

    /// <summary>When off (online checks disabled), cards show the group instead of an online dot.</summary>
    public bool ShowStatus { get; set; } = true;

    public string EmptyTitle { get; set; } = "No PCs here";

    public string EmptyDetail { get; set; } = "";

    public SortField SortField { get; set; }

    public SortDirection SortDirection { get; set; }

    public ItemLayoutMode Mode
    {
        get => _mode;
        set { _mode = value; _scroll = 0; Relayout(); }
    }

    public bool ShowSectionHeaders
    {
        get => _showSectionHeaders;
        set { _showSectionHeaders = value; Relayout(); }
    }

    public IReadOnlyList<Connection> SelectedConnections =>
        _items.Where(i => _selected.Contains(i.Connection.Id)).Select(i => i.Connection).ToArray();

    public int ItemCount => _items.Count;

    /// <summary>Replaces the content, keeping the selection for items that are still present.</summary>
    public void SetSections(IReadOnlyList<ConnectionSection> sections)
    {
        var focusedId = _focus >= 0 && _focus < _items.Count ? _items[_focus].Connection.Id : (Guid?)null;
        _sections = sections;
        _items = sections.SelectMany(s => s.Items).ToArray();
        var present = _items.Select(i => i.Connection.Id).ToHashSet();
        _selected.IntersectWith(present);
        _focus = focusedId is { } id ? IndexOf(id) : -1;
        _anchor = Math.Min(_anchor, _items.Count - 1);
        _hover = -1;
        Relayout();
    }

    public void SelectFirst()
    {
        if (_items.Count > 0)
        {
            SelectOnly(0);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Relayout();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Relayout();
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Home or Keys.End
            or Keys.PageUp or Keys.PageDown or Keys.Enter
        || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        CancelClickMenu();
        NavigationKey? nav = e.KeyCode switch
        {
            Keys.Up => _mode == ItemLayoutMode.Cards ? NavigationKey.Up : NavigationKey.Left,
            Keys.Down => _mode == ItemLayoutMode.Cards ? NavigationKey.Down : NavigationKey.Right,
            Keys.Left => NavigationKey.Left,
            Keys.Right => NavigationKey.Right,
            Keys.Home => NavigationKey.Home,
            Keys.End => NavigationKey.End,
            Keys.PageUp => NavigationKey.PageUp,
            Keys.PageDown => NavigationKey.PageDown,
            _ => null,
        };
        if (nav is { } key)
        {
            var next = ItemLayout.Navigate(_layout, _focus, key, ClientSize.Height);
            if (next >= 0)
            {
                if (e.Shift) SelectRange(next); else SelectOnly(next);
            }
            e.Handled = true;
            return;
        }

        switch (e.KeyCode)
        {
            case Keys.Enter when _focus >= 0:
                ItemActivated?.Invoke(this, _items[_focus].Connection);
                e.Handled = true;
                break;
            case Keys.A when e.Control:
                _selected.UnionWith(_items.Select(i => i.Connection.Id));
                Invalidate();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
            case Keys.Delete:
                DeleteRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
            case Keys.F2:
                EditRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        CancelClickMenu();
        ScrollTo(_scroll - e.Delta / 120 * Ui.Scale(this, 64));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        CancelClickMenu(); // A second click (or any other) cancels a pending click menu.
        _suppressClickMenu = false;
        _plainClick = ModifierKeys == Keys.None;
        if (e.Button == MouseButtons.Left && ThumbRect() is { } thumb && ScrollBarRect().Contains(e.Location))
        {
            _draggingThumb = true;
            _thumbGrabOffset = thumb.Contains(e.Location) ? e.Y - thumb.Y : thumb.Height / 2;
            DragThumb(e.Y);
            return;
        }
        if (_mode == ItemLayoutMode.Details && e.Y < _layout.ContentTop)
        {
            HeaderClick(e.X);
            return;
        }

        var index = HitTest(e.Location);
        if (index < 0)
        {
            if (e.Button == MouseButtons.Left)
            {
                BeginMarquee(e.Location);
            }
            return;
        }
        if (e.Button == MouseButtons.Right)
        {
            if (!_selected.Contains(_items[index].Connection.Id)) SelectOnly(index);
            return;
        }
        if (ModifierKeys.HasFlag(Keys.Control)) Toggle(index);
        else if (ModifierKeys.HasFlag(Keys.Shift)) SelectRange(index);
        else if (!_selected.Contains(_items[index].Connection.Id)) SelectOnly(index);
        _dragStart = e.Location;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_marqueeStart is not null)
        {
            EndMarquee();
            return;
        }
        if (_draggingThumb)
        {
            _draggingThumb = false;
            return;
        }
        // A plain click on one of several selected items narrows the selection to it.
        if (_dragStart is not null && ModifierKeys == Keys.None && HitTest(e.Location) is var index and >= 0)
        {
            if (_selected.Count > 1) SelectOnly(index);
            if (e.Button == MouseButtons.Left && _plainClick && !_suppressClickMenu) ScheduleClickMenu(e.Location, index);
        }
        _dragStart = null;
    }

    private void ScheduleClickMenu(Point at, int index)
    {
        if (ContextMenuStrip is null)
        {
            return;
        }
        _clickMenuAt = at;
        _clickMenuItem = _items[index].Connection.Id;
        if (_clickMenuTimer is null)
        {
            _clickMenuTimer = new System.Windows.Forms.Timer();
            _clickMenuTimer.Tick += (_, _) =>
            {
                _clickMenuTimer.Stop();
                // Only if nothing happened meanwhile: still focused, and the same card is still under the click.
                var still = HitTest(_clickMenuAt);
                if (!IsDisposed && Visible && Focused && still >= 0 && _items[still].Connection.Id == _clickMenuItem)
                {
                    ContextMenuStrip?.Show(this, _clickMenuAt);
                }
            };
        }
        _clickMenuTimer.Interval = SystemInformation.DoubleClickTime;
        _clickMenuTimer.Stop();
        _clickMenuTimer.Start();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_marqueeStart is not null)
        {
            UpdateMarquee(e.Location);
            return;
        }
        if (_draggingThumb)
        {
            DragThumb(e.Y);
            return;
        }
        if (_dragStart is { } start && e.Button == MouseButtons.Left
            && (Math.Abs(e.X - start.X) > DragThreshold || Math.Abs(e.Y - start.Y) > DragThreshold))
        {
            _dragStart = null;
            var ids = SelectedConnections.Select(c => c.Id).ToArray();
            if (ids.Length > 0)
            {
                DoDragDrop(ids, DragDropEffects.Move);
            }
            return;
        }

        var hover = HitTest(e.Location);
        var overBar = ScrollBarRect().Contains(e.Location) && ThumbRect() is not null;
        var column = _mode == ItemLayoutMode.Details && e.Y < _layout.ContentTop ? ColumnAt(e.X) : -1;
        if (hover != _hover || overBar != _hoverScrollBar || column != _hoverColumn)
        {
            _hover = hover;
            _hoverScrollBar = overBar;
            _hoverColumn = column;
            Cursor = hover >= 0 || column >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        _hoverScrollBar = false;
        _hoverColumn = -1;
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        CancelClickMenu();
        _suppressClickMenu = true;
        var index = HitTest(e.Location);
        if (e.Button == MouseButtons.Left && index >= 0)
        {
            ItemActivated?.Invoke(this, _items[index].Connection);
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }

    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); CancelClickMenu(); Invalidate(); }

    private void CancelClickMenu() => _clickMenuTimer?.Stop();

    private void BeginMarquee(Point client)
    {
        _marqueeStart = new Point(client.X, client.Y + _scroll);
        _marqueeEnd = _marqueeStart.Value;
        // Ctrl keeps what was already selected; a plain drag starts a fresh selection.
        _marqueeBase = ModifierKeys.HasFlag(Keys.Control) ? new HashSet<Guid>(_selected) : new HashSet<Guid>();
        if (!ModifierKeys.HasFlag(Keys.Control))
        {
            ClearSelection();
        }
        Capture = true;
    }

    private void UpdateMarquee(Point client)
    {
        var y = Math.Clamp(client.Y, _layout.ContentTop, ClientSize.Height);
        _marqueeEnd = new Point(Math.Clamp(client.X, 0, ClientSize.Width), y + _scroll);

        // Dragging past the top or bottom edge scrolls the view, faster the further out the pointer is.
        var edge = Ui.Scale(this, 24);
        _autoScrollStep = client.Y < _layout.ContentTop + edge ? -Math.Max(4, _layout.ContentTop + edge - client.Y)
            : client.Y > ClientSize.Height - edge ? Math.Max(4, client.Y - (ClientSize.Height - edge))
            : 0;
        if (_autoScrollStep != 0)
        {
            _autoScroll ??= CreateAutoScrollTimer();
            _autoScroll.Start();
        }
        else
        {
            _autoScroll?.Stop();
        }
        ApplyMarqueeSelection();
    }

    private System.Windows.Forms.Timer CreateAutoScrollTimer()
    {
        var timer = new System.Windows.Forms.Timer { Interval = 30 };
        timer.Tick += (_, _) =>
        {
            if (_marqueeStart is null)
            {
                timer.Stop();
                return;
            }
            var before = _scroll;
            ScrollTo(_scroll + _autoScrollStep);
            _marqueeEnd = new Point(_marqueeEnd.X, _marqueeEnd.Y + (_scroll - before));
            ApplyMarqueeSelection();
        };
        return timer;
    }

    private void ApplyMarqueeSelection()
    {
        if (_marqueeStart is not { } start)
        {
            return;
        }
        var band = MarqueeRect(start, _marqueeEnd);
        _selected.Clear();
        _selected.UnionWith(_marqueeBase);
        var last = -1;
        for (var i = 0; i < _items.Count; i++)
        {
            var r = _layout.Items[i];
            if (band.IntersectsWith(new Rectangle(r.X, r.Y, r.Width, r.Height)))
            {
                _selected.Add(_items[i].Connection.Id);
                last = i;
            }
        }
        if (last >= 0)
        {
            _focus = last;
            _anchor = last;
        }
        Invalidate();
    }

    private void EndMarquee()
    {
        _autoScroll?.Stop();
        _marqueeStart = null;
        Capture = false;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Rectangle MarqueeRect(Point a, Point b) =>
        Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        // Losing capture mid-drag (Alt+Tab, a dialog) ends the band instead of leaving it stuck.
        if (_marqueeStart is not null && !Capture)
        {
            EndMarquee();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _autoScroll?.Dispose();
            _clickMenuTimer?.Dispose();
        }
        base.Dispose(disposing);
    }

    private int IndexOf(Guid id)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i].Connection.Id == id) return i;
        }
        return -1;
    }

    private int HitTest(Point client)
    {
        if (_mode == ItemLayoutMode.Details && client.Y < _layout.ContentTop)
        {
            return -1;
        }
        return ItemLayout.HitTest(_layout, client.X, client.Y + _scroll);
    }

    private void SelectOnly(int index)
    {
        _selected.Clear();
        _selected.Add(_items[index].Connection.Id);
        _focus = index;
        _anchor = index;
        Reveal(index);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Toggle(int index)
    {
        var id = _items[index].Connection.Id;
        if (!_selected.Remove(id)) _selected.Add(id);
        _focus = index;
        _anchor = index;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectRange(int index)
    {
        var from = _anchor < 0 ? index : _anchor;
        _selected.Clear();
        for (var i = Math.Min(from, index); i <= Math.Max(from, index); i++)
        {
            _selected.Add(_items[i].Connection.Id);
        }
        _focus = index;
        Reveal(index);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearSelection()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        _focus = -1;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Reveal(int index)
    {
        ScrollTo(ItemLayout.ScrollToReveal(_layout, index, _scroll, ClientSize.Height));
        Invalidate();
    }

    private void ScrollTo(int value)
    {
        var clamped = Math.Clamp(value, 0, ItemLayout.MaxScroll(_layout, ClientSize.Height));
        if (clamped != _scroll)
        {
            _scroll = clamped;
            Invalidate();
        }
    }

    private void Relayout()
    {
        var metrics = new LayoutMetrics().Scale(DeviceDpi / 96.0);
        var width = ClientSize.Width - Ui.Scale(this, ScrollBarWidthDip) / 2;
        _layout = ItemLayout.Compute(_mode, Math.Max(1, width), _sections.Select(s => s.Items.Count).ToArray(), _showSectionHeaders, metrics);
        _scroll = Math.Clamp(_scroll, 0, ItemLayout.MaxScroll(_layout, ClientSize.Height));
        Invalidate();
    }

    private Rectangle ScrollBarRect()
    {
        var width = Ui.Scale(this, ScrollBarWidthDip);
        return new Rectangle(ClientSize.Width - width, _layout.ContentTop, width, ClientSize.Height - _layout.ContentTop);
    }

    private Rectangle? ThumbRect()
    {
        var max = ItemLayout.MaxScroll(_layout, ClientSize.Height);
        if (max <= 0)
        {
            return null;
        }
        var track = ScrollBarRect();
        var visible = (double)ClientSize.Height / _layout.TotalHeight;
        var height = Math.Max(Ui.Scale(this, 32), (int)(track.Height * visible));
        var y = track.Y + (int)((track.Height - height) * (_scroll / (double)max));
        return new Rectangle(track.X, y, track.Width, height);
    }

    private void DragThumb(int mouseY)
    {
        if (ThumbRect() is not { } thumb) return;
        var track = ScrollBarRect();
        var range = Math.Max(1, track.Height - thumb.Height);
        var fraction = (mouseY - _thumbGrabOffset - track.Y) / (double)range;
        ScrollTo((int)(fraction * ItemLayout.MaxScroll(_layout, ClientSize.Height)));
    }
}
