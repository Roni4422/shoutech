using System;
using System.Linq;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Accounts Analysis guards (Man 2026-12-25): every
/// analysis window in the Accounts tab carries rich purpose
/// filters in side-by-side sections, full columns, and
/// Preview/Print/Close; no More, no New/Edit/Delete/Cancel on
/// reports. Dormant follows Al-Ameen Inactive Accounts
/// (balanced/empty checkboxes), aging follows ERPNext AR /
/// Odoo Aged Receivable, ratios follow Odoo Executive Summary
/// plus the standard set with previous-period comparison.</summary>
public sealed class AcctAnT
{
    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    private static string Segment(string code, string start, string end)
    {
        var i = code.IndexOf(start, StringComparison.Ordinal);
        Assert.True(i >= 0, start);
        var j = code.IndexOf(end, i, StringComparison.Ordinal);
        Assert.True(j > i, end);
        return code[i..j];
    }

    [Fact]
    public void DormantHasAlAmeenConditions()
    {
        var seg = Segment(Read("app", "Views", "MatMoveWin.cs"),
            "class DormantWin", "class ExpiredWin");
        foreach (var key in new[]
                 {
                     "AcctAn.BalancedAccounts", "AcctAn.EmptyAccounts",
                     "AcctAn.ActiveOnly", "AcctAn.PostableOnly",
                     "AcctAn.DaysDormant", "Reports.CcRpt.Scope",
                 })
            Assert.Contains(key, seg, StringComparison.Ordinal);
    }

    [Fact]
    public void AgingAndCollectionAreRich()
    {
        var code = Read("app", "Views", "SupAgingWin.cs");
        var aging = Segment(code, "class CustAgingWin", "class CustBalWin");
        Assert.Contains("AcctAn.OverdueOnly", aging, StringComparison.Ordinal);
        Assert.Contains("PartyAgingAsync(customers: true, asOf", aging, StringComparison.Ordinal);
        var coll = Segment(code, "class CollectionRatesWin", "class CustAgingWin");
        Assert.Contains("CollectionRatesAsync(from, to", coll, StringComparison.Ordinal);
        Assert.Contains("AcctAn.LastPayment", coll, StringComparison.Ordinal);
    }

    [Fact]
    public void ComparisonDiffIsCurrentMinusPrevious()
    {
        var seg = Segment(Read("app", "Views", "CloAcW.cs"),
            "class AccCompareWin", "class AccMoveChartWin");
        Assert.Contains("var diff = b1 - b2;", seg, StringComparison.Ordinal);
        Assert.Contains("AcctAn.ChangedOnly", seg, StringComparison.Ordinal);
    }

    [Fact]
    public void FinancialAnalysisHasPreviewPrintAndCompare()
    {
        var code = Read("app", "Views", "FinAnW.cs");
        Assert.Contains("Common.Preview", code, StringComparison.Ordinal);
        Assert.Contains("Common.Print", code, StringComparison.Ordinal);
        Assert.Contains("AcctAn.ComparePrev", code, StringComparison.Ordinal);
        Assert.Contains("AcctAn.QuickRatio", code, StringComparison.Ordinal);
        Assert.Contains("AcctAn.Roe", code, StringComparison.Ordinal);
    }

    [Fact]
    public void PayRecAndAiHaveFiltersAndPrint()
    {
        var pay = Read("app", "Views", "PayRecWin.cs");
        Assert.Contains("AcctAn.PartySearch", pay, StringComparison.Ordinal);
        Assert.Contains("Common.Preview", pay, StringComparison.Ordinal);
        var ai = Read("app", "Views", "AiWin.cs");
        Assert.Contains("Common.Preview", ai, StringComparison.Ordinal);
        Assert.Contains("Common.Print", ai, StringComparison.Ordinal);
    }

    [Fact]
    public void AcctAnKeysExistInFourLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"AcctAn\"", json, StringComparison.Ordinal);
            Assert.Contains("\"BalancedAccounts\"", json, StringComparison.Ordinal);
            Assert.Contains("\"QuickRatio\"", json, StringComparison.Ordinal);
        }
    }
}
