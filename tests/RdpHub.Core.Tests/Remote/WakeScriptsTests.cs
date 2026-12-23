using System.Net;
using System.Text;
using RdpHub.Core.Remote;

namespace RdpHub.Core.Tests.Remote;

public sealed class WakeScriptsTests
{
    [Theory]
    [InlineData("00-15-5D-4F-07-16", true)]
    [InlineData("00:15:5d:38:6a:02", true)]
    [InlineData("3C-EC-EF-01-02-03", false)]
    [InlineData(null, false)]
    [InlineData("junk", false)]
    public void IsHyperVMac_RecognisesMicrosoftVirtualAdapters(string? mac, bool expected)
    {
        Assert.Equal(expected, WakeScripts.IsHyperVMac(mac));
    }

    [Fact]
    public void ParseVmList_ReadsNameStateAndMacs_IgnoresOtherOutput()
    {
        var output = "WARNING: something\r\nRDPHUB-VM|AUTH01|Off|00155D4F0716\r\nRDPHUB-VM|CA01|Running|00155D010203,00155D010204\r\nRDPHUB-VM||Off|\r\n";

        var vms = WakeScripts.ParseVmList("hvhost-03", output);

        Assert.Equal(2, vms.Count);
        Assert.Equal(("hvhost-03", "AUTH01", "Off"), (vms[0].Host, vms[0].Name, vms[0].State));
        Assert.Equal(new[] { "00-15-5D-4F-07-16" }, vms[0].MacAddresses);
        Assert.False(vms[0].IsRunning);
        Assert.Equal(new[] { "00-15-5D-01-02-03", "00-15-5D-01-02-04" }, vms[1].MacAddresses);
        Assert.True(vms[1].IsRunning);
    }

    [Fact]
    public void Match_PrefersMac_ThenDisplayName_ThenShortHostName()
    {
        var vms = new[]
        {
            new HyperVMachine("h1", "Something else", "Off", new[] { "00-15-5D-4F-07-16" }),
            new HyperVMachine("h1", "CA01", "Off", Array.Empty<string>()),
            new HyperVMachine("h2", "lic01", "Off", Array.Empty<string>()),
        };

        Assert.Equal("Something else", WakeScripts.Match(vms, "00-15-5D-4F-07-16", "AUTH01", "auth01.ad.example.com")?.Name);
        Assert.Equal("CA01", WakeScripts.Match(vms, null, "CA01", "ca01.ad.example.com")?.Name);
        Assert.Equal("lic01", WakeScripts.Match(vms, null, "License server", "LIC01.ad.example.com")?.Name);
        Assert.Null(WakeScripts.Match(vms, null, "Nope", "nope.ad.example.com"));
    }

    [Fact]
    public void StartVm_EncodesTheNameAndUsesBareMacHex()
    {
        var script = WakeScripts.StartVm("Evil'; Stop-Computer; '", "00-15-5D-4F-07-16");

        Assert.Contains(Convert.ToBase64String(Encoding.Unicode.GetBytes("Evil'; Stop-Computer; '")), script);
        Assert.DoesNotContain("Stop-Computer", script);
        Assert.Contains("$mac = '00155D4F0716'", script);
        Assert.Contains("Start-VM", script);
        Assert.Contains(WakeScripts.NotHereMarker, script);
    }

    [Fact]
    public void StartVm_WithoutMac_MatchesByNameOnly()
    {
        Assert.Contains("$mac = ''", WakeScripts.StartVm("CA01", null));
    }

    [Fact]
    public void StartVm_WithAMac_UsesTheNameOnlyWhenNoVmHasThatMac()
    {
        var script = WakeScripts.StartVm("CA01", "00-15-5D-4F-07-16");

        Assert.True(script.IndexOf("-contains $mac", StringComparison.Ordinal) < script.IndexOf("$_.Name -eq $name", StringComparison.Ordinal));
        Assert.Contains("if (-not $vm) { $vm = $all | Where-Object { $_.Name -eq $name }", script);
    }

    [Fact]
    public void Relay_EmbedsTheMagicPacketBytes()
    {
        var script = WakeScripts.Relay("01-02-03-04-05-06");

        Assert.StartsWith("[byte[]]$packet = 255,255,255,255,255,255,1,2,3,4,5,6,", script);
        Assert.Contains("EnableBroadcast", script);
        Assert.Throws<ArgumentException>(() => WakeScripts.Relay("nope"));
    }

    [Theory]
    [InlineData("192.168.0.145", "192.168.0.20", true)]
    [InlineData("192.168.0.145", "192.168.40.5", false)]
    public void SameSubnet_ComparesSlash24(string a, string b, bool expected)
    {
        Assert.Equal(expected, WakeScripts.SameSubnet(IPAddress.Parse(a), IPAddress.Parse(b)));
    }
}
