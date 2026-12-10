using RdpHub.Core.Layout;
using RdpHub.Core.Models;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

public sealed partial class ConnectionsView
{
    private static readonly (string Title, float Weight, SortField? Sort)[] Columns =
    {
        ("Name", 0.28f, SortField.Name),
        ("PC name / IP", 0.26f, SortField.Host),
        ("Group", 0.16f, SortField.Group),
        ("Status", 0.15f, null),
        ("Last connected", 0.15f, SortField.LastConnected),
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(p.Layer);

        if (_items.Count == 0)
        {
            DrawEmptyState(g, p);
            return;
        }

        var viewTop = _scroll + _layout.ContentTop;
        var viewBottom = _scroll + ClientSize.Height;
        g.TranslateTransform(0, -_scroll);
        foreach (var header in _layout.Headers)
        {
            if (header.Rect.Bottom >= viewTop && header.Rect.Y <= viewBottom)
            {
                DrawSectionHeader(g, p, header);
            }
        }
        for (var i = 0; i < _items.Count; i++)
        {
            var r = _layout.Items[i];
            if (r.Bottom < viewTop || r.Y > viewBottom)
            {
                continue;
            }
            var rect = new Rectangle(r.X, r.Y, r.Width, r.Height);
            var state = new ItemState(_selected.Contains(_items[i].Connection.Id), i == _hover, i == _focus && Focused);
            switch (_mode)
            {
                case ItemLayoutMode.Cards: DrawCard(g, p, _items[i], rect, state); break;
                case ItemLayoutMode.List: DrawListRow(g, p, _items[i], rect, state); break;
                default: DrawDetailsRow(g, p, _items[i], rect, state); break;
            }
        }
        if (_marqueeStart is { } start)
        {
            var band = MarqueeRect(start, _marqueeEnd);
            if (band.Width > 1 || band.Height > 1)
            {
                Ui.FillRounded(g, band, 2, Color.FromArgb(p.IsDark ? 0x30 : 0x26, p.Accent), p.Accent);
            }
        }
        g.ResetTransform();

        if (_mode == ItemLayoutMode.Details)
        {
            DrawColumnHeader(g, p);
        }
        DrawScrollBar(g, p);
    }

    private readonly record struct ItemState(bool Selected, bool Hover, bool Focused);

    private void DrawEmptyState(Graphics g, Palette p)
    {
        var center = ClientSize.Height / 2 - Ui.Scale(this, 40);
        Ui.DrawGlyph(g, Glyph.Monitor, new Rectangle(0, center - Ui.Scale(this, 48), ClientSize.Width, Ui.Scale(this, 64)), p.TextTertiary, 36f);
        Ui.DrawText(g, EmptyTitle, Ui.Subtitle, new Rectangle(0, center + Ui.Scale(this, 20), ClientSize.Width, Ui.Scale(this, 32)), p.Text,
            TextFormatFlags.HorizontalCenter);
        Ui.DrawText(g, EmptyDetail, Ui.Body, new Rectangle(0, center + Ui.Scale(this, 54), ClientSize.Width, Ui.Scale(this, 24)), p.TextSecondary,
            TextFormatFlags.HorizontalCenter);
    }

    private void DrawSectionHeader(Graphics g, Palette p, SectionHeader header)
    {
        var section = _sections[header.SectionIndex];
        var r = header.Rect;
        var title = section.Title ?? "";
        var titleWidth = TextRenderer.MeasureText(title, Ui.BodyStrong).Width;
        Ui.DrawText(g, title, Ui.BodyStrong, new Rectangle(r.X + Ui.Scale(this, 4), r.Y, titleWidth + 4, r.Height), p.Text);
        Ui.DrawText(g, section.Items.Count.ToString(), Ui.Caption,
            new Rectangle(r.X + titleWidth + Ui.Scale(this, 12), r.Y, Ui.Scale(this, 60), r.Height), p.TextTertiary);
    }

    private void DrawCard(Graphics g, Palette p, ConnectionCard card, Rectangle r, ItemState s)
    {
        var fill = s.Selected ? Ui.Blend(p.AccentSoft, p.Card) : s.Hover ? p.CardHover : p.Card;
        Ui.FillRounded(g, r, Ui.CardRadius, fill, s.Selected ? p.Accent : p.Stroke, s.Selected ? 1.5f : 1f);
        if (s.Focused && !s.Selected)
        {
            Ui.FillRounded(g, r, Ui.CardRadius, Color.Transparent, p.StrokeStrong);
        }

        var pad = Ui.Scale(this, 16);
        var tile = new Rectangle(r.X + pad, r.Y + pad, Ui.Scale(this, 40), Ui.Scale(this, 40));
        DrawIconTile(g, p, tile, card);

        var textX = tile.Right + Ui.Scale(this, 12);
        var starWidth = card.Connection.IsFavorite ? Ui.Scale(this, 24) : 0;
        Ui.DrawText(g, card.Connection.Title, Ui.BodyStrong, new Rectangle(textX, r.Y + Ui.Scale(this, 14), r.Right - textX - pad - starWidth, Ui.Scale(this, 22)), p.Text);
        Ui.DrawText(g, card.Connection.AddressLabel, Ui.Caption, new Rectangle(textX, r.Y + Ui.Scale(this, 36), r.Right - textX - pad, Ui.Scale(this, 18)), p.TextSecondary);
        if (card.Connection.IsFavorite)
        {
            Ui.DrawGlyph(g, Glyph.StarFilled, new Rectangle(r.Right - pad - Ui.Scale(this, 18), r.Y + Ui.Scale(this, 14), Ui.Scale(this, 18), Ui.Scale(this, 22)),
                p.IsDark ? Color.FromArgb(0xFC, 0xE1, 0x00) : Color.FromArgb(0xC8, 0x8A, 0x00), 10f);
        }

        // Footer: status on the left, open-session badge or last-connected time on the right.
        var footerY = r.Bottom - Ui.Scale(this, 34);
        DrawStatus(g, p, card, new Rectangle(r.X + pad, footerY, r.Width / 2, Ui.Scale(this, 22)));
        var right = new Rectangle(r.X + r.Width / 2, footerY, r.Width / 2 - pad, Ui.Scale(this, 22));
        if (card.HasOpenSession)
        {
            DrawBadge(g, p, "Connected", right);
        }
        else
        {
            Ui.DrawText(g, Format.Relative(card.Connection.LastConnectedAt, "Never connected"), Ui.Caption, right, p.TextTertiary, TextFormatFlags.Right);
        }
    }

    private void DrawListRow(Graphics g, Palette p, ConnectionCard card, Rectangle r, ItemState s)
    {
        DrawRowBackground(g, p, r, s);
        var pad = Ui.Scale(this, 12);
        var tile = new Rectangle(r.X + pad, r.Y + (r.Height - Ui.Scale(this, 32)) / 2, Ui.Scale(this, 32), Ui.Scale(this, 32));
        DrawIconTile(g, p, tile, card);
        var textX = tile.Right + Ui.Scale(this, 12);
        var infoWidth = Math.Min(Ui.Scale(this, 420), r.Width / 2);
        var textWidth = r.Right - textX - infoWidth;
        var title = (card.Connection.IsFavorite ? "★ " : "") + card.Connection.Title;
        Ui.DrawText(g, title, Ui.BodyStrong, new Rectangle(textX, r.Y + Ui.Scale(this, 6), textWidth, Ui.Scale(this, 22)), p.Text);
        Ui.DrawText(g, card.Connection.AddressLabel, Ui.Caption, new Rectangle(textX, r.Y + Ui.Scale(this, 27), textWidth, Ui.Scale(this, 18)), p.TextSecondary);

        var infoX = r.Right - infoWidth;
        var third = infoWidth / 3;
        DrawStatus(g, p, card, new Rectangle(infoX, r.Y, third, r.Height));
        Ui.DrawText(g, card.GroupName, Ui.Caption, new Rectangle(infoX + third, r.Y, third, r.Height), p.TextSecondary);
        var last = new Rectangle(infoX + third * 2, r.Y + (r.Height - Ui.Scale(this, 22)) / 2, third - pad, Ui.Scale(this, 22));
        if (card.HasOpenSession) DrawBadge(g, p, "Connected", last);
        else Ui.DrawText(g, Format.Relative(card.Connection.LastConnectedAt, "Never"), Ui.Caption, last, p.TextTertiary, TextFormatFlags.Right);
    }

    private void DrawDetailsRow(Graphics g, Palette p, ConnectionCard card, Rectangle r, ItemState s)
    {
        DrawRowBackground(g, p, r, s);
        var cells = ColumnRects(r.X, r.Width);
        var y = r.Y;
        Ui.DrawText(g, (card.Connection.IsFavorite ? "★ " : "") + card.Connection.Title, Ui.Body, Cell(cells[0], y, r.Height), p.Text);
        Ui.DrawText(g, card.Connection.AddressLabel, Ui.Body, Cell(cells[1], y, r.Height), p.TextSecondary);
        Ui.DrawText(g, card.GroupName, Ui.Body, Cell(cells[2], y, r.Height), p.TextSecondary);
        DrawStatus(g, p, card, Cell(cells[3], y, r.Height));
        var last = card.HasOpenSession ? "Connected now" : Format.Relative(card.Connection.LastConnectedAt, "Never");
        Ui.DrawText(g, last, Ui.Body, Cell(cells[4], y, r.Height), card.HasOpenSession ? p.Success : p.TextSecondary);
    }

    private static Rectangle Cell((int X, int Width) column, int y, int height) => new(column.X, y, column.Width, height);

    private void DrawRowBackground(Graphics g, Palette p, Rectangle r, ItemState s)
    {
        var inset = new Rectangle(r.X, r.Y + 1, r.Width, r.Height - 2);
        if (s.Selected)
        {
            Ui.FillRounded(g, inset, Ui.ControlRadius, Ui.Blend(p.AccentSoft, p.Layer));
            var bar = new Rectangle(inset.X, inset.Y + inset.Height / 2 - Ui.Scale(this, 8), Ui.Scale(this, 3), Ui.Scale(this, 16));
            Ui.FillRounded(g, bar, 2, p.Accent);
        }
        else if (s.Hover)
        {
            Ui.FillRounded(g, inset, Ui.ControlRadius, Ui.Blend(p.Subtle, p.Layer));
        }
        if (s.Focused)
        {
            Ui.FillRounded(g, inset, Ui.ControlRadius, Color.Transparent, p.StrokeStrong);
        }
    }

    private void DrawIconTile(Graphics g, Palette p, Rectangle tile, ConnectionCard card)
    {
        Ui.FillRounded(g, tile, Ui.Scale(this, 6), Ui.Blend(Color.FromArgb(p.IsDark ? 0x30 : 0x1C, p.Accent), p.Card));
        Ui.DrawGlyph(g, Glyph.Monitor, tile, p.Accent, tile.Width > Ui.Scale(this, 36) ? 15f : 12f);
        if (card.Status is { IsOnline: true } || card.HasOpenSession)
        {
            // Small presence dot on the icon's corner, like Teams/Outlook presence.
            var d = Ui.Scale(this, 10);
            var dot = new Rectangle(tile.Right - d + 2, tile.Bottom - d + 2, d, d);
            Ui.FillCircle(g, Rectangle.Inflate(dot, 2, 2), p.Card);
            Ui.FillCircle(g, dot, p.Success);
        }
    }

    private void DrawStatus(Graphics g, Palette p, ConnectionCard card, Rectangle r)
    {
        if (!ShowStatus)
        {
            Ui.DrawGlyph(g, Glyph.Folder, new Rectangle(r.X - Ui.Scale(this, 2), r.Y, Ui.Scale(this, 14), r.Height), p.TextTertiary, 8.5f);
            Ui.DrawText(g, card.GroupName, Ui.Caption, new Rectangle(r.X + Ui.Scale(this, 16), r.Y, r.Width - Ui.Scale(this, 16), r.Height), p.TextSecondary);
            return;
        }
        var (color, text) = card.Status switch
        {
            null => (p.TextTertiary, "Checking…"),
            { IsOnline: true } s => (p.Success, s.Describe()),
            _ => (p.Offline, "Offline"),
        };
        var d = Ui.Scale(this, 8);
        Ui.FillCircle(g, new Rectangle(r.X, r.Y + (r.Height - d) / 2, d, d), color);
        Ui.DrawText(g, text, Ui.Caption, new Rectangle(r.X + d + Ui.Scale(this, 8), r.Y, r.Width - d - Ui.Scale(this, 8), r.Height), p.TextSecondary);
    }

    private void DrawBadge(Graphics g, Palette p, string text, Rectangle area)
    {
        var width = TextRenderer.MeasureText(text, Ui.Caption).Width + Ui.Scale(this, 16);
        var badge = new Rectangle(area.Right - width, area.Y, width, area.Height);
        Ui.FillRounded(g, badge, badge.Height / 2, Color.FromArgb(p.IsDark ? 0x33 : 0x22, p.Success));
        Ui.DrawText(g, text, Ui.Caption, badge, p.Success, TextFormatFlags.HorizontalCenter);
    }

    private void DrawColumnHeader(Graphics g, Palette p)
    {
        var height = _layout.ContentTop;
        using (var back = new SolidBrush(p.Layer))
        {
            g.FillRectangle(back, 0, 0, ClientSize.Width, height);
        }
        using (var line = new Pen(p.Divider))
        {
            g.DrawLine(line, 0, height - 1, ClientSize.Width, height - 1);
        }
        var cells = ColumnRects(Padding0(), Width0());
        for (var i = 0; i < Columns.Length; i++)
        {
            var (title, _, sort) = Columns[i];
            var cell = new Rectangle(cells[i].X, 0, cells[i].Width, height);
            if (i == _hoverColumn && sort is not null)
            {
                Ui.FillRounded(g, Rectangle.Inflate(cell, 0, -Ui.Scale(this, 4)), Ui.ControlRadius, Ui.Blend(p.Subtle, p.Layer));
            }
            var active = sort == SortField;
            Ui.DrawText(g, title, active ? Ui.BodyStrong : Ui.Caption, cell, active ? p.Text : p.TextSecondary);
            if (active)
            {
                var w = TextRenderer.MeasureText(title, Ui.BodyStrong).Width;
                var glyph = SortDirection == SortDirection.Ascending ? Glyph.ChevronUp : Glyph.ChevronDown;
                Ui.DrawGlyph(g, glyph, new Rectangle(cell.X + w + Ui.Scale(this, 4), 0, Ui.Scale(this, 16), height), p.TextSecondary, 7.5f);
            }
        }
    }

    private void DrawScrollBar(Graphics g, Palette p)
    {
        if (ThumbRect() is not { } thumb)
        {
            return;
        }
        // Thin when idle, wider while hovered or dragged, like Windows 11 scroll bars.
        var wide = _hoverScrollBar || _draggingThumb;
        var width = Ui.Scale(this, wide ? 6 : 3);
        var bar = new Rectangle(thumb.Right - width - Ui.Scale(this, 3), thumb.Y + 2, width, thumb.Height - 4);
        Ui.FillRounded(g, bar, width / 2, wide ? p.TextSecondary : p.TextTertiary);
    }

    private (int X, int Width)[] ColumnRects(int x, int width)
    {
        var result = new (int, int)[Columns.Length];
        var pad = Ui.Scale(this, 12);
        var cursor = x + pad;
        var usable = width - pad * 2;
        for (var i = 0; i < Columns.Length; i++)
        {
            var w = (int)(usable * Columns[i].Weight);
            result[i] = (cursor, w - pad);
            cursor += w;
        }
        return result;
    }

    private int Padding0() => _layout.Items.Count > 0 ? _layout.Items[0].X : Ui.Scale(this, 16);

    private int Width0() => _layout.Items.Count > 0 ? _layout.Items[0].Width : ClientSize.Width - Ui.Scale(this, 32);

    private int ColumnAt(int x)
    {
        var cells = ColumnRects(Padding0(), Width0());
        for (var i = 0; i < cells.Length; i++)
        {
            if (x >= cells[i].X && x < cells[i].X + cells[i].Width + Ui.Scale(this, 12)) return i;
        }
        return -1;
    }

    private void HeaderClick(int x)
    {
        var column = ColumnAt(x);
        if (column >= 0 && Columns[column].Sort is { } field)
        {
            SortRequested?.Invoke(this, field);
        }
    }
}

/// <summary>Short human-readable times for cards and lists.</summary>
public static class Format
{
    public static string Relative(DateTimeOffset? when, string never)
    {
        if (when is null)
        {
            return never;
        }
        var span = DateTimeOffset.UtcNow - when.Value;
        return span.TotalMinutes < 1 ? "Just now"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
            : span.TotalDays < 1 ? $"{(int)span.TotalHours} h ago"
            : span.TotalDays < 2 ? "Yesterday"
            : span.TotalDays < 30 ? $"{(int)span.TotalDays} days ago"
            : when.Value.LocalDateTime.ToString("d");
    }
}
