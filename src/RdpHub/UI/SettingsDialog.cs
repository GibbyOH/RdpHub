using RdpHub.Core.Models;
using Group = RdpHub.Core.Models.Group;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>App settings: appearance, live status, sessions and keyboard.</summary>
public sealed class SettingsDialog : DialogBase
{
    private static readonly int[] RefreshChoices = { 0, 15, 30, 60, 300 };

    private readonly AppSettings _original;
    private readonly FluentDropDown _theme;
    private readonly FluentDropDown _refresh;
    private readonly FluentToggle _windowsKeys;

    private readonly FluentDropDown _hostGroup;
    private readonly IReadOnlyList<Group> _groups;

    public SettingsDialog(AppSettings settings, string dataFolder, IReadOnlyList<Group> groups)
        : base("Settings")
    {
        _original = settings;

        AddSection("Appearance");
        _theme = AddField("Theme", new FluentDropDown());
        _theme.SetItems(new[] { "Use my Windows setting", "Dark", "Light" }, (int)settings.Theme);

        AddSection("Online status");
        _refresh = AddField("Check whether PCs are online", new FluentDropDown());
        var refreshIndex = Array.IndexOf(RefreshChoices, settings.StatusRefreshSeconds);
        _refresh.SetItems(new[] { "Off", "Every 15 seconds", "Every 30 seconds", "Every minute", "Every 5 minutes" },
            refreshIndex < 0 ? 2 : refreshIndex);
        AddNote("A quick connection test to each PC's RDP port. Nothing is sent and no one is signed in.");

        AddSection("Sessions");
        _windowsKeys = AddField("", new FluentToggle { Text = "Send Windows key shortcuts (Alt+Tab, Win) to the remote PC", Checked = settings.KeyboardHookMode == 1 });
        AddNote($"When this is on, RDP Hub's own shortcuts ({settings.Hotkeys.PreviousSession}, {settings.Hotkeys.NextSession}, " +
            $"{settings.Hotkeys.ToggleSidebar}) may not reach RDP Hub while a session has focus. Applies to new sessions.");

        AddSection("Remote actions");
        var current = Platform.CredentialStore.ReadDefault()?.UserName;
        var defaultLabel = new Label
        {
            AutoSize = true,
            ForeColor = Ui.P.TextSecondary,
            Text = current is null ? "No default admin account set." : $"Default admin account: {current}",
            Margin = new Padding(0, Ui.Scale(this, 4), 0, Ui.Scale(this, 4)),
        };
        AddField("", defaultLabel);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Ui.P.Layer, Margin = Padding.Empty };
        buttons.Controls.Add(FluentButton.Create(current is null ? "Set default account…" : "Change…", Glyph.People, (_, _) =>
        {
            using var dialog = new CredentialDialog("Default admin account", current,
                "Used for restart, sessions and commands on any PC that has no password of its own saved.", "Save",
                offerRemember: false, offerDefault: false);
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Credential is { } credential)
            {
                Platform.CredentialStore.WriteDefault(credential);
                defaultLabel.Text = $"Default admin account: {credential.UserName}";
            }
        }));
        buttons.Controls.Add(FluentButton.Create("Clear", null, (_, _) =>
        {
            Platform.CredentialStore.DeleteDefault();
            defaultLabel.Text = "No default admin account set.";
        }, ButtonKind.Subtle));
        AddField("", buttons);
        AddNote("Stored in Windows Credential Manager. A PC's own saved password always takes priority.");

        _groups = groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        _hostGroup = AddField("Hyper-V hosts (used to start VMs on wake)", new FluentDropDown());
        var hostChoices = new[] { "Automatic (a group named \"VM Host\", else search)", "None: search the network" }
            .Concat(_groups.Select(g => $"Group: {g.Name}"));
        var selected = settings.HyperVHostGroupId is null ? 0
            : settings.HyperVHostGroupId == AppSettings.NoHostGroup ? 1
            : _groups.ToList().FindIndex(g => g.Id == settings.HyperVHostGroupId) + 2;
        _hostGroup.SetItems(hostChoices, Math.Max(0, selected));

        AddSection("AI agents");
        AddNote(settings.AgentServerEnabled
            ? $"Agent access (MCP) is on, port {settings.AgentServerPort}. Change it in File → Agent access (MCP)."
            : "Agent access (MCP) is off. Turn it on and choose what agents can do in File → Agent access (MCP).");

        AddSection("Keyboard shortcuts");
        AddNote($"{settings.Hotkeys.PreviousSession}  previous session\n{settings.Hotkeys.NextSession}  next session\n" +
            $"{settings.Hotkeys.ToggleSidebar}  session switcher\nCtrl+Alt+Break  full screen\n" +
            $"Change them under \"hotkeys\" in {Path.Combine(dataFolder, "settings.json")}.");
    }

    public AppSettings Result { get; private set; } = new();

    protected override string? ValidateInput()
    {
        Result = _original with
        {
            Theme = (ThemeMode)Math.Max(0, _theme.SelectedIndex),
            HyperVHostGroupId = _hostGroup.SelectedIndex switch
            {
                <= 0 => null,
                1 => AppSettings.NoHostGroup,
                var i => _groups[i - 2].Id,
            },
            StatusRefreshSeconds = RefreshChoices[Math.Max(0, _refresh.SelectedIndex)],
            KeyboardHookMode = _windowsKeys.Checked ? 1 : 0,
        };
        return null;
    }
}
