using System.Net;
using System.Text;
using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;

namespace RdpHub.Core.Tests.Import;

public sealed class TempDirectory : IDisposable
{
    public TempDirectory() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rdphub-tests-" + Guid.NewGuid().ToString("N"));

    public string Write(string relative, string content, Encoding? encoding = null)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, encoding ?? new UTF8Encoding(false));
        return full;
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

public sealed class LegacyRemoteDesktopImporterTests
{
    private const string Ns = "xmlns=\"http://schemas.datacontract.org/2004/07/RdClient.Shared.Data\" xmlns:i=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:a=\"http://schemas.datacontract.org/2004/07/RdClient.Shared.Models\"";

    private static string GroupXml(string name) =>
        $"<SerializableModel i:type=\"a:GroupModel\" {Ns}><a:IsExpanded>true</a:IsExpanded><a:Name>{name}</a:Name></SerializableModel>";

    private static string DesktopXml(string friendly, string host, Guid? group) =>
        $"<SerializableModel i:type=\"a:DesktopModel\" {Ns}><a:CredentialsId>621e50c6-5972-4beb-9a06-17cce5299fcf</a:CredentialsId>" +
        $"<a:FriendlyName>{friendly}</a:FriendlyName>" +
        (group is null ? "" : $"<a:GroupId>{group}</a:GroupId>") +
        $"<a:HostName>{host}</a:HostName></SerializableModel>";

    [Fact]
    public void Import_ReadsGroupsAndConnectionsWithMembership()
    {
        using var dir = new TempDirectory();
        var groupId = Guid.NewGuid();
        var connId = Guid.NewGuid();
        dir.Write($"groups/{groupId}.model", GroupXml("Active Directory Services"));
        dir.Write($"LocalWorkspace/connections/{connId}.model", DesktopXml("2019 IIS", "web01.corp.contoso.com", groupId));
        dir.Write($"LocalWorkspace/connections/{Guid.NewGuid()}.model", DesktopXml("", "10.0.0.9:3390", null));

        var result = LegacyRemoteDesktopImporter.Import(dir.Path);

        var group = Assert.Single(result.Groups);
        Assert.Equal(new Group(groupId, "Active Directory Services"), group);
        Assert.Equal(2, result.Connections.Count);
        var iis = result.Connections.Single(c => c.Id == connId);
        Assert.Equal("2019 IIS", iis.DisplayName);
        Assert.Equal("web01.corp.contoso.com", iis.Host);
        Assert.Equal(groupId, iis.GroupId);
        Assert.Equal(ConnectionSource.LegacyRemoteDesktop, iis.Source);
        var other = result.Connections.Single(c => c.Id != connId);
        Assert.Equal(("10.0.0.9", 3390), (other.Host, other.Port));
        Assert.Null(other.GroupId);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Import_DropsReferencesToMissingGroups_AndWarnsOnBadXml()
    {
        using var dir = new TempDirectory();
        dir.Write($"LocalWorkspace/connections/{Guid.NewGuid()}.model", DesktopXml("A", "a.local", Guid.NewGuid()));
        dir.Write($"LocalWorkspace/connections/{Guid.NewGuid()}.model", "<not-closed");
        dir.Write("LocalWorkspace/connections/not-a-guid.model", DesktopXml("B", "b.local", null));
        dir.Write($"groups/{Guid.NewGuid()}.model", "<SerializableModel i:type=\"a:OtherModel\" " + Ns + "/>");

        var result = LegacyRemoteDesktopImporter.Import(dir.Path);

        Assert.Empty(result.Groups);
        Assert.Null(Assert.Single(result.Connections).GroupId);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void Import_MissingDirectory_IsEmpty()
    {
        Assert.Same(ImportResult.Empty, LegacyRemoteDesktopImporter.Import(@"Z:\does\not\exist"));
    }
}

public sealed class WindowsAppImporterTests
{
    private const string Rdp = "full address:s:hvhost-01.corp.contoso.com\r\nprompt for credentials:i:0\r\nusername:s:AD\\admin\r\n";

    [Fact]
    public void Import_ReadsSavedLocalPcs_SkipsCloudResources()
    {
        using var dir = new TempDirectory();
        var saved = Guid.NewGuid();
        var cloud = Guid.NewGuid();
        dir.Write($"LocalState/LocalResources/{saved}.model", "encrypted");
        dir.Write($"LocalCache/LaunchFiles/{saved}.rdp", Rdp, new UnicodeEncoding(false, false));
        dir.Write($"LocalCache/LaunchFiles/{saved}.json", "{\"WorkspaceDisplayName\":\"Hyper-V 01\"}");
        dir.Write($"LocalCache/LaunchFiles/{cloud}.rdp", "full address:s:cloudpc.example.com\r\n");

        var result = WindowsAppImporter.Import(dir.Path);

        var pc = Assert.Single(result.Connections);
        Assert.Equal(saved, pc.Id);
        Assert.Equal("Hyper-V 01", pc.DisplayName);
        Assert.Equal("hvhost-01.corp.contoso.com", pc.Host);
        Assert.Equal(@"AD\admin", pc.UserName);
        Assert.Equal(ConnectionSource.WindowsApp, pc.Source);
        Assert.NotNull(pc.LastConnectedAt);
    }

    [Fact]
    public void Import_WithoutLocalResources_KeepsAllAndDeduplicatesByHost()
    {
        using var dir = new TempDirectory();
        dir.Write($"LocalCache/LaunchFiles/{Guid.NewGuid()}.rdp", "\uFEFFfull address:s:srv:3390\r\n");
        dir.Write($"LocalCache/LaunchFiles/{Guid.NewGuid()}.rdp", "full address:s:SRV:3390\r\n", new UnicodeEncoding(false, true));
        dir.Write($"LocalCache/LaunchFiles/{Guid.NewGuid()}.rdp", "screen mode id:i:2\r\n");
        dir.Write($"LocalCache/LaunchFiles/{Guid.NewGuid()}.rdp", "full address:s:other\r\nserver port:i:4000\r\n");
        dir.Write("LocalCache/LaunchFiles/readme.rdp", "full address:s:ignored\r\n");

        var result = WindowsAppImporter.Import(dir.Path);

        Assert.Equal(2, result.Connections.Count);
        Assert.Contains(result.Connections, c => c.Port == 3390 && c.Host.Equals("srv", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Connections, c => c.Host == "other" && c.Port == 4000);
    }

    [Fact]
    public void Import_BadJson_IsReportedAsWarning()
    {
        using var dir = new TempDirectory();
        var id = Guid.NewGuid();
        dir.Write($"LocalCache/LaunchFiles/{id}.rdp", Rdp);
        dir.Write($"LocalCache/LaunchFiles/{id}.json", "{broken");

        var result = WindowsAppImporter.Import(dir.Path);

        Assert.Empty(result.Connections);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void ReadDisplayName_MissingProperty_IsNull()
    {
        Assert.Null(WindowsAppImporter.ReadDisplayName("{\"Other\":1}"));
    }

    [Fact]
    public void Import_MissingDirectory_IsEmpty()
    {
        Assert.Same(ImportResult.Empty, WindowsAppImporter.Import(@"Z:\nope"));
    }
}

public sealed class HostParsingTests
{
    [Theory]
    [InlineData("server", "server", 3389)]
    [InlineData(" server:3390 ", "server", 3390)]
    [InlineData("server:99999", "server:99999", 3389)]
    [InlineData("fe80::1", "fe80::1", 3389)]
    public void SplitHostPort_HandlesPortsAndIpv6(string input, string host, int port)
    {
        Assert.Equal((host, port), HostParsing.SplitHostPort(input));
    }

    [Theory]
    [InlineData("SRV01.ad.Example.com.", "srv01")]
    [InlineData("192.168.0.5", "192.168.0.5")]
    [InlineData("srv01", "srv01")]
    public void ShortName_ReturnsFirstLabel(string input, string expected)
    {
        Assert.Equal(expected, HostParsing.ShortName(input));
    }
}

public sealed class LibraryMergerTests
{
    [Theory]
    [InlineData("srv01", "SRV01.ad.example.com", true)]
    [InlineData("srv01.a.com", "srv01.b.com", false)]
    [InlineData("srv01.a.com.", "SRV01.A.COM", true)]
    [InlineData("192.168.0.5", "192.168.0.50", false)]
    public void SameHost_MatchesShortNamesButNotDifferentDomains(string a, string b, bool expected)
    {
        Assert.Equal(expected, LibraryMerger.SameHost(a, b));
    }

    [Fact]
    public void MergeImport_ReusesGroupsByName_AndEnrichesExistingWithoutOverwriting()
    {
        var existingGroup = new Group(Guid.NewGuid(), "Servers");
        var existing = new HubData(
            new[] { existingGroup },
            new[] { new Connection { Host = "web01.ad.example.com", DisplayName = "My Web", UserName = null } });
        var importedGroupId = Guid.NewGuid();
        var newGroupId = Guid.NewGuid();
        var incoming = new ImportResult(
            new[] { new Group(importedGroupId, "servers"), new Group(newGroupId, "Lab") },
            new[]
            {
                new Connection { Host = "WEB01", DisplayName = "Imported", UserName = "AD\\me", GroupId = importedGroupId, LastConnectedAt = DateTimeOffset.UnixEpoch },
                new Connection { Host = "lab01", GroupId = newGroupId },
            },
            Array.Empty<string>());

        var (data, summary) = LibraryMerger.MergeImport(existing, incoming);

        Assert.Equal(new MergeSummary(1, 1, 1), summary);
        Assert.Equal(2, data.Groups.Count);
        var web = data.Connections.Single(c => c.Host == "web01.ad.example.com");
        Assert.Equal("My Web", web.DisplayName);
        Assert.Equal("AD\\me", web.UserName);
        Assert.Equal(existingGroup.Id, web.GroupId);
        Assert.Equal(DateTimeOffset.UnixEpoch, web.LastConnectedAt);
        Assert.Equal(newGroupId, data.Connections.Single(c => c.Host == "lab01").GroupId);
    }

    [Fact]
    public void MergeImport_RunTwice_ChangesNothingSecondTime()
    {
        var incoming = new ImportResult(
            new[] { new Group(Guid.NewGuid(), "G") },
            new[] { new Connection { Host = "a" } },
            Array.Empty<string>());

        var (first, _) = LibraryMerger.MergeImport(HubData.Empty, incoming);
        var (second, summary) = LibraryMerger.MergeImport(first, incoming);

        Assert.False(summary.HasChanges);
        Assert.Equal(first.Connections.Count, second.Connections.Count);
    }

    [Fact]
    public void MergeDiscovered_AddsNewHostsToGroup_SkipsKnownByIpOrName()
    {
        var existing = HubData.Empty
            .WithConnection(new Connection { Host = "192.168.0.10" })
            .WithConnection(new Connection { Host = "dc01" });
        var hosts = new[]
        {
            new DiscoveredHost(IPAddress.Parse("192.168.0.10"), "fs01.ad.example.com", RdpSecurity.Nla, NameSource.ReverseDns, true),
            new DiscoveredHost(IPAddress.Parse("192.168.0.11"), "dc01.ad.example.com", RdpSecurity.Nla, NameSource.ReverseDns, true),
            new DiscoveredHost(IPAddress.Parse("192.168.0.12"), "hv02.ad.example.com", RdpSecurity.Nla, NameSource.ReverseDns, true),
            new DiscoveredHost(IPAddress.Parse("192.168.0.13"), null, RdpSecurity.Tls),
        };

        var (data, summary, added) = LibraryMerger.MergeDiscovered(existing, hosts, "Discovered");

        Assert.Equal(new MergeSummary(1, 2, 0), summary);
        var group = Assert.Single(data.Groups);
        Assert.Equal("Discovered", group.Name);
        Assert.Equal(new[] { "hv02.ad.example.com", "192.168.0.13" }, added.Select(c => c.Host));
        Assert.Equal("HV02", added[0].DisplayName);
        Assert.All(added, c => Assert.Equal(group.Id, c.GroupId));
        Assert.All(added, c => Assert.Equal(ConnectionSource.Discovered, c.Source));
    }

    [Fact]
    public void MergeDiscovered_NothingNew_DoesNotCreateGroup()
    {
        var existing = HubData.Empty.WithConnection(new Connection { Host = "10.0.0.1" });

        var (data, summary, _) = LibraryMerger.MergeDiscovered(
            existing, new[] { new DiscoveredHost(IPAddress.Parse("10.0.0.1"), null, RdpSecurity.Nla) }, "Discovered");

        Assert.False(summary.HasChanges);
        Assert.Empty(data.Groups);
    }
}
