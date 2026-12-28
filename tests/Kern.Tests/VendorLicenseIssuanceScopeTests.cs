using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class VendorLicenseIssuanceScopeTests
{
    [Fact]
    public void NetworkScope_EmbedsValidatedServerTrustIntoVendorSignedPayload()
    {
        using var server = RSA.Create(3072);
        var payload = ActivationCore.BuildLicensePayloadJsonDirect(
            "license-42", "Example Customer", "Enterprise",
            new List<string> { "ACC", "INV" }, 12, 3,
            DateTime.UtcNow, DateTime.UtcNow.AddDays(90), 14,
            Fingerprint(), licenseScope: "LocalNetwork",
            licenseServerSigningPublicKeyPem: server.ExportSubjectPublicKeyInfoPem(),
            licenseServerIdentity: "branch-hub-01");

        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        Assert.Equal("LocalNetwork", root.GetProperty("licenseScope").GetString());
        Assert.Equal("branch-hub-01", root.GetProperty("licenseServerIdentity").GetString());
        Assert.Equal(server.ExportSubjectPublicKeyInfoPem(),
            root.GetProperty("licenseServerSigningPublicKeyPem").GetString());
        Assert.Equal(12, root.GetProperty("maxUsers").GetInt32());
    }

    [Fact]
    public void NetworkScope_WithoutServerTrustMaterial_IsRejected()
    {
        using var server = RSA.Create(3072);
        Assert.Throws<ArgumentException>(() => ActivationCore.BuildLicensePayloadJsonDirect(
            "license-42", "Example Customer", "Enterprise",
            new List<string> { "ACC" }, 12, 3,
            DateTime.UtcNow, DateTime.UtcNow.AddDays(90), 14,
            Fingerprint(), licenseScope: "Server",
            licenseServerSigningPublicKeyPem: string.Empty,
            licenseServerIdentity: "server-01"));
    }

    [Fact]
    public void NetworkScope_RejectsServerPrivateKeyMaterial()
    {
        using var server = RSA.Create(3072);
        Assert.Throws<ArgumentException>(() => ActivationCore.BuildLicensePayloadJsonDirect(
            "license-42", "Example Customer", "Enterprise",
            new List<string> { "ACC" }, 12, 3,
            DateTime.UtcNow, DateTime.UtcNow.AddDays(90), 14,
            Fingerprint(), licenseScope: "Server",
            licenseServerSigningPublicKeyPem: server.ExportPkcs8PrivateKeyPem(),
            licenseServerIdentity: "server-01"));
    }

    [Fact]
    public void DeviceScope_RejectsAccidentalServerTrustMaterial()
    {
        using var server = RSA.Create(3072);
        Assert.Throws<ArgumentException>(() => ActivationCore.BuildLicensePayloadJsonDirect(
            "license-42", "Example Customer", "Enterprise",
            new List<string> { "ACC" }, 12, 3,
            DateTime.UtcNow, DateTime.UtcNow.AddDays(90), 14,
            Fingerprint(), licenseScope: "ThisDevice",
            licenseServerSigningPublicKeyPem: server.ExportSubjectPublicKeyInfoPem(),
            licenseServerIdentity: "server-01"));
    }

    private static Dictionary<string, string> Fingerprint() => new()
    {
        ["MachineGuid"] = new string('a', 64),
        ["BaseBoardSerial"] = new string('b', 64),
        ["BiosSerial"] = new string('c', 64)
    };
}
