using RdpHub.Core.Models;

namespace RdpHub.Core.Remote;

/// <summary>
/// Rules for the user's saved PowerShell scripts (the Script library window and "Save as snippet"). Names are
/// unique, ignoring case, across the user's scripts and the built-in ones. Every operation returns a new list.
/// </summary>
public static class ScriptLibrary
{
    public const int MaxNameLength = 80;

    /// <summary>Why the script can't be saved under <paramref name="name"/>, or null when it can.</summary>
    /// <param name="originalName">The name it was saved under before (null for a new script), so keeping or re-casing it is allowed.</param>
    public static string? Validate(string name, string script, IReadOnlyList<CommandSnippet> mine,
        IReadOnlyList<CommandSnippet> builtIn, string? originalName)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return "Give the script a name.";
        }
        if (trimmed.Length > MaxNameLength)
        {
            return $"Keep the name under {MaxNameLength} characters.";
        }
        if (string.IsNullOrWhiteSpace(script))
        {
            return "The script is empty.";
        }
        if (builtIn.FirstOrDefault(s => Same(s.Name, trimmed)) is { } fixedOne)
        {
            return $"“{fixedOne.Name}” is a built-in script. Pick another name.";
        }
        var clash = mine.FirstOrDefault(s => Same(s.Name, trimmed) && !Same(s.Name, originalName));
        return clash is null ? null : $"You already have a script called “{clash.Name}”.";
    }

    /// <summary>Adds the script, or replaces the one saved as <paramref name="originalName"/> in its place (a rename keeps its position).</summary>
    public static IReadOnlyList<CommandSnippet> Save(IReadOnlyList<CommandSnippet> mine, string? originalName, CommandSnippet script)
    {
        var clean = new CommandSnippet(script.Name.Trim(), script.Script.Replace("\r\n", "\n").TrimEnd());
        var index = originalName is null ? -1 : IndexOf(mine, originalName);
        return index < 0
            ? mine.Append(clean).ToArray()
            : mine.Select((s, i) => i == index ? clean : s).ToArray();
    }

    public static IReadOnlyList<CommandSnippet> Delete(IReadOnlyList<CommandSnippet> mine, string name) =>
        mine.Where(s => !Same(s.Name, name)).ToArray();

    /// <summary>"Name (copy)", then "Name (copy 2)", "Name (copy 3)"… whichever is free first.</summary>
    public static string CopyName(string name, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = $"{name} (copy)";
        for (var n = 2; names.Contains(candidate); n++)
        {
            candidate = $"{name} (copy {n})";
        }
        return candidate;
    }

    private static int IndexOf(IReadOnlyList<CommandSnippet> list, string name)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (Same(list[i].Name, name)) return i;
        }
        return -1;
    }

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
}
