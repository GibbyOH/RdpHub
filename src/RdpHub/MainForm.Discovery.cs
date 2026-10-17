using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.UI;

namespace RdpHub;

/// <summary>Network scan for machines that offer RDP, and adding what it finds.</summary>
public sealed partial class MainForm
{
    private CancellationTokenSource? _scanCancellation;
    private bool _rescanRequested;

    private void EditScanSettings()
    {
        using var dialog = new ScanSettingsDialog(_settings);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            SaveSettings(dialog.Result);
            if (_scanCancellation is not null)
            {
                // Restart with the new ranges once the running scan stops.
                _rescanRequested = true;
                _scanCancellation.Cancel();
                return;
            }
            _ = ScanNetworkAsync(interactive: true);
        }
    }

    private IReadOnlyList<Ipv4Range> ScanRanges(out IReadOnlyList<string> errors)
    {
        var ranges = new List<Ipv4Range>();
        var problems = new List<string>();
        if (_settings.ScanLocalSubnets)
        {
            ranges.AddRange(LocalSubnets.Detect());
        }
        foreach (var text in _settings.ExtraScanRanges)
        {
            if (Ipv4Range.TryParse(text, out var range, out var error) && range is not null)
            {
                ranges.Add(range);
            }
            else
            {
                problems.Add(error ?? text);
            }
        }
        errors = problems;
        return ranges;
    }

    private async Task ScanNetworkAsync(bool interactive)
    {
        if (_scanCancellation is not null)
        {
            if (interactive) SetStatus("A scan is already running.");
            return;
        }

        IReadOnlyList<Ipv4Range> ranges;
        IReadOnlyList<string> errors;
        try
        {
            ranges = ScanRanges(out errors);
        }
        catch (System.Net.NetworkInformation.NetworkInformationException ex)
        {
            SetStatus($"Couldn't read this PC's network adapters: {ex.Message}");
            return;
        }
        if (ranges.Count == 0)
        {
            SetStatus("Nothing to scan. Open “Scan settings…” to add a range." + (errors.Count > 0 ? " " + errors[0] : ""));
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        var label = string.Join(", ", ranges);
        var progress = new Progress<ScanProgress>(p =>
            SetStatus($"Scanning {label} for RDP… {p.Completed}/{p.Total} checked, {p.Found} found"));
        var options = new ScanOptions(ProbeTimeoutMs: _settings.ProbeTimeoutMs, MaxParallel: _settings.MaxParallelProbes);

        try
        {
            var found = await Task.Run(() => new RdpScanner().ScanAsync(ranges, options, progress, cancellation.Token), cancellation.Token);
            if (IsDisposed)
            {
                return;
            }
            SetStatus("Matching scan results against saved PC names…");
            var saved = _data.Connections;
            var resolved = await Task.Run(() => SavedHostResolver.ResolveAsync(saved, TimeSpan.FromSeconds(2), cancellation.Token), cancellation.Token);
            if (IsDisposed)
            {
                return;
            }
            AddDiscovered(found, resolved, interactive);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Scan cancelled.");
        }
        catch (Exception ex)
        {
            // This runs fire-and-forget, so anything not handled here would vanish and leave the status stuck.
            SetStatus($"Scan failed: {ex.Message}");
        }
        finally
        {
            _scanCancellation = null;
            if (_rescanRequested && !IsDisposed)
            {
                _rescanRequested = false;
                _ = ScanNetworkAsync(interactive: true);
            }
        }
    }

    private void AddDiscovered(
        IReadOnlyList<DiscoveredHost> scanned,
        IReadOnlyDictionary<System.Net.IPAddress, IReadOnlySet<Guid>> resolvedSaved,
        bool interactive)
    {
        // This PC answers on its own subnet too; it never needs a saved connection to itself.
        var own = LocalSubnets.LocalAddresses();
        IReadOnlyList<DiscoveredHost> found = scanned.Where(h => !own.Contains(h.Address)).ToArray();
        var groupName = _settings.DiscoveredGroupName;

        // A saved PC is "known" at an address when its saved name resolves there.
        var owners = resolvedSaved;
        // Earlier scans may have saved a PC by IP before its name was known; drop those untouched copies.
        var (data, removed) = LibraryMerger.RemoveDiscoveredDuplicates(_data, owners, _data.FindGroupByName(groupName)?.Id);

        var toMerge = found;
        if (!_settings.AutoAddDiscovered)
        {
            var unknown = found.Where(h => LibraryMerger.MergeDiscovered(data, new[] { h }, groupName, resolvedSaved: owners).Added.Count > 0).ToArray();
            var chosen = Array.Empty<DiscoveredHost>() as IReadOnlyList<DiscoveredHost>;
            if (unknown.Length > 0)
            {
                using var dialog = new DiscoveryResultsDialog(unknown);
                chosen = dialog.ShowDialog(this) == DialogResult.OK ? dialog.Selected : chosen;
            }
            // Known machines still go through, so unnamed entries pick up their names.
            toMerge = found.Except(unknown).Concat(chosen).ToArray();
        }

        var (merged, summary, added) = LibraryMerger.MergeDiscovered(data, toMerge, groupName, resolvedSaved: owners);
        if (removed.Count > 0 || summary.HasChanges)
        {
            SaveLibrary(merged);
            CheckStatusSoon();
        }
        ReportScan(found.Count, summary, added, removed, interactive);
    }

    private void ReportScan(int found, MergeSummary summary, IReadOnlyList<Connection> added, IReadOnlyList<Connection> removed, bool interactive)
    {
        var parts = new List<string> { $"Scan finished: {found} RDP machine(s) found" };
        parts.Add(added.Count == 0
            ? "nothing new"
            : $"added {added.Count} to “{_settings.DiscoveredGroupName}”: " + string.Join(", ", added.Take(5).Select(c => c.Title)) + (added.Count > 5 ? "…" : ""));
        if (summary.ConnectionsUpdated > 0)
        {
            parts.Add($"updated {summary.ConnectionsUpdated} existing");
        }
        if (removed.Count > 0)
        {
            parts.Add($"removed {removed.Count} duplicate(s): " + string.Join(", ", removed.Select(c => c.Host)));
        }
        SetStatus(string.Join("; ", parts) + ".");

        if (interactive && _settings.AutoAddDiscovered && added.Count > 0)
        {
            MessageBox.Show(this, $"Added {added.Count} new RDP machine(s) to the “{_settings.DiscoveredGroupName}” group:\n\n" +
                string.Join("\n", added.Select(c => $"{c.Title}  ({c.Address})")), "Network scan", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
