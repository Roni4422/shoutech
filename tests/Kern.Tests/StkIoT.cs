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
            "InvDocKind.StockIn => new Effects(false, false, true, false, false, false, 1)",
            repo);
        Assert.Contains(
            "InvDocKind.StockOut => new Effects(false, false, true, false, false, false, -1)",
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

    [Fact]
    public void LateCreatedGridsGetFullCentralContract()
    {
        // Residual 1: grids created after window open (tab
        // content, late dialogs) missed AttachTableGrid.
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("RegisterClassHandler(typeof(DataGrid)", baseWin);
        Assert.Contains("OnAnyGridLoaded", baseWin);
        Assert.Contains("_attachedGrids", baseWin);
        // Late columns re-run shape/fill, not only first attach.
        Assert.Contains("OnGridColumnsChanged", baseWin);
        Assert.Contains("QueueGridShape", baseWin);
    }

    [Fact]
    public void EmptyAreaMaterializesRealBlankRow()
    {
        // Residual 2: painted empty bands are not cells; the
        // click must open one real numbered blank line and
        // never edit the last filled row.
        var behavior = Read("app", "GrdTbB.cs");
        Assert.Contains("TryMaterializeBlankRow", behavior);
        Assert.Contains("IsEntrySchedule", behavior);
        Assert.Contains("Grid_GenericBlankLostFocus", behavior);
        Assert.DoesNotContain("SelectItem(grid, last, firstEditable)",
            behavior);
        // Painted bands follow the measured row height
        // (24 Arabic / 22 other at 11pt, dynamic with font).
        Assert.Contains("grid.MinRowHeight", behavior);
    }

    [Fact]
    public void ReturnsFirstCellSearchesByColumnSemantics()
    {
        // Residual 3: sales/purchase/POS returns bind
        // Code + Description + Unit; that Description is the
        // item name search, and the fill writes plain Code.
        var lookup = Read("app", "Views", "LookupSuggest.cs");
        Assert.Contains("siblings.Contains(\"Code\")", lookup);
        Assert.Contains("yield return (\"Code\", d.Code, true)", lookup);
        // Real class names, never file names, decide the
        // purchase-side fill and own-wiring exclusions.
        Assert.Contains("\"PurchaseReturnWin\"", lookup);
        Assert.DoesNotContain("\"PurRtW\"", lookup);
        Assert.DoesNotContain("\"PosReturnWin\"", lookup);
        // Sourced lines are found, never re-identified.
        Assert.Contains("IsSourcedLine", lookup);
        Assert.Contains("ActivateMatchingLine", lookup);

        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("siblings.Contains(\"Unit\")", baseWin);
    }

    [Fact]
    public void UnselectedTabsAreMeasuredCentrally()
    {
        // Residual 4: header fields on unselected tabs missed
        // the visual-only compact/proportion/scale passes.
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("FormTreeChildren", baseWin);
        Assert.Contains("LogicalTreeHelper.GetChildren(current)",
            baseWin);
        Assert.Contains("OnAnyTabSelected", baseWin);

        var scale = Read("app", "SvcApp", "UiScaleSvc.cs");
        Assert.Contains("LogicalTreeHelper.GetChildren(node)", scale);
        // 24 Arabic / 22 other at 11pt stays the central metric.
        Assert.Contains("ArabicFieldHeight = 24", scale);
        Assert.Contains("NonArabicFieldHeight = 22", scale);
    }

    [Fact]
    public void HeaderMenuSortsAndAdvanceOpensNextLine()
    {
        // Issue 40 re-audit: header right-click had add/remove/
        // reorder but no Sort ascending/descending, and Tab /
        // combo Enter / search-cell Enter past the last editable
        // cell dead-ended instead of opening the next line.
        var behavior = Read("app", "GrdTbB.cs");
        Assert.Contains("DataGrid.Context.SortAscending", behavior);
        Assert.Contains("DataGrid.Context.SortDescending", behavior);
        Assert.Contains("GridSortBehavior.SortBy", behavior);
        // Materialize is reachable from MoveToNextEditableCell,
        // not only from Navigate's Enter/Down.
        Assert.True(behavior.Split("TryMaterializeBlankRow(grid").Length > 3);
        // Entry schedules include Code+Description charges and
        // XxxName+XxxCode stem pairs (payroll component).
        Assert.Contains("stemPair", behavior);
        // Painted fill respects item-unit scrolling.
        Assert.Contains("GetCanContentScroll", behavior);

        var sort = Read("app", "SvcApp", "GridSortBehavior.cs");
        Assert.Contains("public static void SortBy", sort);
        Assert.Contains("public static bool CanSort", sort);
    }

    [Fact]
    public void GridIdentityStableAndUserOrderSurvives()
    {
        // Issue 40 re-audit: a late grid's persisted identity
        // depended on Loaded order, and the name-first shape
        // forced itself over the user's saved column order on
        // every reopen/tab switch.
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("StableGridOrdinal", baseWin);
        Assert.Contains("OrderedGrids", baseWin);
        Assert.DoesNotContain(
            "AttachTableGrid(grid, owner._attachedGrids.Count)", baseWin);
        Assert.Contains("HasSavedLayout(grid)", baseWin);
        // Template/combo name columns count centrally.
        Assert.Contains("GridSearchBehavior.ColumnPath(column)", baseWin);

        var layout = Read("app", "SvcApp", "GridLayoutBehavior.cs");
        Assert.Contains("public static bool HasSavedLayout", layout);
    }

    [Fact]
    public void WindowMinimumCannotDefeatScreenFitCap()
    {
        // Windows CI run 51842305687: the only failure was
        // MsgWin minimum 680x420 over the 684x384 cap. Root
        // cause fixed centrally, not by weakening the check:
        // BaseWin clamps declared minimums to the caps, MsgWin
        // declares a compliant minimum (its content scrolls),
        // and the harness scans bare assignments in any shape.
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("ScreenFitMinWidthCap = 684", baseWin);
        Assert.Contains("ScreenFitMinHeightCap = 384", baseWin);
        Assert.Contains("MinHeight = ScreenFitMinHeightCap", baseWin);

        var msgWin = Read("app", "Views", "MsgWin.cs");
        Assert.Contains("MinHeight = 380", msgWin);
        Assert.DoesNotContain("MinHeight = 420", msgWin);

        var harness = Read("tools", "verify_screenfit.py");
        Assert.Contains("bare_re", harness);
        Assert.Contains("CAP_W, CAP_H = 684, 384", harness);
    }
}
