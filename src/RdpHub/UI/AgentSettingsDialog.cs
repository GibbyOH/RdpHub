using System.Diagnostics;
using RdpHub.Core.Agent;
using RdpHub.Core.Models;
using RdpHub.Platform;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>
/// Agent access (MCP server): turn it on or off, choose who can connect (this PC, or listed networks), see or replace
/// the access token, copy the setup command for an agent, and choose what agents may do: off, ask me, or allow.
/// </summary>
public sealed class AgentSettingsDialog : DialogBase
{
    private static readonly string[] PermissionChoices = { "Off", "Ask me", "Allow" };

    private readonly AppSettings _original;
    private readonly FluentToggle _enabled;
    private readonly FluentTextBox _port;
    private readonly FluentToggle _allowNetwork;
    private readonly FluentTextBox _networks;
    private readonly Label _tokenLabel;
    private readonly Dictionary<AgentCapability, FluentDropDown> _permissions = new();
    private string? _token;

    public AgentSettingsDialog(AppSettings settings, string logPath) : base("Agent access (MCP)")
    {
        _original = settings;
        _token = CredentialStore.ReadAgentToken();

        AddNote("Lets AI agents such as Claude Code use RDP Hub through its MCP server: list your PCs, run scripts, restart, " +
                "wake and more, using your saved accounts. Off until you turn it on.");
        _enabled = AddField("", new FluentToggle { Text = "Allow AI agents to use RDP Hub", Checked = settings.AgentServerEnabled });
        _port = AddField("Port", new FluentTextBox { Text = settings.AgentServerPort.ToString(System.Globalization.CultureInfo.InvariantCulture) });

        AddSection("Who can connect");
        AddNote("Agents on this PC can always connect (with the access token).");
        _allowNetwork = AddField("", new FluentToggle { Text = "Also allow agents on other computers", Checked = settings.AgentAllowNetwork });
        _networks = AddField("Allowed addresses and networks", new FluentTextBox
        {
            Text = string.Join(", ", settings.AgentAllowedNetworks),
            PlaceholderText = "e.g. 192.168.1.0/24, 192.168.1.50",
        });
        AddNote("Separate entries with commas. Traffic from other computers isn't encrypted (plain HTTP), so allow only networks you trust. " +
                "Windows Firewall may ask to allow RDP Hub the first time.");

        AddSection("Access token");
        _tokenLabel = AddField("", new Label { AutoSize = true, ForeColor = Ui.P.TextSecondary, Margin = new Padding(0, Ui.Scale(this, 4), 0, Ui.Scale(this, 4)) });
        var tokenButtons = Row(
            FluentButton.Create("Copy setup command", Glyph.Copy, (_, _) => CopySetupCommand(), ButtonKind.Accent,
                "Copies the Claude Code command that connects to RDP Hub, token included"),
            FluentButton.Create("Copy token", Glyph.Copy, (_, _) => Clipboard.SetText(EnsureToken())));
        AddField("", tokenButtons);
        AddField("", Row(FluentButton.Create("New token", Glyph.Refresh, (_, _) => { _token = AgentAccess.NewToken(); TokenChanged = true; ShowToken(); },
            ButtonKind.Subtle, "Replaces the token; agents using the old one stop working")));
        AddNote("Agents must send this token. It's kept in Windows Credential Manager. Treat it like a password.");
        ShowToken();

        AddSection("What agents can do");
        AddField("", BuildPermissionTable(settings.AgentPermissions));
        AddNote("Ask me shows each request in RDP Hub, with the full script, for you to approve or deny. " +
                "Allow runs it straight away. Every request is logged either way. " +
                "Approving a session's screen or its keyboard and mouse covers that session for 10 minutes.");
        var logRow = Row(FluentButton.Create("Open agent log", null, (_, _) => OpenLog(logPath), ButtonKind.Subtle));
        AddField("", logRow);
    }

    public AppSettings Result { get; private set; } = new();

    /// <summary>A new token was made; the server must restart with it.</summary>
    public bool TokenChanged { get; private set; }

    protected override string? ValidateInput()
    {
        if (!int.TryParse(_port.Text.Trim(), out var port) || port is < 1024 or > 65535)
        {
            return "The port must be a number from 1024 to 65535.";
        }
        var networks = _networks.Text.Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var network in networks)
        {
            if (AgentAccess.ValidateNetwork(network) is { } error) return error;
        }
        if (_allowNetwork.Checked && networks.Length == 0)
        {
            return "List at least one address or network that may connect, or turn off access from other computers.";
        }

        if (_enabled.Checked && _allowNetwork.Checked && !_original.AgentAllowNetwork
            && MessageBox.Show(this,
                "Agents on the listed networks will be able to use RDP Hub, with your saved admin accounts.\n\n" +
                "This connection isn't encrypted: anyone who can watch traffic on those networks could see the access token, " +
                "the scripts that run and their output, and could then use the token themselves.\n\n" +
                "Only continue for networks you fully trust. Allow access from other computers?",
                "Agent access from other computers", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return "Access from other computers wasn't turned on. Untick it, or confirm the warning.";
        }

        var permissions = _permissions.Aggregate(new AgentPermissions(),
            (p, kv) => p.With(kv.Key, (AgentPermission)Math.Max(0, kv.Value.SelectedIndex)));
        if (_enabled.Checked || TokenChanged)
        {
            CredentialStore.WriteAgentToken(EnsureToken());
        }
        Result = _original with
        {
            AgentServerEnabled = _enabled.Checked,
            AgentServerPort = port,
            AgentAllowNetwork = _allowNetwork.Checked,
            AgentAllowedNetworks = networks,
            AgentPermissions = permissions,
        };
        return null;
    }

    private Control BuildPermissionTable(AgentPermissions current)
    {
        var table = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Ui.P.Layer, Margin = Padding.Empty,
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Scale(this, 300)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Scale(this, 140)));
        foreach (var capability in Enum.GetValues<AgentCapability>())
        {
            var label = new Label
            {
                Text = AgentPermissions.Describe(capability), AutoSize = true, ForeColor = Ui.P.Text,
                Anchor = AnchorStyles.Left, Margin = new Padding(0, Ui.Scale(this, 4), Ui.Scale(this, 8), Ui.Scale(this, 4)),
            };
            var choice = new FluentDropDown { Width = Ui.Scale(this, 136), Margin = new Padding(0, Ui.Scale(this, 2), 0, Ui.Scale(this, 2)) };
            choice.SetItems(PermissionChoices, (int)current.For(capability));
            _permissions[capability] = choice;
            table.Controls.Add(label);
            table.Controls.Add(choice);
        }
        return table;
    }

    private FlowLayoutPanel Row(params Control[] buttons)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Ui.P.Layer, Margin = Padding.Empty };
        foreach (var button in buttons)
        {
            button.Margin = new Padding(0, 0, Ui.Scale(this, 8), 0);
            row.Controls.Add(button);
        }
        return row;
    }

    private string EnsureToken()
    {
        if (string.IsNullOrEmpty(_token))
        {
            _token = AgentAccess.NewToken();
            TokenChanged = true;
            ShowToken();
        }
        return _token;
    }

    private void ShowToken() =>
        _tokenLabel.Text = string.IsNullOrEmpty(_token)
            ? "No token yet. One is made when you turn agent access on or copy the setup command."
            : $"Token: ••••••••{_token[^4..]}" + (TokenChanged ? "  (new; saved when you click Save)" : "");

    private void CopySetupCommand()
    {
        var port = int.TryParse(_port.Text.Trim(), out var p) ? p : AgentAccess.DefaultPort;
        Clipboard.SetText($"claude mcp add --transport http rdphub http://localhost:{port}/mcp --header \"Authorization: Bearer {EnsureToken()}\"");
        MessageBox.Show(this, "The Claude Code command is on the clipboard. Paste it into a terminal on this PC, then click Save here " +
                              "with agent access turned on.\n\nFor another computer, replace localhost with this PC's name or address.",
            "Agent access", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void OpenLog(string path)
    {
        if (!File.Exists(path))
        {
            MessageBox.Show(this, "No agent requests have been logged yet.", "Agent log", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = false });
    }
}
