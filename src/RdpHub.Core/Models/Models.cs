using System.Text.Json.Serialization;

namespace RdpHub.Core.Models;

/// <summary>Where a saved connection originally came from.</summary>
public enum ConnectionSource
{
    Manual,
    WindowsApp,
    LegacyRemoteDesktop,
    Discovered,

    /// <summary>
    /// Added by an AI agent. Until the user edits it, RDP Hub never uses the default admin account or the Windows
    /// sign-in on it, and every agent request that touches it asks first.
    /// </summary>
    AddedByAgent,
}

/// <summary>How RDP Hub talks to a saved PC.</summary>
public enum ConnectionProtocol
{
    /// <summary>Windows Remote Desktop, through the Windows RDP control. Remote actions (PowerShell, restart) work too.</summary>
    Rdp,

    /// <summary>
    /// VNC (RFB), for example a Mac's built-in Screen Sharing. Only the session itself: remote actions are Windows-only.
    /// </summary>
    Vnc,
}

/// <summary>A user-defined folder of connections, like the old Remote Desktop app's groups.</summary>
public sealed record Group(Guid Id, string Name)
{
    public static Group Create(string name) => new(Guid.NewGuid(), name.Trim());
}

/// <summary>
/// A named account (user name and password) that several PCs can sign in with. Only the name and user name are kept
/// here; the password lives in Windows Credential Manager under the profile's id.
/// </summary>
public sealed record CredentialProfile(Guid Id, string Name, string UserName)
{
    public static CredentialProfile Create(string name, string userName) => new(Guid.NewGuid(), name.Trim(), userName.Trim());

    /// <summary>
    /// The account signs in only with a smart card or security key (PIV card, YubiKey, Windows Hello): its PCs go straight
    /// to the Windows Security card prompt, and no password is saved. The user name is optional, for reference only.
    /// </summary>
    public bool SmartCardOnly { get; init; }
}

/// <summary>A saved remote PC. Immutable; change it with <c>with</c> expressions.</summary>
public sealed record Connection
{
    public const int DefaultPort = 3389;
    public const int DefaultVncPort = 5900;

    public Guid Id { get; init; } = Guid.NewGuid();
    public string DisplayName { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; } = DefaultPort;

    /// <summary>RDP (Windows) or VNC (a Mac's Screen Sharing, or any VNC server). Older saved PCs have none, so they are RDP.</summary>
    public ConnectionProtocol Protocol { get; init; } = ConnectionProtocol.Rdp;
    public string? UserName { get; init; }
    public Guid? GroupId { get; init; }
    public bool IsFavorite { get; init; }
    public ConnectionSource Source { get; init; } = ConnectionSource.Manual;
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastConnectedAt { get; init; }

    /// <summary>Network card address for Wake-on-LAN, as "AA-BB-CC-DD-EE-FF". Learned automatically or typed in.</summary>
    public string? MacAddress { get; init; }

    /// <summary>The Hyper-V host this PC runs on as a VM, asked first when waking it. Set in Edit or learned on wake.</summary>
    public string? HyperVHost { get; init; }

    /// <summary>Make this PC's smart cards and security keys usable inside the remote session.</summary>
    public bool RedirectSmartCards { get; init; }

    /// <summary>
    /// Sign in on the PC's own Windows sign-in screen, as at its keyboard, instead of with an account from RDP Hub. Turns
    /// off Network Level Authentication for the connection, so the PC must allow connections without it.
    /// </summary>
    public bool SignInAtPc { get; init; }

    /// <summary>
    /// VNC only: ask for the screen uncompressed. A Mac then answers sooner and sends more updates a second, but a
    /// full-screen change costs about 4 bytes a pixel (about 100 MB/s at 2560x1440), so it is for a wired gigabit network.
    /// </summary>
    public bool VncUncompressed { get; init; }

    /// <summary>The credential profile this PC signs in with (and uses for remote actions), if one is chosen.</summary>
    public Guid? CredentialProfileId { get; init; }

    /// <summary>Name shown in the UI: the display name, or the host when none is set.</summary>
    [JsonIgnore]
    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? Host : DisplayName;

    /// <summary>A VNC PC: no Windows remote actions, no smart cards, no Windows sign-in screen.</summary>
    [JsonIgnore]
    public bool IsVnc => Protocol == ConnectionProtocol.Vnc;

    /// <summary>Host plus port when the port is not the protocol's default.</summary>
    [JsonIgnore]
    public string Address => Port == DefaultPortFor(Protocol) ? Host : $"{Host}:{Port}";

    /// <summary>The address as listed on Home: VNC PCs are marked, so a Mac stands out among Windows PCs.</summary>
    [JsonIgnore]
    public string AddressLabel => IsVnc ? $"{Address} · VNC" : Address;

    /// <summary>The port a protocol uses when none is typed: 3389 for RDP, 5900 for VNC.</summary>
    public static int DefaultPortFor(ConnectionProtocol protocol) => protocol == ConnectionProtocol.Vnc ? DefaultVncPort : DefaultPort;
}

/// <summary>The whole saved library: groups, the connections in them, and credential profiles.</summary>
public sealed record HubData(IReadOnlyList<Group> Groups, IReadOnlyList<Connection> Connections)
{
    public static HubData Empty { get; } = new(Array.Empty<Group>(), Array.Empty<Connection>());

    public IReadOnlyList<CredentialProfile> CredentialProfiles { get; init; } = Array.Empty<CredentialProfile>();

    /// <summary>
    /// Replaces missing lists (for example "groups": null in a hand-edited file) with empty ones, and a profile's missing
    /// name or user name with "".
    /// </summary>
    public HubData Normalize() => new(Groups ?? Array.Empty<Group>(), Connections ?? Array.Empty<Connection>())
    {
        CredentialProfiles = CredentialProfiles?.Where(p => p is not null)
            .Select(p => p.Name is null || p.UserName is null ? p with { Name = p.Name ?? "", UserName = p.UserName ?? "" } : p)
            .ToArray() ?? Array.Empty<CredentialProfile>(),
    };

    public Group? FindGroup(Guid? id) => id is null ? null : Groups.FirstOrDefault(g => g.Id == id);

    public CredentialProfile? FindProfile(Guid? id) => id is null ? null : CredentialProfiles.FirstOrDefault(p => p.Id == id);

    /// <summary>The PCs set to sign in with a profile.</summary>
    public IReadOnlyList<Connection> ConnectionsUsing(Guid profileId) =>
        Connections.Where(c => c.CredentialProfileId == profileId).ToArray();

    public HubData WithProfile(CredentialProfile profile)
    {
        var exists = CredentialProfiles.Any(p => p.Id == profile.Id);
        var list = exists
            ? CredentialProfiles.Select(p => p.Id == profile.Id ? profile : p).ToArray()
            : CredentialProfiles.Append(profile).ToArray();
        return this with { CredentialProfiles = list };
    }

    /// <summary>Removes a profile; the PCs that used it go back to their own saved password, or asking.</summary>
    public HubData WithoutProfile(Guid id) => this with
    {
        CredentialProfiles = CredentialProfiles.Where(p => p.Id != id).ToArray(),
        Connections = Connections.Select(c => c.CredentialProfileId == id ? c with { CredentialProfileId = null } : c).ToArray(),
    };

    public Group? FindGroupByName(string name) =>
        Groups.FirstOrDefault(g => string.Equals(g.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public HubData WithConnection(Connection connection)
    {
        var exists = Connections.Any(c => c.Id == connection.Id);
        var list = exists
            ? Connections.Select(c => c.Id == connection.Id ? connection : c).ToArray()
            : Connections.Append(connection).ToArray();
        return this with { Connections = list };
    }

    public HubData WithoutConnection(Guid id) =>
        this with { Connections = Connections.Where(c => c.Id != id).ToArray() };

    public HubData WithGroup(Group group)
    {
        var exists = Groups.Any(g => g.Id == group.Id);
        var list = exists
            ? Groups.Select(g => g.Id == group.Id ? group : g).ToArray()
            : Groups.Append(group).ToArray();
        return this with { Groups = list };
    }

    /// <summary>Removes a group; its connections move to "Ungrouped" rather than being deleted.</summary>
    public HubData WithoutGroup(Guid id) => this with
    {
        Groups = Groups.Where(g => g.Id != id).ToArray(),
        Connections = Connections.Select(c => c.GroupId == id ? c with { GroupId = null } : c).ToArray(),
    };
}
