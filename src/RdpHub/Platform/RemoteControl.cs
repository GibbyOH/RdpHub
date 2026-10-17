using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using RdpHub.Core.Remote;

namespace RdpHub.Platform;

/// <summary>Thrown when a remote PC rejects the account (so the caller can ask for other credentials).</summary>
public sealed class RemoteAccessDeniedException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Runs code with another account's credentials for network access only (LOGON32_LOGON_NEW_CREDENTIALS, the same
/// as "runas /netonly"). Local actions still run as you; the saved account is presented to the remote PC.
/// </summary>
public static class NetworkLogon
{
    private const int LogonNewCredentials = 9;
    private const int ProviderWinNt50 = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorLogonFailure = 1326;

    public static T Run<T>(StoredCredential? credential, Func<T> action)
    {
        try
        {
            if (credential is null)
            {
                return action();
            }
            var (domain, user) = AccountName.Split(credential.UserName);
            // Without a domain, "." targets the remote PC's own local accounts.
            domain ??= user.Contains('@') ? null : ".";
            if (!LogonUser(user, domain, credential.Password, LogonNewCredentials, ProviderWinNt50, out var token))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            using (token)
            {
                return WindowsIdentity.RunImpersonated(token, action);
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is ErrorAccessDenied or ErrorLogonFailure)
        {
            throw new RemoteAccessDeniedException(ex.Message, ex);
        }
    }

    public static void Run(StoredCredential? credential, Action action) => Run(credential, () => { action(); return 0; });

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LogonUserW")]
    private static extern bool LogonUser(string user, string? domain, string password, int logonType, int provider, out SafeAccessTokenHandle token);
}

/// <summary>Restart, shut down or cancel on a remote PC (the API behind "shutdown /m").</summary>
public static class RemotePower
{
    // Planned, "other" reason: shows up as a planned restart in the remote PC's event log.
    private const uint ReasonPlannedOther = 0x80000000;
    private const int ErrorNoShutdownInProgress = 1116;

    public static void Execute(string host, PowerAction action)
    {
        var delay = (uint)Math.Clamp(action.DelaySeconds, 0, PowerAction.MaxDelaySeconds);
        var message = delay > 0 ? action.Message : null; // Windows only shows the message during a countdown.
        if (!InitiateSystemShutdownEx(Unc(host), message, delay, action.ForceAppsClosed,
                action.Kind == PowerActionKind.Restart, ReasonPlannedOther))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    /// <returns>False when nothing was scheduled.</returns>
    public static bool Abort(string host)
    {
        if (AbortSystemShutdown(Unc(host)))
        {
            return true;
        }
        var error = Marshal.GetLastWin32Error();
        return error == ErrorNoShutdownInProgress ? false : throw new Win32Exception(error);
    }

    private static string Unc(string host)
    {
        RemoteTarget.EnsureSafe(host);
        return @"\\" + host;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "InitiateSystemShutdownExW")]
    private static extern bool InitiateSystemShutdownEx(string machine, string? message, uint timeout, bool forceAppsClosed, bool reboot, uint reason);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "AbortSystemShutdownW")]
    private static extern bool AbortSystemShutdown(string machine);
}

/// <summary>Signed-in sessions on a remote PC through the Remote Desktop Services API (what quser/logoff use).</summary>
public static class RemoteSessions
{
    private const int WtsUserName = 5;
    private const int WtsDomainName = 7;
    private const int WtsClientName = 10;
    private const int MessageBoxInformation = 0x40;

    public static IReadOnlyList<RemoteSession> List(string host) => WithServer(host, server =>
    {
        if (!WTSEnumerateSessions(server, 0, 1, out var buffer, out var count))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        try
        {
            var size = Marshal.SizeOf<WtsSessionInfo>();
            var sessions = new List<RemoteSession>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WtsSessionInfo>(buffer + i * size);
                sessions.Add(new RemoteSession(
                    info.SessionId,
                    QueryString(server, info.SessionId, WtsUserName),
                    QueryString(server, info.SessionId, WtsDomainName),
                    Marshal.PtrToStringUni(info.WinStationName) ?? "",
                    (SessionConnectState)info.State,
                    QueryString(server, info.SessionId, WtsClientName)));
            }
            return sessions;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    });

    public static void SignOut(string host, int sessionId) => WithServer(host, server =>
        WTSLogoffSession(server, sessionId, true) ? 0 : throw new Win32Exception(Marshal.GetLastWin32Error()));

    public static void SendMessage(string host, int sessionId, string title, string message) => WithServer(host, server =>
        WTSSendMessage(server, sessionId, title, title.Length * 2, message, message.Length * 2, MessageBoxInformation, 0, out _, false)
            ? 0
            : throw new Win32Exception(Marshal.GetLastWin32Error()));

    private static T WithServer<T>(string host, Func<IntPtr, T> action)
    {
        RemoteTarget.EnsureSafe(host);
        var server = WTSOpenServer(host);
        if (server == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        try
        {
            return action(server);
        }
        finally
        {
            WTSCloseServer(server);
        }
    }

    private static string? QueryString(IntPtr server, int sessionId, int infoClass)
    {
        if (!WTSQuerySessionInformation(server, sessionId, infoClass, out var buffer, out _))
        {
            return null;
        }
        try
        {
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WtsSessionInfo
    {
        public int SessionId;
        public IntPtr WinStationName;
        public int State;
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "WTSOpenServerW")]
    private static extern IntPtr WTSOpenServer(string serverName);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSCloseServer(IntPtr server);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "WTSEnumerateSessionsW")]
    private static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "WTSQuerySessionInformationW")]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "WTSSendMessageW")]
    private static extern bool WTSSendMessage(IntPtr server, int sessionId, string title, int titleLength, string message,
        int messageLength, int style, int timeout, out int response, bool wait);
}
