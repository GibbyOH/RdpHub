namespace RdpHub.Core.Recording;

/// <summary>A finished session recording.</summary>
/// <param name="StopReason">Why it stopped, in words for the user: "the agent stopped it", "the session ended"…</param>
public sealed record RecordingResult(string Path, TimeSpan Length, long Bytes, string StopReason);
