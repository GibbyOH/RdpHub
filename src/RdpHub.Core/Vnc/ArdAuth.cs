using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace RdpHub.Core.Vnc;

/// <summary>
/// Apple Remote Desktop authentication (RFB security type 30), which macOS Screen Sharing uses to sign in with a Mac
/// user name and password. A Diffie-Hellman exchange over the server's prime gives a shared secret; its MD5 is an
/// AES-128 key that encrypts a 128-byte block holding the user name (first 64 bytes) and password (last 64 bytes),
/// each NUL-terminated and padded with random bytes. The client sends the encrypted block, then its public key.
/// </summary>
public static class ArdAuth
{
    public const int FieldLength = 64;
    public const int CredentialsLength = FieldLength * 2;

    /// <summary>The longest user name or password that fits its 64-byte field with the terminating NUL.</summary>
    public const int MaxFieldBytes = FieldLength - 1;

    /// <summary>Largest key the server may ask for: 4096 bits, well above Apple's 1024-bit group, so a bad length can't stall us.</summary>
    public const int MaxKeyLength = 512;

    /// <summary>What the client sends back: the encrypted credentials, then its public key (both padded to the key length).</summary>
    public sealed record Response(byte[] EncryptedCredentials, byte[] PublicKey);

    /// <param name="privateKey">For tests; a random key otherwise.</param>
    /// <param name="padding">For tests; random padding otherwise.</param>
    public static Response Respond(int generator, ReadOnlySpan<byte> prime, ReadOnlySpan<byte> serverPublicKey, string userName,
        string password, byte[]? privateKey = null, byte[]? padding = null)
    {
        var keyLength = prime.Length;
        if (keyLength is 0 or > MaxKeyLength || serverPublicKey.Length != keyLength)
        {
            throw new VncProtocolException($"The Mac sent an unusable sign-in key ({keyLength} bytes).");
        }
        var p = new BigInteger(prime, isUnsigned: true, isBigEndian: true);
        var serverKey = new BigInteger(serverPublicKey, isUnsigned: true, isBigEndian: true);
        if (p < 5 || generator < 2 || serverKey <= 1 || serverKey >= p - 1)
        {
            throw new VncProtocolException("The Mac sent an invalid sign-in key.");
        }

        // A private exponent as long as the prime, reduced into 2..p-2.
        var secret = new BigInteger(privateKey ?? RandomNumberGenerator.GetBytes(keyLength), isUnsigned: true, isBigEndian: true);
        secret = 2 + secret % (p - 3);
        var publicKey = BigInteger.ModPow(generator, secret, p);
        var shared = BigInteger.ModPow(serverKey, secret, p);

        var aesKey = MD5.HashData(ToFixed(shared, keyLength));
        var block = CredentialsBlock(userName, password, padding);
        try
        {
            using var aes = Aes.Create();
            aes.Key = aesKey;
            return new Response(aes.EncryptEcb(block, PaddingMode.None), ToFixed(publicKey, keyLength));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(block);
        }
    }

    /// <summary>The 128-byte plaintext: user name then password, each UTF-8, NUL-terminated and padded to 64 bytes.</summary>
    public static byte[] CredentialsBlock(string userName, string password, byte[]? padding = null)
    {
        var block = padding is { Length: CredentialsLength } ? (byte[])padding.Clone() : RandomNumberGenerator.GetBytes(CredentialsLength);
        WriteField(block.AsSpan(0, FieldLength), userName, "user name");
        WriteField(block.AsSpan(FieldLength, FieldLength), password, "password");
        return block;
    }

    private static void WriteField(Span<byte> field, string value, string what)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        try
        {
            if (bytes.Length > MaxFieldBytes)
            {
                throw new VncAuthenticationException($"That {what} is too long for a Mac sign-in (at most {MaxFieldBytes} bytes).");
            }
            bytes.CopyTo(field);
            field[bytes.Length] = 0;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>A number as big-endian bytes, left-padded with zeros to <paramref name="length"/>.</summary>
    public static byte[] ToFixed(BigInteger value, int length)
    {
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (bytes.Length > length)
        {
            throw new VncProtocolException("A sign-in key came out longer than the Mac's key length.");
        }
        var result = new byte[length];
        bytes.CopyTo(result, length - bytes.Length);
        return result;
    }
}
