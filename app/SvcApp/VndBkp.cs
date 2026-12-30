// ========================================================================
// FILE: Services/VndBkp.cs
// PROJECT: SHOUTECH ERP — vendor daily-backup envelope (stage 5,
// owner decisions 2026-12-30)
//
// Contract: the daily company backup travels to the vendor service
// inside a plain ZIP container with NO password — anyone can open
// the ZIP and extract its entries, and that is by design. The backup
// itself is the inner file, encrypted with a fresh random
// AES-256-GCM data key per copy; the data key is wrapped with the
// vendor company's RSA public key (OAEP-SHA256) embedded/configured
// in the program. The matching private key lives outside the server
// and outside every customer installation, with the owner alone, so
// the server stores ciphertext it cannot read and the developer can
// restore only with that key, on the customer's documented request
// after identity verification (EULA clause 11). The manifest binds
// company name/e-mail/code, package id and date as GCM associated
// data and is signed by the installation key when available, so a
// tampered byte or a swapped manifest is refused, never decrypted.
//
// Retention is TWO copies per company folder (owner 2026-12-30,
// superseding the earlier three): each new arrival deletes the
// oldest. No vendor server exists yet — VndBkpStoreSim is the
// contract simulation the server must implement, and sealing
// refuses when no vendor public key is configured. The real vendor
// public key does not exist yet and no private key is ever in this
// repository; test keys are generated inside tests only.
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShouTech.App.Services
{
    public sealed record VndBkpMeta(
        string CompanyCode, string CompanyName, string Email,
        string PackageId, string CreatedUtc);

    public sealed record VndBkpManifest(
        VndBkpMeta Meta, string InnerSha256, string WrappedKeyBase64,
        string SenderPublicKeyBase64, string SignatureBase64);

    public static class VndBkp
    {
        public const int RetentionCopies = 2;
        public const string PublicKeyFileEnvironmentVariable =
            "SHOUTECH_VENDOR_BACKUP_PUBLIC_KEY_FILE";
        private static readonly JsonSerializerOptions ManifestJson =
            new() { WriteIndented = true };
        public const string ManifestEntry = "manifest.json";
        public const string InnerEntry = "backup.enc";

        /// <summary>Configured vendor public key PEM, or null. The
        /// real key does not exist yet: absent key means sealing and
        /// upload refuse (fail closed), never a fallback key.</summary>
        public static string? GetConfiguredPublicKeyPem()
        {
            var path = Environment.GetEnvironmentVariable(
                PublicKeyFileEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;
            var pem = File.ReadAllText(path);
            return string.IsNullOrWhiteSpace(pem) ? null : pem;
        }

        /// <summary>Server folder for one customer: company name and
        /// e-mail, sanitized to a single path segment. Strict
        /// isolation: one folder per customer, never shared.</summary>
        public static string FolderName(string companyName, string email)
        {
            static string Clean(string value)
            {
                var chars = (value ?? string.Empty).Trim()
                    .Select(ch => char.IsAsciiLetterOrDigit(ch)
                        || ch is '.' or '-' or '_' or '@' ? ch : '-')
                    .ToArray();
                var cleaned = new string(chars).Trim('-', '.');
                return cleaned.Length == 0 ? "company" : cleaned;
            }
            return Clean(companyName) + "__" + Clean(email);
        }

        private static string Canonical(VndBkpMeta meta, string innerSha256) =>
            string.Join("\n", "shoutech-vendor-backup-v1", meta.CompanyCode,
                meta.CompanyName, meta.Email, meta.PackageId,
                meta.CreatedUtc, innerSha256);

        /// <summary>Seals one backup package into the plain-ZIP
        /// envelope. Refuses without a valid vendor public key
        /// (RSA, at least 2048 bits).</summary>
        public static byte[] Seal(
            byte[] package, VndBkpMeta meta, string? vendorPublicKeyPem,
            RSA? senderSigningKey = null)
        {
            ArgumentNullException.ThrowIfNull(package);
            ArgumentNullException.ThrowIfNull(meta);
            if (string.IsNullOrWhiteSpace(vendorPublicKeyPem))
                throw new InvalidOperationException(
                    "Vendor backup refused: no vendor public key is " +
                    "configured (" + PublicKeyFileEnvironmentVariable +
                    "); the copy is not sent unsealed.");
            using var vendor = RSA.Create();
            vendor.ImportFromPem(vendorPublicKeyPem);
            if (vendor.KeySize < 2048)
                throw new InvalidOperationException(
                    "Vendor backup refused: vendor public key is " +
                    vendor.KeySize + " bits; at least 2048 required.");

            var dataKey = RandomNumberGenerator.GetBytes(32);
            try
            {
                var nonce = RandomNumberGenerator.GetBytes(12);
                var cipher = new byte[package.Length];
                var tag = new byte[16];
                // Inner hash is over nonce|tag|cipher, computed after
                // encryption; AAD binds the meta without the hash so
                // seal/open agree. The signed manifest binds the hash.
                var aad = Encoding.UTF8.GetBytes(Canonical(meta, ""));
                using (var gcm = new AesGcm(dataKey, tag.Length))
                    gcm.Encrypt(nonce, package, cipher, tag, aad);
                var inner = new byte[nonce.Length + tag.Length + cipher.Length];
                nonce.CopyTo(inner, 0);
                tag.CopyTo(inner, nonce.Length);
                cipher.CopyTo(inner, nonce.Length + tag.Length);
                var innerHash = Convert.ToHexString(SHA256.HashData(inner))
                    .ToLowerInvariant();
                var wrapped = vendor.Encrypt(dataKey,
                    RSAEncryptionPadding.OaepSHA256);
                var signature = senderSigningKey is null
                    ? Array.Empty<byte>()
                    : senderSigningKey.SignData(
                        Encoding.UTF8.GetBytes(Canonical(meta, innerHash)),
                        HashAlgorithmName.SHA256,
                        RSASignaturePadding.Pss);
                var manifest = new VndBkpManifest(
                    meta, innerHash, Convert.ToBase64String(wrapped),
                    senderSigningKey is null ? ""
                        : Convert.ToBase64String(
                            senderSigningKey.ExportSubjectPublicKeyInfo()),
                    Convert.ToBase64String(signature));
                using var output = new MemoryStream();
                using (var zip = new ZipArchive(output,
                           ZipArchiveMode.Create, leaveOpen: true))
                {
                    WriteEntry(zip, ManifestEntry, JsonSerializer
                        .SerializeToUtf8Bytes(manifest, ManifestJson));
                    WriteEntry(zip, InnerEntry, inner);
                }
                return output.ToArray();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(dataKey);
            }
        }

        private static void WriteEntry(ZipArchive zip, string name, byte[] bytes)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var stream = entry.Open();
            stream.Write(bytes, 0, bytes.Length);
        }

        /// <summary>Reads manifest + inner bytes from the plain ZIP
        /// (no password, by design) without decrypting anything.</summary>
        public static (VndBkpManifest Manifest, byte[] Inner) Inspect(byte[] zipBytes)
        {
            using var input = new MemoryStream(zipBytes);
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            var manifestEntry = zip.GetEntry(ManifestEntry)
                ?? throw new InvalidDataException(
                    "Vendor backup ZIP carries no manifest.json.");
            var innerEntry = zip.GetEntry(InnerEntry)
                ?? throw new InvalidDataException(
                    "Vendor backup ZIP carries no encrypted backup file.");
            VndBkpManifest manifest;
            using (var stream = manifestEntry.Open())
                manifest = JsonSerializer.Deserialize<VndBkpManifest>(stream)
                    ?? throw new InvalidDataException(
                        "Vendor backup manifest is unreadable.");
            using var innerStream = innerEntry.Open();
            using var inner = new MemoryStream();
            innerStream.CopyTo(inner);
            return (manifest, inner.ToArray());
        }

        /// <summary>Verifies hash and (when present) sender signature
        /// before any decryption, then unwraps the data key with the
        /// vendor private key and decrypts. A tampered byte, a
        /// swapped manifest or the wrong key is refused.</summary>
        public static (VndBkpMeta Meta, byte[] Package) Open(
            byte[] zipBytes, RSA vendorPrivateKey)
        {
            ArgumentNullException.ThrowIfNull(vendorPrivateKey);
            var (manifest, inner) = Inspect(zipBytes);
            var actualHash = Convert.ToHexString(SHA256.HashData(inner))
                .ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(actualHash),
                    Encoding.UTF8.GetBytes(manifest.InnerSha256)))
                throw new CryptographicException(
                    "Vendor backup refused: inner file fingerprint " +
                    "does not match the signed manifest (tampered copy).");
            if (!string.IsNullOrWhiteSpace(manifest.SignatureBase64))
            {
                using var sender = RSA.Create();
                sender.ImportSubjectPublicKeyInfo(
                    Convert.FromBase64String(manifest.SenderPublicKeyBase64),
                    out _);
                var valid = sender.VerifyData(
                    Encoding.UTF8.GetBytes(
                        Canonical(manifest.Meta, manifest.InnerSha256)),
                    Convert.FromBase64String(manifest.SignatureBase64),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
                if (!valid)
                    throw new CryptographicException(
                        "Vendor backup refused: sender signature does " +
                        "not verify for this company/package/date.");
            }
            if (inner.Length < 12 + 16)
                throw new InvalidDataException(
                    "Vendor backup inner file is truncated.");
            var dataKey = vendorPrivateKey.Decrypt(
                Convert.FromBase64String(manifest.WrappedKeyBase64),
                RSAEncryptionPadding.OaepSHA256);
            try
            {
                if (dataKey.Length != 32)
                    throw new CryptographicException(
                        "Vendor backup refused: unwrapped data key is " +
                        "not 256 bits.");
                var nonce = inner.AsSpan(0, 12);
                var tag = inner.AsSpan(12, 16);
                var cipher = inner.AsSpan(28);
                var plain = new byte[cipher.Length];
                var aad = Encoding.UTF8.GetBytes(Canonical(manifest.Meta, ""));
                using var gcm = new AesGcm(dataKey, tag.Length);
                gcm.Decrypt(nonce, cipher, tag, plain, aad);
                return (manifest.Meta, plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(dataKey);
            }
        }
    }

    /// <summary>Contract simulation of the vendor server store (no
    /// server exists yet): one folder per customer (company name +
    /// e-mail), at most RetentionCopies copies, each new arrival
    /// deletes the oldest, re-delivery of the same package id is
    /// idempotent and never duplicates. The real server must
    /// implement exactly this, plus authenticated upload, resume and
    /// its own audit; nothing here claims a live send.</summary>
    public sealed class VndBkpStoreSim
    {
        private readonly string _root;

        public VndBkpStoreSim(string root)
        {
            _root = root;
            Directory.CreateDirectory(_root);
        }

        public string Put(string companyName, string email,
            string packageId, byte[] zipBytes)
        {
            var folder = Path.Combine(_root,
                VndBkp.FolderName(companyName, email));
            Directory.CreateDirectory(folder);
            var safeId = new string(packageId
                .Select(ch => char.IsAsciiLetterOrDigit(ch)
                    || ch is '-' or '_' ? ch : '-').ToArray());
            var path = Path.Combine(folder, safeId + ".zip");
            if (!File.Exists(path))
            {
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, zipBytes);
                File.Move(temp, path);
            }
            // Retention: keep the newest RetentionCopies, delete older.
            var copies = new DirectoryInfo(folder)
                .GetFiles("*.zip")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal)
                .ToList();
            foreach (var old in copies.Skip(VndBkp.RetentionCopies))
                old.Delete();
            return path;
        }

        public IReadOnlyList<string> List(string companyName, string email)
        {
            var folder = Path.Combine(_root,
                VndBkp.FolderName(companyName, email));
            if (!Directory.Exists(folder))
                return Array.Empty<string>();
            return new DirectoryInfo(folder).GetFiles("*.zip")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => f.Name).ToList();
        }
    }
}
