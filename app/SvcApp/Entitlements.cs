// ========================================================================
// FILE: Services/Entitlements.cs
// PROJECT: SHOUTECH ERP — Entitlement core: signed license state,
//         provider chain, module gate, demo (view-only) derivation
//
// The ONE live license gate (dongle/module licensing design §3.1,
// telemetry study §1 layer 1). Providers run in the fixed canonical
// order Dongle → LicenseFile → Online → Trial → DevMode — user-
// editable configuration can neither reorder nor remove a provider —
// and the first USABLE snapshot wins, so a non-granting snapshot
// (expired/tampered file) never blocks a later usable trial/online
// grant. When nothing grants, the most specific failure is kept. Signature verification is fail-closed for granting and
// fail-open only for read access to existing data: a licensing
// failure NEVER bricks a customer's access to their own records —
// the app opens in view-only (demo) mode with the License window
// reachable (owner decisions D1/D2, settled 2026-11-24).
//
// Merged: EntitlementSnapshot, IEntitlementProvider, VendorKey,
//         LicensePayload, DongleProbe, LastSeenStore,
//         DongleProvider, LicenseFileProvider, OnlineProvider,
//         DevModeProvider, EntitlementService
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.App.Navigation;
using ShouTech.Domain;
using ShouTech.Domain.Enums;

namespace ShouTech.App.Services
{
    public enum EntitlementStatus
    {
        Valid,
        GracePeriod,
        Expired,
        NotFound,
        SignatureInvalid,
        BindingMismatch,
        DongleMissing,
        Revoked,
        LimitExceeded
    }

    public enum EntitlementSource
    {
        None,
        Dongle,
        LicenseFile,
        Online,
        Trial,
        DevMode
    }

    /// <summary>Immutable entitlement snapshot — the only license
    /// truth the shell and services consult.</summary>
    public sealed record EntitlementSnapshot
    {
        public required EntitlementStatus Status { get; init; }
        public string Edition { get; init; } = string.Empty;
        public bool IsTrial { get; init; }
        public bool IsViewer { get; init; }
        public bool IsDeveloper { get; init; }
        public IReadOnlySet<string> Modules { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public string? LicenseId { get; init; }
        public string? CustomerName { get; init; }
        public string? DongleSerial { get; init; }
        public string BindingMode { get; init; } = "Legacy";
        public int? MaxUsers { get; init; }
        public int? MaxCompanies { get; init; }
        public int? MaxDevices { get; init; }
        public DateTime? ExpiresAt { get; init; }
        public DateTime? GraceEndsAt { get; init; }
        public EntitlementSource Source { get; init; } = EntitlementSource.None;
        public DateTime ValidatedAtUtc { get; init; } = AppClock.UtcNow;

        /// <summary>The LIC catalog code describing the failure when
        /// the snapshot does not grant; null when usable.</summary>
        public string? FailureCode { get; init; }

        public bool IsUsable => Status is EntitlementStatus.Valid or EntitlementStatus.GracePeriod;

        /// <summary>Write access from the license layer alone. The
        /// demo gate (EntitlementService.IsDemoMode) additionally
        /// honors an applied server verdict.</summary>
        public bool CanWrite => IsUsable && !IsViewer;

        /// <summary>Existing company data always stays reachable
        /// read-only (view/print/export/backup-create) even when
        /// this snapshot grants no writes — expiry or a licensing
        /// failure never bricks access to the customer's records.</summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
            Justification = "Instance property by design: callers ask the snapshot, and a future status may narrow read-only access.")]
        public bool AllowsExistingDataReadOnly => true;

        /// <summary>Specificity rank for choosing which failure to
        /// report when several providers fail: a revoked/tampered/
        /// mismatched license is more informative than a plain
        /// expiry, which beats "nothing found".</summary>
        internal static int FailureRank(EntitlementStatus status) => status switch
        {
            EntitlementStatus.Revoked => 60,
            EntitlementStatus.SignatureInvalid => 50,
            EntitlementStatus.BindingMismatch => 40,
            EntitlementStatus.DongleMissing => 40,
            EntitlementStatus.LimitExceeded => 30,
            EntitlementStatus.Expired => 20,
            EntitlementStatus.NotFound => 10,
            _ => 0
        };

        public static EntitlementSnapshot NotFound() => new()
        {
            Status = EntitlementStatus.NotFound,
            FailureCode = ErrorCodes.LicenseNotFound,
            ValidatedAtUtc = AppClock.UtcNow
        };
    }

    /// <summary>One entitlement source. Returns null when the source
    /// is not applicable on this machine (no dongle, no file, no
    /// server configured) so the chain falls through.</summary>
    public interface IEntitlementProvider
    {
        string Name { get; }
        Task<EntitlementSnapshot?> TryLoadAsync(CancellationToken ct = default);
    }

    // ========== VendorKey.cs ==========
    /// <summary>
    /// The vendor's license-signing public key. The release-embedded
    /// key is the production trust root. The
    /// SHOUTECH_LICENSE_PUBLIC_KEY environment override is honored
    /// ONLY in Debug builds (local development); a Release build
    /// ignores the environment entirely, so a field-set variable can
    /// never substitute an attacker's signing key. Tests use the
    /// internal seam below (friend assemblies only), which no
    /// environment/config edit can reach. The matching private key
    /// is the vendor's offline issuance key; it never ships and is
    /// never read by this program.
    /// </summary>
    public static class VendorKey
    {
        public const string EnvOverrideName = "SHOUTECH_LICENSE_PUBLIC_KEY";

        // RSA-4096 release verification key (public half only).
        // Custody: the matching private key is vendor-held offline
        // item (generated with dev/LicenseCreator.exe genkey); it
        // is never in this repository and never ships. This embedded
        // key was rotated once during development (2026-11-24)
        // before any license had been issued against the first pair,
        // so no issued license is affected; see
        // docs/LICENSING_BUILD.md.
        public const string ReleasePublicKeyPem = """
            -----BEGIN PUBLIC KEY-----
            MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEAygrWsQfjPh/wJgE0V6bF
            xHIT4x4kzmQ4WOdI5Rqnl6W28/f2x9p0qJe+BCB0exFzaT3q+I9JcdAAYEtnF0Aq
            Kdh6creSjGjxNphnhJDiPBFShSGSQmmBNi+qGIlnozzRCBmOfAi7I/cIIdxLNZ3s
            u1V8kBBxCCNLIe2mtRHuPsCVvnkDwU9+QDbm311q0J88HJu2JKezE8AeZE1wAeCO
            LkaOVN4zCCmfKDdgqrHoCLPtI3Dvd6i2ssaJBovneTiLAejIj5wO3RQLpPv6FqsE
            yYZMdWnafqbnlaLMwy6KAi6se7PJ6EGRVNK/wPFt+clqwyp0AanJdCqCOQkCOEJU
            0erhV5VEK1Ckt+c1+BbzayzCsD6eMrGvP9aeAUORqYkT7zyBvHA39evZ7HEHYxI5
            BGwEb3lawwrV3iywgGZOIctTe+OhKB+2XWL5sMXZia5/S7NrOn+ayh2xhKaBYrBE
            XFcjpsEo7rc89ZLeSH+H3ZrC2WaUTTTWCHy8753AVEWOZGIy8KxBf29jyP4hfQtN
            hjgHifoC9SCmOBaqPh7hilFW8drWfCD/dCBDHJZiTHVh2+xD89psDFVQlW+cBiPp
            rV5fwSRpepbmmWaciYo6mnJGPisuu8ihzedQFi59EZO99EhmNmbkBktOsIiwta/2
            Yajroc65qRmwP74AS6tOm58CAwEAAQ==
            -----END PUBLIC KEY-----
            """;

        /// <summary>Test-only key seam (InternalsVisibleTo friend
        /// assemblies: Kern.Tests and the dev harnesses). Not
        /// reachable from configuration, environment, or the UI.</summary>
        internal static string? TestPublicKeyPemOverride { get; set; }

        public static string ResolvePublicKeyPem()
        {
            if (!string.IsNullOrWhiteSpace(TestPublicKeyPemOverride))
                return TestPublicKeyPemOverride.Trim();
#if DEBUG
            var fromEnv = Environment.GetEnvironmentVariable(EnvOverrideName);
            return string.IsNullOrWhiteSpace(fromEnv) ? ReleasePublicKeyPem : fromEnv.Trim();
#else
            return ReleasePublicKeyPem;
#endif
        }

        /// <summary>RSA-PSS-SHA256 verification — the same scheme the
        /// STEI packages and support grants already use.</summary>
        public static bool Verify(byte[] data, byte[] signature)
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(ResolvePublicKeyPem());
            return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        }
    }

    /// <summary>
    /// Endpoint policy for every license/activation HTTP call:
    /// HTTPS only. A configured base URL that is not an absolute
    /// https URI (or carries user-info) is refused — the call is
    /// skipped fail-closed, never downgraded to plaintext. The
    /// single exception is http on a loopback host in Debug builds
    /// (local development server); Release refuses even that.
    /// Relative endpoint paths cannot escape to another host.
    /// </summary>
    internal static class SecureEndpoint
    {
        public static bool IsAllowedBaseUrl(string? baseUrl)
            => TryCreate(baseUrl, null, out _);

        public static bool TryCreate(string? baseUrl, string? relativePath, out Uri uri)
        {
            uri = null!;
            if (string.IsNullOrWhiteSpace(baseUrl) ||
                !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var baseUri) ||
                !string.IsNullOrEmpty(baseUri.UserInfo) ||
                string.IsNullOrEmpty(baseUri.Host))
                return false;

            var schemeOk = baseUri.Scheme == Uri.UriSchemeHttps
#if DEBUG
                || (baseUri.Scheme == Uri.UriSchemeHttp && baseUri.IsLoopback)
#endif
                ;
            if (!schemeOk)
                return false;

            if (string.IsNullOrWhiteSpace(relativePath))
            {
                uri = baseUri;
                return true;
            }

            var path = relativePath.Trim();
            // An absolute or protocol-relative endpoint would let
            // config redirect license traffic to another host.
            if (path.Contains("://", StringComparison.Ordinal) ||
                path.StartsWith("//", StringComparison.Ordinal) ||
                path.Contains('\\'))
                return false;

            var combined = baseUri.AbsoluteUri.TrimEnd('/') + "/" + path.TrimStart('/');
            if (!Uri.TryCreate(combined, UriKind.Absolute, out var result) ||
                !string.Equals(result.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(result.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
                result.Port != baseUri.Port)
                return false;

            uri = result;
            return true;
        }
    }

    // ========== LicensePayload.cs ==========
    /// <summary>The signed license payload (design §4.2.2). The
    /// payload JSON is signed verbatim — the envelope carries the
    /// exact string that was signed, so verification never depends on
    /// re-serialization.</summary>
    public sealed class LicensePayload
    {
        public string LicenseId { get; set; } = string.Empty;
        public string Customer { get; set; } = string.Empty;
        public string Edition { get; set; } = string.Empty;
        public List<string> Modules { get; set; } = new();
        public int? MaxUsers { get; set; }
        public int? MaxCompanies { get; set; }
        public int? MaxDevices { get; set; }
        public string? DongleSerial { get; set; }
        public string BindingMode { get; set; } = "Legacy";
        /// <summary>Component type → component hash (study §4.4).
        /// Hardware mode requires a strong multi-component match.</summary>
        public Dictionary<string, string>? Fingerprint { get; set; }
        public DateTime IssuedAtUtc { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
        public int GraceDays { get; set; }
        public bool IsTrial { get; set; }
        public bool IsViewer { get; set; }
        public bool IsDeveloper { get; set; }
        /// <summary>Per-user binding (owner 2026-12-31): the
        /// person's email and the PBKDF2 verifier of the small
        /// password the company issued for that email. The plain
        /// password is never in the file; import checks both
        /// before accepting. Empty on developer/legacy files.</summary>
        public string UserEmail { get; set; } = string.Empty;
        public string PasswordVerifier { get; set; } = string.Empty;
    }

    /// <summary>On-disk / on-wire envelope: the payload JSON exactly
    /// as signed, plus the base64 RSA-PSS signature over its UTF-8
    /// bytes.</summary>
    public sealed class LicenseEnvelope
    {
        public string Payload { get; set; } = string.Empty;
        public string Signature { get; set; } = string.Empty;
    }

    /// <summary>Verifies an envelope and evaluates the payload into a
    /// snapshot. Shared by the file and online providers so a license
    /// means the same thing however it arrived.</summary>
    public static class LicenseEnvelopeEvaluator
    {
        /// <summary>Returns null when the envelope cannot be parsed
        /// at all (caller decides whether that is a fall-through or a
        /// signature-invalid snapshot); a parsed-but-unverifiable or
        /// mismatched envelope yields a non-granting snapshot.</summary>
        public static EntitlementSnapshot? Evaluate(
            string envelopeJson,
            EntitlementSource source,
            DeviceFingerprint fingerprint,
            string? dongleSerialEvidence,
            bool clockSuspicious,
            DateTime nowUtc)
        {
            // Encrypted v2 envelopes are the only license files
            // that grant anything: signature verified, payload
            // decrypted. The device information recorded in the
            // file is compared and logged, never used as a lock.
            // A plaintext (v1) file is refused, never granted.
            if (envelopeJson.Contains("\"version\"", StringComparison.Ordinal))
            {
                string? payloadJson;
                using (var vendor = RSA.Create())
                {
                    vendor.ImportFromPem(VendorKey.ResolvePublicKeyPem());
                    payloadJson = ActivationCore.TryOpenEncrypted(envelopeJson, vendor, out _);
                }
                if (payloadJson is null)
                    return Invalid(source, nowUtc);
                LicensePayload? decrypted;
                try
                {
                    decrypted = JsonSerializer.Deserialize<LicensePayload>(payloadJson, JsonDefs.AppSetngRead);
                }
                catch (JsonException)
                {
                    return Invalid(source, nowUtc);
                }
                return decrypted is null
                    ? Invalid(source, nowUtc)
                    : EvaluatePayload(decrypted, source, fingerprint, dongleSerialEvidence, clockSuspicious, nowUtc);
            }

            return Invalid(source, nowUtc);
        }

        private static EntitlementSnapshot Invalid(EntitlementSource source, DateTime nowUtc) => new()
        {
            Status = EntitlementStatus.SignatureInvalid,
            Source = source,
            FailureCode = ErrorCodes.LicenseSignatureInvalid,
            ValidatedAtUtc = nowUtc
        };

        private static EntitlementSnapshot BindingFailure(EntitlementSnapshot snapshot) => snapshot with
        {
            Status = EntitlementStatus.BindingMismatch,
            FailureCode = ErrorCodes.LicenseBindingMismatch
        };

        public static EntitlementSnapshot EvaluatePayload(
            LicensePayload payload,
            EntitlementSource source,
            DeviceFingerprint fingerprint,
            string? dongleSerialEvidence,
            bool clockSuspicious,
            DateTime nowUtc)
        {
            var snapshot = new EntitlementSnapshot
            {
                Status = EntitlementStatus.Valid,
                Edition = payload.IsDeveloper ? "Developer" : payload.Edition,
                IsTrial = payload.IsTrial,
                IsViewer = payload.IsViewer,
                IsDeveloper = payload.IsDeveloper,
                // Only known module keys can ever be granted; an
                // unknown key in a signed payload grants nothing.
                Modules = new HashSet<string>(
                    (payload.Modules ?? new List<string>())
                        .Select(m => m?.Trim() ?? string.Empty)
                        .Where(m => ModuleMap.KnownLicenseModules.Contains(m, StringComparer.OrdinalIgnoreCase))
                        .Select(m => ModuleMap.KnownLicenseModules.First(
                            k => string.Equals(k, m, StringComparison.OrdinalIgnoreCase))),
                    StringComparer.OrdinalIgnoreCase),
                LicenseId = payload.LicenseId,
                CustomerName = payload.Customer,
                DongleSerial = payload.DongleSerial,
                BindingMode = string.IsNullOrWhiteSpace(payload.BindingMode) ? "Legacy" : payload.BindingMode.Trim(),
                MaxUsers = payload.MaxUsers,
                MaxCompanies = payload.MaxCompanies,
                MaxDevices = payload.MaxDevices,
                ExpiresAt = payload.ExpiresAtUtc,
                GraceEndsAt = payload.ExpiresAtUtc is { } expiry ? expiry.AddDays(Math.Max(0, payload.GraceDays)) : null,
                Source = source,
                ValidatedAtUtc = nowUtc
            };

            // Binding is explicit in newly issued licenses. Legacy files retain
            // their historical behavior; new commercial files must use Dongle
            // or Hardware and are always evaluated fail-closed.
            var bindingMode = snapshot.BindingMode;
            if (!bindingMode.Equals("Legacy", StringComparison.OrdinalIgnoreCase) &&
                !bindingMode.Equals("Dongle", StringComparison.OrdinalIgnoreCase) &&
                !bindingMode.Equals("Hardware", StringComparison.OrdinalIgnoreCase))
                return BindingFailure(snapshot);

            if (bindingMode.Equals("Dongle", StringComparison.OrdinalIgnoreCase) ||
                (bindingMode.Equals("Legacy", StringComparison.OrdinalIgnoreCase) &&
                 !string.IsNullOrWhiteSpace(payload.DongleSerial)))
            {
                if (string.IsNullOrWhiteSpace(payload.DongleSerial))
                    return BindingFailure(snapshot);

                if (string.IsNullOrWhiteSpace(dongleSerialEvidence))
                {
                    return snapshot with
                    {
                        Status = EntitlementStatus.DongleMissing,
                        FailureCode = ErrorCodes.DongleNotFound
                    };
                }

                if (!string.Equals(dongleSerialEvidence.Trim(), payload.DongleSerial.Trim(), StringComparison.OrdinalIgnoreCase))
                    return BindingFailure(snapshot);
            }

            if (bindingMode.Equals("Hardware", StringComparison.OrdinalIgnoreCase))
            {
                if (payload.Fingerprint is not { Count: > 0 })
                    return BindingFailure(snapshot);

                var match = FingerprintMatcher.Evaluate(payload.Fingerprint, fingerprint.Components);
                // Require three comparable components. One component may drift
                // (for example a replaced NIC); multiple changes or two strong
                // changes fail closed.
                if (match.ComparableCount < 3 || match.Kind == FpMatchKind.Mismatch)
                    return BindingFailure(snapshot);
            }
            else if (bindingMode.Equals("Legacy", StringComparison.OrdinalIgnoreCase) &&
                     payload.Fingerprint is { Count: > 0 })
            {
                // Legacy device hashes remain audit-only for previously issued
                // files. New hardware-bound licenses use the strict mode above.
                var match = FingerprintMatcher.Evaluate(payload.Fingerprint, fingerprint.Components);
                if (match.Kind == FpMatchKind.Mismatch)
                {
                    AppHost.Logging?.LogWarning("Entitlements",
                        $"Legacy license {payload.LicenseId} is running on a different device; difference recorded for audit.");
                    try
                    {
                        SecurityAuditLog.Write(
                            AppState.CurrentCompanyCode, AppState.CurrentUser?.Id,
                            AppState.CurrentUser?.Username ?? "system",
                            SecurityAuditLog.LicenseDeviceDifference,
                            $"license={payload.LicenseId};source={source}");
                    }
                    catch (Exception ex)
                    {
                        AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Entitlements.DeviceDifferenceAudit");
                    }
                }
            }

            if (clockSuspicious)
            {
                return snapshot with
                {
                    Status = EntitlementStatus.BindingMismatch,
                    FailureCode = ErrorCodes.LicenseBindingMismatch
                };
            }

            if (snapshot.ExpiresAt is { } expiresAt)
            {
                if (nowUtc > (snapshot.GraceEndsAt ?? expiresAt))
                {
                    return snapshot with
                    {
                        Status = EntitlementStatus.Expired,
                        FailureCode = ErrorCodes.LicenseExpired
                    };
                }

                if (nowUtc > expiresAt)
                {
                    return snapshot with
                    {
                        Status = EntitlementStatus.GracePeriod,
                        FailureCode = ErrorCodes.LicenseGracePeriod
                    };
                }
            }

            // A signed limit that is zero/negative can never be
            // satisfied: fail closed to read-only instead of
            // silently treating it as unlimited.
            if (snapshot.MaxUsers is <= 0 || snapshot.MaxCompanies is <= 0 || snapshot.MaxDevices is <= 0)
            {
                return snapshot with
                {
                    Status = EntitlementStatus.LimitExceeded,
                    FailureCode = ErrorCodes.LicenseReadOnly
                };
            }

            return snapshot;
        }
    }

    // ========== DongleProbe.cs ==========
    /// <summary>
    /// Shared dongle evidence for the provider chain. Native detection
    /// runs through SecEngInterop; while SecEng is not shipped the
    /// probe honestly reports "native unavailable". The serial
    /// evidence used for payload binding is, until HID productization
    /// (D5 follow-on), the serial recorded in configuration at sale
    /// time — the design §4.2.2 interim binding. When the native
    /// provider is productized it fills DetectedSerial and takes
    /// precedence automatically.
    /// </summary>
    public sealed class DongleProbe
    {
        private bool _probed;

        public bool NativeAvailable { get; private set; }
        public bool DonglePresent { get; private set; }
        public string? DetectedSerial { get; private set; }

        public void Probe()
        {
            if (_probed)
                return;
            _probed = true;

            try
            {
                DonglePresent = SecEngInterop.ST_IsDonglePresent();
                NativeAvailable = true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                // SecEng.dll is not part of the build yet (design
                // §1.1): absence is a fact to record, not an error.
                NativeAvailable = false;
                DonglePresent = false;
            }
            catch (Exception ex)
            {
                NativeAvailable = false;
                DonglePresent = false;
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Entitlements.DongleProbe");
            }
        }

        /// <summary>Only a serial read from the physical dongle is evidence.
        /// Configuration values are not trusted because they can be copied
        /// or edited and therefore cannot authenticate a hardware token.</summary>
        public string? SerialEvidence
        {
            get
            {
                Probe();
                return string.IsNullOrWhiteSpace(DetectedSerial) ? null : DetectedSerial.Trim();
            }
        }
    }

    // ========== LastSeenStore.cs ==========
    /// <summary>
    /// Clock-rollback guard: the highest UTC instant this
    /// installation has observed, kept across runs in two copies.
    /// Rules (Man 2026-12-25, protect date/time from tampering):
    /// - The stored value is a ratchet: writes never move it back.
    /// - On Windows the payload is DPAPI-protected and carries a
    ///   format marker; a plain forged timestamp replacing the
    ///   protected file is tamper evidence, never silently read.
    ///   A legacy plain value from before this format is accepted
    ///   once and immediately rewritten protected.
    /// - Off Windows (test hosts) the payload carries a checksum
    ///   so casual edits are detected; determined local tampering
    ///   there is bounded by file access, as documented.
    /// - Observe() runs at startup and on every entitlement
    ///   refresh — trial, online and ordinary use all raise the
    ///   mark, not only a usable license file — and feeds
    ///   AppClock so effective time never moves backwards.
    /// Deleting both copies is indistinguishable from a fresh
    /// install; the trial's signed redundant copies and signed
    /// server time remain the other lines of defense.
    /// </summary>
    public sealed class LastSeenStore
    {
        private const string Marker = "STCK1|";
        private readonly string _path;
        private readonly string _backupPath;
        private readonly string? _legacyPath;

        public LastSeenStore(string? path = null)
        {
            _path = path ?? Path.Combine(AppPaths.Cfg, "seen.stc");
            _legacyPath = path is null
                ? Path.Combine(AppPaths.Cfg, "lastseen.dat") : null;
            // Opaque backup name (owner 2026-12-30): seen2.stc,
            // never seen.stc.bak in Data.
            _backupPath = path is null
                ? Path.Combine(AppPaths.Cfg, "seen2.stc")
                : _path + ".bak";
        }

        /// <summary>True when a copy existed but failed integrity
        /// (forged plain text, bad checksum, unprotectable blob).</summary>
        public bool TamperSuspected { get; private set; }

        public DateTime? Read()
        {
            var main = ReadOne(_path);
            var backup = ReadOne(_backupPath);
            if (_legacyPath is not null && backup.Value is null)
                backup = ReadOne(_path + ".bak");
            if (_legacyPath is not null && !main.Protected && !backup.Protected)
            {
                var legacyMain = ReadOne(_legacyPath);
                var legacyBackup = ReadOne(_legacyPath + ".bak");
                if (legacyMain.Value is not null || legacyBackup.Value is not null)
                {
                    main = legacyMain;
                    backup = legacyBackup;
                }
            }
            // Once either copy carries the protected format, a
            // plain copy is a forgery, not a legacy value: only
            // the protected copies count.
            if (main.Protected || backup.Protected)
            {
                if (main.LegacyPlain || backup.LegacyPlain)
                    TamperSuspected = true;
                var values = new[] { main, backup }
                    .Where(r => r.Protected && r.Value is not null)
                    .Select(r => r.Value!.Value)
                    .ToList();
                return values.Count == 0 ? null : values.Max();
            }
            var legacy = new[] { main, backup }
                .Where(r => r.Value is not null)
                .Select(r => r.Value!.Value)
                .ToList();
            return legacy.Count == 0 ? null : legacy.Max();
        }

        private readonly record struct CopyRead(
            DateTime? Value, bool Protected, bool LegacyPlain);

        private CopyRead ReadOne(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return new CopyRead(null, false, false);
                var raw = File.ReadAllBytes(path);
                var text = TryUnprotect(raw);
                if (text is null)
                {
                    // Legacy plain timestamp (pre-marker format):
                    // accepted once; Observe rewrites it protected,
                    // after which plain text is tamper evidence.
                    var plain = Encoding.UTF8.GetString(raw).Trim();
                    if (TryParse(plain, out var legacy) &&
                        !plain.StartsWith(Marker, StringComparison.Ordinal))
                        return new CopyRead(legacy, false, true);
                    TamperSuspected = true;
                    return new CopyRead(null, false, false);
                }
                if (!text.StartsWith(Marker, StringComparison.Ordinal))
                {
                    TamperSuspected = true;
                    return new CopyRead(null, false, false);
                }
                var body = text[Marker.Length..];
                var split = body.LastIndexOf('|');
                if (split <= 0)
                {
                    TamperSuspected = true;
                    return new CopyRead(null, false, false);
                }
                var iso = body[..split];
                var checksum = body[(split + 1)..];
                if (!string.Equals(checksum, Checksum(iso), StringComparison.Ordinal) ||
                    !TryParse(iso, out var parsed))
                {
                    TamperSuspected = true;
                    return new CopyRead(null, false, false);
                }
                return new CopyRead(parsed, true, false);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Entitlements.LastSeenStore.Read");
                return new CopyRead(null, false, false);
            }
        }

        private static bool TryParse(string text, out DateTime utc)
            => DateTime.TryParse(text.Trim(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal |
                System.Globalization.DateTimeStyles.AdjustToUniversal, out utc);

        private static string Checksum(string iso)
            => Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(Marker + iso + "|ShouTechClockGuard")));

        /// <summary>Ratchet write: an earlier value never replaces
        /// a later one. Both copies are replaced atomically.</summary>
        public void Write(DateTime utc)
        {
            try
            {
                var existing = Read();
                var value = existing is { } e && e > utc ? e : utc;
                var iso = DateTime.SpecifyKind(value, DateTimeKind.Utc)
                    .ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                var payload = Encoding.UTF8.GetBytes($"{Marker}{iso}|{Checksum(iso)}");
                var bytes = TryProtect(payload) ?? payload;
                WriteAtomic(_path, bytes);
                WriteAtomic(_backupPath, bytes);
                if (_legacyPath is not null)
                    SecSt.DeleteLegacy(_legacyPath, _legacyPath + ".bak",
                        _path + ".bak");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Entitlements.LastSeenStore.Write");
            }
        }

        private static void WriteAtomic(string path, byte[] bytes)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }

        /// <summary>Observe the wall clock against the persisted
        /// mark, raise the mark to the effective instant, and
        /// return the observation for logging/audit.</summary>
        public ClockObservation Observe()
        {
            var persisted = Read();
            var observation = AppClock.Observe(
                persisted is { } p
                    ? new DateTimeOffset(DateTime.SpecifyKind(p, DateTimeKind.Utc))
                    : null);
            Write(observation.HighWaterUtc.UtcDateTime);
            return observation;
        }

        /// <summary>True when the WALL clock is materially earlier
        /// than the last validated instant (10-minute tolerance
        /// for ordinary clock corrections), or a copy failed
        /// integrity. Compare against wall time, never effective
        /// time — effective time is floored at the mark by design.</summary>
        public bool IsClockSuspicious(DateTime wallUtc)
        {
            var last = Read();
            return TamperSuspected ||
                   (last is { } seen && wallUtc < seen.AddMinutes(-10));
        }

        private static byte[]? TryProtect(byte[] data)
        {
            if (!OperatingSystem.IsWindows())
                return null;
            try
            {
                return ProtectedData.Protect(
                    data, null, DataProtectionScope.CurrentUser);
            }
            catch (Exception ex) when (ex is PlatformNotSupportedException or CryptographicException)
            {
                return null;
            }
        }

        private static string? TryUnprotect(byte[] data)
        {
            if (!OperatingSystem.IsWindows())
            {
                // Plain marker payload with checksum (see class doc).
                var text = Encoding.UTF8.GetString(data);
                return text.StartsWith(Marker, StringComparison.Ordinal) ? text : null;
            }
            try
            {
                var plain = ProtectedData.Unprotect(
                    data, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch (Exception ex) when (ex is PlatformNotSupportedException or CryptographicException or FormatException)
            {
                return null;
            }
        }
    }


    /// <summary>
    /// In-database copy of the clock high-water mark (migration
    /// 214 clock_guard). Observed when a company binds, after its
    /// schema is ensured: deleting the guard files cannot reset
    /// effective time while the company database remains, and
    /// restoring an older database cannot reset it while the
    /// guard files remain. The ratchet only moves forward.
    /// </summary>
    public static class ClockGuardDb
    {
        public static void Observe(string? companyCode)
        {
            if (string.IsNullOrWhiteSpace(companyCode))
                return;
            try
            {
                var connectionString = DatabaseRuntime.GetConnectionString();
                if (string.IsNullOrWhiteSpace(connectionString))
                    return;
                var postgres = DatabaseRuntime.IsPostgreSql();
                using System.Data.Common.DbConnection connection = postgres
                    ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
                    : new SqliteConnection(connectionString);
                connection.Open();

                DateTimeOffset? stored = null;
                using (var select = connection.CreateCommand())
                {
                    select.CommandText =
                        "SELECT high_water_utc FROM clock_guard WHERE company_code = @code";
                    Add(select, "@code", companyCode.Trim());
                    var value = select.ExecuteScalar();
                    if (value is DateTime dt)
                        stored = new DateTimeOffset(
                            DateTime.SpecifyKind(dt, DateTimeKind.Utc));
                    else if (value is DateTimeOffset dto)
                        stored = dto.ToUniversalTime();
                    else if (value is string text &&
                             AppClock.TryParseUtc(text, out var parsed))
                        stored = parsed;
                }

                var observation = AppClock.Observe(stored);
                var high = observation.HighWaterUtc;
                using var upsert = connection.CreateCommand();
                upsert.CommandText = postgres
                    ? """
                      INSERT INTO clock_guard (company_code, high_water_utc, updated_at)
                      VALUES (@code, @high, now())
                      ON CONFLICT (company_code) DO UPDATE
                      SET high_water_utc = GREATEST(clock_guard.high_water_utc, EXCLUDED.high_water_utc),
                          updated_at = now()
                      """
                    : """
                      INSERT INTO clock_guard (company_code, high_water_utc, updated_at)
                      VALUES (@code, @high, datetime('now'))
                      ON CONFLICT(company_code) DO UPDATE
                      SET high_water_utc = MAX(clock_guard.high_water_utc, excluded.high_water_utc),
                          updated_at = datetime('now')
                      """;
                Add(upsert, "@code", companyCode.Trim());
                Add(upsert, "@high", postgres
                    ? high
                    : AppClock.FormatUtc(high));
                upsert.ExecuteNonQuery();

                if (observation.Suspicious)
                    AppHost.Logging.LogWarning("ClockGuard",
                        $"Clock tampering suspected at company open: wall={observation.WallUtc:O} " +
                        $"effective={observation.EffectiveUtc:O} rollback={observation.RollbackSuspected} " +
                        $"forwardJump={observation.ForwardJumpSuspected}.");
            }
            catch (Exception ex)
            {
                // Never block opening a company on the guard; the
                // file copies still floor effective time.
                AppHost.Errors.Report(
                    ErrorCodes.NonFatalInternalFailure, ex, "ClockGuardDb.Observe");
            }
        }

        private static void Add(
            System.Data.Common.DbCommand command, string name, object? value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
    }

    // ========== DongleProvider.cs ==========
    /// <summary>
    /// The owner's target state (design §4.2.1). It performs the
    /// native detection probe so dongle evidence is shared with the
    /// chain, but as an entitlement SOURCE it reports not-applicable
    /// until the native stubs are productized: prot.cpp's
    /// validateLicense is an explicit stub that accepts any blob, and
    /// granting modules from a stub would be a fake. When SecEng
    /// ships with real signed-blob verification and HID I/O (D5
    /// follow-on project), this provider builds its snapshot from
    /// ST_ValidateSession and takes its place at the head of the
    /// chain with no other code changing.
    /// </summary>
    public sealed class DongleProvider : IEntitlementProvider
    {
        private readonly DongleProbe _probe;
        private readonly ILogServ _log;

        public DongleProvider(DongleProbe probe, ILogServ log)
        {
            _probe = probe;
            _log = log;
        }

        public string Name => "Dongle";

        public Task<EntitlementSnapshot?> TryLoadAsync(CancellationToken ct = default)
        {
            _probe.Probe();
            _log.LogInfo("Entitlements",
                _probe.NativeAvailable
                    ? $"Dongle provider: native engine present, dongle {(_probe.DonglePresent ? "detected" : "absent")}; entitlement from dongle awaits native productization — falling through."
                    : "Dongle provider: SecEng native engine not shipped — not applicable, falling through.");
            return Task.FromResult<EntitlementSnapshot?>(null);
        }
    }

    // ========== LicenseFileProvider.cs ==========
    /// <summary>
    /// Reads encrypted v2 license files (cfg/license.dat next to
    /// the executable, plus the developer-build dev/ location). A
    /// file that exists but does
    /// not verify yields a SignatureInvalid snapshot — never a silent
    /// fall-through, never a grant.
    /// </summary>
    public sealed class LicenseFileProvider : IEntitlementProvider
    {
        private readonly FingerprintSvc _fingerprint;
        private readonly DongleProbe _probe;
        private readonly LastSeenStore _lastSeen;
        private readonly ILogServ _log;
        private readonly IReadOnlyList<string> _candidatePaths;

        public LicenseFileProvider(
            FingerprintSvc fingerprint,
            DongleProbe probe,
            LastSeenStore lastSeen,
            ILogServ log,
            IReadOnlyList<string>? candidatePaths = null)
        {
            _fingerprint = fingerprint;
            _probe = probe;
            _lastSeen = lastSeen;
            _log = log;
            _candidatePaths = candidatePaths ?? DefaultCandidatePaths();
        }

        public string Name => "LicenseFile";

        public static IReadOnlyList<string> DefaultCandidatePaths()
        {
            var paths = new List<string> { PrimaryPath };
            // Developer builds recognize dev/developer-license.dat
            // by walking up from the program folder. Customer
            // builds without dev/ simply have no developer license.
            // The file grants only when its vendor signature and
            // decryption verify; device information inside it is
            // recorded for comparison, never used as a lock.
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var depth = 0; dir is not null && depth < 7; depth++, dir = dir.Parent)
            {
                var devPath = Path.Combine(dir.FullName, "dev", "developer-license.dat");
                if (!paths.Contains(devPath, StringComparer.OrdinalIgnoreCase))
                    paths.Add(devPath);
            }
            paths.Add(Path.Combine(AppContext.BaseDirectory, "cfg", "developer-license.dat"));
            paths.Add(Path.Combine(AppContext.BaseDirectory, "developer-license.dat"));
            paths.Add(Path.Combine(AppContext.BaseDirectory, "cfg", "license.dat"));
            paths.Add(Path.Combine(AppContext.BaseDirectory, "license.dat"));
            return paths;
        }

        /// <summary>Where an imported customer license file is
        /// installed. Never the developer-license path.</summary>
        public static string PrimaryPath => Path.Combine(AppPaths.Data, "lic.dat");

        public async Task<EntitlementSnapshot?> TryLoadAsync(CancellationToken ct = default)
        {
            EntitlementSnapshot? firstFailure = null;
            foreach (var path in _candidatePaths)
            {
                if (!File.Exists(path))
                    continue;
                string json;
                try
                {
                    json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Entitlements.LicenseFile.Read");
                    var unreadable = new EntitlementSnapshot
                    {
                        Status = EntitlementStatus.SignatureInvalid,
                        Source = EntitlementSource.LicenseFile,
                        FailureCode = ErrorCodes.LicenseSignatureInvalid,
                        ValidatedAtUtc = AppClock.UtcNow
                    };
                    if (firstFailure is null ||
                        EntitlementSnapshot.FailureRank(unreadable.Status) > EntitlementSnapshot.FailureRank(firstFailure.Status))
                        firstFailure = unreadable;
                    continue;
                }
                var snapshot = Evaluate(json);
                if (snapshot is { IsUsable: true })
                    return snapshot;
                if (snapshot is not null && (firstFailure is null ||
                    EntitlementSnapshot.FailureRank(snapshot.Status) > EntitlementSnapshot.FailureRank(firstFailure.Status)))
                    firstFailure = snapshot;
            }
            return firstFailure;
        }

        /// <summary>Evaluates license-file content without touching
        /// the disk — the import path uses it to refuse installing a
        /// file that does not verify.</summary>
        public EntitlementSnapshot? Evaluate(string envelopeJson)
        {
            var now = AppClock.UtcNow;
            var clockSuspicious = _lastSeen.IsClockSuspicious(AppClock.WallUtcNow.UtcDateTime);
            var snapshot = LicenseEnvelopeEvaluator.Evaluate(
                envelopeJson,
                EntitlementSource.LicenseFile,
                _fingerprint.Collect(),
                _probe.SerialEvidence,
                clockSuspicious,
                now);

            if (snapshot is null)
            {
                // A present but unparseable license file is a
                // signature failure, not an absence.
                return new EntitlementSnapshot
                {
                    Status = EntitlementStatus.SignatureInvalid,
                    Source = EntitlementSource.LicenseFile,
                    FailureCode = ErrorCodes.LicenseSignatureInvalid,
                    ValidatedAtUtc = now
                };
            }

            if (snapshot.IsUsable)
                _lastSeen.Write(now);

            if (clockSuspicious && snapshot.IsUsable)
                _log.LogWarning("Entitlements", "Clock rollback suspected at license validation (LIC-8006 evaluation applied).");

            return snapshot;
        }
    }

    // ========== OnlineProvider.cs ==========
    /// <summary>
    /// Online activation (design §4.2.3): extends the license
    /// validation exchange — the server response may carry a signed
    /// <c>entitlements</c> envelope, which is verified exactly like a
    /// license file. An unsigned response can refresh status in
    /// LicenSvc, but it NEVER grants entitlements here. Inert until
    /// an activation server is configured.
    /// </summary>
    public sealed class OnlineProvider : IEntitlementProvider
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

        private readonly IDevInfoSv _deviceInfo;
        private readonly FingerprintSvc _fingerprint;
        private readonly DongleProbe _probe;
        private readonly ILogServ _log;
        private readonly Func<string?> _licenseKey;
        private readonly Func<string?> _baseUrl;
        private readonly HttpClient _http;

        public OnlineProvider(
            IDevInfoSv deviceInfo,
            FingerprintSvc fingerprint,
            DongleProbe probe,
            ILogServ log,
            Func<string?>? licenseKey = null,
            Func<string?>? baseUrl = null,
            HttpClient? http = null)
        {
            _deviceInfo = deviceInfo;
            _fingerprint = fingerprint;
            _probe = probe;
            _log = log;
            _licenseKey = licenseKey ?? DefaultLicenseKey;
            _baseUrl = baseUrl ?? (() => AppCfgSvc.Current.Licensing?.Activation?.ActivationServer);
            _http = http ?? Http;
        }

        public string Name => "Online";

        private static string? DefaultLicenseKey()
        {
            var fromService = AppHost.License?.Current?.LicenseKey;
            if (!string.IsNullOrWhiteSpace(fromService))
                return fromService;
            var fromConfig = AppCfgSvc.Current.Licensing?.DongleInfo?.SerialNumber;
            return string.IsNullOrWhiteSpace(fromConfig) ? null : fromConfig;
        }

        public async Task<EntitlementSnapshot?> TryLoadAsync(CancellationToken ct = default)
        {
            var baseUrl = _baseUrl();
            var key = _licenseKey();
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(key))
                return null;

            var endpoint = AppCfgSvc.Current.OnlineServices?.LicenseValidateEndpoint ?? "/license/validate";
            if (!SecureEndpoint.TryCreate(baseUrl, endpoint, out var url))
            {
                _log.LogWarning("Entitlements",
                    "Online provider: activation server is not an allowed HTTPS endpoint — refusing to send license data.");
                return null;
            }
            var device = _deviceInfo.Current;
            var payload = JsonSerializer.Serialize(new
            {
                licenseKey = key,
                hardwareId = device.HardwareId,
                deviceId = device.DeviceId,
                appVersion = device.AppVersion
            }, JsonDefs.Indented);

            try
            {
                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync(url, content, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _log.LogInfo("Entitlements", $"Online provider: validation returned {(int)response.StatusCode} — falling through.");
                    return null;
                }

                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("entitlements", out var claim) || claim.ValueKind != JsonValueKind.Object)
                {
                    _log.LogInfo("Entitlements", "Online provider: response carried no signed entitlements claim — not granting.");
                    return null;
                }

                var snapshot = LicenseEnvelopeEvaluator.Evaluate(
                    claim.GetRawText(),
                    EntitlementSource.Online,
                    _fingerprint.Collect(),
                    _probe.SerialEvidence,
                    clockSuspicious: false,
                    AppClock.UtcNow);

                if (snapshot is null || snapshot.Status == EntitlementStatus.SignatureInvalid)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.LicenseSignatureInvalid,
                        new InvalidOperationException("Online entitlements claim failed signature verification."),
                        "Entitlements.OnlineProvider");
                    return null;
                }

                return snapshot;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _log.LogInfo("Entitlements", $"Online provider unavailable ({ex.GetType().Name}) — falling through.");
                return null;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Entitlements.OnlineProvider");
                return null;
            }
        }
    }

    // ========== DevModeProvider.cs ==========
    /// <summary>
    /// The formalized, fenced LOCAL-DEV grant (design §4.2.4). Active
    /// ONLY in Debug builds AND with Licensing.DevMode = true in
    /// config (default false, absent from the shipped config's
    /// semantics — the shipped file carries it explicitly false).
    /// A Release build compiles the grant away entirely: editing JSON
    /// in the field cannot switch it on. Every activation is logged
    /// with a coded warning and the snapshot is stamped Source =
    /// DevMode so the shell can show a persistent DEV marker.
    /// </summary>
    public sealed class DevModeProvider : IEntitlementProvider
    {
        private readonly ILogServ _log;

        public DevModeProvider(ILogServ log) => _log = log;

        public string Name => "DevMode";

        public static IReadOnlySet<string> AllModules { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ModKey.Acc, ModKey.Inv, ModKey.Sales, ModKey.Purch,
            ModKey.Crm, ModKey.Hr, ModKey.Mfg, ModKey.Pos,
            ModKey.Ai, ModKey.AdvRpt, ModKey.MultiCur, ModKey.WhiteLabel
        };

        public Task<EntitlementSnapshot?> TryLoadAsync(CancellationToken ct = default)
        {
            var requested = AppCfgSvc.Current.Licensing?.DevMode == true;
#if DEBUG
            if (requested)
            {
                _log.LogWarning("Entitlements",
                    "DevMode license grant ACTIVE (Debug build, config-fenced). This grant is impossible in Release builds.");
                return Task.FromResult<EntitlementSnapshot?>(new EntitlementSnapshot
                {
                    Status = EntitlementStatus.Valid,
                    Edition = "Developer",
                    Modules = AllModules,
                    LicenseId = "LOCAL-DEV",
                    CustomerName = "Development",
                    Source = EntitlementSource.DevMode,
                    ValidatedAtUtc = AppClock.UtcNow
                });
            }
#else
            if (requested)
            {
                // The fence, made visible: a field-edited config that
                // asks for a dev grant on a Release build is refused
                // and the refusal is on the record.
                _log.LogWarning("Entitlements",
                    "Licensing.DevMode is true in configuration but is IGNORED in Release builds (fenced grant).");
            }
#endif
            return Task.FromResult<EntitlementSnapshot?>(null);
        }
    }

    // ========== EntitlementService.cs ==========
    public interface IEntitlementService
    {
        EntitlementSnapshot Current { get; }
        event EventHandler? EntitlementsChanged;

        Task<EntitlementSnapshot> InitializeAsync(CancellationToken ct = default);
        Task<EntitlementSnapshot> RefreshAsync(CancellationToken ct = default);

        /// <summary>True when the module may be used at all (core and
        /// platform modules are always entitled; add-ons need the
        /// snapshot to carry them while usable).</summary>
        bool IsEntitled(string moduleKey);

        /// <summary>True when state-changing work is allowed: the
        /// license layer grants writes AND no demo verdict applies.</summary>
        bool CanWrite { get; }

        /// <summary>The demo / view-only state of study §7.4, derived
        /// from signed artifacts only (license snapshot + applied
        /// server verdict) — never from an editable flag.</summary>
        bool IsDemoMode { get; }

        /// <summary>Reason class of the current demo state
        /// ("local-binding", "term", "fingerprint", …) for the
        /// banner; null when not in demo mode.</summary>
        string? DemoReasonClass { get; }

        void EnsureModule(string moduleKey);
        void EnsureCanWrite();
        void EnsureModuleWrite(string moduleKey);

        /// <summary>Viewing/printing/exporting existing data and
        /// creating a backup of it stay allowed in every license
        /// state (expired, tampered, viewer). Restore/import and
        /// any create/edit/post remain write-gated.</summary>
        void EnsureCanExportExistingData();

        /// <summary>Seat/company/device limit checks against a
        /// locally known count. Adding one more beyond a signed
        /// limit is refused; a null limit is unlimited, a
        /// non-positive limit already failed closed at evaluation.</summary>
        bool CanAddUserSeat(int activeUserCount);
        bool CanAddCompany(int existingCompanyCount);
        bool CanAddDevice(int knownDeviceCount);
        void EnsureCanAddUserSeat(int activeUserCount);
        void EnsureCanAddCompany(int existingCompanyCount);
        void EnsureCanAddDevice(int knownDeviceCount);

        /// <summary>Forces read-only when the locally known company
        /// count exceeds the signed MaxCompanies (the startup gate
        /// supplies the count); clears only its own overlay.</summary>
        void ApplyCompanyLimitExceeded(bool exceeded);

        /// <summary>Validates and installs a signed license file,
        /// then refreshes. Refuses (LIC-8007) a file that does not
        /// verify — the previous license is left untouched.</summary>
        Task<EntitlementSnapshot> ImportLicenseFileAsync(string sourcePath, CancellationToken ct = default);

        /// <summary>Import with the per-user email + small
        /// password. A credential-bound license is accepted only
        /// when both match its verifier (LIC-8013 otherwise,
        /// attempts limited with lockout); an unbound legacy or
        /// developer file imports as before.</summary>
        Task<EntitlementSnapshot> ImportLicenseFileAsync(
            string sourcePath, string? email, string? password,
            CancellationToken ct = default);

        /// <summary>Applies (or clears, with null) the demo overlay
        /// from a verified signed server verdict — the check-in
        /// layer's enforcement seam (study §7.4). The overlay only
        /// ever ADDS demo state; clearing requires a signed
        /// OK/CLEARED/EXEMPT verdict or a fresh valid license.</summary>
        void ApplyVerdictOverlay(string? demoReasonClass);

        /// <summary>Evaluates the trial without starting it —
        /// the startup gate's read.</summary>
        TrialEvaluation EvaluateTrial();

        /// <summary>Starts demo mode (50 entries or invoices; the
        /// startup gate's Continue choice) and refreshes
        /// entitlements. Replaces the former 15-day/100 trial.</summary>
        Task<EntitlementSnapshot> StartTrialAsync(CancellationToken ct = default);

        long DemoDocumentsRemaining { get; }
    }

    /// <summary>Limited license-import credential attempts with
    /// escalating lockout (5 failures → 15 minutes, doubling),
    /// persisted as counts only in an opaque Data container so
    /// restarting does not reset it. No email or password is
    /// ever written here.</summary>
    internal static class ImportAttemptLimiter
    {
        private const int MaxAttempts = 5;
        private static string FilePath => Path.Combine(AppPaths.Data, "acta.stc");

        private static (int Failures, DateTime LockedUntilUtc) Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return (0, DateTime.MinValue);
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                var failures = doc.RootElement.TryGetProperty("f", out var f) ? f.GetInt32() : 0;
                var until = doc.RootElement.TryGetProperty("u", out var u) &&
                            DateTime.TryParse(u.GetString(),
                                System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AdjustToUniversal,
                                out var parsed)
                    ? parsed : DateTime.MinValue;
                return (failures, until);
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                return (0, DateTime.MinValue);
            }
        }

        private static void Save(int failures, DateTime lockedUntilUtc)
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new
            {
                f = failures,
                u = lockedUntilUtc.ToString("O",
                    System.Globalization.CultureInfo.InvariantCulture)
            }));
        }

        public static bool IsLocked(DateTime nowUtc)
            => nowUtc < Load().LockedUntilUtc;

        public static void RecordFailure(DateTime nowUtc)
        {
            var (failures, _) = Load();
            failures++;
            var until = failures >= MaxAttempts
                ? nowUtc.AddMinutes(15 * Math.Pow(2, failures / MaxAttempts - 1))
                : DateTime.MinValue;
            Save(failures, until);
        }

        public static void RecordSuccess() => Save(0, DateTime.MinValue);
    }

    public sealed class EntitlementService : IEntitlementService
    {
        private readonly IReadOnlyList<IEntitlementProvider> _providers;
        private readonly LicenseFileProvider _fileProvider;
        private readonly ILogServ _log;
        private readonly TrialStore? _trialStore;
        private EntitlementSnapshot _current = EntitlementSnapshot.NotFound();

        // Layer-2 verdict overlay (telemetry study §7): set only by
        // the check-in client after signature verification + seq
        // anti-replay. A confirmed mismatch forces demo mode even
        // under an otherwise-valid local license; a CLEARED verdict
        // (or EXEMPT) removes the overlay.
        private string? _verdictDemoReason;

        // Local company-count limit overlay (startup gate): the
        // signed MaxCompanies is exceeded by companies already on
        // this machine, so the shell opens read-only until the
        // license is upgraded or companies are removed.
        private bool _companyLimitExceeded;

        public EntitlementService(
            IReadOnlyList<IEntitlementProvider> providers,
            LicenseFileProvider fileProvider,
            ILogServ log,
            TrialStore? trialStore = null)
        {
            _providers = providers;
            _fileProvider = fileProvider;
            _log = log;
            _trialStore = trialStore;
        }

        public TrialEvaluation EvaluateTrial()
            => _trialStore?.Evaluate(createIfMissing: false,
                   journalVouchersUsed: TrialDbStore.CountJournalVouchers())
               ?? new TrialEvaluation(TrialState.NotStarted, null, AppClock.UtcNow, null);

        public async Task<EntitlementSnapshot> StartTrialAsync(CancellationToken ct = default)
        {
            if (_trialStore is null)
                return await RefreshAsync(ct).ConfigureAwait(false);
            var evaluation = _trialStore.Evaluate(createIfMissing: true,
                journalVouchersUsed: TrialDbStore.CountJournalVouchers());
            if (evaluation.State == TrialState.Active)
            {
                Audit(SecurityAuditLog.TrialStarted,
                    $"demo={evaluation.Payload?.TrialId ?? "-"};documents={evaluation.DocumentsUsed}/{TrialStore.DemoDocumentLimit}");
                var envelope = _trialStore.CurrentEnvelopeJson();
                if (!string.IsNullOrWhiteSpace(envelope))
                    await TrialDbStore.WriteAsync(envelope, ct).ConfigureAwait(false);
            }
            return await RefreshAsync(ct).ConfigureAwait(false);
        }

        public long DemoDocumentsRemaining => EvaluateTrial().DocumentsRemaining;

        public EntitlementSnapshot Current => _current;

        public event EventHandler? EntitlementsChanged;

        public Task<EntitlementSnapshot> InitializeAsync(CancellationToken ct = default) => RefreshAsync(ct);

        public async Task<EntitlementSnapshot> RefreshAsync(CancellationToken ct = default)
        {
            // Clock guard on EVERY refresh (startup, trial, online,
            // license): effective time never moves backwards, and
            // rollback/forward-jump/tamper evidence is logged.
            var clock = new LastSeenStore();
            var observation = clock.Observe();
            if (observation.Suspicious || clock.TamperSuspected)
                _log.LogWarning("Entitlements",
                    $"Clock tampering suspected: wall={observation.WallUtc:O} effective={observation.EffectiveUtc:O} " +
                    $"rollback={observation.RollbackSuspected} forwardJump={observation.ForwardJumpSuspected} " +
                    $"storeTamper={clock.TamperSuspected}. Effective time is floored at the high-water mark.");
            EntitlementSnapshot? snapshot = null;
            EntitlementSnapshot? bestFailure = null;
            foreach (var provider in _providers)
            {
                EntitlementSnapshot? candidate;
                try
                {
                    candidate = await provider.TryLoadAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, $"Entitlements.Provider.{provider.Name}");
                    candidate = null;
                }

                if (candidate is null)
                {
                    _log.LogInfo("Entitlements", $"Provider {provider.Name}: not applicable — falling through.");
                    Audit(SecurityAuditLog.LicenseProviderFallthrough, $"provider={provider.Name}");
                    continue;
                }

                // First usable grant wins. A non-granting snapshot
                // (expired/tampered/mismatched file) is remembered
                // as the failure reason but never blocks a later
                // usable trial/online/dev grant.
                if (candidate.IsUsable)
                {
                    snapshot = candidate;
                    break;
                }

                if (bestFailure is null ||
                    EntitlementSnapshot.FailureRank(candidate.Status) > EntitlementSnapshot.FailureRank(bestFailure.Status))
                    bestFailure = candidate;
                _log.LogInfo("Entitlements",
                    $"Provider {provider.Name}: not granting ({candidate.Status}) — checking remaining providers.");
            }

            snapshot ??= bestFailure ?? EntitlementSnapshot.NotFound();

            var changed = !SnapshotEquals(_current, snapshot) || _verdictDemoReason is not null;
            _current = snapshot;

            _log.LogInfo("Entitlements",
                $"Snapshot: status={snapshot.Status} source={snapshot.Source} edition={snapshot.Edition} modules=[{string.Join(",", snapshot.Modules.OrderBy(m => m, StringComparer.Ordinal))}] failure={snapshot.FailureCode ?? "-"}");
            Audit(
                snapshot.IsUsable ? SecurityAuditLog.LicenseValidated : SecurityAuditLog.LicenseBlocked,
                $"status={snapshot.Status};source={snapshot.Source};license={snapshot.LicenseId ?? "-"};code={snapshot.FailureCode ?? "-"}");

            if (changed)
                EntitlementsChanged?.Invoke(this, EventArgs.Empty);

            return snapshot;
        }

        public bool IsEntitled(string moduleKey)
        {
            if (string.IsNullOrWhiteSpace(moduleKey))
                return false;
            if (!ModuleMap.IsGatedModule(moduleKey))
                return true; // CORE / platform surface — §2.2
            return _current.IsUsable && _current.Modules.Contains(moduleKey);
        }

        public bool CanWrite => _current.CanWrite && _verdictDemoReason is null && !_companyLimitExceeded;

        public bool IsDemoMode => !CanWrite;

        public string? DemoReasonClass
        {
            get
            {
                if (!IsDemoMode)
                    return null;
                if (_verdictDemoReason is not null)
                    return _verdictDemoReason;
                if (_companyLimitExceeded)
                    return "license-limit";
                return _current.Status switch
                {
                    EntitlementStatus.LimitExceeded => "license-limit",
                    EntitlementStatus.BindingMismatch => "local-binding",
                    EntitlementStatus.SignatureInvalid => "local-binding",
                    EntitlementStatus.DongleMissing => "local-binding",
                    EntitlementStatus.Expired => "term",
                    EntitlementStatus.NotFound => "license-unknown",
                    _ => "term"
                };
            }
        }

        public void EnsureModule(string moduleKey)
        {
            if (IsEntitled(moduleKey))
                return;

            var code = _current.FailureCode ?? ErrorCodes.ModuleNotLicensed;
            if (_current.IsUsable)
                code = ErrorCodes.ModuleNotLicensed;

            Audit(SecurityAuditLog.LicenseBlocked, $"module={moduleKey};code={code}");
            throw new AppError(code, ResolveEnglishMessage(code, moduleKey), moduleKey);
        }

        public void EnsureCanWrite()
        {
            if (CanWrite)
            {
                // Demo ends at 50 entries or invoices:
                // re-evaluate against the posted-journal count so
                // the voucher that crosses the limit is refused in
                // session, not only at the next startup gate.
                if (_current is { IsTrial: true, Source: EntitlementSource.Trial }
                    && _trialStore is not null
                    && EvaluateTrial().State == TrialState.Expired)
                {
                    Audit(SecurityAuditLog.LicenseBlocked,
                        $"write;code={ErrorCodes.TrialExpired};reason=trial-voucher-limit");
                    throw new AppError(ErrorCodes.TrialExpired,
                        ResolveEnglishMessage(ErrorCodes.TrialExpired, null));
                }
                return;
            }

            var code = _verdictDemoReason is not null || _companyLimitExceeded
                ? ErrorCodes.LicenseReadOnly
                : _current.FailureCode ?? ErrorCodes.LicenseReadOnly;
            if (_current.IsUsable && _current.IsViewer)
                code = ErrorCodes.LicenseReadOnly;

            Audit(SecurityAuditLog.LicenseBlocked, $"write;code={code};reason={DemoReasonClass ?? "-"}");
            throw new AppError(code, ResolveEnglishMessage(code, null));
        }

        public void EnsureModuleWrite(string moduleKey)
        {
            EnsureCanWrite();
            EnsureModule(moduleKey);
        }

        public void EnsureCanExportExistingData()
        {
            // Deliberately unconditional: the customer's existing
            // records can always be viewed, printed, exported, and
            // backed up, whatever the license state. This grants no
            // create/edit/post/restore path — those stay behind
            // EnsureCanWrite.
        }

        public bool CanAddUserSeat(int activeUserCount)
            => _current.IsUsable && (_current.MaxUsers is not { } max || activeUserCount < max);

        public bool CanAddCompany(int existingCompanyCount)
            => _current.IsUsable && (_current.MaxCompanies is not { } max || existingCompanyCount < max);

        public bool CanAddDevice(int knownDeviceCount)
            => _current.IsUsable && (_current.MaxDevices is not { } max || knownDeviceCount < max);

        public void EnsureCanAddUserSeat(int activeUserCount)
            => EnsureLimit(CanAddUserSeat(activeUserCount), "user seat", _current.MaxUsers);

        public void EnsureCanAddCompany(int existingCompanyCount)
            => EnsureLimit(CanAddCompany(existingCompanyCount), "company", _current.MaxCompanies);

        public void EnsureCanAddDevice(int knownDeviceCount)
            => EnsureLimit(CanAddDevice(knownDeviceCount), "device", _current.MaxDevices);

        private void EnsureLimit(bool allowed, string what, int? max)
        {
            if (allowed)
                return;
            var code = _current.IsUsable ? ErrorCodes.LicenseReadOnly : _current.FailureCode ?? ErrorCodes.LicenseReadOnly;
            Audit(SecurityAuditLog.LicenseBlocked, $"limit;what={what};max={max?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"};code={code}");
            throw new AppError(code,
                max is { } limit
                    ? $"The license allows at most {limit} {what}(s); adding another requires a license upgrade. Existing data remains available read-only."
                    : ResolveEnglishMessage(code, null));
        }

        public void ApplyCompanyLimitExceeded(bool exceeded)
        {
            if (_companyLimitExceeded == exceeded)
                return;
            _companyLimitExceeded = exceeded;
            Audit(
                exceeded ? SecurityAuditLog.DemoModeEntered : SecurityAuditLog.DemoModeCleared,
                $"reason=license-limit;maxCompanies={_current.MaxCompanies?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}");
            EntitlementsChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<EntitlementSnapshot> ImportLicenseFileAsync(string sourcePath, CancellationToken ct = default)
            => ImportLicenseFileAsync(sourcePath, null, null, ct);

        public async Task<EntitlementSnapshot> ImportLicenseFileAsync(
            string sourcePath, string? email, string? password,
            CancellationToken ct = default)
        {
            string json;
            try
            {
                json = await File.ReadAllTextAsync(sourcePath, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Entitlements.ImportLicenseFile.Read");
                throw new AppError(ErrorCodes.LicenseCheckFailed, "The license could not be verified.", ex);
            }

            var probe = _fileProvider.Evaluate(json);
            if (probe is null || probe.Status == EntitlementStatus.SignatureInvalid)
            {
                throw new AppError(
                    ErrorCodes.LicenseSignatureInvalid,
                    "The license file signature is invalid.");
            }

            // Per-user email + password gate (owner 2026-12-31):
            // checked on the verified, decrypted payload BEFORE
            // the file may replace the current license. Missing
            // or wrong credentials refuse fail-closed; repeated
            // failures lock import for a growing interval, the
            // same limit the StAct tool applies.
            string? payloadJson;
            using (var vendor = RSA.Create())
            {
                vendor.ImportFromPem(VendorKey.ResolvePublicKeyPem());
                payloadJson = ActivationCore.TryOpenEncrypted(json, vendor, out _);
            }
            if (payloadJson is null)
            {
                throw new AppError(
                    ErrorCodes.LicenseSignatureInvalid,
                    "The license file signature is invalid.");
            }
            if (ActivationCore.PayloadCredentials(payloadJson, out _, out _))
            {
                if (ImportAttemptLimiter.IsLocked(AppClock.UtcNow))
                    throw new AppError(
                        ErrorCodes.LicenseCredentialsInvalid,
                        "Too many wrong email/password attempts. Wait, then try again.");
                if (!ActivationCore.CredentialsMatch(payloadJson, email, password))
                {
                    ImportAttemptLimiter.RecordFailure(AppClock.UtcNow);
                    Audit(SecurityAuditLog.LicenseBlocked,
                        $"import;code={ErrorCodes.LicenseCredentialsInvalid}");
                    throw new AppError(
                        ErrorCodes.LicenseCredentialsInvalid,
                        "The email or password does not match this license file.");
                }
                ImportAttemptLimiter.RecordSuccess();
            }

            var target = LicenseFileProvider.PrimaryPath;
            try
            {
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                await File.WriteAllTextAsync(target, json, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Entitlements.ImportLicenseFile.Write");
                throw new AppError(ErrorCodes.LicenseCheckFailed, "The license could not be verified.", ex);
            }

            Audit(SecurityAuditLog.LicenseImported, $"license={probe.LicenseId ?? "-"};status={probe.Status}");
            return await RefreshAsync(ct).ConfigureAwait(false);
        }

        /// <summary>Layer-2 seam (telemetry study §7.2/§7.6): the
        /// check-in client calls this with the reason class of a
        /// verified MISMATCH-CONFIRMED verdict, or null for OK /
        /// CLEARED / EXEMPT. The overlay lives only in memory and in
        /// the signed verdict cache the client re-applies at login —
        /// it is never an editable flag.</summary>
        public void ApplyVerdictOverlay(string? demoReasonClass)
        {
            if (string.Equals(_verdictDemoReason, demoReasonClass, StringComparison.Ordinal))
                return;
            _verdictDemoReason = demoReasonClass;
            Audit(
                demoReasonClass is null ? SecurityAuditLog.DemoModeCleared : SecurityAuditLog.DemoModeEntered,
                $"reason={demoReasonClass ?? "-"}");
            EntitlementsChanged?.Invoke(this, EventArgs.Empty);
        }

        private static bool SnapshotEquals(EntitlementSnapshot a, EntitlementSnapshot b)
            => a.Status == b.Status
               && a.Source == b.Source
               && string.Equals(a.LicenseId, b.LicenseId, StringComparison.Ordinal)
               && string.Equals(a.BindingMode, b.BindingMode, StringComparison.OrdinalIgnoreCase)
               && string.Equals(a.DongleSerial, b.DongleSerial, StringComparison.OrdinalIgnoreCase)
               && a.Modules.SetEquals(b.Modules);

        private static string ResolveEnglishMessage(string code, string? moduleKey) => code switch
        {
            ErrorCodes.ModuleNotLicensed => $"Module '{moduleKey}' is not included in this license.",
            ErrorCodes.LicenseExpired => "The license has expired and the grace period has ended.",
            ErrorCodes.LicenseNotFound => "No license was found for this installation.",
            ErrorCodes.DongleNotFound => "The license is bound to a dongle that was not detected.",
            ErrorCodes.LicenseBindingMismatch => "The license does not match this device.",
            ErrorCodes.LicenseSignatureInvalid => "The license file signature is invalid.",
            ErrorCodes.TrialExpired => "Demo limit reached: 50 issued vouchers (posted journal vouchers or invoices). Activate the program to continue.",
            ErrorCodes.TrialTampered => "The trial record could not be verified.",
            ErrorCodes.LicenseCredentialsInvalid => "The email or password does not match this license file.",
            _ => "This operation is not allowed while the program is in view-only mode."
        };

        private static void Audit(string eventType, string details)
        {
            try
            {
                SecurityAuditLog.Write(
                    AppState.CurrentCompanyCode,
                    AppState.CurrentUser?.Id,
                    AppState.CurrentUser?.Username ?? "system",
                    eventType,
                    details);
            }
            catch (Exception ex)
            {
                // Audit is best-effort by design (SecurityAuditLog's
                // own contract); a failure here must never change a
                // licensing outcome — but it is reported, not silent.
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Entitlements.Audit");
            }
        }

        /// <summary>The default chain in its fixed canonical order
        /// Dongle → LicenseFile → Online → Trial → DevMode.
        /// Configuration cannot reorder or remove providers: a
        /// user-editable provider list that could drop the license
        /// file check or promote the trial/dev grant would weaken
        /// licensing, so a differing config list is logged and
        /// ignored.</summary>
        public static EntitlementService CreateDefault(ILogServ log, IDevInfoSv deviceInfo)
        {
            var fingerprint = new FingerprintSvc();
            var probe = new DongleProbe();
            var keyStore = new InstallationKeyStore();
            var trialStore = new TrialStore(keyStore, fingerprint);
            var fileProvider = new LicenseFileProvider(fingerprint, probe, new LastSeenStore(), log);

            var byName = new Dictionary<string, IEntitlementProvider>(StringComparer.OrdinalIgnoreCase)
            {
                ["Dongle"] = new DongleProvider(probe, log),
                ["LicenseFile"] = fileProvider,
                ["Online"] = new OnlineProvider(deviceInfo, fingerprint, probe, log),
                // Demo 50, display only (Man 2026-12-30): a
                // real license always outranks the trial; DevMode
                // stays last behind its fence.
                ["Trial"] = new TrialProvider(trialStore, log),
                ["DevMode"] = new DevModeProvider(log)
            };

            var canonicalNames = new[] { "Dongle", "LicenseFile", "Online", "Trial", "DevMode" };
            var configured = AppCfgSvc.Current.Licensing?.Providers;
            if (configured is { Count: > 0 } &&
                !configured.Select(n => n.Trim()).SequenceEqual(canonicalNames, StringComparer.OrdinalIgnoreCase))
            {
                log.LogWarning("Entitlements",
                    "Licensing.Providers in configuration differs from the canonical provider order and is ignored; provider order is not user-editable.");
            }

            var ordered = canonicalNames.Select(name => byName[name]).ToList();
            return new EntitlementService(ordered, fileProvider, log, trialStore);
        }
    }

    // ========== NavGate.cs ==========
    /// <summary>
    /// The navigation guard's shared decision (licensing design
    /// §4.4): for a ribbon/router action key, decide whether the user
    /// must be told that the target module is not in the license.
    /// The window still opens — view-only — so the guard NEVER
    /// blocks navigation; it surfaces LIC-8002 once per module per
    /// session and writes the audit/log record. Callers (MWin's click
    /// funnel, RibbonNav) present the notice.
    /// </summary>
    public static class NavGate
    {
        private static readonly HashSet<string> Surfaced = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object SurfacedLock = new();

        /// <summary>Returns the license module to announce for this
        /// key, or null when no announcement is due (core/platform
        /// key, module entitled, or already announced this session).</summary>
        public static string? ModuleRequiringNotice(string? actionKey)
        {
            var module = ModuleMap.ResolveModuleForKey(actionKey);
            if (!ModuleMap.IsGatedModule(module))
                return null;

            var entitlements = AppHost.Entitlements;
            if (entitlements is null || entitlements.IsEntitled(module))
                return null;

            lock (SurfacedLock)
            {
                if (!Surfaced.Add(module))
                    return null;
            }

            AppHost.Logging.LogWarning("Entitlements",
                $"[{ErrorCodes.ModuleNotLicensed}] Navigation to module '{module}' (key '{actionKey}') — not in the current license; the window opens view-only.");
            try
            {
                SecurityAuditLog.Write(
                    AppState.CurrentCompanyCode,
                    AppState.CurrentUser?.Id,
                    AppState.CurrentUser?.Username ?? "system",
                    SecurityAuditLog.LicenseBlocked,
                    $"nav;module={module};key={actionKey};code={ErrorCodes.ModuleNotLicensed}");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "NavGate.Audit");
            }

            return module;
        }

        /// <summary>The localized notice text for an announced
        /// module, resolved from the error catalog (LIC-8002) so it
        /// follows the shell language like every other coded message.</summary>
        public static string NoticeText(string moduleKey)
        {
            var info = AppHost.Errors.Resolve(ErrorCodes.ModuleNotLicensed, moduleKey);
            return string.IsNullOrWhiteSpace(info.Hint)
                ? info.Message
                : $"{info.Message}\n\n{info.Hint}";
        }
    }
}
