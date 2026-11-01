namespace RdpHub.Platform;

/// <summary>
/// Where recordings are saved: Videos\RDP Hub when RDP Hub may write there, otherwise a folder under Local AppData.
/// Windows' Controlled folder access (ransomware protection) blocks unknown apps from Videos, and reports it only as
/// "Could not find file", so each folder is tested by actually writing to it.
/// </summary>
public static class RecordingFolders
{
    public static string Preferred
    {
        get
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (string.IsNullOrEmpty(videos))
            {
                videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
            }
            return Path.Combine(videos, "RDP Hub");
        }
    }

    public static string Fallback =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RdpHub", "Recordings");

    /// <summary>The first folder RDP Hub can create and write a file in.</summary>
    /// <exception cref="InvalidOperationException">Neither folder can be written to; the message says why in plain words.</exception>
    public static string PickWritable()
    {
        var problems = new List<string>();
        foreach (var folder in new[] { Preferred, Fallback })
        {
            if (TryWrite(folder, out var problem))
            {
                return folder;
            }
            problems.Add($"{folder}: {problem}");
        }
        throw new InvalidOperationException(
            "RDP Hub couldn't write a recording anywhere. If Windows Security's Controlled folder access (ransomware protection) is on, " +
            "allow RdpHub.exe through it. Details: " + string.Join("; ", problems));
    }

    private static bool TryWrite(string folder, out string problem)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".rdphub-write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
            problem = "";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Controlled folder access surfaces as FileNotFoundException (an IOException) or access denied.
            problem = ex is FileNotFoundException or UnauthorizedAccessException
                ? "Windows blocked writing there (Controlled folder access can do this)"
                : ex.Message;
            return false;
        }
    }
}
