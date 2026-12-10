using System.ComponentModel;
using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.Platform;
using RdpHub.UI;

namespace RdpHub;

/// <summary>
/// Credential profiles: named accounts that PCs sign in with. The library keeps each profile's name and user name;
/// its password is in Windows Credential Manager under the profile's id.
/// </summary>
public sealed partial class MainForm : ICredentialProfileHost
{
    private CredentialsWindow? _credentialsWindow;

    /// <summary>One Credentials window; opening it again brings the existing one forward.</summary>
    private void ShowCredentials()
    {
        if (_credentialsWindow is { IsDisposed: false })
        {
            _credentialsWindow.Activate();
            return;
        }
        _credentialsWindow = new CredentialsWindow(this);
        _credentialsWindow.Show(this);
    }

    /// <summary>Keeps an open Credentials window in step with PCs edited elsewhere.</summary>
    private void RefreshCredentialsWindow()
    {
        if (_credentialsWindow is { IsDisposed: false } window) window.RefreshFromHost();
    }

    /// <summary>
    /// The profile a PC signs in with, or null. A PC an agent added never uses one until the user edits it: the agent
    /// chose that address, and ticking it in "Use on PCs…" isn't a review of it.
    /// </summary>
    private CredentialProfile? ActiveProfile(Connection connection)
    {
        var current = Current(connection) ?? connection;
        return current.Source == ConnectionSource.AddedByAgent ? null : _data.FindProfile(current.CredentialProfileId);
    }

    /// <summary>The PC's profile when it signs in with a saved password (not a smart card only one), or null.</summary>
    private CredentialProfile? PasswordProfile(Connection connection) =>
        ActiveProfile(connection) is { SmartCardOnly: false } profile ? profile : null;

    /// <summary>True when the PC's profile signs in with a smart card only, so connecting goes straight to the card prompt.</summary>
    private bool UsesCardProfile(Connection connection) => ActiveProfile(connection) is { SmartCardOnly: true };

    /// <summary>The account from the PC's password profile, or null when it has none (or its password is missing).</summary>
    private StoredCredential? ProfileCredential(Connection connection) =>
        PasswordProfile(connection) is { } profile ? ReadProfileCredential(profile) : null;

    /// <summary>
    /// "Remember" in a sign-in prompt: updates the PC's password profile if it has one, else saves the PC's own password
    /// (a smart card only profile never gets one).
    /// </summary>
    private void RememberCredential(Connection connection, StoredCredential credential)
    {
        try
        {
            if (PasswordProfile(connection) is { } profile)
            {
                CredentialStore.WriteProfile(profile.Id, credential);
                if (profile.UserName != credential.UserName.Trim())
                {
                    SaveLibrary(_data.WithProfile(profile with { UserName = credential.UserName.Trim() }));
                }
                return;
            }
            CredentialStore.Write(CredentialKey(connection), credential);
        }
        catch (Win32Exception ex)
        {
            SetStatus($"Couldn't save password: {ex.Message}");
        }
    }

    /// <summary>The "Remember" checkbox text for a PC that signs in with a profile; null for the usual wording.</summary>
    private string? RememberText(Connection connection) =>
        PasswordProfile(connection) is { } profile
            ? $"Update the “{profile.Name}” profile (used by {_data.ConnectionsUsing(profile.Id).Count} PC(s))"
            : null;

    /// <summary>
    /// Carries out what was chosen in the sign-in prompt and returns the account to sign in with: saves a new password
    /// typed for a saved account or for the PC, saves another account to the accounts if asked, and sets or clears the
    /// account the PC always uses. A save that fails is reported but still signs in with what was typed.
    /// </summary>
    private StoredCredential? ApplySignIn(Connection connection, SignInDialog dialog)
    {
        var typed = dialog.Password.Length > 0 ? dialog.Password : null;
        StoredCredential? credential;
        Guid? useProfile = null;
        try
        {
            switch (dialog.Choice)
            {
                case AccountChoice.Profile when dialog.Profile is { SmartCardOnly: true } card:
                    credential = StoredCredential.SmartCard;
                    useProfile = card.Id;
                    break;
                case AccountChoice.Profile when dialog.Profile is { } profile:
                    credential = typed is null ? ReadProfileCredential(profile) : new StoredCredential(profile.UserName, typed);
                    if (typed is not null) CredentialStore.WriteProfile(profile.Id, credential!);
                    useProfile = profile.Id;
                    break;
                case AccountChoice.PcPassword:
                    credential = typed is null ? OwnCredential(connection) : new StoredCredential(dialog.UserName, typed);
                    if (typed is not null) CredentialStore.Write(CredentialKey(connection), credential!);
                    break;
                default:
                    credential = new StoredCredential(dialog.UserName, dialog.Password);
                    if (dialog.SaveToAccounts) useProfile = SaveAccount(credential).Id;
                    break;
            }
        }
        catch (Win32Exception ex)
        {
            SetStatus($"Couldn't save the password in Credential Manager: {ex.Message}");
            credential = typed is null ? null : new StoredCredential(dialog.UserName, typed);
        }
        if (credential is null)
        {
            SetStatus("That account's saved password couldn't be read. Choose it again and enter the password.");
            return null;
        }
        KeepAccountChoice(connection, dialog, useProfile);
        return credential;
    }

    /// <summary>A saved account's user name and password, or null when its password is missing or unreadable.</summary>
    private static StoredCredential? ReadProfileCredential(CredentialProfile profile)
    {
        try
        {
            return CredentialStore.ReadProfile(profile.Id) is { } saved ? saved with { UserName = profile.UserName } : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves an account typed in the sign-in prompt: updates the saved account with the same user name, or adds a new one
    /// named after the user name. The password goes in first, so the library never lists an account without one.
    /// </summary>
    private CredentialProfile SaveAccount(StoredCredential credential)
    {
        var profile = CredentialProfileRules.FindAccount(credential.UserName, _data.CredentialProfiles)
            ?? CredentialProfile.Create(CredentialProfileRules.NameFor(credential.UserName, _data.CredentialProfiles), credential.UserName);
        CredentialStore.WriteProfile(profile.Id, credential);
        SaveLibrary(_data.WithProfile(profile));
        SetStatus($"Saved the account “{profile.Name}”. Rename or change it in File → Credentials.");
        return profile;
    }

    /// <summary>
    /// "Always sign in to this PC with this account": points the PC at the chosen saved account, or away from any
    /// (back to its own password) when that was chosen. Unticked on the account the PC uses now, the PC stops using it.
    /// </summary>
    private void KeepAccountChoice(Connection connection, SignInDialog dialog, Guid? chosenProfile)
    {
        if (Current(connection) is not { } current || current.Source == ConnectionSource.AddedByAgent)
        {
            return;
        }
        Guid? wanted = dialog.AlwaysUse
            ? dialog.Choice == AccountChoice.PcPassword ? null : chosenProfile ?? current.CredentialProfileId
            : chosenProfile is not null && chosenProfile == current.CredentialProfileId ? null : current.CredentialProfileId;
        if (wanted == current.CredentialProfileId)
        {
            return;
        }
        SaveLibrary(_data.WithConnection(current with { CredentialProfileId = wanted }));
        RefreshCredentialsWindow();
    }

    private static bool HasProfilePassword(Guid profileId)
    {
        try
        {
            return CredentialStore.ReadProfile(profileId) is not null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    IReadOnlyList<CredentialProfile> ICredentialProfileHost.Profiles => _data.CredentialProfiles;

    IReadOnlyList<Connection> ICredentialProfileHost.PcsUsing(Guid profileId) => _data.ConnectionsUsing(profileId);

    bool ICredentialProfileHost.HasPassword(Guid profileId) => HasProfilePassword(profileId);

    string? ICredentialProfileHost.SaveProfile(CredentialProfile profile, string? password)
    {
        try
        {
            if (profile.SmartCardOnly)
            {
                // The card's PIN is asked for each time; a password left from before the switch would never be used.
                CredentialStore.DeleteProfile(profile.Id);
                SaveLibrary(_data.WithProfile(profile));
                return null;
            }
            // Credential Manager keeps the user name next to the password, so rewrite it when only the name changed.
            var secret = password ?? CredentialStore.ReadProfile(profile.Id)?.Password;
            if (secret is null)
            {
                return "Enter the password.";
            }
            CredentialStore.WriteProfile(profile.Id, new StoredCredential(profile.UserName, secret));
        }
        catch (Win32Exception ex)
        {
            return $"Couldn't save the password in Credential Manager: {ex.Message}";
        }
        SaveLibrary(_data.WithProfile(profile));
        return null;
    }

    string? ICredentialProfileHost.DeleteProfile(Guid profileId)
    {
        try
        {
            CredentialStore.DeleteProfile(profileId);
        }
        catch (Win32Exception ex)
        {
            return $"Couldn't remove the password from Credential Manager: {ex.Message}";
        }
        SaveLibrary(_data.WithoutProfile(profileId));
        return null;
    }

    void ICredentialProfileHost.ChoosePcs(IWin32Window owner, CredentialProfile profile)
    {
        var using_ = _data.ConnectionsUsing(profile.Id).Select(c => c.Id).ToHashSet();
        using var picker = new PcPickerDialog(_data.Connections, _data.Groups, using_,
            $"Which PCs sign in with “{profile.Name}”?", "Save", allowNone: true);
        if (picker.ShowDialog(owner) != DialogResult.OK)
        {
            return;
        }
        var ticked = picker.Selected.Select(c => c.Id).ToHashSet();
        var changed = _data.Connections
            .Where(c => ticked.Contains(c.Id) != (c.CredentialProfileId == profile.Id))
            .Select(c => c with { CredentialProfileId = ticked.Contains(c.Id) ? profile.Id : null })
            .ToArray();
        if (changed.Length == 0)
        {
            return;
        }
        SaveLibrary(changed.Aggregate(_data, (data, c) => data.WithConnection(c)));
        SetStatus($"“{profile.Name}” is now used by {ticked.Count} PC(s).");
    }
}
