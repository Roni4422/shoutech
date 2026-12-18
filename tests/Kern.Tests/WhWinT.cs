using System;
using System.Collections.Generic;
using System.IO;
#if WINDOWS
using ShouTech.App.Services;
#endif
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
            "Inventory.MaterialCard", "Inventory.ClassCard",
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
        // 1 ClsWin: no local nav alignment fighting central RTL
        // mirroring; schedule fills from the top; full-row select.
        var cat = Read("app", "Views", "ClsWin.xaml");
        // The nav-arrow bar must not bind alignment/direction to
        // the Window ancestor (that fought central RTL mirroring
        // and flipped the arrows). The one legitimate Window-
        // ancestor use left in the file is the material-picker
        // ItemsSource reaching MaterialSuggestions from inside a
        // cell DataTemplate, whose DataContext is the row.
        var navStart = cat.IndexOf("RecordNavigationBar", StringComparison.Ordinal);
        var navEnd = cat.IndexOf("BtnNavLast", navStart, StringComparison.Ordinal);
        Assert.True(navStart >= 0 && navEnd > navStart, "ClsWin nav bar not found");
        Assert.DoesNotContain("AncestorType", cat.Substring(navStart, navEnd - navStart));
        Assert.DoesNotContain("DgMaterials", cat);
        Assert.Contains("TreeClasses", cat);
        Assert.Contains("ClipToBounds=\"True\"", cat);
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
                     "COMPANY_NAME", "COMPANY_PHONE", "COMPANY_ADDRESS",
                     "MATERIAL_CODE", "UNIT", "WHOLESALE_PRICE", "CLASS",
                     "ITEMS_GROUP", "BRAND", "EXPIRY_DATE",
                     "PRODUCTION_DATE", "PRINT_DATE"
                 })
            Assert.Contains($"[\"{key}\"]", design);
        Assert.Contains("ShowCompanyName = ShowCompanyName",
            Read("app", "Rptng", "LabelDesign.cs"));
        Assert.Contains("style.ShowCompanyName",
            Read("app", "Code128.cs"));

        // 5 Create-barcode print schedule.
        var bar = Read("app", "Views", "BarWin.cs");
        Assert.Contains("root.Children.Add(_scheduleGrid)", bar); // table-only window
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
        Assert.Contains("NULLIF(m.short_name,'')", repo);
        Assert.Contains("NULLIF(m.default_unit,''), m.unit1", repo);
        Assert.Contains("COALESCE(s.available_qty, m.qty_on_hand, 0)", repo);
    }

    // Warehouse-menu audit 2026-12-18 (Man: "still in the middle
    // of the Warehouse menu, follow all the notes"): the windows
    // beyond the 2026-12-17 night batch.
    [Fact]
    public void StockReportsExcludeServiceAndDeletedMaterials()
    {
        var rpt = Read("app", "SvcApp", "Rpt.cs");
        // One central predicate, appended by every stock query.
        Assert.Contains("private static string StockedOnly(string alias = \"m\")", rpt);
        Assert.Contains("LOWER(COALESCE({alias}.item_type, '')) <> 'service'", rpt);
        // Balance/movement/batch stock reports all carry it (the
        // siblings StockBalances got first, the rest leaked legacy
        // service rows): balances, moves, group moves, adjustments,
        // chart, expired, batch, stagnant, most-active, comparison,
        // negative, branch, serial moves, shortages.
        var uses = System.Text.RegularExpressions.Regex.Matches(
            rpt, "\\{StockedOnly\\(\\)\\}").Count;
        Assert.True(uses >= 13, $"StockedOnly used {uses} times, expected >= 13 stock queries");
        // Service-materials report also honors the Service TYPE.
        Assert.Contains("OR LOWER(COALESCE(m.item_type, '')) = 'service'", rpt);
        // Movement reports use end-exclusive dates (last day kept).
        Assert.Contains("sm.movement_date < $toEx", rpt);
        Assert.DoesNotContain("sm.movement_date <= $to", rpt);
        Assert.DoesNotContain("sm.movement_date <= $t1", rpt);
    }

    [Fact]
    public void GroupFilterMatchesMembershipNotOnlyGroupCode()
    {
        var rpt = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("FROM material_group_items gi", rpt);
        Assert.Contains("g.kind = 'itemsGroup'", rpt);
        var repo = Read("app", "SvcApp", "MatGroupRepo.cs");
        Assert.Contains("LoadMemberIdsByCode()", repo);
        Assert.Contains("LoadMemberIdsByCode()",
            Read("app", "Views", "MatMoveWin.cs"));
        Assert.Contains("LoadMemberIdsByCode()",
            Read("app", "Views", "PriceListWin.cs"));
    }

    [Fact]
    public void ClassAndItemsGroupNeverCrossInSaveOrDelete()
    {
        var repo = Read("app", "SvcApp", "Inventory.cs");
        // Rename cascade kind-scoped both ways.
        Assert.Contains("kind = 'itemsGroup' AND CAST(parent_code AS TEXT) = $old", repo);
        Assert.Contains("kind = 'class' AND CAST(parent_code AS TEXT) = $old", repo);
        Assert.DoesNotContain(
            "UPDATE materials SET group_code = $new WHERE company_id = $co AND group_code = $old;\n\t\t\t\t\t\tUPDATE materials SET class_code",
            repo);
        // Update never converts kind.
        Assert.Contains("rec.Kind = storedKind;", repo);
        // Delete guard kind-scoped + membership rows block.
        Assert.Contains("FROM material_group_items WHERE company_id = $co AND group_id = $id", repo);
        // Items-groups window deletes its own entity; it must not
        // open the class card.
        var mtgr = Read("app", "Views", "MtGrW.xaml.cs");
        Assert.Contains("MatRepo.SoftDeleteGroup(group.Id);", mtgr);
        Assert.DoesNotContain("new ClsWin", mtgr);
        Assert.Contains("BtnDelete", Read("app", "Views", "MtGrW.xaml"));
    }

    [Fact]
    public void ClassCardParentPickerIsWiredAndSearchHasNoMagnifier()
    {
        var cls = Read("app", "Views", "ClsWin.xaml.cs");
        Assert.Contains("FillParentOptions(_current);", cls);
        Assert.Contains("CmbParent?.SelectedItem is ParentOption", cls);
        Assert.Contains("CmbParent.IsEnabled = enabled", cls);
        Assert.Contains("Kind = \"class\"", cls);
        Assert.DoesNotContain("IcoSearch", Read("app", "Views", "ClsWin.xaml"));
        // Material directory: search field searches itself, no
        // separate Search button beside it.
        Assert.DoesNotContain("BtnSearch", Read("app", "Views", "MtDrW.xaml"));
        Assert.Contains("TxtSearch_PreviewKeyDown", Read("app", "Views", "MtDrW.xaml.cs"));
    }

    [Fact]
    public void SerialEditorCaptionsAndCodedErrors()
    {
        var ser = Read("app", "Views", "SerWin.xaml.cs");
        Assert.Contains("_serialEditor\n                ? Loc.Get(\"Buttons.Edit\"", ser);
        Assert.DoesNotContain("MessageBox.Show(this, ex.Message", ser);
        Assert.Contains("ReportWindowError(ex);", ser);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"SerWin\"", json);
            Assert.Contains("\"MultiSelectHint\"", json);
            Assert.Contains("\"DeleteConfirm\"", json);
        }
    }

    [Fact]
    public void DefinitionMaterialKeyEnterSearchesMaterials()
    {
        var def = Read("app", "Views", "DefMgW.cs");
        Assert.Contains("IsMaterialKeyColumn(column.Name)", def);
        Assert.Contains("SerWin.PickMaterial(this, q)", def);
        Assert.Contains("DefSets.MaterialDiscounts", def);
    }

    [Fact]
    public void StockCountWindowOwnerDesignAndLoadFix()
    {
        var whs = Read("app", "Views", "WhsWin.xaml.cs");
        var inv = Read("app", "SvcApp", "Inventory.cs");
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("SafeDecimal(reader.GetValue(5))", inv);
        Assert.Contains("m.is_stocked IS NULL", inv);
        Assert.Contains("[INV-CNT-002] {ex.Message}", whs);
        Assert.Contains("dateFrom", whs);
        Assert.Contains("dateTo", whs);
        Assert.Contains("classFilter.PreviewKeyDown", whs);
        Assert.Contains("MatRepo.LoadClasses()", whs);
        Assert.Contains("costCenterFilter.PreviewKeyDown", whs);
        Assert.Contains("CardStore.LoadCostCenters()", whs);
        Assert.DoesNotContain("materialLookup", whs);
        Assert.Contains("LoadStockRows(selectedId, dateTo.SelectedDate)", whs);
        // Counted quantities feed the settlement window; Save there
        // issues entry/exit invoices (owner 2026-12-18).
        Assert.Contains("new SetlWin(new SetlWin.Input(", whs);
        Assert.Contains("settlement.SavedSettlement", whs);
        // Basic columns first, no price column, difference sign.
        Assert.DoesNotContain("StockCountUnitCost", whs);
        Assert.DoesNotContain("DifferenceValueText", whs);
        Assert.Contains("(DisplayFactor == 0 ? CurrentQty : CurrentQty / DisplayFactor) - qty", whs);
        var setl = Read("app", "Views", "SetlWin.cs");
        Assert.DoesNotContain("UnitPrice", setl.Split("BuildModel")[0].Split("class Row")[1]);
        Assert.Contains("SettlementViewEntry", setl);
        Assert.Contains("SettlementViewExit", setl);
        Assert.Contains("StlSvc.Save", setl);
        Assert.Contains("StlSvc.Reverse", setl);
        Assert.Contains("EssentialActionKeys", whs);
        Assert.Contains("XptServ.Preview(dialog, BuildCountModel())", whs);
        Assert.Contains("XptServ.Print(dialog, BuildCountModel())", whs);
        Assert.Contains("segment.EndsWith(\"Post\"", baseWin);
        // Mirrored header: dates column 0, search column 1.
        Assert.Contains("Grid.SetColumn(warehouseRow, 0)", whs);
        Assert.Contains("Grid.SetColumn(searchStack, 1)", whs);
        // Counting unit + column chooser.
        Assert.Contains("ApplyCountingUnit", whs);
        Assert.Contains("unitPicker.SelectionChanged", whs);
        Assert.Contains("columnsButton", whs);
        Assert.Contains("AddOptionalColumn", whs);
        Assert.Contains("PreviewMouseLeftButtonUp", whs);
        Assert.Contains("Reports.MatMoveWin(", whs);
        Assert.Contains("ContextMenuOpening", whs);
        Assert.Contains("StockCountMarkVerified", whs);
        Assert.Contains("StockCountOnlyDifferences", whs);
        Assert.Contains("Material Inventory Count",
            Read("docs", "STOCK_COUNT_RESEARCH_2026-12-18.md"));
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
            Assert.Contains("\"StockCountDateRangeInvalid\"",
                Read("app", "Resources", "Lang", lang + ".json"));
    }

    [Fact]
    public void UnitsAreUnlimitedEverywhere()
    {
        var inv = Read("app", "SvcApp", "Inventory.cs");
        var dtex = Read("app", "SvcApp", "DtExS.cs");
        var pos = Read("app", "Views", "PosWin.cs");
        var card = Read("app", "Views", "MatCard.xaml.cs");
        Assert.Contains("public static List<MatUnitRow> UnitsOf", inv);
        Assert.Contains("MatRepo.UnitsOf(material)", pos);
        Assert.DoesNotContain("(material.Unit5, material.Unit5Factor)", pos);
        Assert.Contains("ExpandMaterialUnitColumns", dtex);
        Assert.Contains("ApplyImportedMaterialUnits", dtex);
        Assert.Contains("IsDynamicUnitField", dtex);
        Assert.Contains("_units[^1].HasContent", card);
    }

#if WINDOWS
    [Fact]
    public void TwentyUnitsImportRebuildsUnitsJson()
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var n = 1; n <= 20; n++)
        {
            values[$"unit{n}"] = $"U{n}";
            values[$"unit{n}_factor"] = n == 1 ? 1m : n * 0.5m;
            values[$"unit{n}_barcode"] = $"BC{n}";
            values[$"unit{n}_usage"] = n == 20 ? "Sale" : string.Empty;
        }
        DataExportSvc.ApplyImportedMaterialUnits(values);
        var json = Assert.IsType<string>(values["units_json"]);
        Assert.Contains("\"UnitName\":\"U20\"", json);
        Assert.Contains("\"Barcode\":\"BC20\"", json);
        Assert.False(values.ContainsKey("unit20"));
        Assert.Equal("U5", values["unit5"]);
        Assert.True(DataExportSvc.IsDynamicUnitField("unit20_factor"));
        Assert.True(DataExportSvc.IsDynamicUnitField("unit20_usage"));
    }
#endif


    // ---- Material Movement (owner 2026-12-18) ----

    [Fact]
    public void MaterialMovementFilterTabsAndNoItemsGroup()
    {
        var win = Read("app", "Views", "MatMoveWin.cs");
        // Small Phenix filter tabs above the fields, each tab with
        // filters/search fields and its own date from-to.
        Assert.Contains("TabOperation", win);
        Assert.Contains("TabDocument", win);
        Assert.Contains("TabMaterial", win);
        Assert.Contains("Key = \"DocFrom\"", win);
        Assert.Contains("Key = \"MatFrom\"", win);
        // Class/material/date/type filters only: NO Items-group
        // filter field (owner 2026-12-18 10:14).
        Assert.Contains("RptFltKind.MaterialClass", win);
        var matMove = win[win.IndexOf("public sealed class MatMoveWin", StringComparison.Ordinal)..];
        matMove = matMove[..matMove.IndexOf("GroupMoveWin", StringComparison.Ordinal)];
        Assert.DoesNotContain("MaterialGroup", matMove);
        // Full window size opening (owner 2026-12-18 10:15).
        Assert.Contains("WorkAreaCapExempt => true", matMove);
        Assert.Contains("SystemParameters.WorkArea", matMove);
        Assert.Contains("MatMoveWinFull", matMove);
        // Row drill opens the source document.
        Assert.Contains("OnRowDrill", matMove);
        Assert.Contains("new InvoiceWin(docId", matMove);
    }

    [Fact]
    public void MaterialMovementRightMouseEntryIsCentral()
    {
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("Reports.MatMoveEntry.ResolveCode(moveRef)", baseWin);
        Assert.Contains("Inventory.MaterialMovement", baseWin);
        var grid = Read("app", "GrdTbB.cs");
        Assert.Contains("MatMoveEntry.ResolveCode(", grid);
        Assert.Contains("grid.SelectedItem", grid);
        var win = Read("app", "Views", "MatMoveWin.cs");
        Assert.Contains("public static class MatMoveEntry", win);
        Assert.Contains("InfoKind.Material", win);
        Assert.Contains("\"MaterialCode\"", win);
    }

    [Fact]
    public void MaterialMovementQueryCoversServiceAndAllTypes()
    {
        var q = Read("app", "SvcApp", "Rpt.cs");
        var start = q.IndexOf("public sealed record MatMoveQuery", StringComparison.Ordinal);
        var end = q.IndexOf("Material GROUP movement", StringComparison.Ordinal);
        var body = q[start..end];
        // Service/non-stock rows from posted documents, balance NULL.
        Assert.Contains("sales_document_lines", body);
        Assert.Contains("purchase_document_lines", body);
        Assert.Contains("0, NULL", body);
        Assert.Contains("serviceOnly", body);
        // Type set filter + cap after running balance.
        Assert.Contains("$types", body);
        Assert.Contains("LIMIT $limit", body);
        Assert.Contains("OVER (", body);
        // Unit/price/party/cost center/user columns.
        Assert.Contains("CostCenter", body);
        Assert.Contains("UserName", body);
        Assert.Contains("UnitPrice", body);
    }

#if WINDOWS
    [Fact]
    public void MaterialMovementDefaultsToEverything()
    {
        // Every operation family checked (or unrendered) = ALL:
        // the query receives null types, its default-everything.
        Assert.Null(ShouTech.App.Views.Reports.MatMoveFlt.TypesFor(_ => true));
        Assert.Null(ShouTech.App.Views.Reports.MatMoveFlt.TypesFor(_ => null));
        var all = ShouTech.App.Views.Reports.MatMoveFlt.AllTypes;
        foreach (var code in new[] { "SAL", "POS", "PUR", "SRT", "PRT", "ENT", "EXT", "OPN", "TRANSFER_IN", "TRANSFER_OUT", "ADJ", "COUNT_CLOSE" })
            Assert.Contains(code, all);
    }

    [Fact]
    public void MaterialMovementTypeFiltersNarrow()
    {
        var salesOnly = ShouTech.App.Views.Reports.MatMoveFlt.TypesFor(
            family => family == "Sales");
        Assert.NotNull(salesOnly);
        Assert.Contains("SAL", salesOnly!);
        Assert.Contains("POS", salesOnly!);
        Assert.DoesNotContain("PUR", salesOnly!);
        // Both sales and purchases, no returns.
        var both = ShouTech.App.Views.Reports.MatMoveFlt.TypesFor(
            family => family is "Sales" or "Purchases");
        Assert.Contains("PUR", both!);
        Assert.DoesNotContain("SRT", both!);
        Assert.DoesNotContain("PRT", both!);
        // None checked = empty set (no rows), never silently all.
        var none = ShouTech.App.Views.Reports.MatMoveFlt.TypesFor(_ => false);
        Assert.NotNull(none);
        Assert.Empty(none!);
    }

    [Fact]
    public void MaterialMovementTabDatesIntersect()
    {
        var (from, to) = ShouTech.App.Views.Reports.MatMoveFlt.IntersectDates(
            new (DateTime?, DateTime?)[]
            {
                (new DateTime(2026, 1, 1), new DateTime(2026, 12, 31)),
                (new DateTime(2026, 3, 1), null),
                (null, new DateTime(2026, 6, 30)),
            },
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 18));
        Assert.Equal(new DateTime(2026, 3, 1), from);
        Assert.Equal(new DateTime(2026, 6, 30), to);
        var (defaultFrom, defaultTo) =
            ShouTech.App.Views.Reports.MatMoveFlt.IntersectDates(
                new (DateTime?, DateTime?)[] { (null, null) },
                new DateTime(2026, 1, 1), new DateTime(2026, 12, 18));
        Assert.Equal(new DateTime(2026, 1, 1), defaultFrom);
        Assert.Equal(new DateTime(2026, 12, 18), defaultTo);
    }

    [Fact]
    public void MaterialMovementEntryRegistryResolvesRows()
    {
        var dict = new Dictionary<string, object?> { ["MaterialCode"] = "M-100" };
        Assert.Equal("M-100",
            ShouTech.App.Views.Reports.MatMoveEntry.RowMaterialCode(dict));
        Assert.Null(ShouTech.App.Views.Reports.MatMoveEntry.RowMaterialCode(
            new Dictionary<string, object?> { ["AccountCode"] = "1010" }));
        Assert.Null(ShouTech.App.Views.Reports.MatMoveEntry.ResolveCode(null));
        Assert.Equal("M-200", ShouTech.App.Views.Reports.MatMoveEntry.ResolveCode(
            new ShouTech.App.Services.InfoRef(
                ShouTech.App.Services.InfoKind.Material, Code: "M-200")));
        Assert.Null(ShouTech.App.Views.Reports.MatMoveEntry.ResolveCode(
            new ShouTech.App.Services.InfoRef(
                ShouTech.App.Services.InfoKind.Account, Code: "1010")));
    }
#endif

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
