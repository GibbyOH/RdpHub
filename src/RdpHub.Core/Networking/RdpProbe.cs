using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RdpHub.Core.Networking;

/// <summary>Security protocol the server picked during RDP negotiation (MS-RDPBCGR 2.2.1.2.1).</summary>
public enum RdpSecurity
{
    Unknown,
    StandardRdp,
    Tls,
    Nla,
    NlaExtended,
    RejectedRequest,
}

/// <param name="CertificateName">The host name in the server's TLS certificate (its own computer name), when it offered TLS.</param>
public sealed record ProbeResult(bool PortOpen, bool IsRdp, RdpSecurity Security, string? CertificateName = null)
{
    public static ProbeResult Closed { get; } = new(false, false, RdpSecurity.Unknown);
}

/// <summary>
/// Checks whether a host really speaks RDP, not just that TCP 3389 is open, by sending the
/// first packet of an RDP handshake (an X.224 Connection Request) and reading the reply.
/// No credentials are sent and no session is created. When the server picks TLS or NLA, the probe
/// also completes the TLS handshake to read the certificate's name, then hangs up.
/// </summary>
public static class RdpProbe
{
    private const byte TpktVersion = 0x03;
    private const byte X224ConnectionConfirm = 0xD0;
    private const byte NegotiationResponse = 0x02;
    private const byte NegotiationFailure = 0x03;

    /// <summary>TPKT + X.224 CR + RDP_NEG_REQ asking for TLS or CredSSP (NLA).</summary>
    public static ReadOnlyMemory<byte> ConnectionRequest { get; } = new byte[]
    {
        0x03, 0x00, 0x00, 0x13,                         // TPKT, length 19
        0x0E, 0xE0, 0x00, 0x00, 0x00, 0x00, 0x00,       // X.224 Connection Request
        0x01, 0x00, 0x08, 0x00, 0x03, 0x00, 0x00, 0x00, // RDP_NEG_REQ: PROTOCOL_SSL | PROTOCOL_HYBRID
    };

    public static async Task<ProbeResult> ProbeAsync(IPAddress address, int port, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        using var client = new TcpClient(address.AddressFamily);
        try
        {
            await client.ConnectAsync(address, port, timeoutSource.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return ProbeResult.Closed;
        }

        try
        {
            var stream = client.GetStream();
            await stream.WriteAsync(ConnectionRequest, timeoutSource.Token).ConfigureAwait(false);
            var buffer = new byte[64];
            var read = await stream.ReadAtLeastAsync(buffer, 11, throwOnEndOfStream: false, timeoutSource.Token).ConfigureAwait(false);
            var result = ParseResponse(buffer.AsSpan(0, read));
            if (result.Security is RdpSecurity.Tls or RdpSecurity.Nla or RdpSecurity.NlaExtended)
            {
                var name = await ReadCertificateNameAsync(stream, address, timeoutSource.Token).ConfigureAwait(false);
                return result with { CertificateName = name };
            }
            return result;
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Port answered but did not complete the handshake: something is listening, maybe not RDP.
            return new ProbeResult(true, false, RdpSecurity.Unknown);
        }
    }

    /// <summary>
    /// Completes a TLS handshake only to read the server's certificate. The certificate is not trusted for
    /// anything: it just labels the machine. Real connections still verify it through the RDP control.
    /// </summary>
    private static async Task<string?> ReadCertificateNameAsync(Stream stream, IPAddress address, CancellationToken cancellationToken)
    {
        try
        {
            await using var tls = new SslStream(stream, leaveInnerStreamOpen: true);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = address.ToString(),
                RemoteCertificateValidationCallback = static (_, _, _, _) => true,
            }, cancellationToken).ConfigureAwait(false);
            if (tls.RemoteCertificate is null)
            {
                return null;
            }
            using var certificate = new X509Certificate2(tls.RemoteCertificate);
            return CertificateHostName(certificate);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or SocketException or CryptographicException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>The certificate's DNS name (or common name), if it is a plausible host name.</summary>
    public static string? CertificateHostName(X509Certificate2 certificate)
    {
        var name = certificate.GetNameInfo(X509NameType.DnsName, forIssuer: false);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        }
        return IsHostName(name) ? name.Trim().TrimEnd('.').ToLowerInvariant() : null;
    }

    /// <summary>Letters, digits and hyphens in dot-separated labels; rejects wildcards, spaces and IP-looking values.</summary>
    public static bool IsHostName(string? value)
    {
        var name = value?.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(name) || name.Length > 253 || IPAddress.TryParse(name, out _))
        {
            return false;
        }
        return name.Split('.').All(label => label.Length is > 0 and <= 63
            && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            && label[0] != '-' && label[^1] != '-');
    }

    /// <summary>Interprets the server's reply to <see cref="ConnectionRequest"/>.</summary>
    public static ProbeResult ParseResponse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 11 || data[0] != TpktVersion || (data[5] & 0xF0) != X224ConnectionConfirm)
        {
            return new ProbeResult(true, false, RdpSecurity.Unknown);
        }

        // Old servers confirm without negotiation data: classic RDP security.
        if (data.Length < 19)
        {
            return new ProbeResult(true, true, RdpSecurity.StandardRdp);
        }

        var type = data[11];
        var value = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(15, 4));
        var security = type switch
        {
            NegotiationResponse => value switch
            {
                0 => RdpSecurity.StandardRdp,
                1 => RdpSecurity.Tls,
                2 => RdpSecurity.Nla,
                8 => RdpSecurity.NlaExtended,
                _ => RdpSecurity.Unknown,
            },
            NegotiationFailure => RdpSecurity.RejectedRequest,
            _ => RdpSecurity.Unknown,
        };
        return new ProbeResult(true, true, security);
    }
}
