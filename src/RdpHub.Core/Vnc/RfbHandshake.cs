using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace RdpHub.Core.Vnc;

/// <summary>What the client signs in with: a Mac user name and password, or only a VNC password.</summary>
public sealed record VncCredentials(string? UserName, string Password)
{
    public bool HasUserName => !string.IsNullOrWhiteSpace(UserName);
}

/// <summary>What the server said once signed in (ServerInit): its screen size, pixel format and name.</summary>
public sealed record VncServerInit(int Width, int Height, PixelFormat Format, string Name, int SecurityType);

/// <summary>
/// The RFB handshake (RFC 6143 §7.1–7.3): agree on a protocol version, sign in with the best security type both
/// sides support, then exchange ClientInit/ServerInit.
/// </summary>
public static partial class RfbHandshake
{
    public const byte SecurityInvalid = 0;
    public const byte SecurityNone = 1;
    public const byte SecurityVncPassword = 2;
    public const byte SecurityAppleRemoteDesktop = 30;

    [GeneratedRegex(@"^RFB (\d{3})\.(\d{3})\n$")]
    private static partial Regex VersionPattern();

    /// <summary>
    /// The version to reply with, as (major, minor) of the protocol actually spoken: 3.8 for 3.8 and later (macOS
    /// announces 3.889, Apple's own number for 3.8 with its extra security types), 3.7, or 3.3 for anything older.
    /// </summary>
    public static (int Major, int Minor) Negotiate(string banner)
    {
        var match = VersionPattern().Match(banner);
        if (!match.Success)
        {
            throw new VncProtocolException("That address didn't answer like a VNC server. Check the port (Screen Sharing uses 5900).");
        }
        var major = int.Parse(match.Groups[1].Value);
        var minor = int.Parse(match.Groups[2].Value);
        if (major != 3)
        {
            throw new VncProtocolException($"The VNC server speaks RFB {major}.{minor}, which RDP Hub doesn't support.");
        }
        return minor >= 8 ? (3, 8) : minor == 7 ? (3, 7) : (3, 3);
    }

    /// <summary>
    /// Picks how to sign in: no security when the server needs none; a Mac account (type 30) when a user name was given;
    /// otherwise the VNC password (type 2); type 30 last, where it then asks for a user name.
    /// </summary>
    public static byte ChooseSecurity(IReadOnlyCollection<byte> offered, VncCredentials credentials)
    {
        if (offered.Contains(SecurityNone))
        {
            return SecurityNone;
        }
        if (credentials.HasUserName && offered.Contains(SecurityAppleRemoteDesktop))
        {
            return SecurityAppleRemoteDesktop;
        }
        if (offered.Contains(SecurityVncPassword))
        {
            return SecurityVncPassword;
        }
        if (offered.Contains(SecurityAppleRemoteDesktop))
        {
            throw new VncAuthenticationException("This Mac signs in with a macOS account: enter its user name as well as the password.");
        }
        throw new VncProtocolException("The VNC server only offers sign-in methods RDP Hub doesn't support " +
            $"(security types {string.Join(", ", offered)}).");
    }

    public static async Task<VncServerInit> RunAsync(Stream stream, VncCredentials credentials, CancellationToken cancellationToken)
    {
        var reader = new RfbReader(stream);
        var banner = Encoding.ASCII.GetString(await reader.ReadBytesAsync(12, cancellationToken).ConfigureAwait(false));
        var (_, minor) = Negotiate(banner);
        await WriteAsync(stream, Encoding.ASCII.GetBytes($"RFB 003.{minor:000}\n"), cancellationToken).ConfigureAwait(false);

        var security = minor >= 7
            ? await ChooseFromListAsync(stream, reader, credentials, cancellationToken).ConfigureAwait(false)
            : await ReadAssignedAsync(reader, cancellationToken).ConfigureAwait(false);

        switch (security)
        {
            case SecurityVncPassword:
                var challenge = await reader.ReadBytesAsync(VncPasswordAuth.ChallengeLength, cancellationToken).ConfigureAwait(false);
                await WriteAsync(stream, VncPasswordAuth.Respond(challenge, credentials.Password), cancellationToken).ConfigureAwait(false);
                break;
            case SecurityAppleRemoteDesktop:
                await AppleSignInAsync(stream, reader, credentials, cancellationToken).ConfigureAwait(false);
                break;
        }
        // RFB 3.8 always reports the result; older versions skip it when no security was used.
        if (minor >= 8 || security != SecurityNone)
        {
            await ReadSecurityResultAsync(reader, minor, security, cancellationToken).ConfigureAwait(false);
        }

        await WriteAsync(stream, new byte[] { 1 }, cancellationToken).ConfigureAwait(false); // ClientInit: share the desktop.
        var width = await reader.ReadU16Async(cancellationToken).ConfigureAwait(false);
        var height = await reader.ReadU16Async(cancellationToken).ConfigureAwait(false);
        var format = PixelFormat.Read(await reader.ReadBytesAsync(PixelFormat.Size, cancellationToken).ConfigureAwait(false));
        var name = RfbReader.ForDisplay(await reader.ReadTextAsync(cancellationToken).ConfigureAwait(false));
        return new VncServerInit(width, height, format, name, security);
    }

    private static async Task<byte> ChooseFromListAsync(Stream stream, RfbReader reader, VncCredentials credentials, CancellationToken cancellationToken)
    {
        var count = await reader.ReadU8Async(cancellationToken).ConfigureAwait(false);
        if (count == 0)
        {
            throw new VncProtocolException($"The VNC server refused the connection: {RfbReader.ForDisplay(await reader.ReadTextAsync(cancellationToken).ConfigureAwait(false))}");
        }
        var offered = await reader.ReadBytesAsync(count, cancellationToken).ConfigureAwait(false);
        var chosen = ChooseSecurity(offered, credentials);
        await WriteAsync(stream, new[] { chosen }, cancellationToken).ConfigureAwait(false);
        return chosen;
    }

    /// <summary>RFB 3.3: the server decides the security type.</summary>
    private static async Task<byte> ReadAssignedAsync(RfbReader reader, CancellationToken cancellationToken)
    {
        var type = await reader.ReadU32Async(cancellationToken).ConfigureAwait(false);
        return type switch
        {
            SecurityInvalid => throw new VncProtocolException($"The VNC server refused the connection: {RfbReader.ForDisplay(await reader.ReadTextAsync(cancellationToken).ConfigureAwait(false))}"),
            SecurityNone or SecurityVncPassword => (byte)type,
            _ => throw new VncProtocolException($"The VNC server asked for a sign-in method RDP Hub doesn't support (security type {type})."),
        };
    }

    private static async Task AppleSignInAsync(Stream stream, RfbReader reader, VncCredentials credentials, CancellationToken cancellationToken)
    {
        var generator = await reader.ReadU16Async(cancellationToken).ConfigureAwait(false);
        var keyLength = await reader.ReadU16Async(cancellationToken).ConfigureAwait(false);
        if (keyLength is 0 or > ArdAuth.MaxKeyLength)
        {
            throw new VncProtocolException($"The Mac sent an unusable sign-in key length ({keyLength} bytes).");
        }
        var prime = await reader.ReadBytesAsync(keyLength, cancellationToken).ConfigureAwait(false);
        var serverKey = await reader.ReadBytesAsync(keyLength, cancellationToken).ConfigureAwait(false);
        var response = ArdAuth.Respond(generator, prime, serverKey, credentials.UserName?.Trim() ?? "", credentials.Password);
        await WriteAsync(stream, response.EncryptedCredentials.Concat(response.PublicKey).ToArray(), cancellationToken).ConfigureAwait(false);
    }

    private static async Task ReadSecurityResultAsync(RfbReader reader, int minor, byte security, CancellationToken cancellationToken)
    {
        var result = await reader.ReadU32Async(cancellationToken).ConfigureAwait(false);
        if (result == 0)
        {
            return;
        }
        var reason = minor >= 8 ? await TryReadReasonAsync(reader, cancellationToken).ConfigureAwait(false) : null;
        var what = security == SecurityAppleRemoteDesktop ? "user name or password" : "VNC password";
        throw new VncAuthenticationException(string.IsNullOrWhiteSpace(reason)
            ? $"The {what} was not accepted."
            : $"The {what} was not accepted: {reason}");
    }

    /// <summary>The failure reason, if the server sends one before closing (some just close).</summary>
    private static async Task<string?> TryReadReasonAsync(RfbReader reader, CancellationToken cancellationToken)
    {
        try
        {
            return RfbReader.ForDisplay(await reader.ReadTextAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is VncConnectionClosedException or IOException)
        {
            return null;
        }
    }

    internal static async Task WriteAsync(Stream stream, byte[] data, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static void WriteU16(Span<byte> destination, int value) => BinaryPrimitives.WriteUInt16BigEndian(destination, (ushort)value);
}
