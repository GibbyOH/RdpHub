using System.Security.Cryptography;
using System.Text;

namespace RdpHub.Core.Vnc;

/// <summary>
/// Classic VNC password authentication (RFB security type 2, RFC 6143 §7.2.2): the 16-byte challenge encrypted with
/// DES, keyed by the first 8 characters of the password with each byte's bits reversed. Weak by design; servers that
/// only offer this should be reached over a trusted network.
/// </summary>
public static class VncPasswordAuth
{
    public const int ChallengeLength = 16;
    public const int MaxPasswordLength = 8;

    public static byte[] Respond(ReadOnlySpan<byte> challenge, string password)
    {
        if (challenge.Length != ChallengeLength)
        {
            throw new ArgumentException("A VNC challenge is 16 bytes.", nameof(challenge));
        }
        var key = Key(password);
        using var des = DES.Create();
        try
        {
            des.Key = key;
        }
        catch (CryptographicException)
        {
            // DES refuses a handful of "weak" keys, including the one an empty password makes.
            throw new VncAuthenticationException("That VNC password can't be used: enter the password set on the VNC server.");
        }
        return des.EncryptEcb(challenge, PaddingMode.None);
    }

    /// <summary>The DES key: the password's first 8 bytes (Latin-1, zero-padded), each with its bits mirrored.</summary>
    public static byte[] Key(string password)
    {
        var key = new byte[MaxPasswordLength];
        var bytes = Encoding.Latin1.GetBytes(password);
        for (var i = 0; i < Math.Min(bytes.Length, key.Length); i++)
        {
            key[i] = Mirror(bytes[i]);
        }
        return key;
    }

    private static byte Mirror(byte value)
    {
        var result = 0;
        for (var bit = 0; bit < 8; bit++)
        {
            result = (result << 1) | ((value >> bit) & 1);
        }
        return (byte)result;
    }
}
