namespace RdpHub.UI;

/// <summary>
/// Asked when quitting with sessions open. OK = disconnect all (they keep running), Yes = sign out of all
/// (their apps close), Cancel = stay.
/// </summary>
public sealed class QuitDialog : DialogBase
{
    public QuitDialog(IReadOnlyList<string> openSessions)
        : base("Quit RDP Hub", "Disconnect all")
    {
        AddNote($"{openSessions.Count} session(s) open: {string.Join(", ", openSessions)}");
        AddSection("Disconnect all");
        AddNote("The sessions keep running on their PCs, so you can pick up where you left off.");
        AddSection("Sign out of all");
        AddNote("Ends the sessions. Apps open in them close and unsaved work is lost.");
        AddFooterButton("Sign out of all", DialogResult.Yes);
    }

    protected override string? ValidateInput() => null;
}
