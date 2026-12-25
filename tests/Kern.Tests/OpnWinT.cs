using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Opening inventory window (Man 2026-12-25): entering items
/// treated like purchases — a journal voucher is issued and the
/// items post into the warehouse with their classes. Calm header
/// (warehouse, date, number, company currency, opening account,
/// reference, branch, statement), default columns item name,
/// unit, quantity, unit price, line total, code, barcode, class,
/// and the table fills the whole window width.
/// </summary>
public sealed class OpnWinT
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
    public void OpeningHeaderColumnsCurrencyAndGridFill()
    {
        var win = Read("app", "Views", "InvoiceWin.cs");
        Assert.Contains("BuildOpeningHeaderPanel", win);
        Assert.Contains("Invoice.OpeningAccount", win);
        // Company currency first: SAR must not show when the
        // company currency is KWD.
        Assert.Contains("SELECT currency_code FROM companies", win);
        Assert.Contains("CurrencyCode = CompanyCurrencyCode()", win);
        // The grid fills the window width, item name takes the rest.
        Assert.Contains("LastChildFill = true", win);
        Assert.Contains("DataGridLengthUnitType.Star", win);
        Assert.DoesNotContain("DockPanel.SetDock(_grid", win);
        // Default columns in Man's order, class visible.
        Assert.Contains("_priceColumn.DisplayIndex = 3", win);
        Assert.Contains("_lineTotalColumn.DisplayIndex = 4", win);
        Assert.Contains("_codeColumn.DisplayIndex = 5", win);
        Assert.Contains("_barcodeColumn.DisplayIndex = 6", win);
        Assert.Contains("_infoColumns[0].Visibility = Visibility.Visible", win);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
            Assert.Contains("\"OpeningAccount\"",
                Read("app", "Resources", "Lang", lang + ".json"));
        Assert.Contains("حساب بضاعة أول المدة",
            Read("app", "Resources", "Lang", "Ar.json"));
    }

    [Fact]
    public void OpeningPostsLikePurchasesWithVoucher()
    {
        var repo = Read("app", "SvcApp", "InvRepo.cs");
        // GL effect on, party ledger / settlement / tax off.
        Assert.Contains(
            "InvDocKind.OpeningStock => new Effects(true, false, true, false, false, false)",
            repo);
        Assert.Contains("case InvDocKind.OpeningStock:", repo);
        Assert.Contains("ResolveOpeningBalanceEquity", repo);
        // Reversal reverses the voucher too.
        Assert.Contains("reversal of OPN", repo);
    }
}
