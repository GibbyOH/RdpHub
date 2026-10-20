using System.Runtime.InteropServices;
using System.Text;

namespace RdpHub.Platform;

public enum MouseButton
{
    Left,
    Right,
    Middle,
}

/// <summary>
/// Moves and clicks the mouse inside a remote session by posting mouse messages to the RDP control's input window
/// (IHWindowClass). The control's "allow background input" setting makes it act on them without focus, and the
/// user's own pointer never moves. This is undocumented behaviour of mstscax, which other RDP tools also rely on.
/// </summary>
public static class RdpMouse
{
    public const string InputWindowClass = "IHWindowClass";

    private const uint WmMouseMove = 0x0200;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonDown = 0x0204;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmMButtonDown = 0x0207;
    private const uint WmMButtonUp = 0x0208;
    private const uint WmMouseWheel = 0x020A;
    private const int MkLButton = 0x0001;
    private const int MkRButton = 0x0002;
    private const int MkMButton = 0x0010;
    private const int WheelDelta = 120;

    /// <summary>The control's input window, which covers the remote desktop. Null before the session has drawn it.</summary>
    public static IntPtr FindInputWindow(IntPtr control)
    {
        var found = IntPtr.Zero;
        EnumChildWindows(control, (hwnd, _) =>
        {
            var name = new StringBuilder(64);
            GetClassName(hwnd, name, name.Capacity);
            if (name.ToString() == InputWindowClass && IsWindowVisible(hwnd))
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Size of the input window, which is the remote desktop's size (smart sizing is off).</summary>
    public static Size ClientSize(IntPtr window) => GetClientRect(window, out var r) ? new Size(r.Right - r.Left, r.Bottom - r.Top) : Size.Empty;

    public static void Move(IntPtr window, Point at, int buttons = 0) => Post(window, WmMouseMove, buttons, at);

    public static void Down(IntPtr window, MouseButton button, Point at) => Post(window, DownMessage(button), Mask(button), at);

    public static void Up(IntPtr window, MouseButton button, Point at) => Post(window, UpMessage(button), 0, at);

    /// <summary>The second click of a double-click, which Windows reports as a double-click message instead of a down.</summary>
    public static void DoubleClickDown(IntPtr window, Point at) => Post(window, WmLButtonDblClk, MkLButton, at);

    public static int Mask(MouseButton button) => button switch
    {
        MouseButton.Right => MkRButton,
        MouseButton.Middle => MkMButton,
        _ => MkLButton,
    };

    /// <summary>Turns the wheel: positive <paramref name="notches"/> scroll down, negative scroll up.</summary>
    public static void Wheel(IntPtr window, Point at, int notches)
    {
        // Wheel messages carry screen coordinates, and a positive delta means "away from the user" (up).
        var screen = at;
        ClientToScreen(window, ref screen);
        var wParam = (IntPtr)(((-notches * WheelDelta) & 0xFFFF) << 16);
        Check(PostMessage(window, WmMouseWheel, wParam, Pack(screen)));
    }

    private static uint DownMessage(MouseButton button) => button switch
    {
        MouseButton.Right => WmRButtonDown,
        MouseButton.Middle => WmMButtonDown,
        _ => WmLButtonDown,
    };

    private static uint UpMessage(MouseButton button) => button switch
    {
        MouseButton.Right => WmRButtonUp,
        MouseButton.Middle => WmMButtonUp,
        _ => WmLButtonUp,
    };

    private static void Post(IntPtr window, uint message, int buttons, Point at) =>
        Check(PostMessage(window, message, (IntPtr)buttons, Pack(at)));

    private static IntPtr Pack(Point p) => (IntPtr)((p.Y & 0xFFFF) << 16 | (p.X & 0xFFFF));

    private static void Check(bool posted)
    {
        if (!posted)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
