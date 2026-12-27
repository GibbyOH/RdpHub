using RdpHub.Core.Input;
using RdpHub.Core.Recording;
using RdpHub.Platform;

namespace RdpHub.Agent;

/// <summary>A picture of a session's desktop, scaled for the agent (see <see cref="Core.Agent.AgentScreen"/>).</summary>
public sealed record SessionScreenshot(byte[] Png, Size Image, Size Desktop);

/// <summary>
/// What an agent can do inside an open, signed-in session tab. Points are on the remote desktop. Called on the main
/// window's thread, one action at a time, with the session drawn: in front, or in its own window off screen.
/// </summary>
public interface ISessionDriver
{
    /// <summary>The remote desktop's size in pixels.</summary>
    Size DesktopSize { get; }

    /// <summary>The desktop size when <paramref name="agent"/> last took a screenshot of this signed-in session, if it has.</summary>
    Size? PicturedSize(string agent);

    SessionScreenshot Screenshot(string agent);

    Task MoveMouseAsync(Point to, CancellationToken cancellationToken);

    Task ClickAsync(Point at, MouseButton button, int clicks, CancellationToken cancellationToken);

    Task DragAsync(Point from, Point to, CancellationToken cancellationToken);

    Task ScrollAsync(Point at, int notches, CancellationToken cancellationToken);

    /// <summary>Types text; throws before typing anything if some characters have no key on this keyboard layout.</summary>
    Task TypeAsync(string text, CancellationToken cancellationToken);

    Task PressAsync(KeyChord chord, CancellationToken cancellationToken);

    bool IsRecording { get; }

    /// <summary>Starts recording the session to a new MP4 in <paramref name="folder"/> and returns its path once the encoder runs.</summary>
    Task<string> StartRecordingAsync(string folder);

    /// <summary>Stops the recording and waits until its file is finished.</summary>
    Task<RecordingResult> StopRecordingAsync(string reason);
}
