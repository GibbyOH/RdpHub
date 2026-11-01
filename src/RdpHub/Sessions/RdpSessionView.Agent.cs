using RdpHub.Agent;
using RdpHub.Core.Agent;
using RdpHub.Core.Input;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>The session's side of agent control: screenshots, and keyboard and mouse input sent to the remote desktop.</summary>
public sealed partial class RdpSessionView : ISessionDriver
{
    // Pauses give the control time to pass each step to the session, so menus open and hovers register like a person's.
    private static readonly TimeSpan StepPause = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan ClickPause = TimeSpan.FromMilliseconds(60);
    private const int DragSteps = 12;

    private bool _agentKeysPrimed;

    /// <summary>Identifies this signed-in session for agent approvals; a reconnect gets a new one, so it asks again.</summary>
    public Guid AgentSessionId { get; private set; } = Guid.NewGuid();

    public Size DesktopSize => RdpMouse.ClientSize(InputWindow());

    public Size? ScreenshotDesktopSize { get; private set; }

    public SessionScreenshot Screenshot()
    {
        var window = InputWindow();
        using var capture = WindowCapture.Capture(window);
        var (width, height) = AgentScreen.ImageSize(capture.Width, capture.Height);
        var image = new Size(width, height);
        var png = WindowCapture.ToPng(capture, image);
        ScreenshotDesktopSize = capture.Size;
        return new SessionScreenshot(png, image, capture.Size);
    }

    public Task MoveMouseAsync(Point to, CancellationToken cancellationToken) => MovePointerAsync(InputWindow(), to, cancellationToken);

    public async Task ClickAsync(Point at, MouseButton button, int clicks, CancellationToken cancellationToken)
    {
        var window = InputWindow();
        await MovePointerAsync(window, at, cancellationToken);
        for (var i = 0; i < clicks; i++)
        {
            MarkClick(at);
            if (i == 1 && button == MouseButton.Left)
            {
                RdpMouse.DoubleClickDown(window, at);
            }
            else
            {
                RdpMouse.Down(window, button, at);
            }
            try
            {
                await Task.Delay(StepPause, cancellationToken);
            }
            finally
            {
                ReleaseButton(window, button, at); // Never leave the remote button held down.
            }
            await Task.Delay(i < clicks - 1 ? StepPause : ClickPause, cancellationToken);
        }
    }

    public async Task DragAsync(Point from, Point to, CancellationToken cancellationToken)
    {
        var window = InputWindow();
        await MovePointerAsync(window, from, cancellationToken);
        MarkClick(from);
        RdpMouse.Down(window, MouseButton.Left, from);
        var last = from;
        try
        {
            await Task.Delay(ClickPause, cancellationToken);
            for (var step = 1; step <= DragSteps; step++)
            {
                last = new Point(from.X + (to.X - from.X) * step / DragSteps, from.Y + (to.Y - from.Y) * step / DragSteps);
                RdpMouse.Move(window, last, RdpMouse.Mask(MouseButton.Left));
                _agentPointer = last;
                await Task.Delay(StepPause, cancellationToken);
            }
        }
        finally
        {
            ReleaseButton(window, MouseButton.Left, last);
        }
        await Task.Delay(ClickPause, cancellationToken);
    }

    public async Task ScrollAsync(Point at, int notches, CancellationToken cancellationToken)
    {
        var window = InputWindow();
        await MovePointerAsync(window, at, cancellationToken);
        RdpMouse.Wheel(window, at, notches);
        await Task.Delay(ClickPause, cancellationToken);
    }

    public async Task TypeAsync(string text, CancellationToken cancellationToken)
    {
        var (presses, unsupported) = RdpKeyboard.ForText(text);
        if (unsupported.Length > 0)
        {
            throw new InvalidOperationException($"This PC's keyboard layout has no key for: {unsupported}");
        }
        await SendAsync(KeyStrokes.Batch(presses), cancellationToken);
    }

    public Task PressAsync(KeyChord chord, CancellationToken cancellationToken) =>
        SendAsync(KeyStrokes.Batch(new[] { RdpKeyboard.ForChord(chord) }), cancellationToken);

    /// <summary>A new sign-in is a new session for agents: earlier approvals and screenshots don't carry over.</summary>
    private void ResetAgentState()
    {
        AgentSessionId = Guid.NewGuid();
        ScreenshotDesktopSize = null;
        _agentKeysPrimed = false;
        _agentPointer = null;
        _agentClick = null;
    }

    private async Task SendAsync(IReadOnlyList<IReadOnlyList<KeyStroke>> batches, CancellationToken cancellationToken)
    {
        if (!_agentKeysPrimed)
        {
            SendBatch(RdpKeyboard.Primer());
            _agentKeysPrimed = true;
            await Task.Delay(StepPause, cancellationToken);
        }
        foreach (var batch in batches)
        {
            // Checked before every batch: the tab may have closed or dropped while typing.
            SendBatch(batch);
            await Task.Delay(StepPause, cancellationToken);
        }
    }

    private void SendBatch(IReadOnlyList<KeyStroke> batch)
    {
        InputWindow();
        // Key combinations only reach the session while the control has focus.
        _rdp.Focus();
        var ocx = _rdp.GetOcx() ?? throw new InvalidOperationException("The remote desktop control isn't ready.");
        RdpKeyboard.Send(ocx, batch);
    }

    private void ReleaseButton(IntPtr window, MouseButton button, Point at)
    {
        try
        {
            RdpMouse.Up(window, button, at);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The session's window is gone, so there's nothing left holding the button.
        }
    }

    private IntPtr InputWindow()
    {
        if (_disposed || State != SessionState.Connected || !_rdp.IsHandleCreated)
        {
            throw new InvalidOperationException($"The session to {Connection.Title} isn't signed in.");
        }
        var window = RdpMouse.FindInputWindow(_rdp.Handle);
        return window != IntPtr.Zero ? window : throw new InvalidOperationException("The remote desktop hasn't been drawn yet.");
    }
}
