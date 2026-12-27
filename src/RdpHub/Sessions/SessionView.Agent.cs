using System.Collections.Immutable;
using RdpHub.Agent;
using RdpHub.Core.Agent;
using RdpHub.Core.Input;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>The protocol-independent side of agent control: identity, screenshots and pointer moves.</summary>
public abstract partial class SessionView
{
    // Pauses give the session time to act on each step, so menus open and hovers register like a person's.
    protected static readonly TimeSpan StepPause = TimeSpan.FromMilliseconds(40);
    protected static readonly TimeSpan ClickPause = TimeSpan.FromMilliseconds(60);
    protected const int DragSteps = 12;

    /// <summary>Identifies this signed-in session for agent approvals; a reconnect gets a new one, so it asks again.</summary>
    public Guid AgentSessionId { get; private set; } = Guid.NewGuid();

    /// <summary>The remote desktop's size in pixels. Throws when the session isn't signed in.</summary>
    public abstract Size DesktopSize { get; }

    // Per agent: one agent's new picture says nothing about the points another gives from its older one.
    private ImmutableDictionary<string, Size> _picturedSizes = ImmutableDictionary<string, Size>.Empty;

    public Size? PicturedSize(string agent) => _picturedSizes.TryGetValue(agent, out var size) ? size : null;

    /// <summary>The whole remote desktop at its own size. Throws <see cref="InvalidOperationException"/> when it can't be pictured.</summary>
    protected abstract Bitmap CaptureDesktop();

    /// <summary>Puts the remote pointer at a desktop point, no buttons held.</summary>
    protected abstract void MovePointerNow(Point to);

    public SessionScreenshot Screenshot(string agent)
    {
        using var capture = CaptureDesktop();
        var (width, height) = AgentScreen.ImageSize(capture.Width, capture.Height);
        var image = new Size(width, height);
        var png = WindowCapture.ToPng(capture, image);
        _picturedSizes = _picturedSizes.SetItem(agent, capture.Size);
        return new SessionScreenshot(png, image, capture.Size);
    }

    public Task MoveMouseAsync(Point to, CancellationToken cancellationToken) => MovePointerAsync(to, cancellationToken);

    public abstract Task ClickAsync(Point at, MouseButton button, int clicks, CancellationToken cancellationToken);

    public abstract Task DragAsync(Point from, Point to, CancellationToken cancellationToken);

    public abstract Task ScrollAsync(Point at, int notches, CancellationToken cancellationToken);

    public abstract Task TypeAsync(string text, CancellationToken cancellationToken);

    public abstract Task PressAsync(KeyChord chord, CancellationToken cancellationToken);

    /// <summary>A new sign-in is a new session for agents: earlier approvals and screenshots don't carry over.</summary>
    protected virtual void ResetAgentState()
    {
        AgentSessionId = Guid.NewGuid();
        _picturedSizes = _picturedSizes.Clear();
        _agentPointer = null;
        _agentClick = null;
    }
}
