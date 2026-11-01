using RdpHub.Core.Models;
using RdpHub.Core.Remote;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>Confirms a restart or shutdown: when, what to tell signed-in users, and whether to force apps closed.</summary>
public sealed class PowerActionDialog : DialogBase
{
    private static readonly (string Label, int Seconds)[] Delays =
    {
        ("Now", 0), ("In 1 minute", 60), ("In 5 minutes", 300), ("In 15 minutes", 900), ("In 1 hour", 3600),
    };

    private readonly PowerActionKind _kind;
    private readonly FluentDropDown _when;
    private readonly FluentTextBox _message;
    private readonly FluentCheckBox _force;

    /// <param name="targetLabels">Every PC that will be affected, with the address its name resolves to.</param>
    public PowerActionDialog(PowerActionKind kind, IReadOnlyList<Connection> targets, IReadOnlyList<string> targetLabels, int openSessions)
        : base(Title(kind, targets), kind == PowerActionKind.Restart ? "Restart" : "Shut down")
    {
        _kind = kind;
        AddNote(string.Join(Environment.NewLine, targetLabels));
        if (openSessions > 0)
        {
            AddNote($"You have {openSessions} RDP Hub session(s) open to {(targets.Count == 1 ? "this PC" : "these PCs")}; they'll disconnect.");
        }
        if (kind == PowerActionKind.ShutDown)
        {
            AddNote("A PC that's shut down remotely stays off until someone powers it on (or Wake-on-LAN, if it supports it).");
        }

        _when = AddField("When", new FluentDropDown());
        _when.SetItems(Delays.Select(d => d.Label), 0);
        _message = AddField("Message for signed-in users", new FluentTextBox { PlaceholderText = "Optional; shown during the countdown" });
        _force = AddField("", new FluentCheckBox { Text = "Close apps without waiting (unsaved work is lost)", Checked = false });
        AddNote("Without this, an app that refuses to close can block the " + (kind == PowerActionKind.Restart ? "restart." : "shutdown."));
    }

    public PowerAction Result { get; private set; } = new(PowerActionKind.Restart, 0, null, false);

    protected override string? ValidateInput()
    {
        var delay = Delays[Math.Max(0, _when.SelectedIndex)].Seconds;
        if (delay == 0 && _message.Text.Trim().Length > 0)
        {
            return "Windows only shows a message during a countdown. Pick a delay, or clear the message.";
        }
        Result = new PowerAction(_kind, delay, string.IsNullOrWhiteSpace(_message.Text) ? null : _message.Text.Trim(), _force.Checked);
        return null;
    }

    private static string Title(PowerActionKind kind, IReadOnlyList<Connection> targets)
    {
        var verb = kind == PowerActionKind.Restart ? "Restart" : "Shut down";
        return targets.Count == 1 ? $"{verb} {targets[0].Title}?" : $"{verb} {targets.Count} PCs?";
    }
}

/// <summary>Base for the remote tool windows: themed, resizable, with a footer row of buttons.</summary>
public abstract class ToolWindow : Form
{
    protected ToolWindow(string title, Size sizeDip)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowInTaskbar = false;
        MinimizeBox = false;
        Font = Ui.Body;
        BackColor = Ui.P.Layer;
        ForeColor = Ui.P.Text;
        Size = new Size(Ui.Scale(this, sizeDip.Width), Ui.Scale(this, sizeDip.Height));
        MinimumSize = new Size(Ui.Scale(this, 520), Ui.Scale(this, 360));
        Padding = new Padding(Ui.Scale(this, 20));
        Icon = AppIcon.Create();
        ThemeManager.ApplyWindowChrome(this);
    }

    protected static Font Mono { get; } = new(
        new System.Drawing.Text.InstalledFontCollection().Families.Any(f => f.Name == "Cascadia Mono") ? "Cascadia Mono" : "Consolas", 9.5f);

    protected Label Heading(string text) => new()
    {
        Text = text,
        Font = Ui.Subtitle,
        ForeColor = Ui.P.Text,
        AutoSize = true,
        Dock = DockStyle.Top,
        Padding = new Padding(0, 0, 0, Ui.Scale(this, 8)),
    };

    protected Label Note(string text)
    {
        var label = new Label
        {
            Text = text,
            ForeColor = Ui.P.TextSecondary,
            AutoSize = true,
            Dock = DockStyle.Top,
            Padding = new Padding(0, 0, 0, Ui.Scale(this, 8)),
        };
        void Fit() => label.MaximumSize = new Size(Math.Max(100, ClientSize.Width - Padding.Horizontal), 0);
        Fit();
        Resize += (_, _) => Fit();
        return label;
    }

    protected FlowLayoutPanel ButtonRow(params Control[] buttons)
    {
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            WrapContents = false,
            Padding = new Padding(0, Ui.Scale(this, 12), 0, 0),
            BackColor = Ui.P.Layer,
        };
        foreach (var button in buttons)
        {
            button.Margin = new Padding(0, 0, Ui.Scale(this, 8), 0);
            row.Controls.Add(button);
        }
        return row;
    }

    protected TextBox OutputBox() => new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Font = Mono,
        BorderStyle = BorderStyle.None,
        BackColor = Ui.P.Card,
        ForeColor = Ui.P.Text,
        Dock = DockStyle.Fill,
    };
}

/// <summary>Who is signed in to a PC, with sign-out and message actions.</summary>
public sealed class SessionsWindow : ToolWindow
{
    private readonly Func<Task<IReadOnlyList<RemoteSession>>> _load;
    private readonly Func<RemoteSession, Task<bool>> _signOut;
    private readonly Func<RemoteSession, string, Task<bool>> _message;
    private readonly ListBox _list;
    private readonly Label _status;
    private readonly FluentButton _signOutButton;
    private readonly FluentButton _messageButton;
    private IReadOnlyList<RemoteSession> _sessions = Array.Empty<RemoteSession>();

    public SessionsWindow(Connection connection, Func<Task<IReadOnlyList<RemoteSession>>> load,
        Func<RemoteSession, Task<bool>> signOut, Func<RemoteSession, string, Task<bool>> message)
        : base($"Signed-in users · {connection.Title}", new Size(620, 460))
    {
        _load = load;
        _signOut = signOut;
        _message = message;

        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = Ui.Scale(this, 48),
            IntegralHeight = false,
            BackColor = Ui.P.Card,
        };
        _list.DrawItem += DrawSession;
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        ThemeManager.ApplyControlTheme(_list);

        _status = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Ui.P.TextSecondary, Padding = new Padding(0, Ui.Scale(this, 8), 0, 0) };
        var refresh = FluentButton.Create("Refresh", Glyph.Refresh, async (_, _) => await LoadAsync());
        _messageButton = FluentButton.Create("Send message…", Glyph.Message, async (_, _) => await SendMessageAsync());
        _signOutButton = FluentButton.Create("Sign out…", Glyph.SignOut, async (_, _) => await SignOutAsync());
        var close = FluentButton.Create("Close", null, (_, _) => Close());

        Controls.Add(_list);
        Controls.Add(_status);
        Controls.Add(ButtonRow(refresh, _messageButton, _signOutButton, close));
        Controls.Add(Note($"{connection.Address}. Disconnected sessions keep their apps running until they're signed out."));
        Controls.Add(Heading("Signed-in users"));
        Shown += async (_, _) => await LoadAsync();
        UpdateButtons();
    }

    private RemoteSession? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _sessions.Count ? _sessions[_list.SelectedIndex] : null;

    private async Task LoadAsync()
    {
        _status.Text = "Loading…";
        try
        {
            _sessions = (await _load()).Where(s => s.IsUserSession).ToArray();
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var session in _sessions) _list.Items.Add(session);
            _list.EndUpdate();
            _status.Text = _sessions.Count == 0 ? "Nobody is signed in." : $"{_sessions.Count} session(s).";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _status.Text = ex.Message;
        }
        UpdateButtons();
    }

    private async Task SignOutAsync()
    {
        if (Selected is not { } session) return;
        var prompt = $"Sign out {session.Account}? Any unsaved work in that session is lost.";
        if (MessageBox.Show(this, prompt, "Sign out", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        await RunAsync(() => _signOut(session), $"Signed out {session.Account}.");
        await LoadAsync();
    }

    private async Task SendMessageAsync()
    {
        if (Selected is not { } session) return;
        using var prompt = new TextPromptDialog($"Message to {session.Account}", "Message", "", "Send");
        if (prompt.ShowDialog(this) != DialogResult.OK) return;
        await RunAsync(() => _message(session, prompt.Value), $"Message sent to {session.Account}.");
    }

    private async Task RunAsync(Func<Task<bool>> action, string done)
    {
        _status.Text = "Working…";
        try
        {
            _status.Text = await action() ? done : "Cancelled.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _status.Text = ex.Message;
        }
    }

    private void UpdateButtons() => _signOutButton.Enabled = _messageButton.Enabled = Selected is not null;

    private void DrawSession(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _sessions.Count) return;
        var p = Ui.P;
        var s = _sessions[e.Index];
        var selected = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? Ui.Blend(p.AccentSoft, p.Card) : p.Card))
        {
            e.Graphics.FillRectangle(back, e.Bounds);
        }
        var pad = Ui.Scale(this, 14);
        var dot = Ui.Scale(this, 8);
        var color = s.State == SessionConnectState.Active ? p.Success : p.Offline;
        Ui.FillCircle(e.Graphics, new Rectangle(e.Bounds.X + pad, e.Bounds.Y + (e.Bounds.Height - dot) / 2, dot, dot), color);
        var x = e.Bounds.X + pad + dot + Ui.Scale(this, 12);
        Ui.DrawText(e.Graphics, s.Account, Ui.BodyStrong, new Rectangle(x, e.Bounds.Y + Ui.Scale(this, 4), e.Bounds.Width / 2, Ui.Scale(this, 22)), p.Text);
        Ui.DrawText(e.Graphics, $"{s.Describe()} · session {s.Id}" + (s.StationName.Length > 0 ? $" · {s.StationName}" : ""), Ui.Caption,
            new Rectangle(x, e.Bounds.Y + Ui.Scale(this, 25), e.Bounds.Width - x, Ui.Scale(this, 18)), p.TextSecondary);
    }
}

/// <summary>Runs a PowerShell command on one or more PCs and shows each PC's output as it arrives.</summary>
public sealed class RunCommandWindow : ToolWindow
{
    private const int MaxParallel = 6;
    private static readonly TimeSpan PerPcTimeout = TimeSpan.FromMinutes(2);

    private readonly IReadOnlyList<Connection> _targets;
    private readonly Func<Connection, StoredCredentialLookup> _credentials;
    private readonly Func<IReadOnlyList<CommandSnippet>> _snippets;
    private readonly Func<int, Platform.StoredCredential?> _askForCredential;
    private Platform.StoredCredential? _runAs;
    private FluentButton _runAsButton = null!;
    private bool _askedForMissing;
    private string? _loadedSnippet;

    private static readonly System.Text.RegularExpressions.Regex Destructive = new(
        @"\b(Restart-Computer|Stop-Computer|Remove-|Format-Volume|Clear-Disk|Disable-|Stop-Service|shutdown(\.exe)?\b|Set-ExecutionPolicy)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private readonly Func<CommandSnippet, string?> _saveSnippet;
    private readonly FluentDropDown _snippetPicker;
    private readonly FluentTextBox _script;
    private readonly TextBox _output;
    private readonly FluentButton _run;
    private readonly FluentButton _stop;
    private readonly Label _status;
    private CancellationTokenSource? _running;

    public RunCommandWindow(IReadOnlyList<Connection> targets, Func<Connection, StoredCredentialLookup> credentials,
        Func<IReadOnlyList<CommandSnippet>> snippets, Func<CommandSnippet, string?> saveSnippet, Func<int, Platform.StoredCredential?> askForCredential,
        string? initialScript = null)
        : base(targets.Count == 1 ? $"Run command · {targets[0].Title}" : $"Run command · {targets.Count} PCs", new Size(900, 680))
    {
        _targets = targets;
        _credentials = credentials;
        _snippets = snippets;
        _saveSnippet = saveSnippet;
        _askForCredential = askForCredential;

        _snippetPicker = new FluentDropDown { Width = Ui.Scale(this, 320) };
        RefreshSnippets(0);
        _snippetPicker.SelectedIndexChanged += (_, _) =>
        {
            var all = _snippets();
            if (_snippetPicker.SelectedIndex <= 0) return;
            // Don't silently throw away a script the user typed or edited.
            var current = _script!.Text.Trim();
            if (current.Length > 0 && current != _loadedSnippet
                && MessageBox.Show(this, "Replace the script you've written with this snippet?", "Run command",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }
            _script.Text = all[_snippetPicker.SelectedIndex - 1].Script.Replace("\n", Environment.NewLine);
            _loadedSnippet = _script.Text.Trim();
        };
        var saveButton = FluentButton.Create("Save as snippet…", Glyph.Save, (_, _) => SaveSnippet(), ButtonKind.Subtle);
        var clearScript = FluentButton.Create("Clear script", Glyph.Delete, (_, _) => ClearScript(), ButtonKind.Subtle,
            "Empty the script box (the output below is kept)");
        var pickerRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, BackColor = Ui.P.Layer, Padding = new Padding(0, 0, 0, Ui.Scale(this, 8)) };
        pickerRow.Controls.Add(_snippetPicker);
        pickerRow.Controls.Add(saveButton);
        pickerRow.Controls.Add(clearScript);

        _script = new FluentTextBox { Dock = DockStyle.Top, PlaceholderText = "PowerShell to run on each PC, e.g. Get-Service Spooler" };
        _script.MakeMultiline(150);
        _script.Inner.Font = Mono;
        _script.Inner.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && e.Control) { e.SuppressKeyPress = true; _ = RunAsync(); }
        };

        if (initialScript is not null)
        {
            _script.Text = initialScript.Replace("\n", Environment.NewLine);
            _loadedSnippet = _script.Text.Trim();
        }

        _output = OutputBox();
        var outputFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Ui.P.Stroke, Margin = Padding.Empty };
        outputFrame.Controls.Add(_output);
        var spacer = new Panel { Dock = DockStyle.Top, Height = Ui.Scale(this, 12), BackColor = Ui.P.Layer };

        _run = FluentButton.Create("Run  (Ctrl+Enter)", Glyph.Play, async (_, _) => await RunAsync(), ButtonKind.Accent);
        _stop = FluentButton.Create("Stop", Glyph.Cancel, (_, _) => _running?.Cancel());
        _stop.Enabled = false;
        var copy = FluentButton.Create("Copy output", Glyph.Copy, (_, _) => { if (_output.TextLength > 0) Clipboard.SetText(_output.Text); });
        var clear = FluentButton.Create("Clear output", null, (_, _) => _output.Clear(), ButtonKind.Subtle);
        _runAsButton = FluentButton.Create("Run as…", Glyph.People, (_, _) => AskRunAs(0), ButtonKind.Subtle,
            "Account to use on PCs that have no password of their own saved (instead of the default admin account)");
        var runAs = _runAsButton;
        _status = new Label { AutoSize = true, ForeColor = Ui.P.TextSecondary, Margin = new Padding(Ui.Scale(this, 8), Ui.Scale(this, 8), 0, 0) };
        var buttons = ButtonRow(_run, _stop, runAs, copy, clear, _status);

        var names = string.Join(", ", targets.Take(8).Select(t => t.Title)) + (targets.Count > 8 ? $" and {targets.Count - 8} more" : "");
        Controls.Add(outputFrame);
        Controls.Add(spacer);
        Controls.Add(_script);
        Controls.Add(pickerRow);
        Controls.Add(buttons);
        Controls.Add(Note($"Runs on: {names}. Uses PowerShell remoting (WinRM) with each PC's saved credentials."));
        Controls.Add(Heading("Run a command"));
        buttons.Dock = DockStyle.Bottom;
        FormClosing += (_, _) => _running?.Cancel();
    }

    private bool AskRunAs(int missing)
    {
        if (_askForCredential(missing) is not { } credential)
        {
            return false;
        }
        _runAs = credential;
        _runAsButton.Text = $"Run as {credential.UserName}";
        return true;
    }

    /// <summary>Empties the script box and resets the snippet picker, ready for a new command.</summary>
    private void ClearScript()
    {
        _script.Text = "";
        _loadedSnippet = null;
        _snippetPicker.SelectedIndex = 0;
        _script.Inner.Focus();
    }

    private void RefreshSnippets(int selected)
    {
        _snippetPicker.SetItems(_snippets().Select(s => s.Name).Prepend("Choose a snippet…"), selected);
    }

    private void SaveSnippet()
    {
        if (string.IsNullOrWhiteSpace(_script.Text)) return;
        using var prompt = new TextPromptDialog("Save snippet", "Name", "", "Save");
        if (prompt.ShowDialog(this) != DialogResult.OK) return;
        // Refused (for example a built-in name): say why and keep the script as it is.
        if (_saveSnippet(new CommandSnippet(prompt.Value, _script.Text.Replace("\r\n", "\n"))) is { } error)
        {
            MessageBox.Show(this, error, "Save snippet", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        RefreshSnippets(_snippets().ToList().FindIndex(s => s.Name == prompt.Value) + 1);
    }

    private async Task RunAsync()
    {
        var script = _script.Text.Trim();
        if (script.Length == 0 || _running is not null) return;
        if (_targets.Count > 1 || Destructive.IsMatch(script))
        {
            var why = Destructive.IsMatch(script) ? "This script looks like it changes or stops things. " : "";
            var list = string.Join(Environment.NewLine, _targets.Select(t => $"  {t.Title} ({t.Host})"));
            if (MessageBox.Show(this, $"{why}Run it on these {_targets.Count} PC(s)?{Environment.NewLine}{Environment.NewLine}{list}",
                    "Run command", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }
        }
        // Ask once for an account rather than silently trying the Windows sign-in on PCs with nothing saved.
        var missing = _runAs is null ? _targets.Count(t => _credentials(t).Credential is null) : 0;
        if (missing > 0 && !_askedForMissing)
        {
            _askedForMissing = true;
            AskRunAs(missing);
        }

        using var cancellation = new CancellationTokenSource();
        _running = cancellation;
        _run.Enabled = false;
        _stop.Enabled = true;
        var done = 0;
        var failed = 0;
        _status.Text = $"Running on {_targets.Count} PC(s)…";
        Append($"> {script.Split('\n')[0].Trim()}{(script.Contains('\n') ? " …" : "")}   [{DateTime.Now:T}]");

        using var gate = new SemaphoreSlim(MaxParallel);
        var tasks = _targets.Select(async target =>
        {
            await gate.WaitAsync(cancellation.Token);
            try
            {
                var lookup = _credentials(target);
                // "Run as" replaces the default admin account too, e.g. for PCs in another domain where it isn't an admin.
                if (!lookup.IsPcOwn && _runAs is not null)
                {
                    lookup = new StoredCredentialLookup(_runAs, $"as {_runAs.UserName}");
                }
                if (lookup.Refused)
                {
                    Interlocked.Increment(ref failed);
                    AppendResult(target, new CommandResult(CommandOutcome.CouldNotConnect, "Not run.", TimeSpan.Zero), lookup.Note);
                    return;
                }
                var result = await RemotePowerShellRunner(target.Host, lookup, script, cancellation.Token);
                if (result.Outcome != CommandOutcome.Succeeded) Interlocked.Increment(ref failed);
                AppendResult(target, result, lookup.Note);
            }
            catch (OperationCanceledException)
            {
                AppendResult(target, new CommandResult(CommandOutcome.TimedOut, "Stopped.", TimeSpan.Zero), null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Interlocked.Increment(ref failed);
                AppendResult(target, new CommandResult(CommandOutcome.CommandFailed, ex.Message, TimeSpan.Zero), null);
            }
            finally
            {
                gate.Release();
                _status.Text = $"{Interlocked.Increment(ref done)} of {_targets.Count} done" + (failed > 0 ? $", {failed} with problems" : "");
            }
        }).ToArray();

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user; finished PCs already printed their results.
        }
        _running = null;
        if (!IsDisposed)
        {
            _run.Enabled = true;
            _stop.Enabled = false;
        }
    }

    private static Task<CommandResult> RemotePowerShellRunner(string host, StoredCredentialLookup lookup, string script, CancellationToken token) =>
        Platform.RemotePowerShell.RunAsync(host, lookup.Credential, script, PerPcTimeout, token);

    private void AppendResult(Connection target, CommandResult result, string? credentialNote)
    {
        var mark = result.Outcome switch
        {
            CommandOutcome.Succeeded => "OK",
            CommandOutcome.CouldNotConnect => "COULDN'T CONNECT",
            CommandOutcome.TimedOut => "TIMED OUT",
            _ => "ERRORS",
        };
        var lines = new List<string> { "", $"=== {target.Title} ({target.Host}) — {mark} — {result.Duration.TotalSeconds:0.0} s" };
        if (credentialNote is not null) lines.Add($"    ({credentialNote})");
        lines.Add(result.Output.Length == 0 ? "(no output)" : result.Output);
        if (result.Outcome != CommandOutcome.Succeeded && RemoteScript.HintFor(target.Host, result.Output) is { } hint)
        {
            lines.Add("");
            lines.Add("Tip: " + hint);
        }
        Append(string.Join(Environment.NewLine, lines));
    }

    private void Append(string text)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(() => Append(text));
            return;
        }
        _output.AppendText(text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine) + Environment.NewLine);
    }
}

/// <summary>Credentials to use for a PC, plus a note when falling back to the Windows sign-in.</summary>
/// <param name="IsPcOwn">The PC's own saved account (not the default admin account or the Windows sign-in); "Run as" never overrides it.</param>
/// <param name="Refused">No account may be used on the PC (one an agent added, with no password of its own): it's skipped unless "Run as" is set.</param>
public sealed record StoredCredentialLookup(Platform.StoredCredential? Credential, string? Note, bool IsPcOwn = false, bool Refused = false);
