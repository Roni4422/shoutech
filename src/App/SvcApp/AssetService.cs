using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Application.Services;

/// <summary>One year of a depreciation schedule.</summary>
public sealed record DepreciationYearRow(int Year, decimal Depreciation, decimal Accumulated, decimal BookValue);

/// <summary>
/// Fixed Assets application service: register validation plus the depreciation
/// engine. Schedules are computed deterministically from the register fields:
/// - StraightLine: (cost - salvage) / life, spread evenly by month.
/// - DecliningBalance: double-declining rate (2 / life) on the opening book
///   value of each year, spread by month, never depreciating below salvage.
/// Accumulated depreciation is pro-rated by whole elapsed months.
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

    public async Task<Guid> SaveAsync(string companyId, FixedAsset asset, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        Validate(asset);
        if (string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "An asset cannot be saved as Disposed; use Dispose so the disposal journal posts.");
        asset.Code = asset.Code.Trim();
        asset.Name = asset.Name.Trim();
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

    /// <summary>Full yearly schedule over the asset's useful life.</summary>
    public static IReadOnlyList<DepreciationYearRow> BuildSchedule(FixedAsset asset)
    {
        Validate(asset);
        var rows = new List<DepreciationYearRow>();
        var book = asset.Cost;
        var accumulated = 0m;
        for (var year = 1; year <= asset.UsefulLifeYears; year++)
        {
            var depreciation = YearlyDepreciation(asset, book, year);
            accumulated += depreciation;
            book -= depreciation;
            rows.Add(new DepreciationYearRow(year, Round(depreciation), Round(accumulated), Round(book)));
        }
        return rows;
    }

    /// <summary>Accumulated depreciation at a date, pro-rated by whole months.</summary>
    public static decimal AccumulatedDepreciation(FixedAsset asset, DateOnly asOf)
    {
        Validate(asset);
        var months = WholeMonthsBetween(asset.PurchaseDate, asOf);
        if (months <= 0)
            return 0m;
        var maxMonths = asset.UsefulLifeYears * 12;
        if (months > maxMonths)
            months = maxMonths;

        var accumulated = 0m;
        var book = asset.Cost;
        var month = 0;
        while (month < months)
        {
            var yearIndex = month / 12 + 1;
            var monthly = YearlyDepreciation(asset, book, yearIndex) / 12m;
            var monthsThisYear = Math.Min(12, months - month);
            var dep = monthly * monthsThisYear;
            // The final month absorbs rounding so the book value lands exactly on salvage.
            if (month + monthsThisYear >= maxMonths)
                dep = book - asset.SalvageValue;
            accumulated += dep;
            book -= dep;
            month += monthsThisYear;
        }
        return Round(accumulated);
    }

    public static decimal BookValue(FixedAsset asset, DateOnly asOf)
        => Round(asset.Cost - AccumulatedDepreciation(asset, asOf));

    private static decimal YearlyDepreciation(FixedAsset asset, decimal openingBook, int year)
    {
        var depreciable = openingBook - asset.SalvageValue;
        if (depreciable <= 0)
            return 0m;
        if (year >= asset.UsefulLifeYears)
            return depreciable; // final year: land exactly on salvage value
        return asset.DepreciationMethod switch
        {
            DepreciationMethods.StraightLine => (asset.Cost - asset.SalvageValue) / asset.UsefulLifeYears,
            DepreciationMethods.DecliningBalance => Math.Min(openingBook * (2m / asset.UsefulLifeYears), depreciable),
            _ => throw new InvalidOperationException($"Unknown depreciation method '{asset.DepreciationMethod}'.")
        };
    }

    private static int WholeMonthsBetween(DateOnly from, DateOnly to)
    {
        if (to <= from)
            return 0;
        var months = (to.Year - from.Year) * 12 + (to.Month - from.Month);
        if (to.Day < from.Day)
            months--;
        return Math.Max(0, months);
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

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
        if (!AssetStatuses.All.Contains(asset.Status))
            throw new InvalidOperationException($"Unknown asset status '{asset.Status}'.");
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
