using System.Net;
using RdpHub.Core.Networking;

namespace RdpHub.Core.Tests.Networking;

public sealed class Ipv4RangeTests
{
    [Fact]
    public void Parse_Cidr24_ExcludesNetworkAndBroadcast()
    {
        var range = Ipv4Range.Parse("192.168.0.0/24");

        Assert.Equal(254, range.Count);
        Assert.Equal("192.168.0.1", range.Addresses().First().ToString());
        Assert.Equal("192.168.0.254", range.Addresses().Last().ToString());
    }

    [Fact]
    public void Parse_CidrWithHostBits_NormalizesToNetwork()
    {
        var range = Ipv4Range.Parse("192.168.50.42/24");

        Assert.Equal("192.168.50.1-192.168.50.254", range.ToString());
    }

    [Theory]
    [InlineData("10.0.0.5/32", 1)]
    [InlineData("10.0.0.4/31", 2)]
    [InlineData("10.0.0.0/30", 2)]
    public void Parse_SmallPrefixes_HandlesEdgeCases(string text, int expected)
    {
        Assert.Equal(expected, Ipv4Range.Parse(text).Count);
    }

    [Fact]
    public void Parse_DashRange_AcceptsReversedEnds()
    {
        var range = Ipv4Range.Parse("192.168.0.40 - 192.168.0.10");

        Assert.Equal(31, range.Count);
        Assert.Equal("192.168.0.10-192.168.0.40", range.ToString());
    }

    [Fact]
    public void Parse_SingleAddress_IsOneHost()
    {
        var range = Ipv4Range.Parse("192.168.0.15");

        Assert.Equal(1, range.Count);
        Assert.Equal("192.168.0.15", range.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.168.0")]
    [InlineData("10.1")]
    [InlineData("192.168.0.0/33")]
    [InlineData("192.168.0.0/x")]
    [InlineData("300.1.1.1")]
    [InlineData("fe80::1")]
    [InlineData("a-b")]
    public void TryParse_Invalid_ReturnsErrorMessage(string text)
    {
        var ok = Ipv4Range.TryParse(text, out var range, out var error);

        Assert.False(ok);
        Assert.Null(range);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryParse_HugeRange_IsRejected()
    {
        var ok = Ipv4Range.TryParse("10.0.0.0/8", out _, out var error);

        Assert.False(ok);
        Assert.Contains("more than", error);
    }

    [Fact]
    public void Parse_Invalid_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => Ipv4Range.Parse("nope"));
    }

    [Fact]
    public void FromInterface_RejectsIpv6AndBadPrefix()
    {
        Assert.Throws<ArgumentException>(() => Ipv4Range.FromInterface(IPAddress.IPv6Loopback, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() => Ipv4Range.FromInterface(IPAddress.Parse("10.0.0.1"), 40));
    }

    [Fact]
    public void UInt32_RoundTrips()
    {
        var address = IPAddress.Parse("192.168.50.200");

        Assert.Equal(address, Ipv4Range.FromUInt32(Ipv4Range.ToUInt32(address)));
    }
}

public sealed class LocalSubnetsTests
{
    [Fact]
    public void FromAddresses_KeepsLanSkipsLoopbackLinkLocalAndIpv6()
    {
        var ranges = LocalSubnets.FromAddresses(new[]
        {
            (IPAddress.Parse("192.168.50.10"), 24),
            (IPAddress.Parse("127.0.0.1"), 8),
            (IPAddress.Parse("169.254.10.1"), 16),
            (IPAddress.Parse("fe80::1"), 64),
            (IPAddress.Parse("192.168.50.11"), 24),
        });

        var only = Assert.Single(ranges);
        Assert.Equal("192.168.50.1-192.168.50.254", only.ToString());
    }

    [Fact]
    public void FromAddresses_ClampsWideSubnetsAroundOwnAddress()
    {
        var range = Assert.Single(LocalSubnets.FromAddresses(new[] { (IPAddress.Parse("10.20.30.40"), 16) }));

        Assert.Equal(1022, range.Count);
        Assert.Equal("10.20.28.1-10.20.31.254", range.ToString());
    }

    [Theory]
    [InlineData("vEthernet (Default Switch)", true)]
    [InlineData("vEthernet (WSL (Hyper-V firewall))", true)]
    [InlineData("Ethernet", false)]
    [InlineData("vEthernet (External LAN)", false)]
    public void IsHostOnlyVirtualSwitch_DetectsNatAdapters(string name, bool expected)
    {
        Assert.Equal(expected, LocalSubnets.IsHostOnlyVirtualSwitch(name));
    }

    [Fact]
    public void Detect_ReturnsOnlyIpv4Ranges()
    {
        var ranges = LocalSubnets.Detect();

        Assert.All(ranges, r => Assert.True(r.Count is > 0 and <= Ipv4Range.MaxHosts));
    }
}

public sealed class RdpProbeParseTests
{
    private static byte[] Confirm(byte type, uint value) => new byte[]
    {
        0x03, 0x00, 0x00, 0x13, 0x0E, 0xD0, 0x00, 0x00, 0x12, 0x34, 0x00,
        type, 0x00, 0x08, 0x00, (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24),
    };

    [Theory]
    [InlineData(0u, RdpSecurity.StandardRdp)]
    [InlineData(1u, RdpSecurity.Tls)]
    [InlineData(2u, RdpSecurity.Nla)]
    [InlineData(8u, RdpSecurity.NlaExtended)]
    [InlineData(99u, RdpSecurity.Unknown)]
    public void ParseResponse_NegotiationResponse_MapsSelectedProtocol(uint selected, RdpSecurity expected)
    {
        var result = RdpProbe.ParseResponse(Confirm(0x02, selected));

        Assert.True(result.IsRdp);
        Assert.Equal(expected, result.Security);
    }

    [Fact]
    public void ParseResponse_NegotiationFailure_IsStillRdp()
    {
        var result = RdpProbe.ParseResponse(Confirm(0x03, 5));

        Assert.True(result.IsRdp);
        Assert.Equal(RdpSecurity.RejectedRequest, result.Security);
    }

    [Fact]
    public void ParseResponse_ConfirmWithoutNegotiation_IsClassicRdp()
    {
        var data = new byte[] { 0x03, 0x00, 0x00, 0x0B, 0x06, 0xD0, 0x00, 0x00, 0x12, 0x34, 0x00 };

        Assert.Equal(new ProbeResult(true, true, RdpSecurity.StandardRdp), RdpProbe.ParseResponse(data));
    }

    [Fact]
    public void ParseResponse_NonRdpBytes_IsOpenButNotRdp()
    {
        var http = "HTTP/1.1 400 Bad Request"u8.ToArray();

        var result = RdpProbe.ParseResponse(http);

        Assert.True(result.PortOpen);
        Assert.False(result.IsRdp);
    }

    [Fact]
    public void ConnectionRequest_IsWellFormedTpkt()
    {
        var bytes = RdpProbe.ConnectionRequest.ToArray();

        Assert.Equal(0x03, bytes[0]);
        Assert.Equal(bytes.Length, (bytes[2] << 8) | bytes[3]);
        Assert.Equal(0xE0, bytes[5]);
    }

    [Fact]
    public async Task ProbeAsync_AgainstFakeRdpListener_DetectsNla()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var request = new byte[19];
            await stream.ReadExactlyAsync(request);
            await stream.WriteAsync(Confirm(0x02, 2));
        });

        var result = await RdpProbe.ProbeAsync(IPAddress.Loopback, port, TimeSpan.FromSeconds(5), CancellationToken.None);
        await server;

        Assert.Equal(new ProbeResult(true, true, RdpSecurity.Nla), result);
    }

    [Fact]
    public async Task ProbeAsync_ClosedPort_ReturnsClosed()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var result = await RdpProbe.ProbeAsync(IPAddress.Loopback, port, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.False(result.PortOpen);
    }

    [Fact]
    public async Task ProbeAsync_SilentListener_IsOpenButNotRdp()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var result = await RdpProbe.ProbeAsync(IPAddress.Loopback, port, TimeSpan.FromMilliseconds(300), CancellationToken.None);

        Assert.True(result.PortOpen);
        Assert.False(result.IsRdp);
    }
}

public sealed class RdpScannerTests
{
    [Fact]
    public async Task ScanAsync_ReturnsOnlyRdpHostsSortedWithNames()
    {
        var rdp = new HashSet<string> { "192.168.0.20", "192.168.0.5" };
        var scanner = new RdpScanner(
            (address, _, _, _) => Task.FromResult(rdp.Contains(address.ToString())
                ? new ProbeResult(true, true, RdpSecurity.Nla)
                : ProbeResult.Closed),
            (address, _) => Task.FromResult<string?>(address.ToString() == "192.168.0.5" ? "dc01.ad.example.com" : null),
            (name, _) => Task.FromResult(name == "dc01.ad.example.com" ? new[] { IPAddress.Parse("192.168.0.5") } : Array.Empty<IPAddress>()));
        var reports = new List<ScanProgress>();

        var found = await scanner.ScanAsync(
            new[] { Ipv4Range.Parse("192.168.0.0/24"), Ipv4Range.Parse("192.168.0.1-192.168.0.30") },
            new ScanOptions(MaxParallel: 8),
            new SynchronousProgress(reports),
            CancellationToken.None);

        Assert.Equal(new[] { "192.168.0.5", "192.168.0.20" }, found.Select(h => h.Address.ToString()));
        Assert.Equal("dc01.ad.example.com", found[0].PreferredHost);
        Assert.Equal("192.168.0.20", found[1].PreferredHost);
        Assert.Equal(254, reports.Max(r => r.Completed));
        Assert.All(reports, r => Assert.Equal(254, r.Total));
    }

    [Theory]
    [InlineData("192.168.0.99")]   // Name now points somewhere else.
    [InlineData(null)]             // Name no longer exists at all.
    public async Task ScanAsync_StalePtrRecord_IsIgnored(string? forwardAddress)
    {
        var scanner = new RdpScanner(
            (_, _, _, _) => Task.FromResult(new ProbeResult(true, true, RdpSecurity.Nla)),
            (_, _) => Task.FromResult<string?>("ghqxxs1-15nk014.network.ad.tsa.gov"),
            (_, _) => forwardAddress is null
                ? throw new System.Net.Sockets.SocketException(11001)
                : Task.FromResult(new[] { IPAddress.Parse(forwardAddress) }));

        var found = await scanner.ScanAsync(new[] { Ipv4Range.Parse("192.168.0.135") }, new ScanOptions(), null, CancellationToken.None);

        var host = Assert.Single(found);
        Assert.Null(host.Name);
        Assert.Equal("192.168.0.135", host.PreferredHost);
    }

    [Fact]
    public async Task ScanAsync_DnsFailure_FallsBackToIp()
    {
        var scanner = new RdpScanner(
            (_, _, _, _) => Task.FromResult(new ProbeResult(true, true, RdpSecurity.Tls)),
            (_, _) => throw new System.Net.Sockets.SocketException());

        var found = await scanner.ScanAsync(new[] { Ipv4Range.Parse("10.0.0.1") }, new ScanOptions(), null, CancellationToken.None);

        Assert.Equal("10.0.0.1", Assert.Single(found).PreferredHost);
    }

    [Fact]
    public async Task ScanAsync_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var scanner = new RdpScanner((_, _, _, _) => Task.FromResult(ProbeResult.Closed), (_, _) => Task.FromResult<string?>(null));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scanner.ScanAsync(new[] { Ipv4Range.Parse("10.0.0.0/24") }, new ScanOptions(), null, cts.Token));
    }

    private sealed class SynchronousProgress(List<ScanProgress> sink) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value)
        {
            lock (sink)
            {
                sink.Add(value);
            }
        }
    }
}
