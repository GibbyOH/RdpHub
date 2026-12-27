using System.Runtime.InteropServices;

namespace RdpHub.Sessions;

/// <summary>Pictures of the session for the session switcher.</summary>
public abstract partial class SessionView
{
    private const int ThumbnailWidth = 400;

    /// <summary>Last captured picture of this session, for the session switcher. Owned by the view.</summary>
    public Bitmap? Thumbnail { get; private set; }

    /// <summary>Snapshots what the session currently shows on screen (only works while it is visible).</summary>
    public void CaptureThumbnail()
    {
        if (!Visible || IsInBackground || State != SessionState.Connected || !IsHandleCreated || Width < 50 || Height < 50)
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
