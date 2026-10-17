using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using RdpHub.Core.Models;

namespace RdpHub.Core.Networking;

public delegate Task<IPAddress[]> ForwardLookupFunc(string host, CancellationToken cancellationToken);

/// <summary>
/// Resolves saved host names to IPv4 addresses so scan results that only have an IP (no reverse DNS)
/// can still be recognised as machines that are already saved under a name.
/// </summary>
public static class SavedHostResolver
{
    /// <returns>Each resolved address mapped to the ids of the named connections that point at it.</returns>
    public static async Task<IReadOnlyDictionary<IPAddress, IReadOnlySet<Guid>>> ResolveAsync(
        IEnumerable<Connection> connections,
        TimeSpan timeoutPerHost,
        CancellationToken cancellationToken,
        ForwardLookupFunc? lookup = null)
    {
        lookup ??= (host, token) => Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, token);
        var named = connections.Where(c => !IPAddress.TryParse(c.Host, out _)).ToArray();
        var map = new ConcurrentDictionary<IPAddress, ConcurrentBag<Guid>>();

        await Parallel.ForEachAsync(named, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancellationToken },
            async (connection, token) =>
            {
                using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
                source.CancelAfter(timeoutPerHost);
                try
                {
                    foreach (var address in await lookup(connection.Host, source.Token).ConfigureAwait(false))
                    {
                        if (address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            map.GetOrAdd(address, _ => new ConcurrentBag<Guid>()).Add(connection.Id);
                        }
                    }
                }
                catch (Exception ex) when (ex is SocketException or ArgumentException or OperationCanceledException && !token.IsCancellationRequested)
                {
                    // Unresolvable names simply can't be matched by address.
                }
            }).ConfigureAwait(false);

        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<Guid>)kv.Value.ToHashSet());
    }
}
