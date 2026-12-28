// ========================================================================
// FILE: Services/ActivationCore.cs
// PROJECT: SHOUTECH ERP — activation-file flow beside the dongle
//          (owner directive 2026-12-02; docs/DEMO_TRIAL_STUDY.md)
//
// The customer-side app builds an activation REQUEST file with
// only the needed info — device fingerprint component HASHES (raw
// serials never leave the machine), company code/name, requested
// modules/limits, app version, trial/installation id — signed
// with the per-installation key. The vendor issues the signed
// activation (license) file from that request
// (dev/LicenseCreator issue --request); the customer imports
// it in LicenseWin, where signature + fingerprint are verified
// before anything applies (the existing import path).
//
// This file is BCL-only on purpose: dev/LicenseCreator links it
// so the vendor tool and the product share one request/issue
// core — a request means the same thing on both sides.
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShouTech.App.Services
{
    /// <summary>The activation request payload. Allowlist by
    /// construction: identity + binding + request scope only —
    /// no business data, no raw serials, no credentials.</summary>
    public sealed class ActivationRequestPayload
    {
        public string RequestId { get; set; } = string.Empty;
        /// <summary>SHA-256 hex of the installation public key —
        /// the installation's stable identity.</summary>
        public string InstallationId { get; set; } = string.Empty;
        public string InstallationPublicKeyPem { get; set; } = string.Empty;
        /// <summary>Component type → SHA-256 component hash
        /// (FingerprintSvc output). Raw serials never appear.</summary>
        public Dictionary<string, string> Fingerprint { get; set; } = new();
        public string CompanyCode { get; set; } = string.Empty;
        public string CompanyName { get; set; } = string.Empty;
        public List<string> RequestedModules { get; set; } = new();
        public int? RequestedMaxUsers { get; set; }
        public int? RequestedMaxCompanies { get; set; }
        public int? RequestedMaxDevices { get; set; }
        public string AppVersion { get; set; } = string.Empty;
        public string? TrialId { get; set; }
        public DateTime RequestedAtUtc { get; set; }
    }

    public static class ActivationCore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public static string InstallationIdOf(RSA key)
            => Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant();

        /// <summary>Builds the signed request envelope
        /// ({payload, signature}, payload signed verbatim — the
        /// license-envelope shape).</summary>
        public static string CreateRequest(ActivationRequestPayload payload, RSA installationKey)
        {
            payload.InstallationPublicKeyPem = installationKey.ExportSubjectPublicKeyInfoPem();
            payload.InstallationId = InstallationIdOf(installationKey);
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            var signature = installationKey.SignData(
                Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            return JsonSerializer.Serialize(new
            {
                payload = json,
                signature = Convert.ToBase64String(signature)
            }, JsonOptions);
        }

        /// <summary>Verifies a request envelope: signature against
        /// the embedded installation key, and the claimed
        /// installation id against that key. Null on any failure —
        /// an unverifiable request issues nothing.</summary>
        public static ActivationRequestPayload? TryVerifyRequest(string requestJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(requestJson);
                if (!doc.RootElement.TryGetProperty("payload", out var payloadEl) ||
                    !doc.RootElement.TryGetProperty("signature", out var signatureEl))
                    return null;

                var payloadJson = payloadEl.GetString();
                var signatureB64 = signatureEl.GetString();
                if (string.IsNullOrWhiteSpace(payloadJson) || string.IsNullOrWhiteSpace(signatureB64))
                    return null;

                var payload = JsonSerializer.Deserialize<ActivationRequestPayload>(payloadJson, JsonOptions);
                if (payload is null ||
                    string.IsNullOrWhiteSpace(payload.InstallationPublicKeyPem) ||
                    payload.Fingerprint is null || payload.Fingerprint.Count == 0)
                    return null;

                using var rsa = RSA.Create();
                rsa.ImportFromPem(payload.InstallationPublicKeyPem);
                if (!string.Equals(InstallationIdOf(rsa), payload.InstallationId, StringComparison.OrdinalIgnoreCase))
                    return null;

                var signature = Convert.FromBase64String(signatureB64);
                var verified = rsa.VerifyData(
                    Encoding.UTF8.GetBytes(payloadJson), signature,
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
                return verified ? payload : null;
            }
            catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or ArgumentException)
            {
                return null;
            }
        }

        /// <summary>Dongle-bound licenses are NOT issuable yet: the
        /// dongle provider never grants an entitlement and no serial
        /// evidence is ever read from hardware, so a dongle-bound
        /// file could never validate. Issuance refuses instead of
        /// selling a license that cannot work; issue Hardware
        /// binding until the native dongle provider ships.</summary>
        public static void EnsureDongleIssuanceSupported(string? dongleSerial, string? bindingMode = null)
        {
            if (!string.IsNullOrWhiteSpace(dongleSerial) ||
                string.Equals(bindingMode?.Trim(), "Dongle", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException(
                    "Dongle-bound licenses cannot be issued yet: the dongle provider does not grant entitlements in this build. Issue a Hardware-bound license instead.");
        }

        private static void ValidateLicenseServerSettings(
            string licenseScope, string publicKeyPem, string serverIdentity)
        {
            var scope = licenseScope?.Trim() ?? string.Empty;
            var networkScope = scope.Equals("LocalNetwork", StringComparison.OrdinalIgnoreCase) ||
                               scope.Equals("Server", StringComparison.OrdinalIgnoreCase);
            if (!networkScope && !scope.Equals("ThisDevice", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("License scope must be ThisDevice, LocalNetwork, or Server.");
            if (!networkScope)
            {
                if (!string.IsNullOrWhiteSpace(publicKeyPem) || !string.IsNullOrWhiteSpace(serverIdentity))
                    throw new ArgumentException("License-server key and identity are valid only for network/server scope.");
                return;
            }
            if (string.IsNullOrWhiteSpace(publicKeyPem) ||
                !publicKeyPem.Contains("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
                publicKeyPem.Contains("PRIVATE KEY", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(serverIdentity) ||
                serverIdentity.Trim().Length > 160 || serverIdentity.Any(char.IsControl))
                throw new ArgumentException("Network/server scope requires a public-only license-server key and valid identity.");
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            if (rsa.KeySize < 3072)
                throw new ArgumentException("License-server signing key must be RSA-3072 or stronger.");
        }

        private static void ValidateLimits(int? maxUsers, int? maxCompanies, int? maxDevices)
        {
            if (maxUsers is <= 0 || maxCompanies is <= 0 || maxDevices is <= 0)
                throw new ArgumentException("License limits (users/companies/devices) must be positive when set.");
        }

        private static List<string> ValidateModules(IEnumerable<string>? modules)
        {
            var result = new List<string>();
            foreach (var module in modules ?? Enumerable.Empty<string>())
            {
                var key = module?.Trim() ?? string.Empty;
                var known = KnownModules.FirstOrDefault(
                    k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                if (known is null)
                    throw new ArgumentException($"Unknown license module '{key}'. Nothing issued.");
                if (!result.Contains(known))
                    result.Add(known);
            }
            return result;
        }

        /// <summary>Builds the license payload JSON for a verified
        /// request — bound to the request's fingerprint, scoped to
        /// its requested modules/limits. Field names match the
        /// product's LicensePayload (case-insensitive read).</summary>
        public static string BuildLicensePayloadJson(
            ActivationRequestPayload request,
            string licenseId,
            string edition,
            DateTime issuedAtUtc,
            DateTime? expiresAtUtc,
            int graceDays,
            string? dongleSerial,
            bool isDeveloper = false,
            string licenseScope = "ThisDevice",
            string licenseServerSigningPublicKeyPem = "",
            string licenseServerIdentity = "")
        {
            EnsureDongleIssuanceSupported(dongleSerial);
            ValidateLimits(request.RequestedMaxUsers, request.RequestedMaxCompanies, request.RequestedMaxDevices);
            ValidateLicenseServerSettings(licenseScope, licenseServerSigningPublicKeyPem, licenseServerIdentity);
            var payload = new
            {
                licenseId,
                customer = string.IsNullOrWhiteSpace(request.CompanyName) ? request.CompanyCode : request.CompanyName,
                edition,
                modules = ValidateModules(request.RequestedModules),
                maxUsers = request.RequestedMaxUsers,
                maxCompanies = request.RequestedMaxCompanies,
                maxDevices = request.RequestedMaxDevices,
                dongleSerial = (string?)null,
                bindingMode = "Hardware",
                licenseScope,
                licenseServerSigningPublicKeyPem,
                licenseServerIdentity,
                fingerprint = request.Fingerprint,
                issuedAtUtc,
                expiresAtUtc,
                graceDays,
                isTrial = false,
                isViewer = false,
                isDeveloper
            };
            return JsonSerializer.Serialize(payload, JsonOptions);
        }


        // ---------- Encrypted license envelope (v2) ----------
        // The license payload is AES-256-GCM encrypted. The device
        // information (fingerprint component hashes + installation
        // id) is part of the file: it sits in the signed envelope
        // metadata and inside the encrypted payload, and the
        // payload key is derived from that recorded device
        // information plus the signer's public key. The same valid
        // file therefore decrypts and works on another device —
        // the program records the device-information difference
        // for audit/vendor comparison without blocking (owner
        // correction 2026-12-02). Tampering fails the vendor
        // signature and the GCM tag and grants nothing. Raw
        // serials never appear: only component hashes.

        public enum EnvelopeFailure
        {
            None,
            SignatureInvalid,
            BindingMismatch
        }

        private static string FingerprintCanonical(Dictionary<string, string>? fingerprint)
            => fingerprint is null
                ? string.Empty
                : string.Join(";", fingerprint
                    .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(kv => $"{kv.Key}={kv.Value}"));

        private static string EnvelopeCanonical(
            string installationId, Dictionary<string, string>? fingerprint,
            string nonce, string tag, string payload)
            => string.Join("\n", "2", installationId ?? string.Empty,
                FingerprintCanonical(fingerprint), nonce, tag, payload);

        private static byte[] PayloadKey(RSA signerPublic, string installationId, Dictionary<string, string>? fingerprint)
        {
            var signerHash = SHA256.HashData(signerPublic.ExportSubjectPublicKeyInfo());
            var material = Encoding.UTF8.GetBytes(
                "ShouTech-License-v2\n" + Convert.ToHexString(signerHash) + "\n" +
                (installationId ?? string.Empty) + "\n" + FingerprintCanonical(fingerprint));
            var key = SHA256.HashData(material);
            CryptographicOperations.ZeroMemory(material);
            return key;
        }

        /// <summary>Encrypts and signs a license payload. The
        /// recorded device information (hashes + installation id)
        /// is part of the file and of the key derivation; the file
        /// stays valid on another device, where the difference is
        /// recorded, not punished.</summary>
        public static string EncryptLicense(
            string payloadJson, RSA signingKey,
            string installationId, Dictionary<string, string> fingerprint)
        {
            var key = PayloadKey(signingKey, installationId, fingerprint);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var plain = Encoding.UTF8.GetBytes(payloadJson);
            var cipher = new byte[plain.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(key, 16))
                aes.Encrypt(nonce, plain, cipher, tag);
            CryptographicOperations.ZeroMemory(key);

            var nonceB64 = Convert.ToBase64String(nonce);
            var tagB64 = Convert.ToBase64String(tag);
            var payloadB64 = Convert.ToBase64String(cipher);
            var canonical = EnvelopeCanonical(installationId, fingerprint, nonceB64, tagB64, payloadB64);
            var signature = signingKey.SignData(
                Encoding.UTF8.GetBytes(canonical), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

            return JsonSerializer.Serialize(new
            {
                version = 2,
                installationId,
                fingerprint,
                nonce = nonceB64,
                tag = tagB64,
                payload = payloadB64,
                signature = Convert.ToBase64String(signature)
            }, JsonOptions);
        }

        /// <summary>Verifies and decrypts a v2 envelope. Returns
        /// the payload JSON only when the signature verifies and
        /// the payload decrypts; tampering grants nothing.</summary>
        public static string? TryOpenEncrypted(
            string envelopeJson, RSA signaturePublicKey,
            out EnvelopeFailure failure)
        {
            failure = EnvelopeFailure.SignatureInvalid;
            try
            {
                using var doc = JsonDocument.Parse(envelopeJson);
                var root = doc.RootElement;
                if (!root.TryGetProperty("version", out var versionEl) || versionEl.GetInt32() != 2)
                    return null;

                string Get(string name) => root.TryGetProperty(name, out var el) ? el.GetString() ?? string.Empty : string.Empty;
                var installationId = Get("installationId");
                var nonceB64 = Get("nonce");
                var tagB64 = Get("tag");
                var payloadB64 = Get("payload");
                var signatureB64 = Get("signature");
                if (string.IsNullOrWhiteSpace(nonceB64) || string.IsNullOrWhiteSpace(tagB64) ||
                    string.IsNullOrWhiteSpace(payloadB64) || string.IsNullOrWhiteSpace(signatureB64))
                    return null;

                Dictionary<string, string>? fingerprint = null;
                if (root.TryGetProperty("fingerprint", out var fpEl) && fpEl.ValueKind == JsonValueKind.Object)
                    fingerprint = JsonSerializer.Deserialize<Dictionary<string, string>>(fpEl.GetRawText(), JsonOptions);

                var canonical = EnvelopeCanonical(installationId, fingerprint, nonceB64, tagB64, payloadB64);
                var verified = signaturePublicKey.VerifyData(
                    Encoding.UTF8.GetBytes(canonical), Convert.FromBase64String(signatureB64),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
                if (!verified)
                    return null;

                var key = PayloadKey(signaturePublicKey, installationId, fingerprint);
                var cipher = Convert.FromBase64String(payloadB64);
                var plain = new byte[cipher.Length];
                using (var aes = new AesGcm(key, 16))
                    aes.Decrypt(Convert.FromBase64String(nonceB64), cipher, Convert.FromBase64String(tagB64), plain);
                CryptographicOperations.ZeroMemory(key);
                failure = EnvelopeFailure.None;
                return Encoding.UTF8.GetString(plain);
            }
            catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>The module keys a license payload may grant
        /// (mirrors the product's ModKey set; the vendor tool
        /// validates against this list and refuses anything else).</summary>
        public static readonly string[] KnownModules =
        {
            "ACC", "INV", "SALES", "PURCH", "CRM", "HR", "MFG",
            "POS", "AI", "ADV_RPT", "MULTI_CUR", "WL"
        };

        /// <summary>Builds a license payload from vendor-entered
        /// values (the license creator's typed path). The device
        /// information is stored as component hashes only.</summary>
        public static string BuildLicensePayloadJsonDirect(
            string licenseId,
            string company,
            string edition,
            List<string> modules,
            int maxUsers,
            int maxCompanies,
            DateTime issuedAtUtc,
            DateTime? expiresAtUtc,
            int graceDays,
            Dictionary<string, string> fingerprint,
            bool isDeveloper = false,
            string bindingMode = "Hardware",
            string? dongleSerial = null,
            int? maxDevices = null,
            string licenseScope = "ThisDevice",
            string licenseServerSigningPublicKeyPem = "",
            string licenseServerIdentity = "")
        {
            EnsureDongleIssuanceSupported(dongleSerial, bindingMode);
            ValidateLimits(maxUsers, maxCompanies, maxDevices);
            ValidateLicenseServerSettings(licenseScope, licenseServerSigningPublicKeyPem, licenseServerIdentity);

            var payload = new
            {
                licenseId,
                customer = company,
                edition,
                modules = ValidateModules(modules),
                maxUsers,
                maxCompanies,
                maxDevices,
                dongleSerial,
                bindingMode,
                licenseScope,
                licenseServerSigningPublicKeyPem,
                licenseServerIdentity,
                fingerprint,
                issuedAtUtc,
                expiresAtUtc,
                graceDays,
                isTrial = false,
                isViewer = false,
                isDeveloper
            };
            return JsonSerializer.Serialize(payload, JsonOptions);
        }

        /// <summary>Vendor-side one-step: verified request →
        /// encrypted, signed activation file carrying that
        /// device's information.</summary>
        public static string? IssueEncryptedFromRequest(
            string requestJson, RSA vendorKey, string licenseId, string edition,
            DateTime issuedAtUtc, DateTime? expiresAtUtc, int graceDays,
            string? dongleSerial = null, bool isDeveloper = false,
            string licenseScope = "ThisDevice",
            string licenseServerSigningPublicKeyPem = "",
            string licenseServerIdentity = "")
        {
            var request = TryVerifyRequest(requestJson);
            if (request is null)
                return null;
            var payloadJson = BuildLicensePayloadJson(
                request, licenseId, edition, issuedAtUtc, expiresAtUtc, graceDays, dongleSerial, isDeveloper,
                licenseScope, licenseServerSigningPublicKeyPem, licenseServerIdentity);
            return EncryptLicense(payloadJson, vendorKey, request.InstallationId, request.Fingerprint);
        }

        /// <summary>Signs a license payload JSON into the envelope
        /// the product verifies.</summary>
        public static string SignLicense(string payloadJson, RSA vendorKey)
        {
            var signature = vendorKey.SignData(
                Encoding.UTF8.GetBytes(payloadJson), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            return JsonSerializer.Serialize(new
            {
                payload = payloadJson,
                signature = Convert.ToBase64String(signature)
            }, JsonOptions);
        }

        /// <summary>Vendor-side one-step: verified request → signed
        /// activation file content. Null when the request does not
        /// verify.</summary>
        public static string? IssueFromRequest(
            string requestJson,
            RSA vendorKey,
            string licenseId,
            string edition,
            DateTime issuedAtUtc,
            DateTime? expiresAtUtc,
            int graceDays,
            string? dongleSerial = null)
        {
            var request = TryVerifyRequest(requestJson);
            if (request is null)
                return null;
            var payloadJson = BuildLicensePayloadJson(
                request, licenseId, edition, issuedAtUtc, expiresAtUtc, graceDays, dongleSerial);
            return SignLicense(payloadJson, vendorKey);
        }
    }
}
