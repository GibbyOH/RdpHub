namespace RdpHub.Core.Sessions;

/// <summary>
/// Which RDP disconnect codes mean the sign-in failed, from the documented OnDisconnected codes
/// (https://learn.microsoft.com/windows/win32/termserv/imstscaxevents-ondisconnected).
/// </summary>
public static class RdpSignInFailures
{
    private const int LogonFailure = 2055;
    private const int NoSuchUser = 2567;
    private const int AccountDisabled = 2823;
    private const int AccountLockedOut = 3335;
    private const int AccountExpired = 3591;
    private const int PasswordExpired = 3847;

    /// <summary>The sign-in failed, so the user is asked for an account again.</summary>
    public static bool IsSignInFailure(int reason) =>
        reason is LogonFailure or NoSuchUser or AccountDisabled or AccountLockedOut or AccountExpired or PasswordExpired;

    /// <summary>
    /// The user name or password itself was refused. A locked, disabled or expired account says nothing about the
    /// password, so a saved one is kept: it works again once the account does.
    /// </summary>
    public static bool IsWrongPassword(int reason) => reason == LogonFailure;
}
