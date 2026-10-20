using RdpHub.Core.Agent;

namespace RdpHub.Core.Tests.Agent;

public sealed class AgentGrantsTests
{
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly Guid OtherSession = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OnlySessionCapabilitiesCanBeGranted()
    {
        Assert.True(AgentGrants.AppliesTo(AgentCapability.ViewSessionScreens));
        Assert.True(AgentGrants.AppliesTo(AgentCapability.ControlSessions));
        Assert.False(AgentGrants.AppliesTo(AgentCapability.RunPowerShell));
        Assert.False(AgentGrants.AppliesTo(AgentCapability.EditLibrary));
    }

    [Fact]
    public void AGrant_CoversThatSessionAndClient_UntilItExpires()
    {
        var grants = AgentGrants.Empty.With(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", Now);

        Assert.True(grants.Allows(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", Now + AgentGrants.Duration - TimeSpan.FromSeconds(1)));
        Assert.False(grants.Allows(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", Now + AgentGrants.Duration));
        Assert.False(grants.Allows(AgentCapability.ViewSessionScreens, OtherSession, "127.0.0.1", Now));
        Assert.False(grants.Allows(AgentCapability.ViewSessionScreens, Session, "10.0.0.5", Now));
        Assert.False(grants.Allows(AgentCapability.ControlSessions, Session, "127.0.0.1", Now));
    }

    [Fact]
    public void ControllingASession_AlsoLetsTheAgentSeeIt()
    {
        var grants = AgentGrants.Empty.With(AgentCapability.ControlSessions, Session, "127.0.0.1", Now);

        Assert.True(grants.Allows(AgentCapability.ControlSessions, Session, "127.0.0.1", Now));
        Assert.True(grants.Allows(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", Now));
    }

    [Fact]
    public void GrantingOtherCapabilities_IsIgnored()
    {
        var grants = AgentGrants.Empty.With(AgentCapability.RunPowerShell, Session, "127.0.0.1", Now);

        Assert.False(grants.Allows(AgentCapability.RunPowerShell, Session, "127.0.0.1", Now));
    }

    [Fact]
    public void GrantingAgain_RenewsInsteadOfStacking_AndDropsExpiredOnes()
    {
        var later = Now + AgentGrants.Duration + TimeSpan.FromMinutes(1);
        var grants = AgentGrants.Empty
            .With(AgentCapability.ViewSessionScreens, OtherSession, "127.0.0.1", Now)
            .With(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", Now)
            .With(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", later);

        Assert.True(grants.Allows(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", later + AgentGrants.Duration - TimeSpan.FromSeconds(1)));
        Assert.Single(grants.Items);
    }

    [Fact]
    public void Without_RemovesEveryGrantForThatSession()
    {
        var grants = AgentGrants.Empty
            .With(AgentCapability.ControlSessions, Session, "127.0.0.1", Now)
            .With(AgentCapability.ViewSessionScreens, OtherSession, "127.0.0.1", Now)
            .Without(Session);

        Assert.False(grants.Allows(AgentCapability.ControlSessions, Session, "127.0.0.1", Now));
        Assert.False(grants.Allows(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", Now));
        Assert.True(grants.Allows(AgentCapability.ViewSessionScreens, OtherSession, "127.0.0.1", Now));
    }

    [Fact]
    public void ControlRenewsAnEarlierScreenGrant_ForTheSameSession()
    {
        var later = Now + TimeSpan.FromMinutes(8);
        var grants = AgentGrants.Empty
            .With(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", Now)
            .With(AgentCapability.ControlSessions, Session, "127.0.0.1", later);

        Assert.True(grants.Allows(AgentCapability.ViewSessionScreens, Session, "127.0.0.1", Now + AgentGrants.Duration + TimeSpan.FromMinutes(1)));
        Assert.Equal(2, grants.Items.Length);
    }

    [Fact]
    public void WithoutClient_EndsThatAgentsGrantsOnly()
    {
        var grants = AgentGrants.Empty
            .With(AgentCapability.ControlSessions, Session, "127.0.0.1", Now)
            .With(AgentCapability.ViewSessionScreens, OtherSession, "10.0.0.5", Now)
            .WithoutClient("127.0.0.1");

        Assert.False(grants.Allows(AgentCapability.ControlSessions, Session, "127.0.0.1", Now));
        Assert.True(grants.Allows(AgentCapability.ViewSessionScreens, OtherSession, "10.0.0.5", Now));
    }
}
