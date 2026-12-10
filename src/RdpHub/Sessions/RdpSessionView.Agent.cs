using RdpHub.Agent;
using RdpHub.Core.Agent;
using RdpHub.Core.Input;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>The RDP session's side of agent control: keyboard and mouse input sent to the remote desktop's window.</summary>
public sealed partial class RdpSessionView
{
    private bool _agentKeysPrimed;

    public override Size DesktopSize => RdpMouse.ClientSize(InputWindow());

    protected override Bitmap CaptureDesktop() => WindowCapture.Capture(InputWindow());

    protected override void MovePointerNow(Point to) => RdpMouse.Move(InputWindow(), to);

    public override async Task ClickAsync(Point at, MouseButton button, int clicks, CancellationToken cancellationToken)
    {
        await MovePointerAsync(at, cancellationToken);
        var window = InputWindow();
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

    public override async Task DragAsync(Point from, Point to, CancellationToken cancellationToken)
    {
        await MovePointerAsync(from, cancellationToken);
        var window = InputWindow();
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

    public override async Task ScrollAsync(Point at, int notches, CancellationToken cancellationToken)
    {
        await MovePointerAsync(at, cancellationToken);
        RdpMouse.Wheel(InputWindow(), at, notches);
        await Task.Delay(ClickPause, cancellationToken);
    }

    public override async Task TypeAsync(string text, CancellationToken cancellationToken)
    {
        var (presses, unsupported) = RdpKeyboard.ForText(text);
        if (unsupported.Length > 0)
        {
            throw new InvalidOperationException($"This PC's keyboard layout has no key for: {unsupported}");
        }
        await SendAsync(KeyStrokes.Batch(presses), cancellationToken);
    }

    public override Task PressAsync(KeyChord chord, CancellationToken cancellationToken) =>
        SendAsync(KeyStrokes.Batch(new[] { RdpKeyboard.ForChord(chord) }), cancellationToken);

    protected override void ResetAgentState()
    {
        base.ResetAgentState();
        _agentKeysPrimed = false;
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
