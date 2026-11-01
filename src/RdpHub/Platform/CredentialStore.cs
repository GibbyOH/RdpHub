using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace RdpHub.Platform;

public sealed record StoredCredential(string UserName, string Password)
{
    /// <summary>
    /// Sign in with a smart card or security key in the Remote Desktop control's own Windows Security prompt, as mstsc
    /// does. RDP Hub never sees the card or PIN, and nothing is saved.
    /// </summary>
    public static StoredCredential SmartCard { get; } = new("", "");

    /// <summary>
    /// Sign in on the PC's own Windows sign-in screen (password, PIN or smart card), as at its keyboard. RDP Hub sends no
    /// account and connects without Network Level Authentication.
    /// </summary>
    public static StoredCredential AtPc { get; } = new("", "");

    public bool IsSmartCard => ReferenceEquals(this, SmartCard);

    public bool IsAtPc => ReferenceEquals(this, AtPc);
}

/// <summary>
/// Saves passwords in Windows Credential Manager (protected by DPAPI for the signed-in user), under targets named
/// "RdpHub:&lt;host&gt;" for a PC's own password and "RdpHub/profile/&lt;id&gt;" for a credential profile. No password
/// is written to the app's own files.
/// </summary>
public static class CredentialStore
{
    private const int CredTypeGeneric = 1;
    private const int CredTypeDomainPassword = 2;
    private const int CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    // '/' can't appear in a host name, so this can never collide with a per-PC entry.
    private const string DefaultTarget = "RdpHub/default-admin-account";

    public static string TargetFor(string host) => "RdpHub:" + host.Trim().ToLowerInvariant();

    public static StoredCredential? Read(string host) => ReadTarget(TargetFor(host));

    public static void Write(string host, StoredCredential credential) => WriteTarget(TargetFor(host), credential);

    public static bool Delete(string host) => DeleteTarget(TargetFor(host));

    /// <summary>
    /// Removes the password Windows' own Remote Desktop Connection saved for the PC ("Remember me"), if any. The RDP control
    /// signs in with it without showing its prompt, so while it exists "Use smart card" never asks for the card or PIN.
    /// </summary>
    public static bool DeleteWindowsSaved(string host) => DeleteTarget("TERMSRV/" + host.Trim(), CredTypeDomainPassword);

    /// <summary>The account used for remote actions on PCs that have no password of their own saved.</summary>
    public static StoredCredential? ReadDefault() => ReadTarget(DefaultTarget);

    public static void WriteDefault(StoredCredential credential) => WriteTarget(DefaultTarget, credential);

    public static bool DeleteDefault() => DeleteTarget(DefaultTarget);

    // Credential profiles are keyed by id, so renaming a profile never moves its password.
    public static string ProfileTarget(Guid profileId) => $"RdpHub/profile/{profileId:N}";

    public static StoredCredential? ReadProfile(Guid profileId) => ReadTarget(ProfileTarget(profileId));

    public static void WriteProfile(Guid profileId, StoredCredential credential) => WriteTarget(ProfileTarget(profileId), credential);

    public static bool DeleteProfile(Guid profileId) => DeleteTarget(ProfileTarget(profileId));

    // The access token AI agents present to RDP Hub's agent (MCP) server.
    private const string AgentTokenTarget = "RdpHub/agent-token";

    public static string? ReadAgentToken() => ReadTarget(AgentTokenTarget)?.Password;

    public static void WriteAgentToken(string token) => WriteTarget(AgentTokenTarget, new StoredCredential("agent", token));

    private static StoredCredential? ReadTarget(string target)
    {
        if (!CredRead(target, CredTypeGeneric, 0, out var handle))
        {
            var error = Marshal.GetLastWin32Error();
            return error == ErrorNotFound ? null : throw new Win32Exception(error);
        }

        try
        {
            var cred = Marshal.PtrToStructure<NativeCredential>(handle);
            var password = cred.CredentialBlobSize > 0
                ? Marshal.PtrToStringUni(cred.CredentialBlob, (int)cred.CredentialBlobSize / 2)
                : "";
            return new StoredCredential(cred.UserName ?? "", password);
        }
        finally
        {
            CredFree(handle);
        }
    }

    private static void WriteTarget(string target, StoredCredential credential)
    {
        var blob = Encoding.Unicode.GetBytes(credential.Password);
        var blobPtr = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            var native = new NativeCredential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                UserName = credential.UserName,
                CredentialBlob = blobPtr,
                CredentialBlobSize = (uint)blob.Length,
                Persist = CredPersistLocalMachine,
                Comment = "Saved by RDP Hub",
            };
            if (!CredWrite(ref native, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            Marshal.Copy(new byte[blob.Length], 0, blobPtr, blob.Length); // Don't leave the password in freed memory.
            Array.Clear(blob);
            Marshal.FreeHGlobal(blobPtr);
        }
    }

    private static bool DeleteTarget(string target, int type = CredTypeGeneric)
    {
        if (CredDelete(target, type, 0))
        {
            return true;
        }
        var error = Marshal.GetLastWin32Error();
        return error == ErrorNotFound ? false : throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredReadW")]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredWriteW")]
    private static extern bool CredWrite(ref NativeCredential credential, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredDeleteW")]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
