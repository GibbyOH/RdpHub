using RdpHub.Core.Models;

namespace RdpHub.Core.Library;

/// <summary>Rules for credential profiles (the Credentials window): names are unique, ignoring case.</summary>
public static class CredentialProfileRules
{
    public const int MaxNameLength = 80;
    public const int MaxUserNameLength = 256;

    /// <summary>Why the profile can't be saved, or null when it can.</summary>
    /// <param name="originalId">The profile being edited (null for a new one), so keeping or re-casing its name is allowed.</param>
    /// <param name="hasPassword">A password was typed, or (when editing) one is already saved and kept.</param>
    /// <param name="smartCardOnly">The profile signs in with a smart card: the user name is optional and no password is needed.</param>
    public static string? Validate(string name, string userName, bool hasPassword, IReadOnlyList<CredentialProfile> existing, Guid? originalId,
        bool smartCardOnly = false)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return "Give the profile a name.";
        }
        if (trimmed.Length > MaxNameLength)
        {
            return $"Keep the name under {MaxNameLength} characters.";
        }
        var user = userName.Trim();
        if (user.Length == 0 && !smartCardOnly)
        {
            return "Enter a user name.";
        }
        if (user.Length > MaxUserNameLength)
        {
            return $"Keep the user name under {MaxUserNameLength} characters.";
        }
        if (!hasPassword && !smartCardOnly)
        {
            return "Enter the password.";
        }
        var clash = existing.FirstOrDefault(p => p.Id != originalId && string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        return clash is null ? null : $"You already have a profile called “{clash.Name}”.";
    }

    /// <summary>
    /// The name for an account saved from the sign-in prompt: its user name, numbered ("AD\admin (2)") when a profile
    /// already has that name. It can be renamed later in the Credentials window.
    /// </summary>
    public static string NameFor(string userName, IReadOnlyList<CredentialProfile> existing)
    {
        const int suffixRoom = 8;
        var baseName = userName.Trim();
        if (baseName.Length > MaxNameLength - suffixRoom)
        {
            baseName = baseName[..(MaxNameLength - suffixRoom)];
        }
        bool Taken(string name) => existing.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        var candidate = baseName;
        for (var n = 2; Taken(candidate); n++)
        {
            candidate = $"{baseName} ({n})";
        }
        return candidate;
    }

    /// <summary>
    /// The password profile that already signs in as this user, so saving the same account again from the sign-in prompt
    /// updates it instead of adding a copy. Smart card only profiles never match: they have no password to update.
    /// </summary>
    public static CredentialProfile? FindAccount(string userName, IReadOnlyList<CredentialProfile> existing) =>
        existing.FirstOrDefault(p => !p.SmartCardOnly && string.Equals(p.UserName, userName.Trim(), StringComparison.OrdinalIgnoreCase));
}
