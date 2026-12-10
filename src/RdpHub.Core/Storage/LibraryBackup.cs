using System.Text.Json;
using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Core.Remote;

namespace RdpHub.Core.Storage;

/// <summary>
/// Backup files of the library: groups and the PCs in them (names, addresses, ports, MAC addresses, Hyper-V hosts,
/// smart card redirection), but never user names. Passwords are never in the library at all; they stay in Windows
/// Credential Manager. Restoring also accepts a plain library.json (from RDP Hub on another PC or the iPad).
/// </summary>
public static class LibraryBackup
{
    public const string FormatName = "rdphub-backup";
    public const int CurrentVersion = 1;

    private sealed record BackupFile(
        string Format,
        int Version,
        DateTimeOffset CreatedAt,
        IReadOnlyList<Group> Groups,
        IReadOnlyList<Connection> Connections);

    /// <summary>File extension of password-protected backups.</summary>
    public const string EncryptedExtension = ".rdpbackup";

    public static string SuggestedFileName(DateTimeOffset now, bool encrypted = false) =>
        $"RdpHub-backup-{now.LocalDateTime:yyyy-MM-dd}{(encrypted ? EncryptedExtension : ".json")}";

    /// <summary>The backup file's text for <paramref name="data"/>, with every user name removed.</summary>
    public static string Create(HubData data, DateTimeOffset now)
    {
        var clean = StripAccounts(data.Normalize());
        return JsonSerializer.Serialize(new BackupFile(FormatName, CurrentVersion, now, clean.Groups, clean.Connections), JsonDefaults.Options);
    }

    /// <summary>A password-protected backup file (see <see cref="BackupEncryption"/>), with every user name removed.</summary>
    public static string CreateEncrypted(HubData data, DateTimeOffset now, string password, int iterations = BackupEncryption.DefaultIterations) =>
        BackupEncryption.Encrypt(Create(data, now), password, iterations);

    /// <summary>Larger than any real library by far; bigger files are refused rather than parsed.</summary>
    public const int MaxFileChars = 20 * 1024 * 1024;

    /// <summary>Reads a backup (or a plain library.json) into a library with no user names.</summary>
    /// <exception cref="InvalidDataException">The text isn't an RDP Hub backup or library.</exception>
    public static HubData Read(string text) => Read(text, out _);

    /// <summary>
    /// Reads a backup (or a plain library.json) into a library with no user names. A backup file is untrusted input:
    /// PCs whose address or port couldn't have been entered in the Add PC dialog (and so could reach a command line,
    /// the .rdp file or a remote-administration call) are left out and counted in <paramref name="skipped"/>;
    /// invalid MAC addresses and Hyper-V host names are cleared.
    /// </summary>
    /// <exception cref="InvalidDataException">The text isn't an RDP Hub backup or library.</exception>
    public static HubData Read(string text, out int skipped)
    {
        if (text.Length > MaxFileChars)
        {
            throw new InvalidDataException("This file is far too large to be an RDP Hub backup.");
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("This file isn't an RDP Hub backup (it isn't valid JSON).", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("This file isn't an RDP Hub backup.");
            }
            if (TryGet(root, "format", out var format))
            {
                if (format.ValueKind != JsonValueKind.String || format.GetString() != FormatName)
                {
                    throw new InvalidDataException("This file isn't an RDP Hub backup.");
                }
                if (TryGet(root, "version", out var version) && version.TryGetInt32(out var v) && v > CurrentVersion)
                {
                    throw new InvalidDataException("This backup was made by a newer version of RDP Hub. Update RDP Hub, then restore it.");
                }
            }
            else if (!TryGet(root, "connections", out _) && !TryGet(root, "groups", out _))
            {
                throw new InvalidDataException("This file isn't an RDP Hub backup or library (it has no groups or PCs).");
            }

            HubData? data;
            try
            {
                data = root.Deserialize<HubData>(JsonDefaults.Options);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                throw new InvalidDataException($"This backup is damaged: {ex.Message}", ex);
            }
            // Lists in the file may be missing or hold nulls; drop those before anything looks inside an entry.
            var withoutNulls = new HubData(
                (data?.Groups ?? Array.Empty<Group>()).Where(g => g is not null).ToArray(),
                (data?.Connections ?? Array.Empty<Connection>()).Where(c => c is not null).ToArray());
            return Tidy(StripAccounts(withoutNulls), out skipped);
        }
    }

    /// <summary>Adds groups (matched by name) and PCs (matched by address) that aren't already saved; never changes existing ones.</summary>
    public static (HubData Data, MergeSummary Summary) Merge(HubData existing, HubData backup) =>
        LibraryMerger.MergeImport(existing, new ImportResult(backup.Groups, backup.Connections, Array.Empty<string>()));

    /// <summary>Removes account details: user names, credential profiles, and which PCs use them.</summary>
    public static HubData StripAccounts(HubData data) => data with
    {
        Connections = data.Connections.Select(c => c with { UserName = null, CredentialProfileId = null }).ToArray(),
        CredentialProfiles = Array.Empty<CredentialProfile>(),
    };

    /// <summary>
    /// Keeps only PCs with a safe address (<see cref="RemoteTarget.IsSafeHost"/>), a real port and a unique id;
    /// clears invalid MAC addresses and Hyper-V hosts; treats an unknown protocol as RDP; moves PCs whose group isn't in the file to Ungrouped; drops
    /// nameless and duplicate groups.
    /// </summary>
    private static HubData Tidy(HubData data, out int skipped)
    {
        var groups = data.Groups.Where(g => !string.IsNullOrWhiteSpace(g.Name)).GroupBy(g => g.Id).Select(g => g.First()).ToArray();
        var groupIds = groups.Select(g => g.Id).ToHashSet();
        var seen = new HashSet<Guid>();
        var connections = new List<Connection>();
        foreach (var c in data.Connections)
        {
            var host = c.Host?.Trim() ?? "";
            if (!RemoteTarget.IsSafeHost(host) || c.Port is < 1 or > 65535 || !seen.Add(c.Id))
            {
                continue;
            }
            connections.Add(c with
            {
                Host = host,
                GroupId = c.GroupId is { } id && groupIds.Contains(id) ? id : null,
                MacAddress = MacAddress.Normalize(c.MacAddress),
                HyperVHost = c.HyperVHost is { } hv && RemoteTarget.IsSafeHost(hv.Trim()) ? hv.Trim() : null,
                Protocol = Enum.IsDefined(c.Protocol) ? c.Protocol : ConnectionProtocol.Rdp,
            });
        }
        skipped = data.Connections.Count - connections.Count;
        return new HubData(groups, connections);
    }

    private static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
