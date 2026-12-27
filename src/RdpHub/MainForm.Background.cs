using ModelContextProtocol;
using RdpHub.Agent;
using RdpHub.Core.Agent;
using RdpHub.Core.Models;
using RdpHub.Platform;
using RdpHub.Sessions;

namespace RdpHub;

/// <summary>
/// Lets agents work in sessions the user isn't looking at: the session moves to its own off-screen window, and the tab
/// in front, the keyboard focus and a minimized window all stay as the user left them. Also keeps two agents from
/// working in one session at the same time.
/// </summary>
public sealed partial class MainForm
{
    private const int MinPaneSize = 50; // Below this the pane is only collapsed, as when the window is minimized.

    private readonly object _turnsLock = new();
    private AgentTurns _agentTurns = AgentTurns.Empty; // Replaced, never changed in place.
    private SessionView? _drivenSession;
    private Size _paneSize = new(1280, 720);

    private bool IsInFront(SessionView view) => ReferenceEquals(_activeKey, view) && WindowState != FormWindowState.Minimized;

    /// <summary>Remembers the size sessions have in the window, for one that has to be drawn while the window is minimized.</summary>
    private void RememberPaneSize()
    {
        var size = _content.ClientSize;
        if (WindowState != FormWindowState.Minimized && size.Width >= MinPaneSize && size.Height >= MinPaneSize)
        {
            _paneSize = size;
        }
    }

    /// <summary>Gives the session somewhere to draw, without changing what the user sees. True if it had to move.</summary>
    private bool EnsureDrawn(SessionView view)
    {
        if (IsInFront(view) || view.IsInBackground)
        {
            return false;
        }
        MoveOffScreen(view);
        return true;
    }

    /// <summary>Takes a session off the screen. One that's being recorded, or that an agent is acting in right now, keeps drawing.</summary>
    private void PutAway(SessionView view)
    {
        if (view.IsInBackground)
        {
            return;
        }
        if (view.State == SessionState.Connected && (view.IsRecording || ReferenceEquals(_drivenSession, view)))
        {
            MoveOffScreen(view);
            return;
        }
        view.Visible = false;
    }

    // A minimized window reports a place far off every monitor.
    private void MoveOffScreen(SessionView view) =>
        view.MoveToBackground(_paneSize, WindowState == FormWindowState.Minimized ? RestoreBounds.Location : Location);

    /// <summary>Shows a session in the window. While the window is minimized, one that's off screen stays there until it's restored.</summary>
    private void BringBack(SessionView view)
    {
        if (view.IsInBackground && WindowState == FormWindowState.Minimized)
        {
            return;
        }
        view.ReturnFromBackground(_content);
        view.Visible = true;
        view.BringToFront(); // Another one may still be connecting behind the tab in front.
        if (_sidebar.Visible)
        {
            _sidebar.BringToFront();
        }
    }

    /// <summary>The window was minimized or restored: the session in front leaves the screen, or comes back to it.</summary>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (!IsHandleCreated || _activeKey is not SessionView)
        {
            return;
        }
        // Not from inside the size change itself: moving the session changes this window's own children.
        BeginInvoke(() =>
        {
            if (IsDisposed || _activeKey is not SessionView view)
            {
                return;
            }
            if (WindowState != FormWindowState.Minimized && view.IsInBackground)
            {
                BringBack(view);
                view.FocusSession();
            }
            else if (WindowState == FormWindowState.Minimized && (view.IsRecording || ReferenceEquals(_drivenSession, view)))
            {
                MoveOffScreen(view);
            }
        });
    }

    // ---- Two agents ------------------------------------------------------------------------------------------

    bool IAgentHost.IsUsedByAnotherAgent(Connection pc, string client) =>
        (bool)Invoke(() => SignedInSession(pc) is not null && IsHeldByAnother(pc.Id, client));

    // Turns go by PC (which has one live tab), so they outlast a reconnect. Approvals don't: they go by signed-in session.
    private bool IsHeldByAnother(Guid pcId, string client)
    {
        string? holder;
        lock (_turnsLock)
        {
            holder = _agentTurns.OtherHolder(pcId, client, DateTimeOffset.UtcNow);
        }
        return holder is not null && !CallerProcess.HasExited(holder); // An agent that has quit, or restarted, doesn't block the next.
    }

    /// <summary>Refuses to let an agent act in a session another one is working in.</summary>
    private void RefuseIfHeld(Guid pcId, string client, string pcTitle)
    {
        if (IsHeldByAnother(pcId, client))
        {
            throw new McpException($"Another agent is working in the session to {pcTitle}, so RDP Hub won't let you control it too. " +
                $"Work on a different PC, or try again once that agent has been idle for {AgentTurns.IdleLimit.TotalMinutes:0} minutes. " +
                "You can still take screenshots of it. Don't keep retrying.");
        }
    }

    /// <summary>Starts an agent's use of a session, or throws saying why it can't have it now.</summary>
    private void BeginTurn(SessionView view, string client, SessionUse use)
    {
        if (use is SessionUse.Look or SessionUse.StopRecording)
        {
            return;
        }
        var pcId = view.Connection.Id;
        RefuseIfHeld(pcId, client, view.Connection.Title);
        if (use == SessionUse.Record)
        {
            return;
        }
        lock (_turnsLock)
        {
            if (_agentTurns.NeedsNewPicture(pcId, client))
            {
                throw new McpException($"Another agent has used the session to {view.Connection.Title} since you last looked. " +
                    "Take a new screenshot_session before you act.");
            }
            _agentTurns = _agentTurns.WithAction(pcId, client, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>Notes that a use has finished, so a long action doesn't count as idle time.</summary>
    private void EndTurn(SessionView view, string client, SessionUse use)
    {
        var (pcId, now) = (view.Connection.Id, DateTimeOffset.UtcNow);
        lock (_turnsLock)
        {
            _agentTurns = use switch
            {
                SessionUse.Look => _agentTurns.WithPicture(pcId, client, now),
                SessionUse.Control => _agentTurns.WithAction(pcId, client, now),
                _ => _agentTurns,
            };
        }
    }

    /// <summary>A closed tab's turns end with it.</summary>
    private void ForgetTurns(SessionView view)
    {
        lock (_turnsLock)
        {
            _agentTurns = _agentTurns.Without(view.Connection.Id);
        }
    }
}
