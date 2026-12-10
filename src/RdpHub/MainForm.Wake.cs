using System.Net;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.Core.Remote;
using RdpHub.Platform;

namespace RdpHub;

/// <summary>
/// Waking PCs. Hyper-V VMs can't be woken by a network packet, so they're started through their host.
/// Physical PCs get a Wake-on-LAN packet, relayed by a PC on their subnet when they're behind a router.
/// </summary>
public sealed partial class MainForm
{
    private static readonly TimeSpan HostQueryTimeout = TimeSpan.FromSeconds(40);
    private static readonly TimeSpan StartVmTimeout = TimeSpan.FromSeconds(90);
    private const int HostQueryParallelism = 6;

    private bool _hyperVHostsRediscovered;

    private async Task WakeAsync()
    {
        var targets = SelectedConnections().Select(Current).OfType<Connection>().ToArray();
        if (targets.Length == 0) return;
        var (done, problems) = await WakeTargetsAsync(targets);
        var summary = done.Count > 0 ? string.Join("\n", done) : "Nothing was woken.";
        MessageBox.Show(this, problems.Count == 0 ? summary : summary + "\n\n" + string.Join("\n", problems), "Wake up",
            MessageBoxButtons.OK, problems.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    /// <summary>Wakes each PC (VMs through their Hyper-V host, physical PCs by Wake-on-LAN). Shared by the menu and agents.</summary>
    private async Task<(List<string> Done, List<string> Problems)> WakeTargetsAsync(IReadOnlyList<Connection> targets)
    {
        var done = new List<string>();
        var problems = new List<string>();
        IReadOnlyList<HyperVMachine>? vms = null;

        foreach (var target in targets)
        {
            SetStatus($"Waking {target.Title}…");
            var mayBeVm = target.MacAddress is null || WakeScripts.IsHyperVMac(target.MacAddress) || target.HyperVHost is not null;
            if (mayBeVm)
            {
                // Its own host first (quick), then the rest of the hosts group or the hosts found earlier.
                var vm = target.HyperVHost is { } pinned
                    ? WakeScripts.Match(await ListVmsOnAsync(new[] { pinned }), target.MacAddress, target.Title, target.Host)
                    : null;
                vms ??= vm is null ? await ListHyperVMachinesAsync(rediscover: false) : Array.Empty<HyperVMachine>();
                vm ??= WakeScripts.Match(vms, target.MacAddress, target.Title, target.Host);
                if (vm is null && !_hyperVHostsRediscovered && !Core.Remote.HyperVHosts.UsesGroup(_data, _settings))
                {
                    // A host may have been added since the last search: look again once.
                    vms = await ListHyperVMachinesAsync(rediscover: true);
                    vm = WakeScripts.Match(vms, target.MacAddress, target.Title, target.Host);
                }
                if (vm is not null)
                {
                    RememberHost(target, vm.Host);
                    await StartVmAsync(target, vm, done, problems);
                    continue;
                }
                if (target.MacAddress is not null || target.HyperVHost is not null)
                {
                    var known = Core.Remote.HyperVHosts.ForConnection(_data, _settings, target);
                    var hosts = known.Count == 0 ? "none found" : string.Join(", ", known);
                    problems.Add($"{target.Title}: it's a Hyper-V virtual machine, but no Hyper-V host reported it (hosts: {hosts}).");
                    continue;
                }
                problems.Add($"{target.Title}: not found on any Hyper-V host, and its MAC address isn't known yet. " +
                    "RDP Hub learns it automatically while the PC is online.");
                continue;
            }
            await WakePhysicalAsync(target, done, problems);
        }

        SetStatus(done.Count > 0 ? $"Wake: {done.Count} of {targets.Count} PC(s) on their way." : "Wake: nothing was woken.");
        return (done, problems);
    }

    private async Task StartVmAsync(Connection target, HyperVMachine vm, List<string> done, List<string> problems)
    {
        if (vm.IsRunning)
        {
            done.Add($"{target.Title} is already running (VM \"{vm.Name}\" on {vm.Host}).");
            return;
        }
        var account = AccountForHost(vm.Host);
        if (!account.Allowed)
        {
            problems.Add($"{target.Title}: its Hyper-V host {vm.Host} was added by an agent and has no password of its own saved, " +
                "so RDP Hub won't sign in to it. Edit that PC, or save its password, to allow this.");
            return;
        }
        var result = await RemotePowerShell.RunAsync(vm.Host, account.Account, WakeScripts.StartVm(vm.Name, target.MacAddress),
            StartVmTimeout, CancellationToken.None);
        if (result.Output.Contains(WakeScripts.StartedMarker, StringComparison.Ordinal))
        {
            done.Add($"Started {target.Title} (VM \"{vm.Name}\" on {vm.Host}). It'll be online once Windows has booted.");
        }
        else if (result.Output.Contains(WakeScripts.AlreadyRunningMarker, StringComparison.Ordinal))
        {
            done.Add($"{target.Title} is already running on {vm.Host}.");
        }
        else
        {
            var hint = RemoteScript.HintFor(vm.Host, result.Output);
            problems.Add($"{target.Title}: {vm.Host} couldn't start the VM. {FirstLine(result.Output)}" + (hint is null ? "" : $"\n  Tip: {hint}"));
        }
    }

    private async Task WakePhysicalAsync(Connection target, List<string> done, List<string> problems)
    {
        var mac = target.MacAddress!;
        var address = await Task.Run(() => LastKnownAddress(target.Host));
        var local = address is not null && LocalSubnets.Detect().Any(r => InRange(r, address));
        try
        {
            WakeOnLan.Send(mac, address);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Net.Sockets.SocketException)
        {
            problems.Add($"{target.Title}: couldn't send the wake packet ({ex.Message}).");
            return;
        }
        if (local || address is null)
        {
            done.Add($"Wake packet sent to {target.Title} ({mac}).");
            return;
        }

        // Behind a router: ask an online PC on the same subnet to broadcast it there.
        var relay = await Task.Run(() => FindRelay(target, address));
        if (relay is null)
        {
            problems.Add($"{target.Title} is on another subnet ({address}) and no online saved PC there can relay the wake packet. " +
                "It was broadcast from here, but routers normally block that.");
            return;
        }
        var result = await RemotePowerShell.RunAsync(relay.Host, RemoteAccount(relay).Account, WakeScripts.Relay(mac), HostQueryTimeout, CancellationToken.None);
        if (result.Output.Contains(WakeScripts.StartedMarker, StringComparison.Ordinal))
        {
            done.Add($"Wake packet for {target.Title} sent from {relay.Title}, on the same subnet.");
        }
        else
        {
            problems.Add($"{target.Title}: relaying through {relay.Title} failed. {FirstLine(result.Output)}");
        }
    }

    /// <summary>
    /// An online saved PC on the target's /24 that can broadcast the wake packet locally. A PC an agent added only
    /// relays when it has a password of its own saved.
    /// </summary>
    private Connection? FindRelay(Connection target, IPAddress targetAddress) =>
        _data.Connections
            .Where(c => c.Id != target.Id && !c.IsVnc && IsOnline(c.Id)) // The relay runs PowerShell, so it must be Windows.
            .FirstOrDefault(c => LastKnownAddress(c.Host) is { } ip && WakeScripts.SameSubnet(ip, targetAddress) && RemoteAccount(c).Allowed);

    /// <summary>
    /// VMs on the known Hyper-V hosts. The first time (or when asked to rediscover) every online saved PC is
    /// checked once to find which ones run Hyper-V; the result is remembered in settings.
    /// </summary>
    private async Task<IReadOnlyList<HyperVMachine>> ListHyperVMachinesAsync(bool rediscover)
    {
        // With a hosts group (chosen in Settings, or one named "VM Host"), just ask its members.
        if (Core.Remote.HyperVHosts.UsesGroup(_data, _settings))
        {
            var members = Core.Remote.HyperVHosts.ForConnection(_data, _settings, null);
            SetStatus($"Asking the {members.Count} Hyper-V host(s) in \"{Core.Remote.HyperVHosts.Group(_data, _settings)!.Name}\"…");
            return await ListVmsOnAsync(members);
        }

        var discovering = rediscover || _settings.HyperVHosts.Count == 0;
        if (rediscover) _hyperVHostsRediscovered = true;
        var candidates = discovering
            ? _data.Connections.Where(c => !c.IsVnc && IsOnline(c.Id)).Select(c => c.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : _settings.HyperVHosts.ToArray();
        SetStatus(discovering ? $"Looking for Hyper-V hosts among {candidates.Length} online PC(s) (once)…" : "Asking the Hyper-V hosts…");
        var found = await ListVmsOnAsync(candidates);
        var hosts = found.Select(v => v.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (discovering && hosts.Length > 0 && !hosts.SequenceEqual(_settings.HyperVHosts, StringComparer.OrdinalIgnoreCase))
        {
            SaveSettings(_settings with { HyperVHosts = hosts });
        }
        return found;
    }

    /// <summary>Remembers which host a VM was found on, so the next wake asks that host first.</summary>
    private void RememberHost(Connection target, string host)
    {
        if (!string.Equals(target.HyperVHost, host, StringComparison.OrdinalIgnoreCase) && Current(target) is { } current)
        {
            SaveLibrary(_data.WithConnection(current with { HyperVHost = host }));
        }
    }

    private async Task<IReadOnlyList<HyperVMachine>> ListVmsOnAsync(IReadOnlyList<string> candidates)
    {
        using var gate = new SemaphoreSlim(HostQueryParallelism);
        var perHost = await Task.WhenAll(candidates.Select(async host =>
        {
            // A host an agent added with no password of its own isn't asked (the search tries every online PC).
            var account = AccountForHost(host);
            if (!account.Allowed)
            {
                return (Host: host, Vms: (IReadOnlyList<HyperVMachine>)Array.Empty<HyperVMachine>());
            }
            await gate.WaitAsync();
            try
            {
                var result = await RemotePowerShell.RunAsync(host, account.Account, WakeScripts.ListVms, HostQueryTimeout, CancellationToken.None);
                return (Host: host, Vms: WakeScripts.ParseVmList(host, result.Output));
            }
            finally
            {
                gate.Release();
            }
        }));

        return perHost.SelectMany(h => h.Vms).ToArray();
    }

    /// <summary>The account for a host name: as for the saved PC with that name, else the default admin account.</summary>
    private RemoteAccountChoice<Platform.StoredCredential> AccountForHost(string host) =>
        RemoteAccounts.ForHost(_data.Connections, host) is { } connection
            ? RemoteAccount(connection)
            : new(DefaultCredential(), Allowed: true);

    private static bool InRange(Ipv4Range range, IPAddress address)
    {
        var value = Ipv4Range.ToUInt32(address);
        return value >= range.First && value <= range.Last;
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
}
