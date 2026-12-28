using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShouTech.App.Services;

/// <summary>
/// Verifies a short-lived seat lease signed by the license-server key
/// embedded in the vendor-signed entitlement. The challenge nonce binds
/// every response to one request; discovery metadata is never a trust root.
/// </summary>
public static class LicenseLeaseVerifier
{
    private static readonly TimeSpan AllowedClockSkew = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MaximumLeaseDuration = TimeSpan.FromMinutes(15);
    private const int MinimumRsaKeySizeBits = 3072;
    private const int MaximumEnvelopeLength = 96 * 1024;
    private const int MaximumPayloadLength = 64 * 1024;

    public static LicenseLeaseValidation Validate(
        string envelopeJson,
        string trustedServerPublicKeyPem,
        string expectedLicenseId,
        string expectedServerIdentity,
        string expectedChallengeNonce,
        DateTimeOffset nowUtc,
        int maximumSeats,
        string? expectedFeatureCode = null)
    {
        if (string.IsNullOrWhiteSpace(envelopeJson) ||
            envelopeJson.Length > MaximumEnvelopeLength ||
            string.IsNullOrWhiteSpace(trustedServerPublicKeyPem) ||
            string.IsNullOrWhiteSpace(expectedLicenseId) ||
            string.IsNullOrWhiteSpace(expectedServerIdentity) ||
            string.IsNullOrWhiteSpace(expectedChallengeNonce) ||
            maximumSeats < 1 ||
            (expectedFeatureCode is not null && string.IsNullOrWhiteSpace(expectedFeatureCode)))
            return LicenseLeaseValidation.Reject("InvalidRequest");

        LicenseLeaseEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<LicenseLeaseEnvelope>(envelopeJson);
        }
        catch (JsonException)
        {
            return LicenseLeaseValidation.Reject("MalformedEnvelope");
        }

        if (envelope is null ||
            string.IsNullOrWhiteSpace(envelope.PayloadJson) ||
            envelope.PayloadJson.Length > MaximumPayloadLength ||
            string.IsNullOrWhiteSpace(envelope.Signature))
            return LicenseLeaseValidation.Reject("MalformedEnvelope");

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(envelope.Signature);
        }
        catch (FormatException)
        {
            return LicenseLeaseValidation.Reject("MalformedSignature");
        }

        bool signatureValid;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(trustedServerPublicKeyPem);
            if (rsa.KeySize < MinimumRsaKeySizeBits)
                return LicenseLeaseValidation.Reject("InvalidTrustKey");
            if (signature.Length != rsa.KeySize / 8)
                return LicenseLeaseValidation.Reject("MalformedSignature");

            signatureValid = rsa.VerifyData(
                Encoding.UTF8.GetBytes(envelope.PayloadJson),
                signature,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pss);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return LicenseLeaseValidation.Reject("InvalidTrustKey");
        }
        if (!signatureValid)
            return LicenseLeaseValidation.Reject("SignatureInvalid");

        LicenseLeasePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<LicenseLeasePayload>(envelope.PayloadJson);
        }
        catch (JsonException)
        {
            return LicenseLeaseValidation.Reject("MalformedPayload");
        }

        if (payload is null ||
            !FixedEquals(payload.LicenseId, expectedLicenseId) ||
            !FixedEquals(payload.ServerIdentity, expectedServerIdentity) ||
            !FixedEquals(payload.ChallengeNonce, expectedChallengeNonce) ||
            (expectedFeatureCode is not null && !FixedEquals(payload.FeatureCode, expectedFeatureCode)))
            return LicenseLeaseValidation.Reject("BindingMismatch");

        if (payload.IssuedAtUtc.Offset != TimeSpan.Zero ||
            payload.ExpiresAtUtc.Offset != TimeSpan.Zero)
            return LicenseLeaseValidation.Reject("LeaseTimeInvalid");

        var now = nowUtc.ToUniversalTime();
        var issued = payload.IssuedAtUtc;
        var expires = payload.ExpiresAtUtc;
        if (issued > now + AllowedClockSkew ||
            expires <= now ||
            expires <= issued ||
            expires - issued > MaximumLeaseDuration)
            return LicenseLeaseValidation.Reject("LeaseTimeInvalid");

        if (string.IsNullOrWhiteSpace(payload.LeaseId) ||
            payload.SeatCount < 1 ||
            payload.SeatCount > maximumSeats)
            return LicenseLeaseValidation.Reject("SeatLimitExceeded");

        return new LicenseLeaseValidation(
            true, "Valid", payload.LeaseId, payload.ServerIdentity,
            issued, expires, payload.SeatCount);
    }

    private static bool FixedEquals(string? actual, string expected)
    {
        if (string.IsNullOrEmpty(actual) || string.IsNullOrEmpty(expected))
            return false;

        var left = Encoding.UTF8.GetBytes(actual);
        var right = Encoding.UTF8.GetBytes(expected);
        return left.Length == right.Length &&
               CryptographicOperations.FixedTimeEquals(left, right);
    }
}

public sealed class LicenseLeaseEnvelope
{
    public string PayloadJson { get; set; } = string.Empty;
    public string Signature { get; set; } = string.Empty;
}

public sealed class LicenseLeasePayload
{
    public string LicenseId { get; set; } = string.Empty;
    public string ServerIdentity { get; set; } = string.Empty;
    public string LeaseId { get; set; } = string.Empty;
    public string FeatureCode { get; set; } = string.Empty;
    public string ChallengeNonce { get; set; } = string.Empty;
    public DateTimeOffset IssuedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public int SeatCount { get; set; }
}

public sealed record LicenseLeaseValidation(
    bool IsValid,
    string FailureCode,
    string? LeaseId = null,
    string? ServerIdentity = null,
    DateTimeOffset? IssuedAtUtc = null,
    DateTimeOffset? ExpiresAtUtc = null,
    int SeatCount = 0)
{
    public static LicenseLeaseValidation Reject(string code) => new(false, code);
}
