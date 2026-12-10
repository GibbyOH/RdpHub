namespace RdpHub.Core.Vnc;

/// <summary>
/// The remote screen as 32-bit pixels (0x00RRGGBB, top row first), written by the VNC client's receive loop and read
/// by the view that paints it. Lock <see cref="Sync"/> while reading or writing <see cref="Pixels"/>.
/// </summary>
public sealed class Framebuffer
{
    public Framebuffer(int width, int height)
    {
        Resize(width, height);
    }

    public object Sync { get; } = new();

    public int Width { get; private set; }

    public int Height { get; private set; }

    public int[] Pixels { get; private set; } = Array.Empty<int>();

    /// <summary>Starts over at a new size, all black (the server sends the whole screen next).</summary>
    public void Resize(int width, int height)
    {
        if (width < 0 || height < 0 || (long)width * height > MaxPixels)
        {
            throw new VncProtocolException($"The VNC server sent an impossible screen size ({width}×{height}).");
        }
        lock (Sync)
        {
            Width = width;
            Height = height;
            Pixels = new int[width * height];
        }
    }

    /// <summary>
    /// Largest screen accepted: 64 megapixels (400 MB), above two 6K displays side by side, so an untrusted server's
    /// size can't exhaust memory.
    /// </summary>
    public const long MaxPixels = 64L * 1024 * 1024;

    public void Fill(int x, int y, int width, int height, int color)
    {
        Check(x, y, width, height);
        for (var row = 0; row < height; row++)
        {
            Pixels.AsSpan((y + row) * Width + x, width).Fill(color);
        }
    }

    /// <summary>Copies <paramref name="source"/> (width × height pixels, row by row) into the rectangle.</summary>
    public void Put(int x, int y, int width, int height, ReadOnlySpan<int> source)
    {
        Check(x, y, width, height);
        for (var row = 0; row < height; row++)
        {
            source.Slice(row * width, width).CopyTo(Pixels.AsSpan((y + row) * Width + x, width));
        }
    }

    /// <summary>CopyRect: moves a rectangle already on screen, which may overlap where it goes.</summary>
    public void Copy(int sourceX, int sourceY, int x, int y, int width, int height)
    {
        Check(sourceX, sourceY, width, height);
        Check(x, y, width, height);
        // Walk rows bottom-up when moving down, so an overlapping source row isn't overwritten before it's copied.
        // Span.CopyTo handles overlap within a row.
        var down = y > sourceY;
        for (var i = 0; i < height; i++)
        {
            var row = down ? height - 1 - i : i;
            Pixels.AsSpan((sourceY + row) * Width + sourceX, width).CopyTo(Pixels.AsSpan((y + row) * Width + x, width));
        }
    }

    /// <summary>Throws when a rectangle from the server falls outside the screen.</summary>
    public void Check(int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || width < 0 || height < 0 || x + width > Width || y + height > Height)
        {
            throw new VncProtocolException($"The VNC server sent a rectangle outside the screen ({x},{y} {width}×{height} on {Width}×{Height}).");
        }
    }
}

/// <summary>The VNC server sent something RDP Hub can't make sense of; the connection ends with this message.</summary>
public sealed class VncProtocolException : Exception
{
    public VncProtocolException(string message) : base(message)
    {
    }
}

/// <summary>The VNC server refused the sign-in (wrong password, or the account isn't allowed).</summary>
public sealed class VncAuthenticationException : Exception
{
    public VncAuthenticationException(string message) : base(message)
    {
    }
}
