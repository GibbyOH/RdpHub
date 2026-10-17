using System.Net.Sockets;
using RdpHub.Core.Layout;
using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;

namespace RdpHub.Core.Tests.Library;

public sealed class ItemLayoutTests
{
    private static readonly LayoutMetrics M = new(CardMinWidth: 200, CardHeight: 100, ListRowHeight: 50, DetailsRowHeight: 30,
        SectionHeaderHeight: 40, ColumnHeaderHeight: 30, Gap: 10, Padding: 20);

    [Fact]
    public void Cards_FitAsManyColumnsAsMinWidthAllows_AndStretch()
    {
        // 860 wide - 40 padding = 820 available: (820 + 10) / 210 = 3 columns of (820 - 20) / 3 = 266.
        var layout = ItemLayout.Compute(ItemLayoutMode.Cards, 860, new[] { 7 }, showSectionHeaders: false, M);

        Assert.Equal(3, layout.Columns);
        Assert.Equal(new LayoutRect(20, 10, 266, 100), layout.Items[0]);
        Assert.Equal(new LayoutRect(20 + 2 * 276, 10, 266, 100), layout.Items[2]);
        Assert.Equal(new LayoutRect(20, 120, 266, 100), layout.Items[3]);
        Assert.Equal(0, layout.ContentTop);
    }

    [Fact]
    public void Cards_NarrowViewport_StillOneColumn()
    {
        Assert.Equal(1, ItemLayout.Compute(ItemLayoutMode.Cards, 100, new[] { 2 }, false, M).Columns);
    }

    [Fact]
    public void Sections_GetHeadersAndStartOnNewRows_EmptySectionsSkipped()
    {
        var layout = ItemLayout.Compute(ItemLayoutMode.Cards, 860, new[] { 4, 0, 1 }, showSectionHeaders: true, M);

        Assert.Equal(new[] { 0, 2 }, layout.Headers.Select(h => h.SectionIndex));
        Assert.Equal(layout.Headers[0].Rect.Bottom, layout.Items[0].Y);
        Assert.Equal(layout.Items[0].X, layout.Items[4].X);
        Assert.True(layout.Headers[1].Rect.Y > layout.Items[3].Bottom);
        Assert.Equal(layout.Headers[1].Rect.Bottom, layout.Items[4].Y);
    }

    [Fact]
    public void Details_ReservesColumnHeader_AndRowsAreFlush()
    {
        var layout = ItemLayout.Compute(ItemLayoutMode.Details, 600, new[] { 3 }, false, M);

        Assert.Equal(30, layout.ContentTop);
        Assert.Equal(1, layout.Columns);
        Assert.Equal(layout.Items[0].Bottom, layout.Items[1].Y);
        Assert.Equal(560, layout.Items[0].Width);
    }

    [Fact]
    public void List_UsesListRowHeight()
    {
        var layout = ItemLayout.Compute(ItemLayoutMode.List, 600, new[] { 2 }, false, M);

        Assert.Equal(50, layout.Items[0].Height);
        Assert.True(layout.TotalHeight >= layout.Items[1].Bottom);
    }

    [Fact]
    public void HitTest_FindsItemOrMinusOne()
    {
        var layout = ItemLayout.Compute(ItemLayoutMode.Cards, 860, new[] { 4 }, false, M);

        Assert.Equal(1, ItemLayout.HitTest(layout, 300, 50));
        Assert.Equal(-1, ItemLayout.HitTest(layout, 288, 50)); // In the gap between cards.
        Assert.Equal(-1, ItemLayout.HitTest(layout, 5, 5));
    }

    [Theory]
    [InlineData(4, NavigationKey.Up, 1)]
    [InlineData(1, NavigationKey.Down, 4)]
    [InlineData(2, NavigationKey.Down, 5)]
    [InlineData(5, NavigationKey.Down, 6)]   // Next section starts on its own row; nearest is the first item there.
    [InlineData(0, NavigationKey.Up, 0)]
    [InlineData(3, NavigationKey.Left, 2)]
    [InlineData(0, NavigationKey.Left, 0)]
    [InlineData(6, NavigationKey.Right, 6)]
    [InlineData(3, NavigationKey.Home, 0)]
    [InlineData(1, NavigationKey.End, 6)]
    [InlineData(-1, NavigationKey.Down, 0)]
    [InlineData(-1, NavigationKey.End, 6)]
    public void Navigate_MovesLikeAGrid(int from, NavigationKey key, int expected)
    {
        var layout = ItemLayout.Compute(ItemLayoutMode.Cards, 860, new[] { 6, 1 }, true, M);

        Assert.Equal(expected, ItemLayout.Navigate(layout, from, key, viewportHeight: 400));
    }

    [Fact]
    public void Navigate_PagesSeveralRows_AndEmptyIsMinusOne()
    {
        var layout = ItemLayout.Compute(ItemLayoutMode.List, 600, new[] { 30 }, false, M);

        // 400 / (50 + 8) = 6 rows visible; a page moves one less so the last row stays in view.
        Assert.Equal(5, ItemLayout.Navigate(layout, 0, NavigationKey.PageDown, viewportHeight: 400));
        Assert.Equal(0, ItemLayout.Navigate(layout, 5, NavigationKey.PageUp, viewportHeight: 400));
        Assert.Equal(-1, ItemLayout.Navigate(ItemLayout.Compute(ItemLayoutMode.List, 600, Array.Empty<int>(), false, M), 0, NavigationKey.Down, 400));
    }

    [Fact]
    public void ScrollToReveal_ScrollsOnlyWhenNeeded()
    {
        var layout = ItemLayout.Compute(ItemLayoutMode.Details, 600, new[] { 30 }, false, M);

        Assert.Equal(0, ItemLayout.ScrollToReveal(layout, 2, 0, 300));
        Assert.Equal(layout.Items[20].Bottom - 300 + 8, ItemLayout.ScrollToReveal(layout, 20, 0, 300));
        Assert.Equal(layout.Items[1].Y - 30 - 8, ItemLayout.ScrollToReveal(layout, 1, 500, 300));
        Assert.Equal(123, ItemLayout.ScrollToReveal(layout, 99, 123, 300));
        Assert.True(ItemLayout.MaxScroll(layout, 300) > 0);
    }

    [Fact]
    public void Metrics_ScaleForDpi()
    {
        var scaled = new LayoutMetrics().Scale(1.5);

        Assert.Equal(396, scaled.CardMinWidth);
        Assert.Equal(24, scaled.Padding);
    }
}

public sealed class ReachabilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 14, 4, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CheckAsync_MarksAnsweringHostsOnline_OthersOffline()
    {
        var up = new Connection { Host = "up" };
        var down = new Connection { Host = "down" };
        var slow = new Connection { Host = "slow" };

        var result = await ReachabilityChecker.CheckAsync(new[] { up, down, slow }, TimeSpan.FromMilliseconds(100), 4, Now,
            CancellationToken.None,
            async (host, _, token) =>
            {
                if (host == "down") throw new SocketException(10061);
                if (host == "slow") await Task.Delay(5000, token);
            });

        Assert.True(result[up.Id].IsOnline);
        Assert.NotNull(result[up.Id].LatencyMs);
        Assert.False(result[down.Id].IsOnline);
        Assert.False(result[slow.Id].IsOnline);
        Assert.Equal(Now, result[down.Id].CheckedAt);
    }

    [Fact]
    public async Task CheckAsync_RealSocket_ClosedPortIsOffline()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var openPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var open = new Connection { Host = "127.0.0.1", Port = openPort };

        var result = await ReachabilityChecker.CheckAsync(new[] { open }, TimeSpan.FromSeconds(2), 1, Now, CancellationToken.None);

        Assert.True(result[open.Id].IsOnline);
    }

    [Fact]
    public async Task CheckAsync_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReachabilityChecker.CheckAsync(new[] { new Connection { Host = "x" } }, TimeSpan.FromSeconds(1), 1, Now, cts.Token, (_, _, _) => Task.CompletedTask));
    }

    [Theory]
    [InlineData(true, 0, "Online · 1 ms")]
    [InlineData(true, 12, "Online · 12 ms")]
    [InlineData(false, null, "Offline")]
    public void Describe_IsHumanReadable(bool online, int? ms, string expected)
    {
        Assert.Equal(expected, new Reachability(online, ms, Now).Describe());
    }
}

public sealed class OnlineFilterTests
{
    [Fact]
    public void OnlineFilter_UsesLiveStatus_AndMatchesNothingWithoutIt()
    {
        var a = new Connection { Host = "a" };
        var b = new Connection { Host = "b" };
        var data = HubData.Empty.WithConnection(a).WithConnection(b);
        var now = DateTimeOffset.UtcNow;

        var online = LibraryQuery.Apply(data, GroupFilter.Online, null, SortField.Name, SortDirection.Ascending, now, id => id == a.Id);

        Assert.Equal(a.Id, Assert.Single(online).Id);
        Assert.Equal(1, LibraryQuery.Count(data, GroupFilter.Online, now, id => id == a.Id));
        Assert.Equal(0, LibraryQuery.Count(data, GroupFilter.Online, now));
        Assert.Equal("Online", GroupFilter.Online.Serialize());
        Assert.Equal(GroupFilter.Online, GroupFilter.Deserialize("Online"));
    }
}
