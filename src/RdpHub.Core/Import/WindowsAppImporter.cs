using System.Text;
using System.Text.Json;
using RdpHub.Core.Models;

namespace RdpHub.Core.Import;

/// <summary>
/// Reads saved PCs from Windows App. Its own PC records (LocalState\LocalResources\*.model) are
/// DPAPI-encrypted, so instead this reads the plain .rdp + .json pair Windows App writes to
/// LocalCache\LaunchFiles each time a PC is opened. Only launch files whose id matches a saved
/// local PC are imported, which leaves out Cloud PCs and Azure Virtual Desktop resources.
/// </summary>
public static class WindowsAppImporter
{
    public static ImportResult Import(string packageDirectory)
    {
        var launchDirectory = Path.Combine(packageDirectory, "LocalCache", "LaunchFiles");
        if (!Directory.Exists(launchDirectory))
        {
            return ImportResult.Empty;
        }

        var savedPcIds = SavedLocalPcIds(Path.Combine(packageDirectory, "LocalState", "LocalResources"));
        var warnings = new List<string>();
        var connections = new List<Connection>();

        foreach (var rdpFile in Directory.EnumerateFiles(launchDirectory, "*.rdp"))
        {
            var idText = Path.GetFileNameWithoutExtension(rdpFile);
            if (!Guid.TryParse(idText, out var id) || (savedPcIds is not null && !savedPcIds.Contains(id)))
            {
                continue;
            }

            try
            {
                var settings = ParseRdpFile(ReadText(rdpFile));
                var jsonFile = Path.ChangeExtension(rdpFile, ".json");
                var displayName = File.Exists(jsonFile) ? ReadDisplayName(ReadText(jsonFile)) : null;
                var connection = ToConnection(id, settings, displayName, File.GetLastWriteTimeUtc(rdpFile));
                if (connection is not null)
                {
                    connections.Add(connection);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                warnings.Add($"Skipped {Path.GetFileName(rdpFile)}: {ex.Message}");
            }
        }

        // One entry per PC: keep the most recently launched copy.
        var unique = connections
            .GroupBy(c => (HostParsing.Normalize(c.Host), c.Port))
            .Select(g => g.OrderByDescending(c => c.LastConnectedAt).First())
            .ToArray();
        return new ImportResult(Array.Empty<Group>(), unique, warnings);
    }

    /// <summary>Parses "key:type:value" lines of an .rdp file into a case-insensitive dictionary.</summary>
    public static IReadOnlyDictionary<string, string> ParseRdpFile(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split(':', 3);
            if (parts.Length == 3 && parts[0].Length > 0)
            {
                values[parts[0].Trim()] = parts[2].Trim();
            }
        }
        return values;
    }

    public static string? ReadDisplayName(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("WorkspaceDisplayName", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString()?.Trim()
            : null;
    }

    public static Connection? ToConnection(Guid id, IReadOnlyDictionary<string, string> rdp, string? displayName, DateTimeOffset launchedAt)
    {
        if (!rdp.TryGetValue("full address", out var address) || string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var (host, port) = HostParsing.SplitHostPort(address);
        if (rdp.TryGetValue("server port", out var portText) && int.TryParse(portText, out var explicitPort) && explicitPort > 0)
        {
            port = explicitPort;
        }

        rdp.TryGetValue("username", out var userName);
        return new Connection
        {
            Id = id,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? "" : displayName,
            Host = host,
            Port = port,
            UserName = string.IsNullOrWhiteSpace(userName) ? null : userName,
            Source = ConnectionSource.WindowsApp,
            AddedAt = launchedAt,
            LastConnectedAt = launchedAt,
        };
    }

    private static HashSet<Guid>? SavedLocalPcIds(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.model")
                .Select(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f), out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty)
                .ToHashSet()
            : null;

    /// <summary>Launch files are sometimes UTF-16 without a byte-order mark.</summary>
    private static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var looksUtf16 = bytes.Length >= 2 && bytes[1] == 0 && bytes[0] != 0;
        var hasBom = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE;
        if (hasBom)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        return looksUtf16 ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes).TrimStart('﻿');
    }
}
