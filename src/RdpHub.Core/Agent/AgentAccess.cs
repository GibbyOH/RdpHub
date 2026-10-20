using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace RdpHub.Core.Agent;

/// <summary>
/// Who may use RDP Hub's agent (MCP) server: this PC always; other machines only when network access is turned on
/// and their address is in the allow-list. Every request must also carry the secret access token.
/// </summary>
public static class AgentAccess
{
    public const int DefaultPort = 47830;

    public static bool IsAllowed(IPAddress remote, bool allowNetwork, IReadOnlyList<string> allowedNetworks)
    {
        var address = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }
        return allowNetwork && allowedNetworks.Any(text => TryParseNetwork(text, out var network) && network.Contains(address));
    }

    /// <summary>Why an allow-list entry can't be used, or null when it can. Accepts "192.168.1.0/24", "10.0.0.5" and IPv6 forms.</summary>
    public static string? ValidateNetwork(string text)
    {
        if (!TryParseNetwork(text, out var network))
        {
            return $"“{text}” isn't a valid network. Use an address (192.168.1.20) or a network (192.168.1.0/24).";
        }
        return network.PrefixLength == 0 ? $"“{text}” would allow every address. List only the networks you trust." : null;
    }

    /// <summary>A new random access token: 32 bytes, URL-safe base64.</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>True when an Authorization header is "Bearer &lt;token&gt;" for this token. Compared in constant time.</summary>
    public static bool TokenMatches(string? authorizationHeader, string token)
    {
        if (string.IsNullOrEmpty(token) || authorizationHeader is null)
        {
            return false;
        }
        var header = authorizationHeader.Trim();
        const string scheme = "Bearer ";
        if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var presented = Encoding.UTF8.GetBytes(header[scheme.Length..].Trim());
        var expected = Encoding.UTF8.GetBytes(token);
        return CryptographicOperations.FixedTimeEquals(presented, expected);
    }

    private static bool TryParseNetwork(string? text, out IPNetwork network)
    {
        network = default;
        var value = text?.Trim() ?? "";
        if (value.Length == 0)
        {
            return false;
        }
        if (!value.Contains('/'))
        {
            if (!IPAddress.TryParse(value, out var single))
            {
                return false;
            }
            value += single.AddressFamily == AddressFamily.InterNetwork ? "/32" : "/128";
        }
        return IPNetwork.TryParse(value, out network);
    }
}
