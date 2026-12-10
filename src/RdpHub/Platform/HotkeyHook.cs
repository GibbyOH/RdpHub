using System.Diagnostics;
using System.Runtime.InteropServices;
using RdpHub.Core.Input;

namespace RdpHub.Platform;

/// <summary>
/// Low-level keyboard hook that catches the app's session hotkeys before an embedded RDP session
/// can forward them to the remote PC. It only acts while one of this app's windows is in front.
/// </summary>
public sealed class HotkeyHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private readonly LowLevelKeyboardProc _callback;
    private readonly int _processId = Environment.ProcessId;
    private IReadOnlyList<(HotkeyModifiers Modifiers, Keys Key, Action Action)> _bindings = Array.Empty<(HotkeyModifiers, Keys, Action)>();
    private IntPtr _hook;

    /// <summary>
    /// Offered the Windows keys (press and release) while one of this app's windows is in front; returning true swallows
    /// the key, so Windows doesn't open Start. A VNC session uses it to send the Windows key to a Mac as Command.
    /// </summary>
    public Func<Keys, bool, bool>? WindowsKeyHandler { get; set; }

    public HotkeyHook()
    {
        // Keep the delegate in a field so the GC cannot collect it while Windows still calls it.
        _callback = HookProc;
    }

    /// <summary>Replaces the active bindings. Unparseable gestures are reported and skipped.</summary>
    public IReadOnlyList<string> SetBindings(IEnumerable<(string Gesture, Action Action)> bindings)
    {
        var errors = new List<string>();
        var parsed = new List<(HotkeyModifiers, Keys, Action)>();
        foreach (var (gesture, action) in bindings)
        {
            if (HotkeyGesture.TryParse(gesture, out var g) && g is not null && Enum.TryParse<Keys>(g.Key, true, out var key))
            {
                parsed.Add((g.Modifiers, key, action));
            }
            else
            {
                errors.Add($"Hotkey '{gesture}' is not valid and was ignored.");
            }
        }
        _bindings = parsed;
        return errors;
    }

    /// <summary>
    /// (Re)installs the hook. Windows calls the most recently installed hook first, so calling this
    /// after an RDP session starts puts the app's hotkeys ahead of the session's own keyboard capture.
    /// </summary>
    public void Install()
    {
        Uninstall();
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WhKeyboardLl, _callback, GetModuleHandle(module?.ModuleName), 0);
        if (_hook == IntPtr.Zero)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public void Uninstall()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    public void Dispose() => Uninstall();

    private IntPtr HookProc(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && WindowsKeyHandler is { } winKeys && IsOurWindowInFront())
        {
            var key = (Keys)Marshal.ReadInt32(data);
            if (key is Keys.LWin or Keys.RWin && HandleWindowsKey(winKeys, key, message == WmKeyDown || message == WmSysKeyDown, message))
            {
                return 1;
            }
        }
        if (code >= 0 && (message == WmKeyDown || message == WmSysKeyDown) && IsOurWindowInFront())
        {
            var vk = (Keys)Marshal.ReadInt32(data);
            var modifiers = CurrentModifiers();
            foreach (var (mods, key, action) in _bindings)
            {
                if (key == vk && mods == modifiers)
                {
                    try
                    {
                        action();
                    }
                    catch (InvalidOperationException)
                    {
                        // The window is closing; an exception escaping a native callback would end the process.
                        break;
                    }
                    return 1; // Swallow it so the remote session never sees the hotkey.
                }
            }
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    private static bool HandleWindowsKey(Func<Keys, bool, bool> handler, Keys key, bool down, IntPtr message)
    {
        if (!down && message != WmKeyUp && message != WmSysKeyUp)
        {
            return false;
        }
        try
        {
            return handler(key, down);
        }
        catch (InvalidOperationException)
        {
            return false; // The window is closing; an exception escaping a native callback would end the process.
        }
    }

    private static HotkeyModifiers CurrentModifiers()
    {
        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
        var result = HotkeyModifiers.None;
        if (Down(VkControl)) result |= HotkeyModifiers.Ctrl;
        if (Down(VkMenu)) result |= HotkeyModifiers.Alt;
        if (Down(VkShift)) result |= HotkeyModifiers.Shift;
        if (Down(VkLWin) || Down(VkRWin)) result |= HotkeyModifiers.Win;
        return result;
    }

    private bool IsOurWindowInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == _processId;
    }

    private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
