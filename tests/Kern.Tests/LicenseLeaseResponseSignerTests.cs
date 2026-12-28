using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShouTech.App.Services;
using ShouTech.LicenseServer;
using Xunit;

namespace Kern.Tests;

public sealed class LicenseLeaseResponseSignerTests
{
    [Fact]
    public void SignedLease_IsVerifiableAndBoundToChallenge()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var lease = new SeatLease(
            "lease-1", "license-42", "ACC", "client-1",
            now, now.AddMinutes(10));

        var envelope = LicenseLeaseResponseSigner.Sign(
            lease, "server-east-1", "random-client-challenge", rsa);

        var wireJson = JsonSerializer.Serialize(envelope);
        using var wireDocument = JsonDocument.Parse(wireJson);
        Assert.True(wireDocument.RootElement.TryGetProperty("PayloadJson", out _));
        Assert.True(wireDocument.RootElement.TryGetProperty("Signature", out _));

        var signature = Convert.FromBase64String(envelope.Signature);
        Assert.True(rsa.VerifyData(
            Encoding.UTF8.GetBytes(envelope.PayloadJson),
            signature,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pss));

        using var payload = JsonDocument.Parse(envelope.PayloadJson);
        Assert.Equal("license-42", payload.RootElement.GetProperty("LicenseId").GetString());
        Assert.Equal("server-east-1", payload.RootElement.GetProperty("ServerIdentity").GetString());
        Assert.Equal("lease-1", payload.RootElement.GetProperty("LeaseId").GetString());
        Assert.Equal("ACC", payload.RootElement.GetProperty("FeatureCode").GetString());
        Assert.Equal("random-client-challenge", payload.RootElement.GetProperty("ChallengeNonce").GetString());
        Assert.Equal(1, payload.RootElement.GetProperty("SeatCount").GetInt32());
    }

    [Fact]
    public void SignedServerResponse_PassesTheErpLeaseVerifierForTheSameFeatureAndChallenge()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        const string challenge = "cmFuZG9tLWNsaWVudC1jaGFsbGVuZ2UtMDAwMDAwMDA=";
        var lease = new SeatLease(
            "lease-2", "license-42", "ACC", "client-1",
            now, now.AddMinutes(10));

        var envelope = LicenseLeaseResponseSigner.Sign(
            lease, "server-east-1", challenge, rsa);

        var validation = LicenseLeaseVerifier.Validate(
            JsonSerializer.Serialize(envelope),
            rsa.ExportSubjectPublicKeyInfoPem(),
            "license-42", "server-east-1", challenge, now, 5, "ACC");

        Assert.True(validation.IsValid);
        Assert.Equal("lease-2", validation.LeaseId);
        Assert.Equal("Valid", validation.FailureCode);
    }

    [Fact]
    public void Signer_RejectsLeaseLongerThanFifteenMinutes()
    {
        using var rsa = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var lease = new SeatLease("lease-1", "license-42", "ACC", "client-1", now, now.AddMinutes(16));

        Assert.Throws<ArgumentException>(() =>
            LicenseLeaseResponseSigner.Sign(lease, "server-east-1", "challenge", rsa));
    }

    [Fact]
    public void Signer_RejectsWeakRsaKey()
    {
        using var rsa = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        var lease = new SeatLease("lease-1", "license-42", "ACC", "client-1", now, now.AddMinutes(10));

        Assert.Throws<ArgumentException>(() =>
            LicenseLeaseResponseSigner.Sign(lease, "server-east-1", "challenge", rsa));
    }
}
