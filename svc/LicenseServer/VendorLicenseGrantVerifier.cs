using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShouTech.LicenseServer;

public sealed record VendorLicenseGrant(
    string LicenseId,
    string Customer,
    string Edition,
    IReadOnlySet<string> Modules,
    int MaxUsers,
    int? MaxCompanies,
    int? MaxDevices,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    string LicenseScope,
    string LicenseServerSigningPublicKeyPem,
    string LicenseServerIdentity);

public sealed record VendorLicenseGrantValidation(
    bool IsValid,
    string FailureCode,
    VendorLicenseGrant? Grant = null)
{
    public static VendorLicenseGrantValidation Reject(string code) => new(false, code);
}

/// <summary>
/// Validates the existing vendor-issued v2 license envelope before a
/// license-server host may register its grant. Seat limits are read only
/// from the decrypted, vendor-signed payload; request data is never used.
/// </summary>
public static class VendorLicenseGrantVerifier
{
    private const int MinimumRsaKeySizeBits = 3072;
    private const int MaximumEnvelopeLength = 256 * 1024;
    private const int MaximumCipherLength = 128 * 1024;
    private const int MaximumFingerprintEntries = 64;
    private static readonly HashSet<string> KnownModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "ACC", "INV", "SALES", "PURCH", "CRM", "HR", "MFG",
        "POS", "AI", "ADV_RPT", "MULTI_CUR", "WL"
    };

    public static VendorLicenseGrantValidation Validate(
        string envelopeJson,
        string vendorPublicKeyPem,
        DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(envelopeJson) ||
            envelopeJson.Length > MaximumEnvelopeLength ||
            string.IsNullOrWhiteSpace(vendorPublicKeyPem))
            return VendorLicenseGrantValidation.Reject("InvalidRequest");

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(vendorPublicKeyPem);
            if (rsa.KeySize < MinimumRsaKeySizeBits)
                return VendorLicenseGrantValidation.Reject("InvalidVendorKey");

            using var document = JsonDocument.Parse(envelopeJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number || version.GetInt32() != 2)
                return VendorLicenseGrantValidation.Reject("UnsupportedEnvelope");

            var installationId = ReadString(root, "installationId");
            var nonceText = ReadString(root, "nonce");
            var tagText = ReadString(root, "tag");
            var cipherText = ReadString(root, "payload");
            var signatureText = ReadString(root, "signature");
            if (installationId.Length != 64 || !installationId.All(Uri.IsHexDigit) ||
                nonceText.Length == 0 || tagText.Length == 0 ||
                cipherText.Length == 0 || signatureText.Length == 0)
                return VendorLicenseGrantValidation.Reject("MalformedEnvelope");

            Dictionary<string, string>? fingerprint = null;
            if (root.TryGetProperty("fingerprint", out var fingerprintElement))
            {
                if (fingerprintElement.ValueKind != JsonValueKind.Object ||
                    fingerprintElement.EnumerateObject().Count() > MaximumFingerprintEntries)
                    return VendorLicenseGrantValidation.Reject("MalformedFingerprint");
                fingerprint = JsonSerializer.Deserialize<Dictionary<string, string>>(fingerprintElement.GetRawText());
                if (fingerprint is null || fingerprint.Any(pair =>
                        string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length > 64 ||
                        string.IsNullOrWhiteSpace(pair.Value) || pair.Value.Length != 64 ||
                        !pair.Value.All(Uri.IsHexDigit)))
                    return VendorLicenseGrantValidation.Reject("MalformedFingerprint");
            }

            var nonce = Convert.FromBase64String(nonceText);
            var tag = Convert.FromBase64String(tagText);
            var cipher = Convert.FromBase64String(cipherText);
            var signature = Convert.FromBase64String(signatureText);
            if (nonce.Length != 12 || tag.Length != 16 ||
                cipher.Length == 0 || cipher.Length > MaximumCipherLength ||
                signature.Length != rsa.KeySize / 8)
                return VendorLicenseGrantValidation.Reject("MalformedEnvelope");

            var canonical = string.Join("\n", "2", installationId,
                FingerprintCanonical(fingerprint), nonceText, tagText, cipherText);
            if (!rsa.VerifyData(Encoding.UTF8.GetBytes(canonical), signature,
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                return VendorLicenseGrantValidation.Reject("SignatureInvalid");

            var signerHash = SHA256.HashData(rsa.ExportSubjectPublicKeyInfo());
            var material = Encoding.UTF8.GetBytes(
                "ShouTech-License-v2\n" + Convert.ToHexString(signerHash) + "\n" +
                installationId + "\n" + FingerprintCanonical(fingerprint));
            var key = SHA256.HashData(material);
            CryptographicOperations.ZeroMemory(material);
            var plaintext = new byte[cipher.Length];
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, plaintext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }

            using var payloadDocument = JsonDocument.Parse(plaintext);
            var payload = payloadDocument.RootElement;
            var grant = ParseGrant(payload, fingerprint, nowUtc);
            return grant is null
                ? VendorLicenseGrantValidation.Reject("GrantNotEligibleForServer")
                : new VendorLicenseGrantValidation(true, "Valid", grant);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or
                                   ArgumentException or InvalidOperationException or OverflowException)
        {
            return VendorLicenseGrantValidation.Reject("MalformedOrUnverifiableGrant");
        }
    }

    private static VendorLicenseGrant? ParseGrant(
        JsonElement payload, Dictionary<string, string>? envelopeFingerprint, DateTimeOffset nowUtc)
    {
        var licenseId = ReadString(payload, "licenseId");
        var customer = ReadString(payload, "customer");
        var edition = ReadString(payload, "edition");
        var scope = ReadString(payload, "licenseScope");
        var serverKey = ReadString(payload, "licenseServerSigningPublicKeyPem");
        var serverIdentity = ReadString(payload, "licenseServerIdentity");
        var bindingMode = ReadString(payload, "bindingMode");
        if (licenseId.Length is 0 or > 80 || customer.Length is 0 or > 200 ||
            edition.Length is 0 or > 50 ||
            !(scope.Equals("LocalNetwork", StringComparison.OrdinalIgnoreCase) ||
              scope.Equals("Server", StringComparison.OrdinalIgnoreCase)) ||
            !bindingMode.Equals("Hardware", StringComparison.OrdinalIgnoreCase) ||
            serverKey.Length is 0 or > 16 * 1024 ||
            serverIdentity.Length is 0 or > 160)
            return null;

        if (!serverKey.Contains("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
            serverKey.Contains("PRIVATE KEY", StringComparison.Ordinal) ||
            serverIdentity.Any(char.IsControl))
            return null;
        using (var serverRsa = RSA.Create())
        {
            serverRsa.ImportFromPem(serverKey);
            if (serverRsa.KeySize < MinimumRsaKeySizeBits)
                return null;
        }

        if (envelopeFingerprint is not { Count: >= 3 } ||
            !payload.TryGetProperty("fingerprint", out var payloadFingerprintElement) ||
            payloadFingerprintElement.ValueKind != JsonValueKind.Object)
            return null;
        var payloadFingerprint = JsonSerializer.Deserialize<Dictionary<string, string>>(
            payloadFingerprintElement.GetRawText());
        if (payloadFingerprint is null || payloadFingerprint.Count != envelopeFingerprint.Count ||
            !payloadFingerprint.All(pair =>
                envelopeFingerprint.TryGetValue(pair.Key, out var value) &&
                string.Equals(value, pair.Value, StringComparison.OrdinalIgnoreCase)))
            return null;
        var substantiveComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "MachineGuid", "BaseBoardSerial", "BiosSerial",
            "DriveVolumeSerial", "PhysicalDiskSerial", "NicMac"
        };
        if (envelopeFingerprint.Keys.Count(substantiveComponents.Contains) < 3)
            return null;

        var maxUsers = ReadInt(payload, "maxUsers");
        if (maxUsers is null or <= 0 or > 100_000)
            return null;

        var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!payload.TryGetProperty("modules", out var modulesElement) ||
            modulesElement.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var moduleElement in modulesElement.EnumerateArray())
        {
            if (moduleElement.ValueKind != JsonValueKind.String)
                return null;
            var module = moduleElement.GetString()?.Trim() ?? string.Empty;
            if (!KnownModules.Contains(module))
                return null;
            modules.Add(module.ToUpperInvariant());
        }
        if (modules.Count == 0)
            return null;

        var issuedAt = ReadDate(payload, "issuedAtUtc");
        if (!TryReadNullableDate(payload, "expiresAtUtc", out var expiresAt))
            return null;
        if (!TryReadOptionalPositiveInt(payload, "maxCompanies", out var maxCompanies) ||
            !TryReadOptionalPositiveInt(payload, "maxDevices", out var maxDevices) ||
            issuedAt is null || issuedAt.Value.Offset != TimeSpan.Zero ||
            issuedAt > nowUtc.AddMinutes(2) ||
            (expiresAt is not null && (expiresAt.Value.Offset != TimeSpan.Zero || expiresAt <= issuedAt)) ||
            (expiresAt is not null && expiresAt <= nowUtc))
            return null;

        return new VendorLicenseGrant(
            licenseId, customer, edition, modules, maxUsers.Value,
            maxCompanies, maxDevices,
            issuedAt.Value, expiresAt, scope, serverKey, serverIdentity);
    }

    private static string ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static int? ReadInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
           value.TryGetInt32(out var result) ? result : null;

    private static DateTimeOffset? ReadDate(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
           DateTimeOffset.TryParse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture,
               System.Globalization.DateTimeStyles.None, out var result) ? result : null;

    private static bool TryReadOptionalPositiveInt(JsonElement element, string name, out int? result)
    {
        result = null;
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var parsed) || parsed <= 0)
            return false;
        result = parsed;
        return true;
    }

    private static bool TryReadNullableDate(JsonElement element, string name, out DateTimeOffset? result)
    {
        result = null;
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.String ||
            !DateTimeOffset.TryParse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed))
            return false;
        result = parsed;
        return true;
    }

    private static string FingerprintCanonical(Dictionary<string, string>? fingerprint)
        => fingerprint is null
            ? string.Empty
            : string.Join(";", fingerprint
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => $"{pair.Key}={pair.Value}"));
}
