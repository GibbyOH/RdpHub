using RdpHub.Core.Models;
using RdpHub.Core.Remote;

namespace RdpHub.Core.Tests.Remote;

public sealed class RemoteAccountsTests
{
    private static readonly Connection Manual = new() { Host = "srv01.example.com" };
    private static readonly Connection ByAgent = new() { Host = "srv01.example.com", Source = ConnectionSource.AddedByAgent };

    [Fact]
    public void SavedAccount_IsUsedOnAnyPc()
    {
        Assert.Equal(new RemoteAccountChoice<string>("own", true), RemoteAccounts.Choose(Manual, () => "own", () => "default"));
        Assert.Equal(new RemoteAccountChoice<string>("own", true), RemoteAccounts.Choose(ByAgent, () => "own", () => "default"));
    }

    [Fact]
    public void PcTheUserAdded_FallsBackToDefaultAccount_ThenWindowsSignIn()
    {
        Assert.Equal(new RemoteAccountChoice<string>("default", true), RemoteAccounts.Choose(Manual, () => null, () => "default"));
        Assert.Equal(new RemoteAccountChoice<string>(null, true), RemoteAccounts.Choose<string>(Manual, () => null, () => null));
    }

    [Fact]
    public void PcAnAgentAdded_WithoutOwnPassword_IsRefused_AndDefaultAccountIsNeverRead()
    {
        var defaultRead = false;

        var choice = RemoteAccounts.Choose<string>(ByAgent, () => null, () => { defaultRead = true; return "default"; });

        Assert.False(choice.Allowed);
        Assert.Null(choice.Account);
        Assert.False(defaultRead);
    }

    [Theory]
    [InlineData(ConnectionSource.Manual, true)]
    [InlineData(ConnectionSource.Discovered, true)]
    [InlineData(ConnectionSource.WindowsApp, true)]
    [InlineData(ConnectionSource.AddedByAgent, false)]
    public void AllowsFallback_OnlyForPcsNotAddedByAnAgent(ConnectionSource source, bool expected)
    {
        Assert.Equal(expected, RemoteAccounts.AllowsFallback(new Connection { Host = "pc", Source = source }));
    }

    [Fact]
    public void ForHost_PrefersThePcTheUserAdded_OverAnAgentsWithTheSameName()
    {
        var agentFirst = new[] { ByAgent, Manual with { Host = "SRV01.example.com" } };

        Assert.Equal(ConnectionSource.Manual, RemoteAccounts.ForHost(agentFirst, "srv01.example.com")?.Source);
    }

    [Fact]
    public void ForHost_ReturnsTheAgentsPc_WhenItIsTheOnlyMatch_AndNullForUnknownHosts()
    {
        var library = new[] { ByAgent, new Connection { Host = "other" } };

        Assert.Equal(ConnectionSource.AddedByAgent, RemoteAccounts.ForHost(library, "srv01.example.com")?.Source);
        Assert.Null(RemoteAccounts.ForHost(library, "nowhere"));
    }
}
