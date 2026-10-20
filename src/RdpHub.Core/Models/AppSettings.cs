namespace RdpHub.Core.Models;

public enum LibraryViewMode
{
    Tiles,
    List,
    Details,
}

public enum SortField
{
    Name,
    Host,
    Group,
    LastConnected,
    DateAdded,
}

public enum SortDirection
{
    Ascending,
    Descending,
}

public enum ThemeMode
{
    System,
    Dark,
    Light,
}

public sealed record CommandSnippet(string Name, string Script);

public sealed record HotkeySettings
{
    public string PreviousSession { get; init; } = "Ctrl+F1";
    public string NextSession { get; init; } = "Ctrl+F2";
    public string ToggleSidebar { get; init; } = "Ctrl+F3";
}

/// <summary>User preferences, stored next to the library as settings.json.</summary>
public sealed record AppSettings
{
    /// <summary>Extra ranges to scan besides this PC's own subnets (CIDR or single IPv4 addresses).</summary>
    public IReadOnlyList<string> ExtraScanRanges { get; init; } = new[] { "192.168.0.0/24" };

    public bool ScanLocalSubnets { get; init; } = true;
    public bool ScanOnStartup { get; init; } = true;
    public bool AutoAddDiscovered { get; init; } = true;
    public int ProbeTimeoutMs { get; init; } = 600;
    public int MaxParallelProbes { get; init; } = 128;
    public string DiscoveredGroupName { get; init; } = "Discovered";

    public HotkeySettings Hotkeys { get; init; } = new();

    /// <summary>
    /// RDP keyboard hook mode. 0 = Windows key combos stay on this PC (keeps the app's hotkeys working),
    /// 1 = send them to the remote session, 2 = only in full screen.
    /// </summary>
    public int KeyboardHookMode { get; init; }

    public LibraryViewMode ViewMode { get; init; } = LibraryViewMode.Tiles;
    public SortField SortField { get; init; } = SortField.Name;
    public SortDirection SortDirection { get; init; } = SortDirection.Ascending;
    public bool GroupHeadersInList { get; init; } = true;
    public string? LastSelectedGroup { get; init; }

    /// <summary>Follow the Windows light/dark setting, or force one.</summary>
    public ThemeMode Theme { get; init; } = ThemeMode.System;

    /// <summary>How often every saved PC's RDP port is checked for the online dot. 0 turns checks off.</summary>
    public int StatusRefreshSeconds { get; init; } = 30;


    /// <summary>The user's own PowerShell snippets for "Run command", shown after the built-in ones.</summary>
    public IReadOnlyList<CommandSnippet> CommandSnippets { get; init; } = Array.Empty<CommandSnippet>();

    /// <summary>Saved PCs found to run Hyper-V; asked to start their VMs when you "wake" one. Found automatically.</summary>
    public IReadOnlyList<string> HyperVHosts { get; init; } = Array.Empty<string>();

    /// <summary>Group whose PCs are the Hyper-V hosts. Null = pick a "VM Host(s)" group automatically.</summary>
    public Guid? HyperVHostGroupId { get; init; }

    /// <summary>Let AI agents use RDP Hub through its MCP server. Off until the user turns it on.</summary>
    public bool AgentServerEnabled { get; init; }

    /// <summary>TCP port of the agent server (http://localhost:port/mcp).</summary>
    public int AgentServerPort { get; init; } = Agent.AgentAccess.DefaultPort;

    /// <summary>Also accept agents on other machines, from <see cref="AgentAllowedNetworks"/> only. Off = this PC only.</summary>
    public bool AgentAllowNetwork { get; init; }

    /// <summary>Addresses or networks (e.g. 192.168.1.0/24) allowed to reach the agent server when network access is on.</summary>
    public IReadOnlyList<string> AgentAllowedNetworks { get; init; } = Array.Empty<string>();

    /// <summary>What agents may do, per kind of action: off, ask first, or allow.</summary>
    public Agent.AgentPermissions AgentPermissions { get; init; } = new();

    /// <summary>Stored in <see cref="HyperVHostGroupId"/> to mean "no hosts group; search instead".</summary>
    public static readonly Guid NoHostGroup = new("00000000-0000-0000-0000-00000000000f");
}
