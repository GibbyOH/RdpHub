using RdpHub.Core.Storage;
using RdpHub.UI;

namespace RdpHub;

/// <summary>
/// Backing up and restoring the library (groups and PCs, without user names or passwords). New backups are always
/// password protected; restore also reads older plain backups and library.json files.
/// </summary>
public sealed partial class MainForm
{
    private async Task BackUpLibraryAsync()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Back up PCs and groups",
            Filter = $"Encrypted RDP Hub backup (*{LibraryBackup.EncryptedExtension})|*{LibraryBackup.EncryptedExtension}",
            FileName = LibraryBackup.SuggestedFileName(DateTimeOffset.Now, encrypted: true),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        using var password = new NewBackupPasswordDialog();
        if (password.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var data = _data;
        var secret = password.Password;
        SetStatus("Encrypting the backup…");
        try
        {
            // Deriving the key takes a moment by design (it's what slows down password guessing).
            var text = await Task.Run(() => LibraryBackup.CreateEncrypted(data, DateTimeOffset.UtcNow, secret));
            await WriteFileSafelyAsync(dialog.FileName, text);
            SetStatus($"Backed up {data.Groups.Count} group(s) and {data.Connections.Count} PC(s) to {Path.GetFileName(dialog.FileName)}, " +
                      "encrypted with your password (no user names or passwords inside).");
        }
        catch (Exception ex)
        {
            SetStatus("Backup not saved.");
            MessageBox.Show(this, $"Couldn't save the backup:\n{ex.Message}", "Back up", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task RestoreLibraryAsync()
    {
        using var open = new OpenFileDialog
        {
            Title = "Restore from backup",
            Filter = $"RDP Hub backups (*{LibraryBackup.EncryptedExtension};*.json)|*{LibraryBackup.EncryptedExtension};*.json|All files (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (open.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        Core.Models.HubData backup;
        int skipped;
        try
        {
            if (new FileInfo(open.FileName).Length > LibraryBackup.MaxFileChars * 4L)
            {
                throw new InvalidDataException("This file is far too large to be an RDP Hub backup.");
            }
            var text = await File.ReadAllTextAsync(open.FileName);
            if (BackupEncryption.IsEncrypted(text))
            {
                if (await DecryptBackupAsync(text, Path.GetFileName(open.FileName)) is not { } plain)
                {
                    return;
                }
                text = plain;
            }
            backup = LibraryBackup.Read(text, out skipped);
        }
        catch (Exception ex)
        {
            // A backup file is untrusted input: whatever goes wrong reading it, say so rather than fail silently.
            SetStatus("Nothing restored.");
            MessageBox.Show(this, ex.Message, "Restore from backup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var pcs = backup.Connections.Select(c => string.IsNullOrWhiteSpace(c.DisplayName) ? c.Address : $"{c.DisplayName} ({c.Address})").ToArray();
        using var choice = new RestoreDialog(Path.GetFileName(open.FileName), backup.Groups.Count, pcs, skipped, _data.Connections.Count);
        switch (choice.ShowDialog(this))
        {
            case DialogResult.OK:
                var (merged, summary) = LibraryBackup.Merge(_data, backup);
                SaveLibrary(merged);
                SetStatus($"Restored: added {summary.GroupsAdded} group(s) and {summary.ConnectionsAdded} PC(s); " +
                          $"{backup.Connections.Count - summary.ConnectionsAdded} were already saved.");
                break;
            case DialogResult.Yes:
                if (SaveLibraryCopy() is not { } copy)
                {
                    return; // Never replace without a way back.
                }
                // Backups carry no credential profiles; keep yours (their passwords are still in Credential Manager).
                SaveLibrary(backup with { CredentialProfiles = _data.CredentialProfiles });
                SetStatus($"Replaced the library with {backup.Groups.Count} group(s) and {backup.Connections.Count} PC(s). " +
                          $"The previous library was saved as {copy}.");
                break;
            default:
                SetStatus("Nothing restored.");
                break;
        }
    }

    /// <summary>Asks for the password until it's right or the user cancels. Null when cancelled.</summary>
    /// <exception cref="InvalidDataException">The file is damaged or from a newer RDP Hub (asking again wouldn't help).</exception>
    private async Task<string?> DecryptBackupAsync(string text, string fileName)
    {
        string? problem = null;
        while (true)
        {
            using var ask = new BackupPasswordDialog(fileName, problem);
            if (ask.ShowDialog(this) != DialogResult.OK)
            {
                SetStatus("Nothing restored.");
                return null;
            }
            var secret = ask.Password;
            SetStatus("Decrypting the backup…");
            try
            {
                return await Task.Run(() => BackupEncryption.Decrypt(text, secret));
            }
            catch (BackupPasswordException ex)
            {
                problem = ex.Message + " Try again.";
            }
        }
    }

    private const int KeptLibraryCopies = 10;

    /// <summary>Keeps the newest pre-restore copies only; they hold the same data as library.json, in the same private folder.</summary>
    private static void PruneLibraryCopies(string folder)
    {
        foreach (var old in new DirectoryInfo(folder).GetFiles("library-before-restore-*.json")
                     .OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(KeptLibraryCopies))
        {
            try
            {
                old.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An old copy that can't be removed now is removed after a later restore.
            }
        }
    }

    /// <summary>Writes next to the target first and then moves it into place, so a failed write never damages an existing backup.</summary>
    private static async Task WriteFileSafelyAsync(string path, string text)
    {
        var temp = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, text);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Copies the current library.json (with user names) next to it before a replace. Returns the copy's path, or null if it failed.</summary>
    private string? SaveLibraryCopy()
    {
        if (!File.Exists(_libraryStore.FilePath))
        {
            return "(nothing to save: the library was empty)";
        }
        try
        {
            var folder = Path.Combine(Path.GetDirectoryName(_libraryStore.FilePath)!, "backups");
            Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, $"library-before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(_libraryStore.FilePath, copy);
            PruneLibraryCopies(folder);
            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't save a copy of the current library, so nothing was replaced:\n{ex.Message}",
                "Restore from backup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
    }
}
