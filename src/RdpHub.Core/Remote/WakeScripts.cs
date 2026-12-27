using System.Globalization;

namespace RdpHub.Core.Remote;

/// <summary>A virtual machine reported by a Hyper-V host.</summary>
public sealed record HyperVMachine(string Host, string Name, string State, IReadOnlyList<string> MacAddresses)
{
    public bool IsRunning => State.Equals("Running", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Scripts for waking machines that a plain Wake-on-LAN broadcast can't reach: Hyper-V VMs (started through
/// their host) and physical PCs on other subnets (woken by a relay PC on the same subnet).
/// </summary>
public static class WakeScripts
{
    /// <summary>Microsoft's prefix for Hyper-V virtual network cards.</summary>
    private const string HyperVPrefix = "00-15-5D";

    public const string StartedMarker = "RDPHUB-STARTED";
    public const string AlreadyRunningMarker = "RDPHUB-RUNNING";
    public const string NotHereMarker = "RDPHUB-NOTHERE";
    public const string VmLinePrefix = "RDPHUB-VM|";

    public static bool IsHyperVMac(string? mac) =>
        MacAddress.Normalize(mac) is { } normalized && normalized.StartsWith(HyperVPrefix, StringComparison.Ordinal);

    /// <summary>Lists this host's VMs as "RDPHUB-VM|name|state|MAC,MAC". Prints nothing where Hyper-V isn't installed.</summary>
    public const string ListVms =
        "if (Get-Command Get-VM -ErrorAction SilentlyContinue) {\n" +
        "  Get-VM | ForEach-Object {\n" +
        "    $macs = ($_ | Get-VMNetworkAdapter | ForEach-Object { $_.MacAddress }) -join ','\n" +
        "    \"RDPHUB-VM|$($_.Name)|$($_.State)|$macs\"\n" +
        "  }\n" +
        "}";

    public static IReadOnlyList<HyperVMachine> ParseVmList(string host, string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(VmLinePrefix, StringComparison.Ordinal))
            .Select(line => line[VmLinePrefix.Length..].Split('|'))
            .Where(parts => parts.Length == 3 && parts[0].Length > 0)
            .Select(parts => new HyperVMachine(host, parts[0], parts[1],
                parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(MacAddress.Normalize).OfType<string>().ToArray()))
            .ToArray();

    /// <summary>
    /// The VM on a host's list that is this PC: its MAC address matches, or failing that its VM name equals the
    /// PC's display name or short host name.
    /// </summary>
    public static HyperVMachine? Match(IEnumerable<HyperVMachine> vms, string? mac, string displayName, string host)
    {
        var list = vms.ToArray();
        var normalized = MacAddress.Normalize(mac);
        if (normalized is not null && list.FirstOrDefault(v => v.MacAddresses.Contains(normalized)) is { } byMac)
        {
            return byMac;
        }
        var shortName = Import.HostParsing.ShortName(host);
        return list.FirstOrDefault(v => v.Name.Equals(displayName, StringComparison.OrdinalIgnoreCase)
            || v.Name.Equals(shortName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Starts one VM on its host, identified by MAC (or by name when no VM there has that MAC). The VM name is only used
    /// if it's plain text, and is passed base64-encoded so it can't alter the script.
    /// </summary>
    public static string StartVm(string vmName, string? mac)
    {
        var nameB64 = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(vmName));
        var macHex = MacAddress.Normalize(mac)?.Replace("-", "") ?? "";
        return
            $"$name = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{nameB64}'))\n" +
            $"$mac = '{macHex}'\n" +
            "$all = Get-VM\n" +
            "$vm = $null\n" +
            "if ($mac) { $vm = $all | Where-Object { ($_ | Get-VMNetworkAdapter).MacAddress -contains $mac } | Select-Object -First 1 }\n" +
            "if (-not $vm) { $vm = $all | Where-Object { $_.Name -eq $name } | Select-Object -First 1 }\n" +
            $"if (-not $vm) {{ '{NotHereMarker}'; return }}\n" +
            $"if ($vm.State -eq 'Running') {{ '{AlreadyRunningMarker}'; return }}\n" +
            "Start-VM -VM $vm -ErrorAction Stop\n" +
            $"'{StartedMarker}'";
    }

    /// <summary>
    /// Sent to a PC on the target's subnet: broadcasts the magic packet there, so it never has to cross a router.
    /// </summary>
    public static string Relay(string mac)
    {
        if (!MacAddress.TryParse(mac, out var bytes))
        {
            throw new ArgumentException($"'{mac}' is not a valid MAC address.", nameof(mac));
        }
        var byteList = string.Join(",", MacAddress.MagicPacket(bytes).Select(b => b.ToString(CultureInfo.InvariantCulture)));
        return
            $"[byte[]]$packet = {byteList}\n" +
            "$udp = New-Object System.Net.Sockets.UdpClient\n" +
            "$udp.EnableBroadcast = $true\n" +
            "foreach ($port in 9, 7) { [void]$udp.Send($packet, $packet.Length, [System.Net.IPEndPoint]::new([System.Net.IPAddress]::Broadcast, $port)) }\n" +
            "$udp.Close()\n" +
            $"'{StartedMarker}'";
    }

    /// <summary>True when two IPv4 addresses share a /24, the usual size of these server subnets.</summary>
    public static bool SameSubnet(System.Net.IPAddress a, System.Net.IPAddress b)
    {
        var x = a.GetAddressBytes();
        var y = b.GetAddressBytes();
        return x.Length == 4 && y.Length == 4 && x[0] == y[0] && x[1] == y[1] && x[2] == y[2];
    }
}
