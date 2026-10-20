using RdpHub.Core.Models;

namespace RdpHub.Core.Agent;

/// <summary>
/// Finds saved PCs from what an agent calls them: the id, the address, or the display name (any case).
/// An exact id or address wins; otherwise the name must match exactly one PC.
/// </summary>
public static class PcLookup
{
    public static (Connection? Pc, string? Error) Find(HubData data, string reference)
    {
        var text = reference?.Trim() ?? "";
        if (text.Length == 0)
        {
            return (null, "No PC was named.");
        }
        if (Guid.TryParse(text, out var id) && data.Connections.FirstOrDefault(c => c.Id == id) is { } byId)
        {
            return (byId, null);
        }

        var byAddress = data.Connections.Where(c => Same(c.Host, text) || Same(c.Address, text)).ToArray();
        if (byAddress.Length == 1)
        {
            return (byAddress[0], null);
        }

        var byName = byAddress.Length > 0
            ? byAddress
            : data.Connections.Where(c => Same(c.Title, text) || Same(Import.HostParsing.ShortName(c.Host), text)).ToArray();
        return byName.Length switch
        {
            1 => (byName[0], null),
            0 => (null, $"No saved PC is called “{text}”. Call list_pcs to see the saved PCs and their addresses."),
            _ => (null, $"“{text}” matches more than one PC: {string.Join(", ", byName.Select(c => $"{c.Title} ({c.Address})"))}. Use the address instead."),
        };
    }

    /// <summary>Resolves several references; duplicates collapse, and every reference that fails is reported.</summary>
    public static (IReadOnlyList<Connection> Pcs, IReadOnlyList<string> Errors) FindAll(HubData data, IEnumerable<string> references)
    {
        var pcs = new List<Connection>();
        var errors = new List<string>();
        foreach (var reference in references)
        {
            var (pc, error) = Find(data, reference);
            if (pc is null)
            {
                errors.Add(error!);
            }
            else if (pcs.All(p => p.Id != pc.Id))
            {
                pcs.Add(pc);
            }
        }
        return (pcs, errors);
    }

    private static bool Same(string? a, string b) => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);
}
