using System.Runtime.InteropServices;
using AxMSTSCLib;
using RdpHub.Core.Models;
using RdpHub.Core.Sessions;
using RdpHub.Platform;

namespace RdpHub.Sessions;

public enum SessionState
{
    Connecting,
    Connected,
    Disconnected,
}

public sealed record SessionEndedEventArgs(int Reason, string Message, bool IsUserInitiated, bool IsLogonFailure);

/// <summary>
/// One embedded remote desktop. Hosts the Windows RDP ActiveX control (mstscax.dll) and keeps the
/// remote desktop resolution matched to the pane size as the window is resized.
/// </summary>
public sealed partial class RdpSessionView : UserControl
{
    // Disconnect reasons from MS-RDPBCGR / mstscax: local, remote-by-user and remote-by-server are normal endings.
    private static readonly HashSet<int> NormalEndings = new() { 1, 2, 3 };
    private static readonly HashSet<int> LogonFailures = new() { 2055, 2567, 2823, 3335, 3591, 3847 };
    // "The remote computer requires Network Level Authentication, which your computer does not support."
    private const int NlaRequired = 2825;
    private static readonly TimeSpan ResizeDelay = TimeSpan.FromMilliseconds(350);
    private const int MaxResizeRetries = 3;

    private readonly AxMsRdpClient9NotSafeForScripting _rdp;
    private readonly System.Windows.Forms.Timer _resizeTimer;
    private readonly SessionOverlay _overlay;

    private (int Width, int Height) _appliedSize;
    private bool _canResizeLive;
    private int _resizeFailures;
    private bool _disposed;
    private bool _ended;
    private bool _reconnecting;
    private bool _signedIn;
    // Kept only while the tab is open, so Reconnect works without asking again (the RDP control holds it too).
    private StoredCredential? _credential;
    private int _keyboardHookMode;

    public RdpSessionView(Connection connection)
    {
        Connection = connection;
        Dock = DockStyle.Fill;
        BackColor = Color.Black;

        _rdp = new AxMsRdpClient9NotSafeForScripting { Dock = DockStyle.Fill };
        _overlay = new SessionOverlay();
        _overlay.ReconnectClicked += (_, _) => Reconnect();
        _overlay.CloseClicked += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        _resizeTimer = new System.Windows.Forms.Timer { Interval = (int)ResizeDelay.TotalMilliseconds };
        _resizeTimer.Tick += (_, _) => ApplyPaneSize();

        Controls.Add(_rdp);
        Controls.Add(_overlay);
        _overlay.BringToFront();
        _overlay.ShowBusy($"Connecting to {connection.Title}…");

        // Control events can still arrive while the view is being torn down; ignore them then.
        _rdp.OnConnected += (_, _) => { if (!_disposed) OnConnected(); };
        _rdp.OnLoginComplete += (_, _) => { if (!_disposed) OnLoginComplete(); };
        _rdp.OnDisconnected += (_, e) => OnDisconnected(e.discReason);
        _rdp.OnFatalError += (_, e) => OnDisconnected(-e.errorCode);
        // Ctrl+Alt+Break inside the session asks the container to toggle full screen.
        _rdp.OnRequestGoFullScreen += (_, _) => FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);
        _rdp.OnRequestLeaveFullScreen += (_, _) => FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    public Connection Connection { get; }

    public SessionState State { get; private set; } = SessionState.Connecting;

    public event EventHandler? StateChanged;

    public event EventHandler<SessionEndedEventArgs>? Ended;

    /// <summary>Raised once the remote desktop is signed in; the main window re-installs its hotkey hook then.</summary>
    public event EventHandler? LoggedIn;

    /// <summary>The user asked to close this tab from the disconnected screen.</summary>
    public event EventHandler? CloseRequested;

    public event EventHandler? FullScreenToggleRequested;

    /// <summary>
    /// The account this session signed in with, for acting on the remote session (signing it out). Null for a smart
    /// card sign-in: the card and PIN went straight to the control, so RDP Hub has no account to act with.
    /// </summary>
    public StoredCredential? SignedInAs => UsesSmartCard || SignsInAtPc ? null : _credential;

    /// <summary>Signed in with a smart card or security key certificate (and its PIN) rather than a password.</summary>
    public bool UsesSmartCard { get; private set; }

    /// <summary>Signs in on the PC's own sign-in screen, shown in the tab; RDP Hub sent no account.</summary>
    public bool SignsInAtPc { get; private set; }

    /// <param name="credential">
    /// The account to sign in with: a user name and password, only kept in memory while the tab is open, for reconnects.
    /// Or <see cref="StoredCredential.SmartCard"/>: the control asks for the card and PIN itself, each time it connects.
    /// Or <see cref="StoredCredential.AtPc"/>: no account; the PC shows its own sign-in screen.
    /// </param>
    public void Connect(StoredCredential credential, int keyboardHookMode)
    {
        _credential = credential;
        UsesSmartCard = credential.IsSmartCard;
        SignsInAtPc = credential.IsAtPc;
        _keyboardHookMode = keyboardHookMode;
        _ended = false;
        _reconnecting = false;
        _signedIn = false;

        // The ActiveX control has to exist (handle created) before its settings can be set.
        if (!_rdp.Created)
        {
            _rdp.CreateControl();
        }

        var (width, height) = SessionMath.DesktopSize(ClientSize.Width, ClientSize.Height);
        var scale = SessionMath.DesktopScale(DeviceDpi);
        _appliedSize = (width, height);

        _rdp.Server = Connection.Host;
        _rdp.DesktopWidth = width;
        _rdp.DesktopHeight = height;
        _rdp.ColorDepth = 32;

        var advanced = _rdp.AdvancedSettings9;
        advanced.RDPPort = Connection.Port;
        if (UsesSmartCard)
        {
            // The control's own Windows Security prompt, as in mstsc. Handing it a card certificate reference and PIN
            // instead fails with "The Local Security Authority cannot be contacted" (Windows' CredSSP can't open the
            // card's key on that path), while the same card works through this prompt.
            var prompts = (MSTSCLib.IMsRdpClientNonScriptable5)_rdp.GetOcx()!;
            prompts.AllowPromptingForCredentials = true;
            prompts.PromptForCredsOnClient = true;
            prompts.AllowCredentialSaving = false; // Nothing is saved for a card sign-in.
        }
        else if (!SignsInAtPc)
        {
            _rdp.UserName = credential.UserName;
            advanced.ClearTextPassword = credential.Password;
        }
        // CredSSP (Network Level Authentication) needs the account before the session starts. Without it the PC shows its
        // own sign-in screen instead; a PC that requires NLA refuses that (see NlaRequired).
        advanced.EnableCredSspSupport = !SignsInAtPc;
        // A card sign-in needs the card redirected: the remote PC reaches it that way to sign in (without it the sign-in fails
        // with "The Local Security Authority cannot be contacted"). Otherwise only ever turned on, so PCs that never chose
        // keep the control's default.
        if (Connection.RedirectSmartCards || UsesSmartCard)
        {
            advanced.RedirectSmartCards = true;
        }
        advanced.AuthenticationLevel = 2;          // Warn (with a prompt) if the server identity can't be verified.
        advanced.SmartSizing = false;              // Resize the real desktop instead of stretching pixels.
        advanced.RedirectClipboard = true;
        advanced.EnableAutoReconnect = true;
        advanced.BandwidthDetection = true;
        advanced.NetworkConnectionType = 6;        // LAN
        advanced.BitmapPersistence = 1;
        advanced.allowBackgroundInput = 1;
        advanced.GrabFocusOnConnect = true;
        advanced.ContainerHandledFullScreen = 1;   // RDP Hub's own window goes full screen, not the control.
        _rdp.SecuredSettings3.KeyboardHookMode = keyboardHookMode;

        SetExtendedProperty("DesktopScaleFactor", scale);
        SetExtendedProperty("DeviceScaleFactor", SessionMath.DeviceScale(scale));

        SetState(SessionState.Connecting, $"Connecting to {Connection.Title}…");
        _rdp.Connect();
    }

    /// <summary>Drops and re-opens the connection in the same tab, with the same credentials (or the same card and PIN).</summary>
    public void Reconnect()
    {
        if (_credential is null || _disposed)
        {
            return;
        }
        if (State == SessionState.Disconnected || !IsLive())
        {
            TryConnect();
            return;
        }
        // Wait for OnDisconnected, then connect again (see there).
        _reconnecting = true;
        Disconnect();
    }

    /// <summary>Connects with the remembered credentials, turning failures into the disconnected screen.</summary>
    private void TryConnect()
    {
        if (_disposed || _credential is not { } credential)
        {
            return;
        }
        try
        {
            Connect(credential, _keyboardHookMode);
        }
        catch (Exception ex) when (ex is COMException or AxHost.InvalidActiveXStateException or InvalidOperationException)
        {
            _reconnecting = false;
            SetState(SessionState.Disconnected, $"Couldn't reconnect: {ex.Message}");
        }
    }

    private bool IsLive()
    {
        try
        {
            return _rdp.IsHandleCreated && _rdp.Connected != 0;
        }
        catch (Exception ex) when (ex is COMException or AxHost.InvalidActiveXStateException)
        {
            return false;
        }
    }

    public void Disconnect()
    {
        if (State == SessionState.Disconnected || !_rdp.IsHandleCreated)
        {
            return;
        }
        try
        {
            if (_rdp.Connected != 0)
            {
                _rdp.Disconnect();
            }
        }
        catch (Exception ex) when (ex is COMException or AxHost.InvalidActiveXStateException)
        {
            // The control is already gone or never finished starting.
        }
    }

    public void FocusSession()
    {
        if (State == SessionState.Connected)
        {
            _rdp.Focus();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (State == SessionState.Connected && Visible)
        {
            _resizeTimer.Stop();
            _resizeTimer.Start();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        // A hidden session may have missed resizes; catch up when it is shown again.
        if (Visible && State == SessionState.Connected)
        {
            _resizeTimer.Stop();
            _resizeTimer.Start();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _resizeTimer.Stop();
            _resizeTimer.Dispose();
            DisposeChrome();
            EndRecording("its tab was closed"); // The file still finishes in the background.
            _disposed = true; // First, so the disconnect below raises no events into a closing window.
            Disconnect();
            try
            {
                _rdp.Dispose();
            }
            catch (Exception ex) when (ex is COMException or AxHost.InvalidActiveXStateException or InvalidOperationException)
            {
                // Tearing down an ActiveX control that already lost its session can throw; nothing left to clean.
            }
            _credential = null;
        }
        base.Dispose(disposing);
    }

    private void OnConnected()
    {
        if (!SignsInAtPc)
        {
            SetState(SessionState.Connecting, $"Signing in to {Connection.Title}…");
            return;
        }
        // The PC's own sign-in screen is the session from here on: show it and take the keyboard so typing goes to it.
        SetState(SessionState.Connected, "");
        if (Visible)
        {
            _rdp.Focus();
        }
    }

    private void OnLoginComplete()
    {
        _signedIn = true;
        _canResizeLive = true;
        _resizeFailures = 0;
        ResetAgentState();
        SetState(SessionState.Connected, "");
        LoggedIn?.Invoke(this, EventArgs.Empty);
        ApplyPaneSize();
    }

    private void ApplyPaneSize()
    {
        _resizeTimer.Stop();
        // On the PC's sign-in screen a resize would mean reconnecting and starting the sign-in over; sign-in catches up.
        if (State != SessionState.Connected || !_signedIn || !Visible || WindowState() == FormWindowState.Minimized)
        {
            return;
        }

        var size = SessionMath.DesktopSize(ClientSize.Width, ClientSize.Height);
        if (size == _appliedSize)
        {
            return;
        }

        var scale = SessionMath.DesktopScale(DeviceDpi);
        try
        {
            if (_canResizeLive)
            {
                var physicalWidth = (uint)(size.Width * 25.4 / DeviceDpi);
                var physicalHeight = (uint)(size.Height * 25.4 / DeviceDpi);
                _rdp.UpdateSessionDisplaySettings((uint)size.Width, (uint)size.Height, physicalWidth, physicalHeight, 0, scale, SessionMath.DeviceScale(scale));
            }
            else if (_rdp.Reconnect((uint)size.Width, (uint)size.Height) != MSTSCLib.ControlReconnectStatus.controlReconnectStarted)
            {
                return; // Reconnect is blocked right now; the next resize tries again.
            }
            _appliedSize = size;
            _resizeFailures = 0;
        }
        catch (COMException)
        {
            // Just after sign-in the session can briefly refuse resizing, so retry a few times. Servers older than
            // Windows 8.1 / 2012 R2 never accept it; for those, fall back to a quick reconnect at the new size.
            if (++_resizeFailures < MaxResizeRetries)
            {
                _resizeTimer.Start();
            }
            else
            {
                _canResizeLive = false;
            }
        }
    }

    private void OnDisconnected(int reason)
    {
        // A fatal error can be followed by a disconnect; report the session's end only once.
        if (_disposed || _ended)
        {
            return;
        }
        _canResizeLive = false;
        _signedIn = false;
        if (_reconnecting)
        {
            _reconnecting = false;
            SetState(SessionState.Connecting, $"Reconnecting to {Connection.Title}…");
            // Let the control finish tearing down the old connection before starting the new one.
            BeginInvoke(TryConnect);
            return;
        }
        _ended = true;
        EndRecording("the session ended");
        var message = DescribeReason(reason);
        SetState(SessionState.Disconnected, message);
        var userInitiated = NormalEndings.Contains(reason);
        Ended?.Invoke(this, new SessionEndedEventArgs(reason, message, userInitiated, LogonFailures.Contains(reason)));
    }

    private string DescribeReason(int reason)
    {
        if (reason < 0)
        {
            return $"The remote desktop control hit a fatal error ({-reason}).";
        }
        if (reason == NlaRequired && SignsInAtPc)
        {
            return $"{Connection.Title} requires Network Level Authentication, so it can't show its own sign-in screen. On that PC, " +
                "turn off “Allow connections only from computers running Remote Desktop with Network Level Authentication” " +
                "(System Properties → Remote), or edit this PC in RDP Hub and clear “Sign in on the PC's own sign-in screen”.";
        }
        try
        {
            var text = _rdp.GetErrorDescription((uint)reason, (uint)_rdp.ExtendedDisconnectReason);
            return string.IsNullOrWhiteSpace(text) ? $"Disconnected (code {reason})." : text;
        }
        catch (COMException)
        {
            return $"Disconnected (code {reason}).";
        }
    }

    private void SetState(SessionState state, string message)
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

    private void SetExtendedProperty(string name, uint value)
    {
        try
        {
            object boxed = value;
            ((MSTSCLib.IMsRdpExtendedSettings)_rdp.GetOcx()!).set_Property(name, ref boxed);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            // Scale factors are optional; the session still works at 100%.
        }
    }

    private FormWindowState WindowState() => FindForm()?.WindowState ?? FormWindowState.Normal;
}
