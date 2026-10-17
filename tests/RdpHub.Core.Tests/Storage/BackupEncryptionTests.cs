using System.Text.Json.Nodes;
using RdpHub.Core.Models;
using RdpHub.Core.Storage;

namespace RdpHub.Core.Tests.Storage;

public sealed class BackupEncryptionTests
{
    // The lowest count Decrypt accepts, so the tests stay fast; real backups use DefaultIterations.
    private const int Fast = BackupEncryption.MinIterations;
    private const string Password = "correct horse battery";

    private static string Plain() => LibraryBackup.Create(
        HubData.Empty.WithConnection(new Connection { Host = "web01.corp.contoso.com", DisplayName = "2019 IIS" }),
        new DateTimeOffset(2026, 10, 16, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public void EncryptThenDecrypt_ReturnsTheOriginal()
    {
        var plain = Plain();

        var encrypted = BackupEncryption.Encrypt(plain, Password, Fast);

        Assert.True(BackupEncryption.IsEncrypted(encrypted));
        Assert.False(BackupEncryption.IsEncrypted(plain));
        Assert.Equal(plain, BackupEncryption.Decrypt(encrypted, Password));
    }

    [Fact]
    public void EncryptedFile_HidesTheLibrary()
    {
        var encrypted = BackupEncryption.Encrypt(Plain(), Password, Fast);

        Assert.DoesNotContain("web01", encrypted);
        Assert.DoesNotContain("2019 IIS", encrypted);
        Assert.Contains("\"format\": \"rdphub-backup-encrypted\"", encrypted);
    }

    [Fact]
    public void SamePasswordTwice_GivesDifferentFiles()
    {
        // A fresh salt and nonce every time, so identical libraries don't produce identical files.
        Assert.NotEqual(BackupEncryption.Encrypt(Plain(), Password, Fast), BackupEncryption.Encrypt(Plain(), Password, Fast));
    }

    [Theory]
    [InlineData("wrong password")]
    [InlineData("correct horse battery ")]
    [InlineData("")]
    public void WrongPassword_IsRefused(string attempt)
    {
        var encrypted = BackupEncryption.Encrypt(Plain(), Password, Fast);

        Assert.Throws<BackupPasswordException>(() => BackupEncryption.Decrypt(encrypted, attempt));
    }

    [Theory]
    [InlineData("ciphertext")]
    [InlineData("salt")]
    [InlineData("nonce")]
    [InlineData("tag")]
    public void ChangingAnyPartOfTheFile_IsDetected(string field)
    {
        var node = JsonNode.Parse(BackupEncryption.Encrypt(Plain(), Password, Fast))!;
        var bytes = Convert.FromBase64String(node[field]!.GetValue<string>());
        bytes[0] ^= 0x01;
        node[field] = Convert.ToBase64String(bytes);

        Assert.Throws<BackupPasswordException>(() => BackupEncryption.Decrypt(node.ToJsonString(), Password));
    }

    [Fact]
    public void LoweringTheIterationCountInTheFile_IsDetected()
    {
        // The settings are bound into the encryption, so they can't be weakened without breaking it.
        var node = JsonNode.Parse(BackupEncryption.Encrypt(Plain(), Password, Fast + 1))!;
        node["iterations"] = Fast;

        Assert.Throws<BackupPasswordException>(() => BackupEncryption.Decrypt(node.ToJsonString(), Password));
    }

    [Theory]
    [InlineData("{ \"format\": \"rdphub-backup-encrypted\", \"version\": 2 }")]
    [InlineData("{ \"format\": \"rdphub-backup-encrypted\", \"version\": 1, \"kdf\": \"PBKDF2-SHA256\", \"iterations\": 10, \"salt\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"nonce\": \"AAAAAAAAAAAAAAAA\", \"tag\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"ciphertext\": \"AA==\" }")]
    [InlineData("{ \"format\": \"rdphub-backup-encrypted\", \"version\": 1, \"kdf\": \"PBKDF2-SHA256\", \"iterations\": 999999999, \"salt\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"nonce\": \"AAAAAAAAAAAAAAAA\", \"tag\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"ciphertext\": \"AA==\" }")]
    [InlineData("{ \"format\": \"rdphub-backup-encrypted\", \"version\": 1, \"kdf\": \"PBKDF2-SHA256\", \"iterations\": 600000, \"salt\": \"AAAA\", \"nonce\": \"AAAAAAAAAAAAAAAA\", \"tag\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"ciphertext\": \"AA==\" }")]
    [InlineData("{ \"format\": \"rdphub-backup-encrypted\", \"version\": 1, \"kdf\": \"MD5\", \"iterations\": 600000, \"salt\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"nonce\": \"AAAAAAAAAAAAAAAA\", \"tag\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"ciphertext\": \"AA==\" }")]
    [InlineData("{ \"format\": \"rdphub-backup-encrypted\", \"version\": 1, \"kdf\": \"PBKDF2-SHA256\", \"iterations\": 600000, \"salt\": \"not base64!\", \"nonce\": \"AAAAAAAAAAAAAAAA\", \"tag\": \"AAAAAAAAAAAAAAAAAAAAAA==\", \"ciphertext\": \"AA==\" }")]
    public void DamagedOrUnsupportedFiles_AreRejectedBeforeTryingThePassword(string text)
    {
        Assert.Throws<InvalidDataException>(() => BackupEncryption.Decrypt(text, Password));
    }

    [Fact]
    public void RealBackups_UseTheStrongDefault()
    {
        var node = JsonNode.Parse(BackupEncryption.Encrypt(Plain(), Password))!;

        Assert.Equal(BackupEncryption.DefaultIterations, node["iterations"]!.GetValue<int>());
        Assert.True(BackupEncryption.DefaultIterations >= 600_000);
    }

    [Theory]
    [InlineData("", "", "Enter a password.")]
    [InlineData("short", "short", "Use at least 8 characters.")]
    [InlineData("long enough", "long enougj", "The passwords don't match.")]
    [InlineData("long enough", "long enough", null)]
    public void ValidateNewPassword(string password, string confirm, string? error)
    {
        Assert.Equal(error, BackupEncryption.ValidateNewPassword(password, confirm));
    }

    [Fact]
    public void EncryptedLibraryBackup_RestoresThroughRead()
    {
        var encrypted = LibraryBackup.CreateEncrypted(
            HubData.Empty.WithConnection(new Connection { Host = "srv", UserName = "AD\\me" }), DateTimeOffset.UtcNow, Password, Fast);

        var restored = LibraryBackup.Read(BackupEncryption.Decrypt(encrypted, Password));

        Assert.Equal("srv", Assert.Single(restored.Connections).Host);
        Assert.Null(restored.Connections[0].UserName);
    }
}
