using System.Net;
using System.Net.Sockets;

namespace RdpHub.Core.Networking;

/// <summary>An inclusive IPv4 range of scannable host addresses.</summary>
public sealed record Ipv4Range(uint First, uint Last)
{
    /// <summary>Upper bound on one range so a typo like /8 cannot start a 16-million-host sweep.</summary>
    public const int MaxHosts = 4096;

    public int Count => (int)(Last - First + 1);

    /// <summary>Parses "192.168.0.0/24", "192.168.0.10-192.168.0.40" or a single address.</summary>
    public static bool TryParse(string? text, out Ipv4Range? range, out string? error)
    {
        range = null;
        error = null;
        var value = text?.Trim() ?? "";
        if (value.Length == 0)
        {
            error = "Range is empty.";
            return false;
        }

        if (value.Contains('/'))
        {
            return TryParseCidr(value, out range, out error);
        }

        if (value.Contains('-'))
        {
            var parts = value.Split('-', 2, StringSplitOptions.TrimEntries);
            if (!TryParseAddress(parts[0], out var a) || !TryParseAddress(parts[1], out var b))
            {
                error = $"'{value}' is not a valid address range.";
                return false;
            }
            return TryCreate(Math.Min(a, b), Math.Max(a, b), value, out range, out error);
        }

        if (!TryParseAddress(value, out var single))
        {
            error = $"'{value}' is not a valid IPv4 address.";
            return false;
        }
        range = new Ipv4Range(single, single);
        return true;
    }

    public static Ipv4Range Parse(string text) =>
        TryParse(text, out var range, out var error) && range is not null
            ? range
            : throw new FormatException(error);

    /// <summary>The host range of the subnet an interface address lives in (network and broadcast excluded).</summary>
    public static Ipv4Range FromInterface(IPAddress address, int prefixLength)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Only IPv4 addresses are supported.", nameof(address));
        }
        if (prefixLength is < 0 or > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(prefixLength));
        }
        return HostRange(ToUInt32(address), prefixLength);
    }

    public IEnumerable<IPAddress> Addresses()
    {
        for (var value = (ulong)First; value <= Last; value++)
        {
            yield return FromUInt32((uint)value);
        }
    }

    public override string ToString() =>
        First == Last ? FromUInt32(First).ToString() : $"{FromUInt32(First)}-{FromUInt32(Last)}";

    public static uint ToUInt32(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    public static IPAddress FromUInt32(uint value) =>
        new(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value });

    private static bool TryParseCidr(string value, out Ipv4Range? range, out string? error)
    {
        range = null;
        var parts = value.Split('/', 2, StringSplitOptions.TrimEntries);
        if (!TryParseAddress(parts[0], out var address) || !int.TryParse(parts[1], out var prefix) || prefix is < 0 or > 32)
        {
            error = $"'{value}' is not valid CIDR notation (example: 192.168.0.0/24).";
            return false;
        }
        var hosts = HostRange(address, prefix);
        return TryCreate(hosts.First, hosts.Last, value, out range, out error);
    }

    private static Ipv4Range HostRange(uint address, int prefix)
    {
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        var network = address & mask;
        var broadcast = network | ~mask;
        // /31 and /32 have no separate network/broadcast addresses.
        return prefix >= 31 ? new Ipv4Range(network, broadcast) : new Ipv4Range(network + 1, broadcast - 1);
    }

    private static bool TryCreate(uint first, uint last, string source, out Ipv4Range? range, out string? error)
    {
        range = null;
        error = null;
        if ((ulong)last - first + 1 > MaxHosts)
        {
            error = $"'{source}' covers more than {MaxHosts} addresses. Split it into smaller ranges.";
            return false;
        }
        range = new Ipv4Range(first, last);
        return true;
    }

    private static bool TryParseAddress(string text, out uint value)
    {
        value = 0;
        // IPAddress.TryParse accepts shorthand like "10.1"; require four dotted parts.
        if (text.Count(c => c == '.') != 3 || !IPAddress.TryParse(text, out var address)
            || address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }
        value = ToUInt32(address);
        return true;
    }
}
