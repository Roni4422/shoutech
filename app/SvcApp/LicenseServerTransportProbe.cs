using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace ShouTech.App.Services;

/// <summary>
/// Performs a certificate-validating TLS handshake against a discovered
/// or explicitly configured license endpoint. This verifies transport
/// identity only; it does not authenticate a license account, claim a
/// seat, or grant an entitlement.
/// </summary>
public static class LicenseServerTransportProbe
{
    public static async Task<LicenseTlsProbeResult> VerifyTlsAsync(
        string connectHost,
        int port,
        string targetHost,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectHost))
            throw new ArgumentException("A connection host is required.", nameof(connectHost));
        if (string.IsNullOrWhiteSpace(targetHost))
            throw new ArgumentException("A TLS target host is required.", nameof(targetHost));
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        using var client = new TcpClient();
        await client.ConnectAsync(connectHost.Trim(), port, cancellationToken).ConfigureAwait(false);

        await using var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
        await tls.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions
            {
                TargetHost = targetHost.Trim(),
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.Online
            },
            cancellationToken).ConfigureAwait(false);

        var certificate = tls.RemoteCertificate;
        var fingerprint = certificate is null
            ? string.Empty
            : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(certificate.GetRawCertData()));

        return new LicenseTlsProbeResult(
            tls.SslProtocol.ToString(),
            certificate?.Subject ?? string.Empty,
            fingerprint);
    }
}

public sealed record LicenseTlsProbeResult(
    string Protocol,
    string CertificateSubject,
    string CertificateThumbprint);
