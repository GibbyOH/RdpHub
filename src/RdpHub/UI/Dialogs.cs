using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Platform;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>Add or edit a saved PC.</summary>
public sealed class ConnectionEditorDialog : DialogBase
{
    private readonly Connection _original;
    private readonly FluentTextBox _name;
    private readonly FluentTextBox _host;
    private readonly FluentTextBox _user;
    private readonly FluentTextBox _mac;
    private readonly FluentDropDown _hyperVHost;
    private readonly IReadOnlyList<string> _hostChoices;
    private readonly FluentDropDown _group;
    private readonly FluentCheckBox _favorite;
    private readonly FluentDropDown _signIn;
    private readonly FluentCheckBox _redirectCards;
    private readonly Label _signInNote;
    private readonly IReadOnlyList<Group> _groups;

    /// <param name="hyperVHosts">Hosts offered in the "Hyper-V host" list (the hosts group, or hosts found earlier).</param>
    public ConnectionEditorDialog(Connection connection, IReadOnlyList<Group> groups, bool isNew, IReadOnlyList<string> hyperVHosts)
        : base(isNew ? "Add a PC" : $"Edit {connection.Title}", isNew ? "Add" : "Save")
    {
        _original = connection;
        _groups = groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        _host = AddField("PC name or IP address", new FluentTextBox { Text = connection.Address, PlaceholderText = "server01.contoso.com or 192.168.0.20:3390" });
        _name = AddField("Display name", new FluentTextBox { Text = connection.DisplayName, PlaceholderText = "Optional" });
        _signIn = AddField("Sign in with", new FluentDropDown());
        _signIn.SetItems(new[] { "Password", "Smart card or security key (PIV, YubiKey, Windows Hello)" },
            connection.SignIn == SignInMethod.SmartCard ? 1 : 0);
        _user = AddField("User name", new FluentTextBox { Text = connection.UserName ?? "", PlaceholderText = @"Optional, e.g. AD\admin" });
        _redirectCards = AddField("", new FluentCheckBox
        {
            Text = "Make my smart cards and security keys usable inside the session",
            Checked = connection.RedirectSmartCards,
        });
        _signInNote = new Label { AutoSize = true, ForeColor = Ui.P.TextSecondary, Font = Ui.Caption, MaximumSize = new Size(Ui.Scale(this, 440), 0) };
        AddField("", _signInNote);
        _signIn.SelectedIndexChanged += (_, _) => UpdateSignInNote();
        UpdateSignInNote();
        _group = AddField("Group", new FluentDropDown());
        _mac = AddField("MAC address (for Wake-on-LAN)", new FluentTextBox { Text = connection.MacAddress ?? "", PlaceholderText = "Optional; learned automatically, e.g. 00-15-5D-01-02-03" });
        // Keep a host that's no longer in the group selectable, so editing doesn't silently clear it.
        _hostChoices = connection.HyperVHost is { } pinned && !hyperVHosts.Contains(pinned, StringComparer.OrdinalIgnoreCase)
            ? hyperVHosts.Append(pinned).ToArray()
            : hyperVHosts;
        _hyperVHost = AddField("Hyper-V host (if this is a VM)", new FluentDropDown());
        _hyperVHost.SetItems(_hostChoices.Prepend("Not a VM / find it automatically"),
            connection.HyperVHost is null ? 0 : _hostChoices.ToList().FindIndex(h => h.Equals(connection.HyperVHost, StringComparison.OrdinalIgnoreCase)) + 1);
        _favorite = AddField("", new FluentCheckBox { Text = "Add to favorites", Checked = connection.IsFavorite });

        var index = _groups.ToList().FindIndex(g => g.Id == connection.GroupId);
        _group.SetItems(_groups.Select(g => g.Name).Prepend("Ungrouped"), index + 1);
        ActiveControl = _host;
    }

    public Connection Result { get; private set; } = new();

    private bool SmartCardChosen => _signIn.SelectedIndex == 1;

    /// <summary>Explains what the chosen sign-in does; switching to a smart card turns card redirection on by default.</summary>
    private void UpdateSignInNote()
    {
        _signInNote.Text = SmartCardChosen
            ? "Windows asks you to pick the certificate and enter its PIN each time you connect. No password is saved, " +
              "and the certificate decides which account signs in. Remote actions on this PC use its saved or default admin account."
            : "The password is asked for once and can be saved in Windows Credential Manager.";
        // Suggest redirection the first time smart card is picked; after that, leave the user's choice alone.
        if (SmartCardChosen && _original.SignIn != SignInMethod.SmartCard && !_suggestedRedirect)
        {
            _suggestedRedirect = true;
            _redirectCards.Checked = true;
        }
    }

    private bool _suggestedRedirect;

    protected override string? ValidateInput()
    {
        var address = _host.Text.Trim();
        if (address.Length == 0)
        {
            return "Enter a PC name or IP address.";
        }
        if (address.Any(char.IsWhiteSpace))
        {
            return "The PC name can't contain spaces.";
        }

        var mac = _mac.Text.Trim();
        if (mac.Length > 0 && Core.Remote.MacAddress.Normalize(mac) is null)
        {
            return "That MAC address doesn't look right. Use six pairs of hex digits, like 00-15-5D-01-02-03.";
        }

        var (host, port) = HostParsing.SplitHostPort(address);
        if (!Core.Remote.RemoteTarget.IsSafeHost(host))
        {
            return "Use only letters, digits, dots, hyphens and underscores in the PC name (or an IP address).";
        }
        Result = _original with
        {
            Host = host,
            Port = port,
            DisplayName = _name.Text.Trim(),
            UserName = string.IsNullOrWhiteSpace(_user.Text) ? null : _user.Text.Trim(),
            GroupId = _group.SelectedIndex > 0 ? _groups[_group.SelectedIndex - 1].Id : null,
            IsFavorite = _favorite.Checked,
            MacAddress = mac.Length == 0 ? null : Core.Remote.MacAddress.Normalize(mac),
            HyperVHost = _hyperVHost.SelectedIndex > 0 ? _hostChoices[_hyperVHost.SelectedIndex - 1] : null,
            SignIn = SmartCardChosen ? SignInMethod.SmartCard : SignInMethod.Password,
            RedirectSmartCards = _redirectCards.Checked,
            // Saving it here means the user has checked it: agents no longer get the extra safeguards for it.
            Source = _original.Source == ConnectionSource.AddedByAgent ? ConnectionSource.Manual : _original.Source,
        };
        return null;
    }
}

/// <summary>Asks for the user name and password for one connection.</summary>
public sealed class CredentialDialog : DialogBase
{
    private readonly FluentTextBox _user;
    private readonly FluentTextBox _password;
    private readonly FluentCheckBox? _remember;
    private readonly FluentCheckBox? _useAsDefault;

    public CredentialDialog(Connection connection, string? userName, string? problem, bool offerDefault = false)
        : this($"Sign in to {connection.Title}", userName, problem ?? $"Enter your credentials for {connection.Address}.", "Connect",
            offerRemember: true, offerDefault: offerDefault)
    {
    }

    public CredentialDialog(string title, string? userName, string note, string okText, bool offerRemember, bool offerDefault, bool defaultChecked = false)
        : base(title, okText)
    {
        AddNote(note);
        _user = AddField("User name", new FluentTextBox { Text = userName ?? "", PlaceholderText = @"DOMAIN\user or user@domain" });
        _password = AddField("Password", new FluentTextBox { UseSystemPasswordChar = true });
        if (offerRemember)
        {
            _remember = AddField("", new FluentCheckBox { Text = "Remember for this PC (saved in Windows Credential Manager)", Checked = true });
        }
        if (offerDefault)
        {
            _useAsDefault = AddField("", new FluentCheckBox { Text = "Use for every PC that has no password of its own saved", Checked = defaultChecked });
        }
        ActiveControl = string.IsNullOrEmpty(_user.Text) ? _user : _password;
    }

    public StoredCredential? Credential { get; private set; }

    public bool Remember => _remember?.Checked == true;

    public bool UseAsDefault => _useAsDefault?.Checked == true;

    protected override string? ValidateInput()
    {
        if (string.IsNullOrWhiteSpace(_user.Text))
        {
            return "Enter a user name.";
        }
        Credential = new StoredCredential(_user.Text.Trim(), _password.Text);
        return null;
    }
}

/// <summary>Single-line text prompt, used for group names.</summary>
public sealed class TextPromptDialog : DialogBase
{
    private readonly FluentTextBox _text;

    public TextPromptDialog(string title, string label, string initial, string okText = "OK")
        : base(title, okText)
    {
        _text = AddField(label, new FluentTextBox { Text = initial });
        ActiveControl = _text;
    }

    public string Value => _text.Text.Trim();

    protected override string? ValidateInput() => Value.Length == 0 ? "Enter a name." : null;
}
