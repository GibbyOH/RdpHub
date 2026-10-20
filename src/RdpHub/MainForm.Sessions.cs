using System.ComponentModel;
using System.Diagnostics;
using RdpHub.Core.Models;
using RdpHub.Core.Sessions;
using RdpHub.Platform;
using RdpHub.Sessions;
using RdpHub.UI;
using RdpHub.UI.Fluent;

namespace RdpHub;

/// <summary>Embedded sessions: opening, switching (tabs, hotkeys, sidebar) and closing.</summary>
public sealed partial class MainForm
{
    private readonly List<RdpSessionView> _sessions = new();
    private object _activeKey = HomeKey;

    private void ConnectSelected()
    {
        foreach (var connection in SelectedConnections())
        {
            ConnectTo(connection);
        }
    }

    private void ConnectTo(Connection? stale)
    {
        if (stale is null || Current(stale) is not { } connection)
        {
            return;
        }

        // One tab per PC: re-opening a connected PC just switches to it.
        var existing = _sessions.FirstOrDefault(s => s.Connection.Id == connection.Id);
        if (existing is not null && existing.State != SessionState.Disconnected)
        {
            ShowTab(existing);
            return;
        }
        if (existing is not null)
        {
            RemoveSession(existing);
        }

        // Smart card PCs use the Windows Security prompt (card certificate and PIN) every time; nothing is saved.
        if (connection.SignIn == SignInMethod.SmartCard)
        {
            if (AskSmartCard(connection, problem: null) is { } card)
            {
                StartSession(connection, card);
            }
            return;
        }
        var credential = ResolveCredential(connection, problem: null);
        if (credential is null)
        {
            return;
        }
        StartSession(connection, credential);
    }

    private StoredCredential? AskSmartCard(Connection connection, string? problem)
    {
        try
        {
            return SmartCardPrompt.Ask(this, connection.Title, problem);
        }
        catch (Win32Exception ex)
        {
            SetStatus($"Couldn't show the smart card prompt: {ex.Message}");
            return null;
        }
    }

    /// <param name="credential">A user name and password, or a smart card certificate and PIN.</param>
    private void StartSession(Connection connection, StoredCredential credential)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        // One live tab per PC, even if a retry races with the user re-opening it.
        var open = _sessions.FirstOrDefault(s => s.Connection.Id == connection.Id && s.State != SessionState.Disconnected);
        if (open is not null)
        {
            ShowTab(open);
            return;
        }

        RdpSessionView view;
        try
        {
            view = new RdpSessionView(connection) { Visible = false };
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            MessageBox.Show(this, $"The Windows Remote Desktop control (mstscax.dll) couldn't be loaded:\n{ex.Message}", "RDP Hub",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        view.StateChanged += (_, _) => OnSessionStateChanged(view);
        view.LoggedIn += (_, _) => ReinstallHotkeys();
        view.Ended += (_, e) => OnSessionEnded(view, e);
        view.CloseRequested += (_, _) => RemoveSession(view);
        view.FullScreenToggleRequested += (_, _) => BeginInvoke(ToggleFullScreen);

        _sessions.Add(view);
        _content.Controls.Add(view);
        _tabStrip.AddTab(view, connection.Title);
        ShowTab(view);
        _content.PerformLayout(); // The view must have its real size before the desktop size is chosen.

        try
        {
            view.Connect(credential, _settings.KeyboardHookMode);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
            or AxHost.InvalidActiveXStateException)
        {
            RemoveSession(view);
            MessageBox.Show(this, $"Couldn't start the remote desktop control:\n{ex.Message}", connection.Title,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        SaveLibrary(_data.WithConnection(connection with
        {
            LastConnectedAt = DateTimeOffset.UtcNow,
            // A card's user name is a certificate reference, not something to show or reuse.
            UserName = connection.UserName ?? (SmartCardPrompt.IsCardCredential(credential.UserName) ? null : credential.UserName),
        }));
    }

    /// <summary>Uses a saved password when there is one, otherwise asks.</summary>
    private StoredCredential? ResolveCredential(Connection connection, string? problem)
    {
        StoredCredential? saved = null;
        try
        {
            saved = problem is null ? CredentialStore.Read(connection.Host) : null;
        }
        catch (Win32Exception ex)
        {
            SetStatus($"Couldn't read saved password: {ex.Message}");
        }
        if (saved is not null)
        {
            return saved;
        }

        using var dialog = new CredentialDialog(connection, connection.UserName ?? LastUserName(), problem);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Credential is null)
        {
            return null;
        }
        if (dialog.Remember)
        {
            try
            {
                CredentialStore.Write(connection.Host, dialog.Credential);
            }
            catch (Win32Exception ex)
            {
                SetStatus($"Couldn't save password: {ex.Message}");
            }
        }
        return dialog.Credential;
    }

    private void TryDeleteCredential(string host)
    {
        try
        {
            CredentialStore.Delete(host);
        }
        catch (Win32Exception ex)
        {
            SetStatus($"Couldn't remove the saved password for {host}: {ex.Message}");
        }
    }

    /// <summary>Disconnects every session before the window closes, so none is torn down mid-connection.</summary>
    private void DisconnectAll()
    {
        foreach (var session in _sessions.ToArray())
        {
            session.Disconnect();
        }
    }

    private string? LastUserName() =>
        _data.Connections.Where(c => c.UserName is not null).OrderByDescending(c => c.LastConnectedAt).FirstOrDefault()?.UserName;

    private void OnSessionStateChanged(RdpSessionView view)
    {
        _tabStrip.SetStatus(view, SessionColor(view));
        if (ReferenceEquals(_activeKey, view) && view.State == SessionState.Connected)
        {
            view.FocusSession();
        }
        RefreshConnections();
    }

    private void OnSessionEnded(RdpSessionView view, SessionEndedEventArgs e)
    {
        if (IsDisposed || Disposing || !IsHandleCreated)
        {
            return;
        }
        // Let the control finish its own disconnect handling before the view is torn down.
        BeginInvoke(() =>
        {
            // The tab may have been closed, or the window shut, before this ran.
            if (IsDisposed || !_sessions.Contains(view))
            {
                return;
            }
            if (e.IsLogonFailure)
            {
                RemoveSession(view);
                // Smart card PC (wrong PIN, wrong certificate…): show the card prompt again with the reason.
                // Checked on the current settings, so a PC switched to smart card while its tab was open is handled too.
                if (Current(view.Connection) is { SignIn: SignInMethod.SmartCard } cardPc)
                {
                    if (AskSmartCard(cardPc, $"Sign-in failed: {e.Message}") is { } card)
                    {
                        StartSession(cardPc, card);
                    }
                    return;
                }
                // A password that failed: forget it and ask again.
                TryDeleteCredential(view.Connection.Host);
                var credential = ResolveCredential(view.Connection, $"Sign-in failed: {e.Message}");
                if (credential is not null && Current(view.Connection) is { } connection)
                {
                    StartSession(connection, credential);
                }
                return;
            }
            if (e.IsUserInitiated)
            {
                RemoveSession(view);
                return;
            }
            // Unexpected drop: keep the tab open showing why, so the user can read it and close or retry.
            SetStatus($"{view.Connection.Title}: {e.Message}");
        });
    }

    private void CloseSession(RdpSessionView? view)
    {
        if (view is null)
        {
            return;
        }
        if (view.State == SessionState.Disconnected)
        {
            RemoveSession(view);
            return;
        }
        view.Disconnect(); // Ended fires next and removes the tab.
    }

    private void RemoveSession(RdpSessionView view)
    {
        var index = _sessions.IndexOf(view);
        if (index < 0)
        {
            return;
        }
        HideSidebar(); // It may be showing this session's thumbnail, which Dispose frees.
        ForgetAgentGrants(view.AgentSessionId);
        _sessions.RemoveAt(index);
        _tabStrip.RemoveTab(view);
        if (ReferenceEquals(_activeKey, view))
        {
            ShowTab(_sessions.Count == 0 ? HomeKey : _sessions[Math.Min(index, _sessions.Count - 1)]);
        }
        _content.Controls.Remove(view);
        view.Dispose();
        RefreshConnections();
    }

    private static Color SessionColor(RdpSessionView view) => view.State switch
    {
        SessionState.Connected => Ui.P.Success,
        SessionState.Connecting => Ui.P.Caution,
        _ => Ui.P.Offline,
    };

    private void ShowTab(object key)
    {
        // The switcher holds references to thumbnails that the capture below may replace.
        HideSidebar();
        // Picture the session we're leaving while it is still on screen, for the switcher.
        (_activeKey as RdpSessionView)?.CaptureThumbnail();
        if (_fullScreen && key is not RdpSessionView)
        {
            ToggleFullScreen();
        }
        _activeKey = key;
        _tabStrip.SetSelected(key);
        _home.Visible = ReferenceEquals(key, HomeKey);
        foreach (var session in _sessions)
        {
            session.Visible = ReferenceEquals(session, key);
        }
        // Re-install the keyboard hook so it stays ahead of the session's own keyboard capture.
        ReinstallHotkeys();
        if (key is RdpSessionView view)
        {
            Text = $"{view.Connection.Title} — RDP Hub";
            view.FocusSession();
        }
        else
        {
            Text = "RDP Hub";
            _view.Focus();
        }
    }

    private void CycleSession(int step)
    {
        HideSidebar();
        var current = _activeKey is RdpSessionView view ? _sessions.IndexOf(view) : -1;
        var next = SessionMath.Cycle(_sessions.Count, current, step);
        if (next >= 0)
        {
            ShowTab(_sessions[next]);
        }
        else
        {
            SetStatus("No open sessions. Double-click a PC to connect.");
        }
    }

    private void ToggleSidebar()
    {
        if (_sidebar.Visible)
        {
            HideSidebar();
            return;
        }
        // Refresh the current session's picture before the switcher covers part of it.
        (_activeKey as RdpSessionView)?.CaptureThumbnail();
        var entries = new List<SidebarEntry> { new(HomeKey, "Home", $"{_data.Connections.Count} saved PCs", Ui.P.Accent) };
        entries.AddRange(_sessions.Select(s => new SidebarEntry(s, s.Connection.Title, s.Connection.Address, SessionColor(s), s.Thumbnail)));
        _sidebar.ShowOver(_content, entries, _activeKey);
    }

    private void HideSidebar()
    {
        if (!_sidebar.Visible)
        {
            return;
        }
        _sidebar.Visible = false;
        if (_activeKey is RdpSessionView view)
        {
            view.FocusSession();
        }
    }

    private bool _fullScreen;

    private Rectangle _restoreBounds;
    private FormWindowState _restoreState;

    /// <summary>
    /// Full screen for the active session: the window covers the monitor without borders, tabs or status bar,
    /// and the session resizes to fill it. Ctrl+Alt+Break or the session toolbar toggles it.
    /// </summary>
    private void ToggleFullScreen()
    {
        if (!_fullScreen && _activeKey is not RdpSessionView)
        {
            return;
        }
        _fullScreen = !_fullScreen;
        SuspendLayout();
        if (_fullScreen)
        {
            _restoreState = WindowState;
            _restoreBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            WindowState = FormWindowState.Normal;
            // Strip caption and frame with Win32 styles. Changing FormBorderStyle instead can make WinForms
            // recreate the window handle, which would tear down every embedded RDP session.
            WindowChrome.SetFrameless(Handle, true);
            Bounds = Screen.FromControl(this).Bounds;
        }
        else
        {
            WindowChrome.SetFrameless(Handle, false);
            Bounds = _restoreBounds;
            WindowState = _restoreState;
            ThemeManager.ApplyWindowChrome(this);
        }
        _menuBar.Visible = !_fullScreen;
        _tabStrip.Visible = !_fullScreen;
        _statusBar.Visible = !_fullScreen;
        ResumeLayout();
        (_activeKey as RdpSessionView)?.FocusSession();
    }

    private void ReinstallHotkeys()
    {
        try
        {
            _hotkeys.Install();
        }
        catch (Win32Exception ex)
        {
            SetStatus($"Hotkeys unavailable: {ex.Message}");
        }
    }

    private void OpenExternally()
    {
        foreach (var connection in SelectedConnections())
        {
            var file = Path.Combine(Path.GetTempPath(), $"RdpHub-{connection.Id:N}.rdp");
            try
            {
                File.WriteAllText(file, SessionMath.BuildRdpFile(connection));
            }
            catch (InvalidOperationException ex)
            {
                SetStatus($"Can't open {connection.Title}: {ex.Message} Edit the PC to fix its address.");
                continue;
            }
            Process.Start(new ProcessStartInfo("mstsc.exe", $"\"{file}\"") { UseShellExecute = false });
            SaveLibrary(_data.WithConnection(connection with { LastConnectedAt = DateTimeOffset.UtcNow }));
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F) && ReferenceEquals(_activeKey, HomeKey))
        {
            _search.SelectAll();
            return true;
        }
        if (keyData == (Keys.Control | Keys.N) && ReferenceEquals(_activeKey, HomeKey))
        {
            AddConnection();
            return true;
        }
        if (keyData == Keys.Escape && _sidebar.Visible)
        {
            HideSidebar();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
