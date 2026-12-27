using RdpHub.Core.Library;
using RdpHub.Core.Models;

namespace RdpHub.Core.Tests.Library;

public sealed class SavedPasswordsTests
{
    private static Connection Pc(string host, int port = 3389, ConnectionProtocol protocol = ConnectionProtocol.Rdp) =>
        new() { Host = host, Port = port, Protocol = protocol };

    [Fact]
    public void Orphaned_ReturnsTheDeletedPcsPassword()
    {
        Assert.Equal(new[] { "web01" }, SavedPasswords.Orphaned(new[] { Pc("WEB01") }, HubData.Empty.WithConnection(Pc("sql01"))));
    }

    [Fact]
    public void Orphaned_KeepsAPasswordAnotherPcStillUses()
    {
        var remaining = HubData.Empty.WithConnection(Pc("web01", 3390));

        Assert.Empty(SavedPasswords.Orphaned(new[] { Pc(" WEB01 ") }, remaining));
    }

    [Fact]
    public void Orphaned_TreatsWindowsAndVncPasswordsForOneHostSeparately()
    {
        var remaining = HubData.Empty.WithConnection(Pc("mac01"));

        Assert.Equal(new[] { "vnc:mac01" }, SavedPasswords.Orphaned(new[] { Pc("mac01", 5900, ConnectionProtocol.Vnc) }, remaining));
    }

    [Fact]
    public void Orphaned_ListsASharedPasswordOnce_WhenAllItsPcsAreDeleted()
    {
        Assert.Single(SavedPasswords.Orphaned(new[] { Pc("web01"), Pc("web01", 3390) }, HubData.Empty));
    }
}
