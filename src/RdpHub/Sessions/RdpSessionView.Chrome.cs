using System.Runtime.InteropServices;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>Session extras driven from the main window's menu bar: Ctrl+Alt+Del and thumbnails for the switcher.</summary>
public sealed partial class RdpSessionView
{
    private const int ThumbnailWidth = 400;

    /// <summary>Last captured picture of this session, for the session switcher. Owned by the view.</summary>
    public Bitmap? Thumbnail { get; private set; }

    /// <summary>
    /// Sends Ctrl+Alt+Del to the remote PC. Windows never lets programs inject the real combination, so this
    /// types Ctrl+Alt+End, which the RDP client translates into Ctrl+Alt+Del on the remote side.
    /// </summary>
    public void SendCtrlAltDel()
    {
        if (State != SessionState.Connected)
        {
            return;
        }
        _rdp.Focus();
        try
        {
            KeyboardInput.SendChord(Keys.ControlKey, Keys.Menu, Keys.End);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Blocked (for example by a higher-integrity window in front); the user can press Ctrl+Alt+End themselves.
        }
    }

    /// <summary>Snapshots what the session currently shows on screen (only works while it is visible).</summary>
    public void CaptureThumbnail()
    {
        if (!Visible || State != SessionState.Connected || !IsHandleCreated || Width < 50 || Height < 50)
        {
            return;
        }
        try
        {
            var screen = RectangleToScreen(ClientRectangle);
            using var full = new Bitmap(screen.Width, screen.Height);
            using (var g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(screen.Location, Point.Empty, screen.Size);
            }
            var height = ThumbnailWidth * screen.Height / screen.Width;
            var small = new Bitmap(ThumbnailWidth, height);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(full, 0, 0, ThumbnailWidth, height);
            }
            var old = Thumbnail;
            Thumbnail = small;
            old?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or ExternalException)
        {
            // Capturing can fail while the desktop is locked or the window is moving; keep the old picture.
        }
    }

    private void DisposeChrome()
    {
        Thumbnail?.Dispose();
        Thumbnail = null;
    }
}
