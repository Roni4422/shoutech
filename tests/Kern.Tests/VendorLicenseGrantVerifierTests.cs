using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShouTech.LicenseServer;
using Xunit;

namespace Kern.Tests;

public sealed class VendorLicenseGrantVerifierTests
{
    [Fact]
    public void ValidVendorSignedNetworkGrant_ProvidesSeatLimitOnlyFromSignedPayload()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(vendor, server, now, "LocalNetwork", 12);

        var result = VendorLicenseGrantVerifier.Validate(
            envelope, vendor.ExportSubjectPublicKeyInfoPem(), now);

        Assert.True(result.IsValid);
        Assert.Equal("Valid", result.FailureCode);
        Assert.NotNull(result.Grant);
        Assert.Equal("license-42", result.Grant.LicenseId);
        Assert.Equal(12, result.Grant.MaxUsers);
        Assert.Contains("ACC", result.Grant.Modules);
        Assert.Equal("server-east-1", result.Grant.LicenseServerIdentity);
    }

    [Fact]
    public void TamperedEnvelope_IsRejected()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var envelope = CreateEnvelope(vendor, server, DateTimeOffset.UtcNow, "Server", 8);
        using var document = JsonDocument.Parse(envelope);
        var root = document.RootElement;
        var tampered = JsonSerializer.Serialize(new
        {
            version = 2,
            installationId = root.GetProperty("installationId").GetString(),
            fingerprint = JsonSerializer.Deserialize<Dictionary<string, string>>(root.GetProperty("fingerprint").GetRawText()),
            nonce = root.GetProperty("nonce").GetString(),
            tag = root.GetProperty("tag").GetString(),
            payload = root.GetProperty("payload").GetString(),
            signature = Convert.ToBase64String(new byte[384])
        });

        var result = VendorLicenseGrantVerifier.Validate(
            tampered, vendor.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void DeviceScopedGrant_CannotBeRegisteredForNetworkSeats()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var envelope = CreateEnvelope(vendor, server, DateTimeOffset.UtcNow, "ThisDevice", 4);

        var result = VendorLicenseGrantVerifier.Validate(
            envelope, vendor.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow);

        Assert.False(result.IsValid);
        Assert.Equal("GrantNotEligibleForServer", result.FailureCode);
    }

    [Fact]
    public void ExpiredGrant_IsRejected()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(vendor, server, now.AddDays(-2), "Server", 5, now.AddDays(-1));

        var result = VendorLicenseGrantVerifier.Validate(
            envelope, vendor.ExportSubjectPublicKeyInfoPem(), now);

        Assert.False(result.IsValid);
        Assert.Equal("GrantNotEligibleForServer", result.FailureCode);
    }

    [Fact]
    public void PayloadFingerprintDifferentFromSignedEnvelope_IsRejected()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var envelope = CreateEnvelope(
            vendor, server, DateTimeOffset.UtcNow, "Server", 5, mismatchedPayloadFingerprint: true);

        var result = VendorLicenseGrantVerifier.Validate(
            envelope, vendor.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow);

        Assert.False(result.IsValid);
        Assert.Equal("GrantNotEligibleForServer", result.FailureCode);
    }

    [Fact]
    public void EmbeddedServerPrivateKey_IsRejected()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var envelope = CreateEnvelope(
            vendor, server, DateTimeOffset.UtcNow, "Server", 5, embedPrivateServerKey: true);

        var result = VendorLicenseGrantVerifier.Validate(
            envelope, vendor.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow);

        Assert.False(result.IsValid);
        Assert.Equal("GrantNotEligibleForServer", result.FailureCode);
    }

    [Fact]
    public void WeakServerSigningKey_IsRejectedEvenWhenVendorSignatureIsValid()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(2048);
        var envelope = CreateEnvelope(vendor, server, DateTimeOffset.UtcNow, "Server", 5);

        var result = VendorLicenseGrantVerifier.Validate(
            envelope, vendor.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow);

        Assert.False(result.IsValid);
        Assert.Equal("GrantNotEligibleForServer", result.FailureCode);
    }

    private static string CreateEnvelope(
        RSA vendor, RSA server, DateTimeOffset issuedAt, string scope,
        int maxUsers, DateTimeOffset? expiresAt = null,
        bool mismatchedPayloadFingerprint = false,
        bool embedPrivateServerKey = false)
    {
        var installationId = new string('a', 64);
        var fingerprint = new Dictionary<string, string>
        {
            ["MachineGuid"] = new string('b', 64),
            ["BaseBoardSerial"] = new string('c', 64),
            ["BiosSerial"] = new string('d', 64)
        };
        var payloadJson = JsonSerializer.Serialize(new
        {
            licenseId = "license-42",
            customer = "Example Customer",
            edition = "Enterprise",
            modules = new[] { "ACC", "INV", "POS" },
            maxUsers,
            maxCompanies = 3,
            maxDevices = 5,
            bindingMode = "Hardware",
            licenseScope = scope,
            licenseServerSigningPublicKeyPem = embedPrivateServerKey
                ? server.ExportPkcs8PrivateKeyPem()
                : server.ExportSubjectPublicKeyInfoPem(),
            licenseServerIdentity = "server-east-1",
            fingerprint = mismatchedPayloadFingerprint
                ? new Dictionary<string, string>(fingerprint, StringComparer.OrdinalIgnoreCase)
                    { ["MachineGuid"] = new string('e', 64) }
                : fingerprint,
            issuedAtUtc = issuedAt,
            expiresAtUtc = expiresAt ?? issuedAt.AddDays(90)
        });

        var fingerprintCanonical = string.Join(";", fingerprint
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value}"));
        var signerHash = SHA256.HashData(vendor.ExportSubjectPublicKeyInfo());
        var material = Encoding.UTF8.GetBytes(
            "ShouTech-License-v2\n" + Convert.ToHexString(signerHash) + "\n" +
            installationId + "\n" + fingerprintCanonical);
        var key = SHA256.HashData(material);
        CryptographicOperations.ZeroMemory(material);

        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(payloadJson);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(nonce, plain, cipher, tag);
        CryptographicOperations.ZeroMemory(key);

        var nonceText = Convert.ToBase64String(nonce);
        var tagText = Convert.ToBase64String(tag);
        var cipherText = Convert.ToBase64String(cipher);
        var canonical = string.Join("\n", "2", installationId,
            fingerprintCanonical, nonceText, tagText, cipherText);
        var signature = vendor.SignData(
            Encoding.UTF8.GetBytes(canonical), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        return JsonSerializer.Serialize(new
        {
            version = 2,
            installationId,
            fingerprint,
            nonce = nonceText,
            tag = tagText,
            payload = cipherText,
            signature = Convert.ToBase64String(signature)
        });
    }
}
