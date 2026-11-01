using RdpHub.Core.Models;
using RdpHub.Core.Networking;

namespace RdpHub.Screenshots;

/// <summary>A made-up company network (Contoso) for screenshots. None of these machines exist.</summary>
internal static class Demo
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public static HubData Library()
    {
        var dcs = Group.Create("Domain Controllers");
        var web = Group.Create("Web Servers");
        var sql = Group.Create("Database");
        var mail = Group.Create("Mail");
        var hosts = Group.Create("VM Host");
        var found = Group.Create("Discovered");
        var data = HubData.Empty;
        foreach (var g in new[] { dcs, web, sql, mail, hosts, found })
        {
            data = data.WithGroup(g);
        }

        var card = CredentialProfile.Create("Smart card admin", @"CONTOSO\admin.user") with { SmartCardOnly = true };
        data = data.WithProfile(card);

        Connection Pc(string name, string host, Group group, int daysAgo = -1, bool favorite = false,
            CredentialProfile? profile = null, ConnectionSource source = ConnectionSource.Manual) => new()
        {
            DisplayName = name,
            Host = host,
            GroupId = group.Id,
            IsFavorite = favorite,
            CredentialProfileId = profile?.Id,
            Source = source,
            UserName = profile is null ? @"CONTOSO\admin.user" : null,
            AddedAt = Now.AddDays(-60),
            LastConnectedAt = daysAgo < 0 ? null : Now.AddDays(-daysAgo).AddHours(-3),
        };

        foreach (var pc in new[]
        {
            Pc("DC01", "dc01.corp.contoso.com", dcs, 1, favorite: true),
            Pc("DC02", "dc02.corp.contoso.com", dcs, 9),
            Pc("CA01", "ca01.corp.contoso.com", dcs, 3, profile: card),
            Pc("Web 01", "web01.corp.contoso.com", web, 0, favorite: true),
            Pc("Web 02", "web02.corp.contoso.com", web, 2),
            Pc("Web 03", "web03.corp.contoso.com", web),
            Pc("SQL01", "sql01.corp.contoso.com", sql, 4),
            Pc("SQL02", "sql02.corp.contoso.com", sql),
            Pc("MAIL01", "mail01.corp.contoso.com", mail, 6),
            Pc("EDGE01", "edge01.corp.contoso.com", mail),
            Pc("HVHOST-01", "hvhost-01.corp.contoso.com", hosts, 12),
            Pc("HVHOST-02", "hvhost-02.corp.contoso.com", hosts),
            Pc("FILES01", "10.0.20.31", found, source: ConnectionSource.Discovered),
            Pc("PRINT01", "10.0.20.42", found, source: ConnectionSource.Discovered),
        })
        {
            data = data.WithConnection(pc);
        }
        return data;
    }

    /// <summary>Most PCs online with a few milliseconds' response; two offline.</summary>
    public static IReadOnlyDictionary<Guid, Reachability> Status(HubData data)
    {
        var offline = new HashSet<string> { "SQL02", "PRINT01" };
        var latency = 1;
        return data.Connections.ToDictionary(
            c => c.Id,
            c => offline.Contains(c.DisplayName)
                ? new Reachability(false, null, Now)
                : new Reachability(true, 1 + latency++ % 7, Now));
    }

    public static readonly IReadOnlyList<CommandSnippet> Snippets = new[]
    {
        new CommandSnippet("Certificates expiring in 60 days",
            "$soon = Get-ChildItem Cert:\\LocalMachine\\My |\n    Where-Object { $_.NotAfter -lt (Get-Date).AddDays(60) } |\n    Sort-Object NotAfter\n" +
            "if (-not $soon) {\n    'No machine certificates expire in the next 60 days.'\n} else {\n" +
            "    $soon | Select-Object NotAfter, Subject, Thumbprint | Format-Table -AutoSize\n}"),
        new CommandSnippet("IIS sites and their state", "Import-Module WebAdministration\nGet-Website | Select-Object Name, State, PhysicalPath | Format-Table -AutoSize"),
    };
}
