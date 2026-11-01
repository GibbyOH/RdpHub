using RdpHub.Core.Models;

namespace RdpHub.Core.Sessions;

public static class SessionMath
{
    /// <summary>Index of the session <paramref name="step"/> places away, wrapping at both ends. -1 when there are none.</summary>
    public static int Cycle(int count, int current, int step)
    {
        if (count <= 0)
        {
            return -1;
        }
        var start = current is >= 0 && current < count ? current : (step >= 0 ? -1 : 0);
        return ((start + step) % count + count) % count;
    }

    /// <summary>
    /// Remote desktop size for a pane. RDP needs an even width and sizes from 200 to 8192 pixels,
    /// so the pane size is clamped and rounded down.
    /// </summary>
    public static (int Width, int Height) DesktopSize(int paneWidth, int paneHeight)
    {
        const int min = 200;
        const int max = 8192;
        var width = Math.Clamp(paneWidth, min, max) & ~1;
        var height = Math.Clamp(paneHeight, min, max);
        return (width, height);
    }

    /// <summary>RDP desktop scale factors are limited to these values (percent).</summary>
    public static uint DesktopScale(int dpi)
    {
        uint[] allowed = { 100, 125, 150, 175, 200, 250, 300, 400, 500 };
        var percent = dpi * 100 / 96;
        return allowed.OrderBy(a => Math.Abs(a - percent)).First();
    }

    /// <summary>Device scale factor that goes with a desktop scale (100, 140 or 180).</summary>
    public static uint DeviceScale(uint desktopScale) => desktopScale switch
    {
        < 125 => 100,
        < 175 => 140,
        _ => 180,
    };

    /// <summary>A minimal .rdp file for opening a connection in the standalone mstsc.exe window.</summary>
    /// <param name="smartCard">The PC signs in with a smart card only profile.</param>
    public static string BuildRdpFile(Connection connection, bool smartCard = false)
    {
        // Signing in at the PC wins: its own sign-in screen takes the card, so mstsc asks for nothing.
        smartCard &= !connection.SignInAtPc;
        // A line break in the address would add settings of its own to the file; refuse anything that isn't a plain host.
        if (!Remote.RemoteTarget.IsSafeHost(connection.Host))
        {
            throw new InvalidOperationException($"“{connection.Host}” isn't a valid PC name or address.");
        }
        var lines = new List<string>
        {
            $"full address:s:{connection.Address}",
            "screen mode id:i:1",
            "dynamic resolution:i:1",
            "smart sizing:i:0",
            // A smart card sign-in always goes through the Windows Security prompt (pick the certificate, enter the PIN).
            $"prompt for credentials:i:{(smartCard ? 1 : 0)}",
            "authentication level:i:2",
            "redirectclipboard:i:1",
        };
        // Only ever turned on: leaving it out keeps mstsc's own default for PCs that never chose.
        if (connection.RedirectSmartCards)
        {
            lines.Add("redirectsmartcards:i:1");
        }
        // Without NLA mstsc asks for nothing up front and shows the PC's own sign-in screen.
        if (connection.SignInAtPc)
        {
            lines.Add("enablecredsspsupport:i:0");
        }
        // With a smart card the certificate decides who signs in; a user name would make mstsc offer a password instead.
        if (!smartCard && !string.IsNullOrWhiteSpace(connection.UserName))
        {
            lines.Add($"username:s:{connection.UserName}");
        }
        return string.Join("\r\n", lines) + "\r\n";
    }
}
