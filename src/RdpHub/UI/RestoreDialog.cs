namespace RdpHub.UI;

/// <summary>
/// How to restore a backup. OK = add what's missing (keeps everything already saved), Yes = replace the whole
/// library with the backup (the current one is saved aside first), Cancel = do nothing. Lists the PCs in the backup
/// so the user can see exactly which machines will be added before anything is saved.
/// </summary>
public sealed class RestoreDialog : DialogBase
{
    private const int ListedPcs = 12;

    public RestoreDialog(string fileName, int backupGroups, IReadOnlyList<string> backupPcs, int skipped, int currentPcs)
        : base("Restore from backup", "Add missing")
    {
        AddNote($"{fileName}: {backupGroups} group(s) and {backupPcs.Count} PC(s). User names aren't in backups, and passwords are never in RDP Hub's files.");
        if (backupPcs.Count > 0)
        {
            AddNote("PCs in the backup: " + string.Join(", ", backupPcs.Take(ListedPcs)) +
                    (backupPcs.Count > ListedPcs ? $" and {backupPcs.Count - ListedPcs} more." : "."));
        }
        if (skipped > 0)
        {
            AddNote($"{skipped} entr{(skipped == 1 ? "y was" : "ies were")} left out: the address or port isn't valid, so it can't be restored safely.");
        }
        AddSection("Add missing");
        AddNote("Adds the groups and PCs you don't have yet. Your current PCs, their names and user names stay as they are.");
        AddSection("Replace all");
        AddNote($"Your library ({currentPcs} PC(s)) is replaced by the backup. A copy of the current library is saved first, " +
                "so this can be undone. Saved passwords in Windows Credential Manager still work.");
        AddFooterButton("Replace all", DialogResult.Yes);
    }

    protected override string? ValidateInput() => null;
}
