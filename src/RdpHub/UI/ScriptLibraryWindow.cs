using RdpHub.Core.Models;
using RdpHub.Core.Remote;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>
/// Create, edit, copy and delete saved PowerShell scripts. Built-in scripts are read-only but can be copied
/// with Duplicate. "Run on PCs…" opens Run command with the script for the open session's PC or the PCs selected on Home.
/// </summary>
public sealed class ScriptLibraryWindow : ToolWindow
{
    private const string Indent = "    ";

    private sealed record Entry(string? Header, CommandSnippet? Script, bool BuiltIn);

    private readonly Func<IReadOnlyList<CommandSnippet>> _mine;
    private readonly Action<IReadOnlyList<CommandSnippet>> _saveMine;
    private readonly Action<string> _run;
    private readonly ListBox _list;
    private readonly FluentTextBox _name;
    private readonly FluentTextBox _script;
    private readonly Label _status;
    private readonly FluentButton _save;
    private readonly FluentButton _duplicate;
    private readonly FluentButton _delete;
    private readonly FluentButton _runButton;
    private List<Entry> _entries = new();
    // The saved name of the user's script being edited; null for a new script or a built-in one.
    private string? _originalName;
    private bool _builtIn;
    private (string Name, string Script) _loaded = ("", "");
    private int _shownIndex = -1;
    private bool _changingSelection;

    public ScriptLibraryWindow(Func<IReadOnlyList<CommandSnippet>> mine, Action<IReadOnlyList<CommandSnippet>> saveMine, Action<string> run)
        : base("Script library", new Size(1000, 660))
    {
        _mine = mine;
        _saveMine = saveMine;
        _run = run;
        KeyPreview = true;

        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = Ui.Scale(this, 34),
            IntegralHeight = false,
            BackColor = Ui.P.Card,
        };
        _list.DrawItem += DrawEntry;
        _list.SelectedIndexChanged += (_, _) => OnListSelection();
        ThemeManager.ApplyControlTheme(_list);
        var listFrame = new Panel { Dock = DockStyle.Left, Width = Ui.Scale(this, 300), Padding = new Padding(1), BackColor = Ui.P.Stroke };
        listFrame.Controls.Add(_list);

        _name = new FluentTextBox { Dock = DockStyle.Top, PlaceholderText = "e.g. Certificates expiring in 60 days" };
        _script = new FluentTextBox { Dock = DockStyle.Fill, PlaceholderText = "PowerShell to run on each PC" };
        _script.MakeMultiline(200);
        _script.Inner.Font = Mono;
        _script.Inner.WordWrap = false;
        _script.Inner.ScrollBars = ScrollBars.Both;
        _script.Inner.AcceptsTab = true;
        _script.Inner.KeyDown += (_, e) =>
        {
            // Tab indents with spaces, as PowerShell scripts usually are.
            if (e.KeyCode == Keys.Tab && !e.Control && !e.Shift && !_script.Inner.ReadOnly)
            {
                e.SuppressKeyPress = true;
                _script.Inner.SelectedText = Indent;
            }
        };
        _name.TextChanged += (_, _) => UpdateButtons();
        _script.TextChanged += (_, _) => UpdateButtons();

        var editor = new Panel { Dock = DockStyle.Fill, BackColor = Ui.P.Layer };
        editor.Controls.Add(_script);
        editor.Controls.Add(FieldLabel("Script"));
        editor.Controls.Add(_name);
        editor.Controls.Add(FieldLabel("Name"));
        var gap = new Panel { Dock = DockStyle.Left, Width = Ui.Scale(this, 16), BackColor = Ui.P.Layer };
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Ui.P.Layer };
        body.Controls.Add(editor);
        body.Controls.Add(gap);
        body.Controls.Add(listFrame);

        var add = FluentButton.Create("New", Glyph.Add, (_, _) => NewScript());
        _save = FluentButton.Create("Save  (Ctrl+S)", Glyph.Save, (_, _) => Save(), ButtonKind.Accent);
        _duplicate = FluentButton.Create("Duplicate", Glyph.Copy, (_, _) => Duplicate());
        _delete = FluentButton.Create("Delete", Glyph.Delete, (_, _) => Delete());
        _runButton = FluentButton.Create("Run on PCs…", Glyph.Play, (_, _) => Run(), ButtonKind.Subtle,
            "Opens Run command with this script, for the open session's PC or the PCs selected on Home");
        _status = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Ui.P.TextSecondary, Padding = new Padding(0, Ui.Scale(this, 8), 0, 0) };

        Controls.Add(body);
        Controls.Add(_status);
        Controls.Add(ButtonRow(add, _save, _duplicate, _delete, _runButton));
        Controls.Add(Note("Your scripts appear in Run command's list. Built-in scripts can't be changed; use Duplicate to make your own copy."));
        Controls.Add(Heading("Script library"));

        FormClosing += (_, e) => { if (!ConfirmLeave()) e.Cancel = true; };
        Reload(selectName: null);
        if (_mine().Count == 0) NewScript(); else SelectFirstScript();
    }

    private bool Dirty =>
        !_builtIn && (_name.Text.Trim() != _loaded.Name || Normalize(_script.Text) != Normalize(_loaded.Script));

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.S:
                Save();
                return true;
            case Keys.Control | Keys.N:
                NewScript();
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private Label FieldLabel(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        AutoSize = true,
        ForeColor = Ui.P.Text,
        Padding = new Padding(0, Ui.Scale(this, 8), 0, Ui.Scale(this, 6)),
    };

    private void Reload(string? selectName)
    {
        var mine = _mine();
        _entries = new List<Entry> { new(mine.Count == 0 ? "YOUR SCRIPTS (none yet)" : "YOUR SCRIPTS", null, false) };
        _entries.AddRange(mine.Select(s => new Entry(null, s, false)));
        _entries.Add(new Entry("BUILT-IN", null, true));
        _entries.AddRange(RemoteScript.BuiltIn.Select(s => new Entry(null, s, true)));

        _changingSelection = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var entry in _entries) _list.Items.Add(entry);
        _list.EndUpdate();
        _shownIndex = selectName is null ? -1
            : _entries.FindIndex(e => !e.BuiltIn && e.Script is { } s && string.Equals(s.Name, selectName, StringComparison.OrdinalIgnoreCase));
        _list.SelectedIndex = _shownIndex;
        _changingSelection = false;
    }

    private void SelectFirstScript()
    {
        var first = _entries.FindIndex(e => e.Script is not null);
        if (first >= 0) _list.SelectedIndex = first;
    }

    private void OnListSelection()
    {
        if (_changingSelection) return;
        var index = _list.SelectedIndex;
        // Section headings can't be selected; step past them in the direction of travel.
        if (index >= 0 && _entries[index].Header is not null)
        {
            var step = index < _shownIndex || index == _entries.Count - 1 ? -1 : 1;
            var target = index + step;
            _changingSelection = true;
            _list.SelectedIndex = target >= 0 && target < _entries.Count && _entries[target].Script is not null ? target : _shownIndex;
            _changingSelection = false;
            index = _list.SelectedIndex;
        }
        if (index < 0 || index == _shownIndex) return;
        var chosen = _entries[index];
        if (!ConfirmLeave())
        {
            _changingSelection = true;
            _list.SelectedIndex = _shownIndex;
            _changingSelection = false;
            return;
        }
        // Saving in ConfirmLeave reloads the list and can shift positions, so find the chosen script again by name.
        var found = _entries.FindIndex(e => e.Script is { } s && e.BuiltIn == chosen.BuiltIn
            && string.Equals(s.Name, chosen.Script!.Name, StringComparison.OrdinalIgnoreCase));
        if (found < 0) return;
        _changingSelection = true;
        _list.SelectedIndex = found;
        _changingSelection = false;
        _shownIndex = found;
        ShowScript(_entries[found]);
    }

    private void ShowScript(Entry entry)
    {
        var script = entry.Script!;
        _builtIn = entry.BuiltIn;
        _originalName = entry.BuiltIn ? null : script.Name;
        _loaded = (script.Name, script.Script);
        _name.Text = script.Name;
        _script.Text = ToEditor(script.Script);
        _name.Inner.ReadOnly = _script.Inner.ReadOnly = entry.BuiltIn;
        SetStatus(entry.BuiltIn ? "Built-in script (read-only). Use Duplicate to make an editable copy." : "");
        UpdateButtons();
    }

    private void NewScript()
    {
        if (ConfirmLeave()) StartDraft("", "", "New script. Click Save to keep it.");
    }

    private void Duplicate()
    {
        var name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : "Script";
        var script = _script.Text;
        if (script.Trim().Length == 0 || !ConfirmLeave()) return;
        var taken = _mine().Select(s => s.Name).Concat(RemoteScript.BuiltIn.Select(s => s.Name));
        StartDraft(ScriptLibrary.CopyName(name, taken), script, "Copy made. Edit it, then click Save to keep it.");
    }

    /// <summary>An unsaved, editable script that isn't in the list yet.</summary>
    private void StartDraft(string name, string script, string status)
    {
        _builtIn = false;
        _originalName = null;
        _loaded = ("", "");
        _changingSelection = true;
        _list.ClearSelected();
        _changingSelection = false;
        _shownIndex = -1;
        _name.Inner.ReadOnly = _script.Inner.ReadOnly = false;
        _name.Text = name;
        _script.Text = ToEditor(script);
        SetStatus(status);
        UpdateButtons();
        _name.SelectAll();
    }

    private bool Save()
    {
        if (_builtIn)
        {
            SetStatus("Built-in scripts can't be changed. Use Duplicate to make your own copy.", error: true);
            return false;
        }
        var name = _name.Text.Trim();
        var script = Normalize(_script.Text);
        var mine = _mine();
        if (ScriptLibrary.Validate(name, script, mine, RemoteScript.BuiltIn, _originalName) is { } error)
        {
            SetStatus(error, error: true);
            return false;
        }
        _saveMine(ScriptLibrary.Save(mine, _originalName, new CommandSnippet(name, script)));
        _originalName = name;
        _loaded = (name, script);
        Reload(selectName: name);
        SetStatus($"Saved “{name}”.");
        UpdateButtons();
        return true;
    }

    private void Delete()
    {
        if (_builtIn || _originalName is not { } name) return;
        if (MessageBox.Show(this, $"Delete “{name}”?", "Script library", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }
        var index = _shownIndex;
        _saveMine(ScriptLibrary.Delete(_mine(), name));
        _loaded = ("", "");
        _originalName = null;
        Reload(selectName: null);
        // Show the script that took its place, or start a blank one when none of yours are left.
        var next = Math.Min(index, _entries.Count - 1);
        if (next >= 0 && _entries[next] is { Script: not null, BuiltIn: false })
        {
            _list.SelectedIndex = next;
        }
        else
        {
            StartDraft("", "", "");
        }
        SetStatus($"Deleted “{name}”.");
    }

    private void Run()
    {
        if (_script.Text.Trim().Length > 0) _run(Normalize(_script.Text));
    }

    /// <summary>True when it's fine to replace what's in the editor: nothing unsaved, or the user saved or discarded it.</summary>
    private bool ConfirmLeave()
    {
        if (!Dirty) return true;
        var label = _name.Text.Trim().Length > 0 ? $"“{_name.Text.Trim()}”" : "the new script";
        return MessageBox.Show(this, $"Save changes to {label}?", "Script library", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question) switch
        {
            DialogResult.Yes => Save(),
            DialogResult.No => true,
            _ => false,
        };
    }

    private void UpdateButtons()
    {
        var hasScript = _script.Text.Trim().Length > 0;
        _save.Enabled = !_builtIn && Dirty;
        _delete.Enabled = !_builtIn && _originalName is not null;
        _duplicate.Enabled = hasScript;
        _runButton.Enabled = hasScript;
    }

    private void SetStatus(string text, bool error = false)
    {
        _status.Text = text;
        _status.ForeColor = error ? Ui.P.Critical : Ui.P.TextSecondary;
    }

    private void DrawEntry(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _entries.Count) return;
        var p = Ui.P;
        var entry = _entries[e.Index];
        var selected = entry.Header is null && (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? Ui.Blend(p.AccentSoft, p.Card) : p.Card))
        {
            e.Graphics.FillRectangle(back, e.Bounds);
        }
        var pad = Ui.Scale(this, 12);
        var text = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - pad * 2, e.Bounds.Height);
        if (entry.Header is not null)
        {
            Ui.DrawText(e.Graphics, entry.Header, Ui.Caption, text, p.TextSecondary);
            return;
        }
        Ui.DrawText(e.Graphics, entry.Script!.Name, Ui.Body, text, entry.BuiltIn ? p.TextSecondary : p.Text);
    }

    private static string ToEditor(string script) => script.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

    private static string Normalize(string script) => script.Replace("\r\n", "\n").TrimEnd();
}
