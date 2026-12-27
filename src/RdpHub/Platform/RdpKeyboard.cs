using System.Runtime.InteropServices;
using RdpHub.Core.Input;

namespace RdpHub.Platform;

/// <summary>
/// Types into a remote session through the RDP control's own SendKeys, so the keys go straight to the session and the
/// user's keyboard is never touched. Characters and key names become scan codes using this PC's keyboard layout, so
/// the remote PC should use the same layout.
/// </summary>
public static class RdpKeyboard
{
    private const short VariantTrue = -1;
    private const short VariantFalse = 0;
    private const uint MapVirtualKeyToScanCode = 0;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkAlt = 0x12;

    /// <summary>The key presses that type <paramref name="text"/>, or the characters this keyboard layout has no key for.</summary>
    public static (IReadOnlyList<IReadOnlyList<KeyStroke>> Presses, string Unsupported) ForText(string text)
    {
        var layout = GetKeyboardLayout(0);
        var presses = new List<IReadOnlyList<KeyStroke>>();
        var unsupported = new HashSet<char>();
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\r':
                    continue;
                case '\n':
                    presses.Add(KeyStrokes.Press(new[] { KeyData(0x0D, layout) }));
                    continue;
            }
            var scan = VkKeyScanEx(ch, layout);
            if (scan == -1)
            {
                unsupported.Add(ch);
                continue;
            }
            var keys = new List<int>();
            var shiftState = (scan >> 8) & 0xFF;
            if ((shiftState & 2) != 0) keys.Add(VkControl);
            if ((shiftState & 4) != 0) keys.Add(VkAlt);
            if ((shiftState & 1) != 0) keys.Add(VkShift);
            keys.Add(scan & 0xFF);
            presses.Add(KeyStrokes.Press(keys.Select(k => KeyData(k, layout)).ToArray()));
        }
        return (presses, new string(unsupported.ToArray()));
    }

    public static IReadOnlyList<KeyStroke> ForChord(KeyChord chord)
    {
        var layout = GetKeyboardLayout(0);
        return KeyStrokes.Press(chord.VirtualKeys.Select(k => KeyData(k, layout)).ToArray());
    }

    /// <summary>A lone Shift tap. The control can swallow the first keys it's sent, so this goes first (harmlessly).</summary>
    public static IReadOnlyList<KeyStroke> Primer() => KeyStrokes.Press(new[] { KeyData(VkShift, GetKeyboardLayout(0)) });

    /// <summary>Sends one batch (at most 20 strokes) to the control. Call on the control's thread; it doesn't need the focus.</summary>
    public static void Send(object ocx, IReadOnlyList<KeyStroke> batch)
    {
        if (batch.Count is 0 or > KeyStrokes.MaxPerCall)
        {
            throw new ArgumentOutOfRangeException(nameof(batch), $"SendKeys takes 1 to {KeyStrokes.MaxPerCall} strokes.");
        }
        var keyUp = batch.Select(s => s.IsUp ? VariantTrue : VariantFalse).ToArray();
        var keyData = batch.Select(s => s.KeyData).ToArray();
        ((INonScriptableSendKeys)ocx).SendKeys(keyData.Length, keyUp, keyData);
    }

    private static int KeyData(int virtualKey, IntPtr layout)
    {
        var scanCode = (int)MapVirtualKeyEx((uint)virtualKey, MapVirtualKeyToScanCode, layout);
        if (scanCode == 0)
        {
            throw new InvalidOperationException($"This PC's keyboard layout has no key for virtual key 0x{virtualKey:X2}.");
        }
        return KeyStrokes.KeyData(scanCode, KeyStrokes.IsExtended(virtualKey));
    }

    /// <summary>
    /// IMsRdpClientNonScriptable with a SendKeys that passes whole arrays. The AxImp-generated one declares them as
    /// "ref bool"/"ref int", which only ever marshals the first element. The slots before it keep the vtable order;
    /// they're never called.
    /// </summary>
    [ComImport, Guid("2F079C4C-87B2-4AFD-97AB-20CDB43038AE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INonScriptableSendKeys
    {
        void Slot1(); // put_ClearTextPassword
        void Slot2(); // put_PortablePassword
        void Slot3(); // get_PortablePassword
        void Slot4(); // put_PortableSalt
        void Slot5(); // get_PortableSalt
        void Slot6(); // put_BinaryPassword
        void Slot7(); // get_BinaryPassword
        void Slot8(); // put_BinarySalt
        void Slot9(); // get_BinarySalt
        void Slot10(); // ResetPassword
        void Slot11(); // NotifyRedirectDeviceChange

        void SendKeys(int numKeys, [In, MarshalAs(UnmanagedType.LPArray)] short[] keyUp, [In, MarshalAs(UnmanagedType.LPArray)] int[] keyData);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScanEx(char ch, IntPtr layout);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr layout);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint threadId);
}
