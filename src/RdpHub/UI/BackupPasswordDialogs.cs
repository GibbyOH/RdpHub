using RdpHub.Core.Storage;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>Chooses the password that protects a new backup (typed twice).</summary>
public sealed class NewBackupPasswordDialog : DialogBase
{
    private readonly FluentTextBox _password;
    private readonly FluentTextBox _confirm;

    public NewBackupPasswordDialog() : base("Protect the backup", "Encrypt and save")
    {
        AddNote("The backup is encrypted with this password (AES-256). You'll need it to restore. " +
                "It can't be recovered if it's forgotten, so keep it somewhere safe, such as a password manager.");
        _password = AddField("Password", new FluentTextBox { UseSystemPasswordChar = true });
        _confirm = AddField("Type it again", new FluentTextBox { UseSystemPasswordChar = true });
        AddNote($"At least {BackupEncryption.MinPasswordLength} characters. A short phrase is easier to remember and harder to guess.");
        ActiveControl = _password;
    }

    public string Password => _password.Text;

    protected override string? ValidateInput() => BackupEncryption.ValidateNewPassword(_password.Text, _confirm.Text);
}

/// <summary>Asks for the password of an encrypted backup being restored.</summary>
public sealed class BackupPasswordDialog : DialogBase
{
    private readonly FluentTextBox _password;

    /// <param name="problem">Shown above the field, e.g. after a wrong password.</param>
    public BackupPasswordDialog(string fileName, string? problem) : base("Encrypted backup", "Open")
    {
        AddNote($"{fileName} is password protected. Enter the password it was saved with.");
        if (problem is not null)
        {
            AddNote(problem);
        }
        _password = AddField("Password", new FluentTextBox { UseSystemPasswordChar = true });
        ActiveControl = _password;
    }

    public string Password => _password.Text;

    protected override string? ValidateInput() => _password.Text.Length == 0 ? "Enter the password." : null;
}
