using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>Working out of the user's sight: an agent can see and use the session, or record it, while another tab is in front.</summary>
public abstract partial class SessionView
{
    private BackgroundStage? _stage;

    /// <summary>The session is in its own off-screen window rather than the main one.</summary>
    public bool IsInBackground => _stage is not null;

    /// <summary>An agent opened this tab, rather than the user.</summary>
    public bool OpenedByAgent { get; set; }

    /// <summary>The desktop size to start with when the window can't give one, as while it's minimized.</summary>
    public Size FallbackSize { get; set; }

    /// <summary>The session switcher is over part of the session. It shows other sessions, so no picture is taken meanwhile.</summary>
    public bool IsCovered { get; set; }

    /// <summary>
    /// Moves the session to an off-screen window of <paramref name="size"/>, where it keeps drawing and taking an agent's
    /// input. The keyboard focus doesn't move, and the connection isn't interrupted.
    /// </summary>
    public void MoveToBackground(Size size, Point near)
    {
        if (_stage is not null || IsClosed)
        {
            return;
        }
        var stage = new BackgroundStage(size, near);
        _stage = stage;
        IsCovered = false; // The switcher stays behind in the main window.
        Parent = stage;
        Visible = true;
        stage.Show();
        WindowCapture.Prepare(stage.Handle);
    }

    /// <summary>Puts the session back in the main window. It's hidden until it's shown there.</summary>
    public void ReturnFromBackground(Control parent)
    {
        if (_stage is not { } stage)
        {
            return;
        }
        _stage = null;
        Visible = false;
        Parent = parent;
        stage.Dispose();
    }

    /// <summary>Call once the view itself is disposed.</summary>
    private void DisposeStage()
    {
        _stage?.Dispose();
        _stage = null;
    }
}
