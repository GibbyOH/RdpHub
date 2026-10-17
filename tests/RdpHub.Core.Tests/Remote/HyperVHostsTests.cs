using RdpHub.Core.Models;
using RdpHub.Core.Remote;

namespace RdpHub.Core.Tests.Remote;

public sealed class HyperVHostsTests
{
    private static (HubData Data, Group Hosts, Connection Vm) Library(string groupName)
    {
        var hosts = Group.Create(groupName);
        var other = Group.Create("Servers");
        var vm = new Connection { Host = "auth01.ad.example.com", GroupId = other.Id };
        var data = HubData.Empty.WithGroup(hosts).WithGroup(other)
            .WithConnection(new Connection { Host = "hvhost-01.ad.example.com", GroupId = hosts.Id })
            .WithConnection(new Connection { Host = "hvhost-02.ad.example.com", GroupId = hosts.Id })
            .WithConnection(vm);
        return (data, hosts, vm);
    }

    [Theory]
    [InlineData("VM Host")]
    [InlineData("vm hosts")]
    [InlineData("Hyper-V Hosts")]
    public void AutomaticGroup_IsUsedWhenNothingChosen(string name)
    {
        var (data, hosts, _) = Library(name);

        Assert.Equal(hosts.Id, HyperVHosts.Group(data, new AppSettings())?.Id);
        Assert.True(HyperVHosts.UsesGroup(data, new AppSettings()));
        Assert.Equal(new[] { "hvhost-01.ad.example.com", "hvhost-02.ad.example.com" }, HyperVHosts.ForConnection(data, new AppSettings(), null));
    }

    [Fact]
    public void ChosenGroup_WinsOverAutomatic_AndNoneMeansSearch()
    {
        var (data, _, _) = Library("VM Host");
        var servers = data.FindGroupByName("Servers")!;

        Assert.Equal(servers.Id, HyperVHosts.Group(data, new AppSettings { HyperVHostGroupId = servers.Id })?.Id);
        Assert.Null(HyperVHosts.Group(data, new AppSettings { HyperVHostGroupId = AppSettings.NoHostGroup }));
    }

    [Fact]
    public void DeletedChosenGroup_FallsBackToAutomatic()
    {
        var (data, hosts, _) = Library("VM Host");

        Assert.Equal(hosts.Id, HyperVHosts.Group(data, new AppSettings { HyperVHostGroupId = Guid.NewGuid() })?.Id);
    }

    [Fact]
    public void PinnedHost_IsAskedFirst_WithoutDuplicates()
    {
        var (data, _, vm) = Library("VM Host");
        var pinned = vm with { HyperVHost = "HVHOST-02.ad.example.com" };

        Assert.Equal(new[] { "HVHOST-02.ad.example.com", "hvhost-01.ad.example.com" }, HyperVHosts.ForConnection(data, new AppSettings(), pinned));
    }

    [Fact]
    public void WithoutAGroup_UsesHostsFoundEarlier()
    {
        var (data, _, _) = Library("Something else");
        var settings = new AppSettings { HyperVHosts = new[] { "found-host" } };

        Assert.False(HyperVHosts.UsesGroup(data, settings));
        Assert.Equal(new[] { "found-host" }, HyperVHosts.ForConnection(data, settings, null));
    }
}
