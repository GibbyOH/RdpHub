using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>
/// Asks the user to approve or deny something an AI agent wants RDP Hub to do. Shows exactly what will happen
/// (including the full script for commands). Denies by itself if nobody answers within two minutes.
/// </summary>
public sealed class AgentApprovalDialog : Form
{
    private static readonly TimeSpan AnswerTime = TimeSpan.FromMinutes(2);
    private readonly System.Windows.Forms.Timer _countdown;
    private readonly Label _remaining;
    private readonly DateTime _deadline = DateTime.UtcNow + AnswerTime;
    private const int BoxHeight = 220;
    private const int MinBoxHeight = 100;
    private const int MinHeaderHeight = 60;
    private const int PcListHeight = 100;
    private const int MinPcListHeight = 56;
    private readonly Panel _header; // What's asked, by whom, and the warnings. Scrolls if it's too tall for the screen.
    private readonly Control? _box; // Fills the space that's left.
    private readonly Control? _pcList; // Above the box, when there's a script as well.

    /// <param name="summary">Already cleaned for display (control and bidi characters marked).</param>
    /// <param name="targets">Every PC it applies to, one per line, already cleaned; null when the summary names them all.</param>
    /// <param name="details">The full script or message, already cleaned; shown in full, scrollable.</param>
    /// <param name="detailsSize">"12 lines, 340 characters", so a payload pushed out of view is still noticed.</param>
    public AgentApprovalDialog(string client, string permission, string summary, string? targets, string? details, string? detailsSize, IReadOnlyList<string> warnings)
    {
        var p = Ui.P;
        Text = "Agent request — RDP Hub";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = true; // Visible even when RDP Hub is behind other windows.
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = p.Layer;
        ForeColor = p.Text;
        Font = Ui.Body;
        Icon = AppIcon.Create();
        ClientSize = new Size(Ui.Scale(this, 600), Ui.Scale(this, 480)); // The height is worked out from the contents in OnLoad.
        Padding = new Padding(Ui.Scale(this, 24), Ui.Scale(this, 20), Ui.Scale(this, 24), Ui.Scale(this, 16));
        ThemeManager.ApplyWindowChrome(this);
        var textWidth = new Size(ClientSize.Width - Padding.Horizontal - SystemInformation.VerticalScrollBarWidth, 0);

        var heading = new Label { Text = "An AI agent wants RDP Hub to:", Font = Ui.BodyStrong, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, Ui.Scale(this, 6)) };
        var what = new Label { Text = summary, Font = Ui.Subtitle, AutoSize = true, Dock = DockStyle.Top, MaximumSize = textWidth, Padding = new Padding(0, 0, 0, Ui.Scale(this, 8)) };
        var who = new Label
        {
            Text = $"Requested from {client}. Allowed in Agent access as “{permission}: Ask me”. It runs with your saved accounts.",
            ForeColor = p.TextSecondary, AutoSize = true, Dock = DockStyle.Top, MaximumSize = textWidth,
            Padding = new Padding(0, 0, 0, Ui.Scale(this, 10)),
        };

        // Created before the button row that holds it.
        _remaining = new Label { AutoSize = true, ForeColor = p.TextSecondary };
        // The last control added is docked first, so the box that fills what's left goes in before the buttons: added after
        // them, it would run on underneath and hide its last lines.
        var pcs = targets is null ? null : TextPanel(targets);
        var text = details is null ? null : TextPanel(details);
        _box = text ?? pcs;
        if (_box is not null) Controls.Add(_box);
        Controls.Add(BuildButtons());
        if (text is not null) Controls.Add(Caption($"Full text below ({detailsSize}). Scroll to read all of it."));
        if (pcs is not null)
        {
            if (text is not null)
            {
                pcs.Dock = DockStyle.Top;
                pcs.Height = Ui.Scale(this, PcListHeight);
                _pcList = pcs;
                Controls.Add(new Panel { Dock = DockStyle.Top, Height = Ui.Scale(this, 10), BackColor = p.Layer });
                Controls.Add(pcs);
            }
            var count = targets!.Count(c => c == '\n') + 1;
            Controls.Add(Caption(count == 1 ? "On this PC:" : $"On these {count} PCs:"));
        }
        _header = new Panel { Dock = DockStyle.Top, AutoScroll = true, BackColor = p.Layer };
        // From the bottom up. The warnings come first on screen, so they're the last to go when the header has to scroll.
        _header.Controls.Add(who);
        _header.Controls.Add(what);
        foreach (var warning in warnings.Reverse())
        {
            _header.Controls.Add(new Label
            {
                Text = "⚠ " + warning, ForeColor = p.Critical, Font = Ui.BodyStrong, AutoSize = true, Dock = DockStyle.Top,
                MaximumSize = textWidth, Padding = new Padding(0, 0, 0, Ui.Scale(this, 8)),
            });
        }
        _header.Controls.Add(heading);
        Controls.Add(_header);

        _countdown = new System.Windows.Forms.Timer { Interval = 1000 };
        _countdown.Tick += (_, _) => Tick();
        Shown += (_, _) => { Tick(); _countdown.Start(); Activate(); };
        FormClosed += (_, _) => _countdown.Dispose();
    }

    protected override void OnLoad(EventArgs e)
    {
        FitToContents();
        base.OnLoad(e);
        if (StartPosition == FormStartPosition.CenterParent)
        {
            CenterToParent();
        }
        var area = Screen.FromControl(this).WorkingArea;
        Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
    }

    /// <summary>
    /// Makes the window as tall as its text needs, within the screen. When there isn't room for everything the header
    /// gives way, so the script and the buttons are always in view together: nobody can approve a script they can't see.
    /// </summary>
    private void FitToContents()
    {
        PerformLayout();
        var room = Screen.FromControl(Owner ?? this).WorkingArea.Height - (Height - ClientSize.Height);
        var header = _header.Controls.Cast<Control>().Sum(c => c.GetPreferredSize(Size.Empty).Height);
        var others = Padding.Vertical + Controls.Cast<Control>().Where(c => c != _header && c != _box).Sum(c => c.Height);
        var box = _box is null ? 0 : Ui.Scale(this, BoxHeight);
        var minBox = _box is null ? 0 : Ui.Scale(this, MinBoxHeight);
        var missing = others + header + minBox - room;
        if (_pcList is not null && missing > 0)
        {
            var shorter = Math.Max(Ui.Scale(this, MinPcListHeight), _pcList.Height - missing);
            others -= _pcList.Height - shorter;
            _pcList.Height = shorter;
        }

        ClientSize = new Size(ClientSize.Width, Math.Min(room, others + header + box));
        _header.Height = Math.Min(header, Math.Max(Ui.Scale(this, MinHeaderHeight), ClientSize.Height - others - minBox));
        PerformLayout();
    }

    private Label Caption(string text) => new()
    {
        Text = text, ForeColor = Ui.P.TextSecondary, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, Ui.Scale(this, 6)),
    };

    /// <summary>Read-only text in a scrolling frame that fills the space it's given.</summary>
    private static Panel TextPanel(string text)
    {
        var p = Ui.P;
        var box = new TextBox
        {
            Text = text.ReplaceLineEndings(Environment.NewLine),
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, // Wrapped, so nothing can sit out of view to the right.
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None, BackColor = p.Card, ForeColor = p.Text,
            Font = new Font(new System.Drawing.Text.InstalledFontCollection().Families.Any(f => f.Name == "Cascadia Mono") ? "Cascadia Mono" : "Consolas", 9.5f),
        };
        var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = p.Stroke };
        frame.Controls.Add(box);
        return frame;
    }

    private Control BuildButtons()
    {
        var approve = FluentButton.Create("Approve", Glyph.CheckMark, (_, _) => { DialogResult = DialogResult.Yes; Close(); }, ButtonKind.Accent);
        var deny = FluentButton.Create("Deny", Glyph.Cancel, (_, _) => { DialogResult = DialogResult.No; Close(); });
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false,
            BackColor = Ui.P.Layer, Padding = new Padding(0, Ui.Scale(this, 14), 0, 0),
        };
        deny.Margin = new Padding(Ui.Scale(this, 8), 0, 0, 0);
        row.Controls.Add(deny);
        row.Controls.Add(approve);
        row.Controls.Add(_remaining);
        // Enter must not approve by accident; Esc denies.
        CancelButton = deny;
        Load += (_, _) => deny.Focus();
        return row;
    }

    private void Tick()
    {
        var left = _deadline - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            DialogResult = DialogResult.No;
            Close();
            return;
        }
        _remaining.Text = $"Denied automatically in {(int)left.TotalSeconds} s";
        _remaining.Margin = new Padding(0, Ui.Scale(this, 8), Ui.Scale(this, 16), 0);
    }
}
