using System.Net;
using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;

namespace RdpHub.Core.Tests.Networking;

public sealed class SavedHostResolverTests
{
    private static readonly Dictionary<string, string[]> Dns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["web01.corp.contoso.com"] = new[] { "192.168.0.20" },
        ["web-alias"] = new[] { "192.168.0.20" },
        ["dual"] = new[] { "10.0.0.1", "fe80::1" },
    };

    private static Task<IPAddress[]> Lookup(string host, CancellationToken _) =>
        Dns.TryGetValue(host, out var addresses)
            ? Task.FromResult(addresses.Select(IPAddress.Parse).ToArray())
            : throw new System.Net.Sockets.SocketException(11001);

    [Fact]
    public async Task ResolveAsync_MapsNamedHostsToIpv4_SkipsIpLiteralsAndFailures()
    {
        var iis = new Connection { Host = "web01.corp.contoso.com" };
        var alias = new Connection { Host = "web-alias" };
        var dual = new Connection { Host = "dual" };
        var literal = new Connection { Host = "192.168.0.99" };
        var missing = new Connection { Host = "nowhere" };

        var map = await SavedHostResolver.ResolveAsync(new[] { iis, alias, dual, literal, missing }, TimeSpan.FromSeconds(1), CancellationToken.None, Lookup);

        Assert.Equal(2, map.Count);
        Assert.Equal(new HashSet<Guid> { iis.Id, alias.Id }, map[IPAddress.Parse("192.168.0.20")]);
        Assert.Equal(new HashSet<Guid> { dual.Id }, map[IPAddress.Parse("10.0.0.1")]);
    }

    [Fact]
    public async Task ResolveAsync_SlowLookup_TimesOutQuietly()
    {
        var map = await SavedHostResolver.ResolveAsync(
            new[] { new Connection { Host = "slow" } }, TimeSpan.FromMilliseconds(50), CancellationToken.None,
            async (_, token) => { await Task.Delay(5000, token); return Array.Empty<IPAddress>(); });

        Assert.Empty(map);
    }

    [Fact]
    public void MergeDiscovered_SkipsIpThatASavedNameResolvesTo()
    {
        var iis = new Connection { Host = "web01.corp.contoso.com" };
        var data = HubData.Empty.WithConnection(iis);
        var resolved = new Dictionary<IPAddress, IReadOnlySet<Guid>> { [IPAddress.Parse("192.168.0.20")] = new HashSet<Guid> { iis.Id } };

        var (_, summary, _) = LibraryMerger.MergeDiscovered(
            data, new[] { new DiscoveredHost(IPAddress.Parse("192.168.0.20"), null, RdpSecurity.Nla) }, "Discovered", resolvedSaved: resolved);

        Assert.False(summary.HasChanges);
    }

    [Fact]
    public void RemoveDiscoveredDuplicates_RemovesOnlyAutoDiscoveredIpCopies()
    {
        var iis = new Connection { Host = "web01.corp.contoso.com" };
        var discoveredCopy = new Connection { Host = "192.168.0.20", Source = ConnectionSource.Discovered };
        var manualCopy = new Connection { Host = "192.168.0.20", Source = ConnectionSource.Manual };
        var otherPort = new Connection { Host = "192.168.0.20", Port = 3390, Source = ConnectionSource.Discovered };
        var unrelated = new Connection { Host = "192.168.0.21", Source = ConnectionSource.Discovered };
        var data = new HubData(Array.Empty<Group>(), new[] { iis, discoveredCopy, manualCopy, otherPort, unrelated });
        var resolved = new Dictionary<IPAddress, IReadOnlySet<Guid>> { [IPAddress.Parse("192.168.0.20")] = new HashSet<Guid> { iis.Id } };

        var (result, removed) = LibraryMerger.RemoveDiscoveredDuplicates(data, resolved);

        Assert.Equal(discoveredCopy.Id, Assert.Single(removed).Id);
        Assert.Equal(4, result.Connections.Count);
        Assert.DoesNotContain(result.Connections, c => c.Id == discoveredCopy.Id);
    }
}
