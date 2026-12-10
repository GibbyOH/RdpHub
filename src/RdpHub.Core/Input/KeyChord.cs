namespace RdpHub.Core.Input;

/// <summary>
/// A key combination an agent asks for, such as "ctrl+shift+esc" or "win+r": modifiers first, then at most one other
/// key. Kept as Windows virtual-key codes so this stays UI-free; the session turns them into scan codes.
/// </summary>
public sealed record KeyChord(IReadOnlyList<int> VirtualKeys)
{
    public const int MaxKeys = 4;

    private static readonly Dictionary<string, int> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11,
        ["alt"] = 0x12, ["option"] = 0x12,
        ["shift"] = 0x10,
        ["win"] = 0x5B, ["windows"] = 0x5B, ["meta"] = 0x5B, ["cmd"] = 0x5B, ["command"] = 0x5B, // A Mac reads the Windows key as Command.
    };

    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = 0x0D, ["return"] = 0x0D,
        ["esc"] = 0x1B, ["escape"] = 0x1B,
        ["tab"] = 0x09,
        ["space"] = 0x20,
        ["backspace"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E,
        ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pgup"] = 0x21,
        ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["printscreen"] = 0x2C,
        ["capslock"] = 0x14,
        ["menu"] = 0x5D, ["apps"] = 0x5D,
    };

    /// <exception cref="FormatException">The text isn't a single chord of known keys.</exception>
    public static KeyChord Parse(string text)
    {
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > MaxKeys || parts.Any(p => p.Length == 0))
        {
            throw new FormatException($"“{text}” isn't a key combination like “ctrl+c” or “enter”.");
        }

        var keys = new List<int>();
        var main = 0;
        foreach (var part in parts)
        {
            if (Modifiers.TryGetValue(part, out var modifier))
            {
                if (keys.Contains(modifier)) throw new FormatException($"“{part}” is in “{text}” twice.");
                keys.Add(modifier);
            }
            else if (main != 0)
            {
                throw new FormatException($"“{text}” has more than one key besides ctrl, alt, shift and win.");
            }
            else
            {
                main = KeyFor(part) ?? throw new FormatException($"“{part}” isn't a key RDP Hub knows.");
            }
        }
        if (main != 0)
        {
            keys.Add(main);
        }
        return new KeyChord(keys);
    }

    private static int? KeyFor(string name)
    {
        if (Named.TryGetValue(name, out var key)) return key;
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) return char.ToUpperInvariant(name[0]);
        if (name.Length is 2 or 3 && (name[0] is 'f' or 'F') && int.TryParse(name[1..], out var n) && n is >= 1 and <= 24) return 0x6F + n;
        return null;
    }
}
