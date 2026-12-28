using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Haukcode.Mdns;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using ShouTech.LicenseServer;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(options => options.ServiceName = "ShouTech License Server");

var configuration = builder.Configuration;
var serverIdentity = Required(configuration["LicenseServer:ServerIdentity"], "LicenseServer:ServerIdentity");
if (serverIdentity.Length > 160 || serverIdentity.Any(char.IsControl))
    throw new InvalidOperationException("LicenseServer:ServerIdentity must be a stable identifier of at most 160 printable characters.");
var vendorPublicKeyPath = Required(configuration["LicenseServer:VendorPublicKeyPath"], "LicenseServer:VendorPublicKeyPath");
var vendorPublicKeyPem = await File.ReadAllTextAsync(vendorPublicKeyPath);
var tlsThumbprint = NormalizeThumbprint(Required(configuration["LicenseServer:TlsCertificateThumbprint"], "LicenseServer:TlsCertificateThumbprint"));
var signingThumbprint = NormalizeThumbprint(Required(configuration["LicenseServer:SigningCertificateThumbprint"], "LicenseServer:SigningCertificateThumbprint"));
if (string.Equals(tlsThumbprint, signingThumbprint, StringComparison.Ordinal))
    throw new InvalidOperationException("TLS and lease-signing certificates must be separate certificates.");

var adminThumbprints = ReadThumbprints(configuration.GetSection("LicenseServer:AdminClientCertificateThumbprints"));
var clientThumbprints = ReadThumbprints(configuration.GetSection("LicenseServer:ClientCertificateThumbprints"));
var allowedThumbprints = new HashSet<string>(adminThumbprints, StringComparer.OrdinalIgnoreCase);
allowedThumbprints.UnionWith(clientThumbprints);
if (adminThumbprints.Count == 0 || clientThumbprints.Count == 0)
    throw new InvalidOperationException("At least one admin and one client certificate thumbprint must be configured.");

var tlsCertificate = FindMachineCertificate(tlsThumbprint);
var signingCertificate = FindMachineCertificate(signingThumbprint);
if (!tlsCertificate.HasPrivateKey || !signingCertificate.HasPrivateKey)
    throw new InvalidOperationException("The configured LocalMachine certificates must have accessible private keys.");
if (!HasEndEntityCertificate(tlsCertificate) ||
    !HasEnhancedKeyUsage(tlsCertificate, "1.3.6.1.5.5.7.3.1"))
    throw new InvalidOperationException("The TLS certificate must be a trusted end-entity certificate with Server Authentication EKU.");
if (!HasEndEntityCertificate(signingCertificate) ||
    !HasDigitalSignatureKeyUsage(signingCertificate))
    throw new InvalidOperationException("The lease-signing certificate must be a trusted end-entity certificate with Digital Signature key usage.");

using (var vendorRsa = RSA.Create())
{
    vendorRsa.ImportFromPem(vendorPublicKeyPem);
    if (vendorRsa.KeySize < 3072)
        throw new InvalidOperationException("The vendor public trust key must be RSA-3072 or stronger.");
}

var signingKey = signingCertificate.GetRSAPrivateKey()
    ?? throw new InvalidOperationException("The lease-signing certificate must contain an RSA private key.");
if (signingKey.KeySize < 3072)
{
    signingKey.Dispose();
    throw new InvalidOperationException("The lease-signing private key must be RSA-3072 or stronger.");
}

using var signingPublicKey = signingCertificate.GetRSAPublicKey()
    ?? throw new InvalidOperationException("The lease-signing certificate must expose an RSA public key.");
var signingPublicKeyPem = signingPublicKey.ExportSubjectPublicKeyInfoPem();
var databasePath = configuration["LicenseServer:DatabasePath"];
if (string.IsNullOrWhiteSpace(databasePath))
{
    var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    databasePath = Path.Combine(programData, "ShouTech", "LicenseServer", "license-server.db");
}

var ledger = new LicenseSeatLedger(databasePath);
var grants = new LicenseGrantRegistry(databasePath);
await ledger.InitializeAsync();
await grants.InitializeAsync();

var runtime = new LicenseServerRuntime(
    serverIdentity, vendorPublicKeyPem, signingPublicKeyPem, signingKey);
builder.Services.AddSingleton(ledger);
builder.Services.AddSingleton(grants);
builder.Services.AddSingleton(runtime);

var port = configuration.GetValue("LicenseServer:Port", 8443);
if (port is < 1 or > 65535)
    throw new InvalidOperationException("LicenseServer:Port must be between 1 and 65535.");

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 300 * 1024;
    options.ListenAnyIP(port, listen => listen.UseHttps(https =>
    {
        https.ServerCertificate = tlsCertificate;
        https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
        https.CheckCertificateRevocation = true;
        https.ClientCertificateValidation = (certificate, _, errors) =>
            certificate is not null &&
            errors == System.Net.Security.SslPolicyErrors.None &&
            HasEndEntityCertificate(certificate) &&
            HasEnhancedKeyUsage(certificate, "1.3.6.1.5.5.7.3.2") &&
            allowedThumbprints.Contains(CertificateSha256Thumbprint(certificate));
    }));
});

var app = builder.Build();
app.Lifetime.ApplicationStopped.Register(() =>
{
    runtime.Dispose();
    signingCertificate.Dispose();
    tlsCertificate.Dispose();
});

app.Use(async (context, next) =>
{
    if (context.Request.Path.Equals("/healthz", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    var certificate = context.Connection.ClientCertificate;
    if (certificate is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    var thumbprint = CertificateSha256Thumbprint(certificate);
    if (!allowedThumbprints.Contains(thumbprint))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    context.Items["license-client-id"] = thumbprint;
    context.Items["license-client-admin"] = adminThumbprints.Contains(thumbprint);
    await next();
});

app.MapGet("/healthz", () => Results.Ok(new { status = "ok", service = "shoutech-license" }));

app.MapPost("/v1/admin/grants", async (
    HttpContext context,
    RegisterGrantRequest request,
    LicenseGrantRegistry registry,
    LicenseServerRuntime server) =>
{
    if (!IsAdmin(context))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var validation = VendorLicenseGrantVerifier.Validate(
        request.VendorEnvelopeJson, server.VendorPublicKeyPem, DateTimeOffset.UtcNow);
    if (!validation.IsValid || validation.Grant is null)
        return Results.BadRequest(new { code = validation.FailureCode });
    if (!FixedEquals(validation.Grant.LicenseServerIdentity, server.ServerIdentity))
        return Results.BadRequest(new { code = "WrongServerIdentity" });
    if (!server.MatchesSigningPublicKey(validation.Grant.LicenseServerSigningPublicKeyPem))
        return Results.BadRequest(new { code = "ServerSigningKeyMismatch" });

    var result = await registry.RegisterAsync(
        request.VendorEnvelopeJson, server.VendorPublicKeyPem,
        server.ServerIdentity, DateTimeOffset.UtcNow, context.RequestAborted);
    return result.Status switch
    {
        GrantRegistrationStatus.Registered or GrantRegistrationStatus.AlreadyRegistered
            => Results.Ok(new { status = result.Status.ToString(), licenseId = result.Grant?.LicenseId }),
        GrantRegistrationStatus.WrongServer => Results.BadRequest(new { code = "WrongServerIdentity" }),
        GrantRegistrationStatus.StaleGrant => Results.Conflict(new { code = "StaleGrant" }),
        _ => Results.BadRequest(new { code = "InvalidGrant" })
    };
});

app.MapPost("/v1/admin/grants/{licenseId}/revoke", async (
    HttpContext context,
    string licenseId,
    LicenseGrantRegistry registry) =>
{
    if (!IsAdmin(context))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var revoked = await registry.RevokeAsync(licenseId, DateTimeOffset.UtcNow, context.RequestAborted);
    return revoked
        ? Results.Ok(new { status = "Revoked", licenseId })
        : Results.NotFound(new { code = "ActiveGrantNotFound" });
});

app.MapGet("/v1/admin/grants/{licenseId}/seats", async (
    HttpContext context,
    string licenseId,
    LicenseSeatLedger seatLedger) =>
{
    if (!IsAdmin(context))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var leases = await seatLedger.GetActiveLeasesAsync(
        licenseId, DateTimeOffset.UtcNow, context.RequestAborted);
    var usage = leases
        .GroupBy(lease => lease.FeatureCode, StringComparer.OrdinalIgnoreCase)
        .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
        .Select(group => new
        {
            featureCode = group.Key,
            activeSeats = group.Count(),
            leases = group.Select(lease => new
            {
                lease.LeaseId,
                lease.ClientId,
                lease.IssuedAtUtc,
                lease.ExpiresAtUtc
            }).ToArray()
        }).ToArray();

    return Results.Ok(new { licenseId, activeSeats = leases.Count, features = usage });
});

app.MapPost("/v1/leases/claim", async (
    HttpContext context,
    ClaimLeaseRequest request,
    LicenseSeatLedger seatLedger,
    LicenseGrantRegistry registry,
    LicenseServerRuntime server) =>
{
    var clientId = GetClientId(context);
    if (clientId is null || !ValidChallenge(request.ChallengeNonce) ||
        !ValidChallenge(request.IdempotencyKey) ||
        string.IsNullOrWhiteSpace(request.LicenseId) || request.LicenseId.Length > 80 ||
        string.IsNullOrWhiteSpace(request.FeatureCode) || request.FeatureCode.Length > 96)
        return Results.BadRequest(new { code = "InvalidRequest" });

    var featureCode = request.FeatureCode.Trim().ToUpperInvariant();
    var grant = await registry.GetActiveAsync(request.LicenseId, server.VendorPublicKeyPem, server.ServerIdentity, DateTimeOffset.UtcNow, context.RequestAborted);
    if (grant is null)
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (!grant.Modules.Contains(featureCode))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (!server.MatchesSigningPublicKey(grant.ServerSigningPublicKeyPem))
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "License signing key mismatch.");

    var result = await seatLedger.ClaimAsync(
        grant.LicenseId, featureCode, clientId, request.IdempotencyKey,
        grant.MaxUsers, DateTimeOffset.UtcNow,
        cancellationToken: context.RequestAborted);
    if (result.Status != SeatOperationStatus.Granted || result.Lease is null)
        return result.Status switch
        {
            SeatOperationStatus.CapacityReached => Results.Conflict(new { code = "SeatCapacityReached", result.ActiveSeats, result.SeatLimit }),
            SeatOperationStatus.DuplicateRequest => Results.Conflict(new { code = "IdempotencyKeyConflict" }),
            _ => Results.BadRequest(new { code = result.Status.ToString() })
        };

    var currentGrant = await registry.GetActiveAsync(
        request.LicenseId, server.VendorPublicKeyPem, server.ServerIdentity,
        DateTimeOffset.UtcNow, context.RequestAborted);
    if (currentGrant is null || currentGrant.IssuedAtUtc != grant.IssuedAtUtc)
    {
        await seatLedger.ReleaseAsync(
            result.Lease.LeaseId, clientId, DateTimeOffset.UtcNow, context.RequestAborted);
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var signed = LicenseLeaseResponseSigner.Sign(
        result.Lease, server.ServerIdentity, request.ChallengeNonce, server.SigningKey);
    return Results.Ok(signed);
});

app.MapPost("/v1/leases/renew", async (
    HttpContext context,
    RenewLeaseRequest request,
    LicenseSeatLedger seatLedger,
    LicenseGrantRegistry registry,
    LicenseServerRuntime server) =>
{
    var clientId = GetClientId(context);
    if (clientId is null || !ValidChallenge(request.ChallengeNonce) ||
        string.IsNullOrWhiteSpace(request.LicenseId) || request.LicenseId.Length > 80 ||
        string.IsNullOrWhiteSpace(request.LeaseId) || request.LeaseId.Length > 64)
        return Results.BadRequest(new { code = "InvalidRequest" });

    var grant = await registry.GetActiveAsync(request.LicenseId, server.VendorPublicKeyPem, server.ServerIdentity, DateTimeOffset.UtcNow, context.RequestAborted);
    if (grant is null)
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var result = await seatLedger.RenewAsync(
        request.LeaseId, clientId, DateTimeOffset.UtcNow,
        cancellationToken: context.RequestAborted);
    if (result.Lease is null || !string.Equals(result.Lease.LicenseId, grant.LicenseId, StringComparison.Ordinal) ||
        !grant.Modules.Contains(result.Lease.FeatureCode))
        return Results.NotFound(new { code = "LeaseNotFound" });
    if (result.Status != SeatOperationStatus.Renewed)
        return result.Status == SeatOperationStatus.Expired
            ? Results.Conflict(new { code = "LeaseExpired" })
            : Results.NotFound(new { code = "LeaseNotFound" });
    var currentGrant = await registry.GetActiveAsync(
        request.LicenseId, server.VendorPublicKeyPem, server.ServerIdentity,
        DateTimeOffset.UtcNow, context.RequestAborted);
    if (currentGrant is null || currentGrant.IssuedAtUtc != grant.IssuedAtUtc)
    {
        await seatLedger.ReleaseAsync(
            result.Lease.LeaseId, clientId, DateTimeOffset.UtcNow, context.RequestAborted);
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }
    if (!server.MatchesSigningPublicKey(currentGrant.ServerSigningPublicKeyPem))
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "License signing key mismatch.");

    return Results.Ok(LicenseLeaseResponseSigner.Sign(
        result.Lease, server.ServerIdentity, request.ChallengeNonce, server.SigningKey));
});

app.MapPost("/v1/leases/release", async (
    HttpContext context,
    ReleaseLeaseRequest request,
    LicenseSeatLedger seatLedger) =>
{
    var clientId = GetClientId(context);
    if (clientId is null || string.IsNullOrWhiteSpace(request.LeaseId) || request.LeaseId.Length > 64 ||
        string.IsNullOrWhiteSpace(request.LicenseId) || request.LicenseId.Length > 80)
        return Results.BadRequest(new { code = "InvalidRequest" });

    var result = await seatLedger.ReleaseAsync(
        request.LeaseId, clientId, DateTimeOffset.UtcNow, context.RequestAborted);
    if (result.Lease is null || !string.Equals(result.Lease.LicenseId, request.LicenseId, StringComparison.Ordinal))
        return Results.NotFound(new { code = "LeaseNotFound" });

    return result.Status switch
    {
        SeatOperationStatus.Released or SeatOperationStatus.AlreadyReleased
            => Results.Ok(new { status = result.Status.ToString(), leaseId = request.LeaseId }),
        SeatOperationStatus.Expired => Results.Conflict(new { code = "LeaseExpired" }),
        _ => Results.NotFound(new { code = "LeaseNotFound" })
    };
});

MdnsAdvertiser? mdnsAdvertiser = null;
if (configuration.GetValue("LicenseServer:EnableMdnsAdvertisement", true))
{
    var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["product"] = "shoutech-erp",
        ["service"] = "license",
        ["protocol"] = "1",
        ["server-id"] = serverIdentity
    };
    var profile = new ServiceProfile(
        $"ShouTech License {serverIdentity}",
        "_shoutech-license._tcp",
        checked((ushort)port),
        properties,
        Dns.GetHostName());
    var advertiser = new MdnsAdvertiser(profile);
    mdnsAdvertiser = advertiser;
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try
        {
            advertiser.Start();
            app.Logger.LogInformation("ShouTech license discovery advertisement started.");
        }
        catch (Exception exception)
        {
            app.Logger.LogWarning(exception,
                "mDNS advertisement could not start; manually configured DNS endpoints remain available.");
        }
    });
    app.Lifetime.ApplicationStopped.Register(advertiser.Dispose);
}

await app.RunAsync();

static string Required(string? value, string settingName)
    => !string.IsNullOrWhiteSpace(value)
        ? value.Trim()
        : throw new InvalidOperationException($"Missing required setting: {settingName}");

static string NormalizeThumbprint(string? thumbprint)
    => new string((thumbprint ?? string.Empty).Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();

static HashSet<string> ReadThumbprints(IConfigurationSection section)
    => (section.Get<string[]>() ?? [])
        .Select(NormalizeThumbprint)
        .Where(value => value.Length == 64)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

static X509Certificate2 FindMachineCertificate(string thumbprint)
{
    using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
    store.Open(OpenFlags.ReadOnly);
    var certificate = store.Certificates
        .OfType<X509Certificate2>()
        .FirstOrDefault(candidate =>
            string.Equals(CertificateSha256Thumbprint(candidate), thumbprint, StringComparison.OrdinalIgnoreCase) &&
            candidate.HasPrivateKey &&
            candidate.NotBefore.ToUniversalTime() <= DateTime.UtcNow &&
            candidate.NotAfter.ToUniversalTime() > DateTime.UtcNow &&
            HasTrustedCertificateChain(candidate));
    return certificate ?? throw new InvalidOperationException(
        $"A valid LocalMachine\\My certificate with an accessible private key was not found for SHA-256 thumbprint {thumbprint}.");
}

static bool HasEndEntityCertificate(X509Certificate2 certificate)
    => certificate.Extensions.OfType<X509BasicConstraintsExtension>()
        .Any(extension => !extension.CertificateAuthority);

static bool HasEnhancedKeyUsage(X509Certificate2 certificate, string oid)
    => certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
        .Any(extension => extension.EnhancedKeyUsages.Cast<Oid>()
            .Any(usage => string.Equals(usage.Value, oid, StringComparison.Ordinal)));

static bool HasDigitalSignatureKeyUsage(X509Certificate2 certificate)
    => certificate.Extensions.OfType<X509KeyUsageExtension>()
        .Any(extension => extension.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature));

static string CertificateSha256Thumbprint(X509Certificate2 certificate)
    => NormalizeThumbprint(certificate.GetCertHashString(HashAlgorithmName.SHA256));

static bool HasTrustedCertificateChain(X509Certificate2 certificate)
{
    using var chain = new X509Chain();
    chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
    chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
    chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
    chain.ChainPolicy.UrlRetrievalTimeout = TimeSpan.FromSeconds(15);
    return chain.Build(certificate);
}

static bool IsAdmin(HttpContext context)
    => context.Items.TryGetValue("license-client-admin", out var value) && value is true;

static string? GetClientId(HttpContext context)
    => context.Items.TryGetValue("license-client-id", out var value) ? value as string : null;

static bool ValidChallenge(string? challenge)
{
    if (string.IsNullOrWhiteSpace(challenge) || challenge.Length > 128)
        return false;
    try
    {
        return Convert.FromBase64String(challenge).Length == 32;
    }
    catch (FormatException)
    {
        return false;
    }
}

static bool FixedEquals(string left, string right)
{
    var a = System.Text.Encoding.UTF8.GetBytes(left);
    var b = System.Text.Encoding.UTF8.GetBytes(right);
    return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
}

public sealed record RegisterGrantRequest(string VendorEnvelopeJson);
public sealed record ClaimLeaseRequest(string LicenseId, string FeatureCode, string IdempotencyKey, string ChallengeNonce);
public sealed record RenewLeaseRequest(string LicenseId, string LeaseId, string ChallengeNonce);
public sealed record ReleaseLeaseRequest(string LicenseId, string LeaseId);

public sealed class LicenseServerRuntime : IDisposable
{
    public LicenseServerRuntime(string serverIdentity, string vendorPublicKeyPem,
        string signingPublicKeyPem, RSA signingKey)
    {
        ServerIdentity = serverIdentity;
        VendorPublicKeyPem = vendorPublicKeyPem;
        SigningPublicKeyPem = signingPublicKeyPem;
        SigningKey = signingKey;
    }

    public string ServerIdentity { get; }
    public string VendorPublicKeyPem { get; }
    public string SigningPublicKeyPem { get; }
    public RSA SigningKey { get; }

    public bool MatchesSigningPublicKey(string publicKeyPem)
    {
        try
        {
            using var expected = RSA.Create();
            expected.ImportFromPem(publicKeyPem);
            var expectedBytes = expected.ExportSubjectPublicKeyInfo();
            var actualBytes = SigningKey.ExportSubjectPublicKeyInfo();
            return expectedBytes.Length == actualBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public void Dispose() => SigningKey.Dispose();
}
