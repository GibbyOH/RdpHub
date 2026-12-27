using System.Runtime.InteropServices;
using AxMSTSCLib;
using RdpHub.Core.Models;
using RdpHub.Core.Sessions;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>
/// One embedded remote desktop. Hosts the Windows RDP ActiveX control (mstscax.dll) and keeps the
/// remote desktop resolution matched to the pane size as the window is resized.
/// </summary>
public sealed partial class RdpSessionView : SessionView
{
    // Disconnect reasons from MS-RDPBCGR / mstscax: local, remote-by-user and remote-by-server are normal endings.
    private static readonly HashSet<int> NormalEndings = new() { 1, 2, 3 };
    // "The remote computer requires Network Level Authentication, which your computer does not support."
    private const int NlaRequired = 2825;
    private static readonly TimeSpan ResizeDelay = TimeSpan.FromMilliseconds(350);
    private const int MaxResizeRetries = 3;
    private const int MinPaneSize = 50; // Smaller only when the window is minimized.

    private readonly AxMsRdpClient9NotSafeForScripting _rdp;
    private readonly System.Windows.Forms.Timer _resizeTimer;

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
    private bool _usesSmartCard;
    private bool _signsInAtPc;

    public RdpSessionView(Connection connection) : base(connection)
    {
        _rdp = new AxMsRdpClient9NotSafeForScripting { Dock = DockStyle.Fill };
        _resizeTimer = new System.Windows.Forms.Timer { Interval = (int)ResizeDelay.TotalMilliseconds };
        _resizeTimer.Tick += (_, _) => ApplyPaneSize();

        Controls.Add(_rdp);
        SetState(SessionState.Connecting, $"Connecting to {connection.Title}…"); // Keeps the overlay on top.

        // Control events can still arrive while the view is being torn down; ignore them then.
        _rdp.OnConnected += (_, _) => { if (!_disposed) OnConnected(); };
        _rdp.OnLoginComplete += (_, _) => { if (!_disposed) OnLoginComplete(); };
        _rdp.OnDisconnected += (_, e) => OnDisconnected(e.discReason);
        _rdp.OnFatalError += (_, e) => OnDisconnected(-e.errorCode);
        // Ctrl+Alt+Break inside the session asks the container to toggle full screen.
        _rdp.OnRequestGoFullScreen += (_, _) => RequestFullScreenToggle();
        _rdp.OnRequestLeaveFullScreen += (_, _) => RequestFullScreenToggle();
    }

    /// <summary>
    /// The account this session signed in with, for acting on the remote session (signing it out). Null for a smart
    /// card sign-in: the card and PIN went straight to the control, so RDP Hub has no account to act with.
    /// </summary>
    public override StoredCredential? SignedInAs => UsesSmartCard || SignsInAtPc ? null : _credential;

    public override bool UsesSmartCard => _usesSmartCard;

    public override bool SignsInAtPc => _signsInAtPc;

    protected override bool IsClosed => _disposed;

    /// <param name="credential">
    /// The account to sign in with: a user name and password, only kept in memory while the tab is open, for reconnects.
    /// Or <see cref="StoredCredential.SmartCard"/>: the control asks for the card and PIN itself, each time it connects.
    /// Or <see cref="StoredCredential.AtPc"/>: no account; the PC shows its own sign-in screen.
    /// </param>
    public override void Connect(StoredCredential credential, int keyboardHookMode)
    {
        _credential = credential;
        _usesSmartCard = credential.IsSmartCard;
        _signsInAtPc = credential.IsAtPc;
        _keyboardHookMode = keyboardHookMode;
        _ended = false;
        _reconnecting = false;
        _signedIn = false;

        // The ActiveX control has to exist (handle created) before its settings can be set.
        if (!_rdp.Created)
        {
            _rdp.CreateControl();
        }

        var pane = ClientSize.Width < MinPaneSize || ClientSize.Height < MinPaneSize ? FallbackSize : ClientSize;
        var (width, height) = SessionMath.DesktopSize(pane.Width, pane.Height);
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
        advanced.GrabFocusOnConnect = false;       // The main window focuses the tab in front; a session an agent opened never takes the keyboard.
        advanced.ContainerHandledFullScreen = 1;   // RDP Hub's own window goes full screen, not the control.
        _rdp.SecuredSettings3.KeyboardHookMode = keyboardHookMode;

        SetExtendedProperty("DesktopScaleFactor", scale);
        SetExtendedProperty("DeviceScaleFactor", SessionMath.DeviceScale(scale));

        SetState(SessionState.Connecting, $"Connecting to {Connection.Title}…");
        _rdp.Connect();
    }

    /// <summary>Drops and re-opens the connection in the same tab, with the same credentials (or the same card and PIN).</summary>
    public override void Reconnect()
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

    public override void Disconnect()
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

    public override void FocusSession()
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
        // The PC's own sign-in screen is the session from here on. If this tab is in front, the main window gives it the keyboard.
        SetState(SessionState.Connected, "");
    }

    private void OnLoginComplete()
    {
        _signedIn = true;
        _canResizeLive = true;
        _resizeFailures = 0;
        ResetAgentState();
        SetState(SessionState.Connected, "");
        RaiseLoggedIn();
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
        RaiseEnded(new SessionEndedEventArgs(reason, message, userInitiated,
            RdpSignInFailures.IsSignInFailure(reason), RdpSignInFailures.IsWrongPassword(reason)));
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
