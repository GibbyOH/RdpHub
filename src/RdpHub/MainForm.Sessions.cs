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
    private readonly List<SessionView> _sessions = new();
    private static readonly TimeSpan RecordingFinishTimeout = TimeSpan.FromSeconds(5);
    private object _activeKey = HomeKey;

    /// <param name="chooseAccount">"Connect as…": ask which account to use even when the PC has one saved.</param>
    private void ConnectSelected(bool chooseAccount = false)
    {
        foreach (var connection in SelectedConnections())
        {
            ConnectTo(connection, chooseAccount);
        }
    }

    /// <param name="inBackground">An agent asked for it: the user's own tab stays in front.</param>
    private void ConnectTo(Connection? stale, bool chooseAccount = false, bool inBackground = false)
    {
        if (stale is null || Current(stale) is not { } connection)
        {
            return;
        }

        // One tab per PC: re-opening a connected PC just switches to it.
        var existing = _sessions.FirstOrDefault(s => s.Connection.Id == connection.Id);
        if (existing is not null && existing.State != SessionState.Disconnected)
        {
            if (!inBackground)
            {
                ShowTab(existing);
            }
            return;
        }
        if (existing is not null)
        {
            inBackground &= !ReferenceEquals(_activeKey, existing); // The new session takes the place of the ended one in front.
            RemoveSession(existing);
        }

        // Signing in at the PC sends no account at all. A smart card only profile goes straight to the session's Windows
        // Security prompt (card and PIN); nothing is saved. "Connect as…" always asks, whatever the PC is set to.
        // A VNC PC (a Mac) has no smart cards or Windows sign-in screen: just its account, saved or asked for.
        var credential = chooseAccount ? AskCredential(connection, problem: null)
            : connection.IsVnc ? ResolveCredential(connection, problem: null)
            : connection.SignInAtPc ? StoredCredential.AtPc
            : UsesCardProfile(connection) ? StoredCredential.SmartCard
            : ResolveCredential(connection, problem: null);
        // The prompt may have set the PC's account, so start from the saved PC rather than the one read before it.
        if (credential is null || Current(connection) is not { } latest)
        {
            return;
        }
        StartSession(latest, credential, inBackground);
    }

    /// <param name="credential">A user name and password, or a smart card certificate and PIN.</param>
    /// <param name="inBackground">Leave the user's own tab in front.</param>
    private void StartSession(Connection connection, StoredCredential credential, bool inBackground = false)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        // One live tab per PC, even if a retry races with the user re-opening it.
        var open = _sessions.FirstOrDefault(s => s.Connection.Id == connection.Id && s.State != SessionState.Disconnected);
        if (open is not null)
        {
            if (!inBackground)
            {
                ShowTab(open);
            }
            return;
        }

        SessionView view;
        try
        {
            view = connection.IsVnc ? new VncSessionView(connection) { Visible = false } : new RdpSessionView(connection) { Visible = false };
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            MessageBox.Show(this, $"The Windows Remote Desktop control (mstscax.dll) couldn't be loaded:\n{ex.Message}", "RDP Hub",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        view.OpenedByAgent = inBackground;
        view.FallbackSize = _paneSize;
        view.StateChanged += (_, _) => OnSessionStateChanged(view);
        view.LoggedIn += (_, _) => ReinstallHotkeys();
        view.Ended += (_, e) => OnSessionEnded(view, e);
        view.CloseRequested += (_, _) => RemoveSession(view);
        view.FullScreenToggleRequested += (_, _) => BeginInvoke(ToggleFullScreen);
        view.RecordingChanged += (_, e) => OnRecordingChanged(view, e);

        _sessions.Add(view);
        _content.Controls.Add(view);
        _tabStrip.AddTab(view, connection.Title);
        if (inBackground)
        {
            // Behind the tab in front rather than hidden, since the control can only start in a visible window. It stays in
            // the main window until it's signed in, so any prompt of its own (a certificate, a card PIN) opens where the user is.
            view.SendToBack();
            view.Visible = true;
            SetStatus($"An agent opened {connection.Title} in a background tab.");
        }
        else
        {
            ShowTab(view);
        }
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
            // A card's user name is a certificate reference, not something to show or reuse; a profile's lives in the profile.
            UserName = connection.UserName
                ?? (credential.IsSmartCard || credential.IsAtPc || ActiveProfile(connection) is not null ? null : credential.UserName),
        }));
    }

    /// <summary>Uses the PC's credential profile or saved password when there is one, otherwise asks.</summary>
    private StoredCredential? ResolveCredential(Connection connection, string? problem)
    {
        if (problem is null && SavedCredential(connection) is { } saved)
        {
            return saved;
        }
        return AskCredential(connection, problem);
    }

    /// <summary>
    /// The sign-in prompt: one of the saved accounts, the PC's own saved password, another account typed in, or "Use smart
    /// card" for the session's own Windows Security card prompt. Null if the user cancelled.
    /// </summary>
    private StoredCredential? AskCredential(Connection connection, string? problem)
    {
        var current = Current(connection) ?? connection;
        // An agent chose this PC's address, so the saved accounts aren't offered to it until the user has edited it.
        var reviewed = current.Source != ConnectionSource.AddedByAgent;
        // A VNC PC can't use a smart card account, so those aren't offered for it.
        var profiles = !reviewed ? Array.Empty<CredentialProfile>()
            : current.IsVnc ? _data.CredentialProfiles.Where(p => !p.SmartCardOnly).ToArray()
            : _data.CredentialProfiles;
        using var dialog = new SignInDialog(current, profiles,
            ActiveProfile(current) is { SmartCardOnly: true } && current.IsVnc ? null : ActiveProfile(current), OwnCredential(current)?.UserName,
            current.UserName ?? (current.IsVnc ? null : LastUserName()), problem, canKeepChoice: reviewed, hasPassword: HasProfilePassword);
        var result = dialog.ShowDialog(this);
        if (result == SignInDialog.SmartCardChosen)
        {
            return StoredCredential.SmartCard;
        }
        return result == DialogResult.OK ? ApplySignIn(current, dialog) : null;
    }

    private void TryDeleteCredential(Connection connection)
    {
        try
        {
            CredentialStore.Delete(CredentialKey(connection));
        }
        catch (Win32Exception ex)
        {
            SetStatus($"Couldn't remove the saved password for {connection.Host}: {ex.Message}");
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

    private void OnSessionStateChanged(SessionView view)
    {
        _tabStrip.SetStatus(view, SessionColor(view));
        if (ReferenceEquals(_activeKey, view) && view.State == SessionState.Connected)
        {
            view.FocusSession();
        }
        else if (!ReferenceEquals(_activeKey, view) && view.State != SessionState.Connecting)
        {
            PutAway(view); // Opened by an agent behind the tab in front.
        }
        RefreshConnections();
    }

    private void OnSessionEnded(SessionView view, SessionEndedEventArgs e)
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
            // A smart card sign-in that failed keeps its tab open showing why; Reconnect shows the card prompt again. No saved
            // password was used, so nothing is forgotten.
            if (e.IsLogonFailure && !view.UsesSmartCard && !view.SignsInAtPc)
            {
                // A VNC session has no Windows account to act with (SignedInAs), but its failed password is still the one to forget.
                var failed = view.Connection.IsVnc ? view.AttemptedCredential : view.SignedInAs;
                var staysInBackground = view.OpenedByAgent && !ReferenceEquals(_activeKey, view);
                RemoveSession(view);
                // A password that failed: forget it if it was this PC's own saved one, and ask again. A profile's password is
                // shared by other PCs, so it stays; the prompt offers to update it. So does the password of an account that's
                // locked, disabled or expired: it's still right once the account works again.
                if (e.IsWrongPassword && failed is not null && OwnCredential(view.Connection) == failed)
                {
                    TryDeleteCredential(view.Connection);
                }
                var credential = ResolveCredential(view.Connection, $"Sign-in failed: {e.Message}");
                if (credential is not null && Current(view.Connection) is { } connection)
                {
                    StartSession(connection, credential, inBackground: staysInBackground);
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

    private void CloseSession(SessionView? view)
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

    /// <summary>The window title for a session tab, flagged while it's being recorded so the user always knows.</summary>
    private static string SessionWindowTitle(SessionView view) =>
        (view.IsRecording ? "● Recording — " : "") + $"{view.Connection.Title} — RDP Hub";

    private void OnRecordingChanged(SessionView view, RecordingChangedEventArgs e)
    {
        if (IsDisposed)
        {
            return;
        }
        // The session may be recorded while another tab is in front, so its own tab says so too.
        _tabStrip.SetTitle(view, (view.IsRecording ? "● " : "") + view.Connection.Title);
        if (ReferenceEquals(_activeKey, view))
        {
            Text = SessionWindowTitle(view);
        }
        if (e.Started)
        {
            SetStatus($"Recording {view.Connection.Title} to {e.Path}");
        }
        else if (e.Result is { } done)
        {
            SetStatus($"Saved a {done.Length.TotalSeconds:0}-second recording of {view.Connection.Title} ({done.StopReason}): {done.Path}");
        }
        else
        {
            SetStatus($"Recording {view.Connection.Title} failed: {e.Error?.Message}");
        }
    }

    /// <summary>Session → Stop recording: the user can always end an agent's recording. Each file finishes in the background.</summary>
    private void StopRecordingsByUser()
    {
        foreach (var view in _sessions.Where(s => s.IsRecording).ToArray())
        {
            _ = view.StopRecordingAsync("you stopped it"); // The result arrives through RecordingChanged.
        }
    }

    /// <summary>
    /// Stops every recording and gives their files a few seconds to finish, so quitting doesn't leave an unplayable MP4.
    /// Safe to wait on: the encoders never need this (UI) thread.
    /// </summary>
    private void FinishRecordings()
    {
        var finishing = _sessions.Where(s => s.IsRecording).Select(s => s.StopRecordingAsync("RDP Hub was closed")).ToArray();
        if (finishing.Length == 0)
        {
            return;
        }
        try
        {
            Task.WaitAll(finishing, RecordingFinishTimeout);
        }
        catch (AggregateException)
        {
            // A failed recording has nothing left to finish.
        }
    }

    private void RemoveSession(SessionView view)
    {
        var index = _sessions.IndexOf(view);
        if (index < 0)
        {
            return;
        }
        HideSidebar(); // It may be showing this session's thumbnail, which Dispose frees.
        ForgetAgentGrants(view.AgentSessionId);
        ForgetTurns(view);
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

    private static Color SessionColor(SessionView view) => view.State switch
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
        (_activeKey as SessionView)?.CaptureThumbnail();
        if (_fullScreen && key is not SessionView)
        {
            ToggleFullScreen();
        }
        _activeKey = key;
        _tabStrip.SetSelected(key);
        _home.Visible = ReferenceEquals(key, HomeKey);
        foreach (var session in _sessions)
        {
            if (ReferenceEquals(session, key))
            {
                BringBack(session);
            }
            else
            {
                PutAway(session);
            }
        }
        // Re-install the keyboard hook so it stays ahead of the session's own keyboard capture.
        ReinstallHotkeys();
        if (key is SessionView view)
        {
            Text = SessionWindowTitle(view);
            if (!view.IsInBackground)
            {
                view.FocusSession();
            }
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
        var current = _activeKey is SessionView view ? _sessions.IndexOf(view) : -1;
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
        (_activeKey as SessionView)?.CaptureThumbnail();
        var entries = new List<SidebarEntry> { new(HomeKey, "Home", $"{_data.Connections.Count} saved PCs", Ui.P.Accent) };
        entries.AddRange(_sessions.Select(s => new SidebarEntry(s, s.Connection.Title, s.Connection.Address, SessionColor(s), s.Thumbnail)));
        _sidebar.ShowOver(_content, entries, _activeKey);
        if (_activeKey is SessionView covered)
        {
            covered.IsCovered = true;
        }
    }

    private void HideSidebar()
    {
        if (!_sidebar.Visible)
        {
            return;
        }
        _sidebar.Visible = false;
        if (_activeKey is SessionView view)
        {
            view.IsCovered = false;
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
        if (!_fullScreen && _activeKey is not SessionView)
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
        (_activeKey as SessionView)?.FocusSession();
    }

    private void ReinstallHotkeys()
    {
        // The Windows key goes to a focused VNC session (a Mac reads it as Command) instead of opening Start.
        _hotkeys.WindowsKeyHandler = (key, down) =>
            _activeKey is VncSessionView { HasKeyboardFocus: true } vnc && vnc.OnKey(key, 0, false, down);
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
        foreach (var connection in WindowsOnly(SelectedConnections(), "Open in a separate window"))
        {
            var file = Path.Combine(Path.GetTempPath(), $"RdpHub-{connection.Id:N}.rdp");
            try
            {
                // A PC that signs in with a profile has no user name of its own; prefill the profile's.
                File.WriteAllText(file, SessionMath.BuildRdpFile(connection with { UserName = connection.UserName ?? PasswordProfile(connection)?.UserName },
                    smartCard: UsesCardProfile(connection))); // Ignored when the PC signs in at its own screen.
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
