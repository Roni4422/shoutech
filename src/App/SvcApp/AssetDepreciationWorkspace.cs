using ShouTech.Domain.Entities;

namespace ShouTech.Application.Services;

public enum DepreciationBasis { Accounting, Tax, Management }
public enum AssetDepreciationMethod { StraightLine, DecliningBalance, DoubleDecliningBalance, DecliningThenStraightLine, UnitsOfProduction, Manual }
public enum DepreciationPeriodFrequency { Monthly, Quarterly, SemiAnnual, Annual, Custom }
public enum DepreciationDayCountConvention { Actual365, ActualActual, Thirty360 }
public enum DepreciationProrationConvention { ActualDays, FullPeriod, HalfPeriod }
public enum DepreciationRateSource { Asset, Group, Company, Manual }

public sealed record AssetDepreciationPolicy
{
    public AssetDepreciationMethod Method { get; init; } = AssetDepreciationMethod.StraightLine;
    public int UsefulLifeMonths { get; init; } = 60;
    public decimal AnnualRate { get; init; }
    public decimal ExpectedProductionUnits { get; init; }
    public decimal ManualPeriodAmount { get; init; }
    public DepreciationRateSource RateSource { get; init; } = DepreciationRateSource.Asset;
}

public sealed record AssetDepreciationBook
{
    public string BookCode { get; init; } = "ACCOUNTING";
    public DepreciationBasis Basis { get; init; } = DepreciationBasis.Accounting;
    public DateOnly PeriodStart { get; init; }
    public DateOnly PeriodEnd { get; init; }
    public AssetDepreciationPolicy DefaultPolicy { get; init; } = new();
    public string? AssetCostAccountCode { get; init; }
    public string? AccumulatedDepreciationAccountCode { get; init; }
    public string? DepreciationExpenseAccountCode { get; init; }
    public string? DisposalGainLossAccountCode { get; init; }
    public DepreciationPeriodFrequency Frequency { get; init; } = DepreciationPeriodFrequency.Monthly;
    public DepreciationDayCountConvention DayCountConvention { get; init; } = DepreciationDayCountConvention.Actual365;
    public DepreciationProrationConvention ProrationConvention { get; init; } = DepreciationProrationConvention.ActualDays;
    public MidpointRounding RoundingMode { get; init; } = MidpointRounding.AwayFromZero;
    public int DecimalPlaces { get; init; } = 2;

    public void ValidatePostingAccounts()
    {
        if (string.IsNullOrWhiteSpace(AssetCostAccountCode) ||
            string.IsNullOrWhiteSpace(AccumulatedDepreciationAccountCode) ||
            string.IsNullOrWhiteSpace(DepreciationExpenseAccountCode))
            throw new InvalidOperationException("Asset cost, accumulated depreciation, and depreciation expense accounts must be selected before posting.");
    }
}

public sealed class DepreciationAssetNode
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? ParentId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public decimal Cost { get; init; }
    public decimal ResidualValue { get; init; }
    public DateOnly PurchaseDate { get; init; }
    public DateOnly AvailableForUseDate { get; init; }
    public decimal OpeningAccumulatedDepreciation { get; init; }
    public DateOnly? OpeningBalanceDate { get; init; }
    public AssetDepreciationPolicy? GroupPolicy { get; init; }
    public AssetDepreciationPolicy? Policy { get; init; }
    public decimal PeriodProductionUnits { get; init; }
    public bool DepreciateRemainderWhenComponentsExist { get; init; }
    public ICollection<DepreciationAssetNode> Components { get; } = new List<DepreciationAssetNode>();
}

public sealed class DepreciationDraftLine
{
    private readonly int _decimalPlaces;
    private readonly MidpointRounding _roundingMode;

    public DepreciationDraftLine(Guid assetId, Guid? parentId, string code, string name,
        DepreciationBasis basis, decimal cost, decimal residualValue, decimal openingAccumulated, decimal calculatedAmount,
        decimal closingAccumulated, decimal closingBookValue, string method, int decimalPlaces, MidpointRounding roundingMode)
    {
        AssetId = assetId;
        ParentId = parentId;
        AssetCode = code;
        AssetName = name;
        Basis = basis;
        Cost = cost;
        ResidualValue = residualValue;
        OpeningAccumulatedDepreciation = openingAccumulated;
        CalculatedAmount = calculatedAmount;
        RevisedAmount = calculatedAmount;
        ClosingAccumulatedDepreciation = closingAccumulated;
        ClosingBookValue = closingBookValue;
        Method = method;
        _decimalPlaces = decimalPlaces;
        _roundingMode = roundingMode;
    }

    public Guid AssetId { get; }
    public Guid? ParentId { get; }
    public string AssetCode { get; }
    public string AssetName { get; }
    public DepreciationBasis Basis { get; }
    public decimal Cost { get; }
    public decimal ResidualValue { get; }
    public decimal OpeningAccumulatedDepreciation { get; }
    public decimal CalculatedAmount { get; }
    public decimal RevisedAmount { get; private set; }
    public decimal ClosingAccumulatedDepreciation { get; private set; }
    public decimal ClosingBookValue { get; private set; }
    public string Method { get; }
    public string? AdjustmentReason { get; private set; }
    public bool IsAdjusted => RevisedAmount != CalculatedAmount;

    public void Revise(decimal amount, string reason)
    {
        if (amount < 0)
            throw new ArgumentOutOfRangeException(nameof(amount), "Depreciation cannot be negative.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("An adjustment reason is required.", nameof(reason));
        var maximum = Math.Max(0m, Cost - OpeningAccumulatedDepreciation - ResidualValue);
        if (amount > maximum)
            throw new ArgumentOutOfRangeException(nameof(amount), "Depreciation cannot exceed the opening carrying amount.");
        RevisedAmount = decimal.Round(amount, _decimalPlaces, _roundingMode);
        ClosingAccumulatedDepreciation = decimal.Round(OpeningAccumulatedDepreciation + RevisedAmount, _decimalPlaces, _roundingMode);
        ClosingBookValue = decimal.Round(Cost - ClosingAccumulatedDepreciation, _decimalPlaces, _roundingMode);
        AdjustmentReason = reason.Trim();
    }


}

public sealed record DepreciationDraft
{
    public required AssetDepreciationBook Book { get; init; }
    public required IReadOnlyList<DepreciationDraftLine> Lines { get; init; }
    public IReadOnlyList<DepreciationAssetNode> Assets { get; init; } = Array.Empty<DepreciationAssetNode>();
    public decimal TotalCalculated => Lines.Sum(x => x.CalculatedAmount);
    public decimal TotalRevised => Lines.Sum(x => x.RevisedAmount);
    public decimal TotalOpeningCost => Lines.Sum(x => x.Cost);
    public decimal TotalClosingBookValue => Lines.Sum(x => x.ClosingBookValue);
    public bool HasAdjustments => Lines.Any(x => x.IsAdjusted);
}

public static class AssetDepreciationEngine
{
    public static DepreciationDraft Calculate(AssetDepreciationBook book, IReadOnlyCollection<DepreciationAssetNode> assets)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(assets);
        if (book.PeriodEnd < book.PeriodStart)
            throw new ArgumentException("The depreciation period end must not precede its start.", nameof(book));
        if (book.DecimalPlaces is < 0 or > 4)
            throw new ArgumentOutOfRangeException(nameof(book.DecimalPlaces), "Depreciation precision must be between zero and four decimal places.");

        var lines = new List<DepreciationDraftLine>();
        var ids = new HashSet<Guid>();
        foreach (var asset in assets)
            AddAssetLines(book, asset, null, lines, ids);
        return new DepreciationDraft { Book = book, Lines = lines };
    }

    private static void AddAssetLines(AssetDepreciationBook book, DepreciationAssetNode asset, Guid? inheritedParentId,
        List<DepreciationDraftLine> lines, HashSet<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (asset.Id == Guid.Empty || !ids.Add(asset.Id))
            throw new InvalidOperationException("Asset identifiers must be unique and non-empty.");
        if (string.IsNullOrWhiteSpace(asset.Code) || string.IsNullOrWhiteSpace(asset.Name))
            throw new InvalidOperationException("Every depreciable asset must have a code and a name.");
        if (asset.Cost < 0 || asset.ResidualValue < 0 || asset.ResidualValue > asset.Cost)
            throw new InvalidOperationException($"Asset {asset.Code} has an invalid cost or residual value.");
        if (asset.AvailableForUseDate == default)
            throw new InvalidOperationException($"Asset {asset.Code} requires an available-for-use date.");
        if (asset.AvailableForUseDate < asset.PurchaseDate)
            throw new InvalidOperationException($"Asset {asset.Code} cannot be available for use before its purchase date.");
        if (asset.OpeningAccumulatedDepreciation > 0m && !asset.OpeningBalanceDate.HasValue)
            throw new InvalidOperationException($"Asset {asset.Code} requires the date of its opening accumulated depreciation.");

        var policy = asset.Policy ?? asset.GroupPolicy ?? book.DefaultPolicy;
        var hasComponents = asset.Components.Count > 0;
        var componentCost = asset.Components.Sum(x => x.Cost);
        var componentResidual = asset.Components.Sum(x => x.ResidualValue);
        if (componentCost > asset.Cost)
            throw new InvalidOperationException($"Component cost exceeds parent cost for {asset.Code}.");

        if (hasComponents && !asset.DepreciateRemainderWhenComponentsExist && asset.OpeningAccumulatedDepreciation > 0m)
            throw new InvalidOperationException($"Opening accumulated depreciation for {asset.Code} must be allocated to its components.");
        if (hasComponents && asset.DepreciateRemainderWhenComponentsExist && componentResidual > asset.ResidualValue)
            throw new InvalidOperationException($"Component residual values exceed the parent residual value for {asset.Code}.");

        if (!hasComponents || asset.DepreciateRemainderWhenComponentsExist)
        {
            var ownCost = hasComponents ? asset.Cost - componentCost : asset.Cost;
            var ownOpening = asset.OpeningAccumulatedDepreciation;
            var ownResidual = hasComponents ? Math.Max(0m, asset.ResidualValue - componentResidual) : asset.ResidualValue;
            if (ownOpening < 0m || ownOpening > ownCost - ownResidual)
                throw new InvalidOperationException($"Asset {asset.Code} has an invalid opening accumulated depreciation.");
            if (ownOpening > 0m && !asset.OpeningBalanceDate.HasValue)
                throw new InvalidOperationException($"Asset {asset.Code} requires the date of its opening accumulated depreciation.");
            if (asset.OpeningBalanceDate.HasValue && asset.OpeningBalanceDate.Value >= book.PeriodStart)
                throw new InvalidOperationException($"Opening balance for {asset.Code} must be dated before the depreciation period.");
            if (ownCost > 0)
            {
                var amount = CalculatePeriodAmount(book, asset, policy, ownCost, ownResidual, ownOpening);
                var closingAccumulated = Round(book, ownOpening + amount);
                lines.Add(new DepreciationDraftLine(asset.Id, asset.ParentId ?? inheritedParentId, asset.Code, asset.Name,
                    book.Basis, ownCost, ownResidual, ownOpening, amount, closingAccumulated, Round(book, ownCost - closingAccumulated), policy.Method.ToString(), book.DecimalPlaces, book.RoundingMode));
            }
        }

        foreach (var component in asset.Components)
        {
            if (component.ParentId.HasValue && component.ParentId.Value != asset.Id)
                throw new InvalidOperationException($"Component {component.Code} references a different parent.");
            AddAssetLines(book, component, asset.Id, lines, ids);
        }
    }

    private static decimal CalculatePeriodAmount(AssetDepreciationBook book, DepreciationAssetNode asset,
        AssetDepreciationPolicy policy, decimal cost, decimal residual, decimal openingAccumulated)
    {
        if (policy.UsefulLifeMonths <= 0 && policy.Method is not AssetDepreciationMethod.Manual and not AssetDepreciationMethod.UnitsOfProduction)
            throw new InvalidOperationException($"Asset {asset.Code} requires a positive useful life.");
        if (policy.Method == AssetDepreciationMethod.UnitsOfProduction &&
            (policy.ExpectedProductionUnits <= 0 || asset.PeriodProductionUnits < 0))
            throw new InvalidOperationException($"Asset {asset.Code} requires valid production units.");
        if (policy.Method == AssetDepreciationMethod.Manual && policy.ManualPeriodAmount < 0)
            throw new InvalidOperationException($"Asset {asset.Code} has an invalid manual depreciation amount.");

        var start = asset.AvailableForUseDate > book.PeriodStart ? asset.AvailableForUseDate : book.PeriodStart;
        if (start > book.PeriodEnd || cost - openingAccumulated <= residual)
            return 0m;

        var timeBasedMethod = policy.Method is not AssetDepreciationMethod.UnitsOfProduction and not AssetDepreciationMethod.Manual;
        var lifeEnd = timeBasedMethod
            ? asset.AvailableForUseDate.AddMonths(policy.UsefulLifeMonths).AddDays(-1)
            : DateOnly.MaxValue;
        var effectiveEnd = book.PeriodEnd < lifeEnd ? book.PeriodEnd : lifeEnd;
        if (effectiveEnd < start)
            return 0m;

        var yearFraction = YearFraction(start, effectiveEnd, book.DayCountConvention);
        var configuredMonths = book.Frequency switch
        {
            DepreciationPeriodFrequency.Monthly => 1,
            DepreciationPeriodFrequency.Quarterly => 3,
            DepreciationPeriodFrequency.SemiAnnual => 6,
            DepreciationPeriodFrequency.Annual => 12,
            _ => 0
        };
        var calendarMonths = (book.PeriodEnd.Year - book.PeriodStart.Year) * 12 +
            book.PeriodEnd.Month - book.PeriodStart.Month + 1;
        var periodMonths = configuredMonths > 0 && calendarMonths == configuredMonths
            ? configuredMonths
            : Math.Max(1m / 12m, yearFraction * 12m);
        var monthFraction = book.ProrationConvention switch
        {
            DepreciationProrationConvention.FullPeriod => periodMonths,
            DepreciationProrationConvention.HalfPeriod => periodMonths / 2m,
            _ => yearFraction * 12m
        };
        if (book.ProrationConvention != DepreciationProrationConvention.ActualDays)
            monthFraction = Math.Min(periodMonths, monthFraction);
        var depreciationYearFraction = monthFraction / 12m;
        var openingBook = cost - openingAccumulated;
        var depreciableBase = Math.Max(0m, openingBook - residual);
        var lifeYears = policy.UsefulLifeMonths / 12m;
        var elapsedFraction = cost > residual ? Math.Min(1m, openingAccumulated / (cost - residual)) : 1m;
        var remainingMonths = Math.Max(1m, policy.UsefulLifeMonths * (1m - elapsedFraction));
        var straightLineForPeriod = policy.UsefulLifeMonths > 0 ? (cost - residual) / policy.UsefulLifeMonths * monthFraction : 0m;
        var remainingStraightLineForPeriod = policy.UsefulLifeMonths > 0 ? depreciableBase / remainingMonths * monthFraction : 0m;

        decimal amount = timeBasedMethod && book.PeriodEnd >= lifeEnd
            ? depreciableBase
            : policy.Method switch
        {
            AssetDepreciationMethod.StraightLine => straightLineForPeriod,
            AssetDepreciationMethod.DecliningBalance =>
                openingBook * RequireRate(policy.AnnualRate, asset.Code) * depreciationYearFraction,
            AssetDepreciationMethod.DoubleDecliningBalance =>
                openingBook * (2m / lifeYears) * depreciationYearFraction,
            AssetDepreciationMethod.DecliningThenStraightLine =>
                Math.Max(openingBook * RequireRate(policy.AnnualRate, asset.Code) * depreciationYearFraction, remainingStraightLineForPeriod),
            AssetDepreciationMethod.UnitsOfProduction =>
                (cost - residual) * asset.PeriodProductionUnits / policy.ExpectedProductionUnits,
            AssetDepreciationMethod.Manual => policy.ManualPeriodAmount,
            _ => throw new ArgumentOutOfRangeException(nameof(policy.Method))
        };

        return Round(book, Math.Min(depreciableBase, Math.Max(0m, amount)));
    }

    private static decimal RequireRate(decimal rate, string assetCode)
    {
        if (rate <= 0m || rate > 1m)
            throw new InvalidOperationException($"Asset {assetCode} requires an annual declining rate greater than zero and no more than 100%.");
        return rate;
    }


    private static decimal Round(AssetDepreciationBook book, decimal value)
        => decimal.Round(value, book.DecimalPlaces, book.RoundingMode);

    private static decimal YearFraction(DateOnly start, DateOnly end, DepreciationDayCountConvention convention)
    {
        var days = end.DayNumber - start.DayNumber + 1;
        return convention switch
        {
            DepreciationDayCountConvention.Actual365 => days / 365m,
            DepreciationDayCountConvention.Thirty360 => Thirty360Days(start, end) / 360m,
            DepreciationDayCountConvention.ActualActual => ActualActualFraction(start, end),
            _ => throw new ArgumentOutOfRangeException(nameof(convention))
        };
    }

    private static decimal ActualActualFraction(DateOnly start, DateOnly end)
    {
        decimal fraction = 0m;
        var cursor = start;
        while (cursor <= end)
        {
            var yearEnd = new DateOnly(cursor.Year, 12, 31);
            var segmentEnd = yearEnd < end ? yearEnd : end;
            var segmentDays = segmentEnd.DayNumber - cursor.DayNumber + 1;
            fraction += segmentDays / (DateTime.IsLeapYear(cursor.Year) ? 366m : 365m);
            cursor = segmentEnd.AddDays(1);
        }
        return fraction;
    }

    private static decimal Thirty360Days(DateOnly start, DateOnly end)
    {
        var d1 = Math.Min(start.Day, 30);
        var d2 = Math.Min(end.Day, 30);
        return 360m * (end.Year - start.Year) + 30m * (end.Month - start.Month) + d2 - d1 + 1m;
    }

}
