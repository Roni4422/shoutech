using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Exchange-rate-differences window guards (Man 2026-12-25): the
/// separate window is deleted — ribbon button, route, window class,
/// report query and its labels in all four languages — because the
/// general ledger itself shows the currency differences actually
/// recorded. The ledger (account statement) therefore carries a
/// "Currency differences only" check that restricts lines to the FX
/// gain/loss accounts with the account code optional, while currency
/// data, rates and FX posting stay untouched.
/// </summary>
public sealed class FxDiffT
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
    public void WindowRibbonRouteAndQueryAreGone()
    {
        Assert.DoesNotContain("Accounts.ExchangeRateDifferences",
            Read("app", "Views", "MWin.xaml"));
        Assert.DoesNotContain("ExchangeDiffWin",
            Read("app", "SvcApp", "RibbonNav.cs"));
        Assert.DoesNotContain("class ExchangeDiffWin",
            Read("app", "Views", "CloAcW.cs"));
        Assert.DoesNotContain("ExchangeRateDifferencesAsync",
            Read("app", "SvcApp", "Rpt.cs"));
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            Assert.DoesNotContain("ExchangeRateDifferences",
                Read("app", "Resources", "Lang", lang + ".json"));
            Assert.DoesNotContain("ExchangeRateDifferences",
                Read("app", "Resources", "COA", "Lang", lang + ".json"));
            Assert.Contains("CurrencyDifferencesOnly",
                Read("app", "Resources", "Lang", lang + ".json"));
        }
    }

    [Fact]
    public void LedgerFiltersRecordedCurrencyDifferences()
    {
        var win = Read("app", "Views", "CloAcW.cs");
        Assert.Contains("\"FxOnly\"", win);
        Assert.Contains("Reports.Filter.CurrencyDifferencesOnly", win);
        Assert.Contains("RptFltKind.Check", win);

        var rpt = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("currencyDifferencesOnly", rpt);
        Assert.Contains("'FX_LOSSES', 'FX_GAINS'", rpt);
        // Account code optional only under the FX check.
        Assert.Contains("($fx = 1 AND $account = '')", rpt);
    }
}
