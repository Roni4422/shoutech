using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class LicenseLeaseVerifierTests
{
    [Fact]
    public void ValidVendorBoundServerLease_IsAccepted()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(rsa, now, "nonce-123", "license-1", "server-1", "lease-1", 2);

        var result = LicenseLeaseVerifier.Validate(
            envelope, rsa.ExportSubjectPublicKeyInfoPem(), "license-1",
            "server-1", "nonce-123", now, 5);

        Assert.True(result.IsValid);
        Assert.Equal("lease-1", result.LeaseId);
        Assert.Equal(2, result.SeatCount);
    }

    [Fact]
    public void LeaseBoundToDifferentFeature_IsRejected()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(rsa, now, "nonce", "license-1", "server-1", "lease-1", 1);

        var result = LicenseLeaseVerifier.Validate(
            envelope, rsa.ExportSubjectPublicKeyInfoPem(), "license-1",
            "server-1", "nonce", now, 5, "INV");

        Assert.False(result.IsValid);
        Assert.Equal("BindingMismatch", result.FailureCode);
    }

    [Fact]
    public void LeaseWithReplayedOrForeignChallenge_IsRejected()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(rsa, now, "nonce-original", "license-1", "server-1", "lease-1", 1);

        var replay = LicenseLeaseVerifier.Validate(
            envelope, rsa.ExportSubjectPublicKeyInfoPem(), "license-1",
            "server-1", "nonce-new-request", now, 5);

        Assert.False(replay.IsValid);
        Assert.Equal("BindingMismatch", replay.FailureCode);
    }

    [Fact]
    public void LeaseSignedByUntrustedKey_IsRejected()
    {
        using var signer = RSA.Create(3072);
        using var attacker = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(signer, now, "nonce", "license-1", "server-1", "lease-1", 1);

        var result = LicenseLeaseVerifier.Validate(
            envelope, attacker.ExportSubjectPublicKeyInfoPem(), "license-1",
            "server-1", "nonce", now, 5);

        Assert.False(result.IsValid);
        Assert.Equal("SignatureInvalid", result.FailureCode);
    }

    [Fact]
    public void RsaKeyBelowMinimumStrength_IsRejected()
    {
        using var rsa = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(rsa, now, "nonce", "license-1", "server-1", "lease-1", 1);

        var result = LicenseLeaseVerifier.Validate(
            envelope, rsa.ExportSubjectPublicKeyInfoPem(), "license-1",
            "server-1", "nonce", now, 5);

        Assert.False(result.IsValid);
        Assert.Equal("InvalidTrustKey", result.FailureCode);
    }

    [Fact]
    public void NonUtcLeaseTimestamps_AreRejected()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(
            rsa, now.ToOffset(TimeSpan.FromHours(3)), "nonce",
            "license-1", "server-1", "lease-1", 1);

        var result = LicenseLeaseVerifier.Validate(
            envelope, rsa.ExportSubjectPublicKeyInfoPem(), "license-1",
            "server-1", "nonce", now, 5);

        Assert.False(result.IsValid);
        Assert.Equal("LeaseTimeInvalid", result.FailureCode);
    }

    [Fact]
    public void OversizedEnvelope_IsRejectedBeforeParsing()
    {
        using var rsa = RSA.Create(3072);
        var result = LicenseLeaseVerifier.Validate(
            new string('x', 100 * 1024), rsa.ExportSubjectPublicKeyInfoPem(),
            "license-1", "server-1", "nonce", DateTimeOffset.UtcNow, 5);

        Assert.False(result.IsValid);
        Assert.Equal("InvalidRequest", result.FailureCode);
    }

    [Fact]
    public void ExpiredOrOverlongLease_IsRejected()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var expired = CreateEnvelope(rsa, now.AddMinutes(-20), "nonce", "license-1", "server-1", "lease-1", 1, -1);
        var overlong = CreateEnvelope(rsa, now, "nonce", "license-1", "server-1", "lease-2", 1, 16);

        Assert.Equal("LeaseTimeInvalid", Validate(expired, rsa, now).FailureCode);
        Assert.Equal("LeaseTimeInvalid", Validate(overlong, rsa, now).FailureCode);
    }

    [Fact]
    public void SeatCountAboveEntitlementLimit_IsRejected()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(rsa, now, "nonce", "license-1", "server-1", "lease-1", 6);

        var result = LicenseLeaseVerifier.Validate(
            envelope, rsa.ExportSubjectPublicKeyInfoPem(), "license-1",
            "server-1", "nonce", now, 5);

        Assert.False(result.IsValid);
        Assert.Equal("SeatLimitExceeded", result.FailureCode);
    }

    private static LicenseLeaseValidation Validate(string envelope, RSA rsa, DateTimeOffset now)
        => LicenseLeaseVerifier.Validate(
            envelope, rsa.ExportSubjectPublicKeyInfoPem(), "license-1",
            "server-1", "nonce", now, 5);

    private static string CreateEnvelope(
        RSA rsa, DateTimeOffset issuedAt, string nonce, string licenseId,
        string serverIdentity, string leaseId, int seats, int durationMinutes = 10)
    {
        var payload = new LicenseLeasePayload
        {
            LicenseId = licenseId,
            ServerIdentity = serverIdentity,
            LeaseId = leaseId,
            FeatureCode = "ACC",
            ChallengeNonce = nonce,
            IssuedAtUtc = issuedAt,
            ExpiresAtUtc = issuedAt.AddMinutes(durationMinutes),
            SeatCount = seats
        };
        var payloadJson = JsonSerializer.Serialize(payload);
        var signature = rsa.SignData(
            Encoding.UTF8.GetBytes(payloadJson),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pss);
        return JsonSerializer.Serialize(new LicenseLeaseEnvelope
        {
            PayloadJson = payloadJson,
            Signature = Convert.ToBase64String(signature)
        });
    }
}
