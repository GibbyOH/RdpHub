using RdpHub.Core.Models;

namespace RdpHub.Core.Remote;

/// <summary>Decides which saved PCs are the Hyper-V hosts to ask when starting a VM.</summary>
public static class HyperVHosts
{
    /// <summary>Group names picked up automatically when no hosts group has been chosen in Settings.</summary>
    public static readonly string[] AutomaticGroupNames = { "VM Host", "VM Hosts", "Hyper-V Host", "Hyper-V Hosts" };

    /// <summary>
    /// The hosts group in effect: the one chosen in Settings if it still exists, otherwise a group with one of
    /// the <see cref="AutomaticGroupNames"/>, otherwise none.
    /// </summary>
    public static Group? Group(HubData data, AppSettings settings)
    {
        if (settings.HyperVHostGroupId is { } id && data.FindGroup(id) is { } chosen)
        {
            return chosen;
        }
        if (settings.HyperVHostGroupId == AppSettings.NoHostGroup)
        {
            return null;
        }
        return AutomaticGroupNames.Select(data.FindGroupByName).FirstOrDefault(g => g is not null);
    }

    /// <summary>
    /// Host names to ask, in order: the PC's own pinned host first, then the hosts group's members, or (with no
    /// group) the hosts found by searching earlier.
    /// </summary>
    public static IReadOnlyList<string> ForConnection(HubData data, AppSettings settings, Connection? connection)
    {
        var group = Group(data, settings);
        var pool = group is null
            ? settings.HyperVHosts
            : data.Connections.Where(c => c.GroupId == group.Id && !c.IsVnc).Select(c => c.Host).ToArray(); // A Mac never runs Hyper-V.
        var pinned = connection?.HyperVHost;
        return (string.IsNullOrWhiteSpace(pinned) ? pool : pool.Prepend(pinned))
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>True when hosts come from a group, so RDP Hub never needs to search the network for them.</summary>
    public static bool UsesGroup(HubData data, AppSettings settings) => Group(data, settings) is not null;
}
