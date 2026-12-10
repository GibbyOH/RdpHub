using System.ComponentModel;
using RdpHub.Core.Remote;
using RdpHub.Platform;
using RdpHub.Sessions;
using RdpHub.UI;

namespace RdpHub;

/// <summary>
/// Signing out of open sessions: ends the remote Windows session (its apps close), where Disconnect leaves it
/// running. Used by the Session menu (one or all) and when quitting.
/// </summary>
public sealed partial class MainForm
{
    private readonly HashSet<Guid> _signingOut = new();
    private bool _quitConfirmed;

    /// <summary>Open RDP tabs that are signed in, so there is a Windows session to sign out of (a VNC session has none).</summary>
    private SessionView[] SignedInSessions() =>
        _sessions.Where(s => s.State == SessionState.Connected && !s.Connection.IsVnc).ToArray();

    private async Task SignOutOfSessionAsync(SessionView view)
    {
        var target = view.Connection;
        if (target.IsVnc)
        {
            SetStatus($"{target.Title} is a VNC session: sign out on the Mac itself (Apple menu → Log Out), or use Disconnect.");
            return;
        }
        if (view.State != SessionState.Connected)
        {
            SetStatus($"{target.Title} isn't signed in, so there's nothing to sign out of.");
            return;
        }
        // A smart card tab's account is only known after looking it up, so it's confirmed then, by name.
        if (view.SignedInAs is null)
        {
            var failures = await SignOutAllAsync(new[] { view }, confirmCardAccount: true);
            ReportSignOuts(failures.Where(f => !f.EndsWith(": cancelled", StringComparison.Ordinal)).ToList()); // "No" isn't a problem.
            return;
        }
        var prompt = $"Sign out of {target.Title}?\n\nApps open in that session close and unsaved work is lost. " +
            "To leave them running, use Disconnect instead.";
        if (MessageBox.Show(this, prompt, "Sign out", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
            == DialogResult.Yes)
        {
            ReportSignOuts(await SignOutAllAsync(new[] { view }));
        }
    }

    private async Task SignOutOfAllSessionsAsync()
    {
        var views = SignedInSessions();
        if (views.Length == 0)
        {
            SetStatus("No signed-in sessions to sign out of.");
            return;
        }
        var prompt = $"Sign out of all {views.Length} open session(s)?\n\n" + string.Join("\n", views.Select(v => v.Connection.Title)) +
            "\n\nApps open in those sessions close and unsaved work is lost. To leave them running, use Disconnect all instead.";
        if (MessageBox.Show(this, prompt, "Sign out of all", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
            == DialogResult.Yes)
        {
            ReportSignOuts(await SignOutAllAsync(views));
        }
    }

    private void DisconnectAllSessions()
    {
        var live = _sessions.Count(s => s.State != SessionState.Disconnected);
        DisconnectAll();
        SetStatus(live == 0 ? "No open sessions." : $"Disconnected {live} session(s); they keep running on their PCs.");
    }

    /// <summary>Quitting with open sessions: disconnect them all, sign out of them all, or stay.</summary>
    private void OnClosingWithSessions(FormClosingEventArgs e)
    {
        var live = _sessions.Where(s => s.State != SessionState.Disconnected).ToArray();
        if (_quitConfirmed || live.Length == 0 || e.CloseReason != CloseReason.UserClosing)
        {
            return;
        }
        if (_signingOut.Count > 0)
        {
            e.Cancel = true;
            SetStatus("Still signing out… RDP Hub closes when that finishes.");
            return;
        }
        using var dialog = new QuitDialog(live.Select(s => s.Connection.Title).ToArray());
        switch (dialog.ShowDialog(this))
        {
            case DialogResult.OK:
                return; // Disconnect all: the normal close path below does that.
            case DialogResult.Yes:
                e.Cancel = true;
                _ = SignOutAllThenQuitAsync();
                return;
            default:
                e.Cancel = true;
                return;
        }
    }

    private async Task SignOutAllThenQuitAsync()
    {
        var failures = await SignOutAllAsync(SignedInSessions());
        if (IsDisposed)
        {
            return;
        }
        if (failures.Count > 0)
        {
            var prompt = "These sessions couldn't be signed out:\n\n" + string.Join("\n", failures) +
                "\n\nQuit anyway? They'll be disconnected and keep running.";
            if (MessageBox.Show(this, prompt, "Quit RDP Hub", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }
        }
        _quitConfirmed = true;
        Close();
    }

    private void ReportSignOuts(IReadOnlyList<string> failures)
    {
        if (failures.Count > 0)
        {
            ReportRemote("Some sessions couldn't be signed out. You can still sign out from the Start menu inside them.", failures);
        }
    }

    /// <summary>Signs out of each session in turn (one at a time, so any password prompt is about one PC). Returns the failures.</summary>
    private async Task<IReadOnlyList<string>> SignOutAllAsync(IReadOnlyList<SessionView> views, bool confirmCardAccount = false)
    {
        var failures = new List<string>();
        var done = 0;
        foreach (var view in views)
        {
            var target = view.Connection;
            if (_signingOut.Contains(target.Id) || RefuseThisPc(new[] { target }, "sign out of"))
            {
                continue;
            }
            SetStatus($"Signing out of {target.Title}…");
            _signingOut.Add(target.Id);
            try
            {
                if (await SignOutAsync(view, view.SignedInAs, confirmCardAccount)) done++;
                else failures.Add($"{target.Title}: cancelled");
            }
            catch (Exception ex) when (ex is Win32Exception or RemoteAccessDeniedException or InvalidOperationException or ArgumentException)
            {
                failures.Add($"{target.Title}: {Explain(ex)}");
            }
            finally
            {
                _signingOut.Remove(target.Id);
            }
        }
        // Each server ends its connection once the sign-out finishes, which closes the tab.
        SetStatus($"Signed out of {done} session(s)." + (failures.Count > 0 ? $" {failures.Count} problem(s)." : ""));
        return failures;
    }

    /// <summary>
    /// Ends the Windows session this tab is signed in to. Tries the session's own account first, then the usual
    /// admin fallbacks (asking for an account if the PC refuses). False if the user cancelled.
    /// A smart card tab has no known account, so its session is looked up first (the only live one opened from this PC)
    /// and, when <paramref name="confirmCardAccount"/> is set, the user confirms the account it found before anything ends.
    /// </summary>
    private async Task<bool> SignOutAsync(SessionView view, StoredCredential? account, bool confirmCardAccount)
    {
        var target = view.Connection;
        if (account is null)
        {
            return await SignOutCardSessionAsync(target, confirmCardAccount);
        }
        int SignOut()
        {
            var session = RemoteSession.FindOwn(RemoteSessions.List(target.Host), account.UserName, Environment.MachineName)
                ?? throw new InvalidOperationException($"couldn't tell which session on {target.Title} is {account.UserName}'s");
            RemoteSessions.SignOut(target.Host, session.Id);
            return 0;
        }
        try
        {
            await Task.Run(() => NetworkLogon.Run(account, SignOut));
            return true;
        }
        catch (RemoteAccessDeniedException)
        {
            return (await RunRemoteAsync(target, "sign out", SignOut)).Ran;
        }
    }

    private async Task<bool> SignOutCardSessionAsync(Core.Models.Connection target, bool confirm)
    {
        var (found, session) = await RunRemoteAsync(target, "its session list",
            () => RemoteSession.FindOwn(RemoteSessions.List(target.Host), userName: null, Environment.MachineName));
        if (!found)
        {
            return false;
        }
        if (session is null)
        {
            throw new InvalidOperationException($"couldn't tell which session on {target.Title} is yours (none or more than one is open from this PC)");
        }
        if (confirm)
        {
            var prompt = $"Sign out {session.Account} from {target.Title}?\n\nApps open in that session close and unsaved work is lost. " +
                "To leave them running, use Disconnect instead.";
            if (MessageBox.Show(this, prompt, "Sign out", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes)
            {
                return false;
            }
        }
        var (ran, _) = await RunRemoteAsync(target, "sign out", () =>
        {
            EnsureSameSession(target.Host, session); // Session ids are reused; make sure it's still the same account.
            RemoteSessions.SignOut(target.Host, session.Id);
            return 0;
        });
        if (ran)
        {
            SetStatus($"Signed out {session.Account} from {target.Title}.");
        }
        return ran;
    }
}
