using RdpHub.Core.Models;

namespace RdpHub.Core.Import;

public static class HostParsing
{
    /// <summary>Splits "server:3390" into host and port; a bare host gets <paramref name="defaultPort"/> (RDP's 3389 unless given).</summary>
    public static (string Host, int Port) SplitHostPort(string value, int defaultPort = Connection.DefaultPort)
    {
        var text = value.Trim();
        var colon = text.LastIndexOf(':');
        // A single colon means host:port; more than one is an IPv6 literal, left as-is.
        if (colon > 0 && text.IndexOf(':') == colon
            && int.TryParse(text[(colon + 1)..], out var port) && port is > 0 and <= 65535)
        {
            return (text[..colon], port);
        }
        return (text, defaultPort);
    }

    /// <summary>Lower-case host for comparisons.</summary>
    public static string Normalize(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>First DNS label, so "srv01" matches "srv01.ad.contoso.com". IP addresses are returned whole.</summary>
    public static string ShortName(string host)
    {
        var normalized = Normalize(host);
        if (System.Net.IPAddress.TryParse(normalized, out _))
        {
            return normalized;
        }
        var dot = normalized.IndexOf('.');
        return dot > 0 ? normalized[..dot] : normalized;
    }
}
