using RdpHub.Core.Agent;

namespace RdpHub.Core.Tests.Agent;

public sealed class AgentTurnsTests
{
    private const string Ann = "this PC, claude (100)";
    private const string Bob = "this PC, claude (200)";
    private static readonly Guid Session = Guid.NewGuid();
    private static readonly Guid OtherSession = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    [Fact]
    public void AnUnusedSession_IsFreeForAnyone()
    {
        Assert.Null(AgentTurns.Empty.OtherHolder(Session, Ann, Now));
        Assert.False(AgentTurns.Empty.NeedsNewPicture(Session, Ann));
    }

    [Fact]
    public void WhileOneAgentWorks_OthersAreKeptOut_ButOnlyOfThatSession()
    {
        var turns = AgentTurns.Empty.WithAction(Session, Ann, Now);

        Assert.Equal(Ann, turns.OtherHolder(Session, Bob, Now + Second));
        Assert.Null(turns.OtherHolder(Session, Ann, Now + Second));
        Assert.Null(turns.OtherHolder(OtherSession, Bob, Now + Second));
    }

    [Fact]
    public void ATurnEnds_AfterTheAgentHasBeenIdle()
    {
        var turns = AgentTurns.Empty.WithAction(Session, Ann, Now);

        Assert.Equal(Ann, turns.OtherHolder(Session, Bob, Now + AgentTurns.IdleLimit - Second));
        Assert.Null(turns.OtherHolder(Session, Bob, Now + AgentTurns.IdleLimit));
    }

    [Fact]
    public void EachAction_ExtendsTheTurn()
    {
        var later = Now + AgentTurns.IdleLimit - Second;
        var turns = AgentTurns.Empty.WithAction(Session, Ann, Now).WithAction(Session, Ann, later);

        Assert.Equal(Ann, turns.OtherHolder(Session, Bob, Now + AgentTurns.IdleLimit + Second));
    }

    [Fact]
    public void TakingOver_NeedsAPictureNewerThanTheOtherAgentsLastAction()
    {
        var turns = AgentTurns.Empty.WithPicture(Session, Bob, Now).WithAction(Session, Ann, Now + Second);

        Assert.True(turns.NeedsNewPicture(Session, Bob));
        Assert.False(turns.WithPicture(Session, Bob, Now + Second + Second).NeedsNewPicture(Session, Bob));
        Assert.False(turns.NeedsNewPicture(Session, Ann));
    }

    [Fact]
    public void LookingAtASession_DoesNotTakeIt()
    {
        var turns = AgentTurns.Empty.WithPicture(Session, Bob, Now);

        Assert.Null(turns.OtherHolder(Session, Ann, Now));
    }

    [Fact]
    public void AClosedSession_IsForgotten()
    {
        var turns = AgentTurns.Empty.WithAction(Session, Ann, Now).WithPicture(Session, Ann, Now).WithAction(OtherSession, Ann, Now).Without(Session);

        Assert.Null(turns.OtherHolder(Session, Bob, Now));
        Assert.Equal(Ann, turns.OtherHolder(OtherSession, Bob, Now));
    }
}
