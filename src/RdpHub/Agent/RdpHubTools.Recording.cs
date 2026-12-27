using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using RdpHub.Core.Agent;
using RdpHub.Core.Recording;

namespace RdpHub.Agent;

/// <summary>
/// Tools for recording an open session to an MP4 in the user's Videos folder, for demos. RDP Hub picks the file name
/// and folder (an agent never chooses where files are written) and draws the agent's pointer into the video.
/// </summary>
public sealed partial class RdpHubTools
{
    private static readonly string RecordNote =
        $"Everything shown in this session is saved to a video in {RecordingFolderLabel} (or {FallbackFolderLabel} if Windows blocks Videos) " +
        "until the agent stops it, the session closes, " +
        $"or {RecordingMath.MaxLength.TotalMinutes:0} minutes pass (Session → Stop recording ends it any time). " +
        "It keeps recording while you use other tabs. If your Videos folder syncs to OneDrive, the video will be uploaded there too.";

    private static string RecordingFolderLabel => @"Videos\RDP Hub";

    private static string FallbackFolderLabel => @"Local AppData\RdpHub\Recordings";

    [McpServerTool(Name = "start_recording", OpenWorld = true),
     Description("Starts recording an open, signed-in session to an MP4 video. It works in the background: the user's own tab stays in front. " +
                 "The agent's pointer and clicks are drawn in, and moves glide while recording. RDP Hub picks the file; " +
                 "call stop_recording when done (it also stops when the session closes or after 30 minutes).")]
    public async Task<string> StartRecording([Description("PC name or address of an open session (see list_open_sessions).")] string pc)
    {
        var target = Find(pc);
        await Authorize(AgentCapability.RecordSessions, $"Record the session to {AgentText.Label(target)} to a video file", RecordNote, target);
        var path = await host.DriveSessionAsync(target, Client, SessionUse.Record, d => d.StartRecordingAsync(Platform.RecordingFolders.PickWritable()), Aborted);
        return Serialize(new
        {
            recording = true,
            pc = target.Title,
            file = path,
            framesPerSecond = RecordingMath.FramesPerSecond,
            maxMinutes = RecordingMath.MaxLength.TotalMinutes,
        });
    }

    [McpServerTool(Name = "stop_recording", OpenWorld = true),
     Description("Stops recording a session and waits until the MP4 is finished. Returns the file's path, length and size.")]
    public async Task<string> StopRecording([Description("PC name or address of the session being recorded.")] string pc)
    {
        var target = Find(pc);
        // Stopping only ever reduces what's captured, so it needs no approval; it's still logged.
        host.Log(Client, "stop recording", AgentText.Label(target));
        var result = await host.DriveSessionAsync(target, Client, SessionUse.StopRecording, d => d.IsRecording
            ? d.StopRecordingAsync("the agent stopped it")
            : throw new McpException($"The session to {target.Title} isn't being recorded. Recordings also stop when their session closes; " +
                                     $"they're saved in {RecordingFolderLabel} (or {FallbackFolderLabel})."), Aborted);
        return Serialize(new
        {
            file = result.Path,
            seconds = Math.Round(result.Length.TotalSeconds, 1),
            megabytes = Math.Round(result.Bytes / 1_048_576.0, 1),
        });
    }
}
