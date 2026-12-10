using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Core.Storage;

namespace RdpHub.Core.Tests.Vnc;

public sealed class VncConnectionModelTests
{
    [Fact]
    public void Address_HidesEachProtocolsDefaultPort()
    {
        var mac = new Connection { Host = "mac-mini", Port = 5900, Protocol = ConnectionProtocol.Vnc };

        Assert.Equal("mac-mini", mac.Address);
        Assert.Equal("mac-mini:3389", (mac with { Port = 3389 }).Address);
        Assert.Equal("mac-mini:5900", (mac with { Protocol = ConnectionProtocol.Rdp }).Address);
        Assert.True(mac.IsVnc);
    }

    [Fact]
    public void SplitHostPort_UsesGivenDefaultPort()
    {
        Assert.Equal(("mac-mini", 5900), HostParsing.SplitHostPort("mac-mini", Connection.DefaultVncPort));
        Assert.Equal(("mac-mini", 5901), HostParsing.SplitHostPort("mac-mini:5901", Connection.DefaultVncPort));
        Assert.Equal(("srv", 3389), HostParsing.SplitHostPort("srv"));
    }

    [Fact]
    public void OlderLibraryWithoutProtocol_ReadsAsRdp()
    {
        var data = LibraryBackup.Read("""{"groups":[],"connections":[{"id":"6f9619ff-8b86-d011-b42d-00c04fc964ff","host":"srv","port":3389}]}""");

        Assert.Equal(ConnectionProtocol.Rdp, Assert.Single(data.Connections).Protocol);
    }

    [Fact]
    public void Backup_KeepsVncProtocol_AndTreatsUnknownAsRdp()
    {
        var mac = new Connection { Host = "mac-mini", Port = 5900, Protocol = ConnectionProtocol.Vnc };
        var odd = new Connection { Host = "odd", Protocol = (ConnectionProtocol)7 };
        var text = LibraryBackup.Create(new HubData(Array.Empty<Group>(), new[] { mac, odd }), DateTimeOffset.UtcNow);

        var restored = LibraryBackup.Read(text).Connections;

        Assert.Equal(ConnectionProtocol.Vnc, restored.Single(c => c.Host == "mac-mini").Protocol);
        Assert.Equal(ConnectionProtocol.Rdp, restored.Single(c => c.Host == "odd").Protocol);
    }
}

public sealed class MacKeyChordTests
{
    [Theory]
    [InlineData("cmd+c")]
    [InlineData("command+c")]
    [InlineData("win+c")]
    public void Parse_CommandIsTheWindowsKey(string text)
    {
        Assert.Equal(new[] { 0x5B, 'C' }, Core.Input.KeyChord.Parse(text).VirtualKeys);
    }

    [Fact]
    public void Parse_OptionIsAlt()
    {
        Assert.Equal(new[] { 0x12, 0x09 }, Core.Input.KeyChord.Parse("option+tab").VirtualKeys);
    }
}
