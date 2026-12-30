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
using ShouTech.App.Interaction;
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
    // Printable entry schedule (Man 2026-12-26: the window was
    // a bare table with only Close — no header fields, no basic
    // buttons). The contract row is New / Edit / Delete /
    // Cancel / Preview / Print / Close; secondary actions
    // (find item, add to schedule, save to item, designs) move
    // to the bar's right-click, losing nothing.
    protected override WindowButtonKind ButtonKind =>
        WindowButtonKind.PrintableEntry;

    private readonly TextBox _txtItemCode = new();
    private readonly TextBox _txtItemName = new();
    private readonly TextBox _txtBarcode = new();
    private readonly TextBox _txtPrice = new() { Text = "0.00" };
    private readonly ComboBox _cbType = new();
    private readonly CheckBox _chkIncludePrice = new() { IsChecked = true, Margin = new Thickness(0, 4, 10, 4) };
    private readonly CheckBox _chkIncludeName = new() { IsChecked = true, Margin = new Thickness(0, 4, 10, 4) };
    private readonly TextBox _txtCopies = new() { Text = "1" };

    private readonly Button _btnGen = new();
    private readonly Button _btnEdit = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnCancel = new();
    private readonly Button _btnPreview = new();
    private readonly Button _btnPrint = new();
    private readonly ComboBox _cbDesign = new();
    private readonly List<int?> _designIds = new();
    private readonly TextBlock _status = new();
    private readonly Button _btnPrintDesigns = new();
    private int? _selectedDesignId;
    private readonly Button _btnPick = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnAddSchedule = new();
    // Print schedule (owner 2026-12-16/17): queue many items,
    // then print the whole schedule at once. Column order is the
    // owner's: item name (search by name or barcode), unit,
    // count required, color, size, price, and last the item
    // barcode. NO combo columns (owner 2026-12-25): every column
    // is a plain search-and-insert field — typing part of a
    // value and Enter finds and inserts the matching item /
    // unit / variant / barcode, and inserting an item fills
    // every visible field from its card.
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
        StyleButton(_btnEdit, "Common.Edit");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnCancel, "Common.Cancel");
        StyleButton(_btnPreview, "Common.Preview");
        StyleButton(_btnSave, "BarcodeTool.SaveToItem");
        StyleButton(_btnPrint, "BarcodeTool.Print");
        // Print-button dropdown: saved barcode designs by name
        // (+default); choosing one prints with that design.
        _btnPrintDesigns.Content = "▾";
        _btnPrintDesigns.Tag = "BarcodeDesign.Design";
        _btnPrintDesigns.MinWidth = 28;
        _btnPrintDesigns.Margin = new Thickness(0, 0, 8, 0);
        _btnPrintDesigns.SetResourceReference(StyleProperty, "VisuButtonStyle");
        _btnPrintDesigns.Click += async (_, _) =>
            await GuardedAsync("ShowPrintDesigns", ShowPrintDesignsAsync);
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
        // Every handler guarded (Man 2026-12-26 SYS-0002):
        // an unguarded async/sync handler surfaces as the
        // generic dispatcher error and collapses entry; these
        // report the numbered window error instead.
        _btnSave.Click += (_, _) => Guarded("SaveToItem", SaveToItem);
        _btnAddSchedule.Click += (_, _) =>
            Guarded("AddToSchedule", AddToSchedule);
        _btnEdit.Click += (_, _) =>
            Guarded("EditSelectedRow", EditSelectedRow);
        _btnDelete.Click += (_, _) =>
            Guarded("DeleteSelectedRow", DeleteSelectedRow);
        _btnCancel.Click += (_, _) =>
            Guarded("CancelRowEdit", CancelRowEdit);
        _btnPreview.Click += async (_, _) =>
            await GuardedAsync("PreviewLabels", PreviewLabelsAsync);
        _btnPrint.Click += async (_, _) =>
            await GuardedAsync("PrintCopies", PrintCopiesAsync);
        _btnGen.Click += (_, _) => Guarded("NewSchedule", () =>
        {
            _schedule.Clear();
            _schedule.Add(new PrintRow());
            ClearHeader();
            _scheduleGrid.SelectedItem = _schedule[0];
            _scheduleGrid.CurrentCell = new DataGridCellInfo(
                _schedule[0], _scheduleGrid.Columns[0]);
            _scheduleGrid.Focus();
            _scheduleGrid.BeginEdit();
        });

        // Basic buttons in Man's order (2026-12-26), secondary
        // actions after them (central pass overflows those to
        // the bar's right-click).
        toolbar.Children.Add(_btnGen);
        toolbar.Children.Add(_btnEdit);
        toolbar.Children.Add(_btnDelete);
        toolbar.Children.Add(_btnCancel);
        toolbar.Children.Add(_btnPreview);
        toolbar.Children.Add(_btnPrint);
        toolbar.Children.Add(_btnPrintDesigns);
        toolbar.Children.Add(_btnPick);
        toolbar.Children.Add(_btnAddSchedule);
        toolbar.Children.Add(_btnSave);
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
        // First column IS the search cell, NOT a combo (owner
        // 2026-12-23): typing part of an item name and Enter
        // brings the unique match into the row, or opens the
        // item search window (SearchRowItem).
        var nameColumn = new DataGridTextColumn
        {
            Header = T("MatCard.Name"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 200,
            Binding = new System.Windows.Data.Binding(nameof(PrintRow.Name))
            { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }
        };
        // Service row-number column first, then the Name search
        // column (standing table rule, Man 2026-12-24).
        DataGridTableBehavior.SetShowRowNumbers(_scheduleGrid, true);
        _scheduleGrid.Columns.Add(nameColumn);
        _scheduleGrid.Columns.Add(SearchColumn("Invoice.Col.Unit",
            nameof(PrintRow.Unit), 110));
        _scheduleGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("BarcodeTool.Count"),
            Binding = new System.Windows.Data.Binding(nameof(PrintRow.Copies)),
            Width = 76
        });
        _scheduleGrid.Columns.Add(SearchColumn("MatCard.Color",
            nameof(PrintRow.Color), 110));
        _scheduleGrid.Columns.Add(SearchColumn("MatCard.SizeSpec",
            nameof(PrintRow.Size), 120));
        _scheduleGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("Invoice.Col.SalePrice"),
            Binding = new System.Windows.Data.Binding(nameof(PrintRow.Price))
            { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged },
            Width = 90
        });
        _scheduleGrid.Columns.Add(SearchColumn("Inventory.Barcode",
            nameof(PrintRow.Barcode), 160));
        // Enter in any search field searches and inserts:
        // name by name/barcode, unit/color/size/barcode within
        // the inserted item's own values (or across items when
        // the row is still empty).
        _scheduleGrid.PreviewKeyDown += ScheduleGrid_PreviewKeyDown;
        _scheduleGrid.CellEditEnding += ScheduleGrid_CellEditEnding;
        _scheduleGrid.CurrentCellChanged += (_, _) =>
            Guarded("CurrentCellChanged", () =>
            {
                if (_scheduleGrid.CurrentItem is PrintRow row && row.ItemId != null)
                    SyncFormFromRow(row);
            });
        _schedule.Add(new PrintRow());
        _schedule.CollectionChanged += (_, _) =>
            Guarded("UpdateStatus", UpdateStatus);

        // Header fields + live label preview on top (Man
        // 2026-12-26), status above the bottom bar, table fills
        // the rest. Docked panels are added before the filling
        // grid so the bar can never swallow the window.
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        _status.Margin = new Thickness(0, 8, 0, 0);
        _status.FontWeight = FontWeights.SemiBold;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(actionBar);
        root.Children.Add(_scheduleGrid);
        Content = root;
        UpdateStatus();
        Loaded += async (_, _) => await LoadDesignsAsync();
    }


    // ------------------------------------------------------------------
    // Header fields + live preview (Man 2026-12-26)
    // ------------------------------------------------------------------

    private static TextBlock HeaderLabel(string key)
    {
        var label = new TextBlock
        {
            Text = T(key),
            Tag = key,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        return label;
    }

    private static void StyleField(Control field)
    {
        field.SetResourceReference(StyleProperty,
            field is ComboBox ? "VisuComboBoxStyle" : "VisuTextBoxStyle");
        field.Margin = new Thickness(0, 2, 8, 2);
    }

    private Border BuildHeader()
    {
        foreach (var field in new Control[]
                 {
                     _txtItemCode, _txtItemName, _txtBarcode,
                     _txtPrice, _txtCopies, _cbType, _cbDesign
                 })
            StyleField(field);
        _cbDesign.SelectionChanged += (_, _) =>
        {
            var index = _cbDesign.SelectedIndex;
            _selectedDesignId = index >= 0 && index < _designIds.Count
                ? _designIds[index] : null;
        };
        foreach (var box in new[] { _txtBarcode, _txtPrice, _txtCopies })
            box.TextChanged += (_, _) => UpdatePreview();
        _chkIncludeName.Checked += (_, _) => UpdatePreview();
        _chkIncludeName.Unchecked += (_, _) => UpdatePreview();
        _chkIncludePrice.Checked += (_, _) => UpdatePreview();
        _chkIncludePrice.Unchecked += (_, _) => UpdatePreview();

        // Proportional field pairs, one arrangement like every
        // window: code small, name wide; barcode wide, price and
        // copies small; design wide with the include toggles.
        var fields = new Grid();
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fields.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fields.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(2, GridUnitType.Star) });
        for (var r = 0; r < 3; r++)
            fields.RowDefinitions.Add(new RowDefinition
                { Height = GridLength.Auto });

        void Place(UIElement element, int row, int column, int span = 1)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            if (span > 1) Grid.SetColumnSpan(element, span);
            fields.Children.Add(element);
        }

        Place(HeaderLabel("MatCard.Code"), 0, 0);
        Place(_txtItemCode, 0, 1);
        Place(HeaderLabel("MatCard.Name"), 0, 2);
        Place(_txtItemName, 0, 3);
        Place(HeaderLabel("Inventory.Barcode"), 1, 0);
        Place(_txtBarcode, 1, 1);
        Place(HeaderLabel("Invoice.Col.SalePrice"), 1, 2);
        var priceCopies = new Grid();
        priceCopies.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        priceCopies.ColumnDefinitions.Add(new ColumnDefinition
            { Width = GridLength.Auto });
        priceCopies.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_txtPrice, 0);
        priceCopies.Children.Add(_txtPrice);
        var copiesLabel = HeaderLabel("BarcodeTool.Copies");
        Grid.SetColumn(copiesLabel, 1);
        priceCopies.Children.Add(copiesLabel);
        Grid.SetColumn(_txtCopies, 2);
        priceCopies.Children.Add(_txtCopies);
        Place(priceCopies, 1, 3);
        Place(HeaderLabel("BarcodeDesign.Design"), 2, 0);
        Place(_cbDesign, 2, 1);
        var toggles = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        toggles.Children.Add(_chkIncludeName);
        toggles.Children.Add(_chkIncludePrice);
        Place(toggles, 2, 2, span: 2);

        // Live label preview beside the fields: the same name /
        // bars / code / price the historic label prints.
        _prevName.FontWeight = FontWeights.SemiBold;
        _prevName.HorizontalAlignment = HorizontalAlignment.Center;
        _prevName.TextTrimming = TextTrimming.CharacterEllipsis;
        _prevCode.HorizontalAlignment = HorizontalAlignment.Center;
        _prevCode.FontFamily = new FontFamily("Consolas");
        _prevPrice.HorizontalAlignment = HorizontalAlignment.Center;
        _prevPrice.FontWeight = FontWeights.SemiBold;
        _prevBarcodeBars.HorizontalAlignment = HorizontalAlignment.Center;
        var previewStack = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
        previewStack.Children.Add(_prevName);
        previewStack.Children.Add(_prevBarcodeBars);
        previewStack.Children.Add(_prevCode);
        previewStack.Children.Add(_prevPrice);
        _previewCard.Child = previewStack;
        _previewCard.BorderThickness = new Thickness(1);
        _previewCard.CornerRadius = new CornerRadius(6);
        _previewCard.Margin = new Thickness(8, 0, 0, 0);
        _previewCard.MinWidth = 240;
        _previewCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _previewCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");

        var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition
            { Width = GridLength.Auto });
        Grid.SetColumn(fields, 0);
        header.Children.Add(fields);
        Grid.SetColumn(_previewCard, 1);
        header.Children.Add(_previewCard);
        return new Border { Child = header };
    }

    private void ClearHeader()
    {
        _itemId = null;
        _pickedCode = string.Empty;
        _txtItemCode.Text = string.Empty;
        _txtItemName.Text = string.Empty;
        _txtBarcode.Text = string.Empty;
        _txtPrice.Text = "0.00";
        _txtCopies.Text = "1";
        UpdatePreview();
        UpdateStatus();
    }

    private async System.Threading.Tasks.Task LoadDesignsAsync()
    {
        try
        {
            var designs = await LabelDesignRepo.ListCurrentAsync(CurrentCompanyCode);
            _designIds.Clear();
            _cbDesign.Items.Clear();
            _designIds.Add(null);
            _cbDesign.Items.Add(T("BarcodeTool.DefaultDesign"));
            foreach (var design in designs)
            {
                _designIds.Add(design.DesignID);
                _cbDesign.Items.Add(design.DesignName + (design.IsDefault
                    ? " " + T("BarcodeDesign.DefaultSuffix") : string.Empty));
            }
            _cbDesign.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "BarWin.LoadDesigns");
        }
    }

    // Numbered reporting for every window handler: nothing in
    // Print Barcode may reach the dispatcher as SYS-0002.
    private void Guarded(string operation, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exGuarded)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exGuarded, "BarWin." + operation);
            ShowWarn("Common.OperationUnavailable");
        }
    }

    private async System.Threading.Tasks.Task GuardedAsync(
        string operation, Func<System.Threading.Tasks.Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exGuarded)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exGuarded, "BarWin." + operation);
            ShowWarn("Common.OperationUnavailable");
        }
    }

    private void UpdateStatus()
    {
        var rows = _schedule.Count(r => !string.IsNullOrWhiteSpace(r.Barcode));
        var copies = _schedule
            .Where(r => !string.IsNullOrWhiteSpace(r.Barcode))
            .Sum(r => Math.Clamp(r.Copies, 1, 500));
        _status.Text = Tf("BarcodeTool.ScheduleStatus", rows, copies);
    }

    private PrintRow? SelectedRow() =>
        _scheduleGrid.SelectedItem as PrintRow
        ?? _scheduleGrid.CurrentItem as PrintRow
        ?? _schedule.FirstOrDefault();

    private void EditSelectedRow()
    {
        if (SelectedRow() is { } row)
            FocusCell(row, 0);
    }

    private void DeleteSelectedRow()
    {
        CommitGridEdits();
        if (SelectedRow() is not { } row)
            return;
        _schedule.Remove(row);
        EnsureTrailingEmptyRow();
        if (SelectedRow() is { } next)
            _scheduleGrid.SelectedItem = next;
        UpdateStatus();
    }

    private void CancelRowEdit()
    {
        _scheduleGrid.CancelEdit(DataGridEditingUnit.Cell);
        _scheduleGrid.CancelEdit(DataGridEditingUnit.Row);
        if (SelectedRow() is { } row && row.ItemId != null)
            SyncFormFromRow(row);
    }

    /// <summary>Preview: the labels as they will print, with the
    /// chosen/default design applied to every schedule row and
    /// its copies (capped on screen, never in print).</summary>
    private async System.Threading.Tasks.Task PreviewLabelsAsync()
    {
        try
        {
            CommitGridEdits();
            var rows = _schedule
                .Where(r => !string.IsNullOrWhiteSpace(r.Barcode))
                .ToList();
            if (rows.Count == 0)
            {
                ShowWarn("Messages.NoData");
                return;
            }
            var labelDesign = _selectedDesignId is int chosenId
                ? await LabelDesignRepo.LoadDesignAsync(chosenId)
                  ?? await LabelDesignRepo.ResolveDefaultAsync(CurrentCompanyCode)
                : await LabelDesignRepo.ResolveDefaultAsync(CurrentCompanyCode);
            var style = labelDesign?.ToStyle();
            var page = new WrapPanel
            {
                Background = Brushes.White,
                Margin = new Thickness(16)
            };
            // Preview is the print job itself: every table row
            // with its own name/price/unit/barcode, repeated by
            // its copies, in the one chosen design template.
            foreach (var row in rows)
            {
                var copies = Math.Clamp(row.Copies, 1, 500);
                for (var i = 0; i < copies; i++)
                    page.Children.Add(BarcodeLabelPrinter.BuildLabel(
                        string.Join(" ", new[] { row.Name, row.Color, row.Size }
                            .Where(x => !string.IsNullOrWhiteSpace(x))),
                        row.Barcode.Trim(),
                        string.IsNullOrWhiteSpace(row.Price) ? null : row.Price,
                        style, LabelValues(row)));
            }
            page.Measure(new Size(760, double.PositiveInfinity));
            page.Arrange(new Rect(new Point(0, 0), page.DesiredSize));
            var preview = new BcdGenWin.BcdPreviewWin(page, PrintCopiesAsync)
                { Owner = this };
            preview.ShowDialog();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "BarWin.PreviewLabels");
            ShowWarn("Common.OperationUnavailable");
        }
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
            _txtPrice.Text = item.PriceList.ToString("0.00", CultureInfo.InvariantCulture);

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
    /// (items.unit1_barcode / price_list) through MatRepo — the same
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
        // Typed text the encoder cannot represent (Arabic, control
        // characters) must blank the preview, never throw out of
        // TextChanged as SYS-0002 while the user is typing.
        try
        {
            _prevBarcodeBars.Children.Add(Code128.BuildVisual(
                code,
                moduleWidth: 0.9,
                barHeight: 44,
                quietZone: 4));
        }
        catch (Exception exPreview)
        {
            AppHost.Logging?.LogError("BarWin",
                "Barcode preview render failed", exPreview);
            _prevBarcodeBars.Children.Clear();
        }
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

    // A search-and-insert field, never a combo (owner
    // 2026-12-25): plain editable text; Enter (or leaving the
    // cell) searches the typed part and inserts the match.
    private static DataGridTextColumn SearchColumn(
        string headerKey, string valuePath, double width) =>
        new()
        {
            Header = T(headerKey),
            Width = width,
            Binding = new System.Windows.Data.Binding(valuePath)
            { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged }
        };

    // Item units are UNLIMITED (owner 2026-12-18): every unit
    // in units_json is a choice with its own barcode and price;
    // the legacy five columns are only the fallback for cards
    // saved before units_json existed.
    private static List<(string Unit, string Barcode, decimal? Price)>
        UnitBarcodes(MatRepo.MatRec m)
    {
        // Central unit list: units_json merged with the
        // unit1..unit5 barcode mirrors (owner defect
        // 2026-12-26: saved barcodes hidden by a stale blank
        // in units_json).
        var rows = MatRepo.UnitsOf(m)
            .Select(u => (u.UnitName.Trim(),
                (u.Barcode ?? string.Empty).Trim(),
                u.PriceSale))
            .ToList();
        if (rows.Count > 0
            && string.IsNullOrWhiteSpace(rows[0].Item2)
            && !string.IsNullOrWhiteSpace(m.Gtin))
            rows[0] = (rows[0].Item1, m.Gtin.Trim(), rows[0].Item3);
        return rows;
    }

    // Search finds a item by any unit barcode; the row then
    // defaults to the sales/default unit, changeable to any unit.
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
        // Inserting an item shows its data in every visible
        // field: name, unit, count, color, size, price, barcode.
        var units = UnitBarcodes(m);
        row.ItemId = m.Id;
        row.Code = m.Code;
        row.Name = m.Name;
        var unitNames = units.Select(u => u.Unit).Distinct().ToList();
        // Default unit: the card sales/default unit; any other
        // unit is reached by typing its name in the unit field.
        var preferred = new[] { m.SalesUnit, m.DefaultUnit }
            .FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)
                && unitNames.Contains(u.Trim()));
        row.Unit = preferred?.Trim() ?? unitNames.FirstOrDefault() ?? string.Empty;
        var unitBarcode = units.FirstOrDefault(u => u.Unit == row.Unit).Barcode;
        row.Barcode = !string.IsNullOrWhiteSpace(unitBarcode)
            ? unitBarcode
            : units.Select(u => u.Barcode)
                .Concat(new[] { (m.Gtin ?? string.Empty).Trim() })
                .FirstOrDefault(b => b.Length > 0) ?? string.Empty;
        row.Color = ColorDisplay(m.Color);
        row.Size = (m.SizeSpec ?? string.Empty).Trim();
        row.Price = (units.FirstOrDefault(u => u.Unit == row.Unit).Price
                     ?? m.PriceList).ToString("0.00", CultureInfo.InvariantCulture);
        if (row.Copies < 1) row.Copies = 1;
        EnsureTrailingEmptyRow();
        SyncFormFromRow(row);
        UpdateStatus();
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
                // Multi-part search, any order, Arabic-Indic
                // digits converted (central SrchTok): typing
                // part of the name brings the unique match.
                var byName = all.Where(m => SrchTok.MatchScore(
                    string.Join(" ", m.Name, m.ShortName, m.SearchName),
                    query, m.Code) > 0).ToList();
                if (byName.Count == 1) match = byName[0];
            }
        }
        match ??= SerWin.PickItem(this, query);
        if (match == null) return;
        FillRow(row, match);
        FocusCell(row, 2); // count: data inserted, set copies
    }

    private void FocusCell(PrintRow row, int columnIndex)
    {
        _scheduleGrid.SelectedItem = row;
        _scheduleGrid.CurrentCell = new DataGridCellInfo(
            row, _scheduleGrid.Columns[columnIndex]);
        _scheduleGrid.Focus();
        _scheduleGrid.BeginEdit();
    }

    // Best unique candidate for a typed part: exact wins, then
    // the central multi-part score; a tie inserts nothing (the
    // typed text stays, never a guessed value).
    private static string? BestMatch(IEnumerable<string> candidates, string query)
    {
        var list = candidates
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var exact = list.FirstOrDefault(c =>
            string.Equals(c, query, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        var scored = list
            .Select(c => (Value: c, Score: SrchTok.MatchScore(c, query)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ToList();
        if (scored.Count == 0) return null;
        return scored.Count == 1 || scored[0].Score > scored[1].Score
            ? scored[0].Value : null;
    }

    private MatRepo.MatRec? RowItem(PrintRow row) =>
        row.ItemId != null
            ? Items().FirstOrDefault(m => m.Id == row.ItemId) : null;

    // Search-and-insert for unit / color / size / barcode
    // fields (owner 2026-12-25, no combos): the typed part is
    // searched in the inserted item's own values first; on an
    // empty row it searches across items and inserts the
    // unique owner, filling every visible field.
    private void SearchInsertCell(PrintRow row, int columnIndex, string query)
    {
        query = (query ?? string.Empty).Trim();
        if (query.Length == 0) return;
        var item = RowItem(row);
        switch (columnIndex)
        {
            case 1: // unit
                if (item != null)
                {
                    var unit = BestMatch(
                        UnitBarcodes(item).Select(u => u.Unit), query);
                    if (unit != null) ApplyUnit(row, item, unit);
                    else row.Unit = query;
                }
                else
                {
                    var owners = Items().Where(m => UnitBarcodes(m)
                        .Any(u => SrchTok.MatchScore(u.Unit, query) > 0)).ToList();
                    if (owners.Count == 1)
                    {
                        FillRow(row, owners[0]);
                        var unit = BestMatch(
                            UnitBarcodes(owners[0]).Select(u => u.Unit), query);
                        if (unit != null) ApplyUnit(row, owners[0], unit);
                    }
                    else SearchRowItem(row, query);
                }
                break;
            case 3: // color
            case 4: // size
                if (item != null)
                {
                    var variants = Variants(item);
                    var value = BestMatch(columnIndex == 3
                        ? variants.Select(v => ColorDisplay(v.Color))
                            .Concat(ColorKeys.Select(ColorDisplay))
                        : variants.Select(v => (v.SizeSpec ?? string.Empty).Trim()),
                        query) ?? query;
                    if (columnIndex == 3) row.Color = value; else row.Size = value;
                    SwitchVariant(row);
                }
                else
                {
                    var owners = Items().Where(m => SrchTok.MatchScore(
                        columnIndex == 3 ? ColorDisplay(m.Color) : m.SizeSpec,
                        query) > 0).ToList();
                    if (owners.Count == 1) FillRow(row, owners[0]);
                    else SearchRowItem(row, query);
                }
                break;
            case 6: // barcode
                if (item != null
                    && BestMatch(UnitBarcodes(item).Select(u => u.Barcode),
                        query) is { } own)
                {
                    ApplyBarcode(row, item, own);
                    break;
                }
                var prefixOwners = Items().Where(m => UnitBarcodes(m).Any(u =>
                        u.Barcode.StartsWith(query,
                            StringComparison.OrdinalIgnoreCase)))
                    .Take(2).ToList();
                var byBarcode = Items().FirstOrDefault(m => AnyBarcode(m, query))
                    ?? (prefixOwners.Count == 1 ? prefixOwners[0] : null);
                if (byBarcode != null)
                {
                    var copies = row.Copies;
                    FillRow(row, byBarcode);
                    row.Copies = copies;
                    var own2 = BestMatch(
                        UnitBarcodes(byBarcode).Select(u => u.Barcode), query);
                    if (own2 != null) ApplyBarcode(row, byBarcode, own2);
                }
                else row.Barcode = query; // manual label barcode stays printable
                break;
        }
        if (row.ItemId != null) SyncFormFromRow(row);
    }

    private static void ApplyUnit(PrintRow row, MatRepo.MatRec item, string unit)
    {
        row.Unit = unit;
        var chosen = UnitBarcodes(item).FirstOrDefault(u => u.Unit == unit);
        if (!string.IsNullOrWhiteSpace(chosen.Barcode))
            row.Barcode = chosen.Barcode;
        if (chosen.Price is decimal price)
            row.Price = price.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static void ApplyBarcode(PrintRow row, MatRepo.MatRec item, string barcode)
    {
        row.Barcode = barcode;
        var chosen = UnitBarcodes(item)
            .FirstOrDefault(u => u.Barcode == barcode);
        if (!string.IsNullOrWhiteSpace(chosen.Unit)) row.Unit = chosen.Unit;
        if (chosen.Price is decimal price)
            row.Price = price.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private void ScheduleGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            ScheduleGridEnter(e);
        }
        catch (Exception ex)
        {
            // Entering an item must never collapse the program
            // (Man 2026-12-26): report numbered, keep the window.
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "BarWin.ScheduleGridEnter");
            ShowWarn("Common.OperationUnavailable");
        }
    }

    private void ScheduleGridEnter(KeyEventArgs e)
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
        else if (columnIndex is 1 or 3 or 4 or 6)
        {
            var query = Keyboard.FocusedElement is TextBox editor
                ? editor.Text : string.Empty;
            e.Handled = true;
            _scheduleGrid.CancelEdit();
            SearchInsertCell(row, columnIndex, query);
            FocusCell(row, 2); // count next, data already inserted
        }
    }

    // Applying an edited cell: name searches the item; unit /
    // color / size / barcode search-and-insert their match;
    // count is required and clamped.
    private void ScheduleGrid_CellEditEnding(
        object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        if (e.Row.Item is not PrintRow row) return;
        var columnIndex = _scheduleGrid.Columns.IndexOf(e.Column);
        var text = ((e.EditingElement as TextBox)?.Text ?? string.Empty).Trim();
        Dispatcher.BeginInvoke(new Action(() =>
        {
          try
          {
            switch (columnIndex)
            {
                case 0:
                    if (text.Length > 0 && row.ItemId == null)
                        SearchRowItem(row, text);
                    break;
                case 1:
                case 3:
                case 4:
                case 6:
                    SearchInsertCell(row, columnIndex, text);
                    break;
                case 2:
                    row.Copies = Math.Clamp(row.Copies, 1, 500);
                    break;
            }
            if (row.ItemId != null) SyncFormFromRow(row);
            UpdateStatus();
          }
          catch (Exception ex)
          {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "BarWin.ScheduleCellEditEnding");
          }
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
            if (UnitBarcodes(variant).Any(u => u.Unit == unit))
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
                await GuardedAsync("PrintWithDesign", async () =>
                {
                    _selectedDesignId = designId;
                    await PrintCopiesAsync();
                });
            menu.Items.Add(item);
        }
        menu.PlacementTarget = _btnPrintDesigns;
        menu.IsOpen = true;
    }

    private Dictionary<string, string> _companyValues = new(StringComparer.OrdinalIgnoreCase);

    private async System.Threading.Tasks.Task LoadCompanyValuesAsync()
    {
        try
        {
            var companies = await CoLocalStore.LoadAsync();
            var rec = companies.FirstOrDefault(c =>
                string.Equals(c.Code, CurrentCompanyCode, StringComparison.OrdinalIgnoreCase));
            if (rec is null) return;
            var arabic = (App.CurrentLanguageCode ?? string.Empty)
                .StartsWith("ar", StringComparison.OrdinalIgnoreCase);
            _companyValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["COMPANY_NAME"] = arabic
                    ? (string.IsNullOrWhiteSpace(rec.Name) ? rec.NameEn : rec.Name)
                    : (string.IsNullOrWhiteSpace(rec.NameEn) ? rec.Name : rec.NameEn),
                ["COMPANY_ADDRESS"] = string.Join(", ",
                    new[] { rec.AddressLine1, rec.AddressLine2, rec.City, rec.Country }
                        .Where(part => !string.IsNullOrWhiteSpace(part))),
                ["COMPANY_PHONE"] = string.IsNullOrWhiteSpace(rec.Phone) ? rec.Mobile : rec.Phone,
                ["COMPANY_TAX_NUMBER"] = rec.TaxNumber,
                ["COMPANY_EMAIL"] = rec.Email,
                ["COMPANY_WEBSITE"] = rec.Website,
                ["CURRENCY"] = rec.CurrencyCode
            };
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("BarWin", "Company label values failed", ex);
        }
    }

    private static string Money(decimal? value, decimal fallback = 0m)
    {
        var amount = value ?? fallback;
        return amount == 0m ? string.Empty
            : amount.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private Dictionary<string, string> LabelValues(PrintRow row)
    {
        var item = row.ItemId != null
            ? Items().FirstOrDefault(m => m.Id == row.ItemId)
            : null;
        MatUnitRow? unit = null;
        if (item is not null && !string.IsNullOrWhiteSpace(item.UnitsJson))
        {
            try
            {
                unit = System.Text.Json.JsonSerializer
                    .Deserialize<List<MatUnitRow>>(item.UnitsJson)?
                    .FirstOrDefault(u => string.Equals(
                        u.UnitName?.Trim(), row.Unit?.Trim(),
                        StringComparison.OrdinalIgnoreCase));
            }
            catch (System.Text.Json.JsonException ex)
            {
                AppHost.Logging?.LogError("BarWin", "Units JSON parse failed", ex);
            }
        }
        var values = new Dictionary<string, string>(_companyValues, StringComparer.OrdinalIgnoreCase)
        {
            ["ITEM_NAME"] = row.Name,
            ["ITEM_CODE"] = row.Code,
            ["BARCODE"] = row.Barcode.Trim(),
            ["GS1_LINK"] = Gs1Link.TryBuild(row.Barcode) ?? string.Empty,
            ["SALE_PRICE"] = row.Price,
            ["HALF_WHOLESALE_PRICE"] = Money(unit?.PriceHalfWholesale),
            ["WHOLESALE_PRICE"] = Money(unit?.PriceWholesale, item?.PriceWholesale ?? 0m),
            ["PURCHASE_PRICE"] = Money(unit?.PricePurchase),
            ["COST_PRICE"] = Money(unit?.PriceCost,
                item is null ? 0m : item.PriceCost != 0m ? item.PriceCost : item.AvgCost),
            ["SPECIAL_PRICE"] = Money(unit?.PriceSpecial, item?.PriceSpecial ?? 0m),
            ["UNIT"] = row.Unit,
            ["DESCRIPTION"] = item?.Description ?? string.Empty,
            ["CLASS"] = item?.Class ?? string.Empty,
            ["ITEMS_GROUP"] = item?.GroupCode ?? string.Empty,
            ["BRAND"] = item?.Brand ?? string.Empty,
            ["COLOR"] = string.IsNullOrWhiteSpace(row.Color) ? ColorDisplay(item?.Color) : row.Color,
            ["SIZE"] = string.IsNullOrWhiteSpace(row.Size) ? (item?.SizeSpec ?? string.Empty) : row.Size,
            ["MODEL"] = item?.Model ?? string.Empty,
            ["TAX_RATE"] = item is null || item.TaxRate == 0m
                ? string.Empty
                : item.TaxRate.ToString("0.##", CultureInfo.InvariantCulture),
            ["BRANCH"] = string.Empty,
            ["EXPIRY_DATE"] = string.Empty,
            ["PRODUCTION_DATE"] = string.Empty,
            ["PRINT_DATE"] = AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        };
        if (!values.TryGetValue("COMPANY_NAME", out var company)
            || string.IsNullOrWhiteSpace(company))
            values["COMPANY_NAME"] = AppState.CurrentCompanyDisplayName ?? string.Empty;
        return values;
    }

    private async System.Threading.Tasks.Task PrintCopiesAsync()
    {
        CommitGridEdits();
        await LoadCompanyValuesAsync();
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
                            ["GS1_LINK"] = Gs1Link.TryBuild(code) ?? string.Empty,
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
