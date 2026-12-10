using PixelFormat = System.Drawing.Imaging.PixelFormat;
using ImageLockMode = System.Drawing.Imaging.ImageLockMode;
using System.Runtime.InteropServices;
using RdpHub.Core.Vnc;

namespace RdpHub.Platform;

/// <summary>Windows cursors for VNC sessions: the remote pointer's own shape, or a small dot until the server sends one.</summary>
public static class CursorFactory
{
    /// <summary>A 5-pixel dot: shows where the pointer is without hiding the remote one when the server draws its own.</summary>
    public static NativeCursor? Dot()
    {
        using var bitmap = new Bitmap(5, 5, PixelFormat.Format32bppArgb);
        for (var y = 0; y < 5; y++)
        {
            for (var x = 0; x < 5; x++)
            {
                var edge = x is 0 or 4 || y is 0 or 4;
                var corner = (x is 0 or 4) && (y is 0 or 4);
                if (!corner)
                {
                    bitmap.SetPixel(x, y, edge ? Color.White : Color.Black);
                }
            }
        }
        return Create(bitmap, 2, 2);
    }

    /// <summary>The server's pointer, scaled by <paramref name="scale"/> to match how the screen is shown.</summary>
    public static NativeCursor? FromVnc(VncCursor shape, double scale)
    {
        // Opaque where the mask shows the pixel, transparent elsewhere; written in one go rather than pixel by pixel.
        var argb = new int[shape.Width * shape.Height];
        for (var y = 0; y < shape.Height; y++)
        {
            for (var x = 0; x < shape.Width; x++)
            {
                var i = y * shape.Width + x;
                argb[i] = shape.IsVisible(x, y) ? unchecked((int)0xFF000000) | (shape.Pixels[i] & 0xFFFFFF) : 0;
            }
        }
        using var bitmap = new Bitmap(shape.Width, shape.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, shape.Width, shape.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var row = 0; row < shape.Height; row++)
            {
                Marshal.Copy(argb, row * shape.Width, data.Scan0 + row * data.Stride, shape.Width);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        scale = Math.Clamp(scale, 0.5, 2);
        var width = Math.Max(1, (int)Math.Round(shape.Width * scale));
        var height = Math.Max(1, (int)Math.Round(shape.Height * scale));
        if (width == shape.Width && height == shape.Height)
        {
            return Create(bitmap, shape.HotX, shape.HotY);
        }
        using var scaled = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(bitmap, 0, 0, width, height);
        }
        return Create(scaled, (int)(shape.HotX * scale), (int)(shape.HotY * scale));
    }

    /// <summary>Null when Windows couldn't make the cursor; the caller keeps its current one.</summary>
    private static NativeCursor? Create(Bitmap bitmap, int hotX, int hotY)
    {
        var icon = bitmap.GetHicon();
        try
        {
            if (!GetIconInfo(icon, out var info))
            {
                return null;
            }
            try
            {
                info.IsIcon = false;
                info.HotX = Math.Clamp(hotX, 0, bitmap.Width - 1);
                info.HotY = Math.Clamp(hotY, 0, bitmap.Height - 1);
                var cursor = CreateIconIndirect(ref info);
                return cursor == IntPtr.Zero ? null : new NativeCursor(cursor);
            }
            finally
            {
                DeleteObject(info.Mask);
                DeleteObject(info.Color);
            }
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
        public int HotX;
        public int HotY;
        public IntPtr Mask;
        public IntPtr Color;
    }

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref IconInfo info);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    internal static extern bool DestroyCursor(IntPtr cursor);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}

/// <summary>
/// A cursor RDP Hub made, which Windows Forms won't free (a <see cref="System.Windows.Forms.Cursor"/> made from a handle
/// doesn't own it). Dispose once no control uses it any more.
/// </summary>
public sealed class NativeCursor : IDisposable
{
    private IntPtr _handle;

    public NativeCursor(IntPtr handle)
    {
        _handle = handle;
        Cursor = new Cursor(handle);
    }

    public Cursor Cursor { get; }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            CursorFactory.DestroyCursor(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
