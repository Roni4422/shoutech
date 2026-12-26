using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Opening inventory window (Man 2026-12-26): opening goods at
/// COST, stock only, NO journal voucher and no account field —
/// the inventory balance sits in the opening journal among every
/// account balance. Calm header (warehouse, date, number,
/// company currency, reference, branch, statement), default
/// columns item name,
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
        Assert.DoesNotContain("Invoice.OpeningAccount", win);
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
        // Price default is cost, never purchase/sale price.
        Assert.Contains("unitRow?.PriceCost", win);
        Assert.Contains("item.AvgCost", win);
    }

    [Fact]
    public void OpeningPostsStockOnlyAtCost()
    {
        var repo = Read("app", "SvcApp", "InvRepo.cs");
        // Stock only: no GL, no party ledger, no settlement.
        Assert.Contains(
            "InvDocKind.OpeningStock => new Effects(false, false, true, false, false, false)",
            repo);
        Assert.DoesNotContain("case InvDocKind.OpeningStock:", repo);
        // Legacy documents that carried a voucher still reverse it.
        Assert.Contains("reversal of OPN", repo);
        // Opening movement never rewrites the item card.
        var engine = Read("src", "Infra", "StkVlE.cs");
        Assert.Contains("\"OPN\"", engine);
        Assert.Contains("never rewrite any card price", engine);
        // Rollover: cards full, account cards without balances,
        // opening journal + opening goods in the new database.
        var ops = Read("src", "Infra", "OpsRp.cs");
        Assert.Contains("RolloverToNewDatabaseAsync", ops);
        Assert.Contains("RolloverKeepTables", ops);
        Assert.Contains("VACUUM INTO", ops);
        Assert.Contains("Opening journal voucher", ops);
        var win = Read("app", "Views", "RolloverWin.cs");
        Assert.Contains("Rollover.NewDb", win);
        Assert.Contains("SaveCompanyAsync", win);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
            Assert.Contains("\"NewDb\"",
                Read("app", "Resources", "Lang", lang + ".json"));
        Assert.Contains("تدوير البيانات إلى قاعدة بيانات جديدة",
            Read("app", "Resources", "Lang", "Ar.json"));
    }
}
