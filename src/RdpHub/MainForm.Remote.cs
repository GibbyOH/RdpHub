using System.ComponentModel;
using System.Net;
using RdpHub.Core.Models;
using RdpHub.Core.Remote;
using RdpHub.Platform;
using RdpHub.UI;
using RdpHub.UI.Fluent;

namespace RdpHub;

/// <summary>Remote actions on saved PCs: restart/shut down, signed-in sessions, commands and Wake-on-LAN.</summary>
public sealed partial class MainForm
{
    private const int ErrorNetworkPathNotFound = 53;
    private const int ErrorBadNetName = 67;
    private const int ErrorNoMoreItems = 259;
    private const int ErrorShutdownInProgress = 1115;
    private const int ErrorShutdownScheduled = 1190;
    private const int ErrorRpcUnavailable = 1722;

    private readonly HashSet<Guid> _macLearnAttempted = new();

    private ToolStripMenuItem BuildRemoteMenu()
    {
        var remote = FluentMenu.Item("Remote", Glyph.Remote, (_, _) => { });
        remote.DropDownItems.AddRange(new ToolStripItem[]
        {
            FluentMenu.Item("Restart…", Glyph.Refresh, (_, _) => _ = PowerAsync(PowerActionKind.Restart)),
            FluentMenu.Item("Shut down…", Glyph.Power, (_, _) => _ = PowerAsync(PowerActionKind.ShutDown)),
            FluentMenu.Item("Cancel pending restart or shutdown", Glyph.Cancel, (_, _) => _ = AbortPowerAsync()),
            new ToolStripSeparator(),
            FluentMenu.Item("Signed-in users…", Glyph.People, (_, _) => ShowSessions()),
            FluentMenu.Item("Run command…", Glyph.CommandPrompt, (_, _) => ShowRunCommand()),
            new ToolStripSeparator(),
            FluentMenu.Item("Wake up / start", Glyph.Wake, (_, _) => _ = WakeAsync()),
            FluentMenu.Item("Find MAC addresses for wake-up", Glyph.Network, (_, _) => _ = LearnMacsAsync(SelectedConnections(), explicitRequest: true)),
        });
        FluentMenu.Style(remote.DropDown);
        return remote;
    }

    /// <summary>The PC's credential profile, else its own saved password; null when it has neither.</summary>
    private StoredCredential? SavedCredential(Connection connection) => ProfileCredential(connection) ?? OwnCredential(connection);

    /// <summary>The password saved for this PC alone, or null.</summary>
    private static StoredCredential? OwnCredential(Connection connection)
    {
        try
        {
            return CredentialStore.Read(CredentialKey(connection));
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private static StoredCredential? DefaultCredential()
    {
        try
        {
            return CredentialStore.ReadDefault();
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The PC's profile or own saved account, else the default admin account, else your Windows sign-in (null account).
    /// A PC an agent added gets only its own saved password, and is refused without one (see <see cref="RemoteAccounts"/>).
    /// </summary>
    private RemoteAccountChoice<StoredCredential> RemoteAccount(Connection connection)
    {
        var current = Current(connection) ?? connection;
        return RemoteAccounts.Choose(current, () => SavedCredential(current), DefaultCredential);
    }

    private StoredCredentialLookup CredentialLookup(Connection connection)
    {
        if (SavedCredential(connection) is { } saved)
        {
            return new StoredCredentialLookup(saved, null, IsPcOwn: true);
        }
        if (!RemoteAccount(connection).Allowed)
        {
            return new StoredCredentialLookup(null, "added by an agent with no password of its own saved: only a \"Run as\" account is used on it",
                Refused: true);
        }
        return DefaultCredential() is { } fallback
            ? new StoredCredentialLookup(fallback, $"default account {fallback.UserName}")
            : new StoredCredentialLookup(null, "no saved password for this PC; used your Windows sign-in");
    }

    private void SaveCredentialChoices(Connection? connection, CredentialDialog dialog)
    {
        if (dialog.Credential is not { } credential) return;
        try
        {
            if (dialog.Remember && connection is not null) RememberCredential(connection, credential);
            if (dialog.UseAsDefault) CredentialStore.WriteDefault(credential);
        }
        catch (Win32Exception ex)
        {
            SetStatus($"Couldn't save password: {ex.Message}");
        }
    }

    /// <summary>
    /// Runs a remote operation as the PC's saved account. If the PC refuses access, asks once for other
    /// credentials (optionally saving them) and tries again. Returns false if the user cancelled.
    /// A PC an agent added with no password of its own is asked for up front, so the default admin account and the
    /// Windows sign-in never reach it without the user typing an account for it.
    /// </summary>
    private async Task<(bool Ran, T? Result)> RunRemoteAsync<T>(Connection connection, string what, Func<T> operation)
    {
        var account = RemoteAccount(connection);
        var credential = account.Account;
        if (!account.Allowed)
        {
            credential = AskRemoteCredential(connection, null, $"{connection.Title} was added by an agent, so RDP Hub won't use your default " +
                "admin account or Windows sign-in on it. Enter an administrator account for that PC.");
            if (credential is null) return (false, default);
        }
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var captured = credential;
                return (true, await Task.Run(() => NetworkLogon.Run(captured, operation)));
            }
            catch (RemoteAccessDeniedException) when (attempt == 0 && !IsDisposed)
            {
                credential = AskRemoteCredential(connection, credential, $"{connection.Title} refused access to {what} for " +
                    $"{credential?.UserName ?? "your Windows account"}. Enter an administrator account for that PC.");
                if (credential is null) return (false, default);
            }
        }
    }

    /// <summary>Asks for an account for a remote operation on the PC, saving it if the user chose to. Null if cancelled.</summary>
    private StoredCredential? AskRemoteCredential(Connection connection, StoredCredential? tried, string problem)
    {
        using var dialog = new CredentialDialog(connection, tried?.UserName ?? connection.UserName, problem,
            offerDefault: DefaultCredential() is null, rememberText: RememberText(connection));
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Credential is null)
        {
            return null;
        }
        SaveCredentialChoices(connection, dialog);
        return dialog.Credential;
    }

    private async Task PowerAsync(PowerActionKind kind)
    {
        var targets = WindowsOnly(SelectedConnections(), kind == PowerActionKind.Restart ? "Restart" : "Shut down");
        if (targets.Length == 0 || RefuseThisPc(targets, kind == PowerActionKind.Restart ? "restart" : "shut down")) return;
        var openSessions = _sessions.Count(s => targets.Any(t => t.Id == s.Connection.Id) && s.State != Sessions.SessionState.Disconnected);
        // Show exactly which machines will be hit: the name and the address it resolves to right now.
        SetStatus("Looking up the selected PCs…");
        var labels = await Task.Run(() => targets.Select(t => $"{t.Title}  —  {t.Host}" +
            (LastKnownAddress(t.Host) is { } ip && ip.ToString() != t.Host ? $"  ({ip})" : "")).ToArray());
        using var dialog = new PowerActionDialog(kind, targets, labels, openSessions);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var action = dialog.Result;
        var failures = new List<string>();
        var done = 0;
        foreach (var target in targets)
        {
            SetStatus($"{action.Verb}: sending to {target.Title}…");
            try
            {
                var (ran, _) = await RunRemoteAsync(target, $"{action.Verb.ToLowerInvariant()}", () => { RemotePower.Execute(target.Host, action); return 0; });
                if (ran) done++; else failures.Add($"{target.Title}: cancelled");
            }
            catch (Exception ex) when (ex is Win32Exception or RemoteAccessDeniedException)
            {
                failures.Add($"{target.Title}: {Explain(ex)}");
            }
        }
        var when = action.DelaySeconds == 0 ? "now" : $"in {TimeSpan.FromSeconds(action.DelaySeconds):g}";
        ReportRemote($"{action.Verb} {when}: {done} of {targets.Length} PC(s) accepted.", failures);
    }

    private async Task AbortPowerAsync()
    {
        var targets = WindowsOnly(SelectedConnections(), "Cancel restart");
        if (targets.Length == 0 || RefuseThisPc(targets, "cancel a restart on")) return;
        if (targets.Length > 1 && MessageBox.Show(this,
                $"Cancel any pending restart or shutdown on these {targets.Length} PCs? This also cancels restarts scheduled by others (for example patching).\n\n" +
                string.Join("\n", targets.Select(t => t.Title)), "Cancel restart", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }
        var cancelled = 0;
        var nothing = 0;
        var failures = new List<string>();
        foreach (var target in targets)
        {
            try
            {
                var (ran, aborted) = await RunRemoteAsync(target, "cancel the shutdown", () => RemotePower.Abort(target.Host));
                if (!ran) continue;
                if (aborted) cancelled++; else nothing++;
            }
            catch (Exception ex) when (ex is Win32Exception or RemoteAccessDeniedException)
            {
                failures.Add($"{target.Title}: {Explain(ex)}");
            }
        }
        ReportRemote($"Cancelled {cancelled} pending restart/shutdown(s)" + (nothing > 0 ? $"; {nothing} PC(s) had nothing scheduled." : "."), failures);
    }

    private void ShowSessions()
    {
        var selection = WindowsOnly(SelectedConnections(), "Signed-in users");
        if (selection.Length != 1 || RefuseThisPc(selection, "manage sessions on")) return;
        var target = selection[0];
        var window = new SessionsWindow(target,
            load: () => Friendly(async () =>
            {
                var (ran, list) = await RunRemoteAsync(target, "its session list", () => RemoteSessions.List(target.Host));
                return ran ? list! : throw new InvalidOperationException("Cancelled.");
            }),
            signOut: session => Friendly(async () =>
                (await RunRemoteAsync(target, "sign out", () =>
                {
                    EnsureSameSession(target.Host, session);
                    RemoteSessions.SignOut(target.Host, session.Id);
                    return 0;
                })).Ran),
            message: (session, text) => Friendly(async () =>
                (await RunRemoteAsync(target, "send a message", () =>
                {
                    EnsureSameSession(target.Host, session);
                    RemoteSessions.SendMessage(target.Host, session.Id, "Message from RDP Hub", text);
                    return 0;
                })).Ran));
        window.Show(this);
    }

    private ScriptLibraryWindow? _scriptLibrary;

    /// <summary>One Script library window; opening it again brings the existing one forward.</summary>
    private void ShowScriptLibrary()
    {
        if (_scriptLibrary is { IsDisposed: false })
        {
            _scriptLibrary.Activate();
            return;
        }
        _scriptLibrary = new ScriptLibraryWindow(
            mine: () => _settings.CommandSnippets,
            saveMine: scripts => SaveSettings(_settings with { CommandSnippets = scripts }),
            run: script =>
            {
                using var picker = new PcPickerDialog(_data.Connections, _data.Groups, SelectedConnections().Select(c => c.Id));
                if (picker.ShowDialog(_scriptLibrary) == DialogResult.OK)
                {
                    ShowRunCommand(script, picker.Selected);
                }
            });
        _scriptLibrary.Show(this);
    }

    /// <summary>"Save as snippet" from Run command: same name replaces your own script; built-in names are refused.</summary>
    private string? SaveSnippetFromRunCommand(CommandSnippet snippet)
    {
        var existing = _settings.CommandSnippets.FirstOrDefault(s => string.Equals(s.Name, snippet.Name.Trim(), StringComparison.OrdinalIgnoreCase))?.Name;
        var error = ScriptLibrary.Validate(snippet.Name, snippet.Script, _settings.CommandSnippets, RemoteScript.BuiltIn, existing);
        if (error is null)
        {
            SaveSettings(_settings with { CommandSnippets = ScriptLibrary.Save(_settings.CommandSnippets, existing, snippet) });
        }
        return error;
    }

    /// <param name="chosen">PCs picked in the Script library; otherwise the open session's PC or the selection on Home.</param>
    private void ShowRunCommand(string? initialScript = null, IReadOnlyList<Core.Models.Connection>? chosen = null)
    {
        var targets = WindowsOnly(chosen ?? SelectedConnections(), "Run command");
        if (targets.Length == 0) return;
        var window = new RunCommandWindow(targets, CredentialLookup,
            snippets: () => RemoteScript.BuiltIn.Concat(_settings.CommandSnippets).ToArray(),
            saveSnippet: SaveSnippetFromRunCommand,
            initialScript: initialScript,
            askForCredential: missing =>
            {
                var note = missing == 0
                    ? "Account to use in this window on PCs that have no password of their own saved."
                    : $"{missing} of the selected PC(s) have no saved password RDP Hub will use on them. Enter an administrator " +
                      "account for them, or cancel to try your Windows sign-in (never used on PCs an agent added).";
                using var dialog = new CredentialDialog("Run as", targets[0].UserName ?? LastUserName(), note, "Use this account",
                    offerRemember: false, offerDefault: true, defaultChecked: true);
                if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                SaveCredentialChoices(null, dialog);
                return dialog.Credential;
            });
        window.Show(this);
    }

    /// <summary>
    /// Records MAC addresses so offline PCs can be woken later: free via ARP for PCs on this PC's subnet,
    /// otherwise by asking the PC over WinRM. In the background, WinRM is only used once an admin account is
    /// saved, one PC at a time, once per PC per run. A PC an agent added is only asked with its own saved password,
    /// even when the user asks from the menu.
    /// </summary>
    private async Task LearnMacsAsync(IEnumerable<Connection> candidates, bool explicitRequest)
    {
        var targets = candidates.Where(c => explicitRequest || (c.MacAddress is null && _macLearnAttempted.Add(c.Id))).ToArray();
        if (targets.Length == 0) return;
        var learned = new Dictionary<Guid, (string Host, string Mac)>();
        var failed = new List<string>();
        foreach (var target in targets)
        {
            var address = await Task.Run(() => LastKnownAddress(target.Host));
            var mac = address is null ? null : await Task.Run(() => WakeOnLan.LearnFromArp(address));
            var account = RemoteAccount(target);
            // Asking the PC itself uses Windows PowerShell remoting, so a VNC PC (a Mac) is only looked up in this PC's ARP table.
            if (mac is null && address is not null && !target.IsVnc && account.Allowed && (explicitRequest || account.Account is not null))
            {
                var result = await RemotePowerShell.RunAsync(target.Host, account.Account, RemoteScript.MacQuery, TimeSpan.FromSeconds(45), CancellationToken.None);
                var adapters = RemoteScript.ParseMacQuery(result.Output);
                // Only trust the adapter that actually carries the address we reach the PC on.
                mac = adapters.FirstOrDefault(a => a.Ips.Contains(address.ToString())).Mac;
            }
            if (mac is not null) learned[target.Id] = (target.Host, mac);
            else if (explicitRequest)
            {
                failed.Add(account.Allowed
                    ? $"{target.Title}: not found (the PC must be online, and WinRM reachable if it's on another subnet)"
                    : $"{target.Title}: not found on this subnet, and it was added by an agent with no password of its own saved " +
                      "(edit it, or save its password, to let RDP Hub ask it)");
            }
        }
        if (IsDisposed) return;
        if (learned.Count > 0)
        {
            SaveLibrary(learned.Aggregate(_data, (data, kv) =>
                // Not if it was pointed at another machine meanwhile: this is the old one's MAC.
                data.Connections.FirstOrDefault(c => c.Id == kv.Key && WakeDetails.IsSameMachine(c.Host, kv.Value.Host)) is { } c
                    ? data.WithConnection(c with { MacAddress = kv.Value.Mac })
                    : data));
        }
        if (explicitRequest)
        {
            ReportRemote($"Found MAC addresses for {learned.Count} of {targets.Length} PC(s).", failed);
        }
    }

    /// <summary>Session ids are reused, so confirm the id still belongs to the same account before acting on it.</summary>
    private static void EnsureSameSession(string host, RemoteSession expected)
    {
        var now = RemoteSessions.List(host).FirstOrDefault(s => s.Id == expected.Id);
        if (now is null || !string.Equals(now.Account, expected.Account, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{expected.Account} is no longer in session {expected.Id}. Refresh the list and try again.");
        }
    }

    /// <summary>Remote restarts and sign-outs are never sent to this PC itself (localhost, its name or its addresses).</summary>
    private bool RefuseThisPc(IReadOnlyList<Connection> targets, string verb)
    {
        var local = targets.Where(t => IsThisPc(t.Host)).ToArray();
        if (local.Length == 0) return false;
        MessageBox.Show(this, $"RDP Hub won't {verb} this computer remotely: {string.Join(", ", local.Select(t => t.Title))} points at the PC you're using.",
            "Remote action", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }

    private static bool IsThisPc(string host)
    {
        var name = host.Trim().TrimEnd('.');
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(Environment.MachineName + ".", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var address = LastKnownAddress(name);
        return address is not null && (IPAddress.IsLoopback(address) || Core.Networking.LocalSubnets.LocalAddresses().Contains(address));
    }

    private static IPAddress? LastKnownAddress(string host)
    {
        if (IPAddress.TryParse(host, out var ip)) return ip;
        try
        {
            return Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
        }
        catch (System.Net.Sockets.SocketException)
        {
            return null;
        }
    }

    private void ReportRemote(string summary, IReadOnlyList<string> failures)
    {
        SetStatus(failures.Count == 0 ? summary : $"{summary} {failures.Count} problem(s).");
        if (failures.Count > 0 && !IsDisposed)
        {
            MessageBox.Show(this, summary + "\n\n" + string.Join("\n", failures), "Remote action", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Turns Win32 failures into plain-language messages for windows that show exception text.</summary>
    private static async Task<T> Friendly<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (Exception ex) when (ex is Win32Exception or RemoteAccessDeniedException)
        {
            throw new InvalidOperationException(char.ToUpperInvariant(Explain(ex)[0]) + Explain(ex)[1..] + ".", ex);
        }
    }

    /// <summary>Plain-language reasons for the usual remote-administration failures.</summary>
    private static string Explain(Exception ex) => ex switch
    {
        RemoteAccessDeniedException => "access denied — the account must be an administrator on that PC",
        Win32Exception { NativeErrorCode: ErrorNetworkPathNotFound or ErrorBadNetName } =>
            "can't reach it — the PC is off, or File and Printer Sharing (TCP 445) is blocked",
        Win32Exception { NativeErrorCode: ErrorRpcUnavailable } => "the remote management service isn't reachable (RPC unavailable; check its firewall)",
        Win32Exception { NativeErrorCode: ErrorShutdownInProgress or ErrorShutdownScheduled } => "a restart or shutdown is already in progress",
        Win32Exception { NativeErrorCode: ErrorNoMoreItems } => "the PC didn't return its sessions — usually access or firewall (TCP 445)",
        _ => ex.Message,
    };
}
