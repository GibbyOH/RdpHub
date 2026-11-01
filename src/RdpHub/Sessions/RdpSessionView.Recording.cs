using System.Diagnostics;
using RdpHub.Core.Recording;
using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>Recording a session to video, with the agent's pointer drawn in (its posted moves never show the real cursor).</summary>
public sealed partial class RdpSessionView
{
    private static readonly TimeSpan RecordingStartTimeout = TimeSpan.FromSeconds(10);
    private readonly Stopwatch _sinceClick = new();
    private Point? _agentPointer;
    private Point? _agentClick;
    private SessionRecorder? _recorder;

    /// <summary>A recording started, or finished (with its result) or failed (with the error). Raised on the UI thread.</summary>
    public event EventHandler<RecordingChangedEventArgs>? RecordingChanged;

    public bool IsRecording => _recorder is not null;

    public string? RecordingPath => _recorder?.Path;

    /// <summary>
    /// Starts recording to a new file in <paramref name="folder"/> and returns its path once the encoder is running, so
    /// a recording that can't start (no H.264 encoder, a full disk) fails here rather than silently later.
    /// </summary>
    public async Task<string> StartRecordingAsync(string folder)
    {
        if (_recorder is { } running)
        {
            throw new InvalidOperationException($"The session to {Connection.Title} is already being recorded to {running.Path}.");
        }
        var desktop = DesktopSize; // Also checks the session is signed in and drawn.
        Directory.CreateDirectory(folder);
        var path = UniquePath(folder, RecordingMath.FileName(Connection.Title, DateTime.Now));
        var ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Recording must start on the UI thread.");
        var recorder = new SessionRecorder(path, RecordingMath.VideoSize(desktop.Width, desktop.Height), CaptureForRecording, Pointer);
        _recorder = recorder;
        // The file finishes in the background, possibly after this tab has closed; report back on the UI thread.
        _ = recorder.Completion.ContinueWith(done => ui.Post(_ =>
        {
            if (ReferenceEquals(_recorder, recorder))
            {
                _recorder = null;
            }
            RecordingChanged?.Invoke(this, done.IsCompletedSuccessfully
                ? new RecordingChangedEventArgs(path, done.Result, null)
                : new RecordingChangedEventArgs(path, null, done.Exception?.GetBaseException()));
        }, null), TaskScheduler.Default);
        try
        {
            await recorder.Ready.WaitAsync(RecordingStartTimeout);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            EndRecording("it couldn't start");
            throw new InvalidOperationException($"The recording couldn't start: {(ex is TimeoutException ? "the video encoder didn't start in time" : ex.Message)}", ex);
        }
        RecordingChanged?.Invoke(this, new RecordingChangedEventArgs(path, null, null));
        return path;
    }

    /// <summary>Stops the recording and waits for its file to be finished.</summary>
    public Task<RecordingResult> StopRecordingAsync(string reason)
    {
        var recorder = _recorder ?? throw new InvalidOperationException($"The session to {Connection.Title} isn't being recorded.");
        EndRecording(reason);
        return recorder.Completion;
    }

    /// <summary>
    /// Ends any recording without waiting (its file still finishes in the background). The session counts as not
    /// recording straight away, so a new recording can start while the old file is still being finished.
    /// </summary>
    private void EndRecording(string reason)
    {
        _recorder?.Stop(reason);
        _recorder = null;
    }

    /// <summary>Moves the agent's pointer; while recording it glides there, so the video shows the movement.</summary>
    private async Task MovePointerAsync(IntPtr window, Point to, CancellationToken cancellationToken)
    {
        if (IsRecording)
        {
            var desktop = RdpMouse.ClientSize(window);
            var from = _agentPointer ?? new Point(desktop.Width / 2, desktop.Height / 2); // First move: come in from the middle.
            var steps = Math.Max(1, (int)(RecordingMath.GlideLength / StepPause));
            for (var step = 1; step < steps && from != to; step++)
            {
                var point = RecordingMath.Glide(from, to, (double)step / steps);
                RdpMouse.Move(window, point);
                _agentPointer = point;
                await Task.Delay(StepPause, cancellationToken);
            }
        }
        RdpMouse.Move(window, to);
        _agentPointer = to;
        await Task.Delay(StepPause, cancellationToken);
    }

    /// <summary>Remembers a click for the recording's click mark.</summary>
    private void MarkClick(Point at)
    {
        _agentClick = at;
        _sinceClick.Restart();
    }

    private PointerSnapshot Pointer() => new(_agentPointer, _agentClick, _sinceClick.Elapsed);

    /// <summary>The desktop as it is now, or null when it can't be pictured (hidden tab, minimized, not signed in).</summary>
    private Bitmap? CaptureForRecording()
    {
        if (_disposed || !Visible || State != SessionState.Connected || FindForm()?.WindowState == FormWindowState.Minimized)
        {
            return null;
        }
        try
        {
            return WindowCapture.Capture(InputWindow());
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException
            or OutOfMemoryException) // GDI+ reports a bad crop as "out of memory".
        {
            return null;
        }
    }

    private static string UniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fileName)} ({n}){Path.GetExtension(fileName)}");
        }
        return path;
    }
}

/// <summary>A recording started (only <see cref="Path"/>), finished (<see cref="Result"/>) or failed (<see cref="Error"/>).</summary>
public sealed record RecordingChangedEventArgs(string Path, RecordingResult? Result, Exception? Error)
{
    public bool Started => Result is null && Error is null;
}
