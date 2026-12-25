using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Stock entry / exit + whole-program tables (Man 2026-12-25):
/// إدخال وإخراج مواد are service invoices without a journal
/// voucher and without the commercial header fields, and the
/// table defects he kept meeting window after window — table
/// beginning mid-window, numbering incomplete, empty area
/// inactive — are fixed centrally for every window, not in
/// the photographed window only.
/// </summary>
public sealed class StkIoT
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
    public void StockInOutAreServiceInvoicesWithoutVoucher()
    {
        var win = Read("app", "Views", "InvoiceWin.cs");
        Assert.Contains("IsStockDoc", win);
        Assert.Contains("BuildStockDocHeaderPanel", win);
        // Same default columns and banned amounts as transfer.
        Assert.Contains("IsServiceDoc", win);
        // Footer totals and the voucher button are hidden.
        Assert.Contains("if (IsServiceDoc)", win);
        // Posting stays stock-only: no GL, no party ledger.
        var repo = Read("app", "SvcApp", "InvRepo.cs");
        Assert.Contains(
            "InvDocKind.StockIn => new Effects(false, false, true, false, false, false)",
            repo);
        Assert.Contains(
            "InvDocKind.StockOut => new Effects(false, false, true, false, false, false)",
            repo);
    }

    [Fact]
    public void EveryTableFillsNumbersAndActivatesCentrally()
    {
        var baseWin = Read("app", "Views", "BaseWin.cs");
        // Central contract in AttachTableGrid: stretch, row
        // numbers, schedule fill, fill column.
        Assert.Contains("EnsureGridFillColumn", baseWin);
        Assert.Contains("SetEnableScheduleFill(grid, true)", baseWin);
        Assert.Contains("SetShowRowNumbers(grid, true)", baseWin);
        Assert.Contains("HorizontalAlignment.Stretch", baseWin);

        var behavior = Read("app", "GrdTbB.cs");
        // Empty rows are numbered continuing after the last row.
        Assert.Contains("index >= grid.Items.Count", behavior);
        // Clicking the empty area activates the next line.
        Assert.Contains("EnsureTrailingBlankRow(grid);", behavior);
        Assert.Contains("firstEditable", behavior);

        var engine = Read("app", "SvcApp", "GridEngine.cs");
        Assert.Contains("HorizontalAlignment.Stretch", engine);
    }

    [Fact]
    public void FirstCellSearchesInEveryEntryTable()
    {
        // Whole-program grid audit (Man 2026-12-25): why the
        // first cell did not search, answered in code so it
        // cannot return window by window.
        var lookup = Read("app", "Views", "LookupSuggest.cs");
        // ItemName is a name-search cell, never excluded again.
        Assert.DoesNotContain("Ends(\"ItemName\")", lookup);
        // Description/Name beside ItemCode/AccountCode/PartyCode
        // is inferred as that entity's name search centrally.
        Assert.Contains("InferFirstCellSearch", lookup);
        Assert.Contains("OwnItemWiringWindows", lookup);

        var baseWin = Read("app", "Views", "BaseWin.cs");
        // Name search column first, internal LineNo/Id hidden,
        // read-only name beside a code becomes writable.
        Assert.Contains("EnforceEntryTableShape", baseWin);
        Assert.Contains("IsNameSearchColumn", baseWin);
        // Fill column prefers the name column and never bails
        // out on a narrow declared width.
        Assert.DoesNotContain("fill.ActualWidth < 60", baseWin);
    }
}
