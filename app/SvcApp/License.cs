// Licence, activation and EULA gate.
// Merged 2026-12-25 (architecture/file-budget stage): License.cs, Activation.cs, EulaGate.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using System;
using ShouTech.Domain;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.App.Navigation;
using System.Security.Cryptography;

// ========== License.cs ==========
namespace ShouTech.App.Services
{
// ========================================================================
// FILE: Services/License.cs
// PROJECT: SHOUTECH ERP — License gate & module keys
// Merged: ILicServ + LicServ
// ========================================================================

#nullable enable


    // ========== ILicServ.cs ==========
public enum LicEd : byte
    {
        Demo = 0,
        Viewer = 1,
        Core = 10,
        Professional = 15,
        Enterprise = 20
    }

    public enum LicStat : byte
    {
        Valid = 0,
        GracePeriod = 1,
        Expired = 2,
        Revoked = 3,
        HardwareMismatch = 4,
        InvalidSignature = 5,
        DeviceLimitExceeded = 6,
        NotFound = 7
    }

    public static class ModKey
    {
        public const string Acc = "ACC";
        public const string Inv = "INV";
        public const string Sales = "SALES";
        public const string Purch = "PURCH";
        public const string Hr = "HR";
        public const string Mfg = "MFG";
        public const string Pos = "POS";
        public const string Crm = "CRM";
        public const string Ai = "AI";
        public const string AdvRpt = "ADV_RPT";
        public const string MultiCur = "MULTI_CUR";
        public const string WhiteLabel = "WL";
    }

    public sealed class LicResult
    {
        public LicStat Status { get; init; }
        public LicEd Edition { get; init; }
        public DateTime? ExpiresAt { get; init; }
        public DateTime? GraceEndsAt { get; init; }
        public int? MaxDevices { get; init; }
        public int? MaxUsers { get; init; }
        public int? MaxCompanies { get; init; }
        public int? ActiveDevices { get; init; }
        public string? Message { get; init; }
        public IReadOnlySet<string> Modules { get; init; } = new HashSet<string>();

        public bool IsUsable => Status is LicStat.Valid or LicStat.GracePeriod;
        public bool IsViewer => Edition == LicEd.Viewer;
        public bool IsDemo => Edition == LicEd.Demo;
        public bool CanWrite => IsUsable && Edition != LicEd.Viewer;
    }

    public interface ILicServ
    {
        Task<LicResult> ValidateAsync(CancellationToken ct = default);
        Task<LicResult> RefreshAsync(CancellationToken ct = default);

        LicEd CurrentEdition { get; }
        bool CanWrite { get; }
        bool IsModuleEnabled(string moduleKey);

        Task EnsureUsableAsync(CancellationToken ct = default);
        Task EnsureCanWriteAsync(CancellationToken ct = default);
        /// <summary>Export/backup-create of existing data: allowed
        /// in every license state, including expired. Callers that
        /// create a backup/export must use this, not
        /// EnsureCanWriteAsync; restore stays write-gated.</summary>
        Task EnsureCanExportExistingDataAsync(CancellationToken ct = default);
        Task EnsureModuleAsync(string moduleKey, CancellationToken ct = default);
    }

    // ========== LicServ.cs ==========
/// <summary>
    /// Enterprise license gate.
    /// Controls Viewer mode + dynamic modules visibility/access.
    /// Native dongle/signature validation will be plugged later via P/Invoke.
    /// </summary>
    /// <summary>
    /// Service-layer license gate backed by the real entitlement
    /// chain (AppHost.Entitlements): signed, encrypted,
    /// device-bound license files and the signed trial record.
    /// No native stub grants anything here.
    /// </summary>
    public sealed class LicServ : ILicServ
    {
        private LicResult _last = new()
        {
            Status = LicStat.NotFound,
            Edition = LicEd.Demo,
            Message = "No license loaded"
        };

        public LicEd CurrentEdition => _last.Edition;
        public bool CanWrite => _last.CanWrite;

        public async Task<LicResult> ValidateAsync(CancellationToken ct = default)
        {
            var entitlements = AppHost.Entitlements;
            if (entitlements is null)
                return _last;
            var snapshot = await entitlements.RefreshAsync(ct).ConfigureAwait(false);
            _last = Map(snapshot);
            return _last;
        }

        public Task<LicResult> RefreshAsync(CancellationToken ct = default) => ValidateAsync(ct);

        public bool IsModuleEnabled(string moduleKey)
            => AppHost.Entitlements?.IsEntitled(moduleKey) ?? false;

        public async Task EnsureUsableAsync(CancellationToken ct = default)
        {
            var r = await ValidateAsync(ct).ConfigureAwait(false);
            if (!r.IsUsable)
                throw new AppError(
                    AppHost.Entitlements?.Current.FailureCode ?? ErrorCodes.LicenseNotFound,
                    r.Message ?? "License is not valid.");
        }

        public async Task EnsureCanWriteAsync(CancellationToken ct = default)
        {
            await ValidateAsync(ct).ConfigureAwait(false);
            AppHost.Entitlements?.EnsureCanWrite();
        }

        public async Task EnsureCanExportExistingDataAsync(CancellationToken ct = default)
        {
            await ValidateAsync(ct).ConfigureAwait(false);
            AppHost.Entitlements?.EnsureCanExportExistingData();
        }

        public async Task EnsureModuleAsync(string moduleKey, CancellationToken ct = default)
        {
            await ValidateAsync(ct).ConfigureAwait(false);
            AppHost.Entitlements?.EnsureModuleWrite(moduleKey);
        }

        private static LicResult Map(EntitlementSnapshot snapshot)
        {
            var status = snapshot.Status switch
            {
                EntitlementStatus.Valid => LicStat.Valid,
                EntitlementStatus.GracePeriod => LicStat.GracePeriod,
                EntitlementStatus.Expired => LicStat.Expired,
                EntitlementStatus.BindingMismatch => LicStat.HardwareMismatch,
                EntitlementStatus.SignatureInvalid => LicStat.InvalidSignature,
                EntitlementStatus.Revoked => LicStat.Revoked,
                EntitlementStatus.DongleMissing => LicStat.HardwareMismatch,
                EntitlementStatus.LimitExceeded => LicStat.DeviceLimitExceeded,
                _ => LicStat.NotFound
            };
            var edition = snapshot.IsViewer
                ? LicEd.Viewer
                : snapshot.IsTrial
                    ? LicEd.Demo
                    : snapshot.Edition.Contains("Enterprise", StringComparison.OrdinalIgnoreCase) || snapshot.IsDeveloper
                        ? LicEd.Enterprise
                        : snapshot.Edition.Contains("Professional", StringComparison.OrdinalIgnoreCase)
                            ? LicEd.Professional
                            : LicEd.Core;
            return new LicResult
            {
                Status = status,
                Edition = edition,
                ExpiresAt = snapshot.ExpiresAt,
                GraceEndsAt = snapshot.GraceEndsAt,
                MaxDevices = snapshot.MaxDevices,
                MaxUsers = snapshot.MaxUsers,
                MaxCompanies = snapshot.MaxCompanies,
                Message = snapshot.FailureCode,
                Modules = snapshot.Modules
            };
        }
    }
}

// ========== Activation.cs ==========
namespace ShouTech.App.Services
{
// ========================================================================
// FILE: Services/Activation.cs
// PROJECT: SHOUTECH ERP — activation-file flow, app side
//          (owner directive 2026-12-02)
//
// Builds the activation request from the live installation
// (fingerprint hashes, company, requested scope, app version,
// trial id) and, when a server is configured, sends the same
// request through the existing activation seam: the server's
// signed entitlements envelope returns and is installed through
// the same verified import path as a file. No business data is
// ever part of a request (ActivationCore's allowlist payload).
// ========================================================================

#nullable enable


    public sealed class ActivationSvc
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        private readonly InstallationKeyStore _keyStore;
        private readonly FingerprintSvc _fingerprint;
        private readonly ILogServ _log;
        private readonly Func<string?> _baseUrl;
        private readonly HttpClient _http;

        public ActivationSvc(
            InstallationKeyStore keyStore,
            FingerprintSvc fingerprint,
            ILogServ log,
            Func<string?>? baseUrl = null,
            HttpClient? http = null)
        {
            _keyStore = keyStore;
            _fingerprint = fingerprint;
            _log = log;
            _baseUrl = baseUrl ?? (() => AppCfgSvc.Current.Licensing?.Activation?.ActivationServer);
            _http = http ?? Http;
        }

        /// <summary>True only for an allowed HTTPS activation
        /// endpoint; a plaintext/invalid configured URL counts as
        /// not configured and is never called.</summary>
        public bool ServerConfigured => SecureEndpoint.IsAllowedBaseUrl(_baseUrl());

        /// <summary>Builds the signed request envelope from the
        /// live installation. Requested scope defaults to the full
        /// module set (the trial's scope); the vendor's issued
        /// file decides the granted scope.</summary>
        public Task<string> BuildRequestAsync(CancellationToken ct = default)
            => BuildRequestAsync(null, ct);

        public async Task<string> BuildRequestAsync(
            IEnumerable<string>? requestedAddOnModules,
            CancellationToken ct = default)
        {
            var companyCode = AppState.CurrentCompanyCode ?? string.Empty;
            var companyName = string.Empty;
            try
            {
                var companies = await CoLocalStore.LoadAllAsync().ConfigureAwait(false);
                var current = companies.FirstOrDefault(c =>
                    string.Equals(c.Code, companyCode, StringComparison.OrdinalIgnoreCase));
                companyName = current?.NameEn ?? current?.Name ?? string.Empty;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ActivationRequestInvalid, ex, "Activation.BuildRequest.Company");
            }

            var snapshot = AppHost.Entitlements?.Current;
            IEnumerable<string> moduleScope = requestedAddOnModules is null
                ? DevModeProvider.AllModules
                : ModuleMap.ResolveRequestedModules(requestedAddOnModules);
            var requestedModules = ModuleMap.MergeExistingModules(
                moduleScope,
                snapshot?.Modules,
                preserveExisting: snapshot is { IsTrial: false });

            var payload = new ActivationRequestPayload
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Fingerprint = new Dictionary<string, string>(_fingerprint.Collect().Components),
                CompanyCode = companyCode,
                CompanyName = companyName,
                RequestedModules = requestedModules.ToList(),
                RequestedMaxUsers = snapshot?.MaxUsers,
                RequestedMaxCompanies = snapshot?.MaxCompanies,
                RequestedMaxDevices = snapshot?.MaxDevices,
                AppVersion = AppHost.DeviceInfo?.Current.AppVersion ?? string.Empty,
                TrialId = snapshot is { IsTrial: true } ? snapshot.LicenseId : null,
                RequestedAtUtc = AppClock.UtcNow
            };

            return ActivationCore.CreateRequest(payload, _keyStore.Key);
        }

        /// <summary>Sends the request to the configured server and
        /// installs the signed activation envelope it returns —
        /// through the same verified import as a file, so a bad
        /// response installs nothing. Returns the refreshed
        /// snapshot, or null when no server is configured / the
        /// server returned no signed activation.</summary>
        public Task<EntitlementSnapshot?> SendRequestOnlineAsync(
            IEntitlementService entitlements, CancellationToken ct = default)
            => SendRequestOnlineAsync(entitlements, null, ct);

        public async Task<EntitlementSnapshot?> SendRequestOnlineAsync(
            IEntitlementService entitlements,
            IEnumerable<string>? requestedAddOnModules,
            CancellationToken ct = default)
        {
            var baseUrl = _baseUrl();
            if (string.IsNullOrWhiteSpace(baseUrl))
                return null;
            if (!SecureEndpoint.TryCreate(baseUrl, "/license/activate-request", out var url))
            {
                _log.LogWarning("Activation",
                    "Activation server is not an allowed HTTPS endpoint — refusing to send the activation request.");
                return null;
            }

            var requestJson = await BuildRequestAsync(requestedAddOnModules, ct).ConfigureAwait(false);

            string body;
            try
            {
                using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync(url, content, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    _log.LogInfo("Activation",
                        $"Activation request returned {(int)response.StatusCode} — no activation installed.");
                    return null;
                }
                body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _log.LogInfo("Activation", $"Activation server unavailable ({ex.GetType().Name}).");
                return null;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Activation.SendRequest");
                return null;
            }

            string? envelopeJson = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("entitlements", out var claim) &&
                    claim.ValueKind == JsonValueKind.Object)
                {
                    envelopeJson = claim.GetRawText();
                }
            }
            catch (JsonException ex)
            {
                AppHost.Errors.Report(ErrorCodes.ActivationRequestInvalid, ex, "Activation.SendRequest.Parse");
                return null;
            }

            if (string.IsNullOrWhiteSpace(envelopeJson))
            {
                _log.LogInfo("Activation", "Activation response carried no signed entitlements — not installing.");
                return null;
            }

            // Install through the verified import path: signature
            // and fingerprint are checked before anything applies.
            var tempPath = Path.Combine(Path.GetTempPath(), $"shoutech-activation-{Guid.NewGuid():N}.dat");
            try
            {
                await File.WriteAllTextAsync(tempPath, envelopeJson, ct).ConfigureAwait(false);
                return await entitlements.ImportLicenseFileAsync(tempPath, ct).ConfigureAwait(false);
            }
            finally
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Activation.SendRequest.Cleanup"); }
            }
        }
    }
}

// ========== EulaGate.cs ==========
namespace ShouTech.App.Services
{
/// <summary>
/// Scroll-to-bottom acceptance gate for the shipped license
/// agreement (owner directive 2026-12-10). Pure logic shared by the
/// in-program EULA viewer and its tests; the installer implements
/// the same rule against the license memo's scroll position.
/// The canonical text is the shipped EULA.txt beside the program —
/// the same file the installer license page shows.
/// </summary>
public static class EulaGate
{
    /// <summary>Separator line between the English and Arabic halves
    /// of the shipped bilingual text.</summary>
    public const string LanguageSeparator =
        "----------------------------------------------------------------";

    /// <summary>
    /// True when the reader has reached the bottom: the visible
    /// viewport ends at (or within <paramref name="tolerance"/> of)
    /// the end of the content, or the whole content fits inside the
    /// viewport so there is nothing to scroll. Non-finite or empty
    /// measurements never count as reached, so a not-yet-laid-out
    /// viewer cannot enable Agree.
    /// </summary>
    public static bool IsAtBottom(
        double verticalOffset, double viewportHeight, double extentHeight,
        double tolerance = 0.5)
    {
        if (!double.IsFinite(verticalOffset) ||
            !double.IsFinite(viewportHeight) ||
            !double.IsFinite(extentHeight) ||
            viewportHeight <= 0 || extentHeight <= 0)
            return false;
        if (extentHeight <= viewportHeight + tolerance)
            return true;
        return verticalOffset + viewportHeight >= extentHeight - tolerance;
    }

    /// <summary>Path of the shipped EULA.txt, or null when absent.</summary>
    public static string? ResolveEulaPath(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            return null;
        var path = Path.Combine(baseDirectory, "EULA.txt");
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Orders the bilingual text for the reader: Arabic half first
    /// for an Arabic UI, English half first otherwise. The full text
    /// is always shown; only the order changes. Text without the
    /// separator is returned unchanged.
    /// </summary>
    public static string OrderForLanguage(string text, bool arabicFirst)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? string.Empty;
        var index = text.IndexOf(LanguageSeparator, StringComparison.Ordinal);
        if (index < 0)
            return text;
        var first = text[..index].TrimEnd();
        var second = text[(index + LanguageSeparator.Length)..].TrimStart('\r', '\n');
        if (!arabicFirst || second.Length == 0)
            return text;
        return second.TrimEnd() + Environment.NewLine + Environment.NewLine +
               LanguageSeparator + Environment.NewLine + Environment.NewLine +
               first + Environment.NewLine;
    }

    /// <summary>SHA-256 of the exact agreement text, lower-case hex.
    /// Recorded on Agree so the accepted text is identifiable even
    /// after a later version ships.</summary>
    public static string TextHash(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
}
