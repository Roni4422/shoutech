using System;
using System.Linq;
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
        var expected = decimal.Round(12000m / 60m * (31m / 365m * 12m), 2, MidpointRounding.AwayFromZero);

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
        var expected = decimal.Round(10800m / 60m * (31m / 365m * 12m), 2, MidpointRounding.AwayFromZero);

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
    public void DoubleDecliningBalance_FinalLifePeriodStopsAtResidualValue()
    {
        var policy = new AssetDepreciationPolicy
        {
            Method = AssetDepreciationMethod.DoubleDecliningBalance,
            UsefulLifeMonths = 12
        };
        var asset = new DepreciationAssetNode
        {
            Code = "MACHINE-03",
            Name = "Machine",
            Cost = 10000m,
            ResidualValue = 1000m,
            PurchaseDate = new DateOnly(2026, 1, 1),
            AvailableForUseDate = new DateOnly(2026, 1, 1),
            OpeningAccumulatedDepreciation = 5000m,
            OpeningBalanceDate = new DateOnly(2026, 11, 30),
            Policy = policy
        };
        var draft = AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)), new[] { asset });

        Assert.Equal(4000m, draft.Lines[0].CalculatedAmount);
        Assert.Equal(1000m, draft.Lines[0].ClosingBookValue);
    }

    [Fact]
    public void FullyDepreciatedAsset_DoesNotDepreciateAfterUsefulLife()
    {
        var policy = new AssetDepreciationPolicy
        {
            Method = AssetDepreciationMethod.DoubleDecliningBalance,
            UsefulLifeMonths = 12
        };
        var asset = new DepreciationAssetNode
        {
            Code = "MACHINE-04",
            Name = "Machine",
            Cost = 10000m,
            ResidualValue = 1000m,
            PurchaseDate = new DateOnly(2026, 1, 1),
            AvailableForUseDate = new DateOnly(2026, 1, 1),
            OpeningAccumulatedDepreciation = 9000m,
            OpeningBalanceDate = new DateOnly(2026, 12, 31),
            Policy = policy
        };
        var draft = AssetDepreciationEngine.Calculate(Book(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31)), new[] { asset });

        Assert.Equal(0m, draft.Lines[0].CalculatedAmount);
    }

    [Fact]
    public void AssetPolicy_OverridesGroupPolicy_AndGroupOverridesBookDefault()
    {
        var groupPolicy = new AssetDepreciationPolicy
        {
            Method = AssetDepreciationMethod.DoubleDecliningBalance,
            UsefulLifeMonths = 24
        };
        var asset = new DepreciationAssetNode
        {
            Code = "GROUP-ASSET",
            Name = "Group asset",
            Cost = 24000m,
            PurchaseDate = new DateOnly(2026, 1, 1),
            AvailableForUseDate = new DateOnly(2026, 1, 1),
            GroupPolicy = groupPolicy
        };
        var inherited = AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { asset });
        Assert.Equal(AssetDepreciationMethod.DoubleDecliningBalance.ToString(), inherited.Lines[0].Method);

        asset = new DepreciationAssetNode
        {
            Code = "GROUP-ASSET",
            Name = "Group asset",
            Cost = 24000m,
            PurchaseDate = new DateOnly(2026, 1, 1),
            AvailableForUseDate = new DateOnly(2026, 1, 1),
            GroupPolicy = groupPolicy,
            Policy = new AssetDepreciationPolicy { Method = AssetDepreciationMethod.StraightLine, UsefulLifeMonths = 120 }
        };
        var overridden = AssetDepreciationEngine.Calculate(Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)), new[] { asset });
        Assert.Equal(AssetDepreciationMethod.StraightLine.ToString(), overridden.Lines[0].Method);
    }

    [Fact]
    public void Thirty360_UsesThirtyDayMonths()
    {
        var asset = Asset("M-30", 12000m, new DateOnly(2026, 1, 1));
        var book = Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)) with
        {
            DayCountConvention = DepreciationDayCountConvention.Thirty360
        };

        var draft = AssetDepreciationEngine.Calculate(book, new[] { asset });

        Assert.Equal(200m, draft.Lines[0].CalculatedAmount);
    }

    [Fact]
    public void FullPeriodProration_UsesConfiguredFrequencyRatherThanActualDays()
    {
        var asset = Asset("M-FULL", 12000m, new DateOnly(2026, 1, 1));
        var book = Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 15)) with
        {
            Frequency = DepreciationPeriodFrequency.Monthly,
            ProrationConvention = DepreciationProrationConvention.FullPeriod
        };

        var draft = AssetDepreciationEngine.Calculate(book, new[] { asset });

        Assert.Equal(200m, draft.Lines[0].CalculatedAmount);
    }

    [Fact]
    public void HalfPeriodProration_UsesHalfOfConfiguredFrequency()
    {
        var asset = Asset("M-HALF", 12000m, new DateOnly(2026, 1, 1));
        var book = Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 15)) with
        {
            Frequency = DepreciationPeriodFrequency.Monthly,
            ProrationConvention = DepreciationProrationConvention.HalfPeriod
        };

        var draft = AssetDepreciationEngine.Calculate(book, new[] { asset });

        Assert.Equal(100m, draft.Lines[0].CalculatedAmount);
    }


    [Fact]
    public void FullPeriodProration_AppliesToDecliningBalanceMethods()
    {
        var asset = Asset("M-DECLINE", 12000m, new DateOnly(2026, 1, 1));
        asset = new DepreciationAssetNode
        {
            Code = asset.Code,
            Name = asset.Name,
            Cost = asset.Cost,
            PurchaseDate = asset.PurchaseDate,
            AvailableForUseDate = asset.AvailableForUseDate,
            Policy = new AssetDepreciationPolicy
            {
                Method = AssetDepreciationMethod.DecliningBalance,
                AnnualRate = 0.12m,
                UsefulLifeMonths = 120
            }
        };
        var book = Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 15)) with
        {
            Frequency = DepreciationPeriodFrequency.Monthly,
            ProrationConvention = DepreciationProrationConvention.FullPeriod
        };

        var draft = AssetDepreciationEngine.Calculate(book, new[] { asset });

        Assert.Equal(120m, draft.Lines[0].CalculatedAmount);
    }

    [Fact]
    public void DraftRevision_UsesSelectedDecimalPrecisionAndRoundingMode()
    {
        var asset = Asset("M-ROUND", 1000m, new DateOnly(2026, 1, 1));
        var book = Book(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31)) with
        {
            DecimalPlaces = 0,
            RoundingMode = MidpointRounding.ToZero
        };
        var line = AssetDepreciationEngine.Calculate(book, new[] { asset }).Lines[0];

        line.Revise(12.9m, "Approved rounding adjustment");

        Assert.Equal(12m, line.RevisedAmount);
        Assert.Equal(988m, line.ClosingBookValue);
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
