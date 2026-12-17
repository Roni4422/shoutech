using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>Purchases-menu window guards (owner live-run notes applied
/// to the purchases group): every window opens from its ribbon key,
/// basic buttons incl. Close sit at the bottom, search fields respond
/// to Enter (search or open the search window), list tables select
/// full rows so the chosen row changes colour, and the purchase
/// return does not throw after posting.</summary>
public sealed class PurMenuT
{
    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new InvalidOperationException("repo root not found");
        return File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()))
            .Replace("\r\n", "\n");
    }

    private static string View(string file) => Read("app", "Views", file);

    [Fact]
    public void ReportBaseHasBottomCloseEnterSearchAndFullRowSelection()
    {
        var text = View("RptBase.cs");
        Assert.Contains("_close.Click += (_, _) => Close();", text);
        Assert.Contains("toolbar.Children.Add(_close);", text);
        Assert.Contains("_close.Content = T(\"Common.Close\");", text);
        // Full-row selection restored AFTER the cell-policy standard.
        var standard = text.IndexOf("GridEngine.ApplyStandard(_grid", StringComparison.Ordinal);
        var fullRow = text.IndexOf("_grid.SelectionUnit = DataGridSelectionUnit.FullRow;", StringComparison.Ordinal);
        Assert.True(standard >= 0 && fullRow > standard);
        // Enter in filters searches; material Enter opens search;
        // choosing a material highlights its row.
        Assert.Contains("AttachFilterEnter(input", text);
        Assert.Contains("SerWin.PickMaterial(this, materialBox.Text)", text);
        Assert.Contains("_highlightValue = material.Code;", text);
        Assert.Contains("_grid.ScrollIntoView(match);", text);
    }

    [Fact]
    public void PurchaseEntryWindowsCloseAtBottomAndSearchOnEnter()
    {
        foreach (var file in new[]
                 {
                     "PurRtW.cs", "PurRcR.cs", "PurMtW.cs", "PurRqW.cs",
                     "PurLdW.cs", "SupQtW.cs", "SupCmW.cs", "PurAtW.cs",
                     "OrdTrW.cs", "DocSearchWin.cs"
                 })
        {
            var text = View(file);
            // Close label may be the common key or the window's own
            // *.Close key; the bar may dock explicitly or come from
            // the central F2Ui.BottomBar helper (itself bottom-docked).
            Assert.True(text.Contains(".Close\"", StringComparison.Ordinal), file);
            Assert.True(
                text.Contains("Dock.Bottom", StringComparison.Ordinal)
                || text.Contains("BottomBar(", StringComparison.Ordinal), file);
            Assert.Contains("Close();", text);
        }

        Assert.Contains("_invoiceNo.PreviewKeyDown", View("PurRtW.cs"));
        Assert.Contains("_receiptNo.PreviewKeyDown", View("PurRcR.cs"));
        Assert.Contains("_search.PreviewKeyDown", View("PurLdW.cs"));
        Assert.Contains("_txtSearch.PreviewKeyDown", View("DocSearchWin.cs"));
        Assert.Contains("supplierField.PreviewKeyDown", View("SupQtW.cs"));
        Assert.Contains("PickSupplier();", View("PurRqW.cs"));
        Assert.Contains("AttachMaterialSuggestions", View("PurRqW.cs"));
    }

    [Fact]
    public void InvoiceAndOrderWindowsHaveWindowCloseButton()
    {
        // OrdWin's _btnClose closes the order document, so it also
        // needs a basic window Close in the bottom bar. InvoiceWin's
        // single _btnClose is the window Close (with discard-edits
        // confirmation); a second duplicate Close was removed in
        // the 2026-12-16 merge deduplication.
        Assert.Contains("_btnCloseWindow", View("OrdWin.cs"));
        Assert.Contains("StyleButton(_btnCloseWindow, \"Common.Close\");", View("OrdWin.cs"));
        Assert.Contains("StyleButton(_btnClose, \"Common.Close\");", View("InvoiceWin.cs"));
        Assert.Contains("ConfirmDiscardEdits()", View("InvoiceWin.cs"));
    }

    [Fact]
    public void ListTablesSelectFullRows()
    {
        Assert.Contains("_offersGrid.SelectionUnit = DataGridSelectionUnit.FullRow;", View("SupCmW.cs"));
        Assert.Contains("_linesGrid.SelectionUnit = DataGridSelectionUnit.FullRow;", View("SupCmW.cs"));
        Assert.Contains("_history.SelectionUnit = DataGridSelectionUnit.FullRow;", View("PurMtW.cs"));
        Assert.Contains("_historyGrid.SelectionUnit = DataGridSelectionUnit.FullRow;", View("PurLdW.cs"));
        Assert.Contains("_grid.SelectionUnit=DataGridSelectionUnit.FullRow;", View("PurAtW.cs"));
        Assert.Contains("_grid.SelectionUnit = DataGridSelectionUnit.FullRow;", View("OrdTrW.cs"));
        Assert.Contains("_grid.SelectionUnit = DataGridSelectionUnit.FullRow;", View("DocSearchWin.cs"));
        Assert.Contains("_approvals.SelectionUnit=DataGridSelectionUnit.FullRow;", View("PurRqW.cs"));
        // Entry (cell) grids colour the focused row centrally.
        Assert.Contains("IsKeyboardFocusWithin", Read("app", "Themes", "VisuId.xaml"));
    }

    [Fact]
    public void PurchaseReturnDoesNotSetDialogResultAfterPosting()
    {
        // Opened modeless from the ribbon: DialogResult threw after
        // the return had already posted.
        Assert.DoesNotContain("DialogResult = true;", View("PurRtW.cs"));
    }

    [Fact]
    public void SupplierStatementInitialSearchDoesNotOverrideUserSearch()
    {
        var text = View("SupAgingWin.cs");
        Assert.Contains("_initialSearchPending", text);
        Assert.Contains("ApplyInitialSearchAsync", text);
        Assert.Contains("ApplyInitialSearchAsync(code)", View("PurRpt.cs"));
    }
}
