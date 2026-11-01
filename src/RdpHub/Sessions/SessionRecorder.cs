using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading.Channels;
using RdpHub.Core.Recording;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>Where the agent's pointer is on the remote desktop, and its latest click, at the moment a frame is taken.</summary>
public readonly record struct PointerSnapshot(Point? Position, Point? ClickAt, TimeSpan SinceClick);

/// <summary>
/// Records one session to an MP4. Frames are captured on the UI thread by a timer (capturing touches the window) and
/// handed to a background thread that draws the agent's pointer and encodes. The encoder never waits on the UI thread,
/// so stopping can't deadlock it. When a capture fails (the tab is hidden or minimized) the last picture repeats.
/// </summary>
public sealed class SessionRecorder
{
    private const int QueuedFrames = 3; // A slow encoder drops frames rather than holding pictures in memory.
    private static readonly TimeSpan FrameLength = TimeSpan.FromSeconds(1.0 / RecordingMath.FramesPerSecond);

    private readonly Func<Bitmap?> _capture;
    private readonly Func<PointerSnapshot> _pointer;
    // A frame dropped because the encoder is behind still holds a full-size bitmap; free it straight away.
    private readonly Channel<Frame> _frames = Channel.CreateBounded<Frame>(new BoundedChannelOptions(QueuedFrames)
    {
        FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true, SingleWriter = true,
    }, dropped => dropped.Picture?.Dispose());
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private string _stopReason = "it was stopped";
    private TimeSpan? _length;
    private volatile bool _encoderFailed;
    private bool _stopped;

    /// <param name="capture">Called on the UI thread; returns the session's desktop, or null when it can't be pictured right now.</param>
    /// <param name="pointer">Called on the UI thread with each capture.</param>
    public SessionRecorder(string path, Size videoSize, Func<Bitmap?> capture, Func<PointerSnapshot> pointer)
    {
        Path = path;
        VideoSize = videoSize;
        _capture = capture;
        _pointer = pointer;
        _timer = new System.Windows.Forms.Timer { Interval = (int)FrameLength.TotalMilliseconds };
        _timer.Tick += (_, _) => CaptureFrame();
        Completion = Task.Run(EncodeAsync);
        _timer.Start();
    }

    public string Path { get; }

    public Size VideoSize { get; }

    /// <summary>Finishes when the file is complete (or failed); it never needs the UI thread.</summary>
    public Task<RecordingResult> Completion { get; }

    /// <summary>Completes once the video file is open and the encoder is running, or fails with why it couldn't start.</summary>
    public Task Ready => _ready.Task;

    /// <summary>Stops capturing; the file is finished in the background (see <see cref="Completion"/>). Call on the UI thread.</summary>
    public void Stop(string reason)
    {
        if (_stopped)
        {
            return;
        }
        _stopped = true;
        _stopReason = reason;
        _length = _clock.Elapsed; // Not counting the time the file takes to finish.
        _timer.Stop();
        _timer.Dispose();
        _frames.Writer.TryComplete();
    }

    private void CaptureFrame()
    {
        if (_stopped)
        {
            return;
        }
        if (_encoderFailed)
        {
            Stop("the video encoder failed");
            return;
        }
        if (_clock.Elapsed >= RecordingMath.MaxLength)
        {
            Stop($"it reached the {RecordingMath.MaxLength.TotalMinutes:0}-minute limit");
            return;
        }
        Bitmap? picture;
        try
        {
            picture = _capture();
        }
        catch (Exception)
        {
            picture = null; // A failed capture repeats the last picture; it must never escape the timer.
        }
        if (!_frames.Writer.TryWrite(new Frame(picture, _pointer(), _clock.Elapsed)))
        {
            picture?.Dispose(); // Only when the channel has been completed (stopping).
        }
    }

    private async Task<RecordingResult> EncodeAsync()
    {
        Bitmap? last = null;
        try
        {
            using var writer = new Mp4Writer(Path, VideoSize);
            using var canvas = new Bitmap(VideoSize.Width, VideoSize.Height, PixelFormat.Format32bppRgb);
            _ready.TrySetResult();
            await foreach (var frame in _frames.Reader.ReadAllAsync())
            {
                if (frame.Picture is { } picture)
                {
                    last?.Dispose();
                    last = picture;
                }
                Compose(canvas, last, frame.Pointer);
                writer.Write(canvas, frame.Time, FrameLength);
            }
        }
        catch (Exception ex)
        {
            _encoderFailed = true;
            _frames.Writer.TryComplete();
            if (!_ready.Task.IsCompleted)
            {
                TryDelete(Path); // It never started, so there's only an empty file.
            }
            _ready.TrySetException(ex);
            throw;
        }
        finally
        {
            last?.Dispose();
            while (_frames.Reader.TryRead(out var left))
            {
                left.Picture?.Dispose();
            }
        }
        var bytes = File.Exists(Path) ? new FileInfo(Path).Length : 0;
        return new RecordingResult(Path, _length ?? _clock.Elapsed, bytes, _stopReason);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An empty file left behind is harmless.
        }
    }

    /// <summary>Draws the desktop (fitted to the frame) and the agent's pointer with any click mark.</summary>
    private static void Compose(Bitmap canvas, Bitmap? desktop, PointerSnapshot pointer)
    {
        using var g = Graphics.FromImage(canvas);
        g.Clear(Color.Black);
        if (desktop is null)
        {
            return;
        }
        var area = RecordingMath.Fit(desktop.Size, canvas.Size);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.DrawImage(desktop, area);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PointF ToFrame(Point p) => new(area.X + p.X * (float)area.Width / desktop.Width, area.Y + p.Y * (float)area.Height / desktop.Height);
        if (pointer.ClickAt is { } click && RecordingMath.Ripple(pointer.SinceClick) is { } ripple)
        {
            var c = ToFrame(click);
            using var pen = new Pen(Color.FromArgb((int)(220 * ripple.Opacity), 255, 196, 0), 3f);
            g.DrawEllipse(pen, c.X - ripple.Radius, c.Y - ripple.Radius, ripple.Radius * 2, ripple.Radius * 2);
        }
        if (pointer.Position is { } position)
        {
            DrawArrow(g, ToFrame(position));
        }
    }

    // A standard arrow pointer, tip at (0, 0), about 20 pixels tall.
    private static readonly PointF[] Arrow =
    {
        new(0, 0), new(0, 17), new(4.5f, 13), new(7.5f, 19.5f), new(10, 18.5f), new(7, 12), new(12.5f, 12),
    };

    private static void DrawArrow(Graphics g, PointF tip)
    {
        var shape = Arrow.Select(p => new PointF(tip.X + p.X, tip.Y + p.Y)).ToArray();
        g.FillPolygon(Brushes.White, shape);
        using var outline = new Pen(Color.Black, 1.4f) { LineJoin = LineJoin.Round };
        g.DrawPolygon(outline, shape);
    }

    private readonly record struct Frame(Bitmap? Picture, PointerSnapshot Pointer, TimeSpan Time);
}
