namespace ShouTech.Domain.Entities;

/// <summary>Depreciation methods supported by the asset register.</summary>
public static class DepreciationMethods
{
    public const string StraightLine = "StraightLine";
    public const string DecliningBalance = "DecliningBalance";

    public static readonly IReadOnlyList<string> All = new[] { StraightLine, DecliningBalance };
}

/// <summary>Asset kinds: tangible fixed assets and intangible assets
/// (amortized with the same schedule engine).</summary>
public static class AssetKinds
{
    public const string Fixed = "Fixed";
    public const string Intangible = "Intangible";
    public static readonly IReadOnlyList<string> All = new[] { Fixed, Intangible };
}

/// <summary>Fixed-asset lifecycle statuses.</summary>
public static class AssetStatuses
{
    public const string Active = "Active";
    public const string Disposed = "Disposed";
    public const string FullyDepreciated = "FullyDepreciated";

    public static readonly IReadOnlyList<string> All = new[] { Active, Disposed, FullyDepreciated };
}

/// <summary>One persisted calendar year of an asset depreciation schedule.</summary>
public sealed record FixedAssetScheduleRow(
    Guid AssetId, int CalendarYear, decimal Depreciation,
    decimal Accumulated, decimal BookValue, decimal PostedDepreciation = 0m,
    Guid? JournalEntryId = null);

/// <summary>A registered fixed asset with its own GL accounts and
/// depreciation rate. Its calendar depreciation schedule is persisted
/// (fixed_asset_depreciation_schedule) so future years survive edits,
/// restarts and backup/restore; the calculator below is the single
/// deterministic source both the service and repository use.</summary>
public sealed class FixedAsset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Class { get; set; }
    public string Kind { get; set; } = AssetKinds.Fixed;
    public DateOnly PurchaseDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public decimal Cost { get; set; }
    public decimal SalvageValue { get; set; }
    public int UsefulLifeYears { get; set; } = 5;
    public string DepreciationMethod { get; set; } = DepreciationMethods.StraightLine;
    public string? Location { get; set; }
    public string Status { get; set; } = AssetStatuses.Active;
    public string? Notes { get; set; }

    // Per-asset GL accounts and rate (migration 207). Blank accounts
    // fall back to the canonical chart accounts at save time
    // (1102 fixed assets / 1190 accumulated depreciation / 505
    // depreciation expense) and are then stored explicitly, so a
    // later chart change never silently re-points an old asset.
    // DepreciationRatePercent is the annual rate entered per asset:
    // straight-line applies it to (cost - salvage),
    // declining-balance to the opening book value. Null derives the
    // rate from useful life (100/life straight, 200/life declining).
    public string? AssetAccountCode { get; set; }
    public string? AccumulatedAccountCode { get; set; }
    public string? ExpenseAccountCode { get; set; }
    public decimal? DepreciationRatePercent { get; set; }

    /// <summary>Accumulated depreciation of this asset today (capped
    /// at disposal), for the register row display.</summary>
    public decimal AccumulatedToday => AssetDepreciation.Accumulated(
        this, DisposalDate ?? DateOnly.FromDateTime(DateTime.Today));

    /// <summary>Book value of this asset today, for the register row.</summary>
    public decimal BookValueToday => Cost - AccumulatedToday;

    // Acquisition/disposal GL state (migration 179): the counterpart
    // account the acquisition credited (payable/cash/bank/opening
    // equity) and the live AST-ACQ journal; disposal mirrors it with
    // the proceeds account and the live AST-DISP journal. A journal id
    // is present exactly while that posting stands (reversal clears
    // it), which is what the posting guards key on.
    public string? AcquisitionAccountCode { get; set; }
    public Guid? AcquisitionJournalId { get; set; }
    public DateOnly? DisposalDate { get; set; }
    public decimal? DisposalProceeds { get; set; }
    public string? DisposalAccountCode { get; set; }
    public Guid? DisposalJournalId { get; set; }
}

/// <summary>
/// Deterministic depreciation engine shared by the application
/// service (display/posting amounts) and the repository (persisted
/// calendar schedule). Straight-line spreads (cost - salvage) at the
/// asset rate; declining-balance applies the rate to the opening
/// book value of each anniversary year. Depreciation is pro-rated
/// by whole elapsed months, capped so accumulated depreciation
/// never exceeds (cost - salvage) — with zero salvage it stops
/// exactly when accumulated equals cost — and the final year of
/// the effective life lands exactly on salvage value.
/// </summary>
public static class AssetDepreciation
{
    public const string DefaultAssetAccount = "1102";
    public const string DefaultAccumulatedAccount = "1190";
    public const string DefaultExpenseAccount = "505";

    public static string AssetAccount(FixedAsset asset)
        => string.IsNullOrWhiteSpace(asset.AssetAccountCode) ? DefaultAssetAccount : asset.AssetAccountCode.Trim();
    public static string AccumulatedAccount(FixedAsset asset)
        => string.IsNullOrWhiteSpace(asset.AccumulatedAccountCode) ? DefaultAccumulatedAccount : asset.AccumulatedAccountCode.Trim();
    public static string ExpenseAccount(FixedAsset asset)
        => string.IsNullOrWhiteSpace(asset.ExpenseAccountCode) ? DefaultExpenseAccount : asset.ExpenseAccountCode.Trim();

    /// <summary>Annual rate actually applied, percent.</summary>
    public static decimal EffectiveRatePercent(FixedAsset asset)
        => asset.DepreciationRatePercent
           ?? (asset.DepreciationMethod == DepreciationMethods.DecliningBalance
               ? 200m / Math.Max(1, asset.UsefulLifeYears)
               : 100m / Math.Max(1, asset.UsefulLifeYears));

    /// <summary>Years until fully depreciated. A straight-line rate
    /// defines its own life (10% = 10 years); declining-balance
    /// keeps the entered useful life as its final year so the book
    /// value still lands on salvage instead of asymptoting.</summary>
    public static int EffectiveLifeYears(FixedAsset asset)
    {
        if (asset.DepreciationRatePercent is decimal rate && rate > 0
            && asset.DepreciationMethod == DepreciationMethods.StraightLine)
            return Math.Clamp((int)Math.Ceiling(100m / rate), 1, 120);
        return Math.Clamp(asset.UsefulLifeYears, 1, 120);
    }

    /// <summary>Calendar-year schedule from the purchase year until
    /// accumulated depreciation reaches (cost - salvage): each row
    /// is that calendar year's depreciation, the running accumulated
    /// total at 31 December, and the closing book value. This is
    /// exactly the lower-table shape specified (asset, cost, 2023,
    /// 2024, 2025, 2026, accumulated) and the rows persisted for
    /// future years.</summary>
    public static IReadOnlyList<FixedAssetScheduleRow> BuildCalendarSchedule(FixedAsset asset)
    {
        var rows = new List<FixedAssetScheduleRow>();
        var depreciable = Math.Max(0m, asset.Cost - asset.SalvageValue);
        var previousAccumulated = 0m;
        var lastYear = asset.PurchaseDate.Year + EffectiveLifeYears(asset) + 1;
        for (var year = asset.PurchaseDate.Year; year <= lastYear; year++)
        {
            var accumulated = Accumulated(asset, new DateOnly(year, 12, 31));
            rows.Add(new FixedAssetScheduleRow(
                asset.Id, year,
                Round(accumulated - previousAccumulated),
                accumulated,
                Round(asset.Cost - accumulated)));
            previousAccumulated = accumulated;
            if (accumulated >= depreciable)
                break;
        }
        return rows;
    }

    /// <summary>Accumulated depreciation at a date, pro-rated by
    /// whole elapsed months and capped at (cost - salvage).</summary>
    public static decimal Accumulated(FixedAsset asset, DateOnly asOf)
    {
        var months = WholeMonthsBetween(asset.PurchaseDate, asOf);
        if (months <= 0 || asset.Cost <= asset.SalvageValue)
            return 0m;
        var lifeYears = EffectiveLifeYears(asset);
        var maxMonths = lifeYears * 12;
        if (months > maxMonths)
            months = maxMonths;

        var accumulated = 0m;
        var book = asset.Cost;
        var month = 0;
        while (month < months)
        {
            var yearIndex = month / 12 + 1;
            var monthly = YearlyDepreciation(asset, book, yearIndex, lifeYears) / 12m;
            var monthsThisYear = Math.Min(12, months - month);
            var dep = monthly * monthsThisYear;
            if (month + monthsThisYear >= maxMonths)
                dep = book - asset.SalvageValue;
            dep = Math.Min(dep, book - asset.SalvageValue);
            accumulated += dep;
            book -= dep;
            month += monthsThisYear;
        }
        return Round(Math.Min(accumulated, asset.Cost - asset.SalvageValue));
    }

    public static decimal BookValue(FixedAsset asset, DateOnly asOf)
        => Round(asset.Cost - Accumulated(asset, asOf));

    private static decimal YearlyDepreciation(FixedAsset asset, decimal openingBook, int year, int lifeYears)
    {
        var depreciable = openingBook - asset.SalvageValue;
        if (depreciable <= 0)
            return 0m;
        if (year >= lifeYears)
            return depreciable; // final year: land exactly on salvage value
        var rate = EffectiveRatePercent(asset) / 100m;
        return asset.DepreciationMethod switch
        {
            DepreciationMethods.StraightLine =>
                Math.Min((asset.Cost - asset.SalvageValue) * rate, depreciable),
            DepreciationMethods.DecliningBalance =>
                Math.Min(openingBook * rate, depreciable),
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
}
