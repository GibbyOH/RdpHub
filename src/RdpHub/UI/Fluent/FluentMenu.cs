namespace RdpHub.UI.Fluent;

/// <summary>Context menus in the Windows 11 style: rounded flyout, roomy items, pill-shaped hover.</summary>
public static class FluentMenu
{
    public static ContextMenuStrip Create()
    {
        var menu = new ContextMenuStrip();
        Style(menu);
        return menu;
    }

    /// <summary>Applies the Fluent look to a menu now and to items added later.</summary>
    public static void Style(ToolStripDropDown menu)
    {
        menu.Renderer = new FluentMenuRenderer();
        menu.Font = Ui.Body;
        menu.Padding = new Padding(4, 4, 4, 4);
        menu.DropShadowEnabled = true;
        if (menu is ToolStripDropDownMenu dropDown)
        {
            dropDown.ShowImageMargin = true;
            dropDown.ShowCheckMargin = false;
        }
        menu.Opening += (_, _) => StyleItems(menu.Items);
        StyleItems(menu.Items);
    }

    public static ToolStripMenuItem Item(string text, string? glyph, EventHandler onClick, string? shortcut = null)
    {
        var item = new ToolStripMenuItem(text, null, onClick) { Tag = glyph, ShortcutKeyDisplayString = shortcut };
        return item;
    }

    private static void StyleItems(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            item.Padding = new Padding(4, 6, 4, 6);
            if (item is ToolStripMenuItem { Image: null, Tag: string } withGlyph)
            {
                // A blank image reserves the icon slot; the renderer draws the glyph there.
                withGlyph.Image = FluentMenuRenderer.Placeholder;
            }
            if (item is ToolStripMenuItem { HasDropDownItems: true } parent && parent.DropDown.Renderer is not FluentMenuRenderer)
            {
                Style(parent.DropDown);
            }
        }
    }
}

/// <summary>Paints menus from the current palette, so they follow light/dark changes automatically.</summary>
public sealed class FluentMenuRenderer : ToolStripRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(Ui.P.Flyout);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var bounds = new Rectangle(0, 0, e.ToolStrip.Width, e.ToolStrip.Height);
        using var pen = new Pen(Ui.P.Stroke);
        e.Graphics.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // No separate gutter colour in Fluent menus.
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
        {
            return;
        }
        var r = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        Ui.FillRounded(e.Graphics, r, Ui.ControlRadius, Ui.Blend(Ui.P.Subtle, Ui.P.Flyout));
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Ui.P.Text : Ui.P.TextDisabled;
        if (e.Item is ToolStripMenuItem && e.TextFormat.HasFlag(TextFormatFlags.Right))
        {
            e.TextColor = Ui.P.TextTertiary; // Shortcut keys.
        }
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
    {
        // Icons come from Tag (a glyph), drawn in the image margin.
        if (e.Item.Tag is string glyph)
        {
            var box = Rectangle.Inflate(e.ImageRectangle, 4, 4);
            Ui.DrawGlyph(e.Graphics, glyph, box, e.Item.Enabled ? Ui.P.Text : Ui.P.TextDisabled, 10.5f);
        }
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var box = Rectangle.Inflate(e.ImageRectangle, 4, 4);
        Ui.DrawGlyph(e.Graphics, Glyph.CheckMark, box, Ui.P.Accent, 10f);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Ui.P.Divider);
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 0, y, e.Item.Width, y);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Ui.P.TextSecondary;
        base.OnRenderArrow(e);
    }

    internal static readonly Bitmap Placeholder = new(16, 16);
}
