using RdpHub.Core.Agent;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.Core.Remote;

namespace RdpHub.Agent;

/// <summary>What an agent is about to do in an open session.</summary>
public enum SessionUse
{
    /// <summary>Take a picture. Allowed while another agent works there.</summary>
    Look,

    /// <summary>Use the keyboard or mouse.</summary>
    Control,

    /// <summary>Start a recording. Not while another agent works there, but it doesn't take the session.</summary>
    Record,

    /// <summary>Stop a recording: always allowed, since it only ever reduces what's captured.</summary>
    StopRecording,
}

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

    /// <summary>Opens a session in a new tab without switching to it.</summary>
    Task<string> OpenSessionAsync(Connection pc);

    /// <summary>True while an agent other than <paramref name="client"/> is working in the PC's open session.</summary>
    bool IsUsedByAnotherAgent(Connection pc, string client);

    /// <summary>
    /// Runs <paramref name="action"/> on the PC's signed-in session on the main thread, one action at a time and never
    /// while an approval prompt is open. The user's own tab stays in front. Throws
    /// <see cref="ModelContextProtocol.McpException"/> when no such session is open, another agent is using it, or the action fails.
    /// </summary>
    Task<T> DriveSessionAsync<T>(Connection pc, string client, SessionUse use, Func<ISessionDriver, Task<T>> action,
        CancellationToken cancellationToken);

    /// <summary>Applies a change to the library on the main thread and saves it.</summary>
    Task<HubData> UpdateLibraryAsync(Func<HubData, HubData> change);

    void Log(string client, string tool, string detail);
}
