using System.Collections.Generic;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class FinStmtT
{
    private static IReadOnlyDictionary<string, object?> Row(
        string type, string line, decimal amount, string role = "")
        => new Dictionary<string, object?>
        {
            ["Type"] = type,
            ["LineCode"] = line,
            ["Amount"] = amount,
            ["SystemRole"] = role
        };

    [Fact]
    public void Ifrs18Subtotals_ReconcileAcrossCategories_AndExposeUnmappedBalances()
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>
        {
            Row("REVENUE", "REVENUE", 1000m),
            Row("EXPENSE", "COST_OF_SALES", 400m),
            Row("EXPENSE", "OPERATING", 250m),
            Row("REVENUE", "INVESTING", 20m),
            Row("EXPENSE", "FINANCING", 10m),
            Row("EXPENSE", "INCOME_TAX", 70m),
            Row("REVENUE", "DISCONTINUED_OPERATIONS", 5m),
            Row("EXPENSE", "UNMAPPED", 99m)
        };

        var totals = RptQuery.CalculateIncomeStatementTotals(rows);

        Assert.Equal(1000m, totals.Revenue);
        Assert.Equal(600m, totals.GrossProfit);
        Assert.Equal(350m, totals.OperatingProfit);
        Assert.Equal(370m, totals.ProfitBeforeFinancingAndIncomeTax);
        Assert.Equal(360m, totals.ProfitBeforeTax);
        Assert.Equal(295m, totals.ProfitForPeriod);
        Assert.Equal(99m, totals.UnmappedExpenses);
    }

    [Fact]
    public void ProfitLossClassification_IsIncompleteWhenRevenueOrExpensesAreUnmapped()
    {
        var unmappedRevenue = RptQuery.CalculateIncomeStatementTotals(new List<IReadOnlyDictionary<string, object?>>
        {
            Row("REVENUE", "UNMAPPED", 25m)
        });
        var unmappedExpenses = RptQuery.CalculateIncomeStatementTotals(new List<IReadOnlyDictionary<string, object?>>
        {
            Row("EXPENSE", "UNMAPPED", 15m)
        });

        Assert.False(RptQuery.HasCompleteProfitAndLossClassification(unmappedRevenue));
        Assert.False(RptQuery.HasCompleteProfitAndLossClassification(unmappedExpenses));
    }

    [Fact]
    public void ExpenseClassification_IsIncompleteWhenNonZeroExpenseIsUnmapped()
    {
        var totals = RptQuery.CalculateIncomeStatementTotals(new List<IReadOnlyDictionary<string, object?>>
        {
            Row("EXPENSE", "UNMAPPED", 12m)
        });

        Assert.False(RptQuery.HasCompleteExpenseClassification(totals));
    }

    [Fact]
    public void ExpenseClassification_IsCompleteWhenUnmappedExpensesAreZero()
    {
        var totals = RptQuery.CalculateIncomeStatementTotals(new List<IReadOnlyDictionary<string, object?>>
        {
            Row("REVENUE", "REVENUE", 100m),
            Row("EXPENSE", "OPERATING", 40m),
            Row("EXPENSE", "UNMAPPED", 0m)
        });

        Assert.True(RptQuery.HasCompleteExpenseClassification(totals));
    }

    [Fact]
    public void ProfitLossClassification_IsCompleteWhenUnmappedBalancesAreZero()
    {
        var totals = RptQuery.CalculateIncomeStatementTotals(new List<IReadOnlyDictionary<string, object?>>
        {
            Row("REVENUE", "REVENUE", 100m),
            Row("EXPENSE", "OPERATING", 40m),
            Row("EXPENSE", "UNMAPPED", 0m)
        });

        Assert.True(RptQuery.HasCompleteProfitAndLossClassification(totals));
    }

    [Fact]
    public void FixedAssetDisposalGain_IsOperatingCategoryButNeverRevenue()
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>
        {
            Row("REVENUE", "REVENUE", 1000m),
            Row("REVENUE", "OPERATING", 250m, "ASSET_DISPOSAL_GAIN"),
            Row("EXPENSE", "OPERATING", 40m, "ASSET_DISPOSAL_LOSS")
        };

        var totals = RptQuery.CalculateIncomeStatementTotals(rows);

        Assert.Equal(1000m, totals.Revenue);
        Assert.Equal(250m, totals.OperatingIncome);
        Assert.Equal(40m, totals.OperatingExpenses);
        Assert.Equal(1210m, totals.OperatingProfit);
        Assert.Equal(0m, totals.UnmappedRevenue);
    }

    [Fact]
    public void Ifrs18CostOfSales_UsesExplicitPerpetualCostRole_NotNetPurchases()
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>
        {
            Row("REVENUE", "REVENUE", 1000m),
            Row("EXPENSE", "UNMAPPED", 300m, "SYSTEM_CLASS_COST_OF_SALES"),
            Row("EXPENSE", "PURCHASES", 500m),
            Row("REVENUE", "PURCHASES", 20m),
            Row("EXPENSE", "UNMAPPED", 500m, "SYSTEM_ROOT_NET_PURCHASES")
        };

        var totals = RptQuery.CalculateIncomeStatementTotals(rows);

        Assert.Equal(300m, totals.CostOfSales);
        Assert.Equal(480m, totals.NetPurchases);
        Assert.Equal(700m, totals.GrossProfit);
        Assert.Equal(500m, totals.UnmappedExpenses);
    }
}
