namespace RdpHub.Core.Input;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>A parsed key combination such as "Ctrl+F1". The key is kept as a name so this stays UI-agnostic.</summary>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, string Key)
{
    private static readonly Dictionary<string, HotkeyModifiers> ModifierNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = HotkeyModifiers.Ctrl,
        ["control"] = HotkeyModifiers.Ctrl,
        ["alt"] = HotkeyModifiers.Alt,
        ["shift"] = HotkeyModifiers.Shift,
        ["win"] = HotkeyModifiers.Win,
        ["windows"] = HotkeyModifiers.Win,
    };

    public static bool TryParse(string? text, out HotkeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            if (!ModifierNames.TryGetValue(part, out var flag))
            {
                return false;
            }
            modifiers |= flag;
        }

        var key = parts[^1];
        if (ModifierNames.ContainsKey(key))
        {
            return false;
        }

        gesture = new HotkeyGesture(modifiers, key);
        return true;
    }

    public static HotkeyGesture Parse(string text) =>
        TryParse(text, out var gesture) && gesture is not null
            ? gesture
            : throw new FormatException($"'{text}' is not a valid hotkey. Use a form like Ctrl+F1.");

    public override string ToString()
    {
        var names = Enum.GetValues<HotkeyModifiers>()
            .Where(m => m != HotkeyModifiers.None && Modifiers.HasFlag(m))
            .Select(m => m.ToString());
        return string.Join('+', names.Append(Key));
    }
}
