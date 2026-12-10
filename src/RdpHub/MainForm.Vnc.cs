using RdpHub.Core.Models;

namespace RdpHub;

/// <summary>
/// Where VNC PCs (such as a Mac's Screen Sharing) differ from Windows ones: remote actions use Windows remote
/// administration (SMB, RPC, PowerShell remoting), so they are never sent to a VNC PC.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>
    /// Where a PC's own saved password lives in Credential Manager. A VNC PC's is kept apart from the Windows one for the
    /// same host, so a Windows password is never sent to the Mac's (or a VNC server's) sign-in, and the other way round.
    /// </summary>
    private static string CredentialKey(Connection connection) => connection.IsVnc ? "vnc:" + connection.Host : connection.Host;

    /// <summary>
    /// The Windows (RDP) PCs among <paramref name="targets"/>; says in the status bar which VNC PCs were left out of
    /// <paramref name="action"/>.
    /// </summary>
    private Connection[] WindowsOnly(IEnumerable<Connection> targets, string action)
    {
        var all = targets.ToArray();
        var vnc = all.Where(t => t.IsVnc).ToArray();
        if (vnc.Length > 0)
        {
            SetStatus($"{action} works only on Windows PCs, so it skipped {string.Join(", ", vnc.Select(t => t.Title))} (VNC).");
        }
        return all.Where(t => !t.IsVnc).ToArray();
    }
}
