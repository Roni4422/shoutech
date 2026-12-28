using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace ShouTech.App.Services;

/// <summary>
/// Authenticated client transport for the ShouTech license-seat API.
/// The server certificate is validated by the operating-system trust
/// chain; the client certificate is presented through mutual TLS.
/// Signed lease responses are independently verified against the
/// vendor-signed entitlement snapshot before they are returned.
/// </summary>
public sealed class LicenseServerLeaseClient : IDisposable
{
    private const int MaximumResponseBytes = 96 * 1024;
    private readonly HttpClient _httpClient;
    private readonly Uri _baseUri;
    private readonly EntitlementSnapshot _entitlement;
    private bool _disposed;

    private LicenseServerLeaseClient(
        HttpClient httpClient,
        Uri baseUri,
        EntitlementSnapshot entitlement)
    {
        _httpClient = httpClient;
        _baseUri = baseUri;
        _entitlement = entitlement;
    }

    public static LicenseServerLeaseClient Create(
        EntitlementSnapshot entitlement,
        string serverHost,
        int serverPort,
        X509Certificate2 clientCertificate,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(entitlement);
        ArgumentNullException.ThrowIfNull(clientCertificate);

        if (!entitlement.IsUsable || entitlement.IsViewer ||
            string.IsNullOrWhiteSpace(entitlement.LicenseId) ||
            string.IsNullOrWhiteSpace(entitlement.LicenseServerIdentity) ||
            string.IsNullOrWhiteSpace(entitlement.LicenseServerSigningPublicKeyPem) ||
            entitlement.MaxUsers is not > 0 ||
            !entitlement.LicenseScope.Equals("LocalNetwork", StringComparison.OrdinalIgnoreCase) &&
            !entitlement.LicenseScope.Equals("Server", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The entitlement does not contain an eligible server-scoped license.");

        if (!clientCertificate.HasPrivateKey ||
            DateTime.UtcNow < clientCertificate.NotBefore.ToUniversalTime() ||
            DateTime.UtcNow >= clientCertificate.NotAfter.ToUniversalTime() ||
            !HasClientAuthenticationUsage(clientCertificate))
            throw new InvalidOperationException("A valid client-authentication certificate with an accessible private key is required.");

        if (!TryBuildBaseUri(serverHost, serverPort, out var baseUri))
            throw new ArgumentException("The license server endpoint must be a valid HTTPS host and port.", nameof(serverHost));

        var handler = new HttpClientHandler
        {
            ClientCertificateOptions = ClientCertificateOption.Manual,
            CheckCertificateRevocationList = true,
            SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        };
        handler.ClientCertificates.Add(clientCertificate);

        var httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(15)
        };

        return new LicenseServerLeaseClient(httpClient, baseUri, entitlement);
    }

    public async Task<LicenseLeaseCallResult> ClaimAsync(
        string featureCode,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var feature = NormalizeFeature(featureCode);
        if (!_entitlement.Modules.Contains(feature))
            return LicenseLeaseCallResult.Reject("FeatureNotLicensed");

        var challenge = CreateNonce();
        var request = new ClaimRequest(
            _entitlement.LicenseId!,
            feature,
            CreateNonce(),
            challenge);

        return await SendSignedLeaseAsync(
            "/v1/leases/claim", request, challenge, feature, cancellationToken).ConfigureAwait(false);
    }

    public async Task<LicenseLeaseCallResult> RenewAsync(
        string leaseId,
        string featureCode,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(leaseId) || leaseId.Length > 64)
            return LicenseLeaseCallResult.Reject("InvalidLeaseId");

        var feature = NormalizeFeature(featureCode);
        if (!_entitlement.Modules.Contains(feature))
            return LicenseLeaseCallResult.Reject("FeatureNotLicensed");

        var challenge = CreateNonce();
        var request = new RenewRequest(_entitlement.LicenseId!, leaseId.Trim(), challenge);
        return await SendSignedLeaseAsync(
            "/v1/leases/renew", request, challenge, feature, cancellationToken).ConfigureAwait(false);
    }

    public async Task<LicenseLeaseCallResult> ReleaseAsync(
        string leaseId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(leaseId) || leaseId.Length > 64)
            return LicenseLeaseCallResult.Reject("InvalidLeaseId");

        var request = new ReleaseRequest(_entitlement.LicenseId!, leaseId.Trim());
        using var response = await PostAsync("/v1/leases/release", request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return LicenseLeaseCallResult.Reject(await ReadFailureCodeAsync(response, cancellationToken).ConfigureAwait(false));

        var body = await ReadBoundedBodyAsync(response, cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(body);
            var status = document.RootElement.TryGetProperty("status", out var value)
                ? value.GetString()
                : null;
            return status is "Released" or "AlreadyReleased"
                ? LicenseLeaseCallResult.Released(leaseId.Trim())
                : LicenseLeaseCallResult.Reject("UnexpectedReleaseResponse");
        }
        catch (JsonException)
        {
            return LicenseLeaseCallResult.Reject("MalformedReleaseResponse");
        }
    }

    private async Task<LicenseLeaseCallResult> SendSignedLeaseAsync<TRequest>(
        string path,
        TRequest request,
        string challenge,
        string feature,
        CancellationToken cancellationToken)
    {
        using var response = await PostAsync(path, request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return LicenseLeaseCallResult.Reject(await ReadFailureCodeAsync(response, cancellationToken).ConfigureAwait(false));

        var body = await ReadBoundedBodyAsync(response, cancellationToken).ConfigureAwait(false);
        var validation = LicenseLeaseVerifier.Validate(
            body,
            _entitlement.LicenseServerSigningPublicKeyPem,
            _entitlement.LicenseId!,
            _entitlement.LicenseServerIdentity,
            challenge,
            DateTimeOffset.UtcNow,
            _entitlement.MaxUsers!.Value,
            feature);

        return validation.IsValid
            ? LicenseLeaseCallResult.Granted(validation)
            : LicenseLeaseCallResult.Reject(validation.FailureCode);
    }

    private async Task<HttpResponseMessage> PostAsync<TRequest>(
        string path,
        TRequest request,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(_baseUri, path);
        using var message = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(request),
                Encoding.UTF8,
                "application/json")
        };
        return await _httpClient.SendAsync(
            message,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ReadBoundedBodyAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
            throw new InvalidDataException("The license server response exceeds the allowed size.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            if (buffer.Length + read > MaximumResponseBytes)
                throw new InvalidDataException("The license server response exceeds the allowed size.");
            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static async Task<string> ReadFailureCodeAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var body = await ReadBoundedBodyAsync(response, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("code", out var code) &&
                code.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(code.GetString()))
                return code.GetString()!;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return "LicenseServerRequestFailed";
        }

        return $"LicenseServerHttp{(int)response.StatusCode}";
    }

    internal static bool TryBuildBaseUri(string? host, int port, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
            return false;

        var candidate = host.Trim();
        if (candidate.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var supplied) ||
                supplied.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(supplied.UserInfo) ||
                !string.IsNullOrEmpty(supplied.Query) ||
                !string.IsNullOrEmpty(supplied.Fragment) ||
                supplied.AbsolutePath is not ("" or "/"))
                return false;

            uri = new UriBuilder(supplied) { Path = "/", Query = string.Empty, Fragment = string.Empty }.Uri;
            return true;
        }

        if (candidate.Contains('/') || candidate.Contains('\\') ||
            candidate.Contains('@') || candidate.Any(char.IsWhiteSpace))
            return false;

        if (!Uri.TryCreate($"https://{candidate}:{port}/", UriKind.Absolute, out var result) ||
            result.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrEmpty(result.Host))
            return false;

        uri = result;
        return true;
    }

    private static bool HasClientAuthenticationUsage(X509Certificate2 certificate)
    {
        var extensions = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
        return extensions.Length > 0 &&
               extensions.SelectMany(extension => extension.EnhancedKeyUsages.Cast<Oid>())
                   .Any(oid => string.Equals(oid.Value, "1.3.6.1.5.5.7.3.2", StringComparison.Ordinal));
    }

    private static string NormalizeFeature(string featureCode)
    {
        if (string.IsNullOrWhiteSpace(featureCode) || featureCode.Length > 96 ||
            featureCode.Any(char.IsControl))
            throw new ArgumentException("A valid license feature code is required.", nameof(featureCode));
        return featureCode.Trim().ToUpperInvariant();
    }

    private static string CreateNonce()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _httpClient.Dispose();
    }

    private sealed record ClaimRequest(
        string LicenseId,
        string FeatureCode,
        string IdempotencyKey,
        string ChallengeNonce);

    private sealed record RenewRequest(
        string LicenseId,
        string LeaseId,
        string ChallengeNonce);

    private sealed record ReleaseRequest(string LicenseId, string LeaseId);
}

public sealed record LicenseLeaseCallResult(
    bool IsSuccess,
    string Status,
    string? LeaseId = null,
    DateTimeOffset? ExpiresAtUtc = null,
    int SeatCount = 0)
{
    internal static LicenseLeaseCallResult Granted(LicenseLeaseValidation validation)
        => new(true, "Granted", validation.LeaseId, validation.ExpiresAtUtc, validation.SeatCount);

    internal static LicenseLeaseCallResult Released(string leaseId)
        => new(true, "Released", leaseId);

    internal static LicenseLeaseCallResult Reject(string code)
        => new(false, code);
}
