using RdpHub.Core.Models;

namespace RdpHub.Core.Remote;

/// <summary>
/// Finds the VMs behind the PCs in one wake request. The full list from every known Hyper-V host is slow to get, so it's
/// fetched only when a PC needs it, and then shared by the rest of the request.
/// </summary>
/// <param name="askHost">Lists the VMs on one host.</param>
/// <param name="askAll">Lists the VMs on every known host; true searches for hosts again first.</param>
public sealed class HyperVLookup(
    Func<string, Task<IReadOnlyList<HyperVMachine>>> askHost,
    Func<bool, Task<IReadOnlyList<HyperVMachine>>> askAll)
{
    private IReadOnlyList<HyperVMachine>? _all;

    /// <param name="mayRediscover">Whether to search for hosts again when no known host has the VM.</param>
    public async Task<HyperVMachine?> FindAsync(Connection target, Func<bool> mayRediscover)
    {
        // Its own host first (quick), then the rest of the hosts group or the hosts found earlier.
        if (target.HyperVHost is { } pinned && Match(await askHost(pinned), target) is { } onPinned)
        {
            return onPinned;
        }
        _all ??= await askAll(false);
        if (Match(_all, target) is { } known)
        {
            return known;
        }
        if (!mayRediscover())
        {
            return null;
        }
        // A host may have been added since the last search. The new one can miss a host already known (it only asks PCs that
        // show as online), so keep that host's VMs for the rest of the request.
        var again = await askAll(true);
        var notAskedAgain = _all.Where(vm => !again.Any(a => a.Host.Equals(vm.Host, StringComparison.OrdinalIgnoreCase)));
        _all = again.Concat(notAskedAgain).ToArray();
        return Match(_all, target);
    }

    private static HyperVMachine? Match(IReadOnlyList<HyperVMachine> vms, Connection target) =>
        WakeScripts.Match(vms, target.MacAddress, target.Title, target.Host);
}
