using System.Text;

namespace RdpHub.Core.Agent;

/// <summary>
/// Makes text an agent supplied safe to show in the approval prompt, so what the user reads is what will run:
/// control characters (which can cut Windows text short) and bidirectional overrides (which can reorder what's
/// displayed) are shown as visible markers instead of being hidden.
/// </summary>
public static class AgentText
{
    public const int MaxSummaryChars = 300;

    /// <summary>One-line text (a summary or a name): control and bidi characters marked, length capped.</summary>
    public static string ForLine(string text)
    {
        var clean = Mark(text, keepLineBreaks: false);
        return clean.Length <= MaxSummaryChars ? clean : clean[..MaxSummaryChars] + $"… ({text.Length} characters)";
    }

    /// <summary>Multi-line text (a script or message): line breaks and tabs kept, every other control or bidi character marked.</summary>
    public static string ForBlock(string text) => Mark(text, keepLineBreaks: true);

    /// <summary>"12 lines, 340 characters" (so a long payload pushed out of view is still noticed).</summary>
    public static string Size(string text)
    {
        var lines = text.Count(c => c == '\n') + 1;
        return $"{lines} line{(lines == 1 ? "" : "s")}, {text.Length} character{(text.Length == 1 ? "" : "s")}";
    }

    public static bool HasHiddenCharacters(string text) => text.Any(c => IsBidiControl(c) || (char.IsControl(c) && c is not ('\n' or '\r' or '\t')));

    private static string Mark(string text, bool keepLineBreaks)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (keepLineBreaks && c is '\n' or '\r' or '\t')
            {
                sb.Append(c);
            }
            else if (!keepLineBreaks && c is '\n' or '\r' or '\t')
            {
                sb.Append(' ');
            }
            else if (char.IsControl(c) || IsBidiControl(c))
            {
                sb.Append($"[U+{(int)c:X4}]");
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static bool IsBidiControl(char c) =>
        c is '‎' or '‏' or '؜' or (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩');
}
