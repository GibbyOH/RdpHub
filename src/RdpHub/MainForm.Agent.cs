using System.ComponentModel;
using ModelContextProtocol;
using RdpHub.Agent;
using RdpHub.Core.Agent;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.Core.Remote;
using RdpHub.Platform;
using RdpHub.UI;

namespace RdpHub;

/// <summary>
/// The main window's side of the agent (MCP) server: starts and stops it from the settings, and carries out what the
/// tools ask for on the window's own thread, with the user's per-capability permissions and an approval prompt.
/// </summary>
public sealed partial class MainForm : IAgentHost
{
    private const long MaxLogBytes = 1024 * 1024;
    private const int KeptOldLogs = 3;
    private static readonly TimeSpan AgentCommandTimeout = TimeSpan.FromMinutes(2);

    private readonly AgentServer _agentServer = new();
    private readonly SemaphoreSlim _approvalGate = new(1, 1); // One approval prompt at a time.
    private readonly object _logLock = new();
    private const int MaxPendingApprovals = 3;
    private const int HeadlineChars = 160; // When the PCs are listed in full below it.
    private const int MaxWarnedNames = 3;
    private const int WarnedNameChars = 60;
    private const int DenialsBeforeCooldown = 3;
    private static readonly TimeSpan AgentCooldown = TimeSpan.FromMinutes(1);
    private int _pendingApprovals;
    private int _agentDenials;
    private DateTime _agentCooldownUntil;
    // Approvals to see and use an open session last a few minutes (see AgentGrants). Replaced, never changed in place.
    private readonly object _grantsLock = new();
    private AgentGrants _agentGrants = AgentGrants.Empty;
    private readonly SemaphoreSlim _driveGate = new(1, 1);
    // A session that was just moved off screen to be drawn may still be resizing its desktop to the pane.
    private static readonly TimeSpan SessionSettle = TimeSpan.FromMilliseconds(600);

    private string AgentLogPath => Path.Combine(Path.GetDirectoryName(_settingsStore.FilePath)!, "agent-log.txt");

    /// <summary>Starts, restarts or stops the agent server to match the current settings.</summary>
    private async Task ApplyAgentServerAsync()
    {
        try
        {
            await Task.Run(_agentServer.StopAsync);
            if (!_settings.AgentServerEnabled)
            {
                return;
            }
            var token = CredentialStore.ReadAgentToken();
            if (string.IsNullOrEmpty(token))
            {
                token = AgentAccess.NewToken();
                CredentialStore.WriteAgentToken(token);
            }
            var options = new AgentServerOptions(_settings.AgentServerPort, _settings.AgentAllowNetwork, _settings.AgentAllowedNetworks, token);
            await Task.Run(() => _agentServer.StartAsync(options, this));
            var where = options.AllowNetwork ? $"this PC and {string.Join(", ", options.AllowedNetworks)}" : "this PC only";
            SetStatus($"Agent access on: http://localhost:{options.Port}{AgentServer.Path} ({where}).");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        {
            SetStatus($"Agent access couldn't start: {ex.Message}");
            MessageBox.Show(this, $"{ex.Message}\n\nChange the port in File → Agent access, or turn agent access off.", "Agent access",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void StopAgentServer()
    {
        // Kestrel's shutdown mustn't wait on this (UI) thread, so stop it on the thread pool.
        Task.Run(_agentServer.StopAsync).Wait(TimeSpan.FromSeconds(3));
    }

    private void OpenAgentSettings()
    {
        using var dialog = new AgentSettingsDialog(_settings, AgentLogPath);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        var restart = dialog.Result.AgentServerEnabled != _settings.AgentServerEnabled || dialog.Result.AgentServerPort != _settings.AgentServerPort
            || dialog.Result.AgentAllowNetwork != _settings.AgentAllowNetwork
            || !dialog.Result.AgentAllowedNetworks.SequenceEqual(_settings.AgentAllowedNetworks) || dialog.TokenChanged;
        SaveSettings(dialog.Result);
        if (restart)
        {
            _ = ApplyAgentServerAsync();
        }
        if (!_settings.AgentServerEnabled)
        {
            SetStatus("Agent access is off.");
        }
    }

    // ---- IAgentHost ------------------------------------------------------------------------------------------

    HubData IAgentHost.Library => _data;

    IReadOnlyDictionary<Guid, Reachability> IAgentHost.Status => _status;

    IReadOnlyList<CommandSnippet> IAgentHost.Scripts => _settings.CommandSnippets;

    IReadOnlyList<Connection> IAgentHost.OpenSessions =>
        (IReadOnlyList<Connection>)Invoke(() => _sessions.Where(s => s.State != Sessions.SessionState.Disconnected).Select(s => s.Connection).ToArray());

    async Task IAgentHost.AuthorizeAsync(AgentCapability capability, string client, string summary, string? details,
        IReadOnlyList<Connection> targets, CancellationToken cancellationToken)
    {
        var permission = _settings.AgentPermissions.For(capability);
        var label = AgentPermissions.Describe(capability);
        var isSession = AgentPermissions.IsAboutOpenSession(capability);
        // Session requests carry only a fixed note in their details (and any typed text is previewed in the summary),
        // so log just the summary: the note would fill the log, and typed text can be private.
        var what = targets.Count > AgentText.MaxNamedPcs ? $"{summary} | PCs: {string.Join(", ", targets.Select(AgentText.Label))}" : summary;
        var logDetail = details is null || isSession ? what : $"{what} | {Shorten(details, 4000)}";
        if (permission == AgentPermission.Off)
        {
            Log(client, "refused (off)", logDetail);
            throw new McpException($"RDP Hub's settings don't allow agents to {label.ToLowerInvariant()}. " +
                "The user can change this in RDP Hub under File → Agent access.");
        }
        // Checked before any prompt, so the user is never asked about a session that isn't there to approve.
        var sessionId = isSession ? await SignedInSessionIdAsync(targets, client, logDetail) : (Guid?)null;
        // Nor about one another agent is working in.
        if (sessionId is not null && capability != AgentCapability.ViewSessionScreens && IsHeldByAnother(targets[0].Id, client))
        {
            Log(client, "refused (in use)", logDetail);
            RefuseIfHeld(targets[0].Id, client, targets[0].Title);
        }

        // A PC an agent added itself always needs the user's say-so, whatever the setting.
        var agentAdded = targets.Select(Current).Where(c => c?.Source == ConnectionSource.AddedByAgent).Select(c => c!.Title).ToArray();
        if (permission == AgentPermission.Allow && agentAdded.Length == 0)
        {
            Log(client, "allowed", logDetail);
            BeginInvoke(() => SetStatus($"Agent: {AgentText.ForLine(summary)}"));
            return;
        }
        var grantSession = agentAdded.Length == 0 ? sessionId : null;
        if (grantSession is { } grantedId && HasGrant(capability, grantedId, client))
        {
            Log(client, "allowed (approved earlier)", logDetail);
            BeginInvoke(() => SetStatus($"Agent: {AgentText.ForLine(summary)}"));
            return;
        }

        if (DateTime.UtcNow < _agentCooldownUntil)
        {
            Log(client, "refused (cooldown)", logDetail);
            throw new McpException("The user denied several requests in a row, so RDP Hub is ignoring agent requests for a minute.");
        }
        if (Interlocked.Increment(ref _pendingApprovals) > MaxPendingApprovals)
        {
            Interlocked.Decrement(ref _pendingApprovals);
            Log(client, "refused (busy)", logDetail);
            throw new McpException("Too many agent requests are already waiting for the user's approval. Try again after they're answered.");
        }
        try
        {
            await _approvalGate.WaitAsync(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested(); // The agent gave up while waiting: show nothing.
                var warnings = new List<string>();
                if (agentAdded.Length > 0)
                {
                    var added = agentAdded.Length <= MaxWarnedNames
                        ? string.Join(", ", agentAdded.Select(name => AgentText.ForLine(name, WarnedNameChars)))
                        : $"{agentAdded.Length} of these PCs, marked in the list";
                    warnings.Add($"Added by an agent, not by you: {added}. Check the address before approving.");
                }
                if (details is not null && AgentText.HasHiddenCharacters(details) || AgentText.HasHiddenCharacters(summary))
                {
                    warnings.Add("This request contains hidden or direction-changing characters, shown below as [U+…]. Deny it unless you expected that.");
                }
                // With several PCs the summary names a few and the list has every one. Otherwise it's the only place the
                // request is spelled out, so it's shown whole, however long.
                var pcs = targets.Count > 1 ? AgentText.ForTargets(targets) : null;
                var headline = AgentText.ForLine(summary, pcs is null ? int.MaxValue : HeadlineChars);
                var approved = await OnUiAsync(() =>
                {
                    if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                    using var dialog = new AgentApprovalDialog(client, label, headline, pcs,
                        details is null ? null : AgentText.ForBlock(details), details is null ? null : AgentText.Size(details), warnings);
                    return Task.FromResult(dialog.ShowDialog(this) == DialogResult.Yes);
                });
                if (approved && cancellationToken.IsCancellationRequested)
                {
                    Log(client, "approved, not run", logDetail + " (the agent stopped waiting)");
                    throw new OperationCanceledException(cancellationToken);
                }
                Log(client, approved ? "approved" : "denied", logDetail);
                BeginInvoke(() => SetStatus(approved ? $"Agent (approved): {AgentText.ForLine(summary)}" : $"Agent request denied: {AgentText.ForLine(summary)}"));
                _agentDenials = approved ? 0 : _agentDenials + 1;
                if (_agentDenials >= DenialsBeforeCooldown)
                {
                    _agentDenials = 0;
                    _agentCooldownUntil = DateTime.UtcNow + AgentCooldown;
                }
                if (!approved)
                {
                    // Saying no to one request ends whatever this agent was approved for earlier.
                    lock (_grantsLock)
                    {
                        _agentGrants = _agentGrants.WithoutClient(client);
                    }
                    throw new McpException("The user denied this request in RDP Hub.");
                }
                if (grantSession is { } approvedId)
                {
                    lock (_grantsLock)
                    {
                        _agentGrants = _agentGrants.With(capability, approvedId, client, DateTimeOffset.UtcNow);
                    }
                }
            }
            finally
            {
                _approvalGate.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _pendingApprovals);
        }
    }
    Task<CommandResult> IAgentHost.RunPowerShellAsync(Connection pc, string script, CancellationToken cancellationToken)
    {
        RefuseVncForAgents(pc);
        return RemotePowerShell.RunAsync(pc.Host, AgentCredential(pc), script, AgentCommandTimeout, cancellationToken);
    }

    /// <summary>Remote actions use Windows remote administration, so a VNC PC (a Mac) is refused before any account is sent to it.</summary>
    private static void RefuseVncForAgents(Connection pc)
    {
        if (pc.IsVnc)
        {
            throw new McpException($"{pc.Title} is a VNC PC (for example a Mac). Remote actions work only on Windows PCs; " +
                "open a session to it and use the session tools instead.");
        }
    }

    Task<IReadOnlyList<RemoteSession>> IAgentHost.ListSessionsAsync(Connection pc) =>
        Remote(pc, () => RemoteSessions.List(pc.Host));

    Task IAgentHost.PowerAsync(Connection pc, PowerAction action)
    {
        RefuseThisPcForAgents(pc, action.Verb.ToLowerInvariant());
        return Remote(pc, () => { RemotePower.Execute(pc.Host, action); return 0; });
    }

    Task<bool> IAgentHost.AbortPowerAsync(Connection pc) => Remote(pc, () => RemotePower.Abort(pc.Host));

    Task IAgentHost.SignOutAsync(Connection pc, RemoteSession session)
    {
        RefuseThisPcForAgents(pc, "sign out of");
        return Remote(pc, () =>
        {
            EnsureSameSession(pc.Host, session);
            RemoteSessions.SignOut(pc.Host, session.Id);
            return 0;
        });
    }

    Task IAgentHost.SendMessageAsync(Connection pc, RemoteSession session, string message) =>
        Remote(pc, () => { RemoteSessions.SendMessage(pc.Host, session.Id, "Message from RDP Hub", message); return 0; });

    Task<string> IAgentHost.WakeAsync(IReadOnlyList<Connection> pcs) => OnUiAsync(async () =>
    {
        var (done, problems) = await WakeTargetsAsync(pcs.Select(Current).OfType<Connection>().ToArray());
        return string.Join("\n", done.Concat(problems).DefaultIfEmpty("Nothing was woken."));
    });

    Task<string> IAgentHost.OpenSessionAsync(Connection pc) => OnUiAsync(() =>
    {
        ConnectTo(pc, inBackground: true);
        return Task.FromResult($"Opening a session to {pc.Title} in RDP Hub, without switching the user's tab. If no password is saved, the user is asked to sign in.");
    });

    Task<T> IAgentHost.DriveSessionAsync<T>(Connection pc, string client, SessionUse use, Func<ISessionDriver, Task<T>> action,
        CancellationToken cancellationToken) =>
        OnUiAsync(async () =>
        {
            // One agent action at a time, and none while an approval prompt is open: the user is reading it.
            await _driveGate.WaitAsync(cancellationToken);
            try
            {
                await _approvalGate.WaitAsync(cancellationToken);
                _approvalGate.Release();
                var view = SignedInSession(pc)
                    ?? throw new McpException($"There's no signed-in session to {pc.Title} open in RDP Hub. Use open_session, then wait for the user to sign in.");
                BeginTurn(view, client, use);
                _drivenSession = view; // From here, a tab switch or minimize moves it off screen instead of hiding it.
                if (EnsureDrawn(view))
                {
                    await Task.Delay(SessionSettle, cancellationToken);
                }
                if (!ReferenceEquals(SignedInSession(pc), view))
                {
                    throw new McpException($"The session to {pc.Title} closed or reconnected. Take a new screenshot.");
                }
                var result = await action(view);
                EndTurn(view, client, use);
                return result;
            }
            catch (Exception ex) when (ex is not (McpException or OperationCanceledException))
            {
                throw new McpException($"{pc.Title}: {ex.Message}", ex);
            }
            finally
            {
                _drivenSession = null;
                _driveGate.Release();
            }
        });

    private Sessions.SessionView? SignedInSession(Connection pc) =>
        _sessions.FirstOrDefault(s => s.Connection.Id == pc.Id && s.State == Sessions.SessionState.Connected);

    /// <summary>
    /// The signed-in session a session request is about: one PC, with a session open, that isn't this PC itself
    /// (controlling a session to the PC RDP Hub runs on would hand the agent RDP Hub's own settings).
    /// </summary>
    private async Task<Guid> SignedInSessionIdAsync(IReadOnlyList<Connection> targets, string client, string logDetail)
    {
        var pc = targets.Count == 1 ? Current(targets[0]) : null;
        if (pc is null)
        {
            throw new McpException("Name one PC with an open session.");
        }
        if (IsThisPc(pc.Host))
        {
            Log(client, "refused (this PC)", logDetail);
            throw new McpException($"RDP Hub won't let agents see or use a session to the PC it's running on ({pc.Title}).");
        }
        var id = await OnUiAsync(() => Task.FromResult(SignedInSession(pc)?.AgentSessionId));
        return id ?? throw new McpException($"There's no signed-in session to {pc.Title} open in RDP Hub. Use open_session, then wait for the user to sign in.");
    }

    private bool HasGrant(AgentCapability capability, Guid sessionId, string client)
    {
        lock (_grantsLock)
        {
            return _agentGrants.Allows(capability, sessionId, client, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>A closed session's approvals end with it; a new session asks again.</summary>
    private void ForgetAgentGrants(Guid sessionId)
    {
        lock (_grantsLock)
        {
            _agentGrants = _agentGrants.Without(sessionId);
        }
    }

    Task<HubData> IAgentHost.UpdateLibraryAsync(Func<HubData, HubData> change) => OnUiAsync(() =>
    {
        SaveLibrary(change(_data));
        CheckStatusSoon();
        return Task.FromResult(_data);
    });

    void IAgentHost.Log(string client, string tool, string detail) => Log(client, tool, detail);

    // ---- Helpers ---------------------------------------------------------------------------------------------

    /// <summary>Runs on the window's thread and returns its result to the (thread-pool) caller.</summary>
    private Task<T> OnUiAsync<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(async () =>
        {
            try
            {
                done.SetResult(await work());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    /// <summary>A remote-administration call as the PC's saved (or default) account, with failures turned into plain messages for the agent.</summary>
    private Task<T> Remote<T>(Connection pc, Func<T> call) => Task.Run(() =>
    {
        RefuseVncForAgents(pc);
        try
        {
            return NetworkLogon.Run(AgentCredential(pc), call);
        }
        catch (Exception ex) when (ex is Win32Exception or RemoteAccessDeniedException or InvalidOperationException or ArgumentException)
        {
            throw new McpException($"{pc.Title}: {Explain(ex)}.", ex);
        }
    });

    /// <summary>
    /// The account an agent's request uses on a PC: as for the menus, except that a PC an agent added gets only a
    /// password saved for that PC itself. Never the default admin account or the Windows sign-in, which would hand
    /// those credentials to whatever machine the agent named.
    /// </summary>
    private StoredCredential? AgentCredential(Connection pc)
    {
        var current = Current(pc) ?? pc;
        var account = RemoteAccount(current);
        return account.Allowed ? account.Account : throw new McpException(
            $"{current.Title} ({current.Address}) was added by an agent and has no password of its own saved, so RDP Hub won't sign in to it. " +
            "The user can edit it in RDP Hub (or connect once and save its password) to allow this.");
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + $"… ({text.Length} characters)";

    private void RefuseThisPcForAgents(Connection pc, string verb)
    {
        if (IsThisPc(pc.Host))
        {
            throw new McpException($"RDP Hub won't {verb} the PC it's running on ({pc.Title}).");
        }
    }

    /// <summary>Appends one line per agent request to agent-log.txt (kept to about 1 MB, with one older file).</summary>
    private void Log(string client, string outcome, string detail)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {client,-15}  {outcome,-16}  {detail.ReplaceLineEndings(" ")}{Environment.NewLine}";
        lock (_logLock)
        {
            try
            {
                var path = AgentLogPath;
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    for (var i = KeptOldLogs - 1; i >= 1; i--)
                    {
                        var older = Path.ChangeExtension(path, $".{i}.txt");
                        if (File.Exists(older)) File.Move(older, Path.ChangeExtension(path, $".{i + 1}.txt"), overwrite: true);
                    }
                    File.Move(path, Path.ChangeExtension(path, ".1.txt"), overwrite: true);
                }
                File.AppendAllText(path, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never stop the request itself.
            }
        }
    }
}
