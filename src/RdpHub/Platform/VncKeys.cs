using System.Runtime.InteropServices;
using System.Text;

namespace RdpHub.Platform;

/// <summary>
/// Turns Windows keys into X11 keysyms for VNC. Printable keys go through this PC's keyboard layout (so a German "ß"
/// arrives as ß); the rest come from a table. Modifiers follow the usual VNC convention: Ctrl is Control, Alt is Alt,
/// the Windows key is Super, which a Mac reads as Command.
/// </summary>
public static class VncKeys
{
    public const uint ShiftL = 0xFFE1;
    public const uint ControlL = 0xFFE3;
    public const uint AltL = 0xFFE9;
    public const uint SuperL = 0xFFEB;
    public const uint Delete = 0xFFFF;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const uint DontChangeKeyboardState = 0x4;

    private static readonly Dictionary<Keys, uint> Special = new()
    {
        [Keys.Back] = 0xFF08, [Keys.Tab] = 0xFF09, [Keys.Return] = 0xFF0D, [Keys.Escape] = 0xFF1B, [Keys.Delete] = Delete,
        [Keys.Home] = 0xFF50, [Keys.Left] = 0xFF51, [Keys.Up] = 0xFF52, [Keys.Right] = 0xFF53, [Keys.Down] = 0xFF54,
        [Keys.PageUp] = 0xFF55, [Keys.PageDown] = 0xFF56, [Keys.End] = 0xFF57, [Keys.Insert] = 0xFF63,
        [Keys.Pause] = 0xFF13, [Keys.Scroll] = 0xFF14, [Keys.PrintScreen] = 0xFF61, [Keys.Apps] = 0xFF67,
        [Keys.NumLock] = 0xFF7F, [Keys.CapsLock] = 0xFFE5, [Keys.Space] = 0x20,
        [Keys.LShiftKey] = ShiftL, [Keys.RShiftKey] = 0xFFE2, [Keys.ShiftKey] = ShiftL,
        [Keys.LControlKey] = ControlL, [Keys.RControlKey] = 0xFFE4, [Keys.ControlKey] = ControlL,
        [Keys.LMenu] = AltL, [Keys.RMenu] = 0xFFEA, [Keys.Menu] = AltL,
        [Keys.LWin] = SuperL, [Keys.RWin] = 0xFFEC,
        [Keys.Multiply] = 0xFFAA, [Keys.Add] = 0xFFAB, [Keys.Separator] = 0xFFAC, [Keys.Subtract] = 0xFFAD,
        [Keys.Decimal] = 0xFFAE, [Keys.Divide] = 0xFFAF,
    };

    /// <summary>The keysym for a key, or null when it has none (a dead key, an unmapped media key).</summary>
    /// <param name="extended">The key came from the extended block (numeric keypad Enter, right Ctrl/Alt).</param>
    public static uint? ForKey(Keys key, int scanCode, bool extended)
    {
        if (key == Keys.Return && extended)
        {
            return 0xFF8D; // Keypad Enter.
        }
        if (key is >= Keys.F1 and <= Keys.F24)
        {
            return 0xFFBE + (uint)(key - Keys.F1);
        }
        if (key is >= Keys.NumPad0 and <= Keys.NumPad9)
        {
            return 0xFFB0 + (uint)(key - Keys.NumPad0);
        }
        if (Special.TryGetValue(key, out var sym))
        {
            return sym;
        }
        return Printable(key, scanCode) is { } c ? ForChar(c) : null;
    }

    /// <summary>
    /// The keysym for a virtual-key code from an agent's key combination, without this PC's keyboard state: letters
    /// lower-case (Shift is sent as its own key), digits, and the keys in the table.
    /// </summary>
    public static uint? ForVirtualKey(int virtualKey)
    {
        var key = (Keys)virtualKey;
        return key switch
        {
            >= Keys.A and <= Keys.Z => (uint)char.ToLowerInvariant((char)key),
            >= Keys.D0 and <= Keys.D9 => (uint)key,
            >= Keys.F1 and <= Keys.F24 => 0xFFBE + (uint)(key - Keys.F1),
            _ => Special.TryGetValue(key, out var sym) ? sym : null,
        };
    }

    /// <summary>Whether typing <paramref name="c"/> on this PC's layout needs Shift (so an agent's "A" or "!" holds it).</summary>
    public static bool NeedsShift(char c)
    {
        var scan = VkKeyScanEx(c, GetKeyboardLayout(0));
        return scan != -1 && (scan & 0x100) != 0;
    }

    /// <summary>X11's rule: Latin-1 characters are their own keysym; others are 0x01000000 plus the code point.</summary>
    public static uint ForChar(char c) => c switch
    {
        '\n' or '\r' => 0xFF0D,
        '\t' => 0xFF09,
        '\b' => 0xFF08,
        < 'Ā' => c,
        _ => 0x01000000u | c,
    };

    /// <summary>
    /// The character the key types on this PC's layout with the current Shift (and AltGr) state, but ignoring Ctrl and
    /// Alt alone, so Ctrl+C sends "c" with Control held rather than a control character.
    /// </summary>
    private static char? Printable(Keys key, int scanCode)
    {
        var state = new byte[256];
        if (!GetKeyboardState(state))
        {
            return null;
        }
        var altGr = (state[VkControl] & 0x80) != 0 && (state[VkMenu] & 0x80) != 0;
        if (!altGr)
        {
            state[VkControl] = state[(int)Keys.LControlKey] = state[(int)Keys.RControlKey] = 0;
            state[VkMenu] = state[(int)Keys.LMenu] = state[(int)Keys.RMenu] = 0;
        }
        var buffer = new StringBuilder(8);
        var count = ToUnicodeEx((uint)key, (uint)scanCode, state, buffer, buffer.Capacity, DontChangeKeyboardState, GetKeyboardLayout(0));
        return count == 1 && !char.IsControl(buffer[0]) ? buffer[0] : null;
    }

    [DllImport("user32.dll")]
    private static extern bool GetKeyboardState(byte[] state);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint key, uint scanCode, byte[] state, StringBuilder buffer, int size, uint flags, IntPtr layout);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScanEx(char c, IntPtr layout);
}
