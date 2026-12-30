using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ShouTech.App.Common;
using ShouTech.App.Reporting;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Inventory settlement window — تسوية جردية (owner 2026-12-18).
/// Fed by the stock-count window (جرد المواد): counted quantities
/// arrive here, count entry is never duplicated. Table starts with
/// the basic item data — item name, unit, code (الرمز),
/// barcode — then addable basic columns through the Columns chooser,
/// then جرد البرنامج (program count), الجرد الفعلي (actual count),
/// الفرق (difference = program − actual). PRICE is not a field of
/// this table: no price/cost column exists here or in the chooser.
/// Save issues BOTH the stock entry invoice (negative differences)
/// and the stock exit invoice (positive differences), each only
/// when its differences exist, atomically with the settlement
/// record (StlSvc); inventory only, no journal voucher. Bottom:
/// main buttons New/Edit/Delete(reverse)/Preview/Save/Close, Print,
/// and two buttons to VIEW the entry and exit invoices.
/// Clicking a item opens its movement window (حركة مادة);
/// right-mouse menu mirrors the count window's original set.
/// </summary>
public sealed class SetlWin : BaseWin
{
    /// <summary>One counted row handed over by the count window.
    /// Quantities are in the counting unit; UnitFactor is that
    /// unit's equivalent against the first unit. UnitCostBase is
    /// internal valuation only and is never displayed.</summary>
    public sealed record InputRow(
        long ItemId, string Code, string Name, string Unit,
        decimal UnitFactor, decimal ProgramQty, decimal ActualQty,
        decimal UnitCostBase, string Barcode, string ClassCode,
        string GroupCode, decimal MinQty, decimal MaxQty,
        decimal ReorderQty, string ShelfBin);

    public sealed record Input(
        long WarehouseId, string WarehouseName, DateTime SettleDate,
        DateTime? DateFrom, DateTime? DateTo, string CostCenter,
        string Reason, IReadOnlyList<InputRow> Rows);

    private sealed class Row
    {
        public long ItemId { get; init; }
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Unit { get; init; } = string.Empty;
        public decimal UnitFactor { get; init; } = 1m;
        public decimal ProgramQty { get; init; }
        public string ActualQtyText { get; set; } = string.Empty;
        public decimal UnitCostBase { get; init; }
        public string Barcode { get; init; } = string.Empty;
        public string ClassCode { get; init; } = string.Empty;
        public string GroupCode { get; init; } = string.Empty;
        public decimal MinQty { get; init; }
        public decimal MaxQty { get; init; }
        public decimal ReorderQty { get; init; }
        public string ShelfBin { get; init; } = string.Empty;
        public string ProgramQtyText => AppFormat.FormatNumber(ProgramQty, "N4");
        public string MinQtyText => AppFormat.FormatNumber(MinQty, "N4");
        public string MaxQtyText => AppFormat.FormatNumber(MaxQty, "N4");
        public string ReorderQtyText => AppFormat.FormatNumber(ReorderQty, "N4");
        public bool TryActual(out decimal actual)
            => decimal.TryParse(ActualQtyText, NumberStyles.Number,
                CultureInfo.InvariantCulture, out actual);
        public string UnitCostText => AppFormat.FormatNumber(UnitCostBase, "N2");
        public string StockValueText => AppFormat.FormatNumber(ProgramQty * UnitCostBase, "N2");
        public string DifferenceText => TryActual(out var actual)
            ? AppFormat.FormatNumber(ProgramQty - actual, "0.0000")
            : string.Empty;
    }

    protected override string PrefKey => "SetlWin";
    protected override string? ScheduleTintName => "Pumice";
    protected override string[]? EssentialActionKeys => new[]
    {
        "Common.New", "Common.Edit", "Common.Delete", "Common.Preview",
        "Common.Save", "Common.Print", "Common.Close",
        "Inventory.SettlementViewEntry", "Inventory.SettlementViewExit"
    };

    /// <summary>True once a settlement was saved (or reversed) in
    /// this window, so the count window can close behind it.</summary>
    public bool SavedSettlement { get; private set; }

    private readonly Input _input;
    private readonly List<Row> _rows;
    private readonly DataGrid _grid = new();
    private readonly TextBox _reason = new();
    private readonly DatePicker _settleDate = new();
    private readonly ComboBox _history = new();
    private readonly TextBlock _summary = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _hint = new();
    private readonly Dictionary<string, TextBlock> _labels = new();
    private readonly Dictionary<string, Button> _buttons = new();
    private ICollectionView? _rowsView;
    private bool _onlyDifferences;
    private bool _editing = true;
    private bool _loadingHistory;
    private StlSvc.Result? _saved;
    private StlSvc.Header? _loadedHeader;

    public SetlWin(Input input)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _rows = input.Rows.Select(r => new Row
        {
            ItemId = r.ItemId, Code = r.Code, Name = r.Name,
            Unit = r.Unit, UnitFactor = r.UnitFactor <= 0m ? 1m : r.UnitFactor,
            ProgramQty = r.ProgramQty,
            ActualQtyText = AppFormat.FormatNumber(r.ActualQty, "0.0000"),
            UnitCostBase = r.UnitCostBase, Barcode = r.Barcode,
            ClassCode = r.ClassCode, GroupCode = r.GroupCode,
            MinQty = r.MinQty, MaxQty = r.MaxQty,
            ReorderQty = r.ReorderQty, ShelfBin = r.ShelfBin
        }).ToList();
        Width = 980; Height = 560; MinWidth = 660; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Build();
        RefreshHistory();
        UpdateSummary();
        ApplyLocalizedText();
    }

    private TextBlock Label(string key)
    {
        var label = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _labels[key] = label;
        return label;
    }

    private Button ActionButton(string tag, string contentKey, bool accent = false)
    {
        var button = new Button
        {
            Tag = tag,
            MinWidth = VisuId.ButtonMinWidth,
            Margin = new Thickness(0, 0, 4, 0)
        };
        button.SetResourceReference(StyleProperty,
            accent ? "VisuAccentButtonStyle" : "VisuButtonStyle");
        _buttons[contentKey] = button;
        return button;
    }

    private void Build()
    {
        var layout = new Grid { Margin = new Thickness(8) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(Label("Reports.Col.Warehouse"));
        var warehouse = new TextBlock
        {
            Text = _input.WarehouseName,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0)
        };
        header.Children.Add(warehouse);
        header.Children.Add(Label("Reports.Filter.DateTo"));
        _settleDate.SelectedDate = _input.SettleDate.Date;
        _settleDate.MinWidth = VisuId.FieldWidthMedium;
        header.Children.Add(_settleDate);
        header.Children.Add(Label("Inventory.SettlementHistory"));
        _history.MinWidth = VisuId.FieldWidthLong;
        _history.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        _history.SelectionChanged += (_, _) => LoadSelectedHistory();
        header.Children.Add(_history);
        var columnsButton = ActionButton("Common.Columns", "MatCard.TableProperties");
        columnsButton.Click += (_, _) => ShowColumnsMenu(columnsButton);
        header.Children.Add(columnsButton);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        var info = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        _hint.TextWrapping = TextWrapping.Wrap;
        info.Children.Add(_hint);
        info.Children.Add(_summary);
        info.Children.Add(_status);
        Grid.SetRow(info, 1);
        layout.Children.Add(info);

        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.CanUserDeleteRows = false;
        _grid.Margin = new Thickness(0, 8, 0, 8);
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        // Basic columns first (owner 2026-12-18): item name,
        // unit, code, barcode; then addable basic item columns;
        // then program count / actual count / difference. No price
        // column anywhere — price is not this table's field.
        AddColumn("Reports.Col.ItemName", nameof(Row.Name), 0, true, star: true);
        AddColumn("Inventory.StockCountUnit", nameof(Row.Unit), 80, true);
        AddColumn("Reports.Col.ItemCode", nameof(Row.Code), 110, true);
        AddColumn("Reports.Col.Barcode", nameof(Row.Barcode), 130, true);
        AddColumn("Reports.Col.Class", nameof(Row.ClassCode), 100, false);
        // No items-group column (owner 2026-12-18: not essential
        // here; class column above stays). Row.GroupCode remains
        // in the count-window handoff record but is not shown.
        AddColumn("Reports.Col.MinQty", nameof(Row.MinQtyText), 90, false);
        AddColumn("Reports.Col.MaxQty", nameof(Row.MaxQtyText), 90, false);
        AddColumn("Reports.Col.ReorderQty", nameof(Row.ReorderQtyText), 100, false);
        AddColumn("Reports.Col.ShelfBin", nameof(Row.ShelfBin), 100, false);
        AddColumn("Inventory.SettlementProgramQty", nameof(Row.ProgramQtyText), 120, true);
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = T("Inventory.SettlementActualQty"),
            Binding = new Binding(nameof(Row.ActualQtyText))
            {
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            },
            EditingElementStyle = EditorStyle(),
            Width = 120
        });
        AddColumn("Inventory.SettlementDifference", nameof(Row.DifferenceText), 120, true);
        // Merged windows (owner 2026-12-23): End-of-period stock
        // and Price list live here as price columns in
        // «خصائص الجدول», hidden until checked.
        AddColumn("Inventory.StockCountUnitCost", nameof(Row.UnitCostText), 110, false);
        AddColumn("Reports.Col.StockValue", nameof(Row.StockValueText), 120, false);
        RestoreColumnVisibility();
        _rowsView = CollectionViewSource.GetDefaultView(_rows);
        _rowsView.Filter = item => item is Row row &&
            (!_onlyDifferences ||
             (row.TryActual(out var actual) && row.ProgramQty - actual != 0m));
        _grid.ItemsSource = _rowsView;
        _grid.CellEditEnding += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            _grid.Items.Refresh();
            UpdateSummary();
        }), System.Windows.Threading.DispatcherPriority.Background);
        _grid.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject source) return;
            var cell = FindAncestor<DataGridCell>(source);
            if (cell?.DataContext is not Row row) return;
            var index = _grid.Columns.IndexOf(cell.Column);
            if (index is 0 or 2) OpenMovement(row);
        };
        // Central right-mouse mechanism: settlement cell actions
        // register with it; header gets the column checkbox list.
        DataGridTableBehavior.SetCellMenuFactory(_grid, BuildContextMenu);
        Grid.SetRow(_grid, 2);
        layout.Children.Add(_grid);

        var reasonRow = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        reasonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        reasonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        reasonRow.Children.Add(Label("Inventory.SettlementReason"));
        _reason.Text = _input.Reason;
        _reason.MaxLength = 500;
        _reason.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        Grid.SetColumn(_reason, 1);
        reasonRow.Children.Add(_reason);
        Grid.SetRow(reasonRow, 3);
        layout.Children.Add(reasonRow);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0)
        };
        FlowAlign.End(buttons);
        var newButton = ActionButton("Common.New", "Common.New");
        newButton.Click += (_, _) =>
        {
            // A new settlement starts from a new count — counted
            // quantities feed settlement, entry is not duplicated.
            WhsWin.OpenStockCount(this, _input.WarehouseId, isAdjustment: true,
                saved => { if (saved) SavedSettlement = true; });
        };
        var editButton = ActionButton("Common.Edit", "Common.Edit");
        editButton.Click += (_, _) =>
        {
            if (_saved is not null || _loadedHeader is not null)
            {
                ShowWarning(T("Inventory.SettlementAlreadySaved"));
                return;
            }
            _editing = true;
            RefreshButtonStates();
        };
        var deleteButton = ActionButton("Common.Delete", "Inventory.SettlementReverse");
        deleteButton.Click += (_, _) => ReverseSettlement();
        var previewButton = ActionButton("Common.Preview", "Common.Preview");
        previewButton.Click += (_, _) => XptServ.Preview(this, BuildModel());
        var printButton = ActionButton("Common.Print", "Common.Print");
        printButton.Click += (_, _) => XptServ.Print(this, BuildModel());
        var viewEntry = ActionButton(
            "Inventory.SettlementViewEntry", "Inventory.SettlementViewEntry");
        viewEntry.Click += (_, _) => ViewInvoice(entry: true);
        var viewExit = ActionButton(
            "Inventory.SettlementViewExit", "Inventory.SettlementViewExit");
        viewExit.Click += (_, _) => ViewInvoice(entry: false);
        var saveButton = ActionButton("Common.Save", "Inventory.SettlementSave", accent: true);
        saveButton.Click += (_, _) => SaveSettlement();
        var closeButton = ActionButton("Common.Close", "Common.Close");
        closeButton.IsCancel = true;
        closeButton.Click += (_, _) => Close();
        foreach (var button in new[]
                 {
                     newButton, editButton, deleteButton, previewButton,
                     printButton, viewEntry, viewExit, saveButton, closeButton
                 })
            buttons.Children.Add(button);
        Grid.SetRow(buttons, 4);
        layout.Children.Add(buttons);
        Content = layout;
        RefreshButtonStates();
    }

    private void AddColumn(string headerKey, string property, double width,
        bool visible, bool star = false)
    {
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = T(headerKey),
            Binding = new Binding(property),
            IsReadOnly = true,
            Width = star
                ? new DataGridLength(1, DataGridLengthUnitType.Star)
                : new DataGridLength(width),
            Visibility = visible ? Visibility.Visible : Visibility.Collapsed
        });
    }

    private static Style EditorStyle()
    {
        var style = new Style(typeof(TextBox),
            System.Windows.Application.Current?.TryFindResource("VisuTextBoxStyle") as Style);
        // Grid editors follow the dynamic table-row token
        // (Arabic 24, otherwise 20, re-measured per font).
        style.Setters.Add(new Setter(HeightProperty,
            new DynamicResourceExtension("TableRowHeight")));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(1, 0, 1, 0)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        return style;
    }

    private void OpenMovement(Row row)
    {
        var window = new Reports.MatMoveWin(row.Code, _input.DateFrom, _input.DateTo)
        {
            Owner = this
        };
        window.Show();
    }

    private void ShowColumnsMenu(Button anchor)
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        foreach (var column in _grid.Columns)
        {
            var item = new MenuItem
            {
                Header = column.Header?.ToString() ?? string.Empty,
                IsCheckable = true,
                IsChecked = column.Visibility == Visibility.Visible
            };
            var captured = column;
            item.Click += (_, _) =>
            {
                captured.Visibility =
                    item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                PrefSet("Columns", string.Join(",", _grid.Columns
                    .Where(c => c.Visibility == Visibility.Visible)
                    .Select(c => _grid.Columns.IndexOf(c))));
            };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void RestoreColumnVisibility()
    {
        var saved = PrefGet("Columns");
        if (string.IsNullOrWhiteSpace(saved)) return;
        var visible = saved.Split(',').Select(x => int.TryParse(x, out var i) ? i : -1).ToHashSet();
        for (var i = 0; i < _grid.Columns.Count; i++)
            _grid.Columns[i].Visibility = visible.Contains(i)
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private ContextMenu? BuildContextMenu()
    {
        if (_grid.SelectedItem is not Row row)
            return null;
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        void AddItem(string header, Action action, bool checkable = false, bool isChecked = false)
        {
            var item = new MenuItem
            {
                Header = header, IsCheckable = checkable, IsChecked = isChecked
            };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        AddItem(T("Reports.ItemMoves"), () => OpenMovement(row));
        AddItem(T("Inventory.ItemCard"), () =>
        {
            var card = new MatCard { Owner = this };
            card.OpenItem(row.ItemId);
            card.Show();
        });
        menu.Items.Add(new Separator());
        AddItem(T("Inventory.SettlementCountedEqualsProgram"), () =>
        {
            if (!_editing) return;
            row.ActualQtyText = AppFormat.FormatNumber(row.ProgramQty, "0.0000");
            _grid.Items.Refresh();
            UpdateSummary();
        });
        AddItem(T("Inventory.SettlementActualZero"), () =>
        {
            if (!_editing) return;
            row.ActualQtyText = AppFormat.FormatNumber(0m, "0.0000");
            _grid.Items.Refresh();
            UpdateSummary();
        });
        AddItem(T("Inventory.StockCountOnlyDifferences"), () =>
        {
            _onlyDifferences = !_onlyDifferences;
            _rowsView?.Refresh();
        }, checkable: true, isChecked: _onlyDifferences);
        menu.Items.Add(new Separator());
        AddItem(T("Export.Excel"), () => XptServ.ExportExcel(this, BuildModel()));
        AddItem(T("Export.Pdf"), () => XptServ.ExportPdf(this, BuildModel()));
        AddItem(T("Common.Columns"), () =>
            ShowColumnsMenu(_buttons["Common.Columns"]));
        AddItem(T("Common.Preview"), () => XptServ.Preview(this, BuildModel()));
        AddItem(T("Common.Print"), () => XptServ.Print(this, BuildModel()));
        AddItem(T("Inventory.SettlementViewEntry"), () => ViewInvoice(entry: true));
        AddItem(T("Inventory.SettlementViewExit"), () => ViewInvoice(entry: false));
        return menu;
    }

    private void UpdateSummary()
    {
        var entry = 0; var exit = 0; var equal = 0;
        foreach (var row in _rows)
        {
            if (!row.TryActual(out var actual)) continue;
            var diff = row.ProgramQty - actual;
            if (diff > 0m) exit++;
            else if (diff < 0m) entry++;
            else equal++;
        }
        _summary.Text = FormatLoc(T("Inventory.SettlementSummary"),
            AppFormat.FormatNumber(_rows.Count, "N0"),
            AppFormat.FormatNumber(entry, "N0"),
            AppFormat.FormatNumber(exit, "N0"),
            AppFormat.FormatNumber(equal, "N0"));
    }

    private void RefreshButtonStates()
    {
        var saved = _saved is not null || _loadedHeader is not null;
        _grid.IsReadOnly = !_editing || saved;
        if (_buttons.TryGetValue("Inventory.SettlementSave", out var save))
            save.IsEnabled = !saved;
        if (_buttons.TryGetValue("Common.Edit", out var edit))
            edit.IsEnabled = !saved && !_editing;
        if (_buttons.TryGetValue("Inventory.SettlementReverse", out var reverse))
            reverse.IsEnabled = saved &&
                !string.Equals(_loadedHeader?.Status, "Reversed",
                    StringComparison.OrdinalIgnoreCase);
        var entryId = _saved?.EntryDocId ?? _loadedHeader?.EntryDocId;
        var exitId = _saved?.ExitDocId ?? _loadedHeader?.ExitDocId;
        if (_buttons.TryGetValue("Inventory.SettlementViewEntry", out var viewEntry))
            viewEntry.IsEnabled = entryId is > 0;
        if (_buttons.TryGetValue("Inventory.SettlementViewExit", out var viewExit))
            viewExit.IsEnabled = exitId is > 0;
    }

    private void SaveSettlement()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_saved is not null || _loadedHeader is not null)
        {
            ShowWarning(T("Inventory.SettlementAlreadySaved"));
            return;
        }
        if (string.IsNullOrWhiteSpace(_reason.Text))
        {
            ShowWarning(T("Inventory.SettlementReasonRequired"));
            _reason.Focus();
            return;
        }
        var lines = new List<StlSvc.Line>(_rows.Count);
        foreach (var row in _rows)
        {
            if (!row.TryActual(out var actual) || actual < 0m)
            {
                ShowWarning($"{row.Code}: {T("Inventory.SettlementInvalidQty")}");
                return;
            }
            lines.Add(new StlSvc.Line(
                row.ItemId, row.Code, row.Name, row.Unit, row.UnitFactor,
                row.ProgramQty, actual, row.UnitCostBase));
        }
        try
        {
            _saved = StlSvc.Save(new StlSvc.Request(
                _input.WarehouseId, _input.WarehouseName,
                _settleDate.SelectedDate ?? _input.SettleDate,
                _input.DateFrom, _input.DateTo, _input.CostCenter,
                _reason.Text.Trim(), lines),
                hasPermission: AppHost.Permissions.Has,
                actor: AppState.CurrentUser?.Username);
            SavedSettlement = true;
            _editing = false;
            _status.Text = FormatLoc(T("Inventory.SettlementSaved"), _saved.SettlementNo,
                _saved.EntryDocNo.Length > 0 ? _saved.EntryDocNo : T("Inventory.SettlementNone"),
                _saved.ExitDocNo.Length > 0 ? _saved.ExitDocNo : T("Inventory.SettlementNone"));
            RefreshHistory(selectId: _saved.SettlementId);
            RefreshButtonStates();
            MessageBox.Show(this, _status.Text, T("Application.Success"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("InventorySettlement",
                "[INV-STL-001] Saving the inventory settlement failed.", ex);
            MessageBox.Show(this,
                $"{T("Inventory.SettlementFailed")}\n[INV-STL-001] {ex.Message}",
                T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ReverseSettlement()
    {
        var id = _saved?.SettlementId ?? _loadedHeader?.SettlementId;
        var no = _saved?.SettlementNo ?? _loadedHeader?.SettlementNo;
        if (id is null || no is null) return;
        if (string.IsNullOrWhiteSpace(_reason.Text))
        {
            ShowWarning(T("Inventory.SettlementReasonRequired"));
            _reason.Focus();
            return;
        }
        if (!DlgSvc.ConfirmWarning(this,
                FormatLoc(T("Inventory.SettlementReverseConfirm"), no),
                T("Common.Warning")))
            return;
        try
        {
            var result = StlSvc.Reverse(id, _reason.Text.Trim(),
                hasPermission: AppHost.Permissions.Has,
                actor: AppState.CurrentUser?.Username);
            SavedSettlement = true;
            _saved = result;
            _loadedHeader = null;
            _editing = false;
            _status.Text = FormatLoc(T("Inventory.SettlementReversed"), result.SettlementNo,
                result.EntryDocNo.Length > 0 ? result.EntryDocNo : T("Inventory.SettlementNone"),
                result.ExitDocNo.Length > 0 ? result.ExitDocNo : T("Inventory.SettlementNone"));
            RefreshHistory(selectId: result.SettlementId);
            RefreshButtonStates();
            MessageBox.Show(this, _status.Text, T("Application.Success"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("InventorySettlement",
                "[INV-STL-002] Reversing the inventory settlement failed.", ex);
            MessageBox.Show(this,
                $"{T("Inventory.SettlementFailed")}\n[INV-STL-002] {ex.Message}",
                T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ViewInvoice(bool entry)
    {
        var docId = entry
            ? _saved?.EntryDocId ?? _loadedHeader?.EntryDocId
            : _saved?.ExitDocId ?? _loadedHeader?.ExitDocId;
        if (docId is not > 0)
        {
            ShowWarning(T(entry
                ? "Inventory.SettlementNoEntry"
                : "Inventory.SettlementNoExit"));
            return;
        }
        var window = new InvoiceWin(docId.Value,
            entry ? InvDocKind.StockIn : InvDocKind.StockOut)
        {
            Owner = this
        };
        window.Show();
    }

    private sealed record HistoryItem(string Id, string Display)
    {
        public override string ToString() => Display;
    }

    private void RefreshHistory(string? selectId = null)
    {
        try
        {
            _loadingHistory = true;
            var items = StlSvc.ListRecent()
                .Select(h => new HistoryItem(h.SettlementId,
                    $"{h.SettlementNo} - {h.SettleDate:yyyy-MM-dd} - {h.Status}"))
                .ToList();
            _history.ItemsSource = items;
            _history.SelectedItem = selectId is null
                ? null
                : items.FirstOrDefault(i => i.Id == selectId);
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("InventorySettlement",
                "[INV-STL-003] Loading settlement history failed.", ex);
        }
        finally
        {
            _loadingHistory = false;
        }
    }

    private void LoadSelectedHistory()
    {
        if (_loadingHistory || _history.SelectedItem is not HistoryItem item)
            return;
        try
        {
            var (header, lines) = StlSvc.Load(item.Id);
            if (header is null) return;
            _loadedHeader = header;
            _saved = null;
            _editing = false;
            _rows.Clear();
            _rows.AddRange(lines.Select(line => new Row
            {
                ItemId = line.ItemId, Code = line.ItemCode,
                Name = line.ItemName, Unit = line.Unit,
                UnitFactor = line.UnitFactor, ProgramQty = line.ProgramQty,
                ActualQtyText = AppFormat.FormatNumber(line.ActualQty, "0.0000")
            }));
            _rowsView = CollectionViewSource.GetDefaultView(_rows);
            _grid.ItemsSource = _rowsView;
            _reason.Text = header.Reason;
            _settleDate.SelectedDate = header.SettleDate;
            _status.Text =
                $"{header.SettlementNo} - {T("Inventory.SettlementStatus")}: {header.Status}" +
                $" | {T("Inventory.SettlementViewEntry")}: " +
                (header.EntryDocNo.Length > 0 ? header.EntryDocNo : T("Inventory.SettlementNone")) +
                $" | {T("Inventory.SettlementViewExit")}: " +
                (header.ExitDocNo.Length > 0 ? header.ExitDocNo : T("Inventory.SettlementNone"));
            UpdateSummary();
            RefreshButtonStates();
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("InventorySettlement",
                "[INV-STL-003] Loading a saved settlement failed.", ex);
            MessageBox.Show(this,
                $"{T("Inventory.SettlementFailed")}\n[INV-STL-003] {ex.Message}",
                T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private XptServ.ExportModel BuildModel()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        // Print/preview preparation (Office-style through XptServ):
        // basic columns then program/actual/difference, no price.
        var columns = new[]
        {
            new RptCol { Key = "Name", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
            new RptCol { Key = "Unit", HeaderTextKey = "Inventory.StockCountUnit", Type = RptColType.Text, Width = 80 },
            new RptCol { Key = "Code", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new RptCol { Key = "Barcode", HeaderTextKey = "Reports.Col.Barcode", Type = RptColType.Text, Width = 130 },
            new RptCol { Key = "ProgramQty", HeaderTextKey = "Inventory.SettlementProgramQty", Type = RptColType.FractionalNumber, Width = 120, Format = "N4" },
            new RptCol { Key = "ActualQty", HeaderTextKey = "Inventory.SettlementActualQty", Type = RptColType.FractionalNumber, Width = 120, Format = "N4" },
            new RptCol { Key = "Difference", HeaderTextKey = "Inventory.SettlementDifference", Type = RptColType.FractionalNumber, Width = 120, Format = "N4" }
        };
        var visible = _rowsView?.Cast<Row>().ToList() ?? _rows;
        var rows = visible.Select(row =>
        {
            row.TryActual(out var actual);
            return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["Name"] = row.Name, ["Unit"] = row.Unit,
                ["Code"] = row.Code, ["Barcode"] = row.Barcode,
                ["ProgramQty"] = row.ProgramQty, ["ActualQty"] = actual,
                ["Difference"] = row.ProgramQty - actual
            };
        }).ToList();
        var no = _saved?.SettlementNo ?? _loadedHeader?.SettlementNo ?? string.Empty;
        return new XptServ.ExportModel
        {
            ReportKey = "Inv.Settlement",
            Title = T("Inventory.SettlementTitle") +
                    (no.Length > 0 ? $" {no}" : string.Empty),
            CompanyName = CurrentCompanyDisplay,
            GeneratedBy = CurrentUserDisplay,
            FilterSummary = _input.WarehouseName,
            Columns = columns,
            Rows = rows,
            Rtl = FlowDirection == FlowDirection.RightToLeft,
            Translate = T
        };
    }

    // Format strings come from language resources and change at
    // runtime with the UI language, so CA1863 caching cannot apply.
#pragma warning disable CA1863
    private static string FormatLoc(string format, params object[] args)
    {
        try { return string.Format(CultureInfo.InvariantCulture, format, args); }
        catch (FormatException ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "SetlWin.FormatLoc");
            return format;
        }
    }
#pragma warning restore CA1863

    private void ShowWarning(string message)
    {
        AppHost.Logging?.LogError("InventorySettlement", $"[INV-STL-004] {message}");
        MessageBox.Show(this, $"{message}\n[INV-STL-004]", T("Common.Warning"),
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Inventory.SettlementTitle");
        foreach (var (key, label) in _labels) label.Text = T(key);
        foreach (var (key, button) in _buttons) button.Content = T(key);
        _hint.Text = T("Inventory.SettlementHint");
        var headers = new[]
        {
            "Reports.Col.ItemName", "Inventory.StockCountUnit",
            "Reports.Col.ItemCode", "Reports.Col.Barcode",
            "Reports.Col.Class",
            "Reports.Col.MinQty", "Reports.Col.MaxQty",
            "Reports.Col.ReorderQty", "Reports.Col.ShelfBin",
            "Inventory.SettlementProgramQty", "Inventory.SettlementActualQty",
            "Inventory.SettlementDifference"
        };
        for (var i = 0; i < headers.Length && i < _grid.Columns.Count; i++)
            _grid.Columns[i].Header = T(headers[i]);
        UpdateSummary();
    }
}
