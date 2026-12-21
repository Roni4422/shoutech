using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using ShouTech.App.Services;
using ShouTech.App.Interaction;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Manufacturing order (RS-8 + staged workflow, migration 058). The
/// header links a BOM (Fetch explodes it into the lines), planned
/// start/end dates, a sales order, a cost center and split warehouses
/// (source / WIP / target / scrap, defaulting from the header
/// warehouse); the finished item and line items are picked from the
/// material master, not free-typed. Lines carry required vs consumed /
/// produced quantities, a per-line source warehouse, a BOUND standard
/// unit cost column (sweep MFG-4) and by-product lines with a cost
/// share. Workflow: Save (Draft) → Confirm → Issue (partial, repeated)
/// → Return unused material to stock (stage 6 de-issue)
/// → Finish (partial receipts, by-products, scrap) → Close (variance
/// settled), or Cancel (full symmetric reversal). The legacy one-step
/// Post remains for simple Draft orders and shares the same valuation
/// engine + GlPosting as the staged path. Print follows the JrnWin
/// A4 pattern.
/// </summary>
public sealed class MfgWin : BaseWin
{
    protected override string? ScheduleTintName => "Green";

    private readonly TextBox _txtDocNo = new();
    private readonly DatePicker _dtDate = new() { SelectedDate = DateTime.Today };
    private readonly ComboBox _txtItem = new() { IsEditable = true };
    private readonly TextBox _txtItemName = new();
    private readonly TextBox _txtQty = new() { Text = "1" };
    private readonly TextBox _txtUnit = new() { Text = "PCS" };
    private readonly TextBox _txtWhs = new();
    private readonly TextBox _txtOverheads = new() { Text = "0.00" };
    private readonly TextBox _txtStdCost = new() { Text = "0.00" };
    private readonly TextBox _txtNotes = new();
    private readonly ComboBox _cmbBom = new() { IsEditable = true };
    private readonly DatePicker _dtPlannedStart = new();
    private readonly DatePicker _dtPlannedEnd = new();
    private readonly TextBox _txtSalesOrder = new();
    private readonly TextBox _txtCostCenter = new();
    private readonly TextBox _txtSourceWhs = new();
    private readonly TextBox _txtWipWhs = new();
    private readonly TextBox _txtTargetWhs = new();
    private readonly TextBox _txtScrapWhs = new();
    private readonly TextBox _txtFinishQty = new() { Text = "0" };

    private readonly Button _btnNew = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnPost = new();
    private readonly Button _btnCancelOrder = new();
    private readonly Button _btnAddItem = new();
    private readonly Button _btnRemItem = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnFetchBom = new();
    private readonly Button _btnConfirm = new();
    private readonly Button _btnIssue = new();
    private readonly Button _btnReturn = new();
    private readonly Button _btnFinish = new();
    private readonly Button _btnCloseOrder = new();

    private readonly List<Bom> _bomOptions = new();
    private readonly List<MfgMaterialOption> _materialOptions = new();
    private Guid? _bomId;
    private int? _bomVersion;

    private readonly TextBlock _lblTotCost = new();
    private readonly TextBlock _lblUnitCost = new();
    private readonly TextBlock _lblStatus = new();

    private readonly DataGrid _grid = new();
    private DataGridTextColumn _itemNameColumn = null!;
    private DataGridTextColumn _itemCodeColumn = null!;
    private LookupSuggest<MfgMaterialOption>? _lineMaterialSuggest;
    private readonly ObservableCollection<MfgItemVm> _items = new();
    private Guid? _currentId;
    private int _storedDocNo;
    private string _editSnapshot = string.Empty;
    private string _status = MfgOrderStatuses.Draft;

    public MfgWin()
    {
        Width = 920;
        Height = 580;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        ApplyLocalizedText();
        ResetOrder();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.OrderView))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshShellOptionsAsync();
        if (!_currentId.HasValue)
            await RefreshNextDocNoAsync();
    }

    /// <summary>Loads the material + BOM pickers from the shell's live
    /// company context (BomService reads the current company's data).</summary>
    private async Task RefreshShellOptionsAsync()
    {
        try
        {
            if (AppHost.Boms is not { } boms || string.IsNullOrWhiteSpace(CurrentCompanyCode))
                return;
            var materials = await boms.GetMaterialOptionsAsync(CurrentCompanyCode);
            _materialOptions.Clear();
            _materialOptions.AddRange(materials);
            _txtItem.ItemsSource = _materialOptions.Select(m => m.Code).ToList();
            var bomList = await boms.GetAllAsync(CurrentCompanyCode);
            _bomOptions.Clear();
            _bomOptions.AddRange(bomList);
            _cmbBom.ItemsSource = _bomOptions.Select(b => $"{b.MaterialCode} v{b.Version}").ToList();
        }
        catch (Exception ex)
        {
            ReportFailure("LoadPickers", ex);
        }
    }

    private string CurrentSerialNumber()
        => _storedDocNo.ToString(CultureInfo.InvariantCulture);

    private string CaptureEditState()
        => string.Join("\u001f",
            _txtItem.Text, _txtItemName.Text, _txtQty.Text, _txtUnit.Text,
            _txtWhs.Text, _txtOverheads.Text, _txtStdCost.Text, _txtNotes.Text,
            _cmbBom.Text, _txtSalesOrder.Text, _txtCostCenter.Text,
            _txtSourceWhs.Text, _txtWipWhs.Text, _txtTargetWhs.Text,
            _txtScrapWhs.Text,
            string.Join("\u001e", _items.Select(item =>
                $"{item.ItemCode}|{item.ItemName}|{item.Unit}|{item.Qty}|{item.UnitCost}|{item.Warehouse}")));

    private bool ConfirmDiscardEdits()
        => string.Equals(_editSnapshot, CaptureEditState(), StringComparison.Ordinal)
           || DlgSvc.ConfirmDestructive(
               this, T("RecordNavigation.DiscardChanges"),
               T("RecordNavigation.Title"), "Common.Discard", "Discard");

    private async Task<bool> FetchTypedOrderNumberAsync(string typed)
    {
        if (!int.TryParse(typed, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var docNo) || docNo <= 0)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                new InvalidOperationException($"No manufacturing order carries number {typed}."),
                "MfgWin.FetchTypedOrderNumber");
            MessageBox.Show(this, T("RecordNavigation.NotFound"), T("RecordNavigation.Title"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (_currentId.HasValue && docNo == _storedDocNo)
        {
            _txtDocNo.Text = CurrentSerialNumber();
            return true;
        }
        if (!ConfirmDiscardEdits()) return false;
        return await LoadOrderAsync(docNo, suppressNotFound: false);
    }

    private async Task NavigateRecordsAsync(int delta)
    {
        try
        {
            if (AppHost.Manufacturing is not { } service ||
                string.IsNullOrWhiteSpace(CurrentCompanyCode))
                return;
            if (!ConfirmDiscardEdits())
                return;

            var records = (await service.GetAllAsync(CurrentCompanyCode))
                .OrderBy(order => order.DocNo)
                .ToList();
            if (records.Count == 0)
                return;

            var currentIndex = _currentId.HasValue
                ? records.FindIndex(order => order.Id == _currentId.Value)
                : records.Count;
            if (currentIndex < 0)
                currentIndex = records.Count;
            if (currentIndex == records.Count && delta > 0)
                return;
            var targetIndex = ResolveSerialNavigationTarget(currentIndex, records.Count, delta);
            if (targetIndex < 0 || targetIndex == currentIndex || targetIndex >= records.Count)
                return;

            await LoadOrderAsync(records[targetIndex].DocNo, suppressNotFound: false);
            _editSnapshot = CaptureEditState();
        }
        catch (Exception ex)
        {
            ReportFailure("NavigateRecords", ex);
        }
    }

    private async Task RefreshNextDocNoAsync()
    {
        try
        {
            if (AppHost.Manufacturing is { } service && !string.IsNullOrWhiteSpace(CurrentCompanyCode))
            {
                _storedDocNo = await service.GetNextDocNoAsync(CurrentCompanyCode);
                _txtDocNo.Text = CurrentSerialNumber();
                _editSnapshot = CaptureEditState();
            }
        }
        catch (Exception ex)
        {
            // MFG-10a FIX: no silent catch — the failure is reported
            // through the central mechanism (the service still validates
            // again on save; a stale number is corrected there).
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MfgWin.RefreshNextDocNo");
        }
    }

    /// <summary>Loads an existing order by its per-company document number (used by MfgListWin).</summary>
    public async void LoadOrder(int docNo)
        => await LoadOrderAsync(docNo, suppressNotFound: false);

    private async Task<bool> LoadOrderAsync(int docNo, bool suppressNotFound)
    {
        try
        {
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            var order = await service.GetByDocNoAsync(CurrentCompanyCode, docNo);
            if (order is null)
            {
                if (suppressNotFound) return false;
                throw new InvalidOperationException($"{T("MfgOrders.NotFound")}: {docNo}");
            }
            _currentId = order.Id;
            _status = order.Status;
            _storedDocNo = order.DocNo;
            _txtDocNo.Text = CurrentSerialNumber();
            _dtDate.SelectedDate = order.DocDate.ToDateTime(TimeOnly.MinValue);
            _txtItem.Text = order.ItemCode;
            _txtItemName.Text = order.ItemName ?? string.Empty;
            _txtQty.Text = order.Qty.ToString("0.###", CultureInfo.InvariantCulture);
            _txtUnit.Text = order.UnitCode;
            _txtWhs.Text = order.WarehouseCode ?? string.Empty;
            _txtOverheads.Text = order.OverheadAmount.ToString("0.00", CultureInfo.InvariantCulture);
            _txtStdCost.Text = order.StandardUnitCost.ToString("0.00", CultureInfo.InvariantCulture);
            _txtNotes.Text = order.Notes ?? string.Empty;
            _bomId = order.BomId;
            _bomVersion = order.BomVersion;
            _cmbBom.Text = order.BomId is Guid
                ? $"{order.ItemCode} v{order.BomVersion}"
                : string.Empty;
            _dtPlannedStart.SelectedDate = order.PlannedStartDate?.ToDateTime(TimeOnly.MinValue);
            _dtPlannedEnd.SelectedDate = order.PlannedEndDate?.ToDateTime(TimeOnly.MinValue);
            _txtSalesOrder.Text = order.SalesOrderNo ?? string.Empty;
            _txtCostCenter.Text = order.CostCenter ?? string.Empty;
            _txtSourceWhs.Text = order.SourceWarehouseCode ?? string.Empty;
            _txtWipWhs.Text = order.WipWarehouseCode ?? string.Empty;
            _txtTargetWhs.Text = order.TargetWarehouseCode ?? string.Empty;
            _txtScrapWhs.Text = order.ScrapWarehouseCode ?? string.Empty;
            _txtFinishQty.Text = Math.Max(0m, order.Qty - order.ProducedQty).ToString("0.###", CultureInfo.InvariantCulture);
            _items.Clear();
            var lineNo = 0;
            foreach (var line in order.Lines)
                _items.Add(new MfgItemVm
                {
                    Id = line.Id,
                    LineNo = ++lineNo,
                    LineKind = line.LineKind,
                    ItemCode = line.ItemCode,
                    ItemName = line.ItemName ?? string.Empty,
                    Unit = line.UnitCode ?? string.Empty,
                    Qty = line.Qty,
                    ConsumedQty = line.ConsumedQty,
                    ProducedQty = line.ProducedQty,
                    UnitCost = line.UnitCost,
                    StandardUnitCost = line.StandardUnitCost,
                    Warehouse = line.WarehouseCode ?? string.Empty,
                    CostSharePct = line.CostSharePct
                });
            RefreshStageButtons();
            CalculateCost();
            WarnDirty = false;
            _editSnapshot = CaptureEditState();
            return true;
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
            return false;
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnPost, "Vouchers.Post");
        StyleButton(_btnCancelOrder, "MfgOrders.CancelOrder");
        StyleButton(_btnAddItem, "Invoice.AddLine");
        StyleButton(_btnRemItem, "Invoice.RemoveLine");
        StyleButton(_btnPrint, "Invoice.Print");
        StyleButton(_btnFetchBom, "MfgOrder.FetchBom");
        StyleButton(_btnConfirm, "MfgOrder.Confirm");
        StyleButton(_btnIssue, "MfgOrder.Issue");
        StyleButton(_btnReturn, "MfgOrder.ReturnMaterials");
        StyleButton(_btnFinish, "MfgOrder.Finish");
        StyleButton(_btnCloseOrder, "MfgOrder.CloseOrder");

        _btnNew.Click += (_, _) =>
        {
            if (!ConfirmDiscardEdits()) return;
            ResetOrder();
            _ = RefreshNextDocNoAsync();
        };
        _btnSave.Click += async (_, _) => await SaveOrderAsync();
        _btnPost.Click += async (_, _) => await PostOrderAsync();
        _btnCancelOrder.Click += async (_, _) => await CancelOrderAsync();
        _btnPrint.Click += (_, _) => PrintOrder();
        _btnFetchBom.Click += async (_, _) => await FetchBomAsync();
        _btnConfirm.Click += async (_, _) => await ConfirmOrderAsync();
        _btnIssue.Click += async (_, _) => await IssueOrderAsync();
        _btnReturn.Click += async (_, _) => await ReturnOrderAsync();
        _btnFinish.Click += async (_, _) => await FinishOrderAsync();
        _btnCloseOrder.Click += async (_, _) => await CloseOrderAsync();
        _btnAddItem.Click += (_, _) =>
        {
            var item = new MfgItemVm { LineNo = _items.Count + 1, Unit = string.Empty, Qty = 0, UnitCost = 0 };
            _items.Add(item);
            _grid.SelectedItem = item;
            _grid.ScrollIntoView(item, _itemNameColumn);
            _grid.CurrentCell = new DataGridCellInfo(item, _itemNameColumn);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _grid.Focus();
                _grid.BeginEdit();
            }), System.Windows.Threading.DispatcherPriority.Input);
            CalculateCost();
        };
        _btnRemItem.Click += (_, _) =>
        {
            if (_grid.SelectedItem is MfgItemVm selected && _items.Count > 1)
            {
                _items.Remove(selected);
                Renumber();
                CalculateCost();
            }
        };

        foreach (var b in new[] { _btnNew, _btnSave, _btnPost, _btnCancelOrder, _btnAddItem, _btnRemItem, _btnPrint, _btnFetchBom, _btnConfirm, _btnIssue, _btnReturn, _btnFinish, _btnCloseOrder })
            toolbar.Children.Add(b);

        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 4, 0, 0),
            Margin = new Thickness(0, 4, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);

        var footer = new Border
        {
            Margin = new Thickness(0, 4, 0, 0),
            Padding = new Thickness(6, 4, 6, 4),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var footerContent = new DockPanel();
        DockPanel.SetDock(_lblTotCost, Dock.Left);
        DockPanel.SetDock(_lblStatus, Dock.Right);
        footerContent.Children.Add(_lblTotCost);
        footerContent.Children.Add(_lblStatus);
        var footerStack = new StackPanel();
        footerStack.Children.Add(footerContent);
        footerStack.Children.Add(_lblUnitCost);
        footer.Child = footerStack;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(actionBar);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header = one shared column grid (4 pairs), side labels, edges
        // aligned across rows; the memo spans the last three pairs
        // (Phenix rule).
        var headerForm = CreateFormGrid(4);
        headerForm.Margin = new Thickness(0, 0, 0, 3);
        var recordNumberBar = CreateRecordNumberBar(
            _txtDocNo,
            delta => _ = NavigateRecordsAsync(delta),
            FetchTypedOrderNumberAsync,
            CurrentSerialNumber);
        AddFormField(headerForm, 0, 0, "MfgOrder.OrderNo", recordNumberBar);
        AddFormField(headerForm, 0, 1, "MfgOrder.Date", _dtDate);
        AddFormField(headerForm, 0, 2, "MfgOrder.TargetMaterial", _txtItem);
        AddFormField(headerForm, 0, 3, "Invoice.Col.Description", _txtItemName);
        AddFormField(headerForm, 1, 0, "MfgOrder.Quantity", _txtQty);
        AddFormField(headerForm, 1, 1, "MfgOrder.Unit", _txtUnit);
        AddFormField(headerForm, 1, 2, "Invoice.Warehouse", _txtWhs);
        AddFormField(headerForm, 1, 3, "MfgOrder.ExtraCosts", _txtOverheads);
        AddFormField(headerForm, 2, 0, "MfgOrders.StandardUnitCost", _txtStdCost);
        AddFormField(headerForm, 2, 1, "Vouchers.Memo", _txtNotes, spanPairs: 3);
        AddFormField(headerForm, 3, 0, "MfgOrder.Bom", _cmbBom);
        AddFormField(headerForm, 3, 1, "MfgOrder.PlannedStart", _dtPlannedStart);
        AddFormField(headerForm, 3, 2, "MfgOrder.PlannedEnd", _dtPlannedEnd);
        AddFormField(headerForm, 3, 3, "MfgOrder.SalesOrder", _txtSalesOrder);
        AddFormField(headerForm, 4, 0, "MfgOrder.CostCenter", _txtCostCenter);
        AddFormField(headerForm, 4, 1, "MfgOrder.SourceWarehouse", _txtSourceWhs);
        AddFormField(headerForm, 4, 2, "MfgOrder.WipWarehouse", _txtWipWhs);
        AddFormField(headerForm, 4, 3, "MfgOrder.TargetWarehouse", _txtTargetWhs);
        AddFormField(headerForm, 5, 0, "MfgOrder.ScrapWarehouse", _txtScrapWhs);
        AddFormField(headerForm, 5, 1, "MfgOrder.FinishQty", _txtFinishQty);
        _cmbBom.SelectionChanged += (_, _) => OnBomSelectionChanged();
        _txtItem.SelectionChanged += (_, _) => SyncFinishedItemName();
        Grid.SetRow(headerForm, 0);
        body.Children.Add(headerForm);

        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");
        _grid.ItemsSource = _items;
        GridEngine.ApplyStandard(_grid, "TableSurfaceBrush", "TableAlternateRowBrush");
        DataGridTableBehavior.EnableTrailingBlankRow(
            _grid,
            () => new MfgItemVm { LineNo = _items.Count + 1, LineKind = MfgLineKinds.Raw, Qty = 0, Unit = string.Empty },
            item => item is MfgItemVm row
                && string.IsNullOrWhiteSpace(row.ItemCode)
                && string.IsNullOrWhiteSpace(row.ItemName)
                && row.Qty == 0
                && row.UnitCost == 0
                && string.IsNullOrWhiteSpace(row.Warehouse),
            () => !_grid.IsReadOnly);

        // Material name is the first data column. The row header carries
        // the line number; selecting a material fills its code, unit and
        // current/standard cost in the dependent columns.
        _itemNameColumn = TextCol(nameof(MfgItemVm.ItemName), 230);
        _itemCodeColumn = TextCol(nameof(MfgItemVm.ItemCode), 120, readOnly: true);
        _grid.Columns.Add(_itemNameColumn);
        _grid.Columns.Add(_itemCodeColumn);
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.LineKind), 80));
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.Unit), 70));
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.QtyText), 90));
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.ConsumedText), 90, readOnly: true));
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.StageQtyText), 90));
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.CostText), 100));
        // MFG-4 FIX: the standard unit cost column is BOUND (the VM
        // property existed for releases with no column binding it).
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.StdCostText), 100));
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.Warehouse), 90));
        _grid.Columns.Add(TextCol(nameof(MfgItemVm.ShareText), 70));
        _grid.Columns.Add(new DataGridTextColumn
        {
            Binding = new Binding(nameof(MfgItemVm.TotalCostText)) { Mode = BindingMode.OneWay },
            Width = 110,
            IsReadOnly = true
        });
        _grid.PreparingCellForEdit += AttachLineMaterialSuggestions;
        _grid.CellEditEnding += OnLineCellEditEnding;
        _txtQty.TextChanged += (_, _) => CalculateCost();
        _txtOverheads.TextChanged += (_, _) => CalculateCost();
        Grid.SetRow(_grid, 1);
        body.Children.Add(_grid);

        root.Children.Add(body);
        Content = root;
    }

    private void AttachLineMaterialSuggestions(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (!ReferenceEquals(e.Column, _itemNameColumn)
            || e.EditingElement is not TextBox editor
            || e.Row.Item is not MfgItemVm line)
            return;

        _lineMaterialSuggest?.Detach();
        _lineMaterialSuggest = new LookupSuggest<MfgMaterialOption>(
            editor,
            query => Task.FromResult<IReadOnlyList<MfgMaterialOption>>(
                _materialOptions
                    .Where(option =>
                        (option.Name?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)
                        || option.Code.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(option => option.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Take(8)
                    .ToList()),
            option => $"{option.Name ?? option.Code}  |  {option.Code}",
            option => ApplyLineMaterial(line, option, editor));
    }

    private void OnLineCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not MfgItemVm line)
            return;

        if (ReferenceEquals(e.Column, _itemNameColumn))
            ResolveLineMaterial(line);

        Dispatcher.BeginInvoke(CalculateCost);
    }

    private void ResolveLineMaterial(MfgItemVm line)
    {
        var query = line.ItemName.Trim();
        if (query.Length == 0)
            return;

        var exact = _materialOptions.Where(option =>
            string.Equals(option.Code, query, StringComparison.OrdinalIgnoreCase)
            || string.Equals(option.Name, query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var matches = exact.Count > 0
            ? exact
            : _materialOptions.Where(option =>
                (option.Name?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)
                || option.Code.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        if (matches.Count == 1)
        {
            ApplyLineMaterial(line, matches[0], null);
            return;
        }

        // No unique result: open the material directory pre-filtered by
        // the text already entered, rather than leaving a dead free-text row.
        var picked = SerWin.PickMaterials(this, query);
        if (picked.Count > 0)
        {
            var material = picked[0];
            ApplyLineMaterial(line, new MfgMaterialOption(
                material.Code, material.Name, material.DefaultUnit, material.AvgCost, material.Id), null);
        }
    }

    private void ApplyLineMaterial(MfgItemVm line, MfgMaterialOption material, TextBox? editor)
    {
        line.ItemCode = material.Code;
        line.ItemName = material.Name ?? material.Code;
        line.Unit = string.IsNullOrWhiteSpace(material.BaseUnit) ? "PCS" : material.BaseUnit;
        if (line.Qty <= 0)
            line.Qty = 1m;
        line.UnitCost = material.CurrentCost;
        line.StandardUnitCost = material.CurrentCost;
        if (editor is not null)
        {
            editor.Text = line.ItemName;
            editor.CaretIndex = editor.Text.Length;
        }
        WarnDirty = true;
        CalculateCost();
    }

    private void Renumber()
    {
        for (var i = 0; i < _items.Count; i++)
            _items[i].LineNo = i + 1;
    }

    private void ResetOrder()
    {
        _currentId = null;
        _status = MfgOrderStatuses.Draft;
        _bomId = null;
        _bomVersion = null;
        _storedDocNo = 0;
        _txtDocNo.Text = CurrentSerialNumber();
        _dtDate.SelectedDate = DateTime.Today;
        _txtItem.Text = string.Empty;
        _txtItemName.Text = string.Empty;
        _txtQty.Text = "1";
        _txtUnit.Text = "PCS";
        _txtWhs.Text = string.Empty;
        _txtOverheads.Text = "0.00";
        _txtStdCost.Text = "0.00";
        _txtNotes.Text = string.Empty;
        _cmbBom.Text = string.Empty;
        _dtPlannedStart.SelectedDate = null;
        _dtPlannedEnd.SelectedDate = null;
        _txtSalesOrder.Text = string.Empty;
        _txtCostCenter.Text = string.Empty;
        _txtSourceWhs.Text = string.Empty;
        _txtWipWhs.Text = string.Empty;
        _txtTargetWhs.Text = string.Empty;
        _txtScrapWhs.Text = string.Empty;
        _txtFinishQty.Text = "0";
        _items.Clear();
        _items.Add(new MfgItemVm { LineNo = 1, Unit = "KG", Qty = 1, UnitCost = 0 });
        _grid.IsReadOnly = false;
        RefreshStageButtons();
        CalculateCost();
        WarnDirty = false;
        _editSnapshot = CaptureEditState();
    }

    /// <summary>Stage-button enablement follows the persisted status:
    /// Confirm from Draft; Issue/Finish while In-Process; Close once
    /// Completed; the legacy one-step Post only from Draft.</summary>
    private void RefreshStageButtons()
    {
        var editable = string.Equals(_status, MfgOrderStatuses.Draft, StringComparison.OrdinalIgnoreCase);
        _btnSave.IsEnabled = editable;
        _btnPost.IsEnabled = editable && _currentId.HasValue;
        _btnFetchBom.IsEnabled = editable;
        _btnConfirm.IsEnabled = editable && _currentId.HasValue;
        var inProcess = string.Equals(_status, MfgOrderStatuses.InProcess, StringComparison.OrdinalIgnoreCase)
            || string.Equals(_status, MfgOrderStatuses.Confirmed, StringComparison.OrdinalIgnoreCase);
        _btnIssue.IsEnabled = inProcess;
        _btnReturn.IsEnabled = inProcess
            || string.Equals(_status, MfgOrderStatuses.Completed, StringComparison.OrdinalIgnoreCase);
        _btnFinish.IsEnabled = inProcess;
        _btnAddItem.IsEnabled = editable;
        _btnRemItem.IsEnabled = editable;
        _btnCloseOrder.IsEnabled = string.Equals(_status, MfgOrderStatuses.Completed, StringComparison.OrdinalIgnoreCase);
        _btnCancelOrder.IsEnabled = _currentId.HasValue
            && !string.Equals(_status, MfgOrderStatuses.Cancelled, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(_status, MfgOrderStatuses.Closed, StringComparison.OrdinalIgnoreCase);
        // Stage 6 fix: the grid used to go fully read-only after
        // Confirm, so the Stage Qty column could never be typed into
        // and partial issue / receipt / return were unreachable from
        // this window. Now only the Stage Qty column (index 7) stays
        // editable on a confirmed order; every persisted line field
        // is locked outside Draft.
        _grid.IsReadOnly = false;
        for (var i = 0; i < _grid.Columns.Count; i++)
            _grid.Columns[i].IsReadOnly = editable ? i is 0 or 6 : i != 7;
    }

    private static decimal ParseDecimal(TextBox box)
        => decimal.TryParse(box.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ||
           decimal.TryParse(box.Text, NumberStyles.Any, CultureInfo.CurrentCulture, out v) ? v : 0m;

    private void CalculateCost()
    {
        var overheads = ParseDecimal(_txtOverheads);
        var targetQty = ParseDecimal(_txtQty);
        if (targetQty <= 0) targetQty = 1;
        var rawTotal = _items.Sum(i => i.TotalCost);
        var grandTotal = rawTotal + overheads;
        var unitCost = grandTotal / targetQty;
        _lblTotCost.Text = $"{T("MfgOrder.TotalCost")}: {grandTotal:N2}";
        _lblTotCost.FontWeight = FontWeights.Bold;
        _lblUnitCost.Text = $"{T("MfgOrder.UnitCost")}: {unitCost:N2}";
        _lblStatus.Text = $"{T("Invoice.Status")}: {_status}";
    }

    private MfgOrder BuildOrder()
    {
        var order = new MfgOrder
        {
            Id = _currentId ?? Guid.NewGuid(),
            DocNo = _storedDocNo,
            DocDate = DateOnly.FromDateTime(_dtDate.SelectedDate ?? DateTime.Today),
            ItemCode = _txtItem.Text.Trim(),
            ItemName = string.IsNullOrWhiteSpace(_txtItemName.Text) ? null : _txtItemName.Text.Trim(),
            Qty = ParseDecimal(_txtQty),
            UnitCode = string.IsNullOrWhiteSpace(_txtUnit.Text) ? "PCS" : _txtUnit.Text.Trim(),
            WarehouseCode = string.IsNullOrWhiteSpace(_txtWhs.Text) ? null : _txtWhs.Text.Trim(),
            OverheadAmount = ParseDecimal(_txtOverheads),
            StandardUnitCost = ParseDecimal(_txtStdCost),
            Notes = string.IsNullOrWhiteSpace(_txtNotes.Text) ? null : _txtNotes.Text.Trim(),
            Status = _status,
            BomId = _bomId,
            BomVersion = _bomVersion,
            PlannedStartDate = _dtPlannedStart.SelectedDate is DateTime ps ? DateOnly.FromDateTime(ps) : null,
            PlannedEndDate = _dtPlannedEnd.SelectedDate is DateTime pe ? DateOnly.FromDateTime(pe) : null,
            SalesOrderNo = string.IsNullOrWhiteSpace(_txtSalesOrder.Text) ? null : _txtSalesOrder.Text.Trim(),
            CostCenter = string.IsNullOrWhiteSpace(_txtCostCenter.Text) ? null : _txtCostCenter.Text.Trim(),
            SourceWarehouseCode = string.IsNullOrWhiteSpace(_txtSourceWhs.Text) ? null : _txtSourceWhs.Text.Trim(),
            WipWarehouseCode = string.IsNullOrWhiteSpace(_txtWipWhs.Text) ? null : _txtWipWhs.Text.Trim(),
            TargetWarehouseCode = string.IsNullOrWhiteSpace(_txtTargetWhs.Text) ? null : _txtTargetWhs.Text.Trim(),
            ScrapWarehouseCode = string.IsNullOrWhiteSpace(_txtScrapWhs.Text) ? null : _txtScrapWhs.Text.Trim()
        };
        foreach (var item in _items.Where(i => i.Qty > 0 || !string.IsNullOrWhiteSpace(i.ItemCode)))
            order.Lines.Add(new MfgOrderLine
            {
                OrderId = order.Id,
                LineKind = string.IsNullOrWhiteSpace(item.LineKind) ? MfgLineKinds.Raw : item.LineKind.Trim().ToUpperInvariant(),
                ItemCode = item.ItemCode.Trim(),
                ItemName = string.IsNullOrWhiteSpace(item.ItemName) ? null : item.ItemName.Trim(),
                Qty = item.Qty,
                UnitCode = string.IsNullOrWhiteSpace(item.Unit) ? null : item.Unit.Trim(),
                UnitCost = item.UnitCost,
                StandardUnitCost = item.StandardUnitCost,
                WarehouseCode = string.IsNullOrWhiteSpace(item.Warehouse) ? null : item.Warehouse.Trim(),
                CostSharePct = item.CostSharePct
            });
        return order;
    }

    private async Task SaveOrderAsync()
    {
        if (!AppHost.Permissions.Has(_currentId.HasValue ? PermCat.Manufacturing.OrderUpdate : PermCat.Manufacturing.OrderCreate))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            if (string.IsNullOrWhiteSpace(CurrentCompanyCode))
                throw new InvalidOperationException(T("MfgOrders.NoCompany"));
            if (string.IsNullOrWhiteSpace(CurrentUserId))
                throw new InvalidOperationException(T("MfgOrders.NoUser"));
            var order = BuildOrder();
            await service.SaveDraftAsync(CurrentCompanyCode, order, CurrentUserId);
            _currentId = order.Id;
            _storedDocNo = order.DocNo;
            _txtDocNo.Text = CurrentSerialNumber();
            CalculateCost();
            WarnDirty = false;
            _editSnapshot = CaptureEditState();
            MessageBox.Show(this, T("MfgOrder.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("SaveDraft", ex);
        }
    }

    private async Task PostOrderAsync()
    {
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.ProductionPost))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            if (!_currentId.HasValue)
            {
                await SaveOrderAsync();
                if (!_currentId.HasValue) return;
            }
            if (!AskConfirm("MfgOrders.ConfirmPost")) return;
            await service.PostAsync(CurrentCompanyCode, _currentId.Value, CurrentUserId);
            _status = MfgOrderStatuses.Posted;
            RefreshStageButtons();
            CalculateCost();
            MessageBox.Show(this, T("MfgOrder.Posted"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("Post", ex);
        }
    }

    private async Task CancelOrderAsync()
    {
        if (!_currentId.HasValue) return;
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.OrderCancel))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!AskConfirm("MfgOrders.ConfirmCancel")) return;
        try
        {
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            await service.CancelAsync(CurrentCompanyCode, _currentId.Value, CurrentUserId);
            _status = MfgOrderStatuses.Cancelled;
            RefreshStageButtons();
            CalculateCost();
        }
        catch (Exception ex)
        {
            ReportFailure("Cancel", ex);
        }
    }

    // ------------------------------------------------------------------
    // BOM link + staged workflow (migration 058).
    // ------------------------------------------------------------------

    private void OnBomSelectionChanged()
    {
        var index = _cmbBom.SelectedIndex;
        if (index >= 0 && index < _bomOptions.Count)
        {
            _bomId = _bomOptions[index].Id;
            _bomVersion = _bomOptions[index].Version;
        }
    }

    private void SyncFinishedItemName()
    {
        var code = _txtItem.Text.Trim();
        var option = _materialOptions.FirstOrDefault(m => string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase));
        if (option is not null)
            _txtItemName.Text = option.Name ?? string.Empty;
    }

    /// <summary>Fetch/explode: replaces the Draft lines with the BOM's
    /// requirements for the order quantity — line costs come from the
    /// BOM's standard-cost snapshots (MFG-3: never a silent zero).</summary>
    private async Task FetchBomAsync()
    {
        try
        {
            if (AppHost.Boms is not { } boms)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            if (!_bomId.HasValue)
            {
                OnBomSelectionChanged();
                if (!_bomId.HasValue)
                    throw new InvalidOperationException(T("MfgOrder.SelectBom"));
            }
            var qty = ParseDecimal(_txtQty);
            if (qty <= 0)
                throw new InvalidOperationException(T("MfgOrder.QtyInvalid"));
            var explosion = await boms.ExplodeAsync(CurrentCompanyCode, _bomId.Value, qty);
            var bom = _bomOptions.FirstOrDefault(b => b.Id == _bomId.Value);
            _items.Clear();
            var lineNo = 0;
            foreach (var req in explosion.Requirements)
                _items.Add(new MfgItemVm
                {
                    LineNo = ++lineNo,
                    LineKind = MfgLineKinds.Raw,
                    ItemCode = req.MaterialCode,
                    ItemName = req.MaterialName ?? string.Empty,
                    Unit = req.UnitCode ?? string.Empty,
                    Qty = req.Qty,
                    UnitCost = req.StandardUnitCost,
                    StandardUnitCost = req.StandardUnitCost,
                    Warehouse = req.WarehouseCode ?? string.Empty
                });
            if (bom is not null)
            {
                _txtItem.Text = bom.MaterialCode;
                _txtStdCost.Text = bom.StandardUnitCost.ToString("0.00", CultureInfo.InvariantCulture);
            }
            CalculateCost();
            MessageBox.Show(this, Tf("MfgOrder.BomFetched", explosion.Requirements.Count), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("FetchBom", ex);
        }
    }

    private async Task ConfirmOrderAsync()
    {
        if (!_currentId.HasValue) return;
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.OrderUpdate))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            await service.ConfirmAsync(CurrentCompanyCode, _currentId.Value, CurrentUserId);
            _status = MfgOrderStatuses.Confirmed;
            RefreshStageButtons();
            MessageBox.Show(this, T("MfgOrder.Confirmed"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("Confirm", ex);
        }
    }

    private async Task IssueOrderAsync()
    {
        if (!_currentId.HasValue) return;
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.ProductionPost))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            var lines = _items
                .Where(i => i.Id != Guid.Empty && i.StageQty > 0 && string.Equals(i.LineKind, MfgLineKinds.Raw, StringComparison.OrdinalIgnoreCase))
                .Select(i => new MfgIssueLine(i.Id, i.StageQty))
                .ToList();
            if (lines.Count == 0)
                throw new InvalidOperationException(T("MfgOrder.NothingToIssue"));
            var result = await service.IssueAsync(CurrentCompanyCode, _currentId.Value, lines, CurrentUserId);
            _status = result.Status;
            RefreshStageButtons();
            LoadOrder(_storedDocNo);
            MessageBox.Show(this, Tf("MfgOrder.IssuedLine", result.Amount), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("Issue", ex);
        }
    }


    private async Task ReturnOrderAsync()
    {
        if (!_currentId.HasValue) return;
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.ProductionPost))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            var lines = _items
                .Where(i => i.Id != Guid.Empty && i.StageQty > 0 && string.Equals(i.LineKind, MfgLineKinds.Raw, StringComparison.OrdinalIgnoreCase))
                .Select(i => new MfgReturnLine(i.Id, i.StageQty))
                .ToList();
            if (lines.Count == 0)
                throw new InvalidOperationException(T("MfgOrder.NothingToReturn"));
            var result = await service.ReturnAsync(CurrentCompanyCode, _currentId.Value, lines, CurrentUserId);
            _status = result.Status;
            RefreshStageButtons();
            LoadOrder(_storedDocNo);
            MessageBox.Show(this, Tf("MfgOrder.ReturnedLine", result.Amount), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("Return", ex);
        }
    }

    private async Task FinishOrderAsync()
    {
        if (!_currentId.HasValue) return;
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.ProductionPost))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            var finishQty = ParseDecimal(_txtFinishQty);
            if (finishQty <= 0)
                throw new InvalidOperationException(T("MfgOrder.FinishQtyInvalid"));
            var receipts = _items
                .Where(i => i.Id != Guid.Empty && i.StageQty > 0
                    && (string.Equals(i.LineKind, MfgLineKinds.ByProduct, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(i.LineKind, MfgLineKinds.Scrap, StringComparison.OrdinalIgnoreCase)))
                .Select(i => new MfgReceiptLine(i.Id, i.StageQty))
                .ToList();
            var result = await service.FinishAsync(CurrentCompanyCode, _currentId.Value, finishQty, receipts, CurrentUserId);
            _status = result.Status;
            RefreshStageButtons();
            LoadOrder(_storedDocNo);
            MessageBox.Show(this, Tf("MfgOrder.FinishedLine", result.Amount), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("Finish", ex);
        }
    }

    private async Task CloseOrderAsync()
    {
        if (!_currentId.HasValue) return;
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.ProductionPost))
        {
            MessageBox.Show(this, T("MfgOrders.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!AskConfirm("MfgOrder.ConfirmClose")) return;
        try
        {
            if (AppHost.Manufacturing is not { } service)
                throw new InvalidOperationException(T("MfgOrders.ServiceUnavailable"));
            var result = await service.CloseAsync(CurrentCompanyCode, _currentId.Value, CurrentUserId);
            _status = result.Status;
            RefreshStageButtons();
            MessageBox.Show(this, Tf("MfgOrder.ClosedLine", result.Amount), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("Close", ex);
        }
    }

    private void ReportFailure(string operation, Exception exception)
    {
        const string errorCode = "APP-2010";
        var definition = ShouTech.App.Localization.ErrorCatalog.Resolve(errorCode);
        var context = $"Operation={operation}; Window={GetType().Name}; Company={CurrentCompanyCode}";
        AppHost.Logging?.LogError("WindowPersistence",
            $"[{definition.Code}] {definition.Name} | {context} | {exception.Message}", exception);
        MessageBox.Show(this, $"[{definition.Code}] {exception.Message}", Title,
            MessageBoxButton.OK, MessageBoxImage.Error);
    }

    // ------------------------------------------------------------------
    // Print (JrnWin A4 pattern).
    // ------------------------------------------------------------------
    private void PrintOrder()
    {
        var root = new Border { Background = Brushes.White, Padding = new Thickness(40), Width = 794, Height = 1123 };
        var stack = new StackPanel();
        root.Child = stack;
        stack.Children.Add(new TextBlock
        {
            Text = CurrentCompanyDisplay, FontSize = 18, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x4E, 0x79))
        });
        stack.Children.Add(new TextBlock
        {
            Text = T("MfgOrder.Title"), FontSize = 15, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 10)
        });
        void Meta(string labelKey, string value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            row.Children.Add(new TextBlock { Text = T(labelKey) + ": ", FontWeight = FontWeights.SemiBold, FontSize = 12 });
            row.Children.Add(new TextBlock { Text = value, FontSize = 12 });
            stack.Children.Add(row);
        }
        Meta("MfgOrder.OrderNo", CurrentSerialNumber());
        Meta("MfgOrder.Date", (_dtDate.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Meta("MfgOrder.TargetMaterial", $"{_txtItem.Text.Trim()} — {_txtItemName.Text.Trim()} x {_txtQty.Text.Trim()} {_txtUnit.Text.Trim()}");
        Meta("Invoice.Warehouse", _txtWhs.Text.Trim());
        var table = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        foreach (var width in new[] { 110, 200, 70, 90, 100, 110 })
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        void Cell(int row, int col, string text, bool bold = false)
        {
            var tb = new TextBlock
            {
                Text = text, FontSize = 11, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Margin = new Thickness(3, 2, 3, 2), TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(tb, row); Grid.SetColumn(tb, col); table.Children.Add(tb);
        }
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(0, 0, T("Invoice.Col.Code"), true); Cell(0, 1, T("Invoice.Col.Description"), true);
        Cell(0, 2, T("MfgOrder.Unit"), true); Cell(0, 3, T("MfgOrder.Quantity"), true);
        Cell(0, 4, T("Invoice.Col.PurchasePrice"), true); Cell(0, 5, T("Invoice.Col.LineTotal"), true);
        var rowIndex = 1;
        foreach (var item in _items)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(rowIndex, 0, item.ItemCode); Cell(rowIndex, 1, item.ItemName); Cell(rowIndex, 2, item.Unit);
            Cell(rowIndex, 3, item.Qty.ToString("0.###", CultureInfo.InvariantCulture));
            Cell(rowIndex, 4, item.UnitCost.ToString("N2", CultureInfo.InvariantCulture));
            Cell(rowIndex, 5, item.TotalCost.ToString("N2", CultureInfo.InvariantCulture));
            rowIndex++;
        }
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(rowIndex, 4, T("MfgOrder.TotalCost"), true);
        Cell(rowIndex, 5, (_items.Sum(i => i.TotalCost) + ParseDecimal(_txtOverheads)).ToString("N2", CultureInfo.InvariantCulture), true);
        stack.Children.Add(table);

        var paginator = new SinglePagePaginator(root);
        var dlg = new PrintDialog();
        if (dlg.ShowDialog() == true)
            dlg.PrintDocument(paginator, Title);
    }

    private sealed class SinglePagePaginator : DocumentPaginator
    {
        private readonly FrameworkElement _page;
        public SinglePagePaginator(FrameworkElement page) => _page = page;
        public override bool IsPageCountValid => true;
        public override int PageCount => 1;
        public override Size PageSize { get; set; } = new(794, 1123);
        public override IDocumentPaginatorSource Source => null!;
        public override DocumentPage GetPage(int pageNumber)
        {
            _page.Measure(PageSize);
            _page.Arrange(new Rect(PageSize));
            _page.UpdateLayout();
            return new DocumentPage(_page);
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("MfgOrder.Title");
        if (_grid.Columns.Count >= 13)
        {
            _grid.Columns[0].Header = "#";
            _grid.Columns[1].Header = T("MfgOrder.Col.Kind");
            _grid.Columns[2].Header = T("Invoice.Col.Code");
            _grid.Columns[3].Header = T("Invoice.Col.Description");
            _grid.Columns[4].Header = T("MfgOrder.Unit");
            _grid.Columns[5].Header = T("MfgOrder.Quantity");
            _grid.Columns[6].Header = T("MfgOrder.Col.Consumed");
            _grid.Columns[7].Header = T("MfgOrder.Col.StageQty");
            _grid.Columns[8].Header = T("Invoice.Col.PurchasePrice");
            _grid.Columns[9].Header = T("MfgOrders.StandardUnitCost");
            _grid.Columns[10].Header = T("Invoice.Warehouse");
            _grid.Columns[11].Header = T("MfgOrder.Col.CostShare");
            _grid.Columns[12].Header = T("Invoice.Col.LineTotal");
        }
        RefreshLocalizedContent(Content as DependencyObject);
        CalculateCost();
    }

    private static void RefreshLocalizedContent(DependencyObject? parent)
    {
        if (parent == null) return;
        if (parent is Button button && button.Tag is string bKey)
            button.Content = T(bKey);
        if (parent is TextBlock tb && tb.Tag is string tKey)
            tb.Text = T(tKey);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            RefreshLocalizedContent(VisualTreeHelper.GetChild(parent, i));
    }


    private static void StyleButton(Button btn, string key)
    {
        btn.Content = T(key);
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.Tag = key;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    private static DataGridTextColumn TextCol(string path, double width, bool readOnly = false)
        => new()
        {
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = width,
            IsReadOnly = readOnly
        };

    private sealed class MfgItemVm : INotifyPropertyChanged
    {
        private int _lineNo;
        private string _itemCode = "", _itemName = "", _unit = "", _lineKind = MfgLineKinds.Raw, _warehouse = "";
        private decimal _qty = 1, _cost, _stdCost, _consumed, _produced, _stageQty, _sharePct;

        public Guid Id { get; set; }
        public int LineNo { get => _lineNo; set { _lineNo = value; OnChanged(); } }
        public string LineKind { get => _lineKind; set { _lineKind = value; OnChanged(); } }
        public string ItemCode { get => _itemCode; set { _itemCode = value; OnChanged(); } }
        public string ItemName { get => _itemName; set { _itemName = value; OnChanged(); } }
        public string Unit { get => _unit; set { _unit = value; OnChanged(); } }
        public string Warehouse { get => _warehouse; set { _warehouse = value; OnChanged(); } }

        public decimal Qty { get => _qty; set { _qty = value; OnChanged(nameof(QtyText)); OnChanged(nameof(TotalCostText)); } }
        public decimal UnitCost { get => _cost; set { _cost = value; OnChanged(nameof(CostText)); OnChanged(nameof(TotalCostText)); } }
        public decimal StandardUnitCost { get => _stdCost; set { _stdCost = value; OnChanged(nameof(StdCostText)); } }
        public decimal ConsumedQty { get => _consumed; set { _consumed = value; OnChanged(nameof(ConsumedText)); } }
        public decimal ProducedQty { get => _produced; set { _produced = value; OnChanged(nameof(ConsumedText)); } }
        public decimal StageQty { get => _stageQty; set { _stageQty = value; OnChanged(nameof(StageQtyText)); } }
        public decimal CostSharePct { get => _sharePct; set { _sharePct = value; OnChanged(nameof(ShareText)); } }

        public decimal TotalCost => _qty * _cost;
        public string TotalCostText => TotalCost.ToString("N2", CultureInfo.InvariantCulture);

        public string QtyText
        {
            get => _qty.ToString("0.###", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) Qty = v; }
        }

        public string CostText
        {
            get => _cost.ToString("0.####", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) UnitCost = v; }
        }

        /// <summary>The BOUND standard-cost text (MFG-4 fix).</summary>
        public string StdCostText
        {
            get => _stdCost.ToString("0.####", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) StandardUnitCost = v; }
        }

        public string ConsumedText => string.Equals(_lineKind, MfgLineKinds.Raw, StringComparison.OrdinalIgnoreCase)
            ? _consumed.ToString("0.###", CultureInfo.InvariantCulture)
            : _produced.ToString("0.###", CultureInfo.InvariantCulture);

        public string StageQtyText
        {
            get => _stageQty.ToString("0.###", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) StageQty = v; }
        }

        public string ShareText
        {
            get => _sharePct.ToString("0.##", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) CostSharePct = v; }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
