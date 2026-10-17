using RdpHub.Core.Models;

namespace RdpHub.Core.Library;

public enum GroupFilterKind
{
    All,
    Favorites,
    Recent,
    Ungrouped,
    Group,
    Online,
}

/// <summary>Which slice of the library the sidebar has selected.</summary>
public sealed record GroupFilter(GroupFilterKind Kind, Guid? GroupId = null)
{
    public static GroupFilter All { get; } = new(GroupFilterKind.All);
    public static GroupFilter Favorites { get; } = new(GroupFilterKind.Favorites);
    public static GroupFilter Recent { get; } = new(GroupFilterKind.Recent);
    public static GroupFilter Ungrouped { get; } = new(GroupFilterKind.Ungrouped);
    public static GroupFilter Online { get; } = new(GroupFilterKind.Online);

    public static GroupFilter ForGroup(Guid id) => new(GroupFilterKind.Group, id);

    /// <summary>Stable text form for saving the last selection in settings.</summary>
    public string Serialize() => Kind == GroupFilterKind.Group ? $"group:{GroupId}" : Kind.ToString();

    public static GroupFilter Deserialize(string? text)
    {
        if (text?.StartsWith("group:", StringComparison.Ordinal) == true && Guid.TryParse(text[6..], out var id))
        {
            return ForGroup(id);
        }
        return Enum.TryParse<GroupFilterKind>(text, out var kind) && kind != GroupFilterKind.Group ? new GroupFilter(kind) : All;
    }
}

public static class LibraryQuery
{
    public static readonly TimeSpan RecentWindow = TimeSpan.FromDays(30);

    public static IReadOnlyList<Connection> Apply(
        HubData data,
        GroupFilter filter,
        string? search,
        SortField sortField,
        SortDirection direction,
        DateTimeOffset now,
        Func<Guid, bool>? isOnline = null)
    {
        var groupNames = data.Groups.ToDictionary(g => g.Id, g => g.Name);
        var filtered = data.Connections.Where(c => MatchesFilter(c, filter, groupNames, now, isOnline) && MatchesSearch(c, search, groupNames));
        return Sort(filtered, sortField, direction, groupNames).ToArray();
    }

    /// <param name="isOnline">Live reachability per connection id; without it the Online filter matches nothing.</param>
    public static int Count(HubData data, GroupFilter filter, DateTimeOffset now, Func<Guid, bool>? isOnline = null)
    {
        var groupNames = data.Groups.ToDictionary(g => g.Id, g => g.Name);
        return data.Connections.Count(c => MatchesFilter(c, filter, groupNames, now, isOnline));
    }

    public static string GroupName(HubData data, Connection connection) =>
        data.FindGroup(connection.GroupId)?.Name ?? "Ungrouped";

    private static bool MatchesFilter(
        Connection c, GroupFilter filter, IReadOnlyDictionary<Guid, string> groups, DateTimeOffset now, Func<Guid, bool>? isOnline) =>
        filter.Kind switch
        {
            GroupFilterKind.All => true,
            GroupFilterKind.Favorites => c.IsFavorite,
            GroupFilterKind.Recent => c.LastConnectedAt is { } at && now - at <= RecentWindow,
            GroupFilterKind.Ungrouped => c.GroupId is null || !groups.ContainsKey(c.GroupId.Value),
            GroupFilterKind.Group => c.GroupId == filter.GroupId,
            GroupFilterKind.Online => isOnline?.Invoke(c.Id) == true,
            _ => true,
        };

    private static bool MatchesSearch(Connection c, string? search, IReadOnlyDictionary<Guid, string> groups)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }
        var groupName = c.GroupId is { } id && groups.TryGetValue(id, out var name) ? name : "";
        // Every word must appear somewhere, so "web prod" finds "Web01" in group "Production".
        return search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(term =>
            c.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
            || c.Host.Contains(term, StringComparison.OrdinalIgnoreCase)
            || groupName.Contains(term, StringComparison.OrdinalIgnoreCase)
            || (c.UserName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    private static IEnumerable<Connection> Sort(
        IEnumerable<Connection> items, SortField field, SortDirection direction, IReadOnlyDictionary<Guid, string> groups)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var descending = direction == SortDirection.Descending;
        string GroupOf(Connection c) => c.GroupId is { } id && groups.TryGetValue(id, out var n) ? n : "￿";

        var ordered = field switch
        {
            SortField.Host => Order(items, c => c.Host, comparer, descending),
            SortField.Group => Order(items, GroupOf, comparer, descending),
            SortField.LastConnected => descending
                ? items.OrderByDescending(c => c.LastConnectedAt ?? DateTimeOffset.MinValue)
                : items.OrderBy(c => c.LastConnectedAt ?? DateTimeOffset.MaxValue),
            SortField.DateAdded => descending ? items.OrderByDescending(c => c.AddedAt) : items.OrderBy(c => c.AddedAt),
            _ => Order(items, c => c.Title, comparer, descending),
        };
        // Ties always fall back to name A-Z so the order is stable.
        return ordered.ThenBy(c => c.Title, comparer).ThenBy(c => c.Id);
    }

    private static IOrderedEnumerable<Connection> Order(
        IEnumerable<Connection> items, Func<Connection, string> key, IComparer<string> comparer, bool descending) =>
        descending ? items.OrderByDescending(key, comparer) : items.OrderBy(key, comparer);
}
