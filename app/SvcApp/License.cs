// ========================================================================
// FILE: Services/License.cs
// PROJECT: SHOUTECH ERP — License gate & module keys
// Merged: ILicServ + LicServ
// ========================================================================

#nullable enable
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using System;

using ShouTech.Domain;
namespace ShouTech.App.Services
{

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
