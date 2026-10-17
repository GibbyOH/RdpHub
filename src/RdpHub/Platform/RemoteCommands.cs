using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using RdpHub.Core.Networking;
using RdpHub.Core.Remote;

namespace RdpHub.Platform;

/// <summary>
/// Runs PowerShell on a remote PC over WinRM by starting Windows PowerShell with an encoded script.
/// The password goes over standard input, never on the command line where other processes could read it.
/// </summary>
public static class RemotePowerShell
{
    // Windows command lines are limited to 32,767 characters; the script is base64'd twice on the way.
    private const int MaxCommandLine = 32_000;

    public static async Task<CommandResult> RunAsync(
        string host, StoredCredential? credential, string script, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        if (!RemoteTarget.IsSafeHost(host))
        {
            return new CommandResult(CommandOutcome.CommandFailed, $"\"{host}\" isn't a valid PC name or address.", watch.Elapsed);
        }
        var encoded = RemoteScript.Encode(RemoteScript.Wrap(host, credential?.UserName, script));
        if (encoded.Length > MaxCommandLine)
        {
            return new CommandResult(CommandOutcome.CommandFailed, "The script is too long to send. Shorten it or put it in a .ps1 file on the PC.", watch.Elapsed);
        }

        var start = new ProcessStartInfo(PowerShellPath(), $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // A PowerShell 7 parent puts its own module folders in PSModulePath; Windows PowerShell 5.1 would then load
        // incompatible modules. Remove it so powershell.exe uses its own defaults.
        start.Environment.Remove("PSModulePath");
        Process? started;
        try
        {
            started = Process.Start(start);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new CommandResult(CommandOutcome.CommandFailed, $"Couldn't start Windows PowerShell: {ex.Message}", watch.Elapsed);
        }
        if (started is null)
        {
            return new CommandResult(CommandOutcome.CommandFailed, "Couldn't start Windows PowerShell.", watch.Elapsed);
        }
        using var process = started;
        try
        {
            return await CompleteAsync(process, credential, timeout, watch, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            return new CommandResult(CommandOutcome.CommandFailed, $"Lost contact with PowerShell: {ex.Message}", watch.Elapsed);
        }
        finally
        {
            // Never leave a PowerShell process (holding the password on its stdin) running behind.
            if (!process.HasExited) TryKill(process);
        }
    }

    private static async Task<CommandResult> CompleteAsync(
        Process process, StoredCredential? credential, TimeSpan timeout, Stopwatch watch, CancellationToken cancellationToken)
    {
        await process.StandardInput.WriteLineAsync(credential?.Password ?? "").ConfigureAwait(false);
        process.StandardInput.Close();

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested) throw;
            return new CommandResult(CommandOutcome.TimedOut, $"No answer within {timeout.TotalSeconds:0} seconds; stopped.", watch.Elapsed);
        }

        var output = (await stdout.ConfigureAwait(false)).TrimEnd() + Environment.NewLine + (await stderr.ConfigureAwait(false)).TrimEnd();
        return new CommandResult(RemoteScript.OutcomeFor(process.ExitCode), CleanCliXml(output).Trim(), watch.Elapsed);
    }

    private static string PowerShellPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
    }

    /// <summary>Errors from -EncodedCommand come back as CLIXML; keep just the readable lines.</summary>
    private static string CleanCliXml(string text)
    {
        if (!text.Contains("#< CLIXML", StringComparison.Ordinal))
        {
            return text;
        }
        var lines = System.Text.RegularExpressions.Regex.Matches(text, "<S S=\"Error\">(.*?)</S>")
            .Select(m => WebUtility.HtmlDecode(m.Groups[1].Value).Replace("_x000D__x000A_", "").TrimEnd());
        var plain = text[..text.IndexOf("#< CLIXML", StringComparison.Ordinal)];
        return plain + string.Join(Environment.NewLine, lines.Where(l => l.Length > 0));
    }
}

/// <summary>Learns MAC addresses and sends Wake-on-LAN packets.</summary>
public static class WakeOnLan
{
    private static readonly int[] Ports = { 9, 7 };

    /// <summary>
    /// The MAC of a PC on this PC's own subnet, from ARP. Returns null for other subnets: a router answers
    /// ARP for those, and its address would be wrong.
    /// </summary>
    public static string? LearnFromArp(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || !LocalSubnets.Detect().Any(r => InRange(r, address)))
        {
            return null;
        }
        var mac = new byte[6];
        var length = mac.Length;
        var destination = BitConverter.ToUInt32(address.GetAddressBytes(), 0);
        return SendARP(destination, 0, mac, ref length) == 0 && length == 6 ? MacAddress.Normalize(MacAddress.Format(mac)) : null;
    }

    /// <summary>Broadcasts the magic packet from every network adapter, plus to the PC's last known subnet.</summary>
    public static int Send(string mac, IPAddress? lastAddress)
    {
        if (!MacAddress.TryParse(mac, out var bytes))
        {
            throw new ArgumentException($"'{mac}' is not a valid MAC address.", nameof(mac));
        }
        var packet = MacAddress.MagicPacket(bytes);
        var sent = 0;
        var localAddresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            .DefaultIfEmpty(IPAddress.Any);

        foreach (var local in localAddresses)
        {
            try
            {
                // Binding to each adapter sends the broadcast out of all of them, not just the default route.
                using var udp = new UdpClient(new IPEndPoint(local, 0)) { EnableBroadcast = true };
                foreach (var target in MacAddress.WakeTargets(lastAddress))
                {
                    foreach (var port in Ports)
                    {
                        udp.Send(packet, packet.Length, new IPEndPoint(target, port));
                        sent++;
                    }
                }
            }
            catch (SocketException)
            {
                // An adapter that can't broadcast (VPN, disconnected virtual switch) is skipped.
            }
        }
        return sent;
    }

    private static bool InRange(Ipv4Range range, IPAddress address)
    {
        var value = Ipv4Range.ToUInt32(address);
        return value >= range.First && value <= range.Last;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int SendARP(uint destination, uint source, byte[] macAddress, ref int length);
}
