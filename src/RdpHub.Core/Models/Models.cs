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

/// <summary>How a saved PC is signed in to.</summary>
public enum SignInMethod
{
    /// <summary>User name and password (saved in Credential Manager or asked for).</summary>
    Password,

    /// <summary>A certificate on a smart card or security key (PIV card, YubiKey, Windows Hello): Windows asks for the PIN.</summary>
    SmartCard,
}

/// <summary>A user-defined folder of connections, like the old Remote Desktop app's groups.</summary>
public sealed record Group(Guid Id, string Name)
{
    public static Group Create(string name) => new(Guid.NewGuid(), name.Trim());
}

/// <summary>A saved remote PC. Immutable; change it with <c>with</c> expressions.</summary>
public sealed record Connection
{
    public const int DefaultPort = 3389;

    public Guid Id { get; init; } = Guid.NewGuid();
    public string DisplayName { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; } = DefaultPort;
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

    /// <summary>Password or smart card. With a smart card no password is asked for or saved.</summary>
    public SignInMethod SignIn { get; init; } = SignInMethod.Password;

    /// <summary>Make this PC's smart cards and security keys usable inside the remote session.</summary>
    public bool RedirectSmartCards { get; init; }

    /// <summary>Name shown in the UI: the display name, or the host when none is set.</summary>
    [JsonIgnore]
    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? Host : DisplayName;

    /// <summary>Host plus port when the port is not the RDP default.</summary>
    [JsonIgnore]
    public string Address => Port == DefaultPort ? Host : $"{Host}:{Port}";
}

/// <summary>The whole saved library: groups and the connections in them.</summary>
public sealed record HubData(IReadOnlyList<Group> Groups, IReadOnlyList<Connection> Connections)
{
    public static HubData Empty { get; } = new(Array.Empty<Group>(), Array.Empty<Connection>());

    /// <summary>Replaces missing lists (for example "groups": null in a hand-edited file) with empty ones.</summary>
    public HubData Normalize() => new(Groups ?? Array.Empty<Group>(), Connections ?? Array.Empty<Connection>());

    public Group? FindGroup(Guid? id) => id is null ? null : Groups.FirstOrDefault(g => g.Id == id);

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
    public HubData WithoutGroup(Guid id) => new(
        Groups.Where(g => g.Id != id).ToArray(),
        Connections.Select(c => c.GroupId == id ? c with { GroupId = null } : c).ToArray());
}
