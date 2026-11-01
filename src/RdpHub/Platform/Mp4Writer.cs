using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using RdpHub.Core.Recording;
using Vortice.MediaFoundation;

namespace RdpHub.Platform;

/// <summary>
/// Writes frames to an H.264 MP4 file with Windows' own Media Foundation encoder (hardware when there is one).
/// Create, write and dispose it on one background thread; disposing finishes the file.
/// </summary>
public sealed class Mp4Writer : IDisposable
{
    private const long TicksPerSecond = 10_000_000; // Media Foundation times are in 100-nanosecond units.
    private const uint ProgressiveVideo = 2;         // MFVideoInterlace_Progressive

    /// <summary>MF_MT_MAX_KEYFRAME_SPACING: the most frames allowed between key frames.</summary>
    private static readonly Guid MaxKeyframeSpacing = new("c16eb52b-73a1-476f-8d62-839d6a020652");

    private static readonly object StartupLock = new();
    private static bool _started;

    private readonly IMFSinkWriter _writer;
    private readonly int _stream;
    private readonly Size _size;
    private byte[] _pixels = Array.Empty<byte>();
    private bool _finished;
    private bool _wroteAny;
    private bool _faulted;

    public Mp4Writer(string path, Size size)
    {
        EnsureStarted();
        _size = size;
        using var attributes = MediaFactory.MFCreateAttributes(1);
        attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, true);
        _writer = MediaFactory.MFCreateSinkWriterFromURL(path, null!, attributes);
        try
        {
            using var output = MediaFactory.MFCreateMediaType();
            SetVideoType(output, VideoFormatGuids.H264, size);
            output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)RecordingMath.Bitrate(size));
            // A key frame every 2 seconds, so players and editors can jump around the video (otherwise there may be only one).
            output.Set(MaxKeyframeSpacing, (uint)(RecordingMath.FramesPerSecond * 2));
            _stream = _writer.AddStream(output);

            using var input = MediaFactory.MFCreateMediaType();
            SetVideoType(input, VideoFormatGuids.Rgb32, size);
            input.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(size.Width * 4)); // Top-down rows, as GDI+ bitmaps are.
            _writer.SetInputMediaType(_stream, input, null!);
            _writer.BeginWriting();
        }
        catch
        {
            _writer.Dispose(); // Releases the file; there is nothing to finish.
            throw;
        }
    }

    /// <summary>Adds one frame, shown from <paramref name="time"/> for <paramref name="duration"/>. It must be the writer's size and 32bppRgb.</summary>
    public void Write(Bitmap frame, TimeSpan time, TimeSpan duration)
    {
        if (frame.Size != _size || frame.PixelFormat != PixelFormat.Format32bppRgb)
        {
            throw new ArgumentException($"Frames must be {_size.Width}×{_size.Height}, 32bppRgb.", nameof(frame));
        }
        var length = _size.Width * 4 * _size.Height; // 32bpp rows are always 4-byte aligned, so there's no padding.
        if (_pixels.Length != length)
        {
            _pixels = new byte[length];
        }
        var data = frame.LockBits(new Rectangle(Point.Empty, _size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            Marshal.Copy(data.Scan0, _pixels, 0, length);
        }
        finally
        {
            frame.UnlockBits(data);
        }
        using var buffer = MediaFactory.MFCreateMemoryBuffer(length);
        buffer.Lock(out var target, out _, out _);
        try
        {
            Marshal.Copy(_pixels, 0, target, length);
        }
        finally
        {
            buffer.Unlock();
        }
        buffer.CurrentLength = length;

        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time.Ticks;          // TimeSpan ticks are also 100 ns.
        sample.SampleDuration = Math.Max(1, duration.Ticks);
        try
        {
            _writer.WriteSample(_stream, sample);
            _wroteAny = true;
        }
        catch
        {
            _faulted = true; // Finishing would only fail again and hide this error.
            throw;
        }
    }

    /// <summary>Finishes the file (writes its index). Without this the MP4 won't play.</summary>
    public void Dispose()
    {
        if (_finished)
        {
            return;
        }
        _finished = true;
        try
        {
            // With no frames (or after the encoder failed) there's nothing to finish, and Media Foundation would throw.
            if (_wroteAny && !_faulted)
            {
                _writer.Finalize();
            }
        }
        finally
        {
            _writer.Dispose();
        }
    }

    private static void SetVideoType(IMFMediaType type, Guid subtype, Size size)
    {
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, subtype);
        type.Set(MediaTypeAttributeKeys.InterlaceMode, ProgressiveVideo);
        type.Set(MediaTypeAttributeKeys.FrameSize, Pack((uint)size.Width, (uint)size.Height));
        type.Set(MediaTypeAttributeKeys.FrameRate, Pack(RecordingMath.FramesPerSecond, 1));
        type.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
    }

    private static ulong Pack(uint high, uint low) => (ulong)high << 32 | low;

    private static void EnsureStarted()
    {
        lock (StartupLock)
        {
            if (!_started)
            {
                MediaFactory.MFStartup(useLightVersion: true).CheckError();
                _started = true; // Left running for the process's life; Windows tidies up at exit.
            }
        }
    }
}
