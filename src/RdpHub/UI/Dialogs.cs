using RdpHub.Core.Import;
using RdpHub.Core.Models;
using RdpHub.Platform;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>Add or edit a saved PC.</summary>
public sealed class ConnectionEditorDialog : DialogBase
{
    private readonly Connection _original;
    private readonly FluentDropDown _protocol;
    private readonly FluentTextBox _name;
    private readonly FluentTextBox _host;
    private readonly FluentTextBox _user;
    private readonly FluentTextBox _mac;
    private readonly FluentDropDown _hyperVHost;
    private readonly IReadOnlyList<string> _hostChoices;
    private readonly FluentDropDown _group;
    private readonly FluentCheckBox _favorite;
    private readonly FluentDropDown _profile;
    private readonly IReadOnlyList<CredentialProfile> _profiles;
    private readonly FluentCheckBox _redirectCards;
    private readonly FluentCheckBox _signInAtPc;
    private readonly FluentCheckBox _uncompressed;
    private readonly Label _signInNote;
    private readonly IReadOnlyList<Group> _groups;

    /// <param name="hyperVHosts">Hosts offered in the "Hyper-V host" list (the hosts group, or hosts found earlier).</param>
    /// <param name="profiles">Credential profiles offered in the "Credential profile" list.</param>
    public ConnectionEditorDialog(Connection connection, IReadOnlyList<Group> groups, bool isNew, IReadOnlyList<string> hyperVHosts,
        IReadOnlyList<CredentialProfile> profiles)
        : base(isNew ? "Add a PC" : $"Edit {connection.Title}", isNew ? "Add" : "Save")
    {
        _original = connection;
        _profiles = profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        _groups = groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        _protocol = AddField("Connection type", new FluentDropDown());
        _protocol.SetItems(new[] { "Windows Remote Desktop (RDP)", "VNC: a Mac's Screen Sharing, or another VNC server" },
            connection.IsVnc ? 1 : 0);
        _host = AddField("PC name or IP address", new FluentTextBox { Text = connection.Address, PlaceholderText = "server01.contoso.com or 192.168.0.20:3390" });
        _name = AddField("Display name", new FluentTextBox { Text = connection.DisplayName, PlaceholderText = "Optional" });
        _profile = AddField("Credential profile", new FluentDropDown());
        _profile.SetItems(_profiles.Select(Describe).Prepend("None: ask, or use a password saved for this PC"),
            _profiles.ToList().FindIndex(p => p.Id == connection.CredentialProfileId) + 1);
        _user = AddField("User name", new FluentTextBox { Text = connection.UserName ?? "", PlaceholderText = @"Optional, e.g. AD\admin" });
        _redirectCards = AddField("", new FluentCheckBox
        {
            Text = "Make my smart cards and security keys usable inside the session",
            Checked = connection.RedirectSmartCards,
        });
        _signInAtPc = AddField("", new FluentCheckBox
        {
            Text = "Sign in on the PC's own sign-in screen",
            Checked = connection.SignInAtPc,
        });
        _uncompressed = AddField("", new FluentCheckBox
        {
            Text = "Send the screen uncompressed (wired gigabit network only)",
            Checked = connection.VncUncompressed,
        });
        _signInNote = new Label { AutoSize = true, ForeColor = Ui.P.TextSecondary, Font = Ui.Caption, MaximumSize = new Size(Ui.Scale(this, 440), 0) };
        AddField("", _signInNote);
        _profile.SelectedIndexChanged += (_, _) => UpdateSignInNote();
        _signInAtPc.CheckedChanged += (_, _) => UpdateSignInNote();
        _uncompressed.CheckedChanged += (_, _) => UpdateSignInNote();
        _protocol.SelectedIndexChanged += (_, _) =>
        {
            // An account chosen for the other kind of connection (say a Windows one) isn't carried over to this one.
            _profile.SelectedIndex = 0;
            UpdateForProtocol();
        };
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
        UpdateForProtocol();
        ActiveControl = _host;
    }

    private ConnectionProtocol ChosenProtocol => _protocol.SelectedIndex == 1 ? ConnectionProtocol.Vnc : ConnectionProtocol.Rdp;

    /// <summary>A VNC PC has no smart cards, Windows sign-in screen or Hyper-V host; those options are greyed out for it.</summary>
    private void UpdateForProtocol()
    {
        var vnc = ChosenProtocol == ConnectionProtocol.Vnc;
        _host.PlaceholderText = vnc ? "mac-mini.local or 192.168.0.30 (port 5900 unless given)" : "server01.contoso.com or 192.168.0.20:3390";
        _user.PlaceholderText = vnc ? "Optional: the Mac's user name" : @"Optional, e.g. AD\admin";
        _redirectCards.Enabled = _signInAtPc.Enabled = _hyperVHost.Enabled = !vnc;
        _uncompressed.Enabled = vnc;
        UpdateSignInNote();
    }

    public Connection Result { get; private set; } = new();

    private CredentialProfile? ChosenProfile => _profile.SelectedIndex > 0 ? _profiles[_profile.SelectedIndex - 1] : null;

    /// <summary>A profile as listed in account pickers: its name, user name and whether it uses a smart card.</summary>
    internal static string Describe(CredentialProfile profile) => profile switch
    {
        { SmartCardOnly: true, UserName.Length: 0 } => $"{profile.Name} (smart card)",
        { SmartCardOnly: true } => $"{profile.Name} ({profile.UserName}, smart card)",
        _ => $"{profile.Name} ({profile.UserName})",
    };

    /// <summary>Explains how the PC signs in with the chosen profile (or none).</summary>
    private void UpdateSignInNote()
    {
        var profile = ChosenProfile;
        _user.Enabled = profile is null;
        if (ChosenProtocol == ConnectionProtocol.Vnc)
        {
            _signInNote.Text = "Connects with RDP Hub's VNC client. On a Mac, turn on Screen Sharing (System Settings → General → Sharing) " +
                "and sign in with an account on the Mac. Remote actions (Restart, Run command) work only on Windows PCs; Wake works " +
                "when the Mac allows wake for network access." +
                (_uncompressed.Checked
                    ? " Uncompressed: a Mac answers sooner, but full-screen changes use up to about 100 MB/s, so use it only on a wired gigabit network."
                    : "");
            return;
        }
        if (_signInAtPc.Checked)
        {
            _signInNote.Text = "Connects without Network Level Authentication and shows the PC's Windows sign-in screen, where you sign " +
                "in with a password, PIN or smart card as at its keyboard. The PC must allow connections without NLA. " +
                (profile is null ? "" : $"Remote actions still use the “{profile.Name}” profile.");
            return;
        }
        _signInNote.Text = profile switch
        {
            null => "The password is asked for once and can be saved in Windows Credential Manager. While no password is saved, " +
                "the sign-in prompt also has “Use smart card” for a smart card or security key.",
            { SmartCardOnly: true } p => $"The “{p.Name}” profile signs in with a smart card: Windows asks you to pick the certificate " +
                "and enter its PIN each time you connect. Remote actions on this PC use its saved or default admin account.",
            { } p => $"Signs in as {p.UserName} with the “{p.Name}” profile's saved password. Change it in File → Credentials.",
        };
    }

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

        var protocol = ChosenProtocol;
        var (host, port) = HostParsing.SplitHostPort(address, Connection.DefaultPortFor(protocol));
        if (!Core.Remote.RemoteTarget.IsSafeHost(host))
        {
            return "Use only letters, digits, dots, hyphens and underscores in the PC name (or an IP address).";
        }
        var vnc = protocol == ConnectionProtocol.Vnc;
        Result = _original with
        {
            Host = host,
            Port = port,
            Protocol = protocol,
            DisplayName = _name.Text.Trim(),
            UserName = string.IsNullOrWhiteSpace(_user.Text) ? null : _user.Text.Trim(),
            GroupId = _group.SelectedIndex > 0 ? _groups[_group.SelectedIndex - 1].Id : null,
            IsFavorite = _favorite.Checked,
            MacAddress = mac.Length == 0 ? null : Core.Remote.MacAddress.Normalize(mac),
            HyperVHost = !vnc && _hyperVHost.SelectedIndex > 0 ? _hostChoices[_hyperVHost.SelectedIndex - 1] : null,
            RedirectSmartCards = !vnc && _redirectCards.Checked,
            SignInAtPc = !vnc && _signInAtPc.Checked,
            VncUncompressed = vnc && _uncompressed.Checked,
            CredentialProfileId = ChosenProfile?.Id,
            // Saving it here means the user has checked it: agents no longer get the extra safeguards for it.
            Source = _original.Source == ConnectionSource.AddedByAgent ? ConnectionSource.Manual : _original.Source,
        };
        return null;
    }
}

/// <summary>Asks for an account for remote actions on a PC, or for "Run as" and the default admin account.</summary>
public sealed class CredentialDialog : DialogBase
{
    private readonly FluentTextBox _user;
    private readonly FluentTextBox _password;
    private readonly FluentCheckBox? _remember;
    private readonly FluentCheckBox? _useAsDefault;

    /// <param name="rememberText">Wording for the "Remember" checkbox (for a PC that signs in with a credential profile).</param>
    public CredentialDialog(Connection connection, string? userName, string? problem, bool offerDefault = false, string? rememberText = null)
        : this($"Sign in to {connection.Title}", userName, problem ?? $"Enter your credentials for {connection.Address}.", "Connect",
            offerRemember: true, offerDefault: offerDefault, rememberText: rememberText)
    {
    }

    public CredentialDialog(string title, string? userName, string note, string okText, bool offerRemember, bool offerDefault,
        bool defaultChecked = false, string? rememberText = null)
        : base(title, okText)
    {
        AddNote(note);
        _user = AddField("User name", new FluentTextBox { Text = userName ?? "", PlaceholderText = @"DOMAIN\user or user@domain" });
        _password = AddField("Password", new FluentTextBox { UseSystemPasswordChar = true });
        if (offerRemember)
        {
            _remember = AddField("", new FluentCheckBox
            {
                Text = rememberText ?? "Remember for this PC (saved in Windows Credential Manager)",
                Checked = true,
            });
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
