using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace RdpHub.Platform;

/// <summary>
/// The standard Windows Security sign-in prompt (the one mstsc shows), used for smart card PCs. It lists the
/// certificates on inserted smart cards and security keys (PIV cards, YubiKey, Windows Hello) and asks for the PIN.
/// A card choice comes back as a "marshaled" certificate user name plus the PIN, which Windows' own sign-in code
/// (CredSSP for Remote Desktop, LogonUser for remote actions) accepts in place of a user name and password.
/// Nothing is saved.
/// </summary>
public static class SmartCardPrompt
{
    private const int ErrorCancelled = 1223;
    private const int CredPackProtectedCredentials = 0x1;
    private const int MaxField = 513;

    /// <summary>Asks for a smart card (or, via "More choices", another account). Null if the user cancelled.</summary>
    public static StoredCredential? Ask(IWin32Window owner, string pcTitle, string? hint)
    {
        var info = new CredUiInfo
        {
            Size = Marshal.SizeOf<CredUiInfo>(),
            Parent = owner.Handle,
            Caption = "RDP Hub",
            Message = $"Sign in to {pcTitle} with your smart card or security key." + (hint is null ? "" : $"\n\n{hint}"),
        };
        uint package = 0;
        var save = false;
        var result = CredUIPromptForWindowsCredentials(ref info, 0, ref package, IntPtr.Zero, 0, out var buffer, out var size, ref save, 0);
        if (result == ErrorCancelled)
        {
            return null;
        }
        if (result != 0)
        {
            throw new Win32Exception(result);
        }

        var user = new StringBuilder(MaxField);
        var domain = new StringBuilder(MaxField);
        var secret = new StringBuilder(MaxField);
        try
        {
            int userLength = MaxField, domainLength = MaxField, secretLength = MaxField;
            if (!CredUnPackAuthenticationBuffer(CredPackProtectedCredentials, buffer, size, user, ref userLength, domain, ref domainLength, secret, ref secretLength))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            var name = domain.Length > 0 && !IsCardCredential(user.ToString()) ? $"{domain}\\{user}" : user.ToString();
            return new StoredCredential(name, secret.ToString());
        }
        finally
        {
            // Don't leave the PIN or password lying around in freed memory.
            ZeroMemory(buffer, (IntPtr)size);
            CoTaskMemFree(buffer);
            secret.Clear();
        }
    }

    /// <summary>True for the user name Windows makes for a smart card certificate (it starts with "@@").</summary>
    public static bool IsCardCredential(string? userName) =>
        !string.IsNullOrEmpty(userName) && CredIsMarshaledCredential(userName);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CredUiInfo
    {
        public int Size;
        public IntPtr Parent;
        public string Message;
        public string Caption;
        public IntPtr Banner;
    }

    [DllImport("credui.dll", CharSet = CharSet.Unicode)]
    private static extern int CredUIPromptForWindowsCredentials(ref CredUiInfo info, int authError, ref uint authPackage,
        IntPtr inAuthBuffer, uint inAuthBufferSize, out IntPtr outAuthBuffer, out uint outAuthBufferSize, ref bool save, int flags);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredUnPackAuthenticationBuffer(int flags, IntPtr authBuffer, uint authBufferSize,
        StringBuilder userName, ref int maxUserName, StringBuilder domainName, ref int maxDomainName, StringBuilder password, ref int maxPassword);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CredIsMarshaledCredentialW")]
    private static extern bool CredIsMarshaledCredential(string marshaledCredential);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr memory);

    [DllImport("kernel32.dll", EntryPoint = "RtlZeroMemory")]
    private static extern void ZeroMemory(IntPtr destination, IntPtr length);
}
