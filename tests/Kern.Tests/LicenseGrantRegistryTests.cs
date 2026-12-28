using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ShouTech.LicenseServer;
using Xunit;

namespace Kern.Tests;

public sealed class LicenseGrantRegistryTests
{
    [Fact]
    public async Task Register_PersistsOnlyVerifiedGrantAndUsesSignedSeatLimit()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(vendor, server, now);

        var path = Path.Combine(Path.GetTempPath(), $"shoutech-grants-{Guid.NewGuid():N}.db");
        try
        {
            var registry = new LicenseGrantRegistry(path);
            await registry.InitializeAsync();
            var result = await registry.RegisterAsync(
                envelope, vendor.ExportSubjectPublicKeyInfoPem(), "server-east-1", now);

            Assert.Equal(GrantRegistrationStatus.Registered, result.Status);
            Assert.Equal(9, result.Grant?.MaxUsers);

            var reopened = new LicenseGrantRegistry(path);
            await reopened.InitializeAsync();
            var persisted = await reopened.GetActiveAsync(
                "license-42", vendor.ExportSubjectPublicKeyInfoPem(), "server-east-1", now);

            Assert.NotNull(persisted);
            Assert.Equal(9, persisted.MaxUsers);
            Assert.Contains("ACC", persisted.Modules);

            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString()))
            {
                await connection.OpenAsync();
                await using var tamper = connection.CreateCommand();
                tamper.CommandText = """
                    UPDATE license_grants
                    SET max_users = 9999, modules_json = '["AI"]',
                        server_signing_public_key_pem = 'untrusted'
                    WHERE license_id = 'license-42';
                    """;
                await tamper.ExecuteNonQueryAsync();
            }

            var verifiedAgain = await reopened.GetActiveAsync(
                "license-42", vendor.ExportSubjectPublicKeyInfoPem(), "server-east-1", now);
            Assert.NotNull(verifiedAgain);
            Assert.Equal(9, verifiedAgain.MaxUsers);
            Assert.Contains("ACC", verifiedAgain.Modules);
            Assert.DoesNotContain("AI", verifiedAgain.Modules);
        }
        finally
        {
            DeleteDatabaseFiles(path);
        }
    }

    [Fact]
    public async Task Register_RejectsGrantForDifferentServerIdentity()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var path = Path.Combine(Path.GetTempPath(), $"shoutech-grants-{Guid.NewGuid():N}.db");
        try
        {
            var registry = new LicenseGrantRegistry(path);
            await registry.InitializeAsync();
            var result = await registry.RegisterAsync(
                CreateEnvelope(vendor, server, now),
                vendor.ExportSubjectPublicKeyInfoPem(), "server-west-1", now);

            Assert.Equal(GrantRegistrationStatus.WrongServer, result.Status);
        }
        finally
        {
            DeleteDatabaseFiles(path);
        }
    }

    [Fact]
    public async Task Register_IsIdempotentAndRevokedGrantCannotBeReactivatedByReplay()
    {
        using var vendor = RSA.Create(3072);
        using var server = RSA.Create(3072);
        var now = DateTimeOffset.UtcNow;
        var envelope = CreateEnvelope(vendor, server, now);
        var path = Path.Combine(Path.GetTempPath(), $"shoutech-grants-{Guid.NewGuid():N}.db");
        try
        {
            var registry = new LicenseGrantRegistry(path);
            await registry.InitializeAsync();
            var first = await registry.RegisterAsync(
                envelope, vendor.ExportSubjectPublicKeyInfoPem(), "server-east-1", now);
            var duplicate = await registry.RegisterAsync(
                envelope, vendor.ExportSubjectPublicKeyInfoPem(), "server-east-1", now);
            Assert.Equal(GrantRegistrationStatus.Registered, first.Status);
            Assert.Equal(GrantRegistrationStatus.AlreadyRegistered, duplicate.Status);

            Assert.True(await registry.RevokeAsync("license-42", now.AddMinutes(1)));
            Assert.Null(await registry.GetActiveAsync(
                "license-42", vendor.ExportSubjectPublicKeyInfoPem(), "server-east-1", now.AddMinutes(1)));

            var replay = await registry.RegisterAsync(
                envelope, vendor.ExportSubjectPublicKeyInfoPem(), "server-east-1", now.AddMinutes(2));
            Assert.Equal(GrantRegistrationStatus.StaleGrant, replay.Status);
        }
        finally
        {
            DeleteDatabaseFiles(path);
        }
    }

    private static string CreateEnvelope(RSA vendor, RSA server, DateTimeOffset issuedAt)
    {
        var installationId = new string('a', 64);
        var fingerprint = new Dictionary<string, string>
        {
            ["MachineGuid"] = new string('b', 64),
            ["BaseBoardSerial"] = new string('c', 64),
            ["BiosSerial"] = new string('d', 64)
        };
        var payload = JsonSerializer.Serialize(new
        {
            licenseId = "license-42",
            customer = "Example Customer",
            edition = "Enterprise",
            modules = new[] { "ACC", "INV" },
            maxUsers = 9,
            maxCompanies = 2,
            maxDevices = 4,
            bindingMode = "Hardware",
            licenseScope = "Server",
            licenseServerSigningPublicKeyPem = server.ExportSubjectPublicKeyInfoPem(),
            licenseServerIdentity = "server-east-1",
            fingerprint,
            issuedAtUtc = issuedAt,
            expiresAtUtc = issuedAt.AddDays(60)
        });
        var canonicalFingerprint = string.Join(";", fingerprint
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value}"));
        var signerHash = SHA256.HashData(vendor.ExportSubjectPublicKeyInfo());
        var material = Encoding.UTF8.GetBytes(
            "ShouTech-License-v2\n" + Convert.ToHexString(signerHash) + "\n" +
            installationId + "\n" + canonicalFingerprint);
        var key = SHA256.HashData(material);
        CryptographicOperations.ZeroMemory(material);

        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(payload);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(nonce, plaintext, cipher, tag);
        CryptographicOperations.ZeroMemory(key);

        var nonceText = Convert.ToBase64String(nonce);
        var tagText = Convert.ToBase64String(tag);
        var cipherText = Convert.ToBase64String(cipher);
        var signedText = string.Join("\n", "2", installationId,
            canonicalFingerprint, nonceText, tagText, cipherText);
        var signature = vendor.SignData(
            Encoding.UTF8.GetBytes(signedText),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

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

    private static void DeleteDatabaseFiles(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (var candidate in new[] { path, path + "-wal", path + "-shm" })
        {
            if (File.Exists(candidate))
                File.Delete(candidate);
        }
    }
}
