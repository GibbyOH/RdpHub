using System.Globalization;
using System.Net;
using System.Text;
using RdpHub.Core.Models;

namespace RdpHub.Core.Remote;

/// <summary>Parsing, formatting and Wake-on-LAN packets for network card (MAC) addresses.</summary>
public static class MacAddress
{
    /// <summary>
    /// Accepts the usual spellings: "AA-BB-CC-DD-EE-FF", "aa:bb:cc:dd:ee:ff", "aabb.ccdd.eeff" and "AABBCCDDEEFF".
    /// Rejects all-zero and broadcast addresses, which can't identify a PC.
    /// </summary>
    public static bool TryParse(string? text, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var hex = new string((text ?? "").Where(c => c is not ('-' or ':' or '.' or ' ')).ToArray());
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit))
        {
            return false;
        }
        var parsed = Enumerable.Range(0, 6)
            .Select(i => byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))
            .ToArray();
        if (parsed.All(b => b == 0) || parsed.All(b => b == 0xFF))
        {
            return false;
        }
        bytes = parsed;
        return true;
    }

    /// <summary>Canonical form for storage and display, or null when the text isn't a usable address.</summary>
    public static string? Normalize(string? text) => TryParse(text, out var bytes) ? Format(bytes) : null;

    public static string Format(byte[] bytes) => string.Join("-", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>The Wake-on-LAN "magic packet": six 0xFF bytes followed by the MAC address sixteen times.</summary>
    public static byte[] MagicPacket(byte[] mac)
    {
        if (mac.Length != 6)
        {
            throw new ArgumentException("A MAC address is 6 bytes.", nameof(mac));
        }
        var packet = new byte[6 + 16 * 6];
        Array.Fill(packet, (byte)0xFF, 0, 6);
        for (var i = 0; i < 16; i++)
        {
            Buffer.BlockCopy(mac, 0, packet, 6 + i * 6, 6);
        }
        return packet;
    }

    /// <summary>
    /// Where to send a wake packet for a PC last seen at <paramref name="lastAddress"/>: the general broadcast,
    /// plus that PC's subnet broadcast (assuming /24), which routers can forward when directed broadcast is allowed.
    /// </summary>
    public static IReadOnlyList<IPAddress> WakeTargets(IPAddress? lastAddress)
    {
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        if (lastAddress is { AddressFamily: System.Net.Sockets.AddressFamily.InterNetwork })
        {
            var b = lastAddress.GetAddressBytes();
            targets.Add(new IPAddress(new[] { b[0], b[1], b[2], (byte)255 }));
        }
        return targets;
    }
}

/// <summary>Splits saved user names into the domain and user parts Windows logon APIs want.</summary>
public static class AccountName
{
    /// <returns>
    /// "AD\admin" → ("AD", "admin"); ".\admin" → (".", "admin"); "admin@ad.example.com" → (null, "admin@ad.example.com");
    /// "admin" → (null, "admin").
    /// </returns>
    public static (string? Domain, string User) Split(string userName)
    {
        var text = userName.Trim();
        var slash = text.IndexOf('\\');
        if (slash > 0 && slash < text.Length - 1)
        {
            return (text[..slash], text[(slash + 1)..]);
        }
        return (null, text.TrimStart('\\'));
    }
}

public enum PowerActionKind
{
    Restart,
    ShutDown,
}

/// <param name="DelaySeconds">0 = now. Signed-in users see <paramref name="Message"/> during the delay.</param>
/// <param name="ForceAppsClosed">Close apps with unsaved work instead of waiting for them.</param>
public sealed record PowerAction(PowerActionKind Kind, int DelaySeconds, string? Message, bool ForceAppsClosed)
{
    /// <summary>Windows caps the shutdown countdown at 10 years; RDP Hub keeps it to a sane day.</summary>
    public const int MaxDelaySeconds = 24 * 60 * 60;

    public string Verb => Kind == PowerActionKind.Restart ? "Restart" : "Shut down";
}

/// <summary>Remote Desktop Services connection states (WTS_CONNECTSTATE_CLASS).</summary>
public enum SessionConnectState
{
    Active = 0,
    Connected = 1,
    ConnectQuery = 2,
    Shadow = 3,
    Disconnected = 4,
    Idle = 5,
    Listen = 6,
    Reset = 7,
    Down = 8,
    Init = 9,
}

/// <param name="ClientName">The computer name of the PC connected to the session, when Windows reports one.</param>
public sealed record RemoteSession(
    int Id, string? UserName, string? Domain, string StationName, SessionConnectState State, string? ClientName = null)
{
    /// <summary>Real sign-ins only: skips the services session, listeners and idle console placeholders.</summary>
    public bool IsUserSession => !string.IsNullOrWhiteSpace(UserName) && State is not (SessionConnectState.Listen or SessionConnectState.Down);

    /// <summary>
    /// The live session that a connection signed in as <paramref name="userName"/> is using, or null when it can't
    /// be told apart. Accepts "AD\user", "user@ad.example.com", ".\user" or "user". A session that reports a
    /// client other than <paramref name="clientName"/> (this PC) is never picked, and among several live sessions
    /// for the account, the one connected from this PC is.
    /// </summary>
    public static RemoteSession? FindOwn(IEnumerable<RemoteSession> sessions, string? userName, string? clientName)
    {
        if (userName is null)
        {
            // Smart card sign-ins: the account isn't known here, so it must be the only live session opened from this PC.
            if (string.IsNullOrWhiteSpace(clientName))
            {
                return null;
            }
            var fromHere = sessions.Where(s => s.IsUserSession && s.State is SessionConnectState.Active or SessionConnectState.Connected
                && string.Equals(s.ClientName, clientName, StringComparison.OrdinalIgnoreCase)).ToArray();
            return fromHere.Length == 1 ? fromHere[0] : null;
        }
        var (domain, user) = AccountName.Split(userName);
        var at = user.IndexOf('@');
        if (at > 0)
        {
            // A UPN suffix needn't resemble the NetBIOS domain Windows reports, so it isn't compared.
            (domain, user) = (null, user[..at]);
        }
        var candidates = sessions.Where(s => s.State is SessionConnectState.Active or SessionConnectState.Connected
            && string.Equals(s.UserName, user, StringComparison.OrdinalIgnoreCase)
            && SameDomain(domain, s.Domain)
            && FromClient(s, clientName)).ToArray();
        if (candidates.Length > 1 && !string.IsNullOrWhiteSpace(clientName))
        {
            candidates = candidates.Where(s => string.Equals(s.ClientName, clientName, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        return candidates.Length == 1 ? candidates[0] : null;
    }

    /// <summary>True unless both names are known and differ.</summary>
    private static bool FromClient(RemoteSession session, string? clientName) =>
        string.IsNullOrWhiteSpace(clientName) || string.IsNullOrWhiteSpace(session.ClientName)
        || string.Equals(session.ClientName, clientName, StringComparison.OrdinalIgnoreCase);

    /// <summary>"." (a local account) and a missing domain match anything; "ad.example.com" matches "AD".</summary>
    private static bool SameDomain(string? typed, string? session)
    {
        if (string.IsNullOrWhiteSpace(typed) || typed == "." || string.IsNullOrWhiteSpace(session))
        {
            return true;
        }
        return string.Equals(typed, session, StringComparison.OrdinalIgnoreCase)
            || string.Equals(typed.Split('.')[0], session, StringComparison.OrdinalIgnoreCase);
    }

    public string Account => string.IsNullOrWhiteSpace(Domain) ? UserName ?? "" : $"{Domain}\\{UserName}";

    public string Describe() => State switch
    {
        SessionConnectState.Active => "Active",
        SessionConnectState.Disconnected => "Disconnected",
        SessionConnectState.Idle => "Idle",
        SessionConnectState.Connected => "Connecting",
        _ => State.ToString(),
    };
}

/// <summary>Outcome of running a command on one PC.</summary>
public enum CommandOutcome
{
    Succeeded,
    CommandFailed,
    CouldNotConnect,
    TimedOut,
}

public sealed record CommandResult(CommandOutcome Outcome, string Output, TimeSpan Duration);

/// <summary>Guards for host names handed to remote-administration APIs and scripts.</summary>
public static class RemoteTarget
{
    /// <summary>
    /// Plain DNS names, IPv4 and IPv6 only: letters, digits, '.', '-', '_' and ':'. Anything else (spaces,
    /// quotes of any kind, ';', control characters) can't be a real host and could break a command.
    /// </summary>
    public static bool IsSafeHost(string? host) =>
        !string.IsNullOrEmpty(host) && host.Length <= 253
        && host.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '-' or '_' or ':');

    public static void EnsureSafe(string host)
    {
        if (!IsSafeHost(host))
        {
            throw new ArgumentException($"\"{host}\" isn't a valid PC name or address, so RDP Hub won't send it a remote command.", nameof(host));
        }
    }
}

/// <summary>Builds the Windows PowerShell script that runs a user's command on a remote PC over WinRM.</summary>
public static class RemoteScript
{
    /// <summary>Process exit codes the wrapper uses to report what happened.</summary>
    public const int ExitCommandErrors = 1;
    public const int ExitConnectFailed = 2;
    public const int ExitCredentialFailed = 3;

    public static IReadOnlyList<CommandSnippet> BuiltIn { get; } = new[]
    {
        new CommandSnippet("Uptime and last boot",
            "$os = Get-CimInstance Win32_OperatingSystem\n" +
            "\"Last boot: $($os.LastBootUpTime)\"\n" +
            "\"Uptime:    $((Get-Date) - $os.LastBootUpTime)\""),
        new CommandSnippet("Free disk space",
            "Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' |\n" +
            "  Select-Object DeviceID, @{n='Free GB';e={[math]::Round($_.FreeSpace/1GB,1)}}, @{n='Size GB';e={[math]::Round($_.Size/1GB,1)}} |\n" +
            "  Format-Table -AutoSize"),
        new CommandSnippet("Restart pending?",
            "$keys = 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Component Based Servicing\\RebootPending',\n" +
            "        'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\WindowsUpdate\\Auto Update\\RebootRequired'\n" +
            "if ($keys | Where-Object { Test-Path $_ }) { 'Yes - a restart is pending.' } else { 'No restart pending.' }"),
        new CommandSnippet("Automatic services that are stopped",
            "Get-CimInstance Win32_Service -Filter \"StartMode='Auto' AND State<>'Running'\" |\n" +
            "  Select-Object Name, DisplayName, State | Format-Table -AutoSize"),
        new CommandSnippet("Last 10 installed updates",
            "Get-HotFix | Sort-Object InstalledOn -Descending | Select-Object -First 10 HotFixID, Description, InstalledOn | Format-Table -AutoSize"),
        new CommandSnippet("Network adapters and MAC addresses",
            "Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=true' |\n" +
            "  Select-Object Description, MACAddress, @{n='IP';e={$_.IPAddress -join ', '}} | Format-Table -AutoSize"),
    };

    /// <summary>Script that prints the PC's MAC addresses, one per line (used to learn them for Wake-on-LAN).</summary>
    public const string MacQuery =
        "Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=true' | ForEach-Object { \"$($_.MACAddress)|$($_.IPAddress -join ',')\" }";

    /// <summary>
    /// The full script for powershell.exe. The user's script travels base64-encoded so no quoting can break it;
    /// the password, when used, is read from standard input so it never appears on a command line.
    /// </summary>
    public static string Wrap(string host, string? userName, string userScript)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(userScript));
        var sb = new StringBuilder();
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine($"$block = [ScriptBlock]::Create([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{encoded}')))");
        // Host and user travel base64-encoded too, so no character in them can end a string literal
        // (PowerShell also treats typographic quotes as quote marks).
        sb.AppendLine($"$params = @{{ ComputerName = {Decoded(host)}; ScriptBlock = $block }}");
        if (!string.IsNullOrWhiteSpace(userName))
        {
            // Build the credential with plain .NET calls: no module needed (a module-loading problem once made this
            // silently fall back to the Windows sign-in). If it fails anyway, stop rather than run as someone else.
            sb.AppendLine("try {");
            sb.AppendLine("  [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false)");
            sb.AppendLine("  $plain = [Console]::In.ReadLine()");
            sb.AppendLine("  $secret = New-Object System.Security.SecureString");
            sb.AppendLine("  if ($plain) { foreach ($ch in $plain.ToCharArray()) { $secret.AppendChar($ch) } }");
            sb.AppendLine("  $secret.MakeReadOnly(); $plain = $null");
            sb.AppendLine($"  $params.Credential = New-Object System.Management.Automation.PSCredential({Decoded(userName)}, $secret)");
            sb.AppendLine("} catch {");
            sb.AppendLine("  [Console]::Error.WriteLine(\"RDP Hub couldn't prepare the saved credentials, so nothing was run: $($_.Exception.Message)\")");
            sb.AppendLine($"  exit {ExitCredentialFailed}");
            sb.AppendLine("}");
        }
        sb.AppendLine("$errs = $null");
        sb.AppendLine("Invoke-Command @params -ErrorVariable errs 2>&1 | Out-String -Width 220");
        sb.AppendLine("if ($errs | Where-Object { $_.Exception -is [System.Management.Automation.Remoting.PSRemotingTransportException] }) " +
            $"{{ exit {ExitConnectFailed} }}");
        sb.AppendLine($"if ($errs) {{ exit {ExitCommandErrors} }}");
        sb.AppendLine("exit 0");
        return sb.ToString();
    }

    /// <summary>The -EncodedCommand form of a script (base64 of UTF-16LE).</summary>
    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    public static CommandOutcome OutcomeFor(int exitCode) => exitCode switch
    {
        0 => CommandOutcome.Succeeded,
        ExitConnectFailed => CommandOutcome.CouldNotConnect,
        _ => CommandOutcome.CommandFailed,
    };

    /// <summary>A practical next step for the common WinRM connection failures, or null.</summary>
    public static string? HintFor(string host, string output)
    {
        if (output.Contains("TrustedHosts", StringComparison.OrdinalIgnoreCase))
        {
            var name = RemoteTarget.IsSafeHost(host) ? host : "<pc name>";
            return "Windows couldn't verify this PC's identity. Best: use its full domain name (Kerberos) or set up WinRM over HTTPS (port 5986).\n" +
                   "If neither is possible, an administrator PowerShell on this computer can trust it by name (no mutual authentication):\n" +
                   $"Set-Item WSMan:\\localhost\\Client\\TrustedHosts -Value '{name}' -Concatenate -Force";
        }
        if (output.Contains("WinRM cannot complete the operation", StringComparison.OrdinalIgnoreCase)
            || output.Contains("cannot connect to the destination", StringComparison.OrdinalIgnoreCase))
        {
            return $"WinRM isn't reachable on {host}. On that PC run: Enable-PSRemoting -Force (and allow TCP 5985 through its firewall).";
        }
        if (output.Contains("user name or password is incorrect", StringComparison.OrdinalIgnoreCase))
        {
            return "Wrong user name or password for that PC. Re-enter it with Run as… (or update the default account in Settings).";
        }
        if (output.Contains("Access is denied", StringComparison.OrdinalIgnoreCase))
        {
            return "Access denied: the account needs to be an administrator on that PC. " +
                   "For a PC in another domain, click Run as… and enter an admin account from that domain, then run again.";
        }
        return null;
    }

    /// <summary>Extracts MAC addresses from <see cref="MacQuery"/> output, paired with the IPs on that adapter.</summary>
    public static IReadOnlyList<(string Mac, IReadOnlyList<string> Ips)> ParseMacQuery(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|', 2))
            .Where(parts => parts.Length == 2 && MacAddress.Normalize(parts[0]) is not null)
            .Select(parts => (MacAddress.Normalize(parts[0])!, (IReadOnlyList<string>)parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries)))
            .ToArray();

    private static string Decoded(string value) =>
        $"[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.Unicode.GetBytes(value))}'))";
}
