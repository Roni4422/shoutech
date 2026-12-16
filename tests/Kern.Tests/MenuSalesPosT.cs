using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Sales + POS menu audit guards (owner live-run defects
/// 2026-12-16): every window in the Sales group (Invoices &gt; Sales,
/// Sales Representative tab) and the POS tab opens with a Close /
/// basic buttons at the bottom, Enter in a search field searches or
/// opens the search window, and choosing a record highlights its
/// table row. These are source guards in the FamT pattern; the
/// runtime behaviour rides the central BaseWin/theme mechanisms
/// they pin.
/// </summary>
public sealed class MenuSalesPosT
{
    private static string Read(params string[] parts)
    {
        var root = FindRepoRoot();
        return File.ReadAllText(Path.Combine(root, Path.Combine(parts)));
    }

    private static string View(string file) => Read("app", "Views", file);

    [Fact]
    public void CentralRowHighlightIsVisible()
    {
        var theme = Read("app", "Themes", "VisuId.xaml");
        // The selected wash must be clearly visible over schedule
        // tints (was 15% alpha), the row holding the current cell
        // changes colour as a whole, and a selected cell is never
        // transparent.
        Assert.Contains("Color=\"#6651708E\"", theme);
        Assert.Contains("IsKeyboardFocusWithin", theme);
        var cellStyle = theme.Substring(theme.IndexOf("VisuDataGridCellStyle", StringComparison.Ordinal));
        Assert.DoesNotContain(
            "<Trigger Property=\"IsSelected\" Value=\"True\">\n                <Setter Property=\"Background\" Value=\"Transparent\"/>",
            cellStyle);
    }

    [Fact]
    public void CentralEnterAndRowSelectionHelpersExist()
    {
        var baseWin = View("BaseWin.cs");
        Assert.Contains("AttachEnterAction", baseWin);
        Assert.Contains("SelectGridRow", baseWin);
        Assert.Contains("SelectFirstGridRow", baseWin);
        // Tables open with a highlighted current row, once per grid.
        Assert.Contains("AttachInitialRowSelection", baseWin);
        Assert.Contains("_initialRowSelectionDone", baseWin);
    }

    [Theory]
    // Sales documents
    [InlineData("InvoiceWin.cs", "\"Common.Close\"")]
    [InlineData("InvoiceWin.cs", "\"Common.New\"")]
    [InlineData("SalRtW.cs", "AttachEnterAction(_invoiceNo, LoadSource)")]
    [InlineData("RmaWin.cs", "AttachEnterAction(_sourceDocNo, LoadSource)")]
    [InlineData("WarrantyWin.cs", "FindWarrantyRow")]
    [InlineData("BarWin.cs", "\"Common.Close\"")]
    [InlineData("BarWin.cs", "AttachEnterAction(_txtItemCode, PickMaterial)")]
    // POS tab
    [InlineData("PosWin.cs", "_closeButton")]
    [InlineData("PosWin.cs", "SelectGridRow(_grid, existing)")]
    [InlineData("PosSalesWin.cs", "SelectFirstGridRow(_grid)")]
    [InlineData("PosSeW.cs", "AttachEnterAction(_terminal")]
    [InlineData("PosTermWin.cs", "AttachEnterAction(_code")]
    [InlineData("LoyaltyWin.cs", "AttachEnterAction(_party")]
    [InlineData("PosSyncWin.cs", "SelectFirstGridRow(_grid)")]
    [InlineData("DefMgW.cs", "AttachEnterAction(keyBox")]
    [InlineData("PosWin.cs", "Grid.SetColumn(_closeButton, 4)")]
    [InlineData("WhsWin.xaml.cs", "materialFilter.PreviewKeyDown")]
    // Sales representative tab
    [InlineData("RepCard.cs", "\"Common.Close\"")]
    [InlineData("RepCard.cs", "AttachEnterAction(_txtCode")]
    [InlineData("GrpMgW.cs", "AttachEnterAction(_txtCode")]
    [InlineData("CommWin.cs", "AttachEnterAction(_entryRep")]
    [InlineData("CommWin.cs", "AttachEnterAction(_settlementRep")]
    [InlineData("ContractWin.cs", "AttachEnterAction(_partyCode")]
    [InlineData("PtySrW.cs", "SelectFirstGridRow(_grid)")]
    // Shared report base (POS Z/cash/performance, price list,
    // targets, rep movement/collections all inherit it)
    [InlineData("RptBase.cs", "\"Common.Close\"")]
    [InlineData("RptBase.cs", "AttachEnterAction(input")]
    [InlineData("RptBase.cs", "AttachEnterAction(materialBox")]
    public void SalesPosWindowsWireCloseEnterAndRowHighlight(string file, string wiring)
    {
        Assert.Contains(wiring, View(file));
    }

    [Fact]
    public void MaterialDirectoryHasBottomBarAndEnterSearch()
    {
        var xaml = View("MtDrW.xaml");
        Assert.Contains("BtnClose", xaml);
        Assert.Contains("TxtSearch_PreviewKeyDown", xaml);
        var code = View("MtDrW.xaml.cs");
        Assert.Contains("FindFirstMatch", code);
        Assert.Contains("BringIntoView", code);
    }

    [Fact]
    public void BarcodeButtonsKeepLocalizationKeys()
    {
        var bar = View("BarWin.cs");
        // StyleButton stores the key in Tag; passing T(key) froze the
        // buttons in the first-open language.
        Assert.DoesNotContain("StyleButton(_btnPick, T(", bar);
        Assert.Contains("StyleButton(_btnPick, \"Invoice.FindMaterial\")", bar);
    }

    [Fact]
    public void RefreshPreservesSelectedRow()
    {
        // After Save/Decide/Register the editor must stay on the
        // same record, not jump to the first row or lose selection.
        Assert.Contains("Refresh(id)", View("RmaWin.cs"));
        Assert.Contains("keepId = _selectedWarranty?.Id", View("WarrantyWin.cs"));
        Assert.Contains("r.Id == _selectedId", View("DefMgW.cs"));
        Assert.Contains("c.Id == _selectedId", View("ContractWin.cs"));
        Assert.Contains("x.Id == _selectedPolicyId", View("CommWin.cs"));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
