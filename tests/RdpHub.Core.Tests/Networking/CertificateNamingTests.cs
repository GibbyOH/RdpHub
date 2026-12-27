using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;

namespace RdpHub.Core.Tests.Networking;

public sealed class CertificateNamingTests
{
    private static X509Certificate2 SelfSigned(string commonName, string? dnsName = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={commonName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (dnsName is not null)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName(dnsName);
            request.CertificateExtensions.Add(san.Build());
        }
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // SChannel needs the private key in a form it can load, so round-trip through PFX.
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), password: null);
    }

    [Theory]
    [InlineData("DC01.corp.contoso.com", null, "dc01.corp.contoso.com")]
    [InlineData("EDGE-LB02", null, "edge-lb02")]
    [InlineData("Some Service", "srv01.contoso.com", "srv01.contoso.com")]
    [InlineData("*.contoso.com", null, null)]
    [InlineData("192.168.0.5", null, null)]
    public void CertificateHostName_PrefersDnsNameAndRejectsNonHostNames(string cn, string? san, string? expected)
    {
        using var cert = SelfSigned(cn, san);

        Assert.Equal(expected, RdpProbe.CertificateHostName(cert));
    }

    [Theory]
    [InlineData("srv-01.ad.example.com", true)]
    [InlineData("SRV01", true)]
    [InlineData("-bad.example.com", false)]
    [InlineData("bad-.example.com", false)]
    [InlineData("two..dots", false)]
    [InlineData("has space", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsHostName_ValidatesLabels(string? value, bool expected)
    {
        Assert.Equal(expected, RdpProbe.IsHostName(value));
    }

    [Fact]
    public async Task ProbeAsync_TlsServer_ReturnsCertificateName()
    {
        using var cert = SelfSigned("MAIL01.corp.contoso.com");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            await stream.ReadExactlyAsync(new byte[19]);
            // X.224 Connection Confirm choosing NLA (CredSSP), then the TLS handshake.
            await stream.WriteAsync(new byte[] { 0x03, 0x00, 0x00, 0x13, 0x0E, 0xD0, 0, 0, 0x12, 0x34, 0, 0x02, 0, 0x08, 0, 0x02, 0, 0, 0 });
            using var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(cert);
        });

        var result = await RdpProbe.ProbeAsync(IPAddress.Loopback, port, TimeSpan.FromSeconds(10), CancellationToken.None);
        await server;

        Assert.Equal(RdpSecurity.Nla, result.Security);
        Assert.Equal("mail01.corp.contoso.com", result.CertificateName);
    }

    private static RdpScanner Scanner(string? certName, string? ptr, Dictionary<string, string> forward) => new(
        (_, _, _, _) => Task.FromResult(new ProbeResult(true, true, RdpSecurity.Nla, certName)),
        (_, _) => Task.FromResult(ptr),
        (name, _) => forward.TryGetValue(name, out var ip)
            ? Task.FromResult(new[] { IPAddress.Parse(ip) })
            : throw new SocketException(11001));

    private static async Task<DiscoveredHost> ScanOne(RdpScanner scanner, string ip) =>
        Assert.Single(await scanner.ScanAsync(new[] { Ipv4Range.Parse(ip) }, new ScanOptions(), null, CancellationToken.None));

    [Fact]
    public async Task Scan_CertificateNameBeatsWrongPtr()
    {
        var scanner = Scanner("mail01.corp.contoso.com", "ghqxxs1-15nk014.network.ad.tsa.gov",
            new() { ["mail01.corp.contoso.com"] = "192.168.0.135" });

        var host = await ScanOne(scanner, "192.168.0.135");

        Assert.Equal(NameSource.Certificate, host.NameSource);
        Assert.Equal("mail01.corp.contoso.com", host.PreferredHost);
    }

    [Fact]
    public async Task Scan_UnresolvableCertificateName_KeepsNameButConnectsByIp()
    {
        var host = await ScanOne(Scanner("edge-lb02", "radius01.corp.contoso.com", new()), "192.168.0.142");

        Assert.Equal("edge-lb02", host.Name);
        Assert.False(host.NameResolves);
        Assert.Equal("192.168.0.142", host.PreferredHost);
    }

    [Fact]
    public async Task Scan_NoCertificate_FallsBackToConfirmedPtr()
    {
        var host = await ScanOne(Scanner(null, "old01.ad.example.com", new() { ["old01.ad.example.com"] = "10.0.0.7" }), "10.0.0.7");

        Assert.Equal(NameSource.ReverseDns, host.NameSource);
        Assert.Equal("old01.ad.example.com", host.PreferredHost);
    }

    [Fact]
    public void MergeDiscovered_MachineOnSeveralNetworks_GetsOneEntryPerAddress()
    {
        var hosts = new[]
        {
            new DiscoveredHost(IPAddress.Parse("192.168.0.137"), "edge-lb01", RdpSecurity.Nla, NameSource.Certificate),
            new DiscoveredHost(IPAddress.Parse("192.168.50.2"), "edge-lb01", RdpSecurity.Nla, NameSource.Certificate),
        };

        var (_, _, added) = LibraryMerger.MergeDiscovered(HubData.Empty, hosts, "Discovered");

        Assert.Equal(new[] { "192.168.0.137", "192.168.50.2" }, added.Select(c => c.Host));
        Assert.All(added, c => Assert.Equal("EDGE-LB01", c.DisplayName));
    }

    [Fact]
    public void MergeDiscovered_OtherAddressOfSavedMachine_IsAdded()
    {
        var existing = HubData.Empty.WithConnection(new Connection
        {
            Host = "192.168.0.142", DisplayName = "EDGE-LB02", Source = ConnectionSource.Discovered,
        });

        var (_, _, added) = LibraryMerger.MergeDiscovered(existing,
            new[] { new DiscoveredHost(IPAddress.Parse("192.168.50.5"), "edge-lb02", RdpSecurity.Nla, NameSource.Certificate) }, "Discovered");

        Assert.Equal("192.168.50.5", Assert.Single(added).Host);
    }

    [Fact]
    public void MergeDiscovered_SavedNameThatDoesNotResolveHere_DoesNotHideTheAddress()
    {
        // "edge-lb02.corp.contoso.com" can't be resolved, so nothing says it points at .79.5.
        var existing = HubData.Empty.WithConnection(new Connection { Host = "edge-lb02.corp.contoso.com", Source = ConnectionSource.WindowsApp });

        var (_, _, added) = LibraryMerger.MergeDiscovered(existing,
            new[] { new DiscoveredHost(IPAddress.Parse("192.168.50.5"), "edge-lb02", RdpSecurity.Nla, NameSource.Certificate) }, "Discovered");

        Assert.Single(added);
    }

    [Fact]
    public void MergeDiscovered_ResolvingNameAlreadySaved_IsSkipped()
    {
        var existing = HubData.Empty.WithConnection(new Connection { Host = "mail01.corp.contoso.com", Source = ConnectionSource.WindowsApp });
        var host = new DiscoveredHost(IPAddress.Parse("192.168.0.135"), "mail01.corp.contoso.com", RdpSecurity.Nla, NameSource.Certificate, NameResolves: true);

        var (_, summary, _) = LibraryMerger.MergeDiscovered(existing, new[] { host }, "Discovered");

        Assert.False(summary.HasChanges);
    }

    [Fact]
    public void MergeDiscovered_NamesUnnamedDiscoveredEntry()
    {
        var unnamed = new Connection { Host = "192.168.0.135", Source = ConnectionSource.Discovered };
        var host = new DiscoveredHost(IPAddress.Parse("192.168.0.135"), "mail01.corp.contoso.com", RdpSecurity.Nla, NameSource.Certificate, NameResolves: true);

        var (data, summary, _) = LibraryMerger.MergeDiscovered(HubData.Empty.WithConnection(unnamed), new[] { host }, "Discovered");

        Assert.Equal(new MergeSummary(0, 0, 1), summary);
        var named = Assert.Single(data.Connections);
        Assert.Equal("MAIL01", named.DisplayName);
        Assert.Equal("mail01.corp.contoso.com", named.Host);
    }

    [Fact]
    public void MergeDiscovered_LeavesUserNamedEntriesAlone()
    {
        var mine = new Connection { Host = "192.168.0.135", DisplayName = "Forge Mail", Source = ConnectionSource.Discovered };
        var host = new DiscoveredHost(IPAddress.Parse("192.168.0.135"), "mail01.corp.contoso.com", RdpSecurity.Nla, NameSource.Certificate, true);

        var (data, summary, _) = LibraryMerger.MergeDiscovered(HubData.Empty.WithConnection(mine), new[] { host }, "Discovered");

        Assert.False(summary.HasChanges);
        Assert.Equal("Forge Mail", Assert.Single(data.Connections).DisplayName);
    }
}
