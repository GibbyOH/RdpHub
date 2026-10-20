using RdpHub.Core.Agent;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.Core.Remote;

namespace RdpHub.Agent;

/// <summary>
/// What the agent (MCP) tools can ask of RDP Hub. Implemented by the main window, which runs everything on its own
/// thread, uses the saved accounts, and enforces the user's per-capability permissions.
/// </summary>
public interface IAgentHost
{
    HubData Library { get; }

    IReadOnlyDictionary<Guid, Reachability> Status { get; }

    IReadOnlyList<CommandSnippet> Scripts { get; }

    IReadOnlyList<Connection> OpenSessions { get; }

    /// <summary>
    /// Checks the user's setting for <paramref name="capability"/>: refuses when it's off, asks the user when it's
    /// "ask", and logs the request either way. Throws <see cref="ModelContextProtocol.McpException"/> when refused or denied.
    /// </summary>
    /// <param name="targets">The PCs the request acts on. Any that an agent added always need the user's approval.</param>
    /// <param name="cancellationToken">The agent's request; if it goes away, nothing is shown or run.</param>
    Task AuthorizeAsync(AgentCapability capability, string client, string summary, string? details,
        IReadOnlyList<Connection> targets, CancellationToken cancellationToken);

    Task<CommandResult> RunPowerShellAsync(Connection pc, string script, CancellationToken cancellationToken);

    Task<IReadOnlyList<RemoteSession>> ListSessionsAsync(Connection pc);

    Task PowerAsync(Connection pc, PowerAction action);

    Task<bool> AbortPowerAsync(Connection pc);

    Task SignOutAsync(Connection pc, RemoteSession session);

    Task SendMessageAsync(Connection pc, RemoteSession session, string message);

    Task<string> WakeAsync(IReadOnlyList<Connection> pcs);

    Task<string> OpenSessionAsync(Connection pc);

    /// <summary>
    /// Brings the PC's signed-in session tab to the front and runs <paramref name="action"/> on it on the main thread,
    /// one action at a time and never while an approval prompt is open. Throws
    /// <see cref="ModelContextProtocol.McpException"/> when no such session is open or the action fails.
    /// </summary>
    Task<T> DriveSessionAsync<T>(Connection pc, Func<ISessionDriver, Task<T>> action, CancellationToken cancellationToken);

    /// <summary>Applies a change to the library on the main thread and saves it.</summary>
    Task<HubData> UpdateLibraryAsync(Func<HubData, HubData> change);

    void Log(string client, string tool, string detail);
}
