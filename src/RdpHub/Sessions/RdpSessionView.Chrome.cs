using RdpHub.Platform;

namespace RdpHub.Sessions;

/// <summary>Session extras driven from the main window's menu bar.</summary>
public sealed partial class RdpSessionView
{
    /// <summary>
    /// Sends Ctrl+Alt+Del to the remote PC. Windows never lets programs inject the real combination, so this
    /// types Ctrl+Alt+End, which the RDP client translates into Ctrl+Alt+Del on the remote side.
    /// </summary>
    public override void SendCtrlAltDel()
    {
        if (State != SessionState.Connected)
        {
            return;
        }
        _rdp.Focus();
        try
        {
            KeyboardInput.SendChord(Keys.ControlKey, Keys.Menu, Keys.End);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Blocked (for example by a higher-integrity window in front); the user can press Ctrl+Alt+End themselves.
        }
    }
}
