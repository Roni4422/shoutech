using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Application.Services;

/// <summary>One year of a depreciation schedule.</summary>
public sealed record DepreciationYearRow(int Year, decimal Depreciation, decimal Accumulated, decimal BookValue);

/// <summary>One asset line of a bulk depreciation run: the journal
/// posted for it, or null when nothing remained (already posted to
/// the date, disposed, or not yet depreciating).</summary>
public sealed record BulkDepreciationRow(
    Guid AssetId, string Code, string? Class, string? Location,
    decimal Accumulated, string? JournalNo);

/// <summary>Asset totals by one dimension value (class, location or
/// status) at a date: count, cost, accumulated depreciation and
/// book value. Blank dimension values group under "".</summary>
public sealed record AssetDimensionRow(
    string Dimension, string Value, int Count,
    decimal Cost, decimal Accumulated, decimal BookValue);

/// <summary>
/// Fixed Assets application service: register validation plus the
/// depreciation engine (AssetDepreciation in the domain, shared with
/// the repository that persists the calendar schedule):
/// - StraightLine: the asset rate on (cost - salvage), by month.
/// - DecliningBalance: the asset rate on the opening book value of
///   each year, by month, never depreciating below salvage.
/// A blank rate derives from useful life. Accumulated depreciation
/// is pro-rated by whole elapsed months and stops at cost.
/// </summary>
public sealed class AssetService
{
    /// <summary>RBAC code (PermCat.Assets.Update) gating depreciation
    /// posting and reversal at this service entry: the composition
    /// root passes its session predicate (AppHost.Permissions.Has)
    /// and a denied call writes nothing.</summary>
    public const string DepreciationPermission = "AST.ASSET.UPDATE";

    /// <summary>RBAC code (PermCat.Assets.Post, migration 179) gating
    /// acquisition/disposal posting and their reversals at this
    /// service entry, same predicate pattern as depreciation.</summary>
    public const string PostPermission = "AST.ASSET.POST";

    private readonly IAssetRepository _repository;
    private readonly Func<string, bool>? _hasPermission;

    /// <param name="hasPermission">Session predicate from the
    /// composition root; when supplied, depreciation posting and
    /// reversal gate here, not only in AssetWin. Null only for
    /// trusted internal/test hosts.</param>
    public AssetService(IAssetRepository repository, Func<string, bool>? hasPermission = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasPermission = hasPermission;
    }

    private void RequireDepreciationPermission() => RequirePermission(DepreciationPermission);

    private void RequirePostPermission() => RequirePermission(PostPermission);

    private void RequirePermission(string permission)
    {
        if (_hasPermission is not null && !_hasPermission(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{permission}' permission.",
                permission);
    }

    public Task<IReadOnlyList<FixedAsset>> GetAllAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetAllAsync(RequireCompany(companyId), cancellationToken);

    /// <summary>The persisted calendar depreciation schedule of every
    /// asset (all future years), for the lower pivot table:
    /// asset | cost | year-3 | year-2 | year-1 | year | accumulated.</summary>
    public Task<IReadOnlyList<FixedAssetScheduleRow>> GetSchedulesAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetSchedulesAsync(RequireCompany(companyId), cancellationToken);

    public async Task<Guid> SaveAsync(string companyId, FixedAsset asset, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        Validate(asset);
        if (string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "An asset cannot be saved as Disposed; use Dispose so the disposal journal posts.");
        asset.Code = asset.Code.Trim();
        asset.Name = asset.Name.Trim();
        // Blank side fields take the canonical accounts and are then
        // stored explicitly per asset (migration 207).
        asset.AssetAccountCode = AssetDepreciation.AssetAccount(asset);
        asset.AccumulatedAccountCode = AssetDepreciation.AccumulatedAccount(asset);
        asset.ExpenseAccountCode = AssetDepreciation.ExpenseAccount(asset);
        await _repository.SaveAsync(companyId, asset, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        return asset.Id;
    }

    /// <summary>Posts accumulated depreciation up to <paramref name="asOf"/>
    /// to the GL (AST-01): the repository subtracts what earlier AST-DEP
    /// entries already posted, so re-running for a later date posts only
    /// the increment. Returns the journal document number, or null when
    /// nothing remained to post.</summary>
    public async Task<string?> PostDepreciationAsync(string companyId, Guid assetId, DateOnly asOf, string userId, CancellationToken cancellationToken = default)
    {
        RequireDepreciationPermission();
        RequireCompany(companyId);
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset is required.", nameof(assetId));
        var assets = await _repository.GetAllAsync(companyId, cancellationToken).ConfigureAwait(false);
        var asset = assets.FirstOrDefault(a => a.Id == assetId)
            ?? throw new InvalidOperationException("Asset was not found for this company.");
        var accumulated = AccumulatedDepreciation(asset, asOf);
        return await _repository.PostDepreciationAsync(companyId, assetId, accumulated, asOf, RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Bulk depreciation run (Phenix P1 asset dimensions):
    /// posts depreciation up to <paramref name="asOf"/> for every
    /// active asset of the company, optionally narrowed to one asset
    /// class and/or location. Each asset posts through the same
    /// repository path as the single run, so re-running the bulk run
    /// for the same date posts nothing twice (only the increment
    /// since earlier AST-DEP entries is journalled) and every asset
    /// keeps its own reversible journal. Disposed assets are skipped
    /// (disposal already brought their depreciation up to date).
    /// Returns one row per considered asset, in code order.</summary>
    public async Task<IReadOnlyList<BulkDepreciationRow>> PostDepreciationBulkAsync(
        string companyId, DateOnly asOf, string userId,
        string? assetClass = null, string? location = null,
        CancellationToken cancellationToken = default)
    {
        RequireDepreciationPermission();
        RequireCompany(companyId);
        var user = RequireUser(userId);
        var assets = await _repository.GetAllAsync(companyId, cancellationToken).ConfigureAwait(false);
        var rows = new List<BulkDepreciationRow>();
        foreach (var asset in assets
                     .Where(a => !string.Equals(a.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
                     .Where(a => string.IsNullOrWhiteSpace(assetClass)
                                 || string.Equals(a.Class?.Trim(), assetClass.Trim(), StringComparison.OrdinalIgnoreCase))
                     .Where(a => string.IsNullOrWhiteSpace(location)
                                 || string.Equals(a.Location?.Trim(), location.Trim(), StringComparison.OrdinalIgnoreCase))
                     .OrderBy(a => a.Code, StringComparer.OrdinalIgnoreCase))
        {
            var accumulated = AccumulatedDepreciation(asset, asOf);
            var journal = accumulated > 0m
                ? await _repository.PostDepreciationAsync(
                    companyId, asset.Id, accumulated, asOf, user, cancellationToken).ConfigureAwait(false)
                : null;
            rows.Add(new BulkDepreciationRow(
                asset.Id, asset.Code, asset.Class, asset.Location, accumulated, journal));
        }
        return rows;
    }

    /// <summary>Dimensional asset balances at a date (Phenix P1):
    /// count/cost/accumulated/book value grouped by asset class, by
    /// location and by status, so the register can be read by any of
    /// its dimensions without a new stored balance. Disposed assets
    /// accumulate only to their disposal date.</summary>
    public async Task<IReadOnlyList<AssetDimensionRow>> GetDimensionSummaryAsync(
        string companyId, DateOnly asOf, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var assets = await _repository.GetAllAsync(companyId, cancellationToken).ConfigureAwait(false);
        var rows = new List<AssetDimensionRow>();
        void Add(string dimension, Func<FixedAsset, string?> key)
        {
            foreach (var group in assets
                         .GroupBy(a => key(a)?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var cost = group.Sum(a => a.Cost);
                var accumulated = group.Sum(a => AccumulatedDepreciation(
                    a, a.DisposalDate is { } disposed && disposed < asOf ? disposed : asOf));
                rows.Add(new AssetDimensionRow(
                    dimension, group.Key, group.Count(), cost, accumulated, cost - accumulated));
            }
        }
        Add("Class", a => a.Class);
        Add("Location", a => a.Location);
        Add("Status", a => a.Status);
        Add("Branch", a => a.BranchCode);
        Add("CostCenter", a => a.CostCenterCode);
        Add("Custodian", a => a.Custodian);
        return rows;
    }

    /// <summary>Asset class cards (migration 224).</summary>
    public Task<IReadOnlyList<AssetClass>> GetAssetClassesAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetAssetClassesAsync(RequireCompany(companyId), cancellationToken);

    public Task SaveAssetClassAsync(string companyId, AssetClass assetClass, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission(DepreciationPermission);
        return _repository.SaveAssetClassAsync(
            RequireCompany(companyId), assetClass, RequireUser(userId), cancellationToken);
    }

    /// <summary>Transfers an asset (location/branch/cost centre/
    /// custodian) with a logged from-&gt;to row (migration 224).</summary>
    public Task<AssetTransfer> TransferAsync(string companyId, Guid assetId, string? toLocation,
        string? toBranchCode, string? toCostCenterCode, string? toCustodian,
        DateOnly transferDate, string? notes, string userId,
        CancellationToken cancellationToken = default)
    {
        RequirePermission(DepreciationPermission);
        return _repository.TransferAsync(RequireCompany(companyId), assetId, toLocation,
            toBranchCode, toCostCenterCode, toCustodian, transferDate, notes,
            RequireUser(userId), cancellationToken);
    }

    public Task<IReadOnlyList<AssetTransfer>> GetTransfersAsync(string companyId, Guid assetId, CancellationToken cancellationToken = default)
        => _repository.GetTransfersAsync(RequireCompany(companyId), assetId, cancellationToken);

    /// <summary>Reverses the asset's latest live depreciation run
    /// (or the named run, which must be that latest one) as a linked
    /// compensating journal at the original entry's exact amounts —
    /// the accumulated-depreciation figure derived from the GL in
    /// PostDepreciationAsync drops by exactly the reversed run, so a
    /// later re-post re-creates the increment instead of double
    /// counting. The mandatory reason is recorded in the journal
    /// audit trail. Returns the reversal journal document number.</summary>
    public async Task<string> ReverseDepreciationAsync(string companyId, Guid assetId, string reason, string userId, CancellationToken cancellationToken = default)
        => await ReverseDepreciationAsync(companyId, assetId, null, reason, userId, cancellationToken).ConfigureAwait(false);

    public async Task<string> ReverseDepreciationAsync(string companyId, Guid assetId, Guid? journalEntryId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        RequireDepreciationPermission();
        RequireCompany(companyId);
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset is required.", nameof(assetId));
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A reversal reason is required.", nameof(reason));
        reason = reason.Trim();
        if (reason.Length > 1000)
            throw new ArgumentException("The reversal reason cannot exceed 1000 characters.", nameof(reason));
        var assets = await _repository.GetAllAsync(companyId, cancellationToken).ConfigureAwait(false);
        _ = assets.FirstOrDefault(a => a.Id == assetId)
            ?? throw new InvalidOperationException("Asset was not found for this company.");
        return await _repository.ReverseDepreciationAsync(
            companyId, assetId, journalEntryId, reason, RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Posts the asset's acquisition journal (Dr fixed
    /// assets / Cr <paramref name="counterpartAccountCode"/>: payable,
    /// cash, bank, or opening equity for a legacy/opening asset) at
    /// cost on the purchase date. Returns the journal number.</summary>
    public async Task<string> PostAcquisitionAsync(string companyId, Guid assetId, string counterpartAccountCode, string userId, CancellationToken cancellationToken = default)
    {
        RequirePostPermission();
        RequireCompany(companyId);
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset is required.", nameof(assetId));
        if (string.IsNullOrWhiteSpace(counterpartAccountCode))
            throw new ArgumentException("The acquisition counterpart account is required.", nameof(counterpartAccountCode));
        var asset = await LoadAssetAsync(companyId, assetId, cancellationToken).ConfigureAwait(false);
        Validate(asset);
        return await _repository.PostAcquisitionAsync(
            companyId, assetId, counterpartAccountCode.Trim(), RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reverses the standing acquisition journal (mandatory
    /// reason; disposal/depreciation must be reversed first).</summary>
    public async Task<string> ReverseAcquisitionAsync(string companyId, Guid assetId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        RequirePostPermission();
        RequireCompany(companyId);
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset is required.", nameof(assetId));
        _ = await LoadAssetAsync(companyId, assetId, cancellationToken).ConfigureAwait(false);
        return await _repository.ReverseAcquisitionAsync(
            companyId, assetId, RequireReason(reason), RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Disposes the asset at <paramref name="disposalDate"/>
    /// for <paramref name="proceeds"/> received into
    /// <paramref name="proceedsAccountCode"/> (cash/bank/receivable):
    /// depreciation is brought up to the disposal date, then the
    /// disposal journal removes cost and accumulated depreciation and
    /// books the gain/loss, in one transaction. Returns the disposal
    /// journal number.</summary>
    public async Task<string> DisposeAsync(string companyId, Guid assetId, DateOnly disposalDate, decimal proceeds, string proceedsAccountCode, string userId, CancellationToken cancellationToken = default)
    {
        RequirePostPermission();
        RequireCompany(companyId);
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset is required.", nameof(assetId));
        if (proceeds < 0)
            throw new ArgumentException("Disposal proceeds cannot be negative.", nameof(proceeds));
        if (string.IsNullOrWhiteSpace(proceedsAccountCode))
            throw new ArgumentException("The disposal proceeds account is required.", nameof(proceedsAccountCode));
        var asset = await LoadAssetAsync(companyId, assetId, cancellationToken).ConfigureAwait(false);
        if (disposalDate < asset.PurchaseDate)
            throw new InvalidOperationException("An asset cannot be disposed before its purchase date.");
        var accumulated = AccumulatedDepreciation(asset, disposalDate);
        return await _repository.DisposeAsync(
            companyId, assetId, disposalDate, proceeds, proceedsAccountCode.Trim(),
            accumulated, RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reverses the standing disposal journal and restores
    /// the asset to Active (mandatory reason).</summary>
    public async Task<string> ReverseDisposalAsync(string companyId, Guid assetId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        RequirePostPermission();
        RequireCompany(companyId);
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset is required.", nameof(assetId));
        _ = await LoadAssetAsync(companyId, assetId, cancellationToken).ConfigureAwait(false);
        return await _repository.ReverseDisposalAsync(
            companyId, assetId, RequireReason(reason), RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    private async Task<FixedAsset> LoadAssetAsync(string companyId, Guid assetId, CancellationToken cancellationToken)
    {
        var assets = await _repository.GetAllAsync(companyId, cancellationToken).ConfigureAwait(false);
        return assets.FirstOrDefault(a => a.Id == assetId)
            ?? throw new InvalidOperationException("Asset was not found for this company.");
    }

    private static string RequireReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A reversal reason is required.", nameof(reason));
        reason = reason.Trim();
        if (reason.Length > 1000)
            throw new ArgumentException("The reversal reason cannot exceed 1000 characters.", nameof(reason));
        return reason;
    }

    public Task DeleteAsync(string companyId, Guid assetId, string userId, CancellationToken cancellationToken = default)
    {
        if (assetId == Guid.Empty)
            throw new ArgumentException("Asset is required.", nameof(assetId));
        return _repository.SoftDeleteAsync(RequireCompany(companyId), assetId, RequireUser(userId), cancellationToken);
    }

    /// <summary>Full calendar-year schedule over the asset's life:
    /// purchase year first, each row that year's depreciation, the
    /// accumulated total at 31 December and the closing book value.
    /// The same rows are persisted on save for future years.</summary>
    public static IReadOnlyList<DepreciationYearRow> BuildSchedule(FixedAsset asset)
    {
        Validate(asset);
        return AssetDepreciation.BuildCalendarSchedule(asset)
            .Select(r => new DepreciationYearRow(r.CalendarYear, r.Depreciation, r.Accumulated, r.BookValue))
            .ToList();
    }

    /// <summary>Accumulated depreciation at a date, pro-rated by whole months.</summary>
    public static decimal AccumulatedDepreciation(FixedAsset asset, DateOnly asOf)
    {
        Validate(asset);
        return AssetDepreciation.Accumulated(asset, asOf);
    }

    public static decimal BookValue(FixedAsset asset, DateOnly asOf)
    {
        Validate(asset);
        return AssetDepreciation.BookValue(asset, asOf);
    }

    private static void Validate(FixedAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (string.IsNullOrWhiteSpace(asset.Code))
            throw new InvalidOperationException("Asset code is required.");
        if (string.IsNullOrWhiteSpace(asset.Name))
            throw new InvalidOperationException("Asset name is required.");
        if (asset.Cost < 0)
            throw new InvalidOperationException("Asset cost cannot be negative.");
        if (asset.SalvageValue < 0)
            throw new InvalidOperationException("Salvage value cannot be negative.");
        if (asset.SalvageValue > asset.Cost)
            throw new InvalidOperationException("Salvage value cannot exceed cost.");
        if (asset.UsefulLifeYears <= 0)
            throw new InvalidOperationException("Useful life must be at least one year.");
        if (!DepreciationMethods.All.Contains(asset.DepreciationMethod))
            throw new InvalidOperationException($"Unknown depreciation method '{asset.DepreciationMethod}'.");
        if (!AssetKinds.All.Contains(asset.Kind))
            throw new InvalidOperationException($"Unknown asset kind '{asset.Kind}'.");
        if (!AssetStatuses.All.Contains(asset.Status))
            throw new InvalidOperationException($"Unknown asset status '{asset.Status}'.");
        if (asset.DepreciationRatePercent is decimal rate && (rate <= 0 || rate > 100))
            throw new InvalidOperationException("Depreciation rate must be greater than 0 and at most 100 percent.");
        var accounts = new[]
        {
            AssetDepreciation.AssetAccount(asset),
            AssetDepreciation.AccumulatedAccount(asset),
            AssetDepreciation.ExpenseAccount(asset)
        };
        if (accounts.Distinct(StringComparer.OrdinalIgnoreCase).Count() != accounts.Length)
            throw new InvalidOperationException(
                "The asset, accumulated-depreciation and depreciation-expense accounts must be three different accounts.");
    }

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static string RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return userId;
    }
}
