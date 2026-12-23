using RdpHub.Core.Models;

namespace RdpHub.Core.Library;

/// <summary>Names the passwords saved for single PCs, and finds the ones no PC uses any more.</summary>
public static class SavedPasswords
{
    /// <summary>
    /// Where a PC's own saved password lives in Credential Manager. A VNC PC's is kept apart from the Windows one for the
    /// same host, so a Windows password is never sent to the Mac's (or a VNC server's) sign-in, and the other way round.
    /// </summary>
    public static string KeyFor(Connection connection) => connection.IsVnc ? "vnc:" + connection.Host : connection.Host;

    /// <summary>
    /// The saved passwords to delete along with <paramref name="deleted"/> PCs: those no PC in <paramref name="remaining"/>
    /// shares. Left behind, one would be used again for whatever is later saved at that address.
    /// </summary>
    public static IReadOnlyList<string> Orphaned(IEnumerable<Connection> deleted, HubData remaining)
    {
        var inUse = remaining.Connections.Select(c => Normalize(KeyFor(c))).ToHashSet(StringComparer.Ordinal);
        return deleted.Select(c => Normalize(KeyFor(c))).Distinct(StringComparer.Ordinal).Where(key => !inUse.Contains(key)).ToArray();
    }

    // As Credential Manager targets are named: trimmed and lower case.
    private static string Normalize(string key) => key.Trim().ToLowerInvariant();
}
