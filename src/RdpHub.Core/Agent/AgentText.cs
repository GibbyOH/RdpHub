using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RdpHub.Core.Models;

namespace RdpHub.Core.Agent;

/// <summary>
/// Makes text an agent supplied safe to show in the approval prompt, so what the user reads is what will run:
/// control characters (which can cut Windows text short) and bidirectional overrides (which can reorder what's
/// displayed) are shown as visible markers instead of being hidden.
/// </summary>
public static partial class AgentText
{
    public const int MaxSummaryChars = 300;

    /// <summary>With more PCs than this, a one-line summary names only the first few; the full list is shown separately.</summary>
    public const int MaxNamedPcs = 6;
    private const int NamedWhenShortened = 5;

    /// <summary>One-line text (a summary or a name): control and invisible characters marked, length capped.</summary>
    public static string ForLine(string text, int maxChars = MaxSummaryChars)
    {
        var clean = Mark(text, keepLineBreaks: false);
        return clean.Length <= maxChars ? clean : clean[..maxChars] + $"… ({text.Length} characters)";
    }

    /// <summary>False for a name with line breaks or characters that aren't drawn, which could disguise what it names.</summary>
    public static bool IsPlainName(string name) => !HasHiddenCharacters(name) && !name.Any(char.IsControl);

    /// <summary>Multi-line text (a script or message): line breaks and tabs kept, every other control or invisible character marked.</summary>
    public static string ForBlock(string text) => Mark(NormalizeLineBreaks(text), keepLineBreaks: true);

    /// <summary>
    /// Turns a carriage return on its own into a normal line break. PowerShell starts a new line there but a text box
    /// doesn't, so a command after one would look like part of the comment before it. Normalize a script once, up front,
    /// so what's shown is what runs.
    /// </summary>
    public static string NormalizeLineBreaks(string text) => LoneCarriageReturn().Replace(text, "\n");

    /// <summary>"12 lines, 340 characters" (so a long payload pushed out of view is still noticed).</summary>
    public static string Size(string text)
    {
        var lines = NormalizeLineBreaks(text).Count(c => c == '\n') + 1;
        return $"{lines} line{(lines == 1 ? "" : "s")}, {text.Length} character{(text.Length == 1 ? "" : "s")}";
    }

    public static bool HasHiddenCharacters(string text)
    {
        var previous = default(Rune);
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsHidden(rune, previous)) return true;
            previous = rune;
        }
        return false;
    }

    /// <summary>"DC01 (dc01.corp.contoso.com)": the address is always shown so a renamed PC can't hide its real target.</summary>
    public static string Label(Connection pc) => HasOwnTitle(pc) ? $"{pc.Title} ({pc.Address})" : pc.Address;

    /// <summary>The PCs in a one-line summary: all of a few, or how many there are and the first of them.</summary>
    public static string Names(IReadOnlyList<Connection> pcs) => pcs.Count <= MaxNamedPcs
        ? string.Join(", ", pcs.Select(Label))
        : $"{pcs.Count} PCs ({string.Join(", ", pcs.Take(NamedWhenShortened).Select(Label))}, …)";

    /// <summary>
    /// Every PC, one per line, ready to show, saying which ones an agent added. The address comes first, so a long name
    /// can't push it out of view.
    /// </summary>
    public static string ForTargets(IReadOnlyList<Connection> pcs) => string.Join("\n", pcs.Select(pc => ForLine(
        pc.Address + (pc.Source == ConnectionSource.AddedByAgent ? " [added by an agent]" : "") + (HasOwnTitle(pc) ? $" ({pc.Title})" : ""))));

    private static bool HasOwnTitle(Connection pc) => !string.Equals(pc.Title, pc.Address, StringComparison.OrdinalIgnoreCase);

    private static string Mark(string text, bool keepLineBreaks)
    {
        var sb = new StringBuilder(text.Length);
        var previous = default(Rune);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is '\n' or '\r' or '\t')
            {
                sb.Append(keepLineBreaks ? (char)rune.Value : ' ');
            }
            else if (IsHidden(rune, previous))
            {
                sb.Append($"[U+{rune.Value:X4}]");
            }
            else
            {
                sb.Append(rune.ToString());
            }
            previous = rune;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Control, direction-changing, zero-width and other characters that are drawn as nothing (or, for the Braille blank, as
    /// a space). The one that only picks the colour version of the emoji before it is left alone.
    /// </summary>
    private static bool IsHidden(Rune rune, Rune previous) => rune.Value is not ('\n' or '\r' or '\t')
        && (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            || rune.Value is 0x034F or 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800 // Joiner, Hangul fillers, Braille blank.
                or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or (>= 0xFE00 and < EmojiStyle) or (>= 0xE0100 and <= 0xE01EF)
            || (rune.Value == EmojiStyle && Rune.GetUnicodeCategory(previous) != UnicodeCategory.OtherSymbol));

    private const int EmojiStyle = 0xFE0F;

    [GeneratedRegex("\r(?!\n)")]
    private static partial Regex LoneCarriageReturn();
}
