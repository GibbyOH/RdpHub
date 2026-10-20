using RdpHub.Core.Agent;
using RdpHub.Core.Models;

namespace RdpHub.Core.Tests.Agent;

public sealed class PcLookupTests
{
    private static readonly Connection Web = new() { DisplayName = "Web 01", Host = "web01.corp.contoso.com" };
    private static readonly Connection WebIp = new() { DisplayName = "WEB01", Host = "10.0.0.21" };
    private static readonly Connection Sql = new() { DisplayName = "SQL01", Host = "sql01.corp.contoso.com" };
    private static readonly HubData Data = HubData.Empty.WithConnection(Web).WithConnection(WebIp).WithConnection(Sql);

    [Theory]
    [InlineData("sql01")]
    [InlineData("SQL01")]
    [InlineData("sql01.corp.contoso.com")]
    public void FindsByNameOrAddress(string reference)
    {
        Assert.Equal(Sql.Id, PcLookup.Find(Data, reference).Pc?.Id);
    }

    [Fact]
    public void FindsById()
    {
        Assert.Equal(Web.Id, PcLookup.Find(Data, Web.Id.ToString()).Pc?.Id);
    }

    [Fact]
    public void ExactAddressBeatsANameMatch()
    {
        Assert.Equal(WebIp.Id, PcLookup.Find(Data, "10.0.0.21").Pc?.Id);
    }

    [Fact]
    public void AmbiguousNames_ListTheCandidates()
    {
        var (pc, error) = PcLookup.Find(Data, "web01");

        Assert.Null(pc);
        Assert.Contains("more than one", error);
        Assert.Contains("web01.corp.contoso.com", error);
        Assert.Contains("10.0.0.21", error);
    }

    [Fact]
    public void UnknownNames_SayWhatToDo()
    {
        var (pc, error) = PcLookup.Find(Data, "mail01");

        Assert.Null(pc);
        Assert.Contains("list_pcs", error);
    }

    [Fact]
    public void FindAll_ReportsEveryProblemAtOnce()
    {
        var (pcs, errors) = PcLookup.FindAll(Data, new[] { "sql01", "mail01", "web01", "SQL01" });

        Assert.Equal(new[] { Sql.Id }, pcs.Select(p => p.Id)); // Duplicates collapse.
        Assert.Equal(2, errors.Count);
    }
}
