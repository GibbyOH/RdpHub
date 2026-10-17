using System.Net;
using System.Text;
using RdpHub.Core.Models;
using RdpHub.Core.Remote;
using RdpHub.Core.Storage;
using RdpHub.Core.Tests.Import;

namespace RdpHub.Core.Tests.Remote;

public sealed class MacAddressTests
{
    [Theory]
    [InlineData("AA-BB-CC-DD-EE-0F")]
    [InlineData("aa:bb:cc:dd:ee:0f")]
    [InlineData("aabb.ccdd.ee0f")]
    [InlineData("AABBCCDDEE0F")]
    [InlineData(" aa bb cc dd ee 0f ")]
    public void Normalize_AcceptsCommonSpellings(string text)
    {
        Assert.Equal("AA-BB-CC-DD-EE-0F", MacAddress.Normalize(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AA-BB-CC-DD-EE")]
    [InlineData("AA-BB-CC-DD-EE-GG")]
    [InlineData("00-00-00-00-00-00")]
    [InlineData("FF-FF-FF-FF-FF-FF")]
    public void Normalize_RejectsUnusable(string? text)
    {
        Assert.Null(MacAddress.Normalize(text));
    }

    [Fact]
    public void MagicPacket_IsSyncStreamThenMacSixteenTimes()
    {
        MacAddress.TryParse("01-02-03-04-05-06", out var mac);

        var packet = MacAddress.MagicPacket(mac);

        Assert.Equal(102, packet.Length);
        Assert.All(packet.Take(6), b => Assert.Equal(0xFF, b));
        for (var i = 0; i < 16; i++)
        {
            Assert.Equal(mac, packet.Skip(6 + i * 6).Take(6));
        }
        Assert.Throws<ArgumentException>(() => MacAddress.MagicPacket(new byte[5]));
    }

    [Fact]
    public void WakeTargets_BroadcastPlusLastSubnet()
    {
        Assert.Equal(new[] { IPAddress.Broadcast, IPAddress.Parse("192.168.0.255") }, MacAddress.WakeTargets(IPAddress.Parse("192.168.0.135")));
        Assert.Equal(new[] { IPAddress.Broadcast }, MacAddress.WakeTargets(null));
    }
}

public sealed class AccountNameTests
{
    [Theory]
    [InlineData(@"AD\admin", "AD", "admin")]
    [InlineData(@".\admin", ".", "admin")]
    [InlineData(@"EDGE-LB01\Administrator", "EDGE-LB01", "Administrator")]
    [InlineData("admin@corp.contoso.com", null, "admin@corp.contoso.com")]
    [InlineData("admin", null, "admin")]
    [InlineData(@" AD\admin ", "AD", "admin")]
    [InlineData(@"\admin", null, "admin")]
    public void Split_HandlesDomainUpnAndLocal(string input, string? domain, string user)
    {
        Assert.Equal((domain, user), AccountName.Split(input));
    }
}

public sealed class RemoteScriptTests
{
    [Fact]
    public void Wrap_WithCredential_ReadsPasswordFromStdinAndEncodesEverythingUserSupplied()
    {
        var script = "Get-Date; 'it''s' + \"quoted\"";
        var host = "srv\u2019; Start-Process calc; \u2019";   // Typographic quotes are quote marks to PowerShell.
        var user = @"AD\o'brien";

        var wrapped = RemoteScript.Wrap(host, user, script);

        Assert.Contains(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), wrapped);
        Assert.Contains(Convert.ToBase64String(Encoding.Unicode.GetBytes(host)), wrapped);
        Assert.Contains(Convert.ToBase64String(Encoding.Unicode.GetBytes(user)), wrapped);
        Assert.DoesNotContain("Start-Process", wrapped);
        Assert.DoesNotContain("o'brien", wrapped);
        Assert.DoesNotContain("Get-Date", wrapped);
        Assert.Contains("[Console]::In.ReadLine()", wrapped);
        Assert.Contains("UTF8Encoding", wrapped);
        Assert.Contains("New-Object System.Security.SecureString", wrapped);
        Assert.Contains("AppendChar", wrapped);
        Assert.DoesNotContain("ConvertTo-SecureString", wrapped); // Needs a module that can fail to load.
        Assert.Contains($"exit {RemoteScript.ExitCredentialFailed}", wrapped);
    }

    [Theory]
    [InlineData("dc01.corp.contoso.com", true)]
    [InlineData("192.168.0.20", true)]
    [InlineData("fe80::1", true)]
    [InlineData("dmz_wb01", true)]
    [InlineData("srv\u2019;calc", false)]
    [InlineData("srv'x", false)]
    [InlineData("srv x", false)]
    [InlineData("srv;calc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSafeHost_AllowsOnlyHostCharacters(string? host, bool expected)
    {
        Assert.Equal(expected, RemoteTarget.IsSafeHost(host));
        if (!expected && host is not null)
        {
            Assert.Throws<ArgumentException>(() => RemoteTarget.EnsureSafe(host));
        }
    }

    [Fact]
    public void TrustedHostsHint_NeverEchoesAnUnsafeHost()
    {
        var hint = RemoteScript.HintFor("bad';calc", "add it to the TrustedHosts list");

        Assert.Contains("<pc name>", hint);
        Assert.DoesNotContain("calc", hint);
        Assert.Contains("HTTPS", hint);
    }

    [Fact]
    public void Wrap_WithoutCredential_UsesCurrentUser()
    {
        var wrapped = RemoteScript.Wrap("srv", null, "hostname");

        Assert.DoesNotContain("Credential", wrapped);
        Assert.DoesNotContain("ReadLine", wrapped);
        Assert.Contains($"exit {RemoteScript.ExitConnectFailed}", wrapped);
    }

    [Fact]
    public void Encode_IsUtf16Base64()
    {
        Assert.Equal("ZQBjAGgAbwAgADEA", RemoteScript.Encode("echo 1"));
    }

    [Theory]
    [InlineData(0, CommandOutcome.Succeeded)]
    [InlineData(1, CommandOutcome.CommandFailed)]
    [InlineData(2, CommandOutcome.CouldNotConnect)]
    [InlineData(-1, CommandOutcome.CommandFailed)]
    public void OutcomeFor_MapsExitCodes(int code, CommandOutcome expected)
    {
        Assert.Equal(expected, RemoteScript.OutcomeFor(code));
    }

    [Theory]
    [InlineData("... add the destination computer to the TrustedHosts configuration ...", "Set-Item WSMan")]
    [InlineData("WinRM cannot complete the operation. Verify that the specified computer name is valid", "Enable-PSRemoting")]
    [InlineData("Connecting to remote server failed: Access is denied.", "administrator")]
    [InlineData("Connecting to remote server failed: Access is denied.", "Run as…")]
    [InlineData("failed with the following error message : The user name or password is incorrect.", "Wrong user name or password")]
    public void HintFor_RecognisesCommonFailures(string output, string expected)
    {
        Assert.Contains(expected, RemoteScript.HintFor("edge-lb01", output));
    }

    [Fact]
    public void HintFor_UnknownError_IsNull()
    {
        Assert.Null(RemoteScript.HintFor("x", "Something else"));
    }

    [Fact]
    public void ParseMacQuery_ReadsMacsAndIps_SkipsJunk()
    {
        var output = "00:15:5D:01:02:03|192.168.50.2,fe80::1\r\n\r\nnot a line\r\n00:15:5D:0A:0B:0C|192.168.0.137\r\n";

        var parsed = RemoteScript.ParseMacQuery(output);

        Assert.Equal(2, parsed.Count);
        Assert.Equal("00-15-5D-01-02-03", parsed[0].Mac);
        Assert.Equal(new[] { "192.168.50.2", "fe80::1" }, parsed[0].Ips);
        Assert.Equal(new[] { "192.168.0.137" }, parsed[1].Ips);
    }

    [Fact]
    public void BuiltInSnippets_AreNamedAndNonEmpty()
    {
        Assert.NotEmpty(RemoteScript.BuiltIn);
        Assert.All(RemoteScript.BuiltIn, s => Assert.False(string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Script)));
    }
}

public sealed class RemoteModelTests
{
    [Theory]
    [InlineData(PowerActionKind.Restart, "Restart")]
    [InlineData(PowerActionKind.ShutDown, "Shut down")]
    public void PowerAction_Verb(PowerActionKind kind, string verb)
    {
        Assert.Equal(verb, new PowerAction(kind, 0, null, false).Verb);
    }

    [Theory]
    [InlineData("admin", "AD", SessionConnectState.Active, true, @"AD\admin", "Active")]
    [InlineData("admin", "", SessionConnectState.Disconnected, true, "admin", "Disconnected")]
    [InlineData("", "", SessionConnectState.Listen, false, "", "Listen")]
    [InlineData(null, null, SessionConnectState.Active, false, "", "Active")]
    [InlineData("svc", "AD", SessionConnectState.Down, false, @"AD\svc", "Down")]
    public void RemoteSession_FiltersAndDescribes(string? user, string? domain, SessionConnectState state, bool isUser, string account, string text)
    {
        var session = new RemoteSession(2, user, domain, "RDP-Tcp#0", state);

        Assert.Equal(isUser, session.IsUserSession);
        Assert.Equal(account, session.Account);
        Assert.Equal(text, session.Describe());
    }

    [Theory]
    [InlineData(@"AD\admin")]
    [InlineData("admin")]
    [InlineData("ADMIN")]
    [InlineData("admin@corp.contoso.com")]
    [InlineData(@"ad.contoso.com\admin")]
    [InlineData(@".\admin")]
    public void FindOwn_MatchesTheSignedInAccountHowEverItWasTyped(string typed)
    {
        var sessions = new[]
        {
            new RemoteSession(0, null, null, "Services", SessionConnectState.Disconnected),
            new RemoteSession(3, "someone", "AD", "RDP-Tcp#1", SessionConnectState.Active),
            new RemoteSession(4, "admin", "AD", "RDP-Tcp#2", SessionConnectState.Active),
        };

        Assert.Equal(4, RemoteSession.FindOwn(sessions, typed, "MYPC")?.Id);
    }

    [Fact]
    public void FindOwn_IgnoresDisconnectedSessionsAndOtherDomains()
    {
        var sessions = new[]
        {
            new RemoteSession(2, "admin", "AD", "", SessionConnectState.Disconnected),
            new RemoteSession(5, "admin", "OTHER", "RDP-Tcp#0", SessionConnectState.Active),
        };

        Assert.Null(RemoteSession.FindOwn(sessions, @"AD\admin", "MYPC"));
    }

    [Fact]
    public void FindOwn_UsesTheClientNameWhenTheSameAccountHasTwoLiveSessions()
    {
        var sessions = new[]
        {
            new RemoteSession(6, "admin", "AD", "Console", SessionConnectState.Active, "OTHERPC"),
            new RemoteSession(7, "admin", "AD", "RDP-Tcp#3", SessionConnectState.Active, "MYPC"),
        };

        Assert.Equal(7, RemoteSession.FindOwn(sessions, @"AD\admin", "mypc")?.Id);
        Assert.Null(RemoteSession.FindOwn(sessions, @"AD\admin", "THIRDPC"));
    }

    [Fact]
    public void FindOwn_WithoutAUserName_PicksTheOnlyLiveSessionFromThisPc()
    {
        // Smart card sign-ins: RDP Hub never learns the account, so the session is found by where it was opened from.
        var sessions = new[]
        {
            new RemoteSession(2, "someone", "AD", "RDP-Tcp#0", SessionConnectState.Active, "OTHERPC"),
            new RemoteSession(3, "me", "AD", "RDP-Tcp#1", SessionConnectState.Active, "MYPC"),
            new RemoteSession(4, "me", "AD", "", SessionConnectState.Disconnected, "MYPC"),
        };

        Assert.Equal(3, RemoteSession.FindOwn(sessions, userName: null, "MYPC")?.Id);
        Assert.Null(RemoteSession.FindOwn(sessions.Append(new RemoteSession(5, "x", "AD", "RDP-Tcp#2", SessionConnectState.Active, "MYPC")),
            userName: null, "MYPC"));
        Assert.Null(RemoteSession.FindOwn(sessions, userName: null, clientName: null));
    }

    [Fact]
    public void FindOwn_RefusesALoneMatchConnectedFromAnotherPc()
    {
        var sessions = new[] { new RemoteSession(8, "admin", "AD", "RDP-Tcp#4", SessionConnectState.Active, "OTHERPC") };

        Assert.Null(RemoteSession.FindOwn(sessions, @"AD\admin", "MYPC"));
        Assert.Equal(8, RemoteSession.FindOwn(sessions, @"AD\admin", "otherpc")?.Id);
    }

    [Theory]
    [InlineData("admin@corp.contoso.com")]
    [InlineData("admin@contoso-mail.com")]
    public void FindOwn_DoesNotRequireAUpnSuffixToMatchTheDomain(string typed)
    {
        var sessions = new[] { new RemoteSession(9, "admin", "CONTOSO", "RDP-Tcp#5", SessionConnectState.Active, "MYPC") };

        Assert.Equal(9, RemoteSession.FindOwn(sessions, typed, "MYPC")?.Id);
    }

    [Fact]
    public void MacAddressAndSnippets_RoundTripThroughStorage()
    {
        using var dir = new TempDirectory();
        var library = new JsonFileStore<HubData>(Path.Combine(dir.Path, "library.json"), () => HubData.Empty);
        var settings = new JsonFileStore<AppSettings>(Path.Combine(dir.Path, "settings.json"), () => new AppSettings());

        library.Save(HubData.Empty.WithConnection(new Connection { Host = "a", MacAddress = "00-15-5D-01-02-03" }));
        settings.Save(new AppSettings { CommandSnippets = new[] { new CommandSnippet("Mine", "hostname") } });

        Assert.Equal("00-15-5D-01-02-03", Assert.Single(library.Load().Connections).MacAddress);
        Assert.Equal("Mine", Assert.Single(settings.Load().CommandSnippets).Name);
    }
}
