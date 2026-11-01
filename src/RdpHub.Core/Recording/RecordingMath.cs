using System.Drawing;

namespace RdpHub.Core.Recording;

/// <summary>A click mark drawn into a recording: a ring that grows and fades.</summary>
public readonly record struct RippleShape(float Radius, float Opacity);

/// <summary>Sizes, motion and names for session recordings. UI-free so it can be tested.</summary>
public static class RecordingMath
{
    public const int FramesPerSecond = 15;
    public const int MaxWidth = 1920;
    public const int MaxHeight = 1080;
    public static readonly TimeSpan MaxLength = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan GlideLength = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan RippleLength = TimeSpan.FromMilliseconds(450);

    private const int MaxTitleChars = 60;
    private const float RippleStart = 6f;
    private const float RippleGrowth = 22f;

    /// <summary>The video's frame size: the desktop scaled to fit Full HD, with even sides as H.264 needs.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The desktop has no area.</exception>
    public static Size VideoSize(int desktopWidth, int desktopHeight)
    {
        if (desktopWidth <= 0 || desktopHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(desktopWidth), "The remote desktop has no size yet.");
        }
        var scale = Math.Min(1.0, Math.Min((double)MaxWidth / desktopWidth, (double)MaxHeight / desktopHeight));
        var width = Math.Max(2, (int)(desktopWidth * scale) & ~1);
        var height = Math.Max(2, (int)(desktopHeight * scale) & ~1);
        return new Size(width, height);
    }

    /// <summary>Where a picture goes in the frame: as large as fits, centred, keeping its shape (the desktop may change size mid-recording).</summary>
    public static Rectangle Fit(Size picture, Size frame)
    {
        var scale = Math.Min((double)frame.Width / picture.Width, (double)frame.Height / picture.Height);
        var width = (int)Math.Round(picture.Width * scale);
        var height = (int)Math.Round(picture.Height * scale);
        return new Rectangle((frame.Width - width) / 2, (frame.Height - height) / 2, width, height);
    }

    /// <summary>A point part-way along a pointer move, eased in and out so it looks like a hand moved it.</summary>
    public static Point Glide(Point from, Point to, double progress)
    {
        var t = Math.Clamp(progress, 0, 1);
        var eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        return new Point(
            (int)Math.Round(from.X + (to.X - from.X) * eased),
            (int)Math.Round(from.Y + (to.Y - from.Y) * eased));
    }

    /// <summary>The click mark <paramref name="sinceClick"/> after a click, or null once it has faded.</summary>
    public static RippleShape? Ripple(TimeSpan sinceClick)
    {
        if (sinceClick < TimeSpan.Zero || sinceClick >= RippleLength)
        {
            return null;
        }
        var t = (float)(sinceClick / RippleLength);
        return new RippleShape(RippleStart + RippleGrowth * t, 1f - t);
    }

    /// <summary>"RDP Hub - Exchange Server - 2026-10-20 16-30-05.mp4", with anything a file name can't hold replaced.</summary>
    public static string FileName(string pcTitle, DateTime startedAt)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var title = new string(pcTitle.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (title.Length > MaxTitleChars)
        {
            title = title[..MaxTitleChars];
        }
        return $"RDP Hub - {title} - {startedAt:yyyy-MM-dd HH-mm-ss}.mp4";
    }

    /// <summary>H.264 bitrate for a frame size: about 4 bits a pixel per second, enough for crisp screen text.</summary>
    public static int Bitrate(Size frame) => (int)Math.Clamp((long)frame.Width * frame.Height * 4, 1_000_000, 12_000_000);
}
