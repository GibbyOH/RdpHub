using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>What the Credentials window needs from the app: the profiles, and saving them (passwords included).</summary>
public interface ICredentialProfileHost
{
    IReadOnlyList<CredentialProfile> Profiles { get; }

    IReadOnlyList<Connection> PcsUsing(Guid profileId);

    /// <summary>True when Credential Manager holds a password for the profile.</summary>
    bool HasPassword(Guid profileId);

    /// <summary>
    /// Saves the profile; <paramref name="password"/> is null to keep the saved one (a smart card only profile's is removed).
    /// Returns an error, or null.
    /// </summary>
    string? SaveProfile(CredentialProfile profile, string? password);

    /// <summary>Deletes the profile and its saved password. Returns an error, or null.</summary>
    string? DeleteProfile(Guid profileId);

    /// <summary>Lets the user tick the PCs that should use the profile.</summary>
    void ChoosePcs(IWin32Window owner, CredentialProfile profile);
}

/// <summary>
/// Create, edit and delete credential profiles: named accounts (user name and password) that any number of PCs can
/// sign in with. Passwords go to Windows Credential Manager and are never shown again; leave the box empty to keep one.
/// </summary>
public sealed class CredentialsWindow : ToolWindow
{
    private readonly ICredentialProfileHost _host;
    private readonly ListBox _list;
    private readonly FluentTextBox _name;
    private readonly FluentTextBox _user;
    private readonly FluentTextBox _password;
    private readonly FluentCheckBox _smartCardOnly;
    private readonly Label _usedBy;
    private readonly Label _status;
    private readonly FluentButton _save;
    private readonly FluentButton _delete;
    private readonly FluentButton _choosePcs;
    private List<CredentialProfile> _profiles = new();
    // The profile being edited; null for a new, unsaved one.
    private CredentialProfile? _editing;
    private int _shownIndex = -1;
    private bool _changingSelection;

    public CredentialsWindow(ICredentialProfileHost host)
        : base("Credentials", new Size(900, 560))
    {
        _host = host;
        KeyPreview = true;

        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = Ui.Scale(this, 48),
            IntegralHeight = false,
            BackColor = Ui.P.Card,
        };
        _list.DrawItem += DrawProfile;
        _list.SelectedIndexChanged += (_, _) => OnListSelection();
        ThemeManager.ApplyControlTheme(_list);
        var listFrame = new Panel { Dock = DockStyle.Left, Width = Ui.Scale(this, 300), Padding = new Padding(1), BackColor = Ui.P.Stroke };
        listFrame.Controls.Add(_list);

        _name = new FluentTextBox { Dock = DockStyle.Top, PlaceholderText = "e.g. Domain admin" };
        _user = new FluentTextBox { Dock = DockStyle.Top, PlaceholderText = @"DOMAIN\user or user@domain" };
        _password = new FluentTextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true };
        _smartCardOnly = new FluentCheckBox
        {
            Dock = DockStyle.Top,
            Text = "Smart card only: sign in with a smart card or security key (PIV, YubiKey, Windows Hello), no password",
            Padding = new Padding(0, Ui.Scale(this, 12), 0, 0),
        };
        _usedBy = new Label { Dock = DockStyle.Top, AutoSize = true, ForeColor = Ui.P.TextSecondary, Padding = new Padding(0, Ui.Scale(this, 12), 0, 0) };
        _name.TextChanged += (_, _) => UpdateButtons();
        _user.TextChanged += (_, _) => UpdateButtons();
        _password.TextChanged += (_, _) => UpdateButtons();
        _smartCardOnly.CheckedChanged += (_, _) => UpdateButtons();

        var editor = new Panel { Dock = DockStyle.Fill, BackColor = Ui.P.Layer };
        // Docked to the top, so added bottom-up.
        editor.Controls.Add(_usedBy);
        editor.Controls.Add(_smartCardOnly);
        editor.Controls.Add(_password);
        editor.Controls.Add(FieldLabel("Password"));
        editor.Controls.Add(_user);
        editor.Controls.Add(FieldLabel("User name"));
        editor.Controls.Add(_name);
        editor.Controls.Add(FieldLabel("Profile name"));
        var gap = new Panel { Dock = DockStyle.Left, Width = Ui.Scale(this, 16), BackColor = Ui.P.Layer };
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Ui.P.Layer };
        body.Controls.Add(editor);
        body.Controls.Add(gap);
        body.Controls.Add(listFrame);

        var add = FluentButton.Create("New", Glyph.Add, (_, _) => NewProfile());
        _save = FluentButton.Create("Save  (Ctrl+S)", Glyph.Save, (_, _) => Save(), ButtonKind.Accent);
        _delete = FluentButton.Create("Delete", Glyph.Delete, (_, _) => Delete());
        _choosePcs = FluentButton.Create("Use on PCs…", Glyph.AllPcs, (_, _) => ChoosePcs(), ButtonKind.Subtle,
            "Tick the PCs that should sign in with this profile");
        _status = new Label { Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Ui.P.TextSecondary, Padding = new Padding(0, Ui.Scale(this, 8), 0, 0) };

        Controls.Add(body);
        Controls.Add(_status);
        Controls.Add(ButtonRow(add, _save, _delete, _choosePcs));
        Controls.Add(Note("A profile is a saved account that any number of PCs can sign in with, and use for remote actions. " +
            "Passwords are kept in Windows Credential Manager and never shown here; leave Password empty to keep the saved one. " +
            "A smart card only profile saves no password: its PCs ask for your card's PIN when you connect."));
        Controls.Add(Heading("Credentials"));

        FormClosing += (_, e) => { if (!ConfirmLeave()) e.Cancel = true; };
        Reload(select: null);
        if (_profiles.Count == 0) NewProfile(); else _list.SelectedIndex = 0;
    }

    /// <summary>Re-reads the profiles (another window may have changed which PCs use them).</summary>
    public void RefreshFromHost()
    {
        if (Dirty) return;
        Reload(_editing?.Id);
        if (_editing is { } shown && _profiles.FirstOrDefault(p => p.Id == shown.Id) is { } current) ShowProfile(current);
    }

    private bool Dirty => _editing is null
        ? _name.Text.Trim().Length > 0 || _user.Text.Trim().Length > 0 || _password.Text.Length > 0 || _smartCardOnly.Checked
        : _name.Text.Trim() != _editing.Name || _user.Text.Trim() != _editing.UserName || _password.Text.Length > 0
            || _smartCardOnly.Checked != _editing.SmartCardOnly;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.S:
                Save();
                return true;
            case Keys.Control | Keys.N:
                NewProfile();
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

    private void Reload(Guid? select)
    {
        _profiles = _host.Profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        _changingSelection = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var profile in _profiles) _list.Items.Add(profile);
        _list.EndUpdate();
        _shownIndex = select is null ? -1 : _profiles.FindIndex(p => p.Id == select);
        _list.SelectedIndex = _shownIndex;
        _changingSelection = false;
    }

    private void OnListSelection()
    {
        if (_changingSelection) return;
        var index = _list.SelectedIndex;
        if (index < 0 || index == _shownIndex) return;
        var chosen = _profiles[index];
        if (!ConfirmLeave())
        {
            _changingSelection = true;
            _list.SelectedIndex = _shownIndex;
            _changingSelection = false;
            return;
        }
        // Saving in ConfirmLeave reloads (and re-sorts) the list, so find the chosen profile again by id.
        var found = _profiles.FindIndex(p => p.Id == chosen.Id);
        if (found < 0) return;
        _changingSelection = true;
        _list.SelectedIndex = found;
        _changingSelection = false;
        _shownIndex = found;
        ShowProfile(_profiles[found]);
    }

    private void ShowProfile(CredentialProfile profile)
    {
        _editing = profile;
        _name.Text = profile.Name;
        _user.Text = profile.UserName;
        _password.Text = "";
        _smartCardOnly.Checked = profile.SmartCardOnly;
        var saved = profile.SmartCardOnly || _host.HasPassword(profile.Id);
        _savedPasswordText = saved ? "Saved. Type a new one to change it" : "No password saved. Enter one";
        var pcs = _host.PcsUsing(profile.Id);
        _usedBy.Text = pcs.Count == 0
            ? "Not used by any PC yet. Click “Use on PCs…”, or pick it when you edit a PC."
            : $"Used by {pcs.Count} PC(s): " + string.Join(", ", pcs.Select(c => c.Title).Order(StringComparer.OrdinalIgnoreCase));
        SetStatus(saved ? "" : "This profile has no saved password (it may have been removed from Credential Manager).", error: !saved);
        UpdateButtons();
    }

    private void NewProfile()
    {
        if (!ConfirmLeave()) return;
        _editing = null;
        _changingSelection = true;
        _list.ClearSelected();
        _changingSelection = false;
        _shownIndex = -1;
        _name.Text = _user.Text = _password.Text = "";
        _smartCardOnly.Checked = false;
        _savedPasswordText = "";
        _usedBy.Text = "";
        SetStatus("New profile. Click Save to keep it.");
        UpdateButtons();
        _name.Focus();
    }

    private bool Save()
    {
        var name = _name.Text.Trim();
        var user = _user.Text.Trim();
        var cardOnly = _smartCardOnly.Checked;
        var typed = _password.Text.Length > 0 && !cardOnly ? _password.Text : null;
        var hasPassword = typed is not null || (_editing is { } existing && _host.HasPassword(existing.Id));
        if (CredentialProfileRules.Validate(name, user, hasPassword, _host.Profiles, _editing?.Id, cardOnly) is { } invalid)
        {
            SetStatus(invalid, error: true);
            return false;
        }
        var profile = (_editing ?? CredentialProfile.Create(name, user)) with { Name = name, UserName = user, SmartCardOnly = cardOnly };
        if (_host.SaveProfile(profile, typed) is { } failed)
        {
            SetStatus(failed, error: true);
            return false;
        }
        Reload(profile.Id);
        ShowProfile(_profiles[_shownIndex]);
        SetStatus($"Saved “{name}”.");
        return true;
    }

    private void Delete()
    {
        if (_editing is not { } profile) return;
        var pcs = _host.PcsUsing(profile.Id);
        var detail = pcs.Count == 0 ? "" : $"\n\n{pcs.Count} PC(s) use it. They'll go back to their own saved password, or asking.";
        if (MessageBox.Show(this, $"Delete “{profile.Name}” and its saved password?{detail}", "Credentials", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }
        if (_host.DeleteProfile(profile.Id) is { } failed)
        {
            SetStatus(failed, error: true);
            return;
        }
        var index = _shownIndex;
        // Clear the editor first, so moving on doesn't ask to save the profile that was just deleted.
        _editing = null;
        _name.Text = _user.Text = _password.Text = "";
        Reload(select: null);
        if (_profiles.Count == 0)
        {
            NewProfile();
        }
        else
        {
            _list.SelectedIndex = Math.Min(index, _profiles.Count - 1);
        }
        SetStatus($"Deleted “{profile.Name}”.");
    }

    private void ChoosePcs()
    {
        if (_editing is null && !Save()) return;
        if (_editing is not { } profile) return;
        if (Dirty && !ConfirmLeave()) return;
        _host.ChoosePcs(this, profile);
        ShowProfile(_editing ?? profile);
    }

    /// <summary>True when it's fine to replace what's in the editor: nothing unsaved, or the user saved or discarded it.</summary>
    private bool ConfirmLeave()
    {
        if (!Dirty) return true;
        var label = _name.Text.Trim().Length > 0 ? $"“{_name.Text.Trim()}”" : "the new profile";
        return MessageBox.Show(this, $"Save changes to {label}?", "Credentials", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question) switch
        {
            DialogResult.Yes => Save(),
            DialogResult.No => Discard(),
            _ => false,
        };
    }

    private bool Discard()
    {
        _password.Text = "";
        if (_editing is { } profile)
        {
            _name.Text = profile.Name;
            _user.Text = profile.UserName;
            _smartCardOnly.Checked = profile.SmartCardOnly;
        }
        else
        {
            _name.Text = _user.Text = "";
            _smartCardOnly.Checked = false;
        }
        return true;
    }

    // The Password box's hint for a password profile (whether one is saved); a smart card profile shows its own.
    private string _savedPasswordText = "";

    private void UpdateButtons()
    {
        var cardOnly = _smartCardOnly.Checked;
        _password.Enabled = !cardOnly;
        _password.PlaceholderText = cardOnly ? "Not used: Windows asks for your card's PIN" : _savedPasswordText;
        _user.PlaceholderText = cardOnly ? "Optional, for reference" : @"DOMAIN\user or user@domain";
        _save.Enabled = Dirty;
        _delete.Enabled = _editing is not null;
        _choosePcs.Enabled = _editing is not null
            || (_name.Text.Trim().Length > 0 && (cardOnly || (_user.Text.Trim().Length > 0 && _password.Text.Length > 0)));
    }

    private void SetStatus(string text, bool error = false)
    {
        _status.Text = text;
        _status.ForeColor = error ? Ui.P.Critical : Ui.P.TextSecondary;
    }

    private void DrawProfile(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _profiles.Count) return;
        var p = Ui.P;
        var profile = _profiles[e.Index];
        var selected = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? Ui.Blend(p.AccentSoft, p.Card) : p.Card))
        {
            e.Graphics.FillRectangle(back, e.Bounds);
        }
        var pad = Ui.Scale(this, 12);
        var half = e.Bounds.Height / 2;
        var top = new Rectangle(e.Bounds.X + pad, e.Bounds.Y + Ui.Scale(this, 4), e.Bounds.Width - pad * 2, half - Ui.Scale(this, 2));
        var bottom = new Rectangle(top.X, e.Bounds.Y + half - Ui.Scale(this, 2), top.Width, half - Ui.Scale(this, 2));
        Ui.DrawText(e.Graphics, profile.Name, Ui.Body, top, p.Text);
        var uses = _host.PcsUsing(profile.Id).Count;
        var account = profile.SmartCardOnly
            ? (profile.UserName.Length == 0 ? "Smart card" : $"{profile.UserName}  ·  smart card")
            : profile.UserName;
        Ui.DrawText(e.Graphics, uses == 0 ? account : $"{account}  ·  {uses} PC(s)", Ui.Caption, bottom, p.TextSecondary);
    }
}
