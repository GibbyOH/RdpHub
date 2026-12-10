using RdpHub.Core.Input;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>Keyboard, mouse and clipboard for a VNC session: the user's (through the canvas) and an agent's.</summary>
public sealed partial class VncSessionView
{
    private const byte WheelUp = 1 << 3;
    private const byte WheelDown = 1 << 4;
    private static readonly TimeSpan TypePause = TimeSpan.FromMilliseconds(15);

    // Plain mouse moves go at most this often: 60 a second, TigerVNC's viewer default (PointerEventInterval, 17 ms).
    // Windows reports moves far more often (100 to 230 a second were measured against a Mac); the latest position wins.
    private static readonly TimeSpan PointerInterval = TimeSpan.FromMilliseconds(17);
    private readonly System.Windows.Forms.Timer _pointerTimer = new() { Interval = (int)PointerInterval.TotalMilliseconds };
    private long _pointerSentAt;
    private Point? _pendingMove;

    // Keys held down, so each release sends the keysym its press sent, and focus loss can release them all.
    private readonly Dictionary<Keys, uint> _pressed = new();
    private byte _buttons;
    private Point _pointer;
    private int _wheelDelta;
    private string? _clipboard;

    /// <summary>The canvas has the keyboard, so the Windows key should go to the Mac (as Command) rather than Windows.</summary>
    public bool HasKeyboardFocus => State == SessionState.Connected && _canvas.Focused;

    private void WireInput()
    {
        _canvas.KeyMessage += OnKey;
        _pointerTimer.Tick += (_, _) => SendPendingMove();
        _canvas.MouseMove += (_, e) =>
        {
            MoveMouse(e.Location, e.Button);
        };
        _canvas.MouseDown += (_, e) => SendMouse(e.Location, e.Button, true);
        _canvas.MouseUp += (_, e) => SendMouse(e.Location, e.Button, false);
        _canvas.MouseWheel += (_, e) => OnWheel(e);
        _canvas.Enter += (_, _) => SendClipboardIfChanged();
        _canvas.Leave += (_, _) => ReleaseInput();
    }

    /// <summary>A key from the canvas, or the Windows key from the main window's keyboard hook.</summary>
    /// <returns>True when it went to the session.</returns>
    public bool OnKey(Keys key, int scanCode, bool extended, bool down)
    {
        if (_client is not { } client || State != SessionState.Connected)
        {
            return false;
        }
        // Ctrl+Alt+Break toggles full screen, as in RDP sessions.
        if (key == Keys.Cancel && down && ModifierKeys.HasFlag(Keys.Control) && ModifierKeys.HasFlag(Keys.Alt))
        {
            RequestFullScreenToggle();
            return true;
        }
        if (key is Keys.ControlKey or Keys.Menu)
        {
            key = extended ? (key == Keys.ControlKey ? Keys.RControlKey : Keys.RMenu) : (key == Keys.ControlKey ? Keys.LControlKey : Keys.LMenu);
        }
        if (down)
        {
            var sym = _pressed.TryGetValue(key, out var held) ? held : VncKeys.ForKey(key, scanCode, extended);
            if (sym is { } s)
            {
                _pressed[key] = s;
                client.SendKey(s, true);
            }
        }
        else if (_pressed.Remove(key, out var sym))
        {
            client.SendKey(sym, false);
        }
        return true;
    }

    private static byte ButtonBit(MouseButtons button) => button switch
    {
        MouseButtons.Left => 1,
        MouseButtons.Middle => 2,
        MouseButtons.Right => 4,
        _ => 0,
    };

    /// <summary>A button went down or up: sent at once, in place of any move still waiting.</summary>
    private void SendMouse(Point location, MouseButtons changed, bool down)
    {
        if (_client is null || State != SessionState.Connected)
        {
            return;
        }
        var bit = ButtonBit(changed);
        _buttons = (byte)(down ? _buttons | bit : _buttons & ~bit);
        SendPointerNow(_canvas.ToRemote(location));
    }

    /// <summary>
    /// A move: sent at once when the last one went out at least <see cref="PointerInterval"/> ago, otherwise kept and sent
    /// when the interval is up (a later move replaces it). A move that changes the held buttons is never held back.
    /// </summary>
    private void MoveMouse(Point location, MouseButtons held)
    {
        if (_client is null || State != SessionState.Connected)
        {
            return;
        }
        if ((_buttons | ButtonBit(held)) != _buttons)
        {
            SendMouse(location, held, true);
            return;
        }
        var at = _canvas.ToRemote(location);
        if (System.Diagnostics.Stopwatch.GetElapsedTime(_pointerSentAt) >= PointerInterval)
        {
            SendPointerNow(at);
            return;
        }
        _pendingMove = at;
        _pointerTimer.Start();
    }

    private void SendPendingMove()
    {
        _pointerTimer.Stop();
        if (_pendingMove is { } at && _client is not null && State == SessionState.Connected)
        {
            SendPointerNow(at);
        }
        _pendingMove = null;
    }

    private void SendPointerNow(Point at)
    {
        _pointerTimer.Stop();
        _pendingMove = null;
        _pointer = at;
        _client?.SendPointer(at.X, at.Y, _buttons);
        _diagnostics?.PointerMoved(); // Counts what reaches the Mac, after the 60-a-second limit.
        _pointerSentAt = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Wheel movement in notches. Precision touchpads and smooth wheels send less than a notch at a time, so it adds up
    /// until a whole notch is reached.
    /// </summary>
    private void OnWheel(MouseEventArgs e)
    {
        _wheelDelta += e.Delta;
        var notches = _wheelDelta / SystemInformation.MouseWheelScrollDelta;
        _wheelDelta -= notches * SystemInformation.MouseWheelScrollDelta;
        if (notches != 0)
        {
            SendPendingMove(); // The pointer gets where it was going before the wheel turns there.
        }
        Wheel(_canvas.ToRemote(e.Location), notches);
    }

    private void Wheel(Point at, int notches)
    {
        if (_client is not { } client || notches == 0)
        {
            return;
        }
        var bit = notches > 0 ? WheelUp : WheelDown;
        for (var i = 0; i < Math.Min(Math.Abs(notches), 20); i++)
        {
            client.SendPointer(at.X, at.Y, (byte)(_buttons | bit));
            client.SendPointer(at.X, at.Y, _buttons);
        }
    }

    /// <summary>Lets go of every key and button, so nothing stays held on the Mac when focus moves away or the session drops.</summary>
    private void ReleaseInput()
    {
        _pointerTimer.Stop();
        _pendingMove = null;
        if (_client is { } client)
        {
            foreach (var sym in _pressed.Values)
            {
                client.SendKey(sym, false);
            }
            if (_buttons != 0)
            {
                client.SendPointer(_pointer.X, _pointer.Y, 0); // Where it is: the corner could set off a Mac hot corner.
            }
        }
        _pressed.Clear();
        _buttons = 0;
        _wheelDelta = 0;
    }

    /// <summary>Copied text from the session becomes this PC's clipboard text.</summary>
    private void ReceiveClipboard(string text)
    {
        _clipboard = text;
        try
        {
            if (text.Length > 0)
            {
                Clipboard.SetText(text.Replace("\n", Environment.NewLine));
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another program has the clipboard open; the next copy tries again.
        }
    }

    /// <summary>This PC's clipboard text goes to the session when you click into it, if it changed.</summary>
    private void SendClipboardIfChanged()
    {
        try
        {
            if (_client is { } client && Clipboard.ContainsText())
            {
                var text = Clipboard.GetText().Replace(Environment.NewLine, "\n");
                if (text != _clipboard)
                {
                    _clipboard = text;
                    client.SendClipboard(text);
                }
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Clipboard busy; skip this time.
        }
    }

    // Agent input: points are on the remote screen, in its own pixels.

    protected override void MovePointerNow(Point to) => Signed().SendPointer(to.X, to.Y, 0);

    public override async Task ClickAsync(Point at, MouseButton button, int clicks, CancellationToken cancellationToken)
    {
        await MovePointerAsync(at, cancellationToken);
        var bit = (byte)(button switch { MouseButton.Right => 4, MouseButton.Middle => 2, _ => 1 });
        for (var i = 0; i < clicks; i++)
        {
            MarkClick(at);
            Signed().SendPointer(at.X, at.Y, bit);
            try
            {
                await Task.Delay(StepPause, cancellationToken);
            }
            finally
            {
                _client?.SendPointer(at.X, at.Y, 0); // Never leave the button held.
            }
            await Task.Delay(i < clicks - 1 ? StepPause : ClickPause, cancellationToken);
        }
    }

    public override async Task DragAsync(Point from, Point to, CancellationToken cancellationToken)
    {
        await MovePointerAsync(from, cancellationToken);
        MarkClick(from);
        Signed().SendPointer(from.X, from.Y, 1);
        var last = from;
        try
        {
            await Task.Delay(ClickPause, cancellationToken);
            for (var step = 1; step <= DragSteps; step++)
            {
                last = new Point(from.X + (to.X - from.X) * step / DragSteps, from.Y + (to.Y - from.Y) * step / DragSteps);
                Signed().SendPointer(last.X, last.Y, 1);
                _agentPointer = last;
                await Task.Delay(StepPause, cancellationToken);
            }
        }
        finally
        {
            _client?.SendPointer(last.X, last.Y, 0);
        }
        await Task.Delay(ClickPause, cancellationToken);
    }

    public override async Task ScrollAsync(Point at, int notches, CancellationToken cancellationToken)
    {
        await MovePointerAsync(at, cancellationToken);
        Signed();
        Wheel(at, notches);
        await Task.Delay(ClickPause, cancellationToken);
    }

    public override async Task TypeAsync(string text, CancellationToken cancellationToken)
    {
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            var client = Signed(); // Checked for every character: the session may drop while typing.
            var shift = VncKeys.NeedsShift(c);
            var sym = VncKeys.ForChar(c);
            if (shift) client.SendKey(VncKeys.ShiftL, true);
            client.SendKey(sym, true);
            client.SendKey(sym, false);
            if (shift) client.SendKey(VncKeys.ShiftL, false);
            await Task.Delay(TypePause, cancellationToken);
        }
    }

    public override async Task PressAsync(KeyChord chord, CancellationToken cancellationToken)
    {
        var syms = chord.VirtualKeys
            .Select(vk => VncKeys.ForVirtualKey(vk) ?? throw new InvalidOperationException($"The key 0x{vk:X2} has no VNC equivalent."))
            .ToArray();
        var client = Signed();
        foreach (var sym in syms)
        {
            client.SendKey(sym, true);
        }
        await Task.Delay(StepPause, cancellationToken);
        foreach (var sym in syms.Reverse())
        {
            client.SendKey(sym, false);
        }
        await Task.Delay(ClickPause, cancellationToken);
    }
}
