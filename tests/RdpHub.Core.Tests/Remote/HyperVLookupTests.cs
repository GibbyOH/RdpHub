using RdpHub.Core.Models;
using RdpHub.Core.Remote;

namespace RdpHub.Core.Tests.Remote;

public sealed class HyperVLookupTests
{
    private static readonly HyperVMachine App = new("hv01", "APP01", "Off", Array.Empty<string>());
    private static readonly HyperVMachine Db = new("hv02", "DB01", "Off", Array.Empty<string>());

    private readonly List<string> _asked = new();

    private HyperVLookup Lookup(IReadOnlyList<HyperVMachine> known, IReadOnlyList<HyperVMachine>? rediscovered = null) => new(
        host => { _asked.Add(host); return Vms(known.Where(v => v.Host == host).ToArray()); },
        again => { _asked.Add(again ? "search" : "all"); return Vms(again ? rediscovered ?? known : known); });

    private static Task<IReadOnlyList<HyperVMachine>> Vms(IReadOnlyList<HyperVMachine> vms) => Task.FromResult(vms);

    [Fact]
    public async Task VmWithoutARememberedHost_IsFound_AfterOneThatHadOne()
    {
        var lookup = Lookup(new[] { App, Db });

        Assert.Equal(App, await lookup.FindAsync(new Connection { Host = "app01", HyperVHost = "hv01" }, () => false));
        Assert.Equal(Db, await lookup.FindAsync(new Connection { Host = "db01" }, () => false));
        Assert.Equal(new[] { "hv01", "all" }, _asked);
    }

    [Fact]
    public async Task TheFullList_IsFetchedOncePerRequest()
    {
        var lookup = Lookup(new[] { App, Db });

        await lookup.FindAsync(new Connection { Host = "app01" }, () => false);
        await lookup.FindAsync(new Connection { Host = "db01" }, () => false);

        Assert.Equal(new[] { "all" }, _asked);
    }

    [Fact]
    public async Task VmThatMovedHost_IsFoundOnAnotherOne()
    {
        Assert.Equal(Db, await Lookup(new[] { Db }).FindAsync(new Connection { Host = "db01", HyperVHost = "hv01" }, () => false));
        Assert.Equal(new[] { "hv01", "all" }, _asked);
    }

    [Fact]
    public async Task SearchingAgain_KeepsVmsOnAKnownHostItMissed()
    {
        // The search only asks PCs that show as online, so it can miss a known host.
        var searches = 0;
        var lookup = Lookup(new[] { App }, new[] { Db });

        Assert.Null(await lookup.FindAsync(new Connection { Host = "notavm" }, () => searches++ == 0));
        Assert.Equal(App, await lookup.FindAsync(new Connection { Host = "app01" }, () => false));
        Assert.Equal(Db, await lookup.FindAsync(new Connection { Host = "db01" }, () => false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnknownVm_SearchesForHostsAgain_OnlyWhenAllowed(bool allowed)
    {
        var found = await Lookup(new[] { App }, new[] { App, Db }).FindAsync(new Connection { Host = "db01" }, () => allowed);

        Assert.Equal(allowed ? Db : null, found);
        Assert.Equal(allowed ? new[] { "all", "search" } : new[] { "all" }, _asked);
    }
}
