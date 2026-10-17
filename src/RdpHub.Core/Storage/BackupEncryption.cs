using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RdpHub.Core.Storage;

/// <summary>The password is wrong, or the encrypted file was changed after it was saved (the two can't be told apart).</summary>
public sealed class BackupPasswordException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Password protection for backup files. The key comes from the password with PBKDF2-HMAC-SHA256 and a random
/// 16-byte salt; the backup is sealed with AES-256-GCM and a random 12-byte nonce. GCM's 16-byte tag also covers
/// the file's settings (format, version, key derivation, iteration count, salt), so a wrong password or any change
/// to the file is detected and nothing partial is ever returned. The file is JSON so it can be recognised.
/// </summary>
public static class BackupEncryption
{
    public const string FormatName = "rdphub-backup-encrypted";
    public const int CurrentVersion = 1;
    public const string KdfName = "PBKDF2-SHA256";

    /// <summary>OWASP's recommendation for PBKDF2-HMAC-SHA256.</summary>
    public const int DefaultIterations = 600_000;

    /// <summary>Files claiming fewer rounds are refused (too weak), and more than <see cref="MaxIterations"/> (would hang).</summary>
    public const int MinIterations = 100_000;
    public const int MaxIterations = 10_000_000;

    public const int MinPasswordLength = 8;

    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;

    public static bool IsEncrypted(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject root
                && root["format"] is JsonValue format && format.TryGetValue<string>(out var name) && name == FormatName;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Why a new backup password can't be used, or null when it can.</summary>
    public static string? ValidateNewPassword(string password, string confirm)
    {
        if (password.Length == 0) return "Enter a password.";
        if (password.Length < MinPasswordLength) return $"Use at least {MinPasswordLength} characters.";
        return password == confirm ? null : "The passwords don't match.";
    }

    public static string Encrypt(string plaintext, string password, int iterations = DefaultIterations)
    {
        if (iterations is < MinIterations or > MaxIterations)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations));
        }
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var data = Encoding.UTF8.GetBytes(plaintext);
        var sealedData = new byte[data.Length];
        var tag = new byte[TagSize];
        var key = DeriveKey(password, salt, iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, data, sealedData, tag, AssociatedData(CurrentVersion, KdfName, iterations, salt));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(data);
        }

        var file = new JsonObject
        {
            ["format"] = FormatName,
            ["version"] = CurrentVersion,
            ["kdf"] = KdfName,
            ["iterations"] = iterations,
            ["salt"] = Convert.ToBase64String(salt),
            ["nonce"] = Convert.ToBase64String(nonce),
            ["tag"] = Convert.ToBase64String(tag),
            ["ciphertext"] = Convert.ToBase64String(sealedData),
        };
        return file.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <exception cref="InvalidDataException">Not an encrypted backup, damaged, or made by a newer RDP Hub.</exception>
    /// <exception cref="BackupPasswordException">Wrong password, or the file was changed.</exception>
    public static string Decrypt(string fileText, string password)
    {
        var (version, kdf, iterations, salt, nonce, tag, sealedData) = ParseFile(fileText);
        var data = new byte[sealedData.Length];
        var key = DeriveKey(password, salt, iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, sealedData, tag, data, AssociatedData(version, kdf, iterations, salt));
            return Encoding.UTF8.GetString(data);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new BackupPasswordException("Wrong password, or the backup file was changed after it was saved.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(data);
        }
    }

    private static (int Version, string Kdf, int Iterations, byte[] Salt, byte[] Nonce, byte[] Tag, byte[] Data) ParseFile(string text)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("This isn't an encrypted RDP Hub backup.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("This isn't an encrypted RDP Hub backup.", ex);
        }

        try
        {
            if (root["format"]?.GetValue<string>() != FormatName)
            {
                throw new InvalidDataException("This isn't an encrypted RDP Hub backup.");
            }
            var version = root["version"]?.GetValue<int>() ?? 0;
            if (version > CurrentVersion)
            {
                throw new InvalidDataException("This backup was made by a newer version of RDP Hub. Update RDP Hub, then restore it.");
            }
            if (version < 1)
            {
                throw new InvalidDataException("This encrypted backup is damaged (no version).");
            }
            var kdf = root["kdf"]?.GetValue<string>();
            if (kdf != KdfName)
            {
                throw new InvalidDataException($"This encrypted backup uses an unsupported key method ({kdf ?? "none"}).");
            }
            var iterations = root["iterations"]?.GetValue<int>() ?? 0;
            if (iterations is < MinIterations or > MaxIterations)
            {
                throw new InvalidDataException("This encrypted backup has unsafe settings and won't be opened.");
            }
            var salt = Bytes(root, "salt", SaltSize);
            var nonce = Bytes(root, "nonce", NonceSize);
            var tag = Bytes(root, "tag", TagSize);
            var data = Convert.FromBase64String(root["ciphertext"]?.GetValue<string>() ?? throw Damaged("ciphertext"));
            return (version, kdf, iterations, salt, nonce, tag, data);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("This encrypted backup is damaged.", ex);
        }
    }

    private static byte[] Bytes(JsonObject root, string name, int size)
    {
        var bytes = Convert.FromBase64String(root[name]?.GetValue<string>() ?? throw Damaged(name));
        return bytes.Length == size ? bytes : throw Damaged(name);
    }

    private static InvalidDataException Damaged(string part) => new($"This encrypted backup is damaged ({part}).");

    private static byte[] DeriveKey(string password, byte[] salt, int iterations)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, iterations, HashAlgorithmName.SHA256, KeySize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static byte[] AssociatedData(int version, string kdf, int iterations, byte[] salt) =>
        Encoding.UTF8.GetBytes($"{FormatName}|{version}|{kdf}|{iterations}|{Convert.ToBase64String(salt)}");
}
