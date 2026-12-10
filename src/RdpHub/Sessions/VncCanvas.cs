using System.Runtime.InteropServices;
using RdpHub.Core.Vnc;

namespace RdpHub.Sessions;

/// <summary>
/// Paints a VNC framebuffer scaled to fit (keeping its shape, black bars around it) and maps points between the
/// control and the remote screen. Painting reads the framebuffer under its lock, straight from its pixel array.
/// </summary>
public sealed class VncCanvas : Control
{
    private const int Halftone = 4;
    private const int SrcCopy = 0x00CC0020;
    private const int DibRgbColors = 0;

    private Framebuffer? _framebuffer;

    public VncCanvas()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.Selectable, true);
        SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
        BackColor = Color.Black;
        TabStop = true;
    }

    public Framebuffer? Framebuffer
    {
        get => _framebuffer;
        set
        {
            _framebuffer = value;
            Invalidate();
        }
    }

    /// <summary>Where the remote screen is drawn inside the control.</summary>
    public Rectangle ScreenArea()
    {
        var fb = _framebuffer;
        if (fb is null || fb.Width == 0 || fb.Height == 0 || ClientSize.Width == 0 || ClientSize.Height == 0)
        {
            return Rectangle.Empty;
        }
        var scale = Math.Min((double)ClientSize.Width / fb.Width, (double)ClientSize.Height / fb.Height);
        var width = Math.Max(1, (int)Math.Round(fb.Width * scale));
        var height = Math.Max(1, (int)Math.Round(fb.Height * scale));
        return new Rectangle((ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);
    }

    /// <summary>Control pixels per remote pixel (1 when unscaled).</summary>
    public double DisplayScale => _framebuffer is { Width: > 0 } fb && ScreenArea() is { Width: > 0 } area ? (double)area.Width / fb.Width : 1;

    /// <summary>A point in the control as a point on the remote screen, clamped to its edges.</summary>
    public Point ToRemote(Point local)
    {
        var fb = _framebuffer;
        var area = ScreenArea();
        if (fb is null || area.IsEmpty || fb.Width <= 0 || fb.Height <= 0)
        {
            return Point.Empty;
        }
        var x = (int)((local.X - area.X) * (double)fb.Width / area.Width);
        var y = (int)((local.Y - area.Y) * (double)fb.Height / area.Height);
        return new Point(Math.Clamp(x, 0, fb.Width - 1), Math.Clamp(y, 0, fb.Height - 1));
    }

    /// <summary>Repaints the part of the control showing <paramref name="remote"/> (a rectangle on the remote screen).</summary>
    public void InvalidateRemote(Rectangle remote)
    {
        var fb = _framebuffer;
        var area = ScreenArea();
        if (fb is null || area.IsEmpty)
        {
            return;
        }
        var sx = (double)area.Width / fb.Width;
        var sy = (double)area.Height / fb.Height;
        var local = Rectangle.FromLTRB(
            area.X + (int)Math.Floor(remote.Left * sx), area.Y + (int)Math.Floor(remote.Top * sy),
            area.X + (int)Math.Ceiling(remote.Right * sx), area.Y + (int)Math.Ceiling(remote.Bottom * sy));
        local.Inflate(2, 2); // Halftone blends neighbours, so redraw a little around the change.
        Invalidate(local);
    }

    /// <summary>
    /// Every key press and release while the canvas has focus, Alt and F10 included, before Windows Forms acts on it (so
    /// Alt doesn't open RDP Hub's menu). Return true when the session took it.
    /// </summary>
    public event Func<Keys, int, bool, bool, bool>? KeyMessage;

    protected override bool IsInputKey(Keys keyData) => true;

    public override bool PreProcessMessage(ref Message msg)
    {
        const int WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105;
        if (msg.Msg is WmKeyDown or WmKeyUp or WmSysKeyDown or WmSysKeyUp && KeyMessage is { } handler)
        {
            var flags = (long)msg.LParam;
            var scanCode = (int)((flags >> 16) & 0xFF);
            var extended = (flags & (1 << 24)) != 0;
            var down = msg.Msg is WmKeyDown or WmSysKeyDown;
            if (handler((Keys)(int)(long)msg.WParam, scanCode, extended, down))
            {
                return true;
            }
        }
        return base.PreProcessMessage(ref msg);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (!Focused)
        {
            Focus();
        }
        base.OnMouseDown(e);
    }

    /// <summary>A paint finished, with how long it took in milliseconds (for diagnosing a slow session).</summary>
    public event Action<double>? Painted;

    protected override void OnPaint(PaintEventArgs e)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            PaintScreen(e);
        }
        finally
        {
            Painted?.Invoke(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private void PaintScreen(PaintEventArgs e)
    {
        var fb = _framebuffer;
        var area = ScreenArea();
        var g = e.Graphics;
        using (var bars = new Region(ClientRectangle))
        {
            bars.Exclude(area);
            g.FillRegion(Brushes.Black, bars);
        }
        if (fb is null || area.IsEmpty)
        {
            return;
        }
        var hdc = g.GetHdc();
        try
        {
            lock (fb.Sync)
            {
                if (fb.Pixels.Length == 0)
                {
                    return;
                }
                var info = new BitmapInfoHeader
                {
                    Size = Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = fb.Width,
                    Height = -fb.Height, // Top row first.
                    Planes = 1,
                    BitCount = 32,
                };
                SetStretchBltMode(hdc, Halftone);
                SetBrushOrgEx(hdc, 0, 0, IntPtr.Zero);
                StretchDIBits(hdc, area.X, area.Y, area.Width, area.Height, 0, 0, fb.Width, fb.Height, fb.Pixels, ref info, DibRgbColors, SrcCopy);
            }
        }
        finally
        {
            g.ReleaseHdc(hdc);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [DllImport("gdi32.dll")]
    private static extern int StretchDIBits(IntPtr hdc, int xDest, int yDest, int destWidth, int destHeight, int xSrc, int ySrc,
        int srcWidth, int srcHeight, int[] bits, ref BitmapInfoHeader info, int usage, int rop);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr previous);
}
