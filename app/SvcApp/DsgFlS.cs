using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Encrypted proprietary design files (services phase B0): report
/// designs (.strd), invoice designs (.stid) and barcode label designs
/// (.stld) export from their designer windows and import back ONLY
/// through this service.
///
/// Format: magic "STDF" + 1 kind byte + 12-byte random nonce +
/// AES-256-GCM ciphertext (tag appended by the algorithm). The GCM
/// authentication tag is the integrity check: a tampered, truncated
/// or foreign file fails decryption and is rejected with the
/// cataloged error DSG-8101; a valid file of another designer kind is
/// rejected with DSG-8102; a decrypted but unusable payload with
/// DSG-8103. The encryption key is the product key below (SHA-256):
/// application-bound, never device-bound or version-locked, so a
/// design file works in any ShouTech version on any device and is
/// unreadable outside ShouTech (owner rule 2026-12-18). Each design
/// type is bound to its own window/target: a barcode design (.stld,
/// BARCODE_LABEL) opens only through the barcode designer, an
/// invoice design only through its invoice window, and so on.
/// </summary>
public static class DesignFileSvc
{
    public enum Kind : byte
    {
        Report = 1,
        Invoice = 2,
        Label = 3
    }

    public static string ExtensionFor(Kind kind) => kind switch
    {
        Kind.Report => ".strd",
        Kind.Invoice => ".stid",
        Kind.Label => ".stld",
        _ => ".strd"
    };

    public static string FilterFor(Kind kind) => kind switch
    {
        Kind.Report => "ShouTech report design (*.strd)|*.strd",
        Kind.Invoice => "ShouTech invoice design (*.stid)|*.stid",
        Kind.Label => "ShouTech label design (*.stld)|*.stld",
        _ => "ShouTech design (*.strd)|*.strd"
    };

    /// <summary>File-dialog filter for one unified-designer target:
    /// only that window's own extension is offered.</summary>
    public static string FilterForTarget(PrnTgt target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.Filter;
    }

    private static readonly byte[] Magic = "STDF"u8.ToArray();

    private static byte[] Key => SHA256.HashData(
        Encoding.UTF8.GetBytes("ShouTech-Design-File-Key-v1"));

    private sealed class Envelope
    {
        public int Version { get; set; } = 1;
        public string Name { get; set; } = string.Empty;
        public string Payload { get; set; } = string.Empty;

        /// <summary>Unified print designer (v2): the exact
        /// window/document target this design belongs to. Import
        /// for a window requires this to match that window.</summary>
        public string TargetKey { get; set; } = string.Empty;
    }

    /// <summary>Encrypts and writes a design file. Reports failures
    /// through the central error catalog; returns false on failure.</summary>
    public static bool Export(string path, Kind kind, string designName, string payloadJson)
    {
        try
        {
            var envelope = JsonSerializer.Serialize(new Envelope
            {
                Version = 1,
                Name = designName ?? string.Empty,
                Payload = payloadJson ?? string.Empty
            });
            var plain = Encoding.UTF8.GetBytes(envelope);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[plain.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(Key, 16);
            aes.Encrypt(nonce, plain, cipher, tag);

            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            fs.Write(Magic, 0, Magic.Length);
            fs.WriteByte((byte)kind);
            fs.Write(nonce, 0, nonce.Length);
            fs.Write(cipher, 0, cipher.Length);
            fs.Write(tag, 0, tag.Length);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.Export");
            return false;
        }
    }

    /// <summary>
    /// Reads and decrypts a design file of the expected kind. On any
    /// failure the cataloged error is reported and null is returned.
    /// On success, outputs the design's stored name and payload JSON.
    /// </summary>
    public static string? Import(string path, Kind expectedKind, out string designName)
    {
        designName = string.Empty;
        byte[] all;
        try
        {
            all = File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.Import.Read");
            return null;
        }

        try
        {
            // Header: 4 magic + 1 kind + 12 nonce; trailer: 16 tag.
            if (all.Length < 4 + 1 + 12 + 16 ||
                !all.AsSpan(0, 4).SequenceEqual(Magic))
            {
                AppHost.Errors.Report(ErrorCodes.DesignFileInvalid,
                    new InvalidDataException("Bad design-file header."), "DesignFileSvc.Import.Header");
                return null;
            }

            var fileKind = (Kind)all[4];
            if (fileKind != expectedKind)
            {
                AppHost.Errors.Report(ErrorCodes.DesignFileKindMismatch,
                    new InvalidDataException($"Design file kind {fileKind} != {expectedKind}."),
                    "DesignFileSvc.Import.Kind");
                return null;
            }

            var nonce = all.AsSpan(5, 12).ToArray();
            var cipher = all.AsSpan(17, all.Length - 17 - 16).ToArray();
            var tag = all.AsSpan(all.Length - 16, 16).ToArray();
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(Key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);

            var envelope = JsonSerializer.Deserialize<Envelope>(
                Encoding.UTF8.GetString(plain));
            if (envelope == null || envelope.Version is not (1 or 2) ||
                string.IsNullOrWhiteSpace(envelope.Payload))
            {
                AppHost.Errors.Report(ErrorCodes.DesignPayloadInvalid,
                    new InvalidDataException("Design payload missing or unsupported version."),
                    "DesignFileSvc.Import.Payload");
                return null;
            }

            designName = envelope.Name ?? string.Empty;
            return envelope.Payload;
        }
        catch (CryptographicException ex)
        {
            // GCM tag mismatch: tampered or foreign file.
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.Import.Decrypt");
            return null;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignPayloadInvalid, ex, "DesignFileSvc.Import.Parse");
            return null;
        }
    }

    /// <summary>
    /// Exports a design for ONE window/document target. The file
    /// must carry that target's own extension; the encrypted
    /// envelope embeds the target key so import can prove the file
    /// belongs to the window being adjusted.
    /// </summary>
    public static bool ExportForTarget(string path, PrnTgt target, string designName, string payloadJson)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!string.Equals(Path.GetExtension(path), target.Extension, StringComparison.OrdinalIgnoreCase))
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileKindMismatch,
                new InvalidDataException($"Design file extension must be {target.Extension} for {target.Key}."),
                "DesignFileSvc.ExportForTarget.Extension");
            return false;
        }

        try
        {
            var envelope = JsonSerializer.Serialize(new Envelope
            {
                Version = 2,
                Name = designName ?? string.Empty,
                Payload = payloadJson ?? string.Empty,
                TargetKey = target.Key
            });
            var plain = Encoding.UTF8.GetBytes(envelope);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[plain.Length];
            var tag = new byte[16];
            using var aes = new AesGcm(Key, 16);
            aes.Encrypt(nonce, plain, cipher, tag);

            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            fs.Write(Magic, 0, Magic.Length);
            fs.WriteByte((byte)target.Family);
            fs.Write(nonce, 0, nonce.Length);
            fs.Write(cipher, 0, cipher.Length);
            fs.Write(tag, 0, tag.Length);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex, "DesignFileSvc.ExportForTarget");
            return false;
        }
    }

    /// <summary>
    /// Imports a design ONLY for the expected window/document
    /// target: the extension must be that target's extension, the
    /// family byte must match, the GCM tag must verify, and the
    /// embedded target key must equal the expected target. Another
    /// window's file (including a legacy family file with no
    /// embedded target) is refused with DSG-8102.
    /// </summary>
    public static string? ImportForTarget(string path, PrnTgt expectedTarget, out string designName)
        => ImportForTarget(path, expectedTarget, out designName, out _);

    /// <summary>Why an import was refused, so the window can show
    /// a clear localized message (wrong design type vs tampered).</summary>
    public enum Refusal
    {
        None,
        WrongType,
        TamperedOrForeign,
        InvalidPayload
    }

    /// <summary>ImportForTarget with the refusal reason.</summary>
    public static string? ImportForTarget(
        string path, PrnTgt expectedTarget, out string designName, out Refusal refusal)
    {
        ArgumentNullException.ThrowIfNull(expectedTarget);
        designName = string.Empty;
        refusal = Refusal.None;
        if (!string.Equals(Path.GetExtension(path), expectedTarget.Extension, StringComparison.OrdinalIgnoreCase))
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileKindMismatch,
                new InvalidDataException($"Design file extension is not {expectedTarget.Extension} for {expectedTarget.Key}."),
                "DesignFileSvc.ImportForTarget.Extension");
            refusal = Refusal.WrongType;
            return null;
        }
        var payload = Import(path, expectedTarget.Family, out designName);
        if (payload is null)
        {
            // Distinguish another design type from tampering: a
            // well-formed file whose family byte differs is a
            // wrong-type refusal, everything else is tamper/foreign.
            refusal = HasForeignFamily(path, expectedTarget.Family)
                ? Refusal.WrongType
                : Refusal.TamperedOrForeign;
            return null;
        }
        var targetKey = ReadEmbeddedTargetKey(path);
        if (!string.Equals(targetKey, expectedTarget.Key, StringComparison.OrdinalIgnoreCase))
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileKindMismatch,
                new InvalidDataException($"Design file target {targetKey} != {expectedTarget.Key}."),
                "DesignFileSvc.ImportForTarget.Target");
            designName = string.Empty;
            refusal = Refusal.WrongType;
            return null;
        }
        return payload;
    }

    private static bool HasForeignFamily(string path, Kind expected)
    {
        try
        {
            var all = File.ReadAllBytes(path);
            return all.Length >= 5
                && all.AsSpan(0, 4).SequenceEqual(Magic)
                && (Kind)all[4] != expected;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex,
                "DesignFileSvc.HasForeignFamily");
            return false;
        }
    }

    // ------------------------------------------------------------------
    // Encryption at rest for stored design payloads (DB column and
    // the designer's local working file). Same application-bound
    // key; the target key is the GCM associated data, so a payload
    // protected for one design type cannot be read as another.
    // Legacy plain payloads (older ShouTech versions) still read;
    // every new write is encrypted.
    // ------------------------------------------------------------------

    private const string AtRestPrefix = "STENC1:";

    public static string ProtectPayload(string payload, string targetKey)
    {
        var plain = Encoding.UTF8.GetBytes(payload ?? string.Empty);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(Key, 16);
        aes.Encrypt(nonce, plain, cipher, tag,
            Encoding.UTF8.GetBytes(targetKey ?? string.Empty));
        var blob = new byte[nonce.Length + cipher.Length + tag.Length];
        nonce.CopyTo(blob, 0);
        cipher.CopyTo(blob, nonce.Length);
        tag.CopyTo(blob, nonce.Length + cipher.Length);
        return AtRestPrefix + Convert.ToBase64String(blob);
    }

    /// <summary>Decrypts an at-rest payload. Null when tampered,
    /// foreign, or protected for another design type; legacy plain
    /// payloads pass through so any version's designs still open.</summary>
    public static string? UnprotectPayload(string? stored, string targetKey)
    {
        if (string.IsNullOrEmpty(stored))
            return stored;
        if (!stored.StartsWith(AtRestPrefix, StringComparison.Ordinal))
            return stored;
        try
        {
            var blob = Convert.FromBase64String(stored[AtRestPrefix.Length..]);
            if (blob.Length < 12 + 16)
                throw new InvalidDataException("Protected design payload too short.");
            var nonce = blob.AsSpan(0, 12).ToArray();
            var cipher = blob.AsSpan(12, blob.Length - 12 - 16).ToArray();
            var tag = blob.AsSpan(blob.Length - 16, 16).ToArray();
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(Key, 16);
            aes.Decrypt(nonce, cipher, tag, plain,
                Encoding.UTF8.GetBytes(targetKey ?? string.Empty));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignFileInvalid, ex,
                "DesignFileSvc.UnprotectPayload");
            return null;
        }
    }

    private static string? ReadEmbeddedTargetKey(string path)
    {
        try
        {
            var all = File.ReadAllBytes(path);
            if (all.Length < 4 + 1 + 12 + 16 || !all.AsSpan(0, 4).SequenceEqual(Magic))
                return null;
            var nonce = all.AsSpan(5, 12).ToArray();
            var cipher = all.AsSpan(17, all.Length - 17 - 16).ToArray();
            var tag = all.AsSpan(all.Length - 16, 16).ToArray();
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(Key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            var envelope = JsonSerializer.Deserialize<Envelope>(Encoding.UTF8.GetString(plain));
            return envelope?.Version == 2 ? envelope.TargetKey : null;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DesignPayloadInvalid, ex, "DesignFileSvc.ReadEmbeddedTargetKey");
            return null;
        }
    }
}
