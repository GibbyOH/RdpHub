using RdpHub.Agent;
using RdpHub.Core.Input;
using RdpHub.Core.Models;
using RdpHub.Platform;

namespace RdpHub.Sessions;

public enum SessionState
{
    Connecting,
    Connected,
    Disconnected,
}

/// <param name="IsLogonFailure">The sign-in failed, for any reason to do with the account.</param>
/// <param name="IsWrongPassword">It failed because of the password itself, so a saved one is no good any more.</param>
public sealed record SessionEndedEventArgs(int Reason, string Message, bool IsUserInitiated, bool IsLogonFailure, bool IsWrongPassword);

/// <summary>
/// One session tab: an RDP desktop (<see cref="RdpSessionView"/>) or a VNC screen (<see cref="VncSessionView"/>). Shows
/// the connecting / disconnected overlay, and does what doesn't depend on the protocol: thumbnails for the switcher,
/// recording, and the agent's screenshots and pointer.
/// </summary>
public abstract partial class SessionView : UserControl, ISessionDriver
{
    private readonly SessionOverlay _overlay;

    protected SessionView(Connection connection)
    {
        Connection = connection;
        Dock = DockStyle.Fill;
        BackColor = Color.Black;
        _overlay = new SessionOverlay();
        _overlay.ReconnectClicked += (_, _) => Reconnect();
        _overlay.CloseClicked += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        Controls.Add(_overlay);
        _overlay.ShowBusy($"Connecting to {connection.Title}…");
    }

    public Connection Connection { get; }

    public SessionState State { get; private set; } = SessionState.Connecting;

    public event EventHandler? StateChanged;

    public event EventHandler<SessionEndedEventArgs>? Ended;

    /// <summary>Raised once the session is signed in; the main window re-installs its hotkey hook then.</summary>
    public event EventHandler? LoggedIn;

    /// <summary>The user asked to close this tab from the disconnected screen.</summary>
    public event EventHandler? CloseRequested;

    public event EventHandler? FullScreenToggleRequested;

    /// <summary>
    /// The Windows account this session signed in with, for signing it out remotely. Null when there is none to act with
    /// (a smart card, the PC's own sign-in screen, or a VNC session).
    /// </summary>
    public virtual StoredCredential? SignedInAs => null;

    /// <summary>The account this tab tried to sign in with, whatever the protocol; for forgetting a password that failed.</summary>
    public virtual StoredCredential? AttemptedCredential => SignedInAs;

    /// <summary>Signed in with a smart card or security key certificate (and its PIN) rather than a password.</summary>
    public virtual bool UsesSmartCard => false;

    /// <summary>Signs in on the PC's own sign-in screen, shown in the tab; RDP Hub sent no account.</summary>
    public virtual bool SignsInAtPc => false;

    /// <summary>Starts connecting with <paramref name="credential"/> (kept in memory while the tab is open, for reconnects).</summary>
    public abstract void Connect(StoredCredential credential, int keyboardHookMode);

    /// <summary>Drops and re-opens the connection in the same tab, with the same account.</summary>
    public abstract void Reconnect();

    public abstract void Disconnect();

    public abstract void FocusSession();

    public abstract void SendCtrlAltDel();

    /// <summary>The view is being torn down; capture and input must stop.</summary>
    protected virtual bool IsClosed => IsDisposed || Disposing;

    protected void SetState(SessionState state, string message)
    {
        State = state;
        switch (state)
        {
            case SessionState.Connecting:
                _overlay.ShowBusy(message);
                break;
            case SessionState.Disconnected:
                _overlay.ShowEnded($"Disconnected from {Connection.Title}", message);
                break;
        }
        _overlay.Visible = state != SessionState.Connected;
        if (_overlay.Visible)
        {
            _overlay.BringToFront();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    protected void RaiseEnded(SessionEndedEventArgs e) => Ended?.Invoke(this, e);

    protected void RaiseLoggedIn() => LoggedIn?.Invoke(this, EventArgs.Empty);

    protected void RequestFullScreenToggle() => FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeChrome();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            DisposeStage();
        }
    }
}
