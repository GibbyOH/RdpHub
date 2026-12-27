using System.Collections.Immutable;

namespace RdpHub.Core.Agent;

/// <summary>The agent that last acted in a session, and when.</summary>
public sealed record AgentTurn(string Agent, DateTimeOffset LastAction);

/// <summary>
/// Whose turn it is in each open session, so two agents don't undo each other's work. The agent that acts in a session
/// has it until it's been idle for a while. The next one then has to look at the screen before acting, since its last
/// picture is from before the other agent's changes. Looking and recording never take a turn.
/// </summary>
public sealed record AgentTurns(
    ImmutableDictionary<Guid, AgentTurn> Turns,
    ImmutableDictionary<(Guid SessionId, string Agent), DateTimeOffset> Pictures)
{
    /// <summary>Long enough for an agent to think between steps, short enough that a finished one doesn't block others.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(2);

    public static AgentTurns Empty { get; } = new(
        ImmutableDictionary<Guid, AgentTurn>.Empty, ImmutableDictionary<(Guid, string), DateTimeOffset>.Empty);

    /// <summary>The other agent working in the session, if there is one.</summary>
    public string? OtherHolder(Guid sessionId, string agent, DateTimeOffset now) =>
        Turns.TryGetValue(sessionId, out var turn) && turn.Agent != agent && now < turn.LastAction + IdleLimit ? turn.Agent : null;

    /// <summary>Another agent acted in the session after <paramref name="agent"/> last saw it.</summary>
    public bool NeedsNewPicture(Guid sessionId, string agent) =>
        Turns.TryGetValue(sessionId, out var turn) && turn.Agent != agent
        && !(Pictures.TryGetValue((sessionId, agent), out var seen) && seen > turn.LastAction);

    public AgentTurns WithAction(Guid sessionId, string agent, DateTimeOffset now) =>
        this with { Turns = Turns.SetItem(sessionId, new AgentTurn(agent, now)) };

    public AgentTurns WithPicture(Guid sessionId, string agent, DateTimeOffset now) =>
        this with { Pictures = Pictures.SetItem((sessionId, agent), now) };

    /// <summary>Forgets a session, for example when it closes.</summary>
    public AgentTurns Without(Guid sessionId) => new(
        Turns.Remove(sessionId), Pictures.RemoveRange(Pictures.Keys.Where(k => k.SessionId == sessionId)));
}
