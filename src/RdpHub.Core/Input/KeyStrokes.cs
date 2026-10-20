namespace RdpHub.Core.Input;

/// <summary>One key going down or up, as the RDP control's SendKeys takes it.</summary>
public sealed record KeyStroke(bool IsUp, int KeyData);

/// <summary>
/// Builds what is passed to the RDP control's SendKeys. It takes raw scan codes (not the WM_KEYDOWN lParam its
/// documentation describes; RDCMan and IAP Desktop both send raw scan codes) and at most 20 strokes per call.
/// </summary>
public static class KeyStrokes
{
    public const int MaxPerCall = 20;

    /// <summary>
    /// Marks a key from the extended part of the keyboard (arrows, Delete, Windows…), as RDP's keyboard event does.
    /// Not confirmed against the control yet: if arrows type numpad digits, this is the place to look.
    /// </summary>
    public const int ExtendedFlag = 0x100;

    private static readonly HashSet<int> Extended = new()
    {
        0x21, 0x22, 0x23, 0x24,       // Page Up, Page Down, End, Home
        0x25, 0x26, 0x27, 0x28,       // arrows
        0x2C, 0x2D, 0x2E,             // Print Screen, Insert, Delete
        0x5B, 0x5C, 0x5D,             // Windows keys, menu key
        0x6F, 0x90,                   // numpad /, Num Lock
        0xA3, 0xA5,                   // right Ctrl, right Alt
    };

    public static bool IsExtended(int virtualKey) => Extended.Contains(virtualKey);

    public static int KeyData(int scanCode, bool extended) => extended ? scanCode | ExtendedFlag : scanCode;

    /// <summary>Presses keys together: down in order, then up in reverse order.</summary>
    public static IReadOnlyList<KeyStroke> Press(IReadOnlyList<int> keyData) =>
        keyData.Select(k => new KeyStroke(false, k)).Concat(keyData.Reverse().Select(k => new KeyStroke(true, k))).ToArray();

    /// <summary>Groups presses into SendKeys calls, never splitting one press across two calls.</summary>
    public static IReadOnlyList<IReadOnlyList<KeyStroke>> Batch(IEnumerable<IReadOnlyList<KeyStroke>> presses)
    {
        var batches = new List<IReadOnlyList<KeyStroke>>();
        var current = new List<KeyStroke>();
        foreach (var press in presses)
        {
            if (press.Count > MaxPerCall)
            {
                throw new ArgumentException($"A single key press can't be more than {MaxPerCall} strokes.", nameof(presses));
            }
            if (current.Count + press.Count > MaxPerCall)
            {
                batches.Add(current);
                current = new List<KeyStroke>();
            }
            current.AddRange(press);
        }
        if (current.Count > 0)
        {
            batches.Add(current);
        }
        return batches;
    }
}
