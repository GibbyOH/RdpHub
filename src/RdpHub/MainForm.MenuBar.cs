using RdpHub.Sessions;
using RdpHub.UI;
using RdpHub.UI.Fluent;

namespace RdpHub;

/// <summary>The menu bar between the title and the tabs: app commands, the open session's actions, and remote actions.</summary>
public sealed partial class MainForm
{
    private MenuBar _menuBar = null!;

    /// <summary>The session tab in front, or null on Home.</summary>
    private SessionView? ActiveSession => _activeKey as SessionView;

    private MenuBar BuildMenuBar()
    {
        var bar = new MenuBar();
        bar.AddMenu("File", BuildFileMenu());
        BuildSessionMenu(bar);
        BuildRemoteBarMenu(bar);
        return bar;
    }

    private ToolStripItem[] BuildFileMenu() => new ToolStripItem[]
    {
        FluentMenu.Item("Add PC…", Glyph.Add, (_, _) => { ShowTab(HomeKey); AddConnection(); }),
        FluentMenu.Item("Scan network", Glyph.Network, (_, _) => _ = ScanNetworkAsync(interactive: true)),
        FluentMenu.Item("Network scan settings…", Glyph.Network, (_, _) => EditScanSettings()),
        new ToolStripSeparator(),
        FluentMenu.Item("Import from Windows App", Glyph.Import, (_, _) => ImportFrom(ImportSource.WindowsApp)),
        FluentMenu.Item("Import from Remote Desktop (with groups)", Glyph.Import, (_, _) => ImportFrom(ImportSource.Legacy)),
        new ToolStripSeparator(),
        FluentMenu.Item("Back up PCs and groups…", Glyph.Save, (_, _) => _ = BackUpLibraryAsync()),
        FluentMenu.Item("Restore from backup…", Glyph.Import, (_, _) => _ = RestoreLibraryAsync()),
        new ToolStripSeparator(),
        FluentMenu.Item("Script library…", Glyph.CommandPrompt, (_, _) => ShowScriptLibrary()),
        FluentMenu.Item("Credentials…", Glyph.Key, (_, _) => ShowCredentials()),
        FluentMenu.Item("Agent access (MCP)…", Glyph.Remote, (_, _) => OpenAgentSettings()),
        FluentMenu.Item("Settings…", Glyph.Settings, (_, _) => OpenSettings()),
        new ToolStripSeparator(),
        FluentMenu.Item("Exit", Glyph.Close, (_, _) => Close()),
    };

    /// <summary>Actions on the session tab in front; they grey out on Home.</summary>
    private void BuildSessionMenu(MenuBar bar)
    {
        var ctrlAltDel = FluentMenu.Item("Send Ctrl+Alt+Del", Glyph.Keyboard, (_, _) => ActiveSession?.SendCtrlAltDel());
        var reconnect = FluentMenu.Item("Reconnect", Glyph.Refresh, (_, _) => ActiveSession?.Reconnect());
        var disconnect = FluentMenu.Item("Disconnect (keeps the session running)", Glyph.Disconnect, (_, _) => ActiveSession?.Disconnect());
        var signOut = FluentMenu.Item("Sign out…", Glyph.SignOut, (_, _) =>
        {
            if (ActiveSession is { } view) _ = SignOutOfSessionAsync(view);
        });
        var disconnectAll = FluentMenu.Item("Disconnect all", Glyph.Disconnect, (_, _) => DisconnectAllSessions());
        var signOutAll = FluentMenu.Item("Sign out of all…", Glyph.SignOut, (_, _) => _ = SignOutOfAllSessionsAsync());
        var fullScreen = FluentMenu.Item("Full screen", Glyph.FullScreen, (_, _) => ToggleFullScreen(), "Ctrl+Alt+Break");
        var stopRecording = FluentMenu.Item("Stop recording", Glyph.Cancel, (_, _) => StopRecordingsByUser());
        var previous = FluentMenu.Item("Previous session", Glyph.Back, (_, _) => CycleSession(-1));
        var next = FluentMenu.Item("Next session", Glyph.Forward, (_, _) => CycleSession(1));
        var list = FluentMenu.Item("Session list", Glyph.ListView,(_, _) => ToggleSidebar());
        var home = FluentMenu.Item("Home", Glyph.Home, (_, _) => ShowTab(HomeKey));

        var menu = bar.AddMenu("Session", new ToolStripItem[]
        {
            ctrlAltDel, reconnect, disconnect, signOut, new ToolStripSeparator(),
            disconnectAll, signOutAll, new ToolStripSeparator(),
            fullScreen, stopRecording, new ToolStripSeparator(),
            previous, next, list, home,
        });
        menu.DropDownOpening += (_, _) =>
        {
            var view = ActiveSession;
            var connected = view?.State == SessionState.Connected;
            ctrlAltDel.Enabled = connected;
            signOut.Enabled = connected && view?.Connection.IsVnc != true; // A VNC session has no Windows session to end.
            reconnect.Enabled = fullScreen.Enabled = view is not null;
            disconnect.Enabled = view is not null && view.State != SessionState.Disconnected;
            previous.Enabled = next.Enabled = list.Enabled = _sessions.Count > 0;
            disconnectAll.Enabled = _sessions.Any(s => s.State != SessionState.Disconnected);
            signOutAll.Enabled = SignedInSessions().Length > 0;
            home.Enabled = view is not null;
            stopRecording.Enabled = _sessions.Any(s => s.IsRecording);
            // Hotkeys can be changed in settings.json, so show the current ones.
            previous.ShortcutKeyDisplayString = _settings.Hotkeys.PreviousSession;
            next.ShortcutKeyDisplayString = _settings.Hotkeys.NextSession;
            list.ShortcutKeyDisplayString = _settings.Hotkeys.ToggleSidebar;
        };
    }

    /// <summary>The same remote actions as the right-click menu, for the open session's PC or the PCs selected on Home.</summary>
    private void BuildRemoteBarMenu(MenuBar bar)
    {
        var target = new ToolStripMenuItem { Enabled = false };
        var actions = BuildRemoteMenu().DropDownItems.Cast<ToolStripItem>().ToArray();
        var library = FluentMenu.Item("Script library…", Glyph.CommandPrompt, (_, _) => ShowScriptLibrary());
        var menu = bar.AddMenu("Remote", new ToolStripItem[] { target, new ToolStripSeparator() }
            .Concat(actions).Append(new ToolStripSeparator()).Append(library));
        menu.DropDownOpening += (_, _) =>
        {
            var selection = SelectedConnections();
            target.Text = selection.Count switch
            {
                0 => "Select a PC on Home, or open a session",
                1 => $"For {selection[0].Title}",
                _ => $"For {selection.Count} selected PCs",
            };
            foreach (var item in actions)
            {
                item.Enabled = selection.Count > 0 && (item.Text != "Signed-in users…" || selection.Count == 1);
            }
        };
    }
}
