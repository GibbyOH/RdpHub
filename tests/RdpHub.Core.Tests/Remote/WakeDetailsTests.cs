using RdpHub.Core.Models;
using RdpHub.Core.Remote;

namespace RdpHub.Core.Tests.Remote;

public sealed class WakeDetailsTests
{
    private static readonly Connection Before = new()
    {
        Host = "srv01.corp.contoso.com", MacAddress = "00-15-5D-01-02-03", HyperVHost = "hv01",
    };

    [Theory]
    [InlineData("srv02.corp.contoso.com")]
    [InlineData("192.168.0.20")]
    [InlineData("srv01.other.contoso.com")]
    public void NewAddress_ClearsTheOldMachinesDetails(string host)
    {
        var after = WakeDetails.AfterEdit(Before, Before with { Host = host });

        Assert.Null(after.MacAddress);
        Assert.Null(after.HyperVHost);
        Assert.Equal(host, after.Host);
    }

    [Fact]
    public void NewAddress_KeepsDetailsTheUserChangedToo()
    {
        var after = WakeDetails.AfterEdit(Before, Before with { Host = "srv02", MacAddress = "00-15-5D-0A-0B-0C", HyperVHost = "hv02" });

        Assert.Equal("00-15-5D-0A-0B-0C", after.MacAddress);
        Assert.Equal("hv02", after.HyperVHost);
    }

    [Theory]
    [InlineData("SRV01.corp.contoso.com.")]
    [InlineData("srv01")]
    public void SameMachineWrittenDifferently_KeepsItsDetails(string host)
    {
        var edited = Before with { Host = host };

        Assert.Equal(edited, WakeDetails.AfterEdit(Before, edited));
    }

    [Theory]
    [InlineData("192.168.0.20", "192.168.0.21")]
    [InlineData("192", "192.168.0.20")]
    public void IpAddresses_AreOnlyTheSameWhenEqual(string a, string b)
    {
        Assert.False(WakeDetails.IsSameMachine(a, b));
    }
}
