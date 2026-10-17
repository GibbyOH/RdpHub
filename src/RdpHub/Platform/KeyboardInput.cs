using System.Runtime.InteropServices;

namespace RdpHub.Platform;

/// <summary>Types key chords into the focused window with SendInput.</summary>
public static class KeyboardInput
{
    private const int InputKeyboard = 1;
    private const uint KeyUp = 0x0002;
    private const uint ExtendedKey = 0x0001;

    /// <summary>Presses the keys in order, then releases them in reverse order.</summary>
    public static void SendChord(params Keys[] keys)
    {
        var inputs = new List<Input>();
        inputs.AddRange(keys.Select(k => Key(k, up: false)));
        inputs.AddRange(keys.Reverse().Select(k => Key(k, up: true)));
        var array = inputs.ToArray();
        if (SendInput((uint)array.Length, array, Marshal.SizeOf<Input>()) != array.Length)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static Input Key(Keys key, bool up)
    {
        // Navigation keys like End live on the extended part of the keyboard.
        var extended = key is Keys.End or Keys.Home or Keys.Delete or Keys.Insert or Keys.PageUp or Keys.PageDown
            or Keys.Left or Keys.Right or Keys.Up or Keys.Down;
        return new Input
        {
            Type = InputKeyboard,
            Keyboard = new KeyboardInputData
            {
                VirtualKey = (ushort)key,
                Flags = (up ? KeyUp : 0) | (extended ? ExtendedKey : 0),
            },
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public int Type;
        public KeyboardInputData Keyboard;
        // The native INPUT is a union sized for MOUSEINPUT; pad so Marshal.SizeOf matches.
        private readonly long _padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInputData
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}
