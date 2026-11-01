using System.Net;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;

namespace RdpHub.Core.Import;

public sealed record MergeSummary(int GroupsAdded, int ConnectionsAdded, int ConnectionsUpdated)
{
    public static MergeSummary None { get; } = new(0, 0, 0);

    public bool HasChanges => GroupsAdded + ConnectionsAdded + ConnectionsUpdated > 0;
}

/// <summary>Folds imported or discovered machines into the library without creating duplicates.</summary>
public static class LibraryMerger
{
    /// <summary>
    /// True when two addresses name the same machine. Short names match FQDNs ("srv01" = "srv01.ad.contoso.com"),
    /// but two different FQDNs never match on their first label alone.
    /// </summary>
    public static bool SameHost(string a, string b)
    {
        var left = HostParsing.Normalize(a);
        var right = HostParsing.Normalize(b);
        if (left == right)
        {
            return true;
        }
        var eitherIsShort = !left.Contains('.') || !right.Contains('.');
        return eitherIsShort && HostParsing.ShortName(left) == HostParsing.ShortName(right);
    }

    public static (HubData Data, MergeSummary Summary) MergeImport(HubData existing, ImportResult incoming)
    {
        var data = existing;
        var groupsAdded = 0;
        var groupMap = new Dictionary<Guid, Guid>();

        foreach (var group in incoming.Groups)
        {
            var match = data.FindGroupByName(group.Name);
            if (match is null)
            {
                var created = data.Groups.Any(g => g.Id == group.Id) ? Group.Create(group.Name) : group;
                data = data.WithGroup(created);
                groupMap[group.Id] = created.Id;
                groupsAdded++;
            }
            else
            {
                groupMap[group.Id] = match.Id;
            }
        }

        var added = 0;
        var updated = 0;
        foreach (var connection in incoming.Connections)
        {
            var groupId = connection.GroupId is { } g && groupMap.TryGetValue(g, out var mapped) ? mapped : (Guid?)null;
            var match = FindMatch(data, connection.Host, connection.Port);
            if (match is null)
            {
                var id = data.Connections.Any(c => c.Id == connection.Id) ? Guid.NewGuid() : connection.Id;
                data = data.WithConnection(connection with { Id = id, GroupId = groupId });
                added++;
                continue;
            }

            var enriched = Enrich(match, connection, groupId);
            if (enriched != match)
            {
                data = data.WithConnection(enriched);
                updated++;
            }
        }

        return (data, new MergeSummary(groupsAdded, added, updated));
    }

    /// <summary>
    /// Adds scan results that are not already saved, placing them in the named group. Every IP address
    /// that answers RDP is its own entry, so a server reachable on two networks appears once per network.
    /// A result counts as saved only when an entry already points at that exact address: the same IP,
    /// or a saved name that resolves to it.
    /// </summary>
    /// <param name="resolvedSaved">Saved host names already resolved to addresses (see <see cref="SavedHostResolver"/>).</param>
    public static (HubData Data, MergeSummary Summary, IReadOnlyList<Connection> Added) MergeDiscovered(
        HubData existing,
        IEnumerable<DiscoveredHost> hosts,
        string groupName,
        int port = Connection.DefaultPort,
        IReadOnlyDictionary<IPAddress, IReadOnlySet<Guid>>? resolvedSaved = null)
    {
        var data = existing;
        var group = data.FindGroupByName(groupName);
        var groupsAdded = 0;
        var updated = 0;
        var added = new List<Connection>();

        foreach (var host in hosts)
        {
            var label = Label(host);
            var byAddress = FindMatch(data, host.Address.ToString(), port);
            if (byAddress is not null)
            {
                // Already saved by IP: give an unnamed discovered entry the name the machine reports.
                if (byAddress.Source == ConnectionSource.Discovered && string.IsNullOrWhiteSpace(byAddress.DisplayName) && label.Length > 0)
                {
                    data = data.WithConnection(byAddress with { DisplayName = label, Host = host.PreferredHost });
                    updated++;
                }
                continue;
            }

            // A name only identifies this endpoint when it resolves to this very address.
            var savedByName = host.NameResolves && host.Name is { } name && FindMatch(data, name, port) is not null;
            if (savedByName || resolvedSaved?.ContainsKey(host.Address) == true)
            {
                continue;
            }

            if (group is null)
            {
                group = Group.Create(groupName);
                data = data.WithGroup(group);
                groupsAdded++;
            }

            var connection = new Connection
            {
                DisplayName = label,
                Host = host.PreferredHost,
                Port = port,
                GroupId = group.Id,
                Source = ConnectionSource.Discovered,
            };
            data = data.WithConnection(connection);
            added.Add(connection);
        }

        return (data, new MergeSummary(groupsAdded, added.Count, updated), added);
    }

    /// <summary>
    /// Removes auto-discovered entries saved only by IP when a named connection resolves to that same IP.
    /// Only untouched entries go: anything the user renamed, favorited, moved, connected to or set a user
    /// name on is kept. Entries the user added or imported are never removed.
    /// </summary>
    public static (HubData Data, IReadOnlyList<Connection> Removed) RemoveDiscoveredDuplicates(
        HubData data, IReadOnlyDictionary<IPAddress, IReadOnlySet<Guid>> resolvedSaved, Guid? discoveredGroupId = null)
    {
        var removed = data.Connections
            .Where(c => c.Source == ConnectionSource.Discovered
                && string.IsNullOrWhiteSpace(c.DisplayName)
                && !c.IsFavorite
                && c.LastConnectedAt is null
                && c.UserName is null
                && c.CredentialProfileId is null
                && (discoveredGroupId is null || c.GroupId == discoveredGroupId)
                && IPAddress.TryParse(c.Host, out var ip)
                && resolvedSaved.TryGetValue(ip, out var owners)
                && owners.Any(id => id != c.Id && data.Connections.Any(o => o.Id == id && o.Port == c.Port)))
            .ToArray();
        var ids = removed.Select(c => c.Id).ToHashSet();
        return (data with { Connections = data.Connections.Where(c => !ids.Contains(c.Id)).ToArray() }, removed);
    }

    private static Connection? FindMatch(HubData data, string host, int port) =>
        data.Connections.FirstOrDefault(c => c.Port == port && SameHost(c.Host, host));

    /// <summary>Tile label for a scanned machine: the first label of its reported name, upper-cased.</summary>
    private static string Label(DiscoveredHost host) =>
        host.Name is { } name ? HostParsing.ShortName(name).ToUpperInvariant() : "";

    /// <summary>Fills gaps in an existing entry; never overwrites what the user already set.</summary>
    private static Connection Enrich(Connection current, Connection incoming, Guid? groupId) => current with
    {
        DisplayName = string.IsNullOrWhiteSpace(current.DisplayName) ? incoming.DisplayName : current.DisplayName,
        UserName = current.UserName ?? incoming.UserName,
        GroupId = current.GroupId ?? groupId,
        LastConnectedAt = Latest(current.LastConnectedAt, incoming.LastConnectedAt),
    };

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : (a > b ? a : b);
}
