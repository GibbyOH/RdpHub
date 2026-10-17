using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace RdpHub.Core.Networking;

public enum NameSource
{
    None,
    /// <summary>The name in the machine's own RDP certificate.</summary>
    Certificate,
    /// <summary>A reverse-DNS (PTR) name that resolves back to the same address.</summary>
    ReverseDns,
}

/// <param name="Name">The machine's name, if one was found.</param>
/// <param name="NameResolves">True when <paramref name="Name"/> resolves to <paramref name="Address"/> from this PC.</param>
public sealed record DiscoveredHost(
    IPAddress Address,
    string? Name,
    RdpSecurity Security,
    NameSource NameSource = NameSource.None,
    bool NameResolves = false)
{
    /// <summary>
    /// What to connect to: the name when it resolves to this machine from here, otherwise the IP.
    /// A certificate name like "EDGE-LB02" that DNS can't resolve is still shown, but the IP is used to connect.
    /// </summary>
    public string PreferredHost => NameResolves && !string.IsNullOrWhiteSpace(Name) ? Name! : Address.ToString();
}

public sealed record ScanProgress(int Completed, int Total, int Found);

public sealed record ScanOptions(int Port = 3389, int ProbeTimeoutMs = 600, int MaxParallel = 128, int DnsTimeoutMs = 1500);

public delegate Task<ProbeResult> ProbeFunc(IPAddress address, int port, TimeSpan timeout, CancellationToken cancellationToken);

public delegate Task<string?> ReverseLookupFunc(IPAddress address, CancellationToken cancellationToken);

/// <summary>Sweeps IPv4 ranges for machines that answer an RDP handshake, and works out what each is called.</summary>
public sealed class RdpScanner
{
    private readonly ProbeFunc _probe;
    private readonly ReverseLookupFunc _reverseLookup;
    private readonly ForwardLookupFunc _forwardLookup;

    public RdpScanner(ProbeFunc? probe = null, ReverseLookupFunc? reverseLookup = null, ForwardLookupFunc? forwardLookup = null)
    {
        _probe = probe ?? RdpProbe.ProbeAsync;
        _reverseLookup = reverseLookup ?? DefaultReverseLookupAsync;
        _forwardLookup = forwardLookup ?? ((host, token) => Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, token));
    }

    public async Task<IReadOnlyList<DiscoveredHost>> ScanAsync(
        IEnumerable<Ipv4Range> ranges,
        ScanOptions options,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        // Overlapping ranges (for example a local subnet also typed in by hand) are probed once.
        var targets = ranges.SelectMany(r => r.Addresses()).Distinct().ToArray();
        var found = new ConcurrentBag<DiscoveredHost>();
        var completed = 0;
        var timeout = TimeSpan.FromMilliseconds(options.ProbeTimeoutMs);
        var dnsTimeout = TimeSpan.FromMilliseconds(options.DnsTimeoutMs);

        await Parallel.ForEachAsync(
            targets,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.MaxParallel), CancellationToken = cancellationToken },
            async (address, token) =>
            {
                var result = await _probe(address, options.Port, timeout, token).ConfigureAwait(false);
                if (result.IsRdp)
                {
                    found.Add(await IdentifyAsync(address, result, dnsTimeout, token).ConfigureAwait(false));
                }
                var done = Interlocked.Increment(ref completed);
                progress?.Report(new ScanProgress(done, targets.Length, found.Count));
            }).ConfigureAwait(false);

        return found.OrderBy(h => Ipv4Range.ToUInt32(h.Address)).ToArray();
    }

    /// <summary>
    /// Names a machine. Its own certificate wins: reverse DNS zones are often stale or hold several
    /// PTR records per address (web aliases and the like). Reverse DNS is only a fallback, and only
    /// when the name resolves back to the same address.
    /// </summary>
    private async Task<DiscoveredHost> IdentifyAsync(IPAddress address, ProbeResult probe, TimeSpan timeout, CancellationToken token)
    {
        if (probe.CertificateName is { } certName)
        {
            var resolves = await ResolvesToAsync(certName, address, timeout, token).ConfigureAwait(false);
            return new DiscoveredHost(address, certName, probe.Security, NameSource.Certificate, resolves);
        }

        var ptr = await TryAsync(t => _reverseLookup(address, t), timeout, token).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(ptr) && await ResolvesToAsync(ptr, address, timeout, token).ConfigureAwait(false))
        {
            return new DiscoveredHost(address, ptr, probe.Security, NameSource.ReverseDns, NameResolves: true);
        }
        return new DiscoveredHost(address, null, probe.Security);
    }

    private async Task<bool> ResolvesToAsync(string name, IPAddress address, TimeSpan timeout, CancellationToken token)
    {
        var addresses = await TryAsync(t => _forwardLookup(name, t), timeout, token).ConfigureAwait(false);
        return addresses?.Contains(address) == true;
    }

    /// <summary>Runs one DNS query with its own timeout; a failed or slow lookup just yields null.</summary>
    private static async Task<T?> TryAsync<T>(Func<CancellationToken, Task<T>> lookup, TimeSpan timeout, CancellationToken cancellationToken)
        where T : class?
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(timeout);
        try
        {
            return await lookup(source.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<string?> DefaultReverseLookupAsync(IPAddress address, CancellationToken cancellationToken)
    {
        var entry = await Dns.GetHostEntryAsync(address.ToString(), cancellationToken).ConfigureAwait(false);
        // When no PTR record exists Windows echoes the IP back as the host name.
        return entry.HostName == address.ToString() ? null : entry.HostName.ToLowerInvariant();
    }
}
