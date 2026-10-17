using RdpHub.Core.Networking;

namespace RdpHub;

/// <summary>Live online status: a periodic, lightweight check of every saved PC's RDP port.</summary>
public sealed partial class MainForm
{
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromMilliseconds(1500);
    private const int StatusParallelism = 32;

    private IReadOnlyDictionary<Guid, Reachability> _status = new Dictionary<Guid, Reachability>();
    private CancellationTokenSource? _statusLoop;
    private CancellationTokenSource? _statusWake;
    private bool _statusRecheckRequested;

    private bool StatusChecksEnabled => _settings.StatusRefreshSeconds > 0;

    private bool IsOnline(Guid id) => _status.TryGetValue(id, out var r) && r.IsOnline;

    private Reachability? StatusOf(Guid id) => _status.TryGetValue(id, out var r) ? r : null;

    /// <summary>(Re)starts the background loop using the current interval; 0 turns checks off.</summary>
    private void StartStatusChecks()
    {
        StopStatusChecks();
        if (!StatusChecksEnabled)
        {
            _status = new Dictionary<Guid, Reachability>();
            RefreshGroups();
            RefreshConnections();
            return;
        }
        var loop = new CancellationTokenSource();
        _statusLoop = loop;
        _ = RunStatusLoopAsync(TimeSpan.FromSeconds(_settings.StatusRefreshSeconds), loop.Token);
    }

    private void StopStatusChecks()
    {
        _statusLoop?.Cancel();
        _statusLoop?.Dispose();
        _statusLoop = null;
    }

    /// <summary>Runs a check now instead of waiting for the next tick (after adding, editing or importing PCs).</summary>
    private void CheckStatusSoon()
    {
        _statusRecheckRequested = true;
        _statusWake?.Cancel();
    }

    private async Task RunStatusLoopAsync(TimeSpan interval, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var connections = _data.Connections;
                var results = await Task.Run(() => ReachabilityChecker.CheckAsync(
                    connections, StatusTimeout, StatusParallelism, DateTimeOffset.UtcNow, token), token);
                if (token.IsCancellationRequested || IsDisposed)
                {
                    return;
                }
                _status = results;
                RefreshGroups();
                RefreshConnections();
                // Free for PCs on this subnet (ARP); remembered for waking them later.
                _ = LearnMacsAsync(_data.Connections.Where(c => IsOnline(c.Id) && c.MacAddress is null).ToArray(), explicitRequest: false);

                // PCs added or edited while that check ran haven't been checked yet: go again straight away.
                if (_statusRecheckRequested)
                {
                    _statusRecheckRequested = false;
                    continue;
                }
                using var wake = CancellationTokenSource.CreateLinkedTokenSource(token);
                _statusWake = wake;
                await Task.Delay(interval, wake.Token).ContinueWith(_ => { }, TaskScheduler.Default);
                _statusWake = null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Never let a status hiccup take the app down; try again on the next tick.
                if (!IsDisposed)
                {
                    SetStatus($"Online check failed: {ex.Message}");
                }
                await Task.Delay(interval, token).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }
}
