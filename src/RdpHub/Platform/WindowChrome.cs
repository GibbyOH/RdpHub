using System.Runtime.InteropServices;

namespace RdpHub.Platform;

/// <summary>Adds or removes a window's caption and sizing frame in place, without recreating the window.</summary>
public static class WindowChrome
{
    private const int GwlStyle = -16;
    private const long WsCaption = 0x00C00000;
    private const long WsThickFrame = 0x00040000;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;

    public static void SetFrameless(IntPtr window, bool frameless)
    {
        var style = GetWindowLongPtr(window, GwlStyle).ToInt64();
        style = frameless ? style & ~(WsCaption | WsThickFrame) : style | WsCaption | WsThickFrame;
        SetWindowLongPtr(window, GwlStyle, new IntPtr(style));
        // Tell Windows the frame changed so the non-client area is recalculated.
        SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
