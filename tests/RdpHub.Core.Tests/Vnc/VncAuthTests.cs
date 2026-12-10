using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using RdpHub.Core.Vnc;

namespace RdpHub.Core.Tests.Vnc;

public sealed class VncPasswordAuthTests
{
    [Fact]
    public void Key_MirrorsEachBitAndUsesFirstEightCharacters()
    {
        var key = VncPasswordAuth.Key("p1234567890");

        Assert.Equal(0x0E, key[0]); // 'p' = 0111 0000 -> 0000 1110
        Assert.Equal(0x8C, key[1]); // '1' = 0011 0001 -> 1000 1100
        Assert.Equal(8, key.Length);
    }

    [Fact]
    public void Respond_EncryptsChallengeWithMirroredKey()
    {
        var challenge = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();

        var response = VncPasswordAuth.Respond(challenge, "secret");

        using var des = DES.Create();
        des.Key = VncPasswordAuth.Key("secret");
        Assert.Equal(challenge, des.DecryptEcb(response, PaddingMode.None));
    }

    [Fact]
    public void Respond_EmptyPassword_ThrowsAuthenticationError()
    {
        Assert.Throws<VncAuthenticationException>(() => VncPasswordAuth.Respond(new byte[16], ""));
    }
}

public sealed class ArdAuthTests
{
    // RFC 2409 Oakley group 2 (1024-bit MODP), generator 2: the size macOS uses.
    private static readonly byte[] Prime = Convert.FromHexString(
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
        "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE65381FFFFFFFFFFFFFFFF");

    [Fact]
    public void Respond_ServerCanDecryptUserNameAndPassword()
    {
        var p = new BigInteger(Prime, isUnsigned: true, isBigEndian: true);
        var serverSecret = new BigInteger(RandomNumberGenerator.GetBytes(64), isUnsigned: true, isBigEndian: true);
        var serverPublic = ArdAuth.ToFixed(BigInteger.ModPow(2, serverSecret, p), Prime.Length);

        var response = ArdAuth.Respond(2, Prime, serverPublic, "josh", "pässword");

        Assert.Equal(Prime.Length, response.PublicKey.Length);
        var clientPublic = new BigInteger(response.PublicKey, isUnsigned: true, isBigEndian: true);
        var shared = ArdAuth.ToFixed(BigInteger.ModPow(clientPublic, serverSecret, p), Prime.Length);
        using var aes = Aes.Create();
        aes.Key = MD5.HashData(shared);
        var plain = aes.DecryptEcb(response.EncryptedCredentials, PaddingMode.None);
        Assert.Equal("josh", Field(plain, 0));
        Assert.Equal("pässword", Field(plain, 64));
    }

    [Fact]
    public void CredentialsBlock_NulTerminatesEachFieldAndKeepsPadding()
    {
        var padding = Enumerable.Repeat((byte)0xAA, 128).ToArray();

        var block = ArdAuth.CredentialsBlock("ab", "c", padding);

        Assert.Equal(new byte[] { (byte)'a', (byte)'b', 0, 0xAA }, block[..4]);
        Assert.Equal(new byte[] { (byte)'c', 0, 0xAA }, block[64..67]);
    }

    [Fact]
    public void CredentialsBlock_TooLong_Throws()
    {
        Assert.Throws<VncAuthenticationException>(() => ArdAuth.CredentialsBlock(new string('x', 64), "pw"));
    }

    [Fact]
    public void Respond_InvalidServerKey_Throws()
    {
        Assert.Throws<VncProtocolException>(() => ArdAuth.Respond(2, Prime, new byte[Prime.Length], "u", "p"));
        Assert.Throws<VncProtocolException>(() => ArdAuth.Respond(2, Prime, new byte[4], "u", "p"));
    }

    [Fact]
    public void ToFixed_LeftPadsWithZeros()
    {
        Assert.Equal(new byte[] { 0, 0, 1, 0 }, ArdAuth.ToFixed(256, 4));
    }

    private static string Field(byte[] block, int offset)
    {
        var field = block.AsSpan(offset, 64);
        return Encoding.UTF8.GetString(field[..field.IndexOf((byte)0)]);
    }
}
