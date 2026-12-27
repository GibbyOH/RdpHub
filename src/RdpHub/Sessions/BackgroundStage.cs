namespace RdpHub.Sessions;

/// <summary>
/// An off-screen window that holds one session while an agent works in it and the user is looking at something else. The
/// RDP control only draws, and only takes mouse input, in a visible window that nothing of ours covers. This one never
/// becomes active, so the keyboard stays wherever the user is typing.
/// </summary>
internal sealed class BackgroundStage : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080; // Left out of Alt+Tab.
    private const int WmDpiChanged = 0x02E0;
    private const int Distance = 10_000; // Far enough that a monitor added later won't reveal it.

    /// <param name="near">A point on the main window's monitor. Straight above it, the stage gets that monitor's scaling.</param>
    public BackgroundStage(Size size, Point near)
    {
        Text = "RDP Hub background session";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        MinimizeBox = false; // "Show desktop" leaves it alone.
        BackColor = Color.Black;
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(new Point(near.X, SystemInformation.VirtualScreen.Top - Distance - size.Height), size);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= WsExNoActivate | WsExToolWindow;
            return p;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmDpiChanged)
        {
            return; // The session keeps its size, so points on the agent's last picture stay right.
        }
        base.WndProc(ref m);
    }
}
