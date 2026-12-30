using System;
using System.Collections.Generic;
using System.IO;
#if WINDOWS
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.App.Reporting;
#endif
using Xunit;

namespace Kern.Tests;

/// <summary>Warehouse/inventory window guards (owner defect
/// 2026-12-16: warehouse menu windows almost all did not work, no
/// close/basic buttons; item search Enter must search/open;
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
        // Button contract (2026-12-25, no More): Close is a
        // contract verb kept visible by MinimizePanel; only
        // undeclared extras overflow to the right-click menu
        // anchored on Close, so Close can never be buried.
        Assert.Contains(
            "MainButtonVerbs =\n        { \"New\", \"Edit\", \"Delete\", \"Cancel\", \"Close\" }",
            baseWin);
        var minimize = baseWin.IndexOf("private void MinimizePanel",
            StringComparison.Ordinal);
        Assert.True(minimize >= 0, "MinimizePanel not found");
        var panel = baseWin[minimize..];
        Assert.Contains(
            "MainVerbForSegment(PrimarySegment(b)) == \"Close\"", panel);
        Assert.Contains("anchored on Close", panel);
    }

    [Fact]
    public void RibbonWindowsOpenActiveHeavyPassDeferred()
    {
        // Man 2026-12-25: ribbon windows appeared gray ~1s then
        // activated. Heavy central tree-walk passes must stay out
        // of the synchronous Loaded path (first paint/activation
        // first), queued sliced at Background priority.
        var baseWin = Read("app", "Views", "BaseWin.cs");
        var loaded = baseWin.IndexOf("private void OnBaseLoaded",
            StringComparison.Ordinal);
        var queue = baseWin.IndexOf("QueueCentralPassSlices();",
            loaded, StringComparison.Ordinal);
        Assert.True(loaded >= 0 && queue > loaded);
        var sync = baseWin[loaded..queue];
        Assert.DoesNotContain("AttachGridSearch(this);", sync);
        Assert.DoesNotContain("ApplyCompactFields();", sync);
        Assert.DoesNotContain("EnsureMainButtons();", sync);
        Assert.Contains("DispatcherPriority.Background", baseWin);
        Assert.Contains("WindowOpenTiming", baseWin);
        var visu = Read("app", "SvcApp", "VisuId.cs");
        Assert.Contains("DispatcherPriority.Background", visu);
    }

    [Fact]
    public void ReportWindowsHaveCloseAndEnterSearch()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("_close.Click += (_, _) => Close();", rpt);
        // Arrows/Enter contract (Man 2026-12-30): refresh is not
        // the default button; report Enter executes through the
        // report's own path, never a silent default-button press.
        Assert.DoesNotContain("_refresh.IsDefault = true;", rpt);
        Assert.Contains("EnterContractEnabled => false", rpt);
        // Enter is wired centrally for every filter; item
        // filters additionally open the item search window.
        Assert.Contains("AttachFilterEnter(input, flt.Kind == RptFltKind.Item);", rpt);
        Assert.Contains("input.PreviewKeyDown", rpt);
        Assert.Contains("SerWin.PickItem(this, itemBox.Text)", rpt);
        // Search fields search themselves (owner 2026-12-17/18):
        // no magnifier/lookup button beside a item filter.
        Assert.DoesNotContain("Content = \"...\"", rpt);
        Assert.Contains("SelectionUnit = DataGridSelectionUnit.FullRow", rpt);
    }

[Fact]
    public void ItemSearchWindowOpensEmptyThreeFieldsNoGroup()
    {
        // Owner 2026-12-18: item / class / warehouse search
        // fields only (no items-group field), fields and table
        // empty on open, no freeze from loading everything.
        var win = Read("app", "Views", "MatMoveWin.cs");
        var start = win.IndexOf("class MatListWin", StringComparison.Ordinal);
        var end = win.IndexOf("class MatMoveChartWin", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var mat = win[start..end];
        Assert.Contains("LoadOnOpen => false", mat);
        Assert.Contains("HideAnalysisTab => true", mat);
        Assert.Contains("ItemFilterPicker => false", mat);
        Assert.Contains("Key = \"Item\"", mat);
        Assert.Contains("Key = \"Class\"", mat);
        Assert.Contains("Key = \"Warehouse\"", mat);
        Assert.DoesNotContain("ItemGroup", mat);
        Assert.DoesNotContain("LoadAll", mat);
        Assert.Contains("RptQuery.ItemSearchAsync", mat);
        // Columns: code/name/class/unit/barcode; no items-group
        // field or column (owner 2026-12-18: not essential).
        Assert.Contains("Reports.Col.Class", mat);
        Assert.DoesNotContain("MatCard.Group", mat);
        Assert.DoesNotContain("ItemsGroup", mat);
        Assert.Contains("MatCard.Barcode", mat);

        var rpt = Read("app", "Views", "RptBase.cs");
        // Empty open builds columns/filters without a data query;
        // loads are cancellable and only the latest binds; a
        // hidden analysis tab never recomputes over all rows.
        Assert.Contains("InitializeEmpty", rpt);
        Assert.Contains("_refreshCts?.Cancel();", rpt);
        Assert.Contains("LoadDataAsync(filters, cts.Token)", rpt);
        Assert.DoesNotContain("LoadDataAsync(CollectFilters(), CancellationToken.None)", rpt);
        Assert.Contains("if (HideAnalysisTab || _data is null", rpt);
        Assert.Contains("EnableRowVirtualization = true", rpt);
        // Report buttons: Preview/Print/Close essential (Columns
        // overflows into More), Refresh at the top.
        Assert.Contains("{ \"Common.Preview\", \"Common.Print\", \"Common.Close\" }", rpt);
        Assert.Contains("HasTopRefresh => true", rpt);

        var q = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("ItemSearchAsync", q);
        Assert.Contains("kind = 'class'", q);
        // Sync-over-async choice loaders must not deadlock the UI.
        Assert.Contains("ConfigureAwait(false)", q);
    }

    [Fact]
    public void ItemMovementChartIsGraphWithSeriesChecks()
    {
        // Owner 2026-12-25: مخطط حركة مادة is a graph, not a
        // table with a lone year field. Item search, stacked
        // from/to, warehouse/unit, many small series check boxes
        // (sale/purchase/returns/offers/orders/balance/avg/value),
        // chart above the monthly table, options persisted.
        var win = Read("app", "Views", "MatMoveWin.cs");
        var start = win.IndexOf("class MatMoveChartWin", StringComparison.Ordinal);
        var end = win.IndexOf("class MatMoveFlt", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var chart = win[start..end];
        Assert.Contains("BuildChartPanel", chart);
        Assert.Contains("DrawChart", chart);
        Assert.Contains("Polyline", chart);
        Assert.Contains("Key = \"Item\"", chart);
        Assert.Contains("RptFltKind.Item", chart);
        Assert.Contains("Key = \"Warehouse\"", chart);
        Assert.Contains("Key = \"Unit\"", chart);
        foreach (var series in new[]
        {
            "Sales", "Purchases", "SalesReturns", "PurchaseReturns",
            "StockIn", "StockOut", "Transfers", "Adjustments",
            "Offers", "SalesOrders", "PurchaseOrders", "Balance",
            "AvgPrice", "Value"
        })
            Assert.Contains($"\"{series}\"", chart);
        Assert.Contains("RptFltKind.Check", chart);
        Assert.Contains("MatMoveChartOptions", chart);
        Assert.Contains("ItemMovementChartAsync(", chart);
        // From above To in filter order (stacked, owner rule):
        // From is filter 3, To filter 6 in the 3-pair grid.
        Assert.True(chart.IndexOf("Key = \"From\"", StringComparison.Ordinal)
            < chart.IndexOf("Key = \"To\"", StringComparison.Ordinal));

        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("BuildChartPanel() => null", rpt);
        Assert.Contains("OnDataLoaded(_data)", rpt);
        // Series check boxes use the central check-filter size:
        // the 2026-12-25 whole-program proportions pass normalized
        // it to the app font 11 (titles 13), superseding the
        // earlier a-little-smaller 10.
        Assert.Contains("RptFltKind.Check => new CheckBox", rpt);
        Assert.Contains("ResolveFontSize(11)", rpt);

        var q = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("\"QUO\"", q);
        Assert.Contains("\"SO\"", q);
        Assert.Contains("\"PO\"", q);
        Assert.Contains("Opening", q);
    }

    [Fact]
    public void ReadOnlyGridsSelectWholeRowAndCellNeverPaints()
    {
        var engine = Read("app", "SvcApp", "GridEngine.cs");
        // Selection follows IsReadOnly centrally (2026-12-30):
        // construction order must not freeze a report grid into
        // cell selection or an entry grid into FullRow.
        Assert.Contains("NormalizeSelectionContract(grid)", engine);
        var behavior = Read("app", "GrdTbB.cs");
        Assert.Contains("grid.SelectionUnit = DataGridSelectionUnit.FullRow;", behavior);
        Assert.Contains("grid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;", behavior);
        var theme = Read("app", "Themes", "VisuId.xaml");
        var cell = theme.IndexOf("x:Key=\"VisuDataGridCellStyle\"", StringComparison.Ordinal);
        var cellEnd = theme.IndexOf("VisuDataGridNumericCellStyle", cell, StringComparison.Ordinal);
        var cellStyle = theme.Substring(cell, cellEnd - cell);
        // Man 2026-12-26: the cell being written in is never
        // coloured; only the whole selected row paints.
        Assert.DoesNotContain("<Trigger Property=\"IsSelected\"", cellStyle);
        // Editing paints the plain surface, never selection colour;
        // active cell border darkens slightly (Man 2026-12-30).
        Assert.Contains("TableSurfaceBrush", cellStyle);
        Assert.Contains("IsKeyboardFocusWithin", cellStyle);
        Assert.Contains("BorderStrongBrush", cellStyle);
        Assert.Contains("AncestorType={x:Type DataGridRow}", cellStyle);
    }

    [Fact]
    public void ItemSearchEnterSearchesEverywhere()
    {
        Assert.Contains("CommitSearchOnlyAsync", Read("app", "Views", "LookupSuggest.cs"));
        Assert.Contains("TxtSearch_PreviewKeyDown", Read("app", "Views", "MtDrW.xaml.cs"));
        Assert.Contains("BtnClose", Read("app", "Views", "MtDrW.xaml"));
        Assert.Contains("_txtSearch.PreviewKeyDown", Read("app", "Views", "BcdGenWin.cs"));
        // Items Groups: no separate search field; the ItemName
        // column itself is the item search (Man 2026-12-26).
        Assert.Contains("Binding=\"{Binding ItemName", Read("app", "Views", "MtGrW.xaml"));
        var whs = Read("app", "Views", "WhsWin.xaml.cs");
        Assert.Contains("itemFilter.PreviewKeyDown", whs);
        Assert.Contains("_sourceItem.PreviewKeyDown", whs);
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
        // SYS-0002 family (Man 2026-12-25): SerWin handlers never
        // reach the dispatcher unhandled, and row selection is
        // SelectionUnit-safe (Cell grids select the cell).
        Assert.Contains("SelectRowItem", ser);
        Assert.Contains("ClearRowSelection", ser);
        Assert.Contains("DataGridSelectionUnit.Cell", ser);
        Assert.DoesNotContain("DgResults.SelectedIndex =", ser);
        Assert.Contains("catch (Exception ex) { LogError(nameof(TxtSearch_TextChanged), ex); }", ser);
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
            "Inventory.ItemCard", "Inventory.ClassCard",
            "Inventory.WarehouseCard", "Inventory.ItemGroups",
            "Inventory.ItemTree"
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
        // Enter on unit/color/size/barcode shows that item's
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
        Assert.Contains("SearchRowItem(row, query)", bar);
        // 2026-12-25: unit/color/size/barcode are search-and-insert
        // text cells, no combos — Enter/cell-commit searches the
        // typed part within the item's values and inserts it.
        Assert.Contains("SearchColumn(\"Invoice.Col.Unit\"", bar);
        Assert.Contains("SearchColumn(\"Inventory.Barcode\"", bar);
        Assert.Contains(
            "_scheduleGrid.PreviewKeyDown += ScheduleGrid_PreviewKeyDown", bar);
        Assert.Contains("SearchInsertCell(row, columnIndex, query)", bar);
        Assert.DoesNotContain("combo.IsDropDownOpen", bar);
        Assert.Contains("SwitchVariant(row)", bar);
        Assert.Contains("UnitBarcodes(item)", bar);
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
        // ancestor use left in the file is the item-picker
        // ItemsSource reaching ItemSuggestions from inside a
        // cell DataTemplate, whose DataContext is the row.
        var navStart = cat.IndexOf("RecordNavigationBar", StringComparison.Ordinal);
        var navEnd = cat.IndexOf("BtnNavLast", navStart, StringComparison.Ordinal);
        Assert.True(navStart >= 0 && navEnd > navStart, "ClsWin nav bar not found");
        Assert.DoesNotContain("AncestorType", cat.Substring(navStart, navEnd - navStart));
        Assert.DoesNotContain("DgItems", cat);
        Assert.Contains("TreeClasses", cat);
        Assert.Contains("ClipToBounds=\"True\"", cat);
        // 2 MatGroup: tables tight to the window edge.
        var grp = Read("app", "Views", "MtGrW.xaml");
        Assert.Contains("<Grid Margin=\"0\"", grp);
        Assert.Contains("Padding=\"0\"", grp);

        // 3 Barcode generation: narrow read-back-verified write,
        // per-row truthful status (never all Saved on one success).
        var repo = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("public static bool SaveBarcode(long itemId, string? barcode, decimal? priceSale = null)", repo);
        var gen = Read("app", "Views", "BcdGenWin.cs");
        Assert.Contains("results[id] = MatRepo.SaveBarcode(id, barcode);", gen);
        Assert.Contains("BarcodeGen.SaveFailed", gen);
        Assert.DoesNotContain("MatRepo.Save(full, isNew: false)", gen);

        // 4 Barcode design: all company/item data + dates.
        var design = Read("app", "Views", "BcdDesWin.cs");
        foreach (var key in new[]
                 {
                     "COMPANY_NAME", "COMPANY_PHONE", "COMPANY_ADDRESS",
                     "ITEM_CODE", "UNIT", "WHOLESALE_PRICE", "CLASS",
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

        // 7/13 Year-end + planning start from items, so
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
    public void StockReportsExcludeServiceAndDeletedItems()
    {
        var rpt = Read("app", "SvcApp", "Rpt.cs");
        // One central predicate, appended by every stock query.
        Assert.Contains("private static string StockedOnly(string alias = \"m\")", rpt);
        Assert.Contains("LOWER(COALESCE({alias}.item_type, '')) NOT IN ('service', 'nonstock'", rpt);
        // Balance/movement/batch stock reports all carry it (the
        // siblings StockBalances got first, the rest leaked legacy
        // service rows): balances, moves, group moves, adjustments,
        // chart, expired, batch, stagnant, most-active, comparison,
        // negative, branch, serial moves, shortages.
        var uses = System.Text.RegularExpressions.Regex.Matches(
            rpt, "\\{StockedOnly\\(\\)\\}").Count;
        Assert.True(uses >= 13, $"StockedOnly used {uses} times, expected >= 13 stock queries");
        // Service-items report also honors the Service TYPE.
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
        Assert.Contains("FROM item_group_items gi", rpt);
        Assert.Contains("g.kind = 'itemsGroup'", rpt);
        var repo = Read("app", "SvcApp", "MatGroupRepo.cs");
        Assert.Contains("LoadMemberIdsByCode()", repo);
        Assert.DoesNotContain("LoadMemberIdsByCode()",
            Read("app", "Views", "MatMoveWin.cs"));
        // Price list group filter removed (Man 2026-12-18:
        // items-group field not essential in most windows).
        Assert.DoesNotContain("LoadMemberIdsByCode()",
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
            "UPDATE items SET group_code = $new WHERE company_id = $co AND group_code = $old;\n\t\t\t\t\t\tUPDATE items SET class_code",
            repo);
        // Update never converts kind.
        Assert.Contains("rec.Kind = storedKind;", repo);
        // Delete guard kind-scoped + membership rows block.
        Assert.Contains("FROM item_group_items WHERE company_id = $co AND group_id = $id", repo);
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
        // Item directory: search field searches itself, no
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
    public void DefinitionItemKeyEnterSearchesItems()
    {
        var def = Read("app", "Views", "DefMgW.cs");
        Assert.Contains("IsItemKeyColumn(column.Name)", def);
        Assert.Contains("SerWin.PickItem(this, q)", def);
        Assert.Contains("DefSets.ItemDiscounts", def);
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
        Assert.DoesNotContain("itemLookup", whs);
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
        Assert.Contains("SetCellMenuFactory", whs);
        Assert.Contains("StockCountMarkVerified", whs);
        Assert.Contains("StockCountOnlyDifferences", whs);
        Assert.Contains("Item Inventory Count",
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
        Assert.Contains("MatRepo.UnitsOf(item)", pos);
        Assert.DoesNotContain("(item.Unit5, item.Unit5Factor)", pos);
        Assert.Contains("ExpandItemUnitColumns", dtex);
        Assert.Contains("ApplyImportedItemUnits", dtex);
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
        }
        DataExportSvc.ApplyImportedItemUnits(values);
        var json = Assert.IsType<string>(values["units_json"]);
        Assert.Contains("\"UnitName\":\"U20\"", json);
        Assert.Contains("\"Barcode\":\"BC20\"", json);
        Assert.False(values.ContainsKey("unit20"));
        Assert.Equal("U5", values["unit5"]);
        Assert.True(DataExportSvc.IsDynamicUnitField("unit20_factor"));
        Assert.False(DataExportSvc.IsDynamicUnitField("unit20_usage"));
    }

    [Fact]
    public void ExportUnitColumnsAreDynamicNeverFixedFive()
    {
        // Owner 2026-12-18: exported file still showed unit1..unit5
        // for a one-unit item. Columns must be unit1..unitN with
        // N = max units among exported items.
        var expand = typeof(DataExportSvc).GetMethod(
            "ExpandItemUnitColumns",
            System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.NonPublic)!;
        (string[] Fields, List<IReadOnlyDictionary<string, object?>> Rows) Run(int units)
        {
            var json = "[" + string.Join(",", Enumerable.Range(1, units)
                .Select(n => $"{{\"UnitName\":\"U{n}\",\"Factor\":{n}}}")) + "]";
            var columns = new[]
            {
                new RptCol { Key = "Column1", HeaderTextKey = "item_id" },
                new RptCol { Key = "Column2", HeaderTextKey = "name" },
                new RptCol { Key = "Column3", HeaderTextKey = "units_json" },
                new RptCol { Key = "Column4", HeaderTextKey = "unit5_factor" }
            };
            var rows = new List<IReadOnlyDictionary<string, object?>>
            {
                new Dictionary<string, object?>
                {
                    ["Column1"] = 1L, ["Column2"] = "Laptop",
                    ["Column3"] = json, ["Column4"] = 0m
                }
            };
            var result = expand.Invoke(null, new object[] { columns, rows })!;
            var tuple = ((RptCol[] Columns, List<IReadOnlyDictionary<string, object?>> Rows))result;
            return (tuple.Columns.Select(c => c.HeaderTextKey).ToArray(), tuple.Rows);
        }

        var twenty = Run(20);
        Assert.Contains("unit20", twenty.Fields);
        Assert.Contains("unit20_factor", twenty.Fields);
        Assert.DoesNotContain("unit21", twenty.Fields);
        Assert.DoesNotContain("units_json", twenty.Fields);

        var one = Run(1);
        Assert.Contains("unit1", one.Fields);
        Assert.DoesNotContain("unit2", one.Fields);
        Assert.DoesNotContain("unit5_factor", one.Fields);
    }

    [Fact]
    public void ImportMapsTrimmedReorderedAndLegacyHeaders()
    {
        // Owner 2026-12-18: import accepts a file without the
        // empty columns, in any order, mapping by header name;
        // pre-rename material_id still lands in item_id.
        var headers = new[] { "name", "item_id", "unit20" };
        var fields = new[] { "name", "item_id", "unit20" };
        Assert.Equal("item_id",
            DataExportSvc.ResolveImportField("material_id", headers, fields, "items"));
        Assert.Equal("unit20",
            DataExportSvc.ResolveImportField("Unit20", headers, fields, "items"));
        Assert.Equal("name",
            DataExportSvc.ResolveImportField("name", headers, fields, "items"));
    }

    [Fact]
    public void DateTimeStorageGuards()
    {
        // Microsoft.Data.Sqlite 10: no Pre10TimeZoneHandling
        // permanent switch, no offset-ambiguous reader calls;
        // business dates are local calendar dates (yyyy-MM-dd)
        // so Asia/Kuwait (+03) never shifts an invoice day.
        var numWords = Read("app", "SvcApp", "NumWords.cs");
        Assert.DoesNotContain("Pre10TimeZoneHandling", numWords);
        var kuwait = TimeZoneInfo.FindSystemTimeZoneById(
            OperatingSystem.IsWindows() ? "Arab Standard Time" : "Asia/Kuwait");
        var local = new DateTime(2026, 12, 18, 0, 30, 0, DateTimeKind.Unspecified);
        var businessDate = local.ToString("yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("2026-12-18", businessDate);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, kuwait);
        Assert.Equal(new DateTime(2026, 12, 17, 21, 30, 0, DateTimeKind.Utc), utc);
        Assert.Equal(local, TimeZoneInfo.ConvertTimeFromUtc(utc, kuwait));
    }

    [Fact]
    public void NoMaterialNamingInExportOrEnglishUi()
    {
        // Owner 2026-12-18: items in the whole project, not
        // materials; class for صنف. Legacy import aliases and
        // "materialize", and the manufacturing accounting term
        // "raw materials" (not the item entity) are the only
        // justified residuals.
        foreach (var text in new[]
                 {
                     Read("app", "SvcApp", "DtExS.cs"),
                     Read("app", "Resources", "Lang", "En.json")
                 })
        {
            var cleaned = text
                .Replace("raw materials", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("materialize", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("materialized", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("materialid", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("material_", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("Products", string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("material", cleaned, StringComparison.OrdinalIgnoreCase);
        }
    }
[Fact]
    public async Task ItemSearchEmptyUntilRequested()
    {
        // Owner 2026-12-18 freeze: opening/refreshing with no
        // request must load nothing even over a large catalogue;
        // a item, class, or warehouse request loads exactly
        // its items (class = صنف, never items group; service
        // item is never warehouse stock).
        var root = Path.Combine(Path.GetTempPath(), "matsrch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "matsrch.db");
        const string co = "MS-CO";
        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = dbPath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
        AppState.SetCompany(co, "MS Co", "MS Co");

        void Exec(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={dbPath};");
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (1, '{co}', 'WH-01', 'Main', 'Main Store', 1, 0), (2, '{co}', 'WH-02', 'Branch', 'Branch Store', 1, 0);");
        Exec($"INSERT INTO item_groups (group_id, company_id, group_code, group_name, group_name_en, kind, is_deleted) VALUES (11, '{co}', 'CLS-JUICE', 'Juices', 'Juices', 'class', 0), (12, '{co}', 'CLS-DAIRY', 'Dairy', 'Dairy', 'class', 0), (13, '{co}', 'GRP-OFFER', 'Today Offer', 'Today Offer', 'itemsGroup', 0), (14, '{co}', 'CLS-FILL', 'Filler Class', 'Filler Class', 'class', 0);");
        Exec($"""
            INSERT INTO items (item_id, company_id, code, name, class_code, group_code, default_unit, unit1, unit1_barcode, price_list, default_warehouse, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES
            (1, '{co}', 'M-001', 'Orange Juice', 'CLS-JUICE', 'GRP-OFFER', 'bottle', 'bottle', '111', 5, 'WH-01', 1, 0, 'WeightedAvg', 0, 0),
            (2, '{co}', 'M-002', 'Apple Juice', 'CLS-JUICE', 'CLS-DAIRY', 'bottle', 'bottle', '987654', 6, NULL, 1, 0, 'WeightedAvg', 0, 0),
            (3, '{co}', 'M-003', 'Cheese', 'CLS-DAIRY', NULL, 'kg', 'kg', '333', 20, NULL, 1, 0, 'WeightedAvg', 0, 0),
            (4, '{co}', 'M-004', 'Delivery Service', 'CLS-DAIRY', NULL, 'trip', 'trip', '', 10, 'WH-01', 0, 1, 'WeightedAvg', 0, 0),
            (5, '{co}', 'M-005', 'Milk', 'CLS-DAIRY', NULL, 'liter', 'liter', '555', 3, 'WH-02', 1, 0, 'WeightedAvg', 0, 0),
            (6, '{co}', 'M-006', 'Orange Deleted', 'CLS-JUICE', NULL, 'bottle', 'bottle', '666', 5, 'WH-01', 1, 0, 'WeightedAvg', 0, 1),
            (7, 'OTHER-CO', 'M-007', 'Orange Other', 'CLS-JUICE', NULL, 'bottle', 'bottle', '777', 5, 'WH-01', 1, 0, 'WeightedAvg', 0, 0);
            """);
        Exec($"INSERT INTO item_group_items (company_id, group_id, item_id) VALUES ('{co}', 13, 3);");
        Exec($"INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, is_deleted) VALUES ('{co}', 1, 2, 9, 0), ('{co}', 2, 3, 4, 0);");
        // Large catalogue: 20,000 filler items in their own class.
        Exec($"""
            WITH RECURSIVE seq(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM seq WHERE n < 20000)
            INSERT INTO items (item_id, company_id, code, name, class_code, default_unit, unit1, is_stocked, is_service, cost_method, allow_negative, is_deleted)
            SELECT 100000 + n, '{co}', 'FILL-' || n, 'Filler ' || n, 'CLS-FILL', 'pcs', 'pcs', 1, 0, 'WeightedAvg', 0, 0 FROM seq;
            """);

        string[] Codes(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
            => rows.Select(r => Convert.ToString(r["Code"]) ?? "").ToArray();

        // No request: empty, despite 20k items in the company.
        var sw = Stopwatch.StartNew();
        Assert.Empty(await RptQuery.ItemSearchAsync(null, null, null, CancellationToken.None));
        Assert.Empty(await RptQuery.ItemSearchAsync("", " ", "", CancellationToken.None));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5),
            $"empty request took {sw.Elapsed}; it must not scan the catalogue");

        // One item by name fragment / barcode.
        var orange = await RptQuery.ItemSearchAsync("orange", null, null, CancellationToken.None);
        Assert.Equal(new[] { "M-001" }, Codes(orange));
        Assert.Equal("Juices", Convert.ToString(orange[0]["ClassName"]));
        Assert.False(orange[0].ContainsKey("ItemsGroup"));
        var byBarcode = await RptQuery.ItemSearchAsync("987654", null, null, CancellationToken.None);
        Assert.Equal(new[] { "M-002" }, Codes(byBarcode));

        // A class loads its items; an items-group name is
        // not a class and loads nothing through the class field.
        var juices = await RptQuery.ItemSearchAsync(null, "Juices", null, CancellationToken.None);
        Assert.Equal(new[] { "M-001", "M-002" }, Codes(juices));
        Assert.Empty(await RptQuery.ItemSearchAsync(null, "Today Offer", null, CancellationToken.None));
        var cheese = await RptQuery.ItemSearchAsync("Cheese", null, null, CancellationToken.None);
        Assert.Equal("Dairy", Convert.ToString(cheese[0]["ClassName"]));

        // A warehouse loads all its items: default-warehouse
        // stocked items plus balance holders; the service
        // item with that default warehouse is not stock.
        var main = await RptQuery.ItemSearchAsync(null, null, "Main", CancellationToken.None);
        Assert.Equal(new[] { "M-001", "M-002" }, Codes(main));
        var branch = await RptQuery.ItemSearchAsync(null, null, "WH-02", CancellationToken.None);
        Assert.Equal(new[] { "M-003", "M-005" }, Codes(branch));

        // Large class request completes and returns its class only.
        sw.Restart();
        var filler = await RptQuery.ItemSearchAsync(null, "CLS-FILL", null, CancellationToken.None);
        sw.Stop();
        Assert.Equal(20000, filler.Count);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30),
            $"20k class search took {sw.Elapsed}");
    }
#endif


    // ---- Item Movement (owner 2026-12-18) ----

    [Fact]
    public void ItemMovementFilterTabsAndNoItemsGroup()
    {
        var win = Read("app", "Views", "MatMoveWin.cs");
        // Small Phenix filter tabs above the fields, each tab with
        // filters/search fields and its own date from-to.
        Assert.Contains("TabOperation", win);
        Assert.Contains("TabDocument", win);
        Assert.Contains("TabItem", win);
        Assert.Contains("Key = \"DocFrom\"", win);
        Assert.Contains("Key = \"MatFrom\"", win);
        // Class/item/date/type filters only: NO Items-group
        // filter field (owner 2026-12-18 10:14).
        Assert.Contains("RptFltKind.ItemClass", win);
        var matMove = win[win.IndexOf("public sealed class MatMoveWin", StringComparison.Ordinal)..];
        matMove = matMove[..matMove.IndexOf("Inventory.ItemGroupMovement", StringComparison.Ordinal)];
        Assert.DoesNotContain("ItemGroup", matMove);
        // Full window size opening (owner 2026-12-18 10:15).
        Assert.Contains("WorkAreaCapExempt => true", matMove);
        Assert.Contains("SystemParameters.WorkArea", matMove);
        Assert.Contains("MatMoveWinFull", matMove);
        // Row drill opens the source document.
        Assert.Contains("OnRowDrill", matMove);
        Assert.Contains("new InvoiceWin(docId", matMove);
    }

    [Fact]
    public void ItemMovementRightMouseEntryIsCentral()
    {
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("Reports.MatMoveEntry.ResolveCode(moveRef)", baseWin);
        Assert.Contains("Inventory.ItemMovement", baseWin);
        var grid = Read("app", "GrdTbB.cs");
        Assert.Contains("MatMoveEntry.ResolveCode(", grid);
        Assert.Contains("grid.SelectedItem", grid);
        var win = Read("app", "Views", "MatMoveWin.cs");
        Assert.Contains("public static class MatMoveEntry", win);
        Assert.Contains("InfoKind.Item", win);
        Assert.Contains("\"ItemCode\"", win);
    }

    [Fact]
    public void ItemMovementQueryCoversServiceAndAllTypes()
    {
        var q = Read("app", "SvcApp", "Rpt.cs");
        var start = q.IndexOf("public sealed record MatMoveQuery", StringComparison.Ordinal);
        var end = q.IndexOf("Item GROUP movement", StringComparison.Ordinal);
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
    public void ItemMovementDefaultsToEverything()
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
    public void ItemMovementTypeFiltersNarrow()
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
    public void ItemMovementTabDatesIntersect()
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
    public void ItemMovementEntryRegistryResolvesRows()
    {
        var dict = new Dictionary<string, object?> { ["ItemCode"] = "M-100" };
        Assert.Equal("M-100",
            ShouTech.App.Views.Reports.MatMoveEntry.RowItemCode(dict));
        Assert.Null(ShouTech.App.Views.Reports.MatMoveEntry.RowItemCode(
            new Dictionary<string, object?> { ["AccountCode"] = "1010" }));
        Assert.Null(ShouTech.App.Views.Reports.MatMoveEntry.ResolveCode(null));
        Assert.Equal("M-200", ShouTech.App.Views.Reports.MatMoveEntry.ResolveCode(
            new ShouTech.App.Services.InfoRef(
                ShouTech.App.Services.InfoKind.Item, Code: "M-200")));
        Assert.Null(ShouTech.App.Views.Reports.MatMoveEntry.ResolveCode(
            new ShouTech.App.Services.InfoRef(
                ShouTech.App.Services.InfoKind.Account, Code: "1010")));
    }
#endif

    // Owner live error 2026-12-25: INV-CNT-002 "already the
    // logical child of another element" - costCenterRow was
    // added to Advanced, removed from the wrong parent, then
    // added to searchStack. Header rows parent exactly once.
    [Fact]
    public void StockCountHeaderRowsAreParentedExactlyOnce()
    {
        var code = Read("app", "Views", "WhsWin.xaml.cs");
        var start = code.IndexOf("public static void OpenStockCount",
            StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = code.IndexOf("private sealed class StockCountRow",
            start, StringComparison.Ordinal);
        Assert.True(end > start);
        var segment = code.Substring(start, end - start);
        // Modeless (Man 2026-12-30): result travels by callback,
        // never by a modal DialogResult.
        Assert.Contains("Action<bool>? onClosed", segment);
        Assert.DoesNotContain("dialog.DialogResult", segment);
        foreach (var row in new[]
                 {
                     "warehouseRow", "itemSearchRow",
                     "classSearchRow", "costCenterRow"
                 })
        {
            var adds = 0;
            var at = 0;
            while ((at = segment.IndexOf(
                       $".Children.Add({row})", at,
                       StringComparison.Ordinal)) >= 0)
            {
                adds++;
                at++;
            }
            Assert.True(adds == 1,
                $"{row} parented {adds} times, expected exactly once");
            Assert.DoesNotContain($".Children.Remove({row})", segment,
                StringComparison.Ordinal);
        }
        Assert.Contains("searchStack.Children.Add(costCenterRow)",
            segment, StringComparison.Ordinal);
        Assert.DoesNotContain("advPanel.Children.Add(costCenterRow)",
            segment, StringComparison.Ordinal);
    }


    // Man 2026-12-25: every Warehouse window must express its
    // purpose. Item comparison chooses 2+ items in the first
    // (options) window; no warehouse report opens with an empty,
    // unrelated options window; service items show no stock.
    [Fact]
    public void WarehouseWindowsExpressTheirPurpose()
    {
        var mat = Read("app", "Views", "MatMoveWin.cs");
        var compareStart = mat.IndexOf("public sealed class MatCompareWin",
            StringComparison.Ordinal);
        var compareEnd = mat.IndexOf("public sealed class MatListWin",
            compareStart, StringComparison.Ordinal);
        var compare = mat.Substring(compareStart, compareEnd - compareStart);
        for (var i = 1; i <= 6; i++)
            Assert.Contains($"Key = \"Item{i}\"", compare, StringComparison.Ordinal);
        Assert.Contains("ItemCompareSelectedAsync", compare, StringComparison.Ordinal);
        Assert.DoesNotContain("P2From", compare, StringComparison.Ordinal);
        foreach (var column in new[]
                 {
                     "QtySold", "Revenue", "QtyPurchased", "PurchaseAmount",
                     "QtySalesReturn", "QtyPurchaseReturn", "MoveCount",
                     "Turnover", "DaysCover", "Stagnation", "OnHand"
                 })
            Assert.Contains($"\"{column}\"", compare, StringComparison.Ordinal);

        foreach (var window in new[]
                 {
                     "BatchBalWin", "BranchMatWin", "ExpiredWin",
                     "NegativeStockWin", "ServiceMatWin"
                 })
        {
            var start = mat.IndexOf($"public sealed class {window}",
                StringComparison.Ordinal);
            Assert.True(start >= 0, window);
            var segment = mat.Substring(start,
                Math.Min(6000, mat.Length - start));
            Assert.DoesNotContain("Filters = Array.Empty<RptFlt>()",
                segment, StringComparison.Ordinal);
        }

        var serviceStart = mat.IndexOf("public sealed class ServiceMatWin",
            StringComparison.Ordinal);
        var serviceEnd = mat.IndexOf("public sealed class ShortListWin",
            serviceStart, StringComparison.Ordinal);
        var service = mat.Substring(serviceStart, serviceEnd - serviceStart);
        Assert.DoesNotContain("\"QtyIn\"", service, StringComparison.Ordinal);
        Assert.DoesNotContain("\"QtyOut\"", service, StringComparison.Ordinal);
        Assert.Contains("\"QtySold\"", service, StringComparison.Ordinal);
        Assert.Contains("\"QtyPurchased\"", service, StringComparison.Ordinal);

        var sup = Read("app", "Views", "SupAgingWin.cs");
        var ageStart = sup.IndexOf("public sealed class InvoiceAgeWin",
            StringComparison.Ordinal);
        var age = sup.Substring(ageStart, Math.Min(5000, sup.Length - ageStart));
        Assert.Contains("Key = \"AsOf\"", age, StringComparison.Ordinal);
        Assert.DoesNotContain("Filters = Array.Empty<RptFlt>()",
            age, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
    [Fact]
    public void AnalysisTabNeverUsesCellSelectionUnitOrDialogCascade()
    {
        // Man 2026-12-25: invoice-aging / service-items Analysis
        // queued repeated SYS-0002 dialogs then crashed. Root:
        // pivot SelectionUnit.Cell + central row selection throws.
        var analysis = Read("app", "Views", "RptAnV.cs");
        Assert.DoesNotContain(
            "SelectionUnit = DataGridSelectionUnit.Cell;", analysis);
        Assert.Contains(
            "_pivotGrid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;",
            analysis);
        // Responsive: controls wrap (no horizontal scroll hiding
        // fields), chart stacks under the pivot when narrow.
        Assert.DoesNotContain("HorizontalScrollBarVisibility = ScrollBarVisibility.Auto",
            analysis);
        Assert.Contains("ApplyResponsive", analysis);
        Assert.Contains("_narrowLayout", analysis);
        // Central selection never assigns SelectedItem outside the
        // SelectionUnit-aware helper.
        var behavior = Read("app", "GrdTbB.cs");
        Assert.Contains("internal static void SelectItem", behavior);
        Assert.Contains(
            "grid.SelectionUnit == DataGridSelectionUnit.Cell", behavior);
        var assigns = 0;
        foreach (var line in behavior.Split('\n'))
            if (line.Contains("grid.SelectedItem =") &&
                !line.Contains("grid.SelectedItem =="))
                assigns++;
        Assert.True(assigns <= 2,
            $"SelectedItem assigned {assigns} times outside SelectItem");
        var search = Read("app", "SvcApp", "GridSearchBehavior.cs");
        Assert.Contains("DataGridTableBehavior.SelectItem(_grid, item)", search);
        // Global error dialog: single + same-code burst dedupe.
        var app = Read("App.xaml.cs");
        Assert.Contains("_errorDialogOpen", app);
        Assert.Contains("_lastErrorDialogCode", app);
        Assert.Contains("TimeSpan.FromSeconds(15)", app);
        // Report filters scroll inside a capped host on shrink.
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("MaxHeight = 150", rpt);
    }

}
