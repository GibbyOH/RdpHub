namespace RdpHub.Core.Layout;

public readonly record struct LayoutRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public int CenterX => X + Width / 2;

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
}

public enum ItemLayoutMode
{
    Cards,
    List,
    Details,
}

public enum NavigationKey
{
    Up,
    Down,
    Left,
    Right,
    Home,
    End,
    PageUp,
    PageDown,
}

/// <summary>Sizes in device-independent pixels; the view scales them for the monitor's DPI.</summary>
public sealed record LayoutMetrics(
    int CardMinWidth = 264,
    int CardHeight = 108,
    int ListRowHeight = 52,
    int DetailsRowHeight = 36,
    int SectionHeaderHeight = 40,
    int ColumnHeaderHeight = 34,
    int Gap = 8,
    int Padding = 16)
{
    public LayoutMetrics Scale(double factor)
    {
        int S(int value) => (int)Math.Round(value * factor);
        return new(S(CardMinWidth), S(CardHeight), S(ListRowHeight), S(DetailsRowHeight),
            S(SectionHeaderHeight), S(ColumnHeaderHeight), S(Gap), S(Padding));
    }
}

public sealed record SectionHeader(int SectionIndex, LayoutRect Rect);

/// <param name="ContentTop">Y where scrolling content begins (below the details column header, if any).</param>
public sealed record LayoutResult(
    ItemLayoutMode Mode,
    IReadOnlyList<LayoutRect> Items,
    IReadOnlyList<SectionHeader> Headers,
    int Columns,
    int ContentTop,
    int TotalHeight);

/// <summary>Positions items for the three library views and handles hit-testing and arrow-key movement.</summary>
public static class ItemLayout
{
    /// <param name="sectionSizes">Item count per section, in order; items are numbered across sections.</param>
    public static LayoutResult Compute(
        ItemLayoutMode mode, int viewportWidth, IReadOnlyList<int> sectionSizes, bool showSectionHeaders, LayoutMetrics m)
    {
        var contentTop = mode == ItemLayoutMode.Details ? m.ColumnHeaderHeight : 0;
        var available = Math.Max(1, viewportWidth - 2 * m.Padding);
        var columns = mode == ItemLayoutMode.Cards ? Math.Max(1, (available + m.Gap) / (m.CardMinWidth + m.Gap)) : 1;
        var itemWidth = mode == ItemLayoutMode.Cards ? (available - (columns - 1) * m.Gap) / columns : available;
        var itemHeight = mode switch
        {
            ItemLayoutMode.Cards => m.CardHeight,
            ItemLayoutMode.List => m.ListRowHeight,
            _ => m.DetailsRowHeight,
        };
        // Rows in list and details sit flush; cards have gaps on both axes.
        var rowGap = mode == ItemLayoutMode.Cards ? m.Gap : 0;

        var items = new List<LayoutRect>();
        var headers = new List<SectionHeader>();
        var y = contentTop + (mode == ItemLayoutMode.Details ? 4 : m.Padding / 2);

        for (var section = 0; section < sectionSizes.Count; section++)
        {
            var count = sectionSizes[section];
            if (count == 0)
            {
                continue;
            }
            if (showSectionHeaders)
            {
                headers.Add(new SectionHeader(section, new LayoutRect(m.Padding, y, available, m.SectionHeaderHeight)));
                y += m.SectionHeaderHeight;
            }
            for (var i = 0; i < count; i++)
            {
                var column = i % columns;
                var row = i / columns;
                items.Add(new LayoutRect(m.Padding + column * (itemWidth + m.Gap), y + row * (itemHeight + rowGap), itemWidth, itemHeight));
            }
            var rows = (count + columns - 1) / columns;
            y += rows * (itemHeight + rowGap) - rowGap + m.Gap * 2;
        }

        return new LayoutResult(mode, items, headers, columns, contentTop, y + m.Padding);
    }

    /// <summary>Index of the item under a point in content coordinates, or -1.</summary>
    public static int HitTest(LayoutResult layout, int x, int y)
    {
        for (var i = 0; i < layout.Items.Count; i++)
        {
            if (layout.Items[i].Contains(x, y))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>The item a navigation key moves to from <paramref name="current"/> (-1 = nothing selected yet).</summary>
    public static int Navigate(LayoutResult layout, int current, NavigationKey key, int viewportHeight)
    {
        var count = layout.Items.Count;
        if (count == 0)
        {
            return -1;
        }
        if (current < 0 || current >= count)
        {
            return key is NavigationKey.End ? count - 1 : 0;
        }

        return key switch
        {
            NavigationKey.Home => 0,
            NavigationKey.End => count - 1,
            NavigationKey.Left => Math.Max(0, current - 1),
            NavigationKey.Right => Math.Min(count - 1, current + 1),
            NavigationKey.Up => Vertical(layout, current, up: true),
            NavigationKey.Down => Vertical(layout, current, up: false),
            NavigationKey.PageUp => Repeat(layout, current, up: true, Steps(layout, current, viewportHeight)),
            NavigationKey.PageDown => Repeat(layout, current, up: false, Steps(layout, current, viewportHeight)),
            _ => current,
        };
    }

    /// <summary>Scroll offset that brings an item fully into view, given the current offset.</summary>
    public static int ScrollToReveal(LayoutResult layout, int index, int scrollOffset, int viewportHeight)
    {
        if (index < 0 || index >= layout.Items.Count)
        {
            return scrollOffset;
        }
        var item = layout.Items[index];
        var visibleTop = scrollOffset + layout.ContentTop;
        if (item.Y < visibleTop)
        {
            return Math.Max(0, item.Y - layout.ContentTop - 8);
        }
        if (item.Bottom > scrollOffset + viewportHeight)
        {
            return item.Bottom - viewportHeight + 8;
        }
        return scrollOffset;
    }

    public static int MaxScroll(LayoutResult layout, int viewportHeight) => Math.Max(0, layout.TotalHeight - viewportHeight);

    /// <summary>Nearest item in the closest row above or below, so arrows behave across section headers.</summary>
    private static int Vertical(LayoutResult layout, int current, bool up)
    {
        var origin = layout.Items[current];
        var best = current;
        var bestRowDistance = int.MaxValue;
        var bestColumnDistance = int.MaxValue;
        for (var i = 0; i < layout.Items.Count; i++)
        {
            var candidate = layout.Items[i];
            var rowDistance = up ? origin.Y - candidate.Y : candidate.Y - origin.Y;
            if (rowDistance <= 0)
            {
                continue;
            }
            var columnDistance = Math.Abs(candidate.CenterX - origin.CenterX);
            if (rowDistance < bestRowDistance || (rowDistance == bestRowDistance && columnDistance < bestColumnDistance))
            {
                best = i;
                bestRowDistance = rowDistance;
                bestColumnDistance = columnDistance;
            }
        }
        return best;
    }

    private static int Steps(LayoutResult layout, int current, int viewportHeight) =>
        Math.Max(1, viewportHeight / Math.Max(1, layout.Items[current].Height + 8) - 1);

    private static int Repeat(LayoutResult layout, int current, bool up, int steps)
    {
        for (var i = 0; i < steps; i++)
        {
            var next = Vertical(layout, current, up);
            if (next == current)
            {
                break;
            }
            current = next;
        }
        return current;
    }
}
