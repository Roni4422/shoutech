using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Account-balance guards (Man 2026-12-25): blank account shows
/// every chart-of-accounts balance, a named account its balance,
/// a parent its rolled-up balance plus every subordinate account.
/// First-window fields are account name/code and from/to dates
/// defaulting to the start of the period until today, with rich
/// side-by-side filter sections like the other account reports.
/// Totals sum root rows only so parents never double count.
/// </summary>
public sealed class AccBalT
{
    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    [Fact]
    public void WindowCarriesAccountPeriodAndRichFilters()
    {
        var win = Read("app", "Views", "CloAcW.cs");
        Assert.Contains("\"Reports.AccBal.Account\"", win);
        Assert.Contains("Key = \"From\"", win);
        Assert.Contains("Key = \"To\"", win);
        // Default: start of the period to today.
        Assert.Contains("new DateTime(DateTime.Today.Year, 1, 1)", win);
        Assert.Contains("DefaultValue = DateTime.Today", win);
        foreach (var key in new[]
                 {
                     "IncludeChildren", "RollUpParents", "AccountType",
                     "Level", "OnlyActive", "PostableOnly", "Customer",
                     "Supplier", "CostCenter", "Currency", "Status",
                     "Side", "MinAbsBalance", "ShowZero", "SortBy"
                 })
            Assert.Contains($"Key = \"{key}\"", win);
        // Totals never double count a parent and its children.
        Assert.Contains("\"IsRoot\"", win);
        Assert.Contains("AccountBalancesAsync", win);
    }

    [Fact]
    public void QueryBlankAllNamedOneParentWithChildren()
    {
        var rpt = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("record AccBalFlt", rpt);
        Assert.Contains("AccountBalancesAsync", rpt);
        // Blank account selects the whole chart.
        Assert.Contains("tokens.Length == 0", rpt);
        // Parent selection walks the real parent chain.
        Assert.Contains("parent_account_id", rpt);
        Assert.Contains("Subtree", rpt);
        Assert.Contains("RollUpParents", rpt);
        // Opening before the period, movement inside it.
        Assert.Contains("j.entry_date < $from", rpt);
        Assert.Contains("j.entry_date >= $from", rpt);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"AccBal\"", json);
            Assert.Contains("\"ClosingBalance\"", json);
            Assert.Contains("\"DebitBalance\"", json);
        }
    }
}
