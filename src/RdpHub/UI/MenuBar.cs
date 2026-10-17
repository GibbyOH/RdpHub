using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>
/// The classic menu bar under the title (File, Session, Remote) in the Fluent style. It is a ToolStrip of
/// drop-down buttons rather than a MenuStrip, so pressing Alt inside a remote session never jumps to the menu.
/// </summary>
public sealed class MenuBar : ToolStrip
{
    public MenuBar()
    {
        Dock = DockStyle.Top;
        GripStyle = ToolStripGripStyle.Hidden;
        CanOverflow = false;
        TabStop = false;
        Font = Ui.Body;
        Padding = new Padding(6, 2, 6, 2);
        Renderer = new MenuBarRenderer();
    }

    /// <summary>Adds a top-level menu; its drop-down gets the Fluent menu look.</summary>
    public ToolStripDropDownButton AddMenu(string text, IEnumerable<ToolStripItem> items)
    {
        var button = new ToolStripDropDownButton(text)
        {
            ShowDropDownArrow = false,
            DisplayStyle = ToolStripItemDisplayStyle.Text,
            Padding = new Padding(8, 3, 8, 3),
            Margin = new Padding(0, 1, 2, 1),
        };
        button.DropDownItems.AddRange(items.ToArray());
        FluentMenu.Style(button.DropDown);
        Items.Add(button);
        return button;
    }

    /// <summary>Paints from the live palette, so the bar follows light/dark changes like the tab strip below it.</summary>
    private sealed class MenuBarRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Ui.P.Base);

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            // Borderless: the bar should read as part of the title area.
        }

        protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected && !e.Item.Pressed)
            {
                return;
            }
            var r = new Rectangle(0, 0, e.Item.Width, e.Item.Height);
            r.Inflate(-1, -1);
            Ui.FillRounded(e.Graphics, r, Ui.ControlRadius, Ui.Blend(Ui.P.Subtle, Ui.P.Base));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Ui.P.Text : Ui.P.TextDisabled;
            base.OnRenderItemText(e);
        }
    }
}
