using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>All-reports audit guards (Man 2026-12-25): every
/// report shows only Preview/Print/Close, rich common filters
/// really filter, header filtering is family-wide, and totals
/// never sum percents/averages/prices. Source-level guards: WPF
/// cannot run on this host, so the central wiring is pinned.</summary>
public sealed class RptAuditT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    [Fact]
    public void ReportButtonsArePreviewPrintCloseOnly()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("toolbar.Children.Add(_preview);", rpt);
        Assert.Contains("toolbar.Children.Add(_print);", rpt);
        Assert.Contains("toolbar.Children.Add(_close);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_refresh);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_columns);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_export);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_search);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_options);", rpt);
        Assert.DoesNotContain("heading.Children.Add(_refresh);", rpt);
        // Secondary commands live on grid right-click.
        Assert.Contains("Command(\"Common.Refresh\"", rpt);
        Assert.Contains("Command(\"Common.Columns\"", rpt);
        Assert.Contains("Command(\"Common.Export\"", rpt);
        Assert.Contains("Command(\"Reports.Options\"", rpt);

        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains(
            "internal static readonly string[] ReportButtonVerbs =\n        { \"Preview\", \"Print\", \"Close\" };",
            baseWin);
        Assert.DoesNotContain("topBar.Children.Add(topRefresh);", baseWin);
    }

    [Fact]
    public void CommonFiltersAreRichAndReal()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        foreach (var key in new[]
                 {
                     "CmnSearch", "CmnUnit", "CmnPriceFrom", "CmnQtyFrom",
                     "CmnAmountFrom", "CmnAmountTo", "CmnDateFrom",
                     "CmnDateTo", "CmnStagnantDays", "CmnNonZeroOnly",
                     "CmnShowTotals", "CmnSrcPurchases", "CmnSrcSales",
                     "CmnSrcReturns", "CmnSrcStockIn", "CmnSrcStockOut"
                 })
            Assert.Contains($"\"{key}\"", rpt);
        // Changing a check/choice/date re-queries without a
        // visible Refresh button.
        Assert.Contains("check.Click +=", rpt);
        Assert.Contains("choice.SelectionChanged +=", rpt);
        Assert.Contains("picker.SelectedDateChanged +=", rpt);
        // Header filtering is the whole family, not one window.
        Assert.Contains("HeaderFiltersEnabled => true;", rpt);
    }

    [Fact]
    public void TotalsNeverSumPercentsAveragesOrPrices()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("IsSummableColumn", rpt);
        Assert.Contains("col.Type != RptColType.Percent", rpt);
        Assert.Contains("\"Avg\"", rpt);
        Assert.Contains("\"Price\"", rpt);
        Assert.Contains("\"Rate\"", rpt);
    }

    [Fact]
    public void FinancialStatementsComparePreviousPeriod()
    {
        var clo = Read("app", "Views", "CloAcW.cs");
        Assert.Contains("Reports.Filter.ComparePrevious", clo);
        Assert.Contains("\"PrevAmount\"", clo);
        Assert.Contains("\"ChangePct\"", clo);
        Assert.Contains("\"SharePct\"", clo);
        // Section labels resolve dynamically from the section name
        // the query returns (Assets/Revenue/... in Reports.Section).
        Assert.Contains("Reports.Section.\" + name", clo);
    }

    [Fact]
    public void NewKeysExistInFourLanguages()
    {
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[]
                     {
                         "\"AmountFrom\"", "\"AmountTo\"", "\"NonZeroOnly\"",
                         "\"ShowTotals\"", "\"ComparePrevious\"",
                         "\"PrevAmount\"", "\"AvgAmount\"", "\"LastDate\"",
                         "\"Operating\"", "\"Investing\"", "\"Financing\""
                     })
                Assert.Contains(key, json);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}
