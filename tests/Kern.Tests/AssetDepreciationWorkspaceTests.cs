using ShouTech.Application.Services;
using Xunit;

namespace Kern.Tests;

public sealed class AssetDepreciationWorkspaceTests
{
    private static AssetDepreciationBook Book(DateOnly from, DateOnly to) => new()
    {
        BookCode = "ACCOUNTING",
        Basis = DepreciationBasis.Accounting,
        PeriodStart = from,
        PeriodEnd = to,
        DefaultPolicy = new AssetDepreciationPolicy { Method = AssetDepreciationMethod.StraightLine, UsefulLifeMonths = 60 }
    };

    private static DepreciationAssetNode Asset(string code, decimal cost, DateOnly available, AssetDepreciationPolicy? policy = null) => new()
    {
        Code = code,
        Name = code,
        Cost = cost,
        PurchaseDate = available,
        AvailableForUseDate = available,
        Policy = policy
    };

    [Fact]
    public void StraightLine_UsesAvailableForUseDateAndPeriodDays()
    {
        var asset = Asset("M-01", 12000m, new DateOnly(2026, 1, 1));
        var draft = AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { asset });
        var expected = decimal.Round(12000m / 60m * (31m / (365.2425m / 12m)), 2, MidpointRounding.AwayFromZero);

        Assert.Single(draft.Lines);
        Assert.Equal(expected, draft.Lines[0].CalculatedAmount);
    }

    [Fact]
    public void ComponentAssets_AreDepreciatedWithoutDepreciatingParentAgain()
    {
        var parent = Asset("MACHINE", 100000m, new DateOnly(2026, 1, 1));
        parent.Components.Add(Asset("MOTOR", 30000m, new DateOnly(2026, 1, 1)));
        parent.Components.Add(Asset("CONTROL", 20000m, new DateOnly(2026, 1, 1)));
        var draft = AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { parent });

        Assert.Equal(2, draft.Lines.Count);
        Assert.Equal(new[] { "MOTOR", "CONTROL" }, draft.Lines.Select(x => x.AssetCode));
        Assert.All(draft.Lines, line => Assert.Equal<Guid?>(parent.Id, line.ParentId));
    }

    [Fact]
    public void OpeningAccumulatedDepreciation_IsCarriedForward()
    {
        var asset = new DepreciationAssetNode
        {
            Code = "CAR-01",
            Name = "Car",
            Cost = 12000m,
            ResidualValue = 1200m,
            PurchaseDate = new DateOnly(2023, 1, 1),
            AvailableForUseDate = new DateOnly(2023, 1, 1),
            OpeningAccumulatedDepreciation = 3600m,
            OpeningBalanceDate = new DateOnly(2025, 12, 31)
        };
        var draft = AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { asset });
        var expected = decimal.Round(10800m / 60m * (31m / (365.2425m / 12m)), 2, MidpointRounding.AwayFromZero);

        Assert.Equal(3600m, draft.Lines[0].OpeningAccumulatedDepreciation);
        Assert.Equal(expected, draft.Lines[0].CalculatedAmount);
        Assert.Equal(decimal.Round(12000m - 3600m - expected, 2), draft.Lines[0].ClosingBookValue);
    }

    [Fact]
    public void DraftCanBeRevisedAndRequiresReason()
    {
        var asset = Asset("CAR-02", 12000m, new DateOnly(2026, 1, 1));
        var line = AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { asset }).Lines[0];

        Assert.Throws<ArgumentException>(() => line.Revise(90m, " "));
        line.Revise(90m, "Approved useful-life reassessment");

        Assert.True(line.IsAdjusted);
        Assert.Equal(90m, line.RevisedAmount);
        Assert.Equal("Approved useful-life reassessment", line.AdjustmentReason);
    }

    [Fact]
    public void UnitsOfProduction_UsesActualPeriodOutput()
    {
        var policy = new AssetDepreciationPolicy
        {
            Method = AssetDepreciationMethod.UnitsOfProduction,
            UsefulLifeMonths = 120,
            ExpectedProductionUnits = 100000m
        };
        var asset = new DepreciationAssetNode
        {
            Code = "PRESS-01",
            Name = "Press",
            Cost = 50000m,
            ResidualValue = 5000m,
            PurchaseDate = new DateOnly(2026, 1, 1),
            AvailableForUseDate = new DateOnly(2026, 1, 1),
            Policy = policy,
            PeriodProductionUnits = 2500m
        };
        var draft = AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { asset });

        Assert.Equal(1125m, draft.Lines[0].CalculatedAmount);
    }

    [Fact]
    public void OpeningAccumulatedDepreciation_RequiresAnAsOfDate()
    {
        var asset = new DepreciationAssetNode
        {
            Code = "LEGACY-01",
            Name = "Legacy asset",
            Cost = 10000m,
            PurchaseDate = new DateOnly(2020, 1, 1),
            AvailableForUseDate = new DateOnly(2020, 1, 1),
            OpeningAccumulatedDepreciation = 2000m
        };

        Assert.Throws<InvalidOperationException>(() =>
            AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { asset }));
    }

    [Fact]
    public void AvailableForUseDate_CannotPrecedePurchaseDate()
    {
        var asset = new DepreciationAssetNode
        {
            Code = "CAR-03",
            Name = "Car",
            Cost = 10000m,
            PurchaseDate = new DateOnly(2026, 2, 1),
            AvailableForUseDate = new DateOnly(2026, 1, 1)
        };

        Assert.Throws<InvalidOperationException>(() =>
            AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { asset }));
    }

    [Fact]
    public void PostingAccounts_AreExplicitAndRequired()
    {
        var book = Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));
        Assert.Throws<InvalidOperationException>(book.ValidatePostingAccounts);
        book = book with
        {
            AssetCostAccountCode = "1501",
            AccumulatedDepreciationAccountCode = "1509",
            DepreciationExpenseAccountCode = "6101"
        };
        book.ValidatePostingAccounts();
    }
}
