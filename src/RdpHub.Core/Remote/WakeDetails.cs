using RdpHub.Core.Import;
using RdpHub.Core.Models;

namespace RdpHub.Core.Remote;

/// <summary>Keeps a PC's wake details (MAC address and Hyper-V host) matched to the machine it points at.</summary>
public static class WakeDetails
{
    /// <summary>
    /// The edited PC, without the wake details of the machine it used to point at: when the address changed, a MAC
    /// address or Hyper-V host the user left alone is cleared, so Wake can't start the old machine.
    /// </summary>
    public static Connection AfterEdit(Connection before, Connection after)
    {
        if (IsSameMachine(before.Host, after.Host))
        {
            return after;
        }
        return after with
        {
            MacAddress = after.MacAddress == before.MacAddress ? null : after.MacAddress,
            HyperVHost = string.Equals(after.HyperVHost, before.HyperVHost, StringComparison.OrdinalIgnoreCase) ? null : after.HyperVHost,
        };
    }

    /// <summary>The same address, or a short name and its full form (srv01 and srv01.corp.contoso.com).</summary>
    public static bool IsSameMachine(string a, string b)
    {
        var x = HostParsing.Normalize(a);
        var y = HostParsing.Normalize(b);
        return x == y || ((!x.Contains('.') || !y.Contains('.')) && HostParsing.ShortName(x) == HostParsing.ShortName(y));
    }
}
