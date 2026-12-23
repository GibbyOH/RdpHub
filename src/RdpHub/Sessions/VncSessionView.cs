using PixelFormat = System.Drawing.Imaging.PixelFormat;
using ImageLockMode = System.Drawing.Imaging.ImageLockMode;
using System.Net.Sockets;
using RdpHub.Core.Models;
using RdpHub.Core.Vnc;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>
/// One VNC session, such as a Mac's built-in Screen Sharing: RDP Hub's own RFB client (<see cref="RfbClient"/>) drawn
/// on a <see cref="VncCanvas"/>, scaled to fit the tab. The Mac's screen keeps its own resolution.
/// </summary>
public sealed partial class VncSessionView : SessionView
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    private readonly VncCanvas _canvas;
    private readonly object _dirtyLock = new();
    private RfbClient? _client;
    private CancellationTokenSource? _connecting;
    private StoredCredential? _credential;
    private int _generation;
    private bool _disposed;
    private bool _userEnded;
    private Rectangle _dirty;
    private bool _paintQueued;
    private NativeCursor? _cursor;
    private readonly VncDiagnostics? _diagnostics;

    public VncSessionView(Connection connection) : base(connection)
    {
        _canvas = new VncCanvas { Dock = DockStyle.Fill };
        _diagnostics = VncDiagnostics.StartIfEnabled(connection.Title);
        if (_diagnostics is { } diagnostics)
        {
            _canvas.Painted += diagnostics.Painted;
        }
        Controls.Add(_canvas);
        SetPointer(CursorFactory.Dot());
        WireInput();
        SetState(SessionState.Connecting, $"Connecting to {connection.Title}…"); // Keeps the overlay on top.
    }

    protected override bool IsClosed => _disposed;

    public override StoredCredential? AttemptedCredential => _credential;

    public override void Connect(StoredCredential credential, int keyboardHookMode)
    {
        _credential = credential;
        _ = RunAsync(credential, ++_generation);
    }

    public override void Reconnect()
    {
        if (_credential is not { } credential || _disposed)
        {
            return;
        }
        TearDown();
        _ = RunAsync(credential, ++_generation); // The old connection's loop sees a newer generation and stays quiet.
    }

    public override void Disconnect()
    {
        if (State == SessionState.Disconnected)
        {
            return;
        }
        _userEnded = true;
        _connecting?.Cancel();
        _client?.Dispose(); // Its loop then ends and reports the session closed.
    }

    public override void FocusSession()
    {
        if (State == SessionState.Connected)
        {
            _canvas.Focus();
        }
    }

    /// <summary>Control+Alt+Delete as keys; Linux and Windows VNC servers act on it, a Mac ignores it.</summary>
    public override void SendCtrlAltDel()
    {
        if (_client is not { } client || State != SessionState.Connected)
        {
            return;
        }
        uint[] keys = { VncKeys.ControlL, VncKeys.AltL, VncKeys.Delete };
        foreach (var key in keys)
        {
            client.SendKey(key, true);
        }
        foreach (var key in keys.Reverse())
        {
            client.SendKey(key, false);
        }
    }

    private async Task RunAsync(StoredCredential credential, int generation)
    {
        _userEnded = false;
        SetState(SessionState.Connecting, $"Connecting to {Connection.Title}…");
        using var connecting = _connecting = new CancellationTokenSource();
        RfbClient client;
        try
        {
            var credentials = new VncCredentials(credential.UserName, credential.Password);
            client = await RfbClient.ConnectAsync(Connection.Host, Connection.Port, credentials, ConnectTimeout, connecting.Token);
        }
        catch (Exception ex)
        {
            End(generation, ex); // Out of memory included: a server's screen size can be absurd; the tab shows why.
            return;
        }
        finally
        {
            if (ReferenceEquals(_connecting, connecting))
            {
                _connecting = null;
            }
        }
        if (_disposed || generation != _generation || _userEnded)
        {
            client.Dispose();
            if (_userEnded)
            {
                End(generation, null); // Disconnect was clicked just as the connection came up.
            }
            return;
        }

        _client = client;
        // Each handler checks it still belongs to the current connection: a late event from one replaced by Reconnect is dropped.
        client.Updated += rect => OnUiThread(generation, QueuePaint, coalesce: rect);
        client.Resized += () => OnUiThread(generation, () => _canvas.Invalidate());
        client.CursorChanged += shape => OnUiThread(generation, () => SetPointer(CursorFactory.FromVnc(shape, _canvas.DisplayScale)));
        client.ClipboardReceived += text => OnUiThread(generation, () => ReceiveClipboard(text));
        client.Bell += () => OnUiThread(generation, () => System.Media.SystemSounds.Beep.Play());
        if (_diagnostics is { } diagnostics)
        {
            client.UpdateTimed += diagnostics.Update;
        }
        _canvas.Framebuffer = client.Framebuffer;
        ResetAgentState();
        SetState(SessionState.Connected, "");
        RaiseLoggedIn();
        if (Visible)
        {
            _canvas.Focus();
        }

        try
        {
            if (Connection.VncUncompressed)
            {
                client.Encodings = RfbEncoding.Uncompressed;
            }
            await client.RunAsync(CancellationToken.None);
            End(generation, null);
        }
        catch (Exception ex)
        {
            End(generation, ex);
        }
    }

    /// <summary>The session ended (<paramref name="error"/> null: the server or the user closed it). Reported once per connection.</summary>
    private void End(int generation, Exception? error)
    {
        if (_disposed || generation != _generation || State == SessionState.Disconnected)
        {
            return;
        }
        TearDown();
        EndRecording("the session ended");
        var userInitiated = _userEnded;
        var logonFailure = error is VncAuthenticationException;
        var message = userInitiated ? "You disconnected." : Describe(error);
        SetState(SessionState.Disconnected, message);
        RaiseEnded(new SessionEndedEventArgs(0, message, userInitiated, logonFailure, IsWrongPassword: logonFailure));
    }

    private string Describe(Exception? error) => error switch
    {
        null or VncConnectionClosedException => $"{Connection.Title} closed the connection.",
        VncAuthenticationException auth => auth.Message,
        SocketException or TimeoutException =>
            $"Couldn't reach {Connection.Title} on port {Connection.Port} ({error.Message}). On a Mac, turn on Screen Sharing in " +
            "System Settings → General → Sharing, and check that the Mac is awake and on the network.",
        VncProtocolException => error.Message,
        IOException => $"The connection to {Connection.Title} dropped: {error.Message}",
        OutOfMemoryException => $"{Connection.Title} sent a screen too large to show.",
        OperationCanceledException => "Connecting was cancelled.",
        _ => $"The VNC session failed: {error.Message}",
    };

    private void TearDown()
    {
        ReleaseInput();
        _connecting?.Cancel();
        var client = _client;
        _client = null;
        _canvas.Framebuffer = null;
        client?.Dispose();
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread; events from the connection arrive on its own thread.</summary>
    private void OnUiThread(int generation, Action action, Rectangle? coalesce = null)
    {
        if (_disposed || !IsHandleCreated)
        {
            return;
        }
        if (coalesce is { } rect)
        {
            // Many updates a second: collect them and repaint once per trip through the message loop.
            lock (_dirtyLock)
            {
                _dirty = _dirty.IsEmpty ? rect : Rectangle.Union(_dirty, rect);
                if (_paintQueued)
                {
                    return;
                }
                _paintQueued = true;
            }
        }
        try
        {
            BeginInvoke(() =>
            {
                if (!_disposed && generation == _generation)
                {
                    action();
                }
                else if (coalesce is not null)
                {
                    lock (_dirtyLock)
                    {
                        _paintQueued = false;
                        _dirty = Rectangle.Empty;
                    }
                }
            });
        }
        catch (InvalidOperationException)
        {
            // The window is closing.
        }
    }

    private void QueuePaint()
    {
        Rectangle dirty;
        lock (_dirtyLock)
        {
            dirty = _dirty;
            _dirty = Rectangle.Empty;
            _paintQueued = false;
        }
        if (!dirty.IsEmpty)
        {
            _canvas.InvalidateRemote(dirty);
        }
    }

    private void SetPointer(NativeCursor? cursor)
    {
        if (cursor is null)
        {
            return;
        }
        _canvas.Cursor = cursor.Cursor;
        _cursor?.Dispose();
        _cursor = cursor;
    }

    public override Size DesktopSize => Signed().Framebuffer is { } fb ? new Size(fb.Width, fb.Height) : Size.Empty;

    protected override Bitmap CaptureDesktop()
    {
        var fb = Signed().Framebuffer;
        lock (fb.Sync)
        {
            if (fb.Width == 0 || fb.Height == 0)
            {
                throw new InvalidOperationException($"{Connection.Title} hasn't sent its screen yet.");
            }
            var bitmap = new Bitmap(fb.Width, fb.Height, PixelFormat.Format32bppRgb);
            var data = bitmap.LockBits(new Rectangle(0, 0, fb.Width, fb.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (var row = 0; row < fb.Height; row++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(fb.Pixels, row * fb.Width, data.Scan0 + row * data.Stride, fb.Width);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return bitmap;
        }
    }

    /// <summary>The live connection, or throws when the session isn't signed in.</summary>
    private RfbClient Signed() => !_disposed && State == SessionState.Connected && _client is { } client
        ? client
        : throw new InvalidOperationException($"The session to {Connection.Title} isn't signed in.");

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            EndRecording("its tab was closed");
            _disposed = true;
            TearDown();
            _credential = null;
            _cursor?.Dispose();
            _cursor = null;
            _diagnostics?.Dispose();
            _pointerTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
