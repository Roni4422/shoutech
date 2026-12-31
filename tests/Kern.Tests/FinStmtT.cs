using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Issue 39: financial statements / analysis classification.
/// Hand-computed chart on SHIPPED numbering (21 equity, 22 current
/// liabilities, 23 non-current, 301 sales, 401 COGS, 501 rent):
///   Cash 131 (CASH, current)            closing  14300
///   Receivables 1201 (RECEIVABLE, curr) closing   2000
///   Inventory 1203 (INVENTORY, curr)    closing   1200
///   Buildings 1102 (FIXED, non-current) closing  20000
///   Accum. depreciation 1190 (non-curr) closing  -2000
///   Payables 2201 (PAYABLE, current)    closing  -4000
///   Long-term loan 2301 (LT, non-curr)  closing -10000
///   Capital 2101 (EQUITY)               closing -15000
///   Sales 301 (SALES_REVENUE)  move -7000, cum -7000
///   Other income 306           move  -500, cum  -500
///   COGS 401                   move  2800, cum  2800
///   Rent 501                   move   600, cum   600
///   Direct labor 408           move   900, cum   900
/// Assets 35500, liabilities 14000, equity book 15000, earnings
/// cum 7000+500-2800-600-900 = 3200, equity 18200,
/// balance check 35500-14000-18200 = 3300 (seed deliberately
/// unbalanced by the direct-labor capitalization gap; the check
/// must REPORT it, not hide it). Current assets 17500, current
/// liabilities 4000, sales 7000, gross 4200, net
/// 4200+500-600-900 = 3200: residual (uncapitalized) direct
/// labor is a period cost, so net income ties to the GL
/// earnings movement 3200 above instead of overstating it.
/// The old prefix rule read equity as 3xx (sales) and revenue as
/// 5xx (rent): these numbers fail under it by construction.
/// </summary>
public sealed class FinStmtT
{
    private static Dictionary<string, object?> Row(
        string code, string type, string role, string systemRole,
        string parent, decimal closing, decimal move = 0m,
        decimal cum = 0m, decimal opening = 0m,
        decimal prevClosing = 0m, decimal prevMove = 0m,
        decimal prevCum = 0m)
        => new(StringComparer.OrdinalIgnoreCase)
        {
            ["Code"] = code, ["AccountType"] = type,
            ["AccountRole"] = role, ["SystemRole"] = systemRole,
            ["ParentCode"] = parent,
            ["Opening"] = opening, ["Debit"] = move > 0 ? move : 0m,
            ["Credit"] = move < 0 ? -move : 0m, ["Closing"] = closing,
            ["PrevOpening"] = 0m,
            ["PrevDebit"] = prevMove > 0 ? prevMove : 0m,
            ["PrevCredit"] = prevMove < 0 ? -prevMove : 0m,
            ["PrevClosing"] = prevClosing,
            ["CumBalance"] = cum, ["PrevCumBalance"] = prevCum,
        };

    private static List<IReadOnlyDictionary<string, object?>> Chart()
        => new()
        {
            Row("131", "ASSET", "CASH", "SYSTEM_CLASS_CURRENT_ASSET",
                "13", 14300m, prevClosing: 10000m),
            Row("1201", "ASSET", "RECEIVABLE",
                "SYSTEM_CLASS_CURRENT_ASSET", "12", 2000m),
            Row("1203", "ASSET", "INVENTORY",
                "SYSTEM_CLASS_CURRENT_ASSET", "12", 1200m,
                opening: 4000m),
            Row("1102", "ASSET", "FIXED_ASSETS",
                "SYSTEM_CLASS_NON_CURRENT_ASSET", "11", 20000m),
            Row("1190", "ASSET", "ACCUMULATED_DEPRECIATION",
                "SYSTEM_CLASS_NON_CURRENT_ASSET", "11", -2000m),
            Row("2201", "LIABILITY", "PAYABLE",
                "SYSTEM_CLASS_CURRENT_LIABILITY", "22", -4000m),
            Row("2301", "LIABILITY", "LONG_TERM_LIABILITY",
                "SYSTEM_CLASS_NON_CURRENT_LIABILITY", "23", -10000m),
            Row("2101", "EQUITY", "", "", "21", -15000m),
            Row("301", "REVENUE", "SALES_REVENUE", "", "3", -7000m,
                move: -7000m, cum: -7000m,
                prevMove: -3000m, prevCum: -3000m),
            Row("306", "REVENUE", "OTHER_INCOME", "", "3", -500m,
                move: -500m, cum: -500m),
            Row("401", "EXPENSE", "COGS", "", "4", 2800m,
                move: 2800m, cum: 2800m,
                prevMove: 1200m, prevCum: 1200m),
            Row("501", "EXPENSE", "", "", "5", 600m,
                move: 600m, cum: 600m),
            Row("408", "EXPENSE", "DIRECT_LABOR", "", "4", 900m,
                move: 900m, cum: 900m),
        };

    [Fact]
    public void AggregatesUseTypeAndRoleNotPrefix()
    {
        var a = FinClass.Aggregate(Chart());
        Assert.Equal(35500m, a.Assets);
        Assert.Equal(14000m, a.Liabilities);
        Assert.Equal(15000m, a.EquityBook);
        Assert.Equal(3200m, a.EarningsCum);
        Assert.Equal(18200m, a.Equity);
        Assert.Equal(3300m, a.BalanceCheck);
        Assert.Equal(17500m, a.CurrentAssets);
        Assert.Equal(4000m, a.CurrentLiabilities);
        Assert.Equal(18000m, a.FixedAssets);
        Assert.Equal(10000m, a.NonCurrentLiabilities);
        Assert.Equal(14300m, a.Cash);
        Assert.Equal(2000m, a.Receivables);
        Assert.Equal(4000m, a.Payables);
        Assert.Equal(1200m, a.Inventory);
        Assert.Equal(7000m, a.Sales);
        Assert.Equal(500m, a.OtherIncome);
        Assert.Equal(7500m, a.Revenue);
        Assert.Equal(2800m, a.CostOfSales);
        Assert.Equal(4200m, a.GrossProfit);
        Assert.Equal(1500m, a.OperatingExpenses);
        Assert.Equal(900m, a.DirectLabor);
        Assert.Equal(3200m, a.NetIncome);
        Assert.Equal(a.EarningsCum, a.NetIncome);
        Assert.True(a.HasCash && a.HasReceivables && a.HasPayables
            && a.HasInventory && a.HasCogs);
    }

    [Fact]
    public void AverageBalancesUseOpeningAndClosing()
    {
        // Opening: inventory 4000 only. Assets (4000+35500)/2,
        // receivables (0+2000)/2, payables (0+4000)/2, inventory
        // (4000+1200)/2, equity (0+18200)/2 (issue 39 ratios).
        var a = FinClass.Aggregate(Chart());
        Assert.Equal(19750m, a.AvgAssets);
        Assert.Equal(9100m, a.AvgEquity);
        Assert.Equal(1000m, a.AvgReceivables);
        Assert.Equal(2000m, a.AvgPayables);
        Assert.Equal(2600m, a.AvgInventory);
    }

    [Fact]
    public void PreviousPeriodAggregates()
    {
        var prev = FinClass.Aggregate(Chart(), previous: true);
        Assert.Equal(3000m, prev.Sales);
        Assert.Equal(1200m, prev.CostOfSales);
        Assert.Equal(1800m, prev.GrossProfit);
        Assert.Equal(1800m, prev.EarningsCum);
    }

    [Fact]
    public void UnmappedSplitAndRolesYieldNullNotGuess()
    {
        var rows = Chart();
        // Strip every system role and the fixed/long-term roles:
        // the current split becomes unknowable and must be null.
        foreach (var r in rows)
        {
            var d = (Dictionary<string, object?>)r;
            d["SystemRole"] = string.Empty;
            if ((string)d["AccountRole"]! is "FIXED_ASSETS"
                or "ACCUMULATED_DEPRECIATION" or "LONG_TERM_LIABILITY")
                d["AccountRole"] = string.Empty;
        }
        var a = FinClass.Aggregate(rows);
        Assert.Null(a.CurrentAssets);
        Assert.Null(a.CurrentLiabilities);
        // Totals still tie by type alone.
        Assert.Equal(35500m, a.Assets);
        Assert.Equal(14000m, a.Liabilities);
    }

    [Fact]
    public void RenamedRenumberedAccountsKeepClassification()
    {
        // Same roles/types, alien codes: identical aggregates.
        var rows = Chart();
        var i = 0;
        foreach (var r in rows)
            ((Dictionary<string, object?>)r)["Code"] = "X" + (++i);
        var a = FinClass.Aggregate(rows);
        Assert.Equal(35500m, a.Assets);
        Assert.Equal(7000m, a.Sales);
        Assert.Equal(3200m, a.NetIncome);
        Assert.Equal(a.EarningsCum, a.NetIncome);
        Assert.Equal(17500m, a.CurrentAssets);
    }

    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
               && !File.Exists(Path.Combine(dir.FullName,
                   "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(
            new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    [Fact]
    public void NoPrefixOrNameGuessesRemain()
    {
        var fin = Read("app", "Views", "FinAnW.cs");
        Assert.DoesNotContain("StartsWith(prefix)", fin,
            StringComparison.Ordinal);
        Assert.DoesNotContain("NameEn(r).Contains", fin,
            StringComparison.Ordinal);
        Assert.Contains("FinClass.Aggregate", fin,
            StringComparison.Ordinal);
        Assert.Contains("FinalAccountsAsync", fin,
            StringComparison.Ordinal);
        Assert.Contains("FinancialAnalysisView", fin,
            StringComparison.Ordinal);
        Assert.Contains("ExportExcel", fin, StringComparison.Ordinal);

        var clo = Read("app", "Views", "CloAcW.cs");
        var start = clo.IndexOf("class FinalStmtWin",
            StringComparison.Ordinal);
        var end = clo.IndexOf("class BalSheetWin",
            StringComparison.Ordinal);
        var seg = clo[start..end];
        Assert.DoesNotContain("Named(a,", seg, StringComparison.Ordinal);
        Assert.DoesNotContain("AncestorNamed", seg,
            StringComparison.Ordinal);
        Assert.Contains("FinancialStatementsView", seg,
            StringComparison.Ordinal);
        Assert.Contains("FinClass.", seg, StringComparison.Ordinal);

        var nav = Read("app", "SvcApp", "RptNav.cs");
        Assert.Contains("OpenFinalStatement", nav,
            StringComparison.Ordinal);
        Assert.Contains("OpenFinancialAnalysis", nav,
            StringComparison.Ordinal);

        var company = Read("app", "SvcApp", "Company.cs");
        Assert.Contains("account_role, system_role", company,
            StringComparison.Ordinal);
        Assert.Contains("CanonicalAccountRole", company,
            StringComparison.Ordinal);
    }

    [Fact]
    public void KeysExistInFourLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[]
                     {
                         "\"CurrentAssets\"", "\"CurrentLiabilities\"",
                         "\"BalanceCheck\"", "\"MissingClassification\"",
                         "\"PermissionDenied\""
                     })
                Assert.Contains(key, json, StringComparison.Ordinal);
            Assert.DoesNotContain("code prefix: 1 assets", json,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SensitiveReportsArePermissionGated()
    {
        var clo = Read("app", "Views", "CloAcW.cs");
        // Trial balance + account balances, ledger/statement,
        // final statements and cash flow each gate their load, so
        // preview/print/filtered export stay empty when denied.
        Assert.Contains("TrialBalanceView", clo,
            StringComparison.Ordinal);
        Assert.Contains("LedgerView", clo, StringComparison.Ordinal);
        Assert.Contains("FinancialStatementsView", clo,
            StringComparison.Ordinal);
        var rptBase = Read("app", "Views", "RptBase.cs");
        Assert.Contains("DeniedIfNoPermission", rptBase,
            StringComparison.Ordinal);
        Assert.Contains("_grid.IsReadOnly = true", rptBase,
            StringComparison.Ordinal);
    }

    [Fact]
    public void CashFlowAllocatesEveryCounterpartAndReconciles()
    {
        var rpt = Read("app", "SvcApp", "Rpt.cs");
        var start = rpt.IndexOf("CashFlowSectionsAsync",
            StringComparison.Ordinal);
        var end = rpt.IndexOf("CashPositionAsync",
            StringComparison.Ordinal);
        var seg = rpt[start..end];
        // Exact allocation: negative counterpart amount per
        // section, only entries touching cash/bank; the old
        // first-counterpart-line rule must not return.
        Assert.Contains("SUM(-(COALESCE(l.base_debit", seg,
            StringComparison.Ordinal);
        Assert.Contains("EXISTS", seg, StringComparison.Ordinal);
        Assert.DoesNotContain("ORDER BY lx.line_number LIMIT 1", seg,
            StringComparison.Ordinal);

        var clo = Read("app", "Views", "CloAcW.cs");
        Assert.Contains("net - (closing - opening)", clo,
            StringComparison.Ordinal);
        Assert.Contains("prevOpening", clo, StringComparison.Ordinal);
    }

    [Fact]
    public void ClassificationBackfillMigrationShipsBothEngines()
    {
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var sql = Read("dba", "mig", provider, "acc.sql");
            Assert.Contains(
                "216_financial_classification_backfill.sql", sql,
                StringComparison.Ordinal);
            Assert.Contains("SYSTEM_CLASS_CURRENT_ASSET", sql,
                StringComparison.Ordinal);
            Assert.Contains("'DIRECT_LABOR'", sql,
                StringComparison.Ordinal);
        }
        var manifest = Read("dba", "mig", "checksums.json");
        Assert.Contains("216_financial_classification_backfill.sql",
            manifest, StringComparison.Ordinal);
    }
}
