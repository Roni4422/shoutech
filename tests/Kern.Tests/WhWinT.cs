using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Warehouse/inventory window guards (owner defect
/// 2026-12-16: warehouse menu windows almost all did not work, no
/// close/basic buttons; material search Enter must search/open;
/// selection must change the table row color). Source-level guards
/// in the FamT style: the WPF windows cannot run on this host, so
/// the central wiring that guarantees the behaviour is pinned.</summary>
public sealed class WhWinT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    [Fact]
    public void BaseWinGuaranteesBottomCloseBar()
    {
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("EnsureBottomCloseBar();", baseWin);
        Assert.Contains("IsCancel = true", baseWin);
        // Close/Cancel outrank Delete/Print in overflow ranking, so
        // the More menu can never bury the close button.
        var rank = baseWin.IndexOf("EssentialSegmentPriority", StringComparison.Ordinal);
        var close = baseWin.IndexOf("\"Close\"", rank, StringComparison.Ordinal);
        var delete = baseWin.IndexOf("\"Delete\"", rank, StringComparison.Ordinal);
        Assert.True(close >= 0 && delete > close,
            "Close must rank ahead of Delete in EssentialSegmentPriority");
    }

    [Fact]
    public void ReportWindowsHaveCloseAndEnterSearch()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("_close.Click += (_, _) => Close();", rpt);
        Assert.Contains("_refresh.IsDefault = true;", rpt);
        // Enter is wired centrally for every filter; material
        // filters additionally open the material search window.
        Assert.Contains("AttachFilterEnter(input, flt.Kind == RptFltKind.Material);", rpt);
        Assert.Contains("input.PreviewKeyDown", rpt);
        Assert.Contains("SerWin.PickMaterial(this, materialBox.Text)", rpt);
        Assert.Contains("SerWin.PickMaterial(this, materialFilter.Text)", rpt);
        Assert.Contains("SelectionUnit = DataGridSelectionUnit.FullRow", rpt);
    }

    [Fact]
    public void ReadOnlyGridsSelectWholeRowAndCellPaintsSelected()
    {
        var engine = Read("app", "SvcApp", "GridEngine.cs");
        // Merged GridEngine form: read-only grids get FullRow,
        // editable grids keep cell selection (ternary, not if).
        Assert.Contains("grid.SelectionUnit = grid.IsReadOnly", engine);
        Assert.Contains("? DataGridSelectionUnit.FullRow", engine);
        Assert.Contains(": DataGridSelectionUnit.CellOrRowHeader;", engine);
        var theme = Read("app", "Themes", "VisuId.xaml");
        var cell = theme.IndexOf("VisuDataGridCellStyle", StringComparison.Ordinal);
        var selected = theme.IndexOf("IsSelected", cell, StringComparison.Ordinal);
        var brush = theme.IndexOf("TableSelectedBrush", selected, StringComparison.Ordinal);
        Assert.True(selected >= 0 && brush > selected,
            "selected cell must paint TableSelectedBrush, not Transparent");
    }

    [Fact]
    public void MaterialSearchEnterSearchesEverywhere()
    {
        Assert.Contains("CommitSearchOnlyAsync", Read("app", "Views", "LookupSuggest.cs"));
        Assert.Contains("TxtSearch_PreviewKeyDown", Read("app", "Views", "MtDrW.xaml.cs"));
        Assert.Contains("BtnClose", Read("app", "Views", "MtDrW.xaml"));
        Assert.Contains("_txtSearch.PreviewKeyDown", Read("app", "Views", "BcdGenWin.cs"));
        Assert.Contains("TxtSearch_PreviewKeyDown", Read("app", "Views", "MtGrW.xaml.cs"));
        var whs = Read("app", "Views", "WhsWin.xaml.cs");
        Assert.Contains("materialFilter.PreviewKeyDown", whs);
        Assert.Contains("_sourceMaterial.PreviewKeyDown", whs);
        // Posting must not be the Enter default in search windows.
        Assert.DoesNotContain("_post.IsDefault = true;", whs);
    }

    [Fact]
    public void SerialWindowsOpenRealData()
    {
        var nav = Read("app", "SvcApp", "RibbonNav.cs");
        Assert.Contains("case \"Inventory.SerialNumbersReport\": Show(new SerialMoveWin(), owner);", nav);
        Assert.Contains("SerWin.CreateSerialEditor()", nav);
        Assert.DoesNotContain("Show(new SerWin(), owner)", nav);
        var ser = Read("app", "Views", "SerWin.xaml.cs");
        Assert.Contains("MatRepo.LoadSerials()", ser);
        Assert.Contains("MatRepo.RenameSerial(serial.SerialId, input.Text)", ser);
        // Non-modal standalone window must not set DialogResult.
        Assert.Contains("if (_isModal)\n            DialogResult = false;", ser);
        var repo = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("public static List<SerialRec> LoadSerials()", repo);
        Assert.Contains("public static bool RenameSerial(long serialId, string newSerialNo)", repo);
    }

    [Fact]
    public void EveryInventoryRibbonKeyIsRouted()
    {
        var xaml = Read("app", "Views", "MWin.xaml");
        var tab = xaml.Substring(
            xaml.IndexOf("TabInventory", StringComparison.Ordinal),
            xaml.IndexOf("TabAccounts", StringComparison.Ordinal)
                - xaml.IndexOf("TabInventory", StringComparison.Ordinal));
        var routers = Read("app", "Views", "MWin.xaml.cs")
            + Read("app", "SvcApp", "RibbonNav.cs")
            + Read("app", "SvcApp", "RptNav.cs")
            + Read("app", "SvcApp", "RbRpR.cs");
        // Named-button cards are dispatched by button reference.
        var named = new[]
        {
            "Inventory.MaterialCard", "Inventory.CategoryCard",
            "Inventory.WarehouseCard", "Inventory.MaterialGroups",
            "Inventory.MaterialTree"
        };
        foreach (System.Text.RegularExpressions.Match match in
                 System.Text.RegularExpressions.Regex.Matches(
                     tab, "LocProps\\.Key=\"(Inventory\\.[^\"]+)\""))
        {
            var key = match.Groups[1].Value;
            Assert.True(
                routers.Contains("\"" + key + "\"", StringComparison.Ordinal)
                || Array.IndexOf(named, key) >= 0,
                $"Inventory ribbon key not routed: {key}");
        }
    }

    [Fact]
    public void PrintBarcodeTableColumnsAndCellSearch()
    {
        // Owner spec 2026-12-17: name (search by name/barcode),
        // unit, count, color, size, barcode last; single click or
        // Enter on unit/color/size/barcode shows that material's
        // values; every cell auto-filled and editable.
        var bar = Read("app", "Views", "BarWin.cs");
        var name = bar.IndexOf("MatCard.Name", StringComparison.Ordinal);
        var unit = bar.IndexOf("Invoice.Col.Unit", StringComparison.Ordinal);
        var count = bar.IndexOf("BarcodeTool.Count", StringComparison.Ordinal);
        var color = bar.IndexOf("MatCard.Color", StringComparison.Ordinal);
        var size = bar.IndexOf("MatCard.SizeSpec", StringComparison.Ordinal);
        var barcode = bar.IndexOf("Inventory.Barcode", StringComparison.Ordinal);
        Assert.True(0 <= name && name < unit && unit < count
            && count < color && color < size && size < barcode,
            "Print Barcode columns must be name, unit, count, color, size, barcode");
        Assert.Contains("SearchRowMaterial(row, query)", bar);
        Assert.Contains("ScheduleGrid_PreviewMouseLeftButtonDown", bar);
        Assert.Contains("combo.IsDropDownOpen = true", bar);
        Assert.Contains("ComboBox.IsEditableProperty", bar);
        Assert.Contains("SwitchVariant(row)", bar);
        Assert.Contains("row.Barcodes", bar);
    }

    [Fact]
    public void FourteenWarehouseDefectsAreGuarded()
    {
        // 1 CatWin: no local nav alignment fighting central RTL
        // mirroring; schedule fills from the top; full-row select.
        var cat = Read("app", "Views", "CatWin.xaml");
        // The nav-arrow bar must not bind alignment/direction to
        // the Window ancestor (that fought central RTL mirroring
        // and flipped the arrows). The one legitimate Window-
        // ancestor use left in the file is the material-picker
        // ItemsSource reaching MaterialSuggestions from inside a
        // cell DataTemplate, whose DataContext is the row.
        var navStart = cat.IndexOf("RecordNavigationBar", StringComparison.Ordinal);
        var navEnd = cat.IndexOf("BtnNavLast", navStart, StringComparison.Ordinal);
        Assert.True(navStart >= 0 && navEnd > navStart, "CatWin nav bar not found");
        Assert.DoesNotContain("AncestorType", cat.Substring(navStart, navEnd - navStart));
        Assert.Contains(
            "ItemsSource=\"{Binding MaterialSuggestions, RelativeSource={RelativeSource AncestorType={x:Type Window}}}\"",
            cat);
        Assert.Equal(1, cat.Split("AncestorType={x:Type Window}").Length - 1);
        Assert.Contains("<Grid Grid.Row=\"1\" Margin=\"0\" ClipToBounds=\"True\">", cat);
        Assert.Contains("SelectionUnit=\"FullRow\"", cat);

        // 2 MatGroup: tables tight to the window edge.
        var grp = Read("app", "Views", "MtGrW.xaml");
        Assert.Contains("<Grid Margin=\"0\"", grp);
        Assert.Contains("Padding=\"0\"", grp);

        // 3 Barcode generation: narrow read-back-verified write,
        // per-row truthful status (never all Saved on one success).
        var repo = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("public static bool SaveBarcode(long materialId, string? barcode, decimal? priceRetail = null)", repo);
        var gen = Read("app", "Views", "BcdGenWin.cs");
        Assert.Contains("results[id] = MatRepo.SaveBarcode(id, barcode);", gen);
        Assert.Contains("BarcodeGen.SaveFailed", gen);
        Assert.DoesNotContain("MatRepo.Save(full, isNew: false)", gen);

        // 4 Barcode design: all company/item data + dates.
        var design = Read("app", "Views", "BcdDesWin.cs");
        foreach (var key in new[]
                 {
                     "CompanyName", "Phone", "Address", "ItemCode",
                     "Unit", "WholesalePrice", "Category", "Brand",
                     "ExpiryDate", "ProductionDate", "PrintDate"
                 })
            Assert.Contains($"[\"{key}\"]", design);
        Assert.Contains("ShowCompanyName = ShowCompanyName",
            Read("app", "Rptng", "LabelDesign.cs"));
        Assert.Contains("style.ShowCompanyName",
            Read("app", "Code128.cs"));

        // 5 Create-barcode print schedule.
        var bar = Read("app", "Views", "BarWin.cs");
        Assert.Contains("BarcodeTool.AddToSchedule", bar);
        Assert.Contains("_scheduleGrid.ItemsSource = _schedule;", bar);
        Assert.Contains("BarcodeLabelPrinter.PrintSchedule(", bar);
        Assert.Contains("public static bool PrintSchedule(",
            Read("app", "Code128.cs"));

        // 7/13 Year-end + planning start from materials, so
        // no-movement / no-minimum items are not missing/empty.
        var rpt = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("agg.Balance, m.qty_on_hand", rpt);
        Assert.Contains("m.safety_stock", rpt);
        Assert.Contains("m.reorder_qty", rpt);

        // 8 Settlement SYS-0002: non-Guid company id must not throw.
        Assert.Contains("Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var companyId)",
            Read("app", "SvcApp", "StkPost.cs"));

        // 9 COA not capped to half the work area.
        Assert.Contains("protected virtual bool WorkAreaCapExempt => false;",
            Read("app", "Views", "BaseWin.cs"));
        Assert.Contains("WorkAreaCapExempt => !_pickerMode && !_directoryMode",
            Read("app", "Views", "CoaWin.xaml.cs"));

        // 11 Warehouse count: real name/unit/qty fallbacks.
        Assert.Contains("NULLIF(m.name_ar,'')", repo);
        Assert.Contains("NULLIF(m.default_unit,''), m.unit1", repo);
        Assert.Contains("COALESCE(s.available_qty, m.qty_on_hand, 0)", repo);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
