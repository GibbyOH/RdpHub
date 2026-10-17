using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RdpHub.Core.Networking;

/// <summary>Finds the IPv4 subnets this PC is directly attached to.</summary>
public static class LocalSubnets
{
    /// <summary>Wider local subnets are clamped to this prefix around the PC's own address.</summary>
    public const int NarrowestScanPrefix = 22;

    public static IReadOnlyList<Ipv4Range> Detect()
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                && !IsHostOnlyVirtualSwitch(n.Name))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => (u.Address, u.PrefixLength));
        return FromAddresses(candidates);
    }

    /// <summary>Turns interface addresses into scan ranges, skipping loopback and link-local addresses.</summary>
    public static IReadOnlyList<Ipv4Range> FromAddresses(IEnumerable<(IPAddress Address, int PrefixLength)> addresses) =>
        addresses
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork
                && !IPAddress.IsLoopback(a.Address)
                && !IsLinkLocal(a.Address)
                && a.PrefixLength is > 0 and <= 32)
            .Select(a => Ipv4Range.FromInterface(a.Address, Math.Max(a.PrefixLength, NarrowestScanPrefix)))
            .Distinct()
            .ToArray();

    /// <summary>Every IPv4 address assigned to this PC.</summary>
    public static IReadOnlySet<IPAddress> LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .ToHashSet();

    /// <summary>Hyper-V "Default Switch" and WSL adapters are NAT networks private to this PC.</summary>
    public static bool IsHostOnlyVirtualSwitch(string adapterName) =>
        adapterName.Contains("Default Switch", StringComparison.OrdinalIgnoreCase)
        || adapterName.Contains("WSL", StringComparison.OrdinalIgnoreCase);

    private static bool IsLinkLocal(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 169 && bytes[1] == 254;
    }
}
