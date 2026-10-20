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

    /// <param name="summary">Already cleaned for display (control and bidi characters marked).</param>
    /// <param name="details">The full script or message, already cleaned; shown in full, scrollable.</param>
    /// <param name="detailsSize">"12 lines, 340 characters", so a payload pushed out of view is still noticed.</param>
    public AgentApprovalDialog(string client, string permission, string summary, string? details, string? detailsSize, IReadOnlyList<string> warnings)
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
        ClientSize = new Size(Ui.Scale(this, 600), Ui.Scale(this, (details is null ? 260 : 480) + warnings.Count * 44));
        Padding = new Padding(Ui.Scale(this, 24), Ui.Scale(this, 20), Ui.Scale(this, 24), Ui.Scale(this, 16));
        ThemeManager.ApplyWindowChrome(this);

        var heading = new Label { Text = "An AI agent wants RDP Hub to:", Font = Ui.BodyStrong, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, Ui.Scale(this, 6)) };
        var what = new Label { Text = summary, Font = Ui.Subtitle, AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(ClientSize.Width - Padding.Horizontal, 0), Padding = new Padding(0, 0, 0, Ui.Scale(this, 8)) };
        var who = new Label
        {
            Text = $"Requested from {client}. Allowed in Agent access as “{permission}: Ask me”. It runs with your saved accounts.",
            ForeColor = p.TextSecondary, AutoSize = true, Dock = DockStyle.Top, MaximumSize = new Size(ClientSize.Width - Padding.Horizontal, 0),
            Padding = new Padding(0, 0, 0, Ui.Scale(this, 10)),
        };

        // Created before the button row that holds it.
        _remaining = new Label { AutoSize = true, ForeColor = p.TextSecondary };
        Controls.Add(BuildButtons());
        var size = detailsSize is null ? null : new Label
        {
            Text = $"Full text below ({detailsSize}). Scroll to read all of it.", ForeColor = p.TextSecondary, AutoSize = true,
            Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, Ui.Scale(this, 6)),
        };
        if (details is not null)
        {
            var box = new TextBox
            {
                Text = details.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None, BackColor = p.Card, ForeColor = p.Text,
                Font = new Font(new System.Drawing.Text.InstalledFontCollection().Families.Any(f => f.Name == "Cascadia Mono") ? "Cascadia Mono" : "Consolas", 9.5f),
            };
            var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = p.Stroke };
            frame.Controls.Add(box);
            Controls.Add(frame);
        }
        if (size is not null) Controls.Add(size);
        foreach (var warning in warnings.Reverse())
        {
            Controls.Add(new Label
            {
                Text = "⚠ " + warning, ForeColor = p.Critical, Font = Ui.BodyStrong, AutoSize = true, Dock = DockStyle.Top,
                MaximumSize = new Size(ClientSize.Width - Padding.Horizontal, 0), Padding = new Padding(0, 0, 0, Ui.Scale(this, 8)),
            });
        }
        Controls.Add(who);
        Controls.Add(what);
        Controls.Add(heading);

        _countdown = new System.Windows.Forms.Timer { Interval = 1000 };
        _countdown.Tick += (_, _) => Tick();
        Shown += (_, _) => { Tick(); _countdown.Start(); Activate(); };
        FormClosed += (_, _) => _countdown.Dispose();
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
