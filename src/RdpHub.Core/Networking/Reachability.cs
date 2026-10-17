using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using RdpHub.Core.Models;

namespace RdpHub.Core.Networking;

/// <summary>Whether a saved PC's RDP port answered at the last check, and how fast.</summary>
public sealed record Reachability(bool IsOnline, int? LatencyMs, DateTimeOffset CheckedAt)
{
    public string Describe() => IsOnline
        ? LatencyMs is { } ms ? $"Online · {Math.Max(ms, 1)} ms" : "Online"
        : "Offline";
}

public delegate Task TcpConnectFunc(string host, int port, CancellationToken cancellationToken);

/// <summary>
/// Checks every saved PC by opening (and immediately closing) a TCP connection to its RDP port.
/// Lighter than the discovery probe: no RDP handshake, so it is cheap enough to repeat every few seconds.
/// </summary>
public static class ReachabilityChecker
{
    public static async Task<IReadOnlyDictionary<Guid, Reachability>> CheckAsync(
        IEnumerable<Connection> connections,
        TimeSpan timeout,
        int maxParallel,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        TcpConnectFunc? connect = null)
    {
        connect ??= DefaultConnectAsync;
        var results = new ConcurrentDictionary<Guid, Reachability>();

        await Parallel.ForEachAsync(
            connections,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, maxParallel), CancellationToken = cancellationToken },
            async (connection, token) =>
            {
                using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
                source.CancelAfter(timeout);
                var watch = Stopwatch.StartNew();
                try
                {
                    await connect(connection.Host, connection.Port, source.Token).ConfigureAwait(false);
                    results[connection.Id] = new Reachability(true, (int)watch.ElapsedMilliseconds, now);
                }
                catch (Exception ex) when (ex is SocketException or ArgumentException
                    || (ex is OperationCanceledException && !token.IsCancellationRequested))
                {
                    results[connection.Id] = new Reachability(false, null, now);
                }
            }).ConfigureAwait(false);

        return results;
    }

    private static async Task DefaultConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
    }
}
