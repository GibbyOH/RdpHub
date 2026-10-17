using RdpHub.Core.Models;
using RdpHub.Core.Storage;

namespace RdpHub.Core.Tests.Storage;

public sealed class LibraryBackupTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 16, 9, 30, 0, TimeSpan.Zero);

    private static HubData Sample()
    {
        var servers = new Group(Guid.Parse("0b6c0000-0000-4000-8000-000000000001"), "Servers");
        var hosts = new Group(Guid.Parse("0b6c0000-0000-4000-8000-000000000002"), "VM Host");
        return HubData.Empty.WithGroup(servers).WithGroup(hosts)
            .WithConnection(new Connection
            {
                Host = "web01.corp.contoso.com", DisplayName = "2019 IIS", UserName = @"CONTOSO\admin.user", GroupId = servers.Id,
                MacAddress = "00-15-5D-38-6A-07", HyperVHost = "hvhost-01", SignIn = SignInMethod.SmartCard, RedirectSmartCards = true,
            })
            .WithConnection(new Connection { Host = "hvhost-01", UserName = "administrator", GroupId = hosts.Id, Port = 3390 });
    }

    [Fact]
    public void Create_KeepsGroupsAndPcs_ButNeverUserNames()
    {
        var json = LibraryBackup.Create(Sample(), Now);

        Assert.DoesNotContain("admin.user", json);
        Assert.DoesNotContain("administrator", json);
        Assert.DoesNotContain("\"userName\": \"", json);
        Assert.Contains("\"format\": \"rdphub-backup\"", json);
        Assert.Contains("web01.corp.contoso.com", json);
        Assert.Contains("VM Host", json);
    }

    [Fact]
    public void Read_RoundTripsEverythingExceptUserNames()
    {
        var restored = LibraryBackup.Read(LibraryBackup.Create(Sample(), Now));

        Assert.Equal(Sample().Groups, restored.Groups);
        Assert.Equal(2, restored.Connections.Count);
        Assert.All(restored.Connections, c => Assert.Null(c.UserName));
        var iis = restored.Connections.Single(c => c.DisplayName == "2019 IIS");
        Assert.Equal("00-15-5D-38-6A-07", iis.MacAddress);
        Assert.Equal("hvhost-01", iis.HyperVHost);
        Assert.Equal(SignInMethod.SmartCard, iis.SignIn);
        Assert.True(iis.RedirectSmartCards);
        Assert.Equal(3390, restored.Connections.Single(c => c.Host == "hvhost-01").Port);
    }

    [Fact]
    public void Read_AlsoAcceptsAPlainLibraryFile_AndDropsItsUserNames()
    {
        const string library = """
            { "groups": [ { "id": "0b6c0000-0000-4000-8000-000000000001", "name": "Servers" } ],
              "connections": [ { "id": "5d1e0000-0000-4000-8000-000000000009", "host": "srv", "userName": "AD\\me",
                                 "groupId": "0b6c0000-0000-4000-8000-000000000001", "source": "Manual" } ] }
            """;

        var restored = LibraryBackup.Read(library);

        Assert.Equal("Servers", Assert.Single(restored.Groups).Name);
        Assert.Null(Assert.Single(restored.Connections).UserName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{ \"format\": \"rdphub-backup\", \"version\": 99, \"groups\": [], \"connections\": [] }")]
    [InlineData("{ \"something\": \"else\" }")]
    public void Read_RejectsFilesThatAreNotBackups(string text)
    {
        Assert.Throws<InvalidDataException>(() => LibraryBackup.Read(text));
    }

    [Fact]
    public void Read_DropsPcsPointingAtMissingGroups_IntoUngrouped()
    {
        var data = HubData.Empty.WithConnection(new Connection { Host = "srv", GroupId = Guid.NewGuid() });

        var restored = LibraryBackup.Read(LibraryBackup.Create(data, Now));

        Assert.Null(Assert.Single(restored.Connections).GroupId);
    }

    [Fact]
    public void Merge_AddsMissingGroupsAndPcs_AndKeepsWhatIsAlreadyThere()
    {
        var existingGroup = Group.Create("Servers");
        var existing = HubData.Empty.WithGroup(existingGroup)
            .WithConnection(new Connection { Host = "web01.corp.contoso.com", DisplayName = "My IIS", UserName = "keep.me", GroupId = existingGroup.Id });

        var (merged, summary) = LibraryBackup.Merge(existing, LibraryBackup.Read(LibraryBackup.Create(Sample(), Now)));

        Assert.Equal(new[] { "Servers", "VM Host" }, merged.Groups.Select(g => g.Name).OrderBy(n => n));
        Assert.Equal(1, summary.GroupsAdded);
        Assert.Equal(1, summary.ConnectionsAdded);
        var iis = merged.Connections.Single(c => c.Host == "web01.corp.contoso.com");
        Assert.Equal("My IIS", iis.DisplayName);
        Assert.Equal("keep.me", iis.UserName);
        Assert.Equal("VM Host", merged.FindGroup(merged.Connections.Single(c => c.Host == "hvhost-01").GroupId)!.Name);
    }

    [Fact]
    public void Read_DropsPcsWithUnsafeAddressesOrPorts_AndClearsBadMacAndHostValues()
    {
        const string text = """
            { "format": "rdphub-backup", "version": 1, "groups": [ null, { "id": "0b6c0000-0000-4000-8000-000000000001", "name": "G" } ],
              "connections": [
                null,
                { "id": "5d1e0000-0000-4000-8000-000000000001", "host": "good.corp.contoso.com", "port": 3389, "macAddress": "not a mac", "hyperVHost": "bad host; calc" },
                { "id": "5d1e0000-0000-4000-8000-000000000002", "host": "srv\r\nalternate shell:s:cmd.exe", "port": 3389 },
                { "id": "5d1e0000-0000-4000-8000-000000000003", "host": "evil'; Restart-Computer", "port": 3389 },
                { "id": "5d1e0000-0000-4000-8000-000000000004", "host": "srv2", "port": 70000 },
                { "id": "5d1e0000-0000-4000-8000-000000000001", "host": "duplicate-id", "port": 3389 },
                { "id": "5d1e0000-0000-4000-8000-000000000005", "host": "192.168.0.16", "port": 3390, "macAddress": "00:15:5d:01:02:03", "hyperVHost": "hvhost-01" }
              ] }
            """;

        var restored = LibraryBackup.Read(text, out var skipped);

        Assert.Equal(4, skipped);
        Assert.Equal(new[] { "good.corp.contoso.com", "192.168.0.16" }, restored.Connections.Select(c => c.Host));
        var good = restored.Connections[0];
        Assert.Null(good.MacAddress);
        Assert.Null(good.HyperVHost);
        var ip = restored.Connections[1];
        Assert.Equal("00-15-5D-01-02-03", ip.MacAddress);
        Assert.Equal("hvhost-01", ip.HyperVHost);
        Assert.Equal("G", Assert.Single(restored.Groups).Name);
    }

    [Fact]
    public void Read_RefusesHugeFiles()
    {
        Assert.Throws<InvalidDataException>(() => LibraryBackup.Read(new string(' ', LibraryBackup.MaxFileChars + 1)));
    }

    [Fact]
    public void FileName_IsDatedAndSafe()
    {
        Assert.Equal("RdpHub-backup-2026-10-16.json", LibraryBackup.SuggestedFileName(Now));
        Assert.Equal("RdpHub-backup-2026-10-16.rdpbackup", LibraryBackup.SuggestedFileName(Now, encrypted: true));
    }
}
