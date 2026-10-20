using System.Net;
using RdpHub.Core.Agent;

namespace RdpHub.Core.Tests.Agent;

public sealed class AgentAccessTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void ThisPc_IsAlwaysAllowed(string address)
    {
        Assert.True(AgentAccess.IsAllowed(IPAddress.Parse(address), allowNetwork: false, Array.Empty<string>()));
    }

    [Theory]
    [InlineData("192.168.50.10", true)]
    [InlineData("::ffff:192.168.50.10", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("10.1.2.4", false)]
    [InlineData("192.168.51.10", false)]
    [InlineData("fd00::5", true)]
    [InlineData("fd01::5", false)]
    public void Network_IsAllowedOnlyFromListedRanges(string address, bool expected)
    {
        var allowed = new[] { "192.168.50.0/24", "10.1.2.3", "fd00::/16" };

        Assert.Equal(expected, AgentAccess.IsAllowed(IPAddress.Parse(address), allowNetwork: true, allowed));
    }

    [Fact]
    public void Network_IsRefusedWhenNetworkAccessIsOff_EvenIfListed()
    {
        Assert.False(AgentAccess.IsAllowed(IPAddress.Parse("192.168.50.10"), allowNetwork: false, new[] { "192.168.50.0/24" }));
    }

    [Fact]
    public void WideRanges_AreAccepted_ForAllowLists()
    {
        // Unlike scan ranges, an allow-list may cover a whole private network.
        Assert.True(AgentAccess.IsAllowed(IPAddress.Parse("10.200.3.4"), allowNetwork: true, new[] { "10.0.0.0/8" }));
    }

    [Theory]
    [InlineData("192.168.50.0/24", null)]
    [InlineData("10.0.0.5", null)]
    [InlineData("fd00::/16", null)]
    [InlineData("192.168.50.0/33", "isn't a valid network")]
    [InlineData("server01", "isn't a valid network")]
    [InlineData("0.0.0.0/0", "would allow every address")]
    [InlineData("::/0", "would allow every address")]
    public void ValidateNetwork(string text, string? errorPart)
    {
        var error = AgentAccess.ValidateNetwork(text);

        if (errorPart is null) Assert.Null(error);
        else Assert.Contains(errorPart, error);
    }

    [Fact]
    public void NewToken_IsLongRandomAndUrlSafe()
    {
        var a = AgentAccess.NewToken();
        var b = AgentAccess.NewToken();

        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 43);
        Assert.Matches("^[A-Za-z0-9_-]+$", a);
    }

    [Theory]
    [InlineData("Bearer abc123", true)]
    [InlineData("bearer abc123", true)]
    [InlineData("Bearer  abc123 ", true)]
    [InlineData("Bearer abc124", false)]
    [InlineData("Bearer abc12", false)]
    [InlineData("abc123", false)]
    [InlineData("Basic abc123", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TokenMatches(string? header, bool expected)
    {
        Assert.Equal(expected, AgentAccess.TokenMatches(header, "abc123"));
    }

    [Fact]
    public void TokenMatches_IsFalseWhenNoTokenIsSet()
    {
        Assert.False(AgentAccess.TokenMatches("Bearer ", ""));
    }
}
