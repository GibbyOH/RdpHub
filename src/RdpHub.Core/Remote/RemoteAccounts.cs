using RdpHub.Core.Models;

namespace RdpHub.Core.Remote;

/// <summary>The account a remote call on a saved PC uses. A null account that is allowed means your Windows sign-in.</summary>
/// <param name="Allowed">False when RDP Hub must not sign in to the PC at all without asking.</param>
public readonly record struct RemoteAccountChoice<T>(T? Account, bool Allowed) where T : class
{
    public static RemoteAccountChoice<T> Refused => new(null, Allowed: false);
}

/// <summary>
/// Which account RDP Hub signs in to a PC with for remote administration (WinRM, restarts, sessions, waking).
/// A PC an agent added gets only a password saved for that PC itself until the user edits it: never the default
/// admin account or the Windows sign-in, which would hand those credentials to whatever machine the agent named.
/// </summary>
public static class RemoteAccounts
{
    /// <summary>Whether the default admin account or the Windows sign-in may be used on this PC.</summary>
    public static bool AllowsFallback(Connection pc) => pc.Source != ConnectionSource.AddedByAgent;

    /// <summary>The PC's saved account, else (unless an agent added it) the default admin account, else the Windows sign-in.</summary>
    public static RemoteAccountChoice<T> Choose<T>(Connection pc, Func<T?> saved, Func<T?> defaultAccount) where T : class
    {
        if (saved() is { } own)
        {
            return new(own, Allowed: true);
        }
        return AllowsFallback(pc) ? new(defaultAccount(), Allowed: true) : RemoteAccountChoice<T>.Refused;
    }

    /// <summary>
    /// The saved PC whose account is used for a host name (Hyper-V hosts are kept as names): one the user added or
    /// reviewed wins over one an agent added with the same name. Null when no saved PC has that name.
    /// </summary>
    public static Connection? ForHost(IEnumerable<Connection> connections, string host) =>
        connections
            .Where(c => string.Equals(c.Host, host, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => AllowsFallback(c) ? 0 : 1)
            .FirstOrDefault();
}
