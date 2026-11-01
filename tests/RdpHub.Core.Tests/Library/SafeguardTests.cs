using System.Net;
using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Core.Storage;
using RdpHub.Core.Tests.Import;

namespace RdpHub.Core.Tests.Library;

public sealed class SafeguardTests
{
    private static readonly Connection Named = new() { Host = "web01.corp.contoso.com" };

    private static readonly Dictionary<IPAddress, IReadOnlySet<Guid>> Resolved = new()
    {
        [IPAddress.Parse("192.168.0.20")] = new HashSet<Guid> { Named.Id },
    };

    public static TheoryData<Connection> TouchedCopies => new()
    {
        new Connection { Host = "192.168.0.20", Source = ConnectionSource.Discovered, DisplayName = "Renamed" },
        new Connection { Host = "192.168.0.20", Source = ConnectionSource.Discovered, IsFavorite = true },
        new Connection { Host = "192.168.0.20", Source = ConnectionSource.Discovered, LastConnectedAt = DateTimeOffset.UnixEpoch },
        new Connection { Host = "192.168.0.20", Source = ConnectionSource.Discovered, UserName = @"AD\me" },
        new Connection { Host = "192.168.0.20", Source = ConnectionSource.Discovered, CredentialProfileId = Guid.NewGuid() },
        new Connection { Host = "192.168.0.20", Source = ConnectionSource.Discovered, GroupId = Guid.NewGuid() },
    };

    [Theory]
    [MemberData(nameof(TouchedCopies))]
    public void RemoveDiscoveredDuplicates_KeepsEntriesTheUserChanged(Connection touched)
    {
        var discoveredGroup = Guid.NewGuid();
        var data = new HubData(Array.Empty<Group>(), new[] { Named, touched });

        var (result, removed) = LibraryMerger.RemoveDiscoveredDuplicates(data, Resolved, discoveredGroup);

        Assert.Empty(removed);
        Assert.Equal(2, result.Connections.Count);
    }

    [Fact]
    public void RemoveDiscoveredDuplicates_RemovesUntouchedCopyInDiscoveredGroup()
    {
        var discoveredGroup = Guid.NewGuid();
        var copy = new Connection { Host = "192.168.0.20", Source = ConnectionSource.Discovered, GroupId = discoveredGroup };

        var (_, removed) = LibraryMerger.RemoveDiscoveredDuplicates(new HubData(Array.Empty<Group>(), new[] { Named, copy }), Resolved, discoveredGroup);

        Assert.Equal(copy.Id, Assert.Single(removed).Id);
    }

    [Fact]
    public void Save_KeepsPreviousVersionAsBackup()
    {
        using var dir = new TempDirectory();
        var store = new JsonFileStore<HubData>(Path.Combine(dir.Path, "library.json"), () => HubData.Empty);

        store.Save(HubData.Empty.WithConnection(new Connection { Host = "first" }));
        Assert.False(File.Exists(store.BackupPath));
        store.Save(HubData.Empty.WithConnection(new Connection { Host = "second" }));

        Assert.Contains("second", File.ReadAllText(store.FilePath));
        Assert.Contains("first", File.ReadAllText(store.BackupPath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void Save_WorksRepeatedlyInEncryptedFolder()
    {
        // Regression: File.Replace fails with "access denied" in EFS-encrypted folders such as an encrypted %APPDATA%.
        using var dir = new TempDirectory();
        if (!OperatingSystem.IsWindows() || !TryEncrypt(dir.Path))
        {
            return; // EFS not available on this machine.
        }
        var store = new JsonFileStore<HubData>(Path.Combine(dir.Path, "library.json"), () => HubData.Empty);

        store.Save(HubData.Empty.WithConnection(new Connection { Host = "first" }));
        store.Save(HubData.Empty.WithConnection(new Connection { Host = "second" }));
        store.Save(HubData.Empty.WithConnection(new Connection { Host = "third" }));

        Assert.Contains("third", File.ReadAllText(store.FilePath));
        Assert.Contains("second", File.ReadAllText(store.BackupPath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool TryEncrypt(string directory)
    {
        try
        {
            File.Encrypt(directory);
            return (File.GetAttributes(directory) & FileAttributes.Encrypted) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    [Fact]
    public void Normalize_ReplacesNullListsFromHandEditedFile()
    {
        using var dir = new TempDirectory();
        var path = dir.Write("library.json", "{\"groups\": null, \"connections\": null}");

        var data = new JsonFileStore<HubData>(path, () => HubData.Empty).Load().Normalize();

        Assert.Empty(data.Groups);
        Assert.Empty(data.Connections);
    }
}
