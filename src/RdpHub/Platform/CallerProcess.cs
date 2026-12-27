using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace RdpHub.Platform;

/// <summary>
/// Finds which program on this PC is at the other end of a TCP connection. Every agent here connects from 127.0.0.1, so
/// this is what tells two of them apart.
/// </summary>
public static class CallerProcess
{
    private const int TcpTableOwnerPidConnections = 4;
    private const uint ErrorInsufficientBuffer = 122;
    private const int MaxAttempts = 5; // The table can grow between asking for its size and reading it.

    /// <summary>The program's name and process id, such as "claude (1234)". Null for a caller on another PC, or when it can't be found.</summary>
    public static string? Describe(IPEndPoint caller, IPEndPoint server)
    {
        if (FindProcessId(caller, server) is not { } id)
        {
            return null;
        }
        try
        {
            using var process = Process.GetProcessById(id);
            return $"{process.ProcessName} ({id})";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return $"process {id}"; // It has just exited.
        }
    }

    /// <summary>True when <paramref name="description"/> names a program (as <see cref="Describe"/> does) that has since exited.</summary>
    public static bool HasExited(string description)
    {
        var match = System.Text.RegularExpressions.Regex.Match(description, @"([^,]+) \((\d+)\)$");
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out var id))
        {
            return false;
        }
        try
        {
            using var process = Process.GetProcessById(id);
            return process.ProcessName != match.Groups[1].Value.Trim(); // Windows reuses process ids.
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>The process on this PC whose end of the connection is <paramref name="caller"/>.</summary>
    public static int? FindProcessId(IPEndPoint caller, IPEndPoint server)
    {
        var address = Plain(caller.Address);
        var isV6 = address.AddressFamily == AddressFamily.InterNetworkV6;
        // Our own (server) end of the connection is in the table too; matching the caller's end as "local" skips it.
        return isV6
            ? Find<RowV6>(AddressFamily.InterNetworkV6, r => Port(r.LocalPort) == caller.Port && Port(r.RemotePort) == server.Port
                && address.GetAddressBytes().AsSpan().SequenceEqual(r.LocalAddress), r => r.ProcessId)
            : Find<RowV4>(AddressFamily.InterNetwork, r => Port(r.LocalPort) == caller.Port && Port(r.RemotePort) == server.Port
                && r.LocalAddress == BitConverter.ToUInt32(address.GetAddressBytes()), r => r.ProcessId);
    }

    /// <summary>A listener on every network card reports IPv4 callers as ::ffff:127.0.0.1.</summary>
    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static int Port(uint networkOrder) => (int)((networkOrder & 0xFF) << 8 | (networkOrder >> 8) & 0xFF);

    private static int? Find<TRow>(AddressFamily family, Func<TRow, bool> matches, Func<TRow, int> processId) where TRow : struct
    {
        var size = 0;
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(Math.Max(size, sizeof(int)));
            try
            {
                var result = GetExtendedTcpTable(buffer, ref size, false, (int)family, TcpTableOwnerPidConnections, 0);
                if (result == ErrorInsufficientBuffer)
                {
                    continue;
                }
                return result == 0 ? Search(buffer, matches, processId) : null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return null;
    }

    private static int? Search<TRow>(IntPtr table, Func<TRow, bool> matches, Func<TRow, int> processId) where TRow : struct
    {
        var rows = Marshal.ReadInt32(table);
        var rowSize = Marshal.SizeOf<TRow>();
        for (var i = 0; i < rows; i++)
        {
            var row = Marshal.PtrToStructure<TRow>(table + sizeof(int) + i * rowSize);
            if (matches(row))
            {
                return processId(row);
            }
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RowV4
    {
        public uint State, LocalAddress, LocalPort, RemoteAddress, RemotePort;
        public int ProcessId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RowV6
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddress;
        public uint LocalScope, LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddress;
        public uint RemoteScope, RemotePort, State;
        public int ProcessId;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);
}
