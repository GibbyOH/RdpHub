using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using RdpHub.Core.Agent;
using RdpHub.Core.Import;
using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.Core.Remote;

namespace RdpHub.Agent;

/// <summary>
/// The tools RDP Hub offers to AI agents. Each one checks the user's permission for its kind of action
/// (off / ask / allow) through <see cref="IAgentHost.AuthorizeAsync"/> before doing anything, naming every PC by both
/// its display name and its address so an approval always shows the real target.
/// </summary>
[McpServerToolType]
public sealed partial class RdpHubTools(IAgentHost host, IHttpContextAccessor http)
{
    public const string Instructions =
        "RDP Hub manages the user's saved Windows PCs and servers (Remote Desktop). Start with list_pcs to see what's saved. " +
        "Name PCs by their display name or address. Actions that change things may need the user's approval in RDP Hub, " +
        "and some may be turned off; if a tool says so, tell the user rather than retrying. " +
        "Commands run as the PC's saved account or the user's default admin account. " +
        "To work inside an open session, call screenshot_session first and give click, drag and scroll points in that screenshot's pixels. " +
        "Sessions work in the background, so the user can keep using other tabs. Only one agent at a time can control a session: " +
        "check inUseByAnotherAgent in list_open_sessions, and leave those to the other agent. " +
        "Agents that run inside one program, such as subagents, count as one: give each its own PC. " +
        "PCs listed with protocol \"vnc\" (for example Macs) only support sessions and wake: remote actions such as run_powershell, " +
        "restart and sign-out work on Windows PCs only. In a Mac session, \"cmd\" in press_keys is the Command key.";

    private const int MaxParallel = 6;
    private const int MaxOutputChars = 20_000;
    private const int MaxScriptChars = 100_000;
    private const int MaxNameChars = 100;
    private static readonly TimeSpan PerPcTimeout = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private string Client => AgentServer.ClientOf(http.HttpContext);

    private CancellationToken Aborted => http.HttpContext?.RequestAborted ?? CancellationToken.None;

    private Task Authorize(AgentCapability capability, string summary, string? details = null, params Connection[] targets) =>
        host.AuthorizeAsync(capability, Client, summary, details, targets, Aborted);

    private Task Authorize(AgentCapability capability, string summary, string? details, IReadOnlyList<Connection> targets) =>
        host.AuthorizeAsync(capability, Client, summary, details, targets, Aborted);

    // ---- Looking ---------------------------------------------------------------------------------------------

    [McpServerTool(Name = "list_groups", ReadOnly = true, Idempotent = true), Description("Lists the user's groups of saved PCs, with how many PCs each holds.")]
    public async Task<string> ListGroups()
    {
        await Authorize(AgentCapability.ViewPcs, "List groups");
        var data = host.Library;
        return Serialize(data.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { name = g.Name, pcs = data.Connections.Count(c => c.GroupId == g.Id) })
            .Append(new { name = "(Ungrouped)", pcs = data.Connections.Count(c => data.FindGroup(c.GroupId) is null) }));
    }

    [McpServerTool(Name = "list_pcs", ReadOnly = true, Idempotent = true),
     Description("Lists saved PCs with their address, group, online status (from RDP Hub's regular check) and when they were last connected to.")]
    public async Task<string> ListPcs(
        [Description("Only PCs in this group (name). Omit for all.")] string? group = null,
        [Description("Only PCs whose name, address or group contains all these words.")] string? search = null,
        [Description("Only PCs that answered the last online check.")] bool onlineOnly = false)
    {
        await Authorize(AgentCapability.ViewPcs, "List PCs");
        var data = host.Library;
        var status = host.Status;
        var filter = GroupFilter.All;
        if (group is not null)
        {
            filter = data.FindGroupByName(group) is { } g ? GroupFilter.ForGroup(g.Id)
                : throw new McpException($"There's no group called “{group}”. Call list_groups to see them.");
        }
        var pcs = LibraryQuery.Apply(data, filter, search, SortField.Name, SortDirection.Ascending, DateTimeOffset.UtcNow,
            id => status.TryGetValue(id, out var s) && s.IsOnline);
        return Serialize(pcs.Where(c => !onlineOnly || (status.TryGetValue(c.Id, out var s) && s.IsOnline)).Select(c => new
        {
            id = c.Id,
            name = c.Title,
            address = c.Address,
            protocol = c.IsVnc ? "vnc" : "rdp",
            group = data.FindGroup(c.GroupId)?.Name,
            online = status.TryGetValue(c.Id, out var s) ? s.IsOnline : (bool?)null,
            responseMs = status.TryGetValue(c.Id, out var r) ? r.LatencyMs : null,
            lastConnected = c.LastConnectedAt,
            favorite = c.IsFavorite ? true : (bool?)null,
            signIn = c.Source == ConnectionSource.AddedByAgent ? null
                : c.SignInAtPc ? "the PC's own sign-in screen"
                : data.FindProfile(c.CredentialProfileId) is { SmartCardOnly: true } ? "smart card" : null,
            addedByAgent = c.Source == ConnectionSource.AddedByAgent ? true : (bool?)null,
        }));
    }

    [McpServerTool(Name = "list_signed_in_users", ReadOnly = true), Description("Lists the users signed in to a PC (active and disconnected sessions), with their session ids.")]
    public async Task<string> ListSignedInUsers([Description("PC name or address.")] string pc)
    {
        var target = WindowsOnly(Find(pc));
        await Authorize(AgentCapability.ViewSignedInUsers, $"List signed-in users on {AgentText.Label(target)}", null, target);
        var sessions = await host.ListSessionsAsync(target);
        return Serialize(sessions.Where(s => s.IsUserSession)
            .Select(s => new { sessionId = s.Id, user = s.Account, state = s.Describe(), client = s.ClientName }));
    }

    [McpServerTool(Name = "list_scripts", ReadOnly = true, Idempotent = true),
     Description("Lists the scripts in RDP Hub's script library: the built-in ones with their PowerShell, and the names of the user's own (run them with run_saved_script).")]
    public async Task<string> ListScripts()
    {
        await Authorize(AgentCapability.ViewPcs, "List scripts");
        // The user's own scripts may contain things they wouldn't share, so only their names are listed.
        return Serialize(RemoteScript.BuiltIn.Select(s => new { name = s.Name, builtIn = true, script = (string?)s.Script })
            .Concat(host.Scripts.Select(s => new { name = s.Name, builtIn = false, script = (string?)null })));
    }

    [McpServerTool(Name = "list_open_sessions", ReadOnly = true, Idempotent = true), Description("Lists the sessions (Remote Desktop and VNC) open in RDP Hub's tabs, and which ones another agent is working in.")]
    public async Task<string> ListOpenSessions()
    {
        await Authorize(AgentCapability.ViewPcs, "List open sessions");
        return Serialize(host.OpenSessions.Select(c => new { name = c.Title, address = c.Address, protocol = c.IsVnc ? "vnc" : "rdp",
            inUseByAnotherAgent = host.IsUsedByAnotherAgent(c, Client) ? true : (bool?)null }));
    }

    // ---- Sessions ---------------------------------------------------------------------------------------------

    [McpServerTool(Name = "open_session", OpenWorld = true),
     Description("Opens a Remote Desktop session to a PC in a new RDP Hub tab, in the background: the user's own tab stays in front. If no password is saved the user signs in; once it's signed in (see list_open_sessions), screenshot_session and the keyboard and mouse tools work in it.")]
    public async Task<string> OpenSession([Description("PC name or address.")] string pc)
    {
        var target = Find(pc);
        await Authorize(AgentCapability.OpenSessions, $"Open a session to {AgentText.Label(target)}", null, target);
        return await host.OpenSessionAsync(target);
    }

    // ---- Commands ---------------------------------------------------------------------------------------------

    [McpServerTool(Name = "run_powershell", Destructive = true, OpenWorld = true),
     Description("Runs a PowerShell script on one or more PCs over WinRM and returns each PC's output. Up to 6 PCs run at once; each has 2 minutes.")]
    public async Task<string> RunPowerShell(
        [Description("PC names or addresses.")] string[] pcs,
        [Description("The PowerShell script to run on each PC.")] string script)
    {
        if (string.IsNullOrWhiteSpace(script)) throw new McpException("The script is empty.");
        if (script.Length > MaxScriptChars) throw new McpException($"The script is too long (over {MaxScriptChars} characters).");
        var targets = WindowsOnly(FindAll(pcs));
        var toRun = AgentText.NormalizeLineBreaks(script); // The user approves exactly the text that runs.
        await Authorize(AgentCapability.RunPowerShell, $"Run PowerShell on {AgentText.Names(targets)}", toRun, targets);
        return await RunOnAll(targets, "Run PowerShell", toRun);
    }

    [McpServerTool(Name = "run_saved_script", Destructive = true, OpenWorld = true),
     Description("Runs a script from RDP Hub's script library (see list_scripts) on one or more PCs and returns each PC's output.")]
    public async Task<string> RunSavedScript(
        [Description("PC names or addresses.")] string[] pcs,
        [Description("The script's name, as listed by list_scripts.")] string scriptName)
    {
        var snippet = RemoteScript.BuiltIn.Concat(host.Scripts).FirstOrDefault(s => string.Equals(s.Name, scriptName.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException($"There's no script called “{scriptName}”. Call list_scripts to see them.");
        var targets = WindowsOnly(FindAll(pcs));
        var toRun = AgentText.NormalizeLineBreaks(snippet.Script);
        await Authorize(AgentCapability.RunSavedScripts, $"Run “{snippet.Name}” on {AgentText.Names(targets)}", toRun, targets);
        return await RunOnAll(targets, $"Run “{snippet.Name}”", toRun);
    }

    // ---- Power ------------------------------------------------------------------------------------------------

    [McpServerTool(Name = "restart_pcs", Destructive = true, OpenWorld = true), Description("Restarts one or more PCs, optionally after a delay with a message to signed-in users.")]
    public Task<string> RestartPcs(
        [Description("PC names or addresses.")] string[] pcs,
        [Description("Seconds to wait first (0 = now, up to 86400). Signed-in users see the message during the wait.")] int delaySeconds = 0,
        [Description("Message shown to signed-in users.")] string? message = null,
        [Description("Close apps even if they have unsaved work.")] bool force = false) =>
        Power(PowerActionKind.Restart, pcs, delaySeconds, message, force);

    [McpServerTool(Name = "shut_down_pcs", Destructive = true, OpenWorld = true), Description("Shuts down one or more PCs, optionally after a delay with a message to signed-in users.")]
    public Task<string> ShutDownPcs(
        [Description("PC names or addresses.")] string[] pcs,
        [Description("Seconds to wait first (0 = now, up to 86400).")] int delaySeconds = 0,
        [Description("Message shown to signed-in users.")] string? message = null,
        [Description("Close apps even if they have unsaved work.")] bool force = false) =>
        Power(PowerActionKind.ShutDown, pcs, delaySeconds, message, force);

    [McpServerTool(Name = "cancel_restart_or_shutdown", OpenWorld = true), Description("Cancels a pending restart or shutdown on one or more PCs.")]
    public async Task<string> CancelRestartOrShutdown([Description("PC names or addresses.")] string[] pcs)
    {
        var targets = WindowsOnly(FindAll(pcs));
        await Authorize(AgentCapability.RestartAndShutDown, $"Cancel any pending restart or shutdown on {AgentText.Names(targets)}", null, targets);
        var lines = new List<string>();
        foreach (var target in targets)
        {
            lines.Add(await Attempt(target, "Cancel restart or shutdown", async () => await host.AbortPowerAsync(target) ? "cancelled" : "nothing was scheduled"));
        }
        return string.Join("\n", lines);
    }

    // ---- Users ------------------------------------------------------------------------------------------------

    [McpServerTool(Name = "sign_out_user", Destructive = true, OpenWorld = true),
     Description("Signs a user out of a PC (their apps close). Get the session id from list_signed_in_users.")]
    public async Task<string> SignOutUser([Description("PC name or address.")] string pc, [Description("Session id from list_signed_in_users.")] int sessionId)
    {
        var target = WindowsOnly(Find(pc));
        var session = await Session(target, sessionId);
        await Authorize(AgentCapability.SignOutAndMessage, $"Sign {session.Account} out of {AgentText.Label(target)} (session {sessionId})",
            "Apps open in that session close and unsaved work is lost.", target);
        await Logged($"Sign {session.Account} out of {AgentText.Label(target)}", () => host.SignOutAsync(target, session));
        return $"Signed {session.Account} out of {target.Title}.";
    }

    [McpServerTool(Name = "send_message", OpenWorld = true), Description("Shows a message to a user signed in to a PC.")]
    public async Task<string> SendMessage(
        [Description("PC name or address.")] string pc,
        [Description("Session id from list_signed_in_users.")] int sessionId,
        [Description("The message text.")] string message)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new McpException("The message is empty.");
        message = AgentText.NormalizeLineBreaks(message);
        if (message.Length > 2000) throw new McpException("The message is too long (over 2000 characters).");
        var target = WindowsOnly(Find(pc));
        var session = await Session(target, sessionId);
        await Authorize(AgentCapability.SignOutAndMessage, $"Send a message to {session.Account} on {AgentText.Label(target)}", message, target);
        await Logged($"Send a message to {session.Account} on {AgentText.Label(target)}", () => host.SendMessageAsync(target, session, message));
        return $"Message shown to {session.Account} on {target.Title}.";
    }

    /// <summary>
    /// Refuses VNC PCs (Macs) before anything is asked or run: remote actions use Windows remote administration, so the user
    /// isn't shown an approval for a request that can't work.
    /// </summary>
    private static T WindowsOnly<T>(T targets) where T : class
    {
        var vnc = targets switch
        {
            Connection one => one.IsVnc ? new[] { one } : Array.Empty<Connection>(),
            IEnumerable<Connection> many => many.Where(c => c.IsVnc).ToArray(),
            _ => Array.Empty<Connection>(),
        };
        if (vnc.Length > 0)
        {
            throw new McpException($"{string.Join(", ", vnc.Select(c => c.Title))}: remote actions work only on Windows PCs, and this is a VNC PC " +
                "(for example a Mac). Open a session to it and use the session tools instead.");
        }
        return targets;
    }

    // ---- Wake -------------------------------------------------------------------------------------------------

    [McpServerTool(Name = "wake_pcs", OpenWorld = true),
     Description("Wakes PCs: Hyper-V VMs are started on their host, physical PCs get a Wake-on-LAN packet.")]
    public async Task<string> WakePcs([Description("PC names or addresses.")] string[] pcs)
    {
        var targets = FindAll(pcs);
        await Authorize(AgentCapability.Wake, $"Wake {AgentText.Names(targets)}", null, targets);
        var result = "";
        await Logged($"Wake {AgentText.Names(targets)}", async () => result = await host.WakeAsync(targets), () => result);
        return result;
    }

    // ---- Library ----------------------------------------------------------------------------------------------

    [McpServerTool(Name = "add_pc"),
     Description("Saves a new PC in RDP Hub's library. Until the user edits it in RDP Hub, agent requests on it always ask the user, and RDP Hub only uses a password saved for that PC itself.")]
    public async Task<string> AddPc(
        [Description("PC name or IP address, optionally with :port.")] string address,
        [Description("Display name (optional).")] string? name = null,
        [Description("Existing group name (optional).")] string? group = null,
        [Description("\"rdp\" for Windows Remote Desktop (the default), or \"vnc\" for a Mac's Screen Sharing or another VNC server.")] string? protocol = null)
    {
        var kind = protocol?.Trim().ToLowerInvariant() switch
        {
            null or "" or "rdp" => ConnectionProtocol.Rdp,
            "vnc" => ConnectionProtocol.Vnc,
            _ => throw new McpException($"“{protocol}” isn't a protocol RDP Hub knows: use \"rdp\" or \"vnc\"."),
        };
        var (hostName, port) = HostParsing.SplitHostPort(address.Trim(), Connection.DefaultPortFor(kind));
        if (!RemoteTarget.IsSafeHost(hostName) || port is < 1 or > 65535)
        {
            throw new McpException($"“{address}” isn't a valid PC name or address.");
        }
        if (name?.Trim().Length > MaxNameChars) throw new McpException($"The name is too long (over {MaxNameChars} characters).");
        RequirePlainName(name);
        var groupId = GroupId(group);
        var pc = new Connection
        {
            Host = hostName, Port = port, Protocol = kind, DisplayName = name?.Trim() ?? "", GroupId = groupId, Source = ConnectionSource.AddedByAgent,
        };
        await Authorize(AgentCapability.EditLibrary, $"Add PC {AgentText.Label(pc)}" + (group is null ? "" : $" to “{group}”"), null, pc);
        await host.UpdateLibraryAsync(d => d.WithConnection(pc));
        return $"Saved {pc.Title} ({pc.Address}).";
    }

    [McpServerTool(Name = "move_pc"), Description("Moves a saved PC to another group (or to Ungrouped).")]
    public async Task<string> MovePc([Description("PC name or address.")] string pc, [Description("Group name, or omit for Ungrouped.")] string? group = null)
    {
        var target = Find(pc);
        var groupId = GroupId(group);
        await Authorize(AgentCapability.EditLibrary, $"Move {AgentText.Label(target)} to {group ?? "Ungrouped"}", null, target);
        await host.UpdateLibraryAsync(d => Change(d, target.Id, c => c with { GroupId = groupId }));
        return $"Moved {target.Title} to {group ?? "Ungrouped"}.";
    }

    [McpServerTool(Name = "rename_pc"), Description("Changes a saved PC's display name.")]
    public async Task<string> RenamePc([Description("PC name or address.")] string pc, [Description("New display name.")] string newName)
    {
        var target = Find(pc);
        var name = newName.Trim();
        if (name.Length is 0 or > MaxNameChars) throw new McpException($"The new name must be 1 to {MaxNameChars} characters.");
        RequirePlainName(name);
        await Authorize(AgentCapability.EditLibrary, $"Rename {AgentText.Label(target)} to “{name}”", null, target);
        await host.UpdateLibraryAsync(d => Change(d, target.Id, c => c with { DisplayName = name }));
        return $"Renamed to {name}.";
    }

    [McpServerTool(Name = "create_group"), Description("Creates a new, empty group.")]
    public async Task<string> CreateGroup([Description("Group name.")] string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > MaxNameChars) throw new McpException($"The group name must be 1 to {MaxNameChars} characters.");
        RequirePlainName(trimmed);
        if (host.Library.FindGroupByName(trimmed) is not null) throw new McpException($"A group called “{trimmed}” already exists.");
        await Authorize(AgentCapability.EditLibrary, $"Create group “{trimmed}”");
        await host.UpdateLibraryAsync(d => d.WithGroup(Group.Create(trimmed)));
        return $"Created group {trimmed}.";
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------

    private async Task<string> Power(PowerActionKind kind, string[] pcs, int delaySeconds, string? message, bool force)
    {
        if (delaySeconds is < 0 or > PowerAction.MaxDelaySeconds) throw new McpException("The delay must be 0 to 86400 seconds.");
        if (message is { Length: > 500 }) throw new McpException("The message is too long (over 500 characters).");
        var targets = WindowsOnly(FindAll(pcs));
        var action = new PowerAction(kind, delaySeconds, string.IsNullOrWhiteSpace(message) ? null : AgentText.NormalizeLineBreaks(message.Trim()), force);
        var when = delaySeconds == 0 ? "now" : $"in {TimeSpan.FromSeconds(delaySeconds):g}";
        // What it does comes before the PCs, so a long list of names can't push it out of the summary.
        await Authorize(AgentCapability.RestartAndShutDown, $"{action.Verb} {when}{(force ? ", closing apps with unsaved work" : "")}: {AgentText.Names(targets)}",
            action.Message is null ? null : $"Message to signed-in users: {action.Message}", targets);
        var lines = new List<string>();
        foreach (var target in targets)
        {
            lines.Add(await Attempt(target, action.Verb, async () => { await host.PowerAsync(target, action); return $"{action.Verb.ToLowerInvariant()} accepted"; }));
        }
        return string.Join("\n", lines);
    }

    private async Task<string> RunOnAll(IReadOnlyList<Connection> targets, string what, string script)
    {
        using var gate = new SemaphoreSlim(MaxParallel);
        var results = await Task.WhenAll(targets.Select(async target =>
        {
            await gate.WaitAsync();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Aborted);
                timeout.CancelAfter(PerPcTimeout + TimeSpan.FromSeconds(10));
                try
                {
                    var result = await host.RunPowerShellAsync(target, script, timeout.Token);
                    LogResult(what, $"{AgentText.Label(target)}: {result.Outcome}, {result.Duration.TotalSeconds:0.0} s"); // Not the output: it can be private.
                    var output = result.Output.Length > MaxOutputChars ? result.Output[..MaxOutputChars] + "\n… (output cut short)" : result.Output;
                    return new { pc = target.Title, address = target.Address, outcome = result.Outcome.ToString(), seconds = Math.Round(result.Duration.TotalSeconds, 1), output };
                }
                catch (OperationCanceledException)
                {
                    LogResult(what, $"{AgentText.Label(target)}: stopped before it answered; it may have run in part");
                    throw;
                }
                catch (McpException ex)
                {
                    LogResult(what, $"{AgentText.Label(target)}: not run ({ex.Message})");
                    return new { pc = target.Title, address = target.Address, outcome = "NotRun", seconds = 0.0, output = ex.Message };
                }
            }
            finally
            {
                gate.Release();
            }
        }));
        return Serialize(results);
    }

    /// <summary>Writes what came of an approved request to the agent log, next to the line saying it was approved.</summary>
    private void LogResult(string what, string result) => host.Log(Client, "result", $"{what} | {result}");

    private async Task Logged(string what, Func<Task> action, Func<string>? describe = null)
    {
        try
        {
            await action();
            LogResult(what, describe?.Invoke() ?? "done");
        }
        catch (Exception ex)
        {
            LogResult(what, $"failed ({ex.Message})");
            throw;
        }
    }

    private async Task<string> Attempt(Connection target, string what, Func<Task<string>> action)
    {
        try
        {
            var outcome = await action();
            LogResult(what, $"{AgentText.Label(target)}: {outcome}");
            return $"{target.Title}: {outcome}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogResult(what, $"{AgentText.Label(target)}: failed ({ex.Message})");
            return $"{target.Title}: failed ({ex.Message})";
        }
    }

    private async Task<RemoteSession> Session(Connection target, int sessionId) =>
        (await host.ListSessionsAsync(target)).FirstOrDefault(s => s.Id == sessionId && s.IsUserSession)
            ?? throw new McpException($"{target.Title} has no signed-in user in session {sessionId}. Call list_signed_in_users.");

    /// <summary>Applies a change to the PC as it is now (the user may have edited it while the prompt was open).</summary>
    private static HubData Change(HubData data, Guid id, Func<Connection, Connection> change) =>
        data.Connections.FirstOrDefault(c => c.Id == id) is { } current ? data.WithConnection(change(current)) : data;

    private Connection Find(string reference)
    {
        var (pc, error) = PcLookup.Find(host.Library, reference);
        return pc ?? throw new McpException(error!);
    }

    private IReadOnlyList<Connection> FindAll(string[] references)
    {
        if (references is null || references.Length == 0) throw new McpException("No PCs were named.");
        var (pcs, errors) = PcLookup.FindAll(host.Library, references);
        if (errors.Count > 0) throw new McpException(string.Join(" ", errors));
        return pcs;
    }

    private static void RequirePlainName(string? name)
    {
        if (name is not null && !AgentText.IsPlainName(name.Trim()))
        {
            throw new McpException("The name can't contain line breaks or invisible characters.");
        }
    }

    private Guid? GroupId(string? group) =>
        group is null ? null
            : host.Library.FindGroupByName(group)?.Id ?? throw new McpException($"There's no group called “{group}”. Use create_group first.");

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}
