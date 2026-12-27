using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.Core.Storage;
using RdpHub.Platform;
using RdpHub.Sessions;
using RdpHub.UI;
using RdpHub.UI.Fluent;
using StatusBar = RdpHub.UI.StatusBar; // Not the old Windows Forms control of that name.

namespace RdpHub;

/// <summary>Main window: the library ("Home" tab) plus one tab per embedded remote session.</summary>
public sealed partial class MainForm : Form
{
    private static readonly object HomeKey = new();

    private readonly JsonFileStore<HubData> _libraryStore;
    private readonly JsonFileStore<AppSettings> _settingsStore;
    private readonly HotkeyHook _hotkeys = new();
    private readonly bool _isFirstRun;

    private HubData _data;
    private AppSettings _settings;
    private GroupFilter _filter;

    private SessionTabStrip _tabStrip = null!;
    private Panel _content = null!;
    private Panel _home = null!;
    private SessionSidebar _sidebar = null!;
    private StatusBar _statusBar = null!;

    public MainForm(JsonFileStore<HubData> libraryStore, JsonFileStore<AppSettings> settingsStore, HubData data, AppSettings settings)
    {
        _libraryStore = libraryStore;
        _settingsStore = settingsStore;
        _isFirstRun = !libraryStore.Exists;
        _data = data;
        _settings = settings;
        _filter = GroupFilter.Deserialize(settings.LastSelectedGroup);

        ThemeManager.SetMode(settings.Theme);
        Text = "RDP Hub";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1360, 860);
        MinimumSize = new Size(900, 560);
        KeyPreview = true;
        Font = Ui.Body;
        Icon = AppIcon.Create();

        BuildLayout();
        ApplyTheme();
        ThemeManager.ApplyWindowChrome(this);
        ThemeManager.Changed += OnThemeChanged;
        RefreshGroups();
        RefreshConnections();
        ApplyHotkeys();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ReinstallHotkeys();
        Activated += (_, _) => ReinstallHotkeys();
        if (_isFirstRun)
        {
            ImportAll(showSummary: true);
        }
        StartStatusChecks();
        if (_settings.AgentServerEnabled)
        {
            _ = ApplyAgentServerAsync();
        }
        if (_settings.ScanOnStartup)
        {
            _ = ScanNetworkAsync(interactive: false);
        }
        _view.Focus();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        OnClosingWithSessions(e);
        if (e.Cancel)
        {
            return;
        }
        _scanCancellation?.Cancel();
        StopStatusChecks();
        StopAgentServer();
        FinishRecordings();
        DisconnectAll();
        SaveSettings(_settings with { LastSelectedGroup = _filter.Serialize() });
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // Those in the window go with it; one in the background has a window of its own.
            foreach (var session in _sessions.Where(s => s.IsInBackground).ToArray())
            {
                session.Dispose();
            }
            ThemeManager.Changed -= OnThemeChanged;
            _hotkeys.Dispose();
            _scanCancellation?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void BuildLayout()
    {
        _tabStrip = new SessionTabStrip(HomeKey);
        _tabStrip.TabClicked += (_, key) => ShowTab(key);
        _tabStrip.TabCloseClicked += (_, key) => CloseSession(key as SessionView);

        _content = new Panel { Dock = DockStyle.Fill };
        _home = BuildHome();
        _content.Controls.Add(_home);

        _sidebar = new SessionSidebar(HotkeyHint());
        _sidebar.EntryChosen += (_, key) => { HideSidebar(); ShowTab(key); };
        _sidebar.DismissRequested += (_, _) => HideSidebar();
        _content.Controls.Add(_sidebar);
        _content.Resize += (_, _) =>
        {
            RememberPaneSize();
            if (_sidebar.Visible)
            {
                _sidebar.Bounds = new Rectangle(_content.ClientSize.Width - _sidebar.PanelWidth, 0, _sidebar.PanelWidth, _content.ClientSize.Height);
            }
        };

        _statusBar = new StatusBar { Hint = HotkeyHint().Replace(Environment.NewLine, "    ") };

        _menuBar = BuildMenuBar();

        // Docking runs from the last control added, so this stacks title, menu bar, tabs, content, status bar.
        Controls.Add(_content);
        Controls.Add(_tabStrip);
        Controls.Add(_menuBar);
        Controls.Add(_statusBar);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => ApplyTheme();

    /// <summary>Most controls paint from the live palette; only plain containers need their colours set.</summary>
    private void ApplyTheme()
    {
        var p = Ui.P;
        BackColor = p.Base;
        _content.BackColor = p.Layer;
        _home.BackColor = p.Layer;
        _homeRight.BackColor = p.Layer;
        Invalidate(invalidateChildren: true);
    }

    private string HotkeyHint() =>
        $"{_settings.Hotkeys.PreviousSession} / {_settings.Hotkeys.NextSession}  switch session" + Environment.NewLine +
        $"{_settings.Hotkeys.ToggleSidebar}  session list · 1–9 jump · Esc close";

    private void ApplyHotkeys()
    {
        // The hook runs inside a Windows callback; defer the real work so the callback returns at once.
        void Post(Action action) => BeginInvoke(action);
        var errors = _hotkeys.SetBindings(new (string, Action)[]
        {
            (_settings.Hotkeys.PreviousSession, () => Post(() => CycleSession(-1))),
            (_settings.Hotkeys.NextSession, () => Post(() => CycleSession(1))),
            (_settings.Hotkeys.ToggleSidebar, () => Post(ToggleSidebar)),
        });
        if (errors.Count > 0)
        {
            SetStatus(string.Join(" ", errors));
        }
    }

    private void SetStatus(string text) => _statusBar.Message = text;

    /// <summary>Takes on the new library and saves it. False when saving failed (the user has been told).</summary>
    private bool SaveLibrary(HubData data)
    {
        _data = data;
        var saved = false;
        try
        {
            _libraryStore.Save(data);
            saved = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't save your library:\n{ex.Message}", "RDP Hub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        RefreshGroups();
        RefreshConnections();
        RefreshCredentialsWindow();
        return saved;
    }

    private void SaveSettings(AppSettings settings)
    {
        _settings = settings;
        try
        {
            _settingsStore.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Couldn't save settings: {ex.Message}");
        }
    }

    private void OpenSettings()
    {
        var folder = Path.GetDirectoryName(_settingsStore.FilePath) ?? "";
        using var dialog = new SettingsDialog(_settings, folder, _data.Groups);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        var previous = _settings;
        SaveSettings(dialog.Result);
        ThemeManager.SetMode(_settings.Theme);
        if (previous.StatusRefreshSeconds != _settings.StatusRefreshSeconds)
        {
            StartStatusChecks();
        }
        RefreshGroups();
        RefreshConnections();
    }
}
