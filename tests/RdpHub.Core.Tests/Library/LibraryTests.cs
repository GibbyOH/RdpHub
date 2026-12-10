using RdpHub.Core.Input;
using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.Core.Sessions;
using RdpHub.Core.Storage;
using RdpHub.Core.Tests.Import;

namespace RdpHub.Core.Tests.Library;

public sealed class LibraryQueryTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Group Prod = new(Guid.NewGuid(), "Production");
    private static readonly Group Lab = new(Guid.NewGuid(), "Lab");

    private static readonly HubData Data = new(
        new[] { Prod, Lab },
        new[]
        {
            new Connection { DisplayName = "Web01", Host = "web01.ad", GroupId = Prod.Id, AddedAt = Now.AddDays(-3), LastConnectedAt = Now.AddDays(-1) },
            new Connection { DisplayName = "alpha", Host = "zz.ad", GroupId = Lab.Id, IsFavorite = true, AddedAt = Now.AddDays(-1) },
            new Connection { DisplayName = "", Host = "db01.ad", AddedAt = Now.AddDays(-2), LastConnectedAt = Now.AddDays(-60) },
            new Connection { DisplayName = "Orphan", Host = "o.ad", GroupId = Guid.NewGuid(), AddedAt = Now },
        });

    private static string[] Titles(GroupFilter filter, string? search = null, SortField field = SortField.Name, SortDirection dir = SortDirection.Ascending) =>
        LibraryQuery.Apply(Data, filter, search, field, dir, Now).Select(c => c.Title).ToArray();

    [Fact]
    public void Group_ShowsOnlyThatGroupsMachines()
    {
        Assert.Equal(new[] { "Web01" }, Titles(GroupFilter.ForGroup(Prod.Id)));
    }

    [Fact]
    public void Ungrouped_IncludesMissingAndDanglingGroups()
    {
        Assert.Equal(new[] { "db01.ad", "Orphan" }, Titles(GroupFilter.Ungrouped));
    }

    [Fact]
    public void Favorites_And_Recent_Filter()
    {
        Assert.Equal(new[] { "alpha" }, Titles(GroupFilter.Favorites));
        Assert.Equal(new[] { "Web01" }, Titles(GroupFilter.Recent));
    }

    [Fact]
    public void Search_MatchesAllTermsAcrossNameHostAndGroup()
    {
        Assert.Equal(new[] { "Web01" }, Titles(GroupFilter.All, "web prod"));
        Assert.Equal(new[] { "alpha" }, Titles(GroupFilter.All, "LAB"));
        Assert.Empty(Titles(GroupFilter.All, "web lab"));
    }

    [Fact]
    public void Sort_ByName_IsCaseInsensitive_BothDirections()
    {
        Assert.Equal(new[] { "alpha", "db01.ad", "Orphan", "Web01" }, Titles(GroupFilter.All));
        Assert.Equal(new[] { "Web01", "Orphan", "db01.ad", "alpha" }, Titles(GroupFilter.All, dir: SortDirection.Descending));
    }

    [Fact]
    public void Sort_ByGroup_PutsUngroupedLast()
    {
        Assert.Equal(new[] { "alpha", "Web01", "db01.ad", "Orphan" }, Titles(GroupFilter.All, field: SortField.Group));
    }

    [Fact]
    public void Sort_ByLastConnected_NeverConnectedGoLast()
    {
        Assert.Equal(new[] { "Web01", "db01.ad", "alpha", "Orphan" }, Titles(GroupFilter.All, field: SortField.LastConnected, dir: SortDirection.Descending));
        Assert.Equal(new[] { "db01.ad", "Web01", "alpha", "Orphan" }, Titles(GroupFilter.All, field: SortField.LastConnected));
    }

    [Fact]
    public void Sort_ByHostAndDateAdded()
    {
        Assert.Equal(new[] { "db01.ad", "Orphan", "Web01", "alpha" }, Titles(GroupFilter.All, field: SortField.Host));
        Assert.Equal(new[] { "Orphan", "alpha", "db01.ad", "Web01" }, Titles(GroupFilter.All, field: SortField.DateAdded, dir: SortDirection.Descending));
    }

    [Fact]
    public void Count_And_GroupName()
    {
        Assert.Equal(4, LibraryQuery.Count(Data, GroupFilter.All, Now));
        Assert.Equal("Production", LibraryQuery.GroupName(Data, Data.Connections[0]));
        Assert.Equal("Ungrouped", LibraryQuery.GroupName(Data, Data.Connections[2]));
    }

    [Theory]
    [InlineData("All")]
    [InlineData("Favorites")]
    [InlineData("Recent")]
    [InlineData("Ungrouped")]
    public void GroupFilter_RoundTrips(string kind)
    {
        var filter = GroupFilter.Deserialize(kind);

        Assert.Equal(kind, filter.Serialize());
    }

    [Fact]
    public void GroupFilter_GroupRoundTrips_AndGarbageFallsBackToAll()
    {
        var filter = GroupFilter.ForGroup(Prod.Id);

        Assert.Equal(filter, GroupFilter.Deserialize(filter.Serialize()));
        Assert.Equal(GroupFilter.All, GroupFilter.Deserialize("group:nope"));
        Assert.Equal(GroupFilter.All, GroupFilter.Deserialize(null));
        Assert.Equal(GroupFilter.All, GroupFilter.Deserialize("Group"));
    }
}

public sealed class HubDataTests
{
    [Fact]
    public void WithoutGroup_MovesMembersToUngrouped()
    {
        var group = Group.Create("  G  ");
        var data = HubData.Empty.WithGroup(group).WithConnection(new Connection { Host = "a", GroupId = group.Id });

        var result = data.WithoutGroup(group.Id);

        Assert.Equal("G", group.Name);
        Assert.Empty(result.Groups);
        Assert.Null(Assert.Single(result.Connections).GroupId);
        Assert.Single(data.Groups);
    }

    [Fact]
    public void WithConnection_ReplacesById_AndWithoutRemoves()
    {
        var c = new Connection { Host = "a" };
        var data = HubData.Empty.WithConnection(c).WithConnection(c with { Host = "b" });

        Assert.Equal("b", Assert.Single(data.Connections).Host);
        Assert.Empty(data.WithoutConnection(c.Id).Connections);
    }

    [Fact]
    public void WithGroup_Renames()
    {
        var g = Group.Create("Old");

        var data = HubData.Empty.WithGroup(g).WithGroup(g with { Name = "New" });

        Assert.Equal("New", Assert.Single(data.Groups).Name);
        Assert.Equal(g.Id, data.FindGroupByName("new")!.Id);
        Assert.Null(data.FindGroup(null));
    }

    [Fact]
    public void Connection_TitleAndAddress()
    {
        var c = new Connection { Host = "srv", Port = 3390 };

        Assert.Equal("srv", c.Title);
        Assert.Equal("srv:3390", c.Address);
        Assert.Equal("srv", (c with { Port = 3389 }).Address);
    }
}

public sealed class JsonFileStoreTests
{
    [Fact]
    public void SaveThenLoad_RoundTripsLibraryAndSettings()
    {
        using var dir = new TempDirectory();
        var group = Group.Create("Servers");
        var data = HubData.Empty.WithGroup(group).WithConnection(new Connection
        {
            Host = "srv", DisplayName = "S", GroupId = group.Id, IsFavorite = true, LastConnectedAt = DateTimeOffset.UnixEpoch,
        });
        var store = new JsonFileStore<HubData>(Path.Combine(dir.Path, "sub", "library.json"), () => HubData.Empty);
        var settingsStore = new JsonFileStore<AppSettings>(Path.Combine(dir.Path, "settings.json"), () => new AppSettings());

        store.Save(data);
        settingsStore.Save(new AppSettings { SortField = SortField.Host, ExtraScanRanges = new[] { "10.0.0.0/24" } });
        var loaded = store.Load();
        var settings = settingsStore.Load();

        Assert.Equal(data.Groups, loaded.Groups);
        Assert.Equal(data.Connections, loaded.Connections);
        Assert.Equal(SortField.Host, settings.SortField);
        Assert.Equal(new[] { "10.0.0.0/24" }, settings.ExtraScanRanges);
        Assert.Contains("\"host\"", File.ReadAllText(store.FilePath));
        Assert.DoesNotContain("\"title\"", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void SmartCardRedirection_RoundTrips_AndTheOldSignInSettingIsIgnored()
    {
        using var dir = new TempDirectory();
        var store = new JsonFileStore<HubData>(Path.Combine(dir.Path, "library.json"), () => HubData.Empty);
        store.Save(HubData.Empty.WithConnection(new Connection { Host = "srv", RedirectSmartCards = true }));

        Assert.True(Assert.Single(store.Load().Connections).RedirectSmartCards);

        // Smart card used to be a per-PC "signIn" setting; it's now chosen in the sign-in prompt, and old files still load.
        var old = dir.Write("old.json", "{ \"groups\": [], \"connections\": [ { \"id\": \"5d1e7a3c-0000-4000-8000-000000000001\", " +
            "\"host\": \"srv\", \"signIn\": \"SmartCard\", \"redirectSmartCards\": true } ] }");
        var legacy = Assert.Single(new JsonFileStore<HubData>(old, () => HubData.Empty).Load().Connections);
        Assert.Equal("srv", legacy.Host);
        Assert.True(legacy.RedirectSmartCards);
    }

    [Fact]
    public void VncUncompressed_RoundTrips_AndOlderSavedPcsLoadWithItOff()
    {
        using var dir = new TempDirectory();
        var store = new JsonFileStore<HubData>(Path.Combine(dir.Path, "library.json"), () => HubData.Empty);
        store.Save(HubData.Empty.WithConnection(new Connection
        {
            Host = "192.168.79.1", Port = Connection.DefaultVncPort, Protocol = ConnectionProtocol.Vnc, VncUncompressed = true,
        }));

        Assert.True(Assert.Single(store.Load().Connections).VncUncompressed);

        var old = dir.Write("old.json", "{ \"groups\": [], \"connections\": [ { \"id\": \"5d1e7a3c-0000-4000-8000-000000000002\", " +
            "\"host\": \"mac\", \"port\": 5900, \"protocol\": \"Vnc\" } ] }");
        Assert.False(Assert.Single(new JsonFileStore<HubData>(old, () => HubData.Empty).Load().Connections).VncUncompressed);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefault()
    {
        var store = new JsonFileStore<AppSettings>(@"Z:\missing\settings.json", () => new AppSettings());

        Assert.False(store.Exists);
        Assert.Equal(new[] { "192.168.0.0/24" }, store.Load().ExtraScanRanges);
    }

    [Fact]
    public void Load_CorruptFile_ThrowsInvalidData_AndQuarantineMovesIt()
    {
        using var dir = new TempDirectory();
        var path = dir.Write("library.json", "{ not json");
        var store = new JsonFileStore<HubData>(path, () => HubData.Empty);

        Assert.Throws<InvalidDataException>(() => store.Load());
        var moved = store.Quarantine();

        Assert.False(File.Exists(path));
        Assert.True(File.Exists(moved));
    }
}

public sealed class HotkeyGestureTests
{
    [Theory]
    [InlineData("Ctrl+F1", HotkeyModifiers.Ctrl, "F1")]
    [InlineData("control + alt + Left", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, "Left")]
    [InlineData("F3", HotkeyModifiers.None, "F3")]
    [InlineData("Shift+Win+Tab", HotkeyModifiers.Shift | HotkeyModifiers.Win, "Tab")]
    public void Parse_Valid(string text, HotkeyModifiers modifiers, string key)
    {
        Assert.Equal(new HotkeyGesture(modifiers, key), HotkeyGesture.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("+")]
    [InlineData("Ctrl")]
    [InlineData("Hyper+F1")]
    public void TryParse_Invalid(string? text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _));
    }

    [Fact]
    public void Parse_Invalid_Throws_And_ToStringIsCanonical()
    {
        Assert.Throws<FormatException>(() => HotkeyGesture.Parse("Ctrl+"));
        Assert.Equal("Ctrl+Alt+F2", HotkeyGesture.Parse("alt+ctrl+F2").ToString());
    }
}

public sealed class SessionMathTests
{
    [Theory]
    [InlineData(3, 0, 1, 1)]
    [InlineData(3, 2, 1, 0)]
    [InlineData(3, 0, -1, 2)]
    [InlineData(3, -1, 1, 0)]
    [InlineData(3, -1, -1, 2)]
    [InlineData(1, 0, 1, 0)]
    [InlineData(0, 0, 1, -1)]
    public void Cycle_WrapsBothWays(int count, int current, int step, int expected)
    {
        Assert.Equal(expected, SessionMath.Cycle(count, current, step));
    }

    [Theory]
    [InlineData(1921, 1001, 1920, 1001)]
    [InlineData(50, 50, 200, 200)]
    [InlineData(10000, 9000, 8192, 8192)]
    public void DesktopSize_ClampsAndEvensWidth(int w, int h, int ew, int eh)
    {
        Assert.Equal((ew, eh), SessionMath.DesktopSize(w, h));
    }

    [Theory]
    [InlineData(96, 100u, 100u)]
    [InlineData(120, 125u, 140u)]
    [InlineData(144, 150u, 140u)]
    [InlineData(192, 200u, 180u)]
    public void Scale_MapsDpi(int dpi, uint desktop, uint device)
    {
        Assert.Equal(desktop, SessionMath.DesktopScale(dpi));
        Assert.Equal(device, SessionMath.DeviceScale(desktop));
    }

    [Fact]
    public void BuildRdpFile_IncludesAddressAndOptionalUser()
    {
        var text = SessionMath.BuildRdpFile(new Connection { Host = "srv", Port = 3390, UserName = "AD\\me" });

        Assert.Contains("full address:s:srv:3390\r\n", text);
        Assert.Contains("username:s:AD\\me", text);
        Assert.DoesNotContain("username", SessionMath.BuildRdpFile(new Connection { Host = "srv" }));
    }

    [Fact]
    public void BuildRdpFile_RefusesAddressesThatCouldAddSettings()
    {
        Assert.Throws<InvalidOperationException>(() => SessionMath.BuildRdpFile(new Connection { Host = "srv\r\nalternate shell:s:cmd.exe" }));
    }

    [Fact]
    public void BuildRdpFile_SmartCard_LetsTheCardChooseTheAccountAndRedirectsWhenAsked()
    {
        var card = SessionMath.BuildRdpFile(new Connection { Host = "srv", UserName = "AD\\me", RedirectSmartCards = true }, smartCard: true);
        var password = SessionMath.BuildRdpFile(new Connection { Host = "srv", UserName = "AD\\me" });

        Assert.Contains("redirectsmartcards:i:1\r\n", card);
        Assert.Contains("prompt for credentials:i:1\r\n", card);
        Assert.DoesNotContain("username", card); // The certificate on the card decides who signs in.
        Assert.DoesNotContain("redirectsmartcards", password); // Not chosen: mstsc keeps its own default.
        Assert.Contains("prompt for credentials:i:0\r\n", password);
        Assert.Contains("username:s:AD\\me\r\n", password);
    }

    [Fact]
    public void BuildRdpFile_SignInAtPc_TurnsOffNlaSoThePcShowsItsOwnSignInScreen()
    {
        var atPc = SessionMath.BuildRdpFile(new Connection { Host = "srv", UserName = "AD\\me", SignInAtPc = true });
        var password = SessionMath.BuildRdpFile(new Connection { Host = "srv" });

        Assert.Contains("enablecredsspsupport:i:0\r\n", atPc);
        Assert.Contains("prompt for credentials:i:0\r\n", atPc);
        Assert.Contains("username:s:AD\\me\r\n", atPc); // Prefills the PC's sign-in screen.
        Assert.DoesNotContain("enablecredsspsupport", password); // Not chosen: mstsc keeps NLA on.
    }
}
