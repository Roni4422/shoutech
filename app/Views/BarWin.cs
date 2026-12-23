using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ShouTech.App.Common;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// "Print Barcode" (Inventory > Barcode) — Phase 7B role 3.
/// Creates a barcode label for ONE item (picked from the items
/// card or entered manually) and prints the requested number of copies.
/// The preview and print output use the real Code-128 encoder.
/// </summary>
public sealed class BarWin : BaseWin
{
    private readonly TextBox _txtItemCode = new();
    private readonly TextBox _txtItemName = new();
    private readonly TextBox _txtBarcode = new();
    private readonly TextBox _txtPrice = new() { Text = "0.00" };
    private readonly ComboBox _cbType = new();
    private readonly CheckBox _chkIncludePrice = new() { IsChecked = true, Margin = new Thickness(0, 4, 10, 4) };
    private readonly CheckBox _chkIncludeName = new() { IsChecked = true, Margin = new Thickness(0, 4, 10, 4) };
    private readonly TextBox _txtCopies = new() { Text = "1" };

    private readonly Button _btnGen = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnPrintDesigns = new();
    private int? _selectedDesignId;
    private readonly Button _btnPick = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnAddSchedule = new();
    // Print schedule (owner 2026-12-16/17): queue many items,
    // then print the whole schedule at once. Column order is the
    // owner's: item name (search by name or barcode), unit
    // (choose the unit whose barcode prints), count required,
    // color, size, and last the item barcode. Every cell is
    // auto-filled from the item card and stays editable; a
    // single click (or Enter) on unit/color/size/barcode opens
    // that item's own values for the column.
    public sealed class PrintRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public long? ItemId { get; set; }
        public string Code { get; set; } = string.Empty;
        private string _name = string.Empty;
        public string Name { get => _name; set { _name = value; Raise(nameof(Name)); } }
        private string _unit = string.Empty;
        public string Unit { get => _unit; set { _unit = value; Raise(nameof(Unit)); } }
        private int _copies = 1;
        public int Copies { get => _copies; set { _copies = value; Raise(nameof(Copies)); } }
        private string _color = string.Empty;
        public string Color { get => _color; set { _color = value; Raise(nameof(Color)); } }
        private string _size = string.Empty;
        public string Size { get => _size; set { _size = value; Raise(nameof(Size)); } }
        private string _barcode = string.Empty;
        public string Barcode { get => _barcode; set { _barcode = value; Raise(nameof(Barcode)); } }
        private string _price = string.Empty;
        public string Price { get => _price; set { _price = value; Raise(nameof(Price)); } }
        private List<string> _units = new();
        public List<string> Units { get => _units; set { _units = value; Raise(nameof(Units)); } }
        private List<string> _colors = new();
        public List<string> Colors { get => _colors; set { _colors = value; Raise(nameof(Colors)); } }
        private List<string> _sizes = new();
        public List<string> Sizes { get => _sizes; set { _sizes = value; Raise(nameof(Sizes)); } }
        private List<string> _barcodes = new();
        public List<string> Barcodes { get => _barcodes; set { _barcodes = value; Raise(nameof(Barcodes)); } }
    }
    private readonly ObservableCollection<PrintRow> _schedule = new();
    private readonly DataGrid _scheduleGrid = new();
    private readonly Button _btnClose = new();

    // The item the barcode/price belong to (set by the picker; a typed
    // code is re-resolved at save time so the save never targets a stale pick).
    private long? _itemId;
    private string _pickedCode = string.Empty;

    private readonly Border _previewCard = new();
    private readonly TextBlock _prevName = new();
    private readonly TextBlock _prevPrice = new();
    private readonly StackPanel _prevBarcodeBars = new();
    private readonly TextBlock _prevCode = new();

    /// <summary>Terminal barcode printer (POS hardware profile):
    /// preselected in the print dialog when opened from a till.</summary>
    public string? PreferredPrinter { get; set; }

    public BarWin()
    {
        Width = 880;
        Height = 560;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        ApplyLocalizedText();
        UpdatePreview();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        // 1. Toolbar
        var toolbar = new WrapPanel { Margin = new Thickness(0) };
        FlowAlign.End(toolbar);
        // Keys, not localized text: StyleButton stores the key in
        // Tag for live re-localization (passing T(key) froze the
        // buttons in the language the window first opened in).
        StyleButton(_btnPick, "Invoice.FindItem");
        StyleButton(_btnGen, "Common.New");
        StyleButton(_btnSave, "BarcodeTool.SaveToItem");
        StyleButton(_btnPrint, "BarcodeTool.Print");
        // Print-button dropdown: saved barcode designs by name
        // (+default); choosing one prints with that design.
        _btnPrintDesigns.Content = "▾";
        _btnPrintDesigns.Tag = "BarcodeDesign.Design";
        _btnPrintDesigns.MinWidth = 28;
        _btnPrintDesigns.Margin = new Thickness(0, 0, 8, 0);
        _btnPrintDesigns.SetResourceReference(StyleProperty, "VisuButtonStyle");
        _btnPrintDesigns.Click += async (_, _) => await ShowPrintDesignsAsync();
        StyleButton(_btnAddSchedule, "BarcodeTool.AddToSchedule");
        StyleButton(_btnClose, "Common.Close");
        _btnClose.Click += (_, _) => Close();
        // Enter in the item code/name opens the item search
        // window (owner search rule 2026-12-16).
        AttachEnterAction(_txtItemCode, PickItem);
        AttachEnterAction(_txtItemName, PickItem);
        ContextualSearchRegistry.Register(_txtItemCode,
            () => { PickItem(); return true; });
        ContextualSearchRegistry.Register(_txtItemName,
            () => { PickItem(); return true; });

        _btnPick.Click += (_, _) => PickItem();
        _txtItemCode.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.F9)
            {
                e.Handled = true;
                PickItem();
            }
        };
        _btnSave.Click += (_, _) => SaveToItem();
        _btnPrint.Click += async (_, _) => await PrintCopiesAsync();
        _btnGen.Click += (_, _) =>
        {
            _schedule.Clear();
            _schedule.Add(new PrintRow());
            _scheduleGrid.SelectedItem = _schedule[0];
            _scheduleGrid.CurrentCell = new DataGridCellInfo(
                _schedule[0], _scheduleGrid.Columns[0]);
            _scheduleGrid.Focus();
            _scheduleGrid.BeginEdit();
        };

        // Table-only window (owner 2026-12-18): no header fields,
        // no preview image — the whole window is the table, with
        // the main buttons at the bottom.
        toolbar.Children.Add(_btnGen);
        toolbar.Children.Add(_btnPrint);
        toolbar.Children.Add(_btnPrintDesigns);
        toolbar.Children.Add(_btnClose);
        // Explorer-style bottom command bar: flat, transparent, subtle 1px top divider.
        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);
        root.Children.Add(actionBar);

        // Print schedule table: owner column order — item
        // name, unit, count, color, size, barcode last. Docked
        // above the bottom command bar, full width.
        _scheduleGrid.AutoGenerateColumns = false;
        _scheduleGrid.CanUserAddRows = false;
        _scheduleGrid.CanUserDeleteRows = true;
        _scheduleGrid.IsReadOnly = false;
        _scheduleGrid.Margin = new Thickness(0, 8, 0, 0);
        _scheduleGrid.ItemsSource = _schedule;
        _scheduleGrid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _scheduleGrid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _scheduleGrid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        // First column IS the search field (owner 2026-12-18):
        // typing part of a item name searches live in the
        // dropdown; choosing fills unit/barcode/price/data.
        var nameColumn = new DataGridComboBoxColumn
        {
            Header = T("MatCard.Name"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 200,
            TextBinding = new System.Windows.Data.Binding(nameof(PrintRow.Name))
            { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }
        };
        var nameStyle = new Style(typeof(ComboBox));
        nameStyle.Setters.Add(new Setter(ComboBox.IsEditableProperty, true));
        nameStyle.Setters.Add(new Setter(ComboBox.IsTextSearchEnabledProperty, true));
        nameStyle.Setters.Add(new Setter(ComboBox.ItemsSourceProperty,
            Items().Select(m => m.Name).Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct().OrderBy(n => n).ToList()));
        nameColumn.EditingElementStyle = nameStyle;
        nameColumn.ElementStyle = nameStyle;
        _scheduleGrid.Columns.Add(nameColumn);
        _scheduleGrid.Columns.Add(ComboColumn("Invoice.Col.Unit",
            nameof(PrintRow.Unit), nameof(PrintRow.Units), 110));
        _scheduleGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("BarcodeTool.Count"),
            Binding = new System.Windows.Data.Binding(nameof(PrintRow.Copies)),
            Width = 76
        });
        _scheduleGrid.Columns.Add(ComboColumn("MatCard.Color",
            nameof(PrintRow.Color), nameof(PrintRow.Colors), 110));
        _scheduleGrid.Columns.Add(ComboColumn("MatCard.SizeSpec",
            nameof(PrintRow.Size), nameof(PrintRow.Sizes), 120));
        _scheduleGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("Invoice.Col.SalePrice"),
            Binding = new System.Windows.Data.Binding(nameof(PrintRow.Price))
            { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged },
            Width = 90
        });
        _scheduleGrid.Columns.Add(ComboColumn("Inventory.Barcode",
            nameof(PrintRow.Barcode), nameof(PrintRow.Barcodes), 160));
        // Single click on unit/color/size/barcode opens that
        // item's values; Enter searches the name cell by name
        // or barcode and opens the same lists on the other cells.
        _scheduleGrid.PreviewMouseLeftButtonDown += ScheduleGrid_PreviewMouseLeftButtonDown;
        _scheduleGrid.PreviewKeyDown += ScheduleGrid_PreviewKeyDown;
        _scheduleGrid.CellEditEnding += ScheduleGrid_CellEditEnding;
        _scheduleGrid.CurrentCellChanged += (_, _) =>
        {
            if (_scheduleGrid.CurrentItem is PrintRow row && row.ItemId != null)
                SyncFormFromRow(row);
        };
        _schedule.Add(new PrintRow());

        root.Children.Add(_scheduleGrid);
        Content = root;
    }

    // ------------------------------------------------------------------
    // Item picker
    // ------------------------------------------------------------------

    private void PickItem()
    {
        try
        {
            var item = SerWin.PickItem(this, _txtItemCode.Text);
            if (item == null)
                return;

            _itemId = item.Id;
            _pickedCode = item.Code;
            _txtItemCode.Text = item.Code;

            var name = item.Name;
            _txtItemName.Text = name;

            // Load the item's persisted barcode and retail price so the
            // window edits the real card values, not blanks.
            if (!string.IsNullOrWhiteSpace(item.Unit1Barcode))
                _txtBarcode.Text = item.Unit1Barcode;
            _txtPrice.Text = item.PriceRetail.ToString("0.00", CultureInfo.InvariantCulture);

            UpdatePreview();
        }
        catch (Exception ex)
        {
            // The picker is optional; failures must not break the window,
            // but they are logged instead of silently swallowed.
            AppHost.Logging?.LogError("BarcodeCreate", "Item picker failed", ex);
        }
    }

    /// <summary>
    /// Persists the barcode and retail price onto the item card
    /// (items.unit1_barcode / price_retail) through MatRepo — the same
    /// full-record save BcdGenWin uses, so no other item field is lost.
    /// Before this, the window printed labels but never saved anything.
    /// </summary>
    // Flush any in-progress schedule-grid edit into the rows before
    // saving/printing reads them.
    private void CommitGridEdits()
    {
        _scheduleGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        _scheduleGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private void SaveToItem()
    {
        CommitGridEdits();
        if (!AppHost.Permissions.Has(PermCat.Inventory.ItemUpdate))
        {
            ShowWarn("Cards.PermissionDenied");
            return;
        }

        var code = _txtItemCode.Text.Trim();
        long? id = _itemId.HasValue && string.Equals(code, _pickedCode, StringComparison.OrdinalIgnoreCase)
            ? _itemId
            : CardStore.ResolveItem(code)?.Id;
        if (id is null)
        {
            ShowWarn("BarcodeTool.ItemNotFound");
            return;
        }
        if (!decimal.TryParse(_txtPrice.Text, NumberStyles.Any, CultureInfo.CurrentCulture, out var price)
            && !decimal.TryParse(_txtPrice.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out price))
        {
            ShowWarn("Cards.InvalidAmount");
            return;
        }

        try
        {
            if (!MatRepo.SaveBarcode(id.Value,
                    string.IsNullOrWhiteSpace(_txtBarcode.Text) ? null : _txtBarcode.Text.Trim(), price))
            {
                ShowWarn("Cards.NotFound");
                return;
            }
            _itemId = id.Value;
            _pickedCode = code;
            ShowInfo("BarcodeTool.SavedToItem");
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("BarcodeCreate", $"Save barcode to item failed | Code={code}", ex);
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ------------------------------------------------------------------
    // Preview (real Code-128)
    // ------------------------------------------------------------------

    private void UpdatePreview()
    {
        _prevName.Text = _chkIncludeName.IsChecked == true ? _txtItemName.Text : string.Empty;
        _prevPrice.Text = _chkIncludePrice.IsChecked == true ? _txtPrice.Text : string.Empty;
        _prevCode.Text = _txtBarcode.Text;

        _prevBarcodeBars.Children.Clear();
        var code = _txtBarcode.Text;
        if (string.IsNullOrWhiteSpace(code)) code = "12345678";

        // Real Code-128 render, compact module width to fit the 240pt card.
        _prevBarcodeBars.Children.Add(Code128.BuildVisual(
            code,
            moduleWidth: 0.9,
            barHeight: 44,
            quietZone: 4));
    }

    // ------------------------------------------------------------------
    // Printing
    // ------------------------------------------------------------------


    // ------------------------------------------------------------------
    // Print schedule table (owner spec 2026-12-17)
    // ------------------------------------------------------------------

    private static readonly string[] ColorKeys =
    {
        "White", "Black", "Red", "Green", "Blue", "Yellow",
        "Orange", "Brown", "Gray", "Silver", "Gold"
    };

    private List<MatRepo.MatRec>? _items;

    private List<MatRepo.MatRec> Items()
    {
        if (_items != null) return _items;
        try { _items = MatRepo.LoadAll(); }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("BarWin", "Load items for barcode table failed", ex);
            _items = new List<MatRepo.MatRec>();
        }
        return _items;
    }

    private static DataGridComboBoxColumn ComboColumn(
        string headerKey, string valuePath, string itemsPath, double width)
    {
        var column = new DataGridComboBoxColumn
        {
            Header = T(headerKey),
            Width = width,
            TextBinding = new System.Windows.Data.Binding(valuePath)
            { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }
        };
        // Per-row option lists: the item's own units / colors /
        // sizes / barcodes, bound from the row itself.
        var style = new Style(typeof(ComboBox));
        style.Setters.Add(new Setter(ComboBox.ItemsSourceProperty,
            new System.Windows.Data.Binding(itemsPath)));
        style.Setters.Add(new Setter(ComboBox.IsEditableProperty, true));
        column.EditingElementStyle = style;
        column.ElementStyle = style;
        return column;
    }

    // Unit usage is priority, not exclusion (owner 2026-12-17):
    // every unit and its barcode stays a choice in the print
    // table; the Sale-marked unit is only the row's default.
    // Units beyond the legacy five come from units_json with
    // their usage.
    // Item units are UNLIMITED (owner 2026-12-18): every unit
    // in units_json is a choice with its own barcode and price;
    // the legacy five columns are only the fallback for cards
    // saved before units_json existed.
    private static List<(string Unit, string Barcode, string Usage, decimal? Price)>
        UnitBarcodes(MatRepo.MatRec m)
    {
        var rows = new List<(string, string, string, decimal?)>();
        if (!string.IsNullOrWhiteSpace(m.UnitsJson))
        {
            try
            {
                var saved = System.Text.Json.JsonSerializer
                    .Deserialize<List<MatUnitRow>>(m.UnitsJson) ?? new();
                rows.AddRange(saved
                    .Where(u => !string.IsNullOrWhiteSpace(u.UnitName))
                    .Select(u => (u.UnitName.Trim(),
                        (u.Barcode ?? string.Empty).Trim(), u.Usage,
                        u.PriceSale ?? u.PriceRetail)));
            }
            catch (System.Text.Json.JsonException ex)
            {
                AppHost.Logging?.LogError("BarWin", "Units JSON parse failed", ex);
            }
        }
        if (rows.Count == 0)
            rows.AddRange(new[]
            {
                (m.Unit1, m.Unit1Barcode, m.Unit1Usage),
                (m.Unit2, m.Unit2Barcode, m.Unit2Usage),
                (m.Unit3, m.Unit3Barcode, m.Unit3Usage),
                (m.Unit4, m.Unit4Barcode, m.Unit4Usage),
                (m.Unit5, m.Unit5Barcode, m.Unit5Usage)
            }
            .Where(u => !string.IsNullOrWhiteSpace(u.Item1))
            .Select(u => (u.Item1!.Trim(), (u.Item2 ?? string.Empty).Trim(),
                u.Item3 ?? string.Empty, (decimal?)null)));
        return rows;
    }

    // Search finds a item by any unit barcode; the row then
    // defaults to the Sale-priority unit, changeable to any unit.
    private static bool AnyBarcode(MatRepo.MatRec m, string query) =>
        UnitBarcodes(m).Select(u => u.Barcode)
            .Concat(new[] { m.Gtin ?? string.Empty })
            .Any(b => string.Equals(b.Trim(), query, StringComparison.OrdinalIgnoreCase));

    private static string ColorDisplay(string? color)
    {
        if (string.IsNullOrWhiteSpace(color)
            || string.Equals(color, "None", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var localized = T("MatCard.Color." + color.Trim());
        return string.IsNullOrWhiteSpace(localized)
            || localized.StartsWith("MatCard.Color.", StringComparison.Ordinal)
            ? color.Trim() : localized;
    }

    // Same-name items are the color/size variants of one
    // item; their colors and sizes are what the color and
    // size cells offer (plus the full color palette).
    private List<MatRepo.MatRec> Variants(MatRepo.MatRec m) =>
        Items().Where(x => string.Equals(
            x.Name?.Trim(), m.Name?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Items-directory right-mouse entry: open with
    /// this item already queued as the first print row (unit,
    /// barcode and price filled from its card).</summary>
    public void PresetItem(long itemId)
    {
        var item = Items().FirstOrDefault(m => m.Id == itemId);
        if (item is null)
            return;
        var row = _schedule.FirstOrDefault(r => r.ItemId is null
            && string.IsNullOrWhiteSpace(r.Name)) ?? new PrintRow();
        if (!_schedule.Contains(row))
            _schedule.Insert(0, row);
        FillRow(row, item);
        _scheduleGrid.SelectedItem = row;
    }

    private void FillRow(PrintRow row, MatRepo.MatRec m)
    {
        var units = UnitBarcodes(m);
        var variants = Variants(m);
        row.ItemId = m.Id;
        row.Code = m.Code;
        row.Name = m.Name;
        row.Units = units.Select(u => u.Unit).Distinct().ToList();
        // Default unit: Sale-usage priority first, then the
        // card's sales/default unit; every unit stays choosable.
        var usagePreferred = MatUnitRow.Preferred(
            units.Select(u => new MatUnitRow
            {
                UnitName = u.Unit,
                Usage = u.Usage
            }), salesSide: true)?.UnitName;
        var preferred = new[] { usagePreferred, m.SalesUnit, m.DefaultUnit }
            .FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)
                && row.Units.Contains(u.Trim()));
        row.Unit = preferred?.Trim() ?? row.Units.FirstOrDefault() ?? string.Empty;
        row.Barcodes = units.Select(u => u.Barcode)
            .Concat(new[] { (m.Gtin ?? string.Empty).Trim() })
            .Where(b => b.Length > 0).Distinct().ToList();
        row.Barcode = units.FirstOrDefault(u => u.Unit == row.Unit).Barcode
            is { Length: > 0 } unitBarcode
            ? unitBarcode
            : row.Barcodes.FirstOrDefault() ?? string.Empty;
        row.Colors = variants.Select(v => ColorDisplay(v.Color))
            .Concat(ColorKeys.Select(k => ColorDisplay(k)))
            .Where(c => c.Length > 0).Distinct().ToList();
        row.Color = ColorDisplay(m.Color);
        row.Sizes = variants.Select(v => (v.SizeSpec ?? string.Empty).Trim())
            .Where(s => s.Length > 0).Distinct().ToList();
        row.Size = (m.SizeSpec ?? string.Empty).Trim();
        row.Price = (units.FirstOrDefault(u => u.Unit == row.Unit).Price
                     ?? m.PriceRetail).ToString("0.00", CultureInfo.InvariantCulture);
        if (row.Copies < 1) row.Copies = 1;
        EnsureTrailingEmptyRow();
        SyncFormFromRow(row);
    }

    private void EnsureTrailingEmptyRow()
    {
        if (_schedule.Count == 0 || _schedule[^1].ItemId != null
            || !string.IsNullOrWhiteSpace(_schedule[^1].Name))
            _schedule.Add(new PrintRow());
    }

    private void SyncFormFromRow(PrintRow row)
    {
        _itemId = row.ItemId;
        _pickedCode = row.Code;
        _txtItemCode.Text = row.Code;
        _txtItemName.Text = row.Name;
        _txtBarcode.Text = row.Barcode;
        if (!string.IsNullOrWhiteSpace(row.Price)) _txtPrice.Text = row.Price;
        _txtCopies.Text = Math.Clamp(row.Copies, 1, 500)
            .ToString(CultureInfo.InvariantCulture);
        UpdatePreview();
    }

    // Name-cell search: exact barcode/code wins, then a unique
    // name match fills the row directly; none or many opens the
    // item search window with the typed text (owner rule).
    private void SearchRowItem(PrintRow row, string query)
    {
        query = (query ?? string.Empty).Trim();
        MatRepo.MatRec? match = null;
        if (query.Length > 0)
        {
            var all = Items();
            match = all.FirstOrDefault(m =>
                    string.Equals(m.Code, query, StringComparison.OrdinalIgnoreCase)
                    || AnyBarcode(m, query));
            if (match == null)
            {
                // All typed words, any order (docs/NAME_SEARCH_2026-12-23.md).
                var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var byName = all.Where(m =>
                {
                    var hay = string.Join(" ", m.Name, m.ShortName, m.SearchName, m.Code);
                    return words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase));
                }).ToList();
                if (byName.Count == 1) match = byName[0];
            }
        }
        match ??= SerWin.PickItem(this, query);
        if (match == null) return;
        FillRow(row, match);
        OpenCellDropdown(row, 1); // unit: choose the unit for the barcode
    }

    private void OpenCellDropdown(PrintRow row, int columnIndex)
    {
        _scheduleGrid.SelectedItem = row;
        _scheduleGrid.CurrentCell = new DataGridCellInfo(
            row, _scheduleGrid.Columns[columnIndex]);
        _scheduleGrid.Focus();
        _scheduleGrid.BeginEdit();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var cell = FindCell(row, columnIndex);
            if (cell?.Content is ComboBox combo)
                combo.IsDropDownOpen = true;
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private DataGridCell? FindCell(PrintRow row, int columnIndex)
    {
        if (_scheduleGrid.ItemContainerGenerator.ContainerFromItem(row)
            is not DataGridRow gridRow) return null;
        var presenter = FindChild<DataGridCellsPresenter>(gridRow);
        return presenter?.ItemContainerGenerator
            .ContainerFromIndex(columnIndex) as DataGridCell;
    }

    private static TChild? FindChild<TChild>(DependencyObject parent)
        where TChild : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TChild hit) return hit;
            var nested = FindChild<TChild>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static DataGridCell? CellFrom(object source)
    {
        var node = source as DependencyObject;
        while (node != null && node is not DataGridCell)
            node = VisualTreeHelper.GetParent(node);
        return node as DataGridCell;
    }

    // Single click on unit/color/size/barcode shows that
    // item's data for the column (owner spec).
    private void ScheduleGrid_PreviewMouseLeftButtonDown(
        object sender, MouseButtonEventArgs e)
    {
        var cell = CellFrom(e.OriginalSource);
        if (cell == null || cell.IsEditing) return;
        var columnIndex = _scheduleGrid.Columns.IndexOf(cell.Column);
        if (columnIndex is not (1 or 3 or 4 or 6)) return;
        if (cell.DataContext is not PrintRow row) return;
        e.Handled = true;
        // Owner defect 2026-12-23: clicking the unit cell opened
        // another window. The list opens IN PLACE only; with no
        // item yet, move to the name cell for entry/search there.
        if (row.ItemId == null)
        {
            _scheduleGrid.SelectedItem = row;
            _scheduleGrid.CurrentCell = new DataGridCellInfo(
                row, _scheduleGrid.Columns[0]);
            _scheduleGrid.Focus();
            _scheduleGrid.BeginEdit();
            return;
        }
        OpenCellDropdown(row, columnIndex);
    }

    private void ScheduleGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var columnIndex = _scheduleGrid.CurrentColumn == null
            ? -1 : _scheduleGrid.Columns.IndexOf(_scheduleGrid.CurrentColumn);
        if (_scheduleGrid.CurrentItem is not PrintRow row) return;
        if (columnIndex == 0)
        {
            // Name cell: search by the typed name or barcode.
            var query = row.Name;
            if (Keyboard.FocusedElement is TextBox editor) query = editor.Text;
            e.Handled = true;
            _scheduleGrid.CancelEdit();
            SearchRowItem(row, query);
        }
        else if (columnIndex is 1 or 3 or 4 or 6
                 && Keyboard.FocusedElement is not ComboBox { IsDropDownOpen: true })
        {
            e.Handled = true;
            if (row.ItemId != null) OpenCellDropdown(row, columnIndex);
        }
    }

    // Applying an edited cell: unit drives the barcode, barcode
    // drives the unit, color/size switch to that variant item
    // (its own barcode/price), count is required and clamped.
    private void ScheduleGrid_CellEditEnding(
        object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        if (e.Row.Item is not PrintRow row) return;
        var columnIndex = _scheduleGrid.Columns.IndexOf(e.Column);
        var text = (e.EditingElement as ComboBox)?.Text
            ?? (e.EditingElement as TextBox)?.Text ?? string.Empty;
        text = text.Trim();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            switch (columnIndex)
            {
                case 0:
                    // Typed exact barcode/code or unique name fills
                    // the row without needing Enter.
                    if (text.Length > 0 && row.ItemId == null)
                        SearchRowItem(row, text);
                    break;
                case 1:
                    row.Unit = text;
                    if (row.ItemId != null
                        && Items().FirstOrDefault(m => m.Id == row.ItemId)
                            is { } byUnit)
                    {
                        var chosen = UnitBarcodes(byUnit)
                            .FirstOrDefault(u => u.Unit == text);
                        if (!string.IsNullOrWhiteSpace(chosen.Barcode))
                            row.Barcode = chosen.Barcode;
                        if (chosen.Price is decimal unitPrice)
                            row.Price = unitPrice.ToString("0.00", CultureInfo.InvariantCulture);
                    }
                    break;
                case 2:
                    row.Copies = Math.Clamp(row.Copies, 1, 500);
                    break;
                case 3:
                case 4:
                    if (columnIndex == 3) row.Color = text; else row.Size = text;
                    SwitchVariant(row);
                    break;
                case 6:
                    row.Barcode = text;
                    if (row.ItemId != null
                        && Items().FirstOrDefault(m => m.Id == row.ItemId)
                            is { } byBarcode)
                    {
                        var chosen = UnitBarcodes(byBarcode)
                            .FirstOrDefault(u => u.Barcode == text);
                        if (!string.IsNullOrWhiteSpace(chosen.Unit)) row.Unit = chosen.Unit;
                        if (chosen.Price is decimal unitPrice)
                            row.Price = unitPrice.ToString("0.00", CultureInfo.InvariantCulture);
                    }
                    break;
            }
            if (row.ItemId != null) SyncFormFromRow(row);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void SwitchVariant(PrintRow row)
    {
        if (row.ItemId == null) return;
        var current = Items().FirstOrDefault(m => m.Id == row.ItemId);
        if (current == null) return;
        var variant = Variants(current).FirstOrDefault(v =>
            (row.Color.Length == 0 || ColorDisplay(v.Color) == row.Color)
            && (row.Size.Length == 0
                || string.Equals((v.SizeSpec ?? string.Empty).Trim(), row.Size,
                    StringComparison.OrdinalIgnoreCase)));
        if (variant != null && variant.Id != current.Id)
        {
            var unit = row.Unit;
            var copies = row.Copies;
            FillRow(row, variant);
            row.Copies = copies;
            if (row.Units.Contains(unit))
            {
                row.Unit = unit;
                var barcode = UnitBarcodes(variant)
                    .FirstOrDefault(u => u.Unit == unit).Barcode;
                if (!string.IsNullOrWhiteSpace(barcode)) row.Barcode = barcode;
            }
        }
    }

    private void AddToSchedule()
    {
        var barcode = (_txtBarcode.Text ?? string.Empty).Trim();
        if (barcode.Length == 0)
        {
            MessageBox.Show(this, T("Messages.InvalidInput"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _ = int.TryParse(_txtCopies.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies);
        var row = _schedule.FirstOrDefault(r => r.ItemId == null
            && string.IsNullOrWhiteSpace(r.Name)) ?? new PrintRow();
        var item = _itemId != null
            ? Items().FirstOrDefault(m => m.Id == _itemId)
            : Items().FirstOrDefault(m => string.Equals(
                m.Code, _txtItemCode.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (item != null)
        {
            FillRow(row, item);
            row.Barcode = barcode; // keep a manually edited barcode
        }
        else
        {
            row.Code = _txtItemCode.Text.Trim();
            row.Name = _txtItemName.Text.Trim();
            row.Barcode = barcode;
            row.Barcodes = new List<string> { barcode };
        }
        row.Price = _chkIncludePrice.IsChecked == true ? _txtPrice.Text.Trim() : string.Empty;
        row.Copies = Math.Clamp(copies, 1, 500);
        if (!_schedule.Contains(row)) _schedule.Add(row);
        EnsureTrailingEmptyRow();
        _scheduleGrid.SelectedItem = row;
        _scheduleGrid.ScrollIntoView(row);
    }

    private async System.Threading.Tasks.Task ShowPrintDesignsAsync()
    {
        var designs = await LabelDesignRepo.ListCurrentAsync(CurrentCompanyCode);
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        if (designs.Count == 0)
        {
            menu.Items.Add(new MenuItem
            {
                Header = T("BarcodeDesign.NoDesigns"), IsEnabled = false
            });
        }
        foreach (var design in designs)
        {
            var item = new MenuItem
            {
                Header = design.DesignName + (design.IsDefault
                    ? " " + T("BarcodeDesign.DefaultSuffix") : string.Empty),
                IsCheckable = true,
                IsChecked = _selectedDesignId == design.DesignID
            };
            var designId = design.DesignID;
            item.Click += async (_, _) =>
            {
                _selectedDesignId = designId;
                await PrintCopiesAsync();
            };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = _btnPrintDesigns;
        menu.IsOpen = true;
    }

    private Dictionary<string, string> LabelValues(PrintRow row)
    {
        var item = row.ItemId != null
            ? Items().FirstOrDefault(m => m.Id == row.ItemId)
            : null;
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ITEM_NAME"] = row.Name,
            ["ITEM_CODE"] = row.Code,
            ["BARCODE"] = row.Barcode.Trim(),
            ["SALE_PRICE"] = row.Price,
            ["UNIT"] = row.Unit,
            ["CLASS"] = item?.Class ?? string.Empty,
            ["ITEMS_GROUP"] = item?.GroupCode ?? string.Empty,
            ["BRAND"] = item?.Brand ?? string.Empty,
            ["COMPANY_NAME"] = AppState.CurrentCompanyDisplayName ?? string.Empty
        };
    }

    private async System.Threading.Tasks.Task PrintCopiesAsync()
    {
        CommitGridEdits();
        // The company's default barcode design (Barcode Designer)
        // styles these labels too — previously Print Barcode
        // ignored it and always printed the historic layout.
        var labelDesign = _selectedDesignId is int chosenId
            ? await LabelDesignRepo.LoadDesignAsync(chosenId)
              ?? await LabelDesignRepo.ResolveDefaultAsync(CurrentCompanyCode)
            : await LabelDesignRepo.ResolveDefaultAsync(CurrentCompanyCode);
        var style = labelDesign?.ToStyle();
        var printRows = _schedule
            .Where(r => !string.IsNullOrWhiteSpace(r.Barcode))
            .ToList();
        if (printRows.Count > 0)
        {
            var printedSchedule = BarcodeLabelPrinter.PrintSchedule(
                this, T("BarcodeTool.Print"),
                printRows.Select(r => (
                    string.Join(" ", new[] { r.Name, r.Color, r.Size }
                        .Where(s => !string.IsNullOrWhiteSpace(s))),
                    r.Barcode.Trim(),
                    string.IsNullOrWhiteSpace(r.Price) ? null : r.Price,
                    Math.Clamp(r.Copies, 1, 500), style,
                    (IReadOnlyDictionary<string, string>?)LabelValues(r))).ToList(),
                columns: Math.Clamp(labelDesign?.RollColumns ?? 3, 1, 12), PreferredPrinter);
            if (printedSchedule)
                MessageBox.Show(this, T("BarcodeTool.PrintSuccess"), T("BarcodeTool.Print"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var code = (_txtBarcode.Text ?? string.Empty).Trim();
        if (code.Length == 0)
        {
            MessageBox.Show(this, T("Messages.InvalidInput"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _ = int.TryParse(_txtCopies.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies);
        if (copies < 1) copies = 1;
        if (copies > 500) copies = 500;

        var name = _chkIncludeName.IsChecked == true ? _txtItemName.Text : string.Empty;
        var priceText = _chkIncludePrice.IsChecked == true ? _txtPrice.Text : null;

        var printed = style is null
            ? BarcodeLabelPrinter.PrintCopies(
                this, T("BarcodeTool.Print"), name, code, priceText, copies, columns: 3, PreferredPrinter)
            : BarcodeLabelPrinter.PrintSchedule(
                this, T("BarcodeTool.Print"),
                new List<(string, string, string?, int, LabelStyle?,
                    IReadOnlyDictionary<string, string>?)>
                {
                    (name, code, priceText, copies, style,
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["ITEM_NAME"] = name,
                            ["ITEM_CODE"] = _txtItemCode.Text.Trim(),
                            ["BARCODE"] = code,
                            ["SALE_PRICE"] = priceText ?? string.Empty,
                            ["COMPANY_NAME"] = AppState.CurrentCompanyDisplayName ?? string.Empty
                        })
                },
                columns: Math.Clamp(labelDesign?.RollColumns ?? 3, 1, 12), PreferredPrinter);

        if (printed)
        {
            MessageBox.Show(
                this,
                T("BarcodeTool.PrintSuccess"),
                T("BarcodeTool.Print"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    // ------------------------------------------------------------------
    // Localization helpers
    // ------------------------------------------------------------------

    protected override void ApplyLocalizedText()
    {
        Title = L("Inventory.PrintBarcode", "Print Barcode");
        string[] headerKeys =
        {
            "MatCard.Name", "Invoice.Col.Unit", "BarcodeTool.Count",
            "MatCard.Color", "MatCard.SizeSpec", "Invoice.Col.SalePrice",
            "Inventory.Barcode"
        };
        for (var i = 0; i < headerKeys.Length && i < _scheduleGrid.Columns.Count; i++)
            _scheduleGrid.Columns[i].Header = T(headerKeys[i]);
        _chkIncludeName.Content = T("BarcodeTool.IncludeName");
        _chkIncludePrice.Content = T("BarcodeTool.IncludePrice");

        // Only symbologies the engine actually renders are offered —
        // never show an option that prints something else. Code 128
        // is the single rendered symbology, so the field is a fixed
        // display, not an editable choice that would be ignored.
        _cbType.Items.Clear();
        _cbType.Items.Add("Code 128");
        _cbType.SelectedIndex = 0;
        _cbType.IsEnabled = false;

        RefreshLocalizedContent(Content as DependencyObject);
        UpdatePreview();
    }

    private static string L(string key, string fallback)
    {
        try
        {
            var s = T(key);
            return string.IsNullOrWhiteSpace(s) || string.Equals(s, key, StringComparison.Ordinal)
                ? fallback
                : s;
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("BarWin", $"Localization lookup failed | Key={key}", ex);
            return fallback;
        }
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
}
