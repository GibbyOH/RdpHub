using System.Collections.Immutable;

namespace RdpHub.Core.Agent;

/// <summary>One approval that covers an agent's further requests of the same kind, in one session, for a while.</summary>
public sealed record AgentGrant(AgentCapability Capability, Guid SessionId, string Client, DateTimeOffset Until);

/// <summary>
/// Approvals for seeing and using an open session last a few minutes, so an agent working in one doesn't need a prompt
/// for every screenshot and click. They belong to one signed-in session (a reconnect is a new one) and one agent
/// address; controlling a session includes seeing it. A denial ends that address's approvals.
/// </summary>
public sealed record AgentGrants(ImmutableArray<AgentGrant> Items)
{
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(10);

    public static AgentGrants Empty { get; } = new(ImmutableArray<AgentGrant>.Empty);

    /// <summary>Only session screens and session input are approved for a while; everything else asks every time.</summary>
    public static bool AppliesTo(AgentCapability capability) =>
        capability is AgentCapability.ViewSessionScreens or AgentCapability.ControlSessions;

    public bool Allows(AgentCapability capability, Guid sessionId, string client, DateTimeOffset now) =>
        Items.Any(g => g.Capability == capability && g.SessionId == sessionId && g.Client == client && now < g.Until);

    /// <summary>Records an approval from <paramref name="now"/>, renewing any earlier one and dropping expired ones.</summary>
    public AgentGrants With(AgentCapability capability, Guid sessionId, string client, DateTimeOffset now)
    {
        if (!AppliesTo(capability))
        {
            return this;
        }
        var covered = capability == AgentCapability.ControlSessions
            ? new[] { AgentCapability.ControlSessions, AgentCapability.ViewSessionScreens }
            : new[] { capability };
        var kept = Items.Where(g => now < g.Until && !(g.SessionId == sessionId && g.Client == client && covered.Contains(g.Capability)));
        return new AgentGrants(kept.Concat(covered.Select(c => new AgentGrant(c, sessionId, client, now + Duration))).ToImmutableArray());
    }

    /// <summary>Forgets every approval for a session, for example when it closes or disconnects.</summary>
    public AgentGrants Without(Guid sessionId) => new(Items.Where(g => g.SessionId != sessionId).ToImmutableArray());

    /// <summary>Forgets every approval an agent address holds, for example when the user denies it something.</summary>
    public AgentGrants WithoutClient(string client) => new(Items.Where(g => g.Client != client).ToImmutableArray());
}
