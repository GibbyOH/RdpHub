using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>Which account the sign-in prompt's "Account" list has chosen.</summary>
public enum AccountChoice
{
    /// <summary>One of the saved accounts (credential profiles): <see cref="SignInDialog.Profile"/>.</summary>
    Profile,

    /// <summary>The password saved for this PC alone, from before credential profiles.</summary>
    PcPassword,

    /// <summary>A user name and password typed into the prompt.</summary>
    Other,
}

/// <summary>
/// The sign-in prompt for connecting: pick one of the saved accounts, the password saved for this PC, or type another
/// account (which can be saved to the accounts for other PCs too). "Use smart card" goes to the session's own Windows
/// Security card prompt instead.
/// </summary>
public sealed class SignInDialog : DialogBase
{
    /// <summary>The dialog result when the user clicked "Use smart card" instead of choosing an account.</summary>
    public const DialogResult SmartCardChosen = DialogResult.Retry;

    private const string SavedPasswordHint = "Saved. Type a new one to replace it.";

    private readonly IReadOnlyList<CredentialProfile> _profiles;
    private readonly string? _pcUserName;
    private readonly Guid? _currentProfileId;
    private readonly bool _canKeepChoice;
    private readonly Func<Guid, bool> _hasPassword;
    private readonly FluentDropDown _account;
    private readonly FluentTextBox _user;
    private readonly FluentTextBox _password;
    private readonly FluentCheckBox _save;
    private readonly FluentCheckBox _always;
    private readonly Label _note;
    private readonly bool _isVnc;
    private string _typedUser;

    /// <param name="profiles">The saved accounts offered in the list.</param>
    /// <param name="currentProfile">The account the PC signs in with now, chosen first; null when it has none.</param>
    /// <param name="pcUserName">The user name of the password saved for this PC alone, or null when there is none.</param>
    /// <param name="userName">The user name filled in for "Another account".</param>
    /// <param name="canKeepChoice">False for a PC an agent added: it isn't offered the saved accounts or set to use one until the user edits it.</param>
    /// <param name="hasPassword">Whether a saved account has its password in Credential Manager.</param>
    public SignInDialog(Connection connection, IReadOnlyList<CredentialProfile> profiles, CredentialProfile? currentProfile,
        string? pcUserName, string? userName, string? problem, bool canKeepChoice, Func<Guid, bool> hasPassword)
        : base($"Sign in to {connection.Title}", "Connect")
    {
        _profiles = profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        _pcUserName = pcUserName;
        _currentProfileId = currentProfile?.Id;
        _canKeepChoice = canKeepChoice;
        _hasPassword = hasPassword;
        _typedUser = userName ?? "";
        _isVnc = connection.IsVnc;

        AddNote(problem ?? (_isVnc
            ? $"Sign in to {connection.Address} with an account on that Mac, or leave the user name empty for a VNC password."
            : $"Choose the account to sign in to {connection.Address} with."));
        _account = AddField("Account", new FluentDropDown());
        _user = AddField("User name", new FluentTextBox { PlaceholderText = _isVnc ? "The Mac's user name (short name)" : @"DOMAIN\user or user@domain" });
        _password = AddField("Password", new FluentTextBox { UseSystemPasswordChar = true });
        _save = AddField("", new FluentCheckBox { Text = "Save to my accounts, so other PCs can use it too", Checked = true });
        _always = AddField("", new FluentCheckBox { Text = "Always sign in to this PC with this account" });
        _note = new Label { AutoSize = true, ForeColor = Ui.P.TextSecondary, Font = Ui.Caption, MaximumSize = new Size(Ui.Scale(this, 440), 0) };
        AddField("", _note);
        if (!_isVnc)
        {
            AddFooterButton("Use smart card", SmartCardChosen); // A VNC server has no smart card sign-in.
        }

        var labels = _profiles.Select(ConnectionEditorDialog.Describe).ToList();
        if (pcUserName is not null)
        {
            labels.Add($"Saved for this PC ({pcUserName})");
        }
        labels.Add("Another account…");
        var first = currentProfile is null ? -1 : _profiles.ToList().FindIndex(p => p.Id == currentProfile.Id);
        _account.SetItems(labels, first >= 0 ? first : pcUserName is not null ? _profiles.Count : labels.Count - 1);

        _account.SelectedIndexChanged += (_, _) => ShowChoice();
        _user.TextChanged += (_, _) =>
        {
            if (Choice != AccountChoice.Other) return;
            _typedUser = _user.Text;
            ShowNote();
        };
        _save.CheckedChanged += (_, _) => ShowOptions();
        ShowChoice();
        ActiveControl = Choice == AccountChoice.Other && _user.Text.Length == 0 ? _user : _password;
    }

    public AccountChoice Choice =>
        _account.SelectedIndex < _profiles.Count ? AccountChoice.Profile
        : _pcUserName is not null && _account.SelectedIndex == _profiles.Count ? AccountChoice.PcPassword
        : AccountChoice.Other;

    /// <summary>The saved account chosen, when <see cref="Choice"/> is <see cref="AccountChoice.Profile"/>.</summary>
    public CredentialProfile? Profile => Choice == AccountChoice.Profile ? _profiles[_account.SelectedIndex] : null;

    public string UserName => _user.Text.Trim();

    /// <summary>The typed password; empty for a saved account or PC password to keep the saved one.</summary>
    public string Password => _password.Text;

    /// <summary>"Another account" is to be saved to the accounts.</summary>
    public bool SaveToAccounts => Choice == AccountChoice.Other && _save.Checked;

    /// <summary>The PC is to sign in with the chosen account from now on (unticked on its current one: stop using it).</summary>
    public bool AlwaysUse => _always.Enabled && _always.Checked;

    /// <summary>Fills the fields and checkboxes for the chosen account.</summary>
    private void ShowChoice()
    {
        var profile = Profile;
        var choice = Choice;
        _user.Enabled = choice == AccountChoice.Other;
        _user.Text = choice switch
        {
            AccountChoice.Profile => profile!.UserName,
            AccountChoice.PcPassword => _pcUserName,
            _ => _typedUser,
        };
        var isCard = profile is { SmartCardOnly: true };
        _password.Enabled = !isCard;
        _password.Text = "";
        _password.PlaceholderText = isCard ? "Windows asks for the card's PIN"
            : choice == AccountChoice.Other || (profile is not null && !_hasPassword(profile.Id)) ? ""
            : SavedPasswordHint;
        ShowOptions();
    }

    /// <summary>The checkboxes and note for the chosen account; kept apart so ticking "Save" doesn't clear a typed password.</summary>
    private void ShowOptions()
    {
        var profile = Profile;
        var choice = Choice;
        // A PC an agent added doesn't save typed accounts either: one could replace a saved account's password.
        _save.Enabled = choice == AccountChoice.Other && _canKeepChoice;
        if (!_canKeepChoice) _save.Checked = false;

        // Ticked when the PC already signs in this way; for another account, only once it's being saved.
        var isCurrent = choice switch
        {
            AccountChoice.Profile => profile!.Id == _currentProfileId,
            AccountChoice.PcPassword => _currentProfileId is null,
            _ => false,
        };
        _always.Enabled = _canKeepChoice && (choice != AccountChoice.Other || _save.Checked);
        _always.Checked = _always.Enabled && (isCurrent || choice == AccountChoice.Other);
        ShowNote();
    }

    /// <summary>The saved account with the typed user name, which saving "Another account" would update.</summary>
    private CredentialProfile? MatchingAccount => CredentialProfileRules.FindAccount(UserName, _profiles);

    /// <summary>What the chosen account does; for another account, also whether saving it replaces a saved account's password.</summary>
    private void ShowNote()
    {
        var profile = Profile;
        _note.Text = Choice switch
        {
            AccountChoice.Profile when profile!.SmartCardOnly => $"“{profile.Name}” signs in with a smart card: Windows asks you to pick the certificate and enter its PIN.",
            AccountChoice.Profile when !_hasPassword(profile.Id) => $"The “{profile.Name}” account has no saved password yet. The one you enter is saved to it.",
            AccountChoice.Profile => $"Uses the “{profile.Name}” account's saved password. A new password typed here replaces it for every PC that uses it.",
            AccountChoice.PcPassword => "Uses the password saved for this PC alone.",
            _ when _save.Checked && MatchingAccount is { } match =>
                $"You already have “{match.Name}” for this user name. Saving replaces its password for every PC that uses it.",
            _ when _save.Checked => "Saved in Windows Credential Manager and listed in File → Credentials, named after the user name.",
            _ => "Used for this connection only; nothing is saved.",
        };
        if (!_canKeepChoice)
        {
            _note.Text += " An AI agent added this PC, so your saved accounts are offered for it, and typed accounts saved, only after you edit it.";
        }
    }

    protected override string? ValidateInput()
    {
        switch (Choice)
        {
            // A VNC server that only has a VNC password takes no user name; saving an account still needs one.
            case AccountChoice.Other when UserName.Length == 0 && (!_isVnc || SaveToAccounts):
                return _isVnc ? "Enter a user name to save the account, or untick “Save to my accounts” for a VNC password." : "Enter a user name.";
            case AccountChoice.Other when _isVnc && Password.Length == 0:
                return "Enter the password.";
            case AccountChoice.Other when UserName.Length > CredentialProfileRules.MaxUserNameLength:
                return $"Keep the user name under {CredentialProfileRules.MaxUserNameLength} characters.";
            case AccountChoice.Other when SaveToAccounts && Password.Length == 0:
                return "Enter the password to save the account, or untick “Save to my accounts”.";
            case AccountChoice.Profile when Profile is { SmartCardOnly: false } p && !_hasPassword(p.Id) && Password.Length == 0:
                return $"The “{p.Name}” account has no saved password. Enter it to save it.";
            default:
                return null;
        }
    }
}
