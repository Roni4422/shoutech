using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShouTech.LicenseServer;

public sealed record SignedLicenseLeaseEnvelope(
    [property: JsonPropertyName("PayloadJson")] string PayloadJson,
    [property: JsonPropertyName("Signature")] string Signature);

public static class LicenseLeaseResponseSigner
{
    public static SignedLicenseLeaseEnvelope Sign(
        SeatLease lease,
        string serverIdentity,
        string challengeNonce,
        RSA signingKey)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(signingKey);
        if (string.IsNullOrWhiteSpace(serverIdentity) ||
            string.IsNullOrWhiteSpace(challengeNonce) ||
            lease.ExpiresAtUtc <= lease.IssuedAtUtc ||
            lease.ExpiresAtUtc - lease.IssuedAtUtc > LicenseSeatLedger.MaximumLeaseDuration ||
            signingKey.KeySize < 3072)
            throw new ArgumentException("The lease response signing inputs are invalid.");

        var payload = new LicenseLeasePayloadDocument(
            lease.LicenseId,
            serverIdentity,
            lease.LeaseId,
            lease.FeatureCode,
            challengeNonce,
            lease.IssuedAtUtc.ToUniversalTime(),
            lease.ExpiresAtUtc.ToUniversalTime(),
            1);
        var payloadJson = JsonSerializer.Serialize(payload);
        var signature = signingKey.SignData(
            Encoding.UTF8.GetBytes(payloadJson),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pss);
        return new SignedLicenseLeaseEnvelope(payloadJson, Convert.ToBase64String(signature));
    }

    private sealed record LicenseLeasePayloadDocument(
        string LicenseId,
        string ServerIdentity,
        string LeaseId,
        string FeatureCode,
        string ChallengeNonce,
        DateTimeOffset IssuedAtUtc,
        DateTimeOffset ExpiresAtUtc,
        int SeatCount);
}
