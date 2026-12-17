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
using ShouTech.App.Services;
using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// "Print Barcode" (Inventory > Barcode) — Phase 7B role 3.
/// Creates a barcode label for ONE material (picked from the materials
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
    private readonly Button _btnPick = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnAddSchedule = new();
    // Print schedule (owner 2026-12-16/17): queue many materials,
    // then print the whole schedule at once. Column order is the
    // owner's: material name (search by name or barcode), unit
    // (choose the unit whose barcode prints), count required,
    // color, size, and last the material barcode. Every cell is
    // auto-filled from the material card and stays editable; a
    // single click (or Enter) on unit/color/size/barcode opens
    // that material's own values for the column.
    public sealed class PrintRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public long? MaterialId { get; set; }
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
        public string Price { get; set; } = string.Empty;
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

    // The material the barcode/price belong to (set by the picker; a typed
    // code is re-resolved at save time so the save never targets a stale pick).
    private long? _materialId;
    private string _pickedCode = string.Empty;

    private readonly Border _previewCard = new();
    private readonly TextBlock _prevName = new();
    private readonly TextBlock _prevPrice = new();
    private readonly StackPanel _prevBarcodeBars = new();
    private readonly TextBlock _prevCode = new();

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
        StyleButton(_btnPick, "Invoice.FindMaterial");
        StyleButton(_btnGen, "Common.New");
        StyleButton(_btnSave, "BarcodeTool.SaveToMaterial");
        StyleButton(_btnPrint, "BarcodeTool.Print");
        StyleButton(_btnAddSchedule, "BarcodeTool.AddToSchedule");
        StyleButton(_btnClose, "Common.Close");
        _btnClose.Click += (_, _) => Close();
        // Enter in the material code/name opens the material search
        // window (owner search rule 2026-12-16).
        AttachEnterAction(_txtItemCode, PickMaterial);
        AttachEnterAction(_txtItemName, PickMaterial);
        ContextualSearchRegistry.Register(_txtItemCode,
            () => { PickMaterial(); return true; });
        ContextualSearchRegistry.Register(_txtItemName,
            () => { PickMaterial(); return true; });

        _btnPick.Click += (_, _) => PickMaterial();
        _txtItemCode.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.F9)
            {
                e.Handled = true;
                PickMaterial();
            }
        };
        _btnSave.Click += (_, _) => SaveToMaterial();
        _btnPrint.Click += (_, _) => PrintCopies();
        _btnGen.Click += (_, _) =>
        {
            // A random but VALID EAN-13 — the checksum digit is computed,
            // so the generated value is genuinely scannable.
            _txtBarcode.Text = Code128.BuildEan13(
                "628",
                new Random().Next(100000, 999999));
            UpdatePreview();
        };

        toolbar.Children.Add(_btnPick);
        toolbar.Children.Add(_btnGen);
        toolbar.Children.Add(_btnSave);
        toolbar.Children.Add(_btnPrint);
        toolbar.Children.Add(_btnAddSchedule);
        _btnAddSchedule.Click += (_, _) => AddToSchedule();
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

        // Print schedule table: owner column order — material
        // name, unit, count, color, size, barcode last. Docked
        // above the bottom command bar, full width.
        _scheduleGrid.AutoGenerateColumns = false;
        _scheduleGrid.CanUserAddRows = false;
        _scheduleGrid.CanUserDeleteRows = true;
        _scheduleGrid.IsReadOnly = false;
        _scheduleGrid.Height = 176;
        _scheduleGrid.Margin = new Thickness(0, 8, 0, 0);
        _scheduleGrid.ItemsSource = _schedule;
        _scheduleGrid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _scheduleGrid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _scheduleGrid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _scheduleGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("MatCard.Name"),
            Binding = new System.Windows.Data.Binding(nameof(PrintRow.Name))
            { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 170
        });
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
        _scheduleGrid.Columns.Add(ComboColumn("Inventory.Barcode",
            nameof(PrintRow.Barcode), nameof(PrintRow.Barcodes), 160));
        // Single click on unit/color/size/barcode opens that
        // material's values; Enter searches the name cell by name
        // or barcode and opens the same lists on the other cells.
        _scheduleGrid.PreviewMouseLeftButtonDown += ScheduleGrid_PreviewMouseLeftButtonDown;
        _scheduleGrid.PreviewKeyDown += ScheduleGrid_PreviewKeyDown;
        _scheduleGrid.CellEditEnding += ScheduleGrid_CellEditEnding;
        _scheduleGrid.CurrentCellChanged += (_, _) =>
        {
            if (_scheduleGrid.CurrentItem is PrintRow row && row.MaterialId != null)
                SyncFormFromRow(row);
        };
        _schedule.Add(new PrintRow());
        DockPanel.SetDock(_scheduleGrid, Dock.Bottom);
        root.Children.Add(_scheduleGrid);

        // 2. Main split layout
        var splitGrid = new Grid();
        // Step 12 screen-fit: star-proportioned split (was a fixed
        // 380-DIP form column that left the 240-DIP preview card no room
        // at the 660-wide minimum); the form scrolls (below).
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star), MinWidth = 250 });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left panel = a one-pair form grid: side labels, fields stretch to
        // the panel width, edges aligned down the whole panel (Phenix rule).
        var formPanel = CreateFormGrid(1);
        formPanel.Margin = new Thickness(2);
        AddFormField(formPanel, 0, 0, "Invoice.Col.Code", _txtItemCode);
        AddFormField(formPanel, 1, 0, "BarcodeTool.Type", _cbType);
        AddFormField(formPanel, 2, 0, "Invoice.Col.Description", _txtItemName);
        AddFormField(formPanel, 3, 0, "BarcodeTool.Value", _txtBarcode);
        AddFormField(formPanel, 4, 0, "Invoice.Col.SalePrice", _txtPrice);
        AddFormElement(formPanel, 5, 0, _chkIncludeName);
        AddFormElement(formPanel, 6, 0, _chkIncludePrice);
        AddFormField(formPanel, 7, 0, "BarcodeTool.Copies", _txtCopies);

        // Enter in the material code/name field searches/opens
        // the material search (owner directive 2026-12-16).
        foreach (var field in new[] { _txtItemCode, _txtItemName })
            field.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Enter) return;
                e.Handled = true;
                PickMaterial();
            };
        _txtItemName.TextChanged += (_, _) => UpdatePreview();
        _txtBarcode.TextChanged += (_, _) => UpdatePreview();
        _txtPrice.TextChanged += (_, _) => UpdatePreview();
        _chkIncludeName.Checked += (_, _) => UpdatePreview();
        _chkIncludeName.Unchecked += (_, _) => UpdatePreview();
        _chkIncludePrice.Checked += (_, _) => UpdatePreview();
        _chkIncludePrice.Unchecked += (_, _) => UpdatePreview();

        var formScroll = new ScrollViewer { Content = formPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(formScroll, 0);
        splitGrid.Children.Add(formScroll);

        // Right Preview Container
        var previewContainer = new Border
        {
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8)
        };
        previewContainer.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        previewContainer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var previewStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var previewLabel = new TextBlock
        {
            Text = T("BarcodeTool.Preview"),
            Tag = "BarcodeTool.Preview",
            Margin = new Thickness(0, 0, 0, 10),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        previewStack.Children.Add(previewLabel);

        _previewCard.Width = 240;
        _previewCard.Height = 150;
        _previewCard.Background = Brushes.White;
        _previewCard.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        _previewCard.BorderThickness = new Thickness(1.5);
        _previewCard.CornerRadius = new CornerRadius(5);
        _previewCard.Padding = new Thickness(10);

        var cardContent = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        _prevName.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13);
        _prevName.FontWeight = FontWeights.Bold;
        _prevName.Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextPrimary", "#202124");
        _prevName.HorizontalAlignment = HorizontalAlignment.Center;
        _prevName.Margin = new Thickness(0, 0, 0, 4);
        cardContent.Children.Add(_prevName);

        _prevPrice.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(14);
        _prevPrice.FontWeight = FontWeights.Bold;
        _prevPrice.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        _prevPrice.HorizontalAlignment = HorizontalAlignment.Center;
        _prevPrice.Margin = new Thickness(0, 0, 0, 6);
        cardContent.Children.Add(_prevPrice);

        _prevBarcodeBars.Orientation = Orientation.Horizontal;
        _prevBarcodeBars.HorizontalAlignment = HorizontalAlignment.Center;
        _prevBarcodeBars.Margin = new Thickness(0, 0, 0, 4);
        cardContent.Children.Add(_prevBarcodeBars);

        _prevCode.FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11);
        _prevCode.FontFamily = ShouTech.App.Services.VisuId.ResolveFontFamily("MonospaceFontFamily", "Consolas");
        _prevCode.Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextPrimary", "#202124");
        _prevCode.HorizontalAlignment = HorizontalAlignment.Center;
        cardContent.Children.Add(_prevCode);

        _previewCard.Child = cardContent;
        previewStack.Children.Add(_previewCard);

        previewContainer.Child = previewStack;
        Grid.SetColumn(previewContainer, 2);
        splitGrid.Children.Add(previewContainer);

        root.Children.Add(splitGrid);
        Content = root;
    }

    // ------------------------------------------------------------------
    // Material picker
    // ------------------------------------------------------------------

    private void PickMaterial()
    {
        try
        {
            var material = SerWin.PickMaterial(this, _txtItemCode.Text);
            if (material == null)
                return;

            _materialId = material.Id;
            _pickedCode = material.Code;
            _txtItemCode.Text = material.Code;

            var name = material.Name;
            _txtItemName.Text = name;

            // Load the material's persisted barcode and retail price so the
            // window edits the real card values, not blanks.
            if (!string.IsNullOrWhiteSpace(material.Unit1Barcode))
                _txtBarcode.Text = material.Unit1Barcode;
            _txtPrice.Text = material.PriceRetail.ToString("0.00", CultureInfo.InvariantCulture);

            UpdatePreview();
        }
        catch (Exception ex)
        {
            // The picker is optional; failures must not break the window,
            // but they are logged instead of silently swallowed.
            AppHost.Logging?.LogError("BarcodeCreate", "Material picker failed", ex);
        }
    }

    /// <summary>
    /// Persists the barcode and retail price onto the material card
    /// (materials.unit1_barcode / price_retail) through MatRepo — the same
    /// full-record save BcdGenWin uses, so no other material field is lost.
    /// Before this, the window printed labels but never saved anything.
    /// </summary>
    private void SaveToMaterial()
    {
        if (!AppHost.Permissions.Has(PermCat.Inventory.ItemUpdate))
        {
            ShowWarn("Cards.PermissionDenied");
            return;
        }

        var code = _txtItemCode.Text.Trim();
        long? id = _materialId.HasValue && string.Equals(code, _pickedCode, StringComparison.OrdinalIgnoreCase)
            ? _materialId
            : CardStore.ResolveMaterial(code)?.Id;
        if (id is null)
        {
            ShowWarn("BarcodeTool.MaterialNotFound");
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
            _materialId = id.Value;
            _pickedCode = code;
            ShowInfo("BarcodeTool.SavedToMaterial");
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("BarcodeCreate", $"Save barcode to material failed | Code={code}", ex);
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

    private List<MatRepo.MatRec>? _materials;

    private List<MatRepo.MatRec> Materials()
    {
        if (_materials != null) return _materials;
        try { _materials = MatRepo.LoadAll(); }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("BarWin", "Load materials for barcode table failed", ex);
            _materials = new List<MatRepo.MatRec>();
        }
        return _materials;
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
        // Per-row option lists: the material's own units / colors /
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
    private static List<(string Unit, string Barcode, string Usage)> UnitBarcodes(MatRepo.MatRec m)
    {
        var rows = new List<(string Unit, string Barcode, string Usage)>();
        if (!string.IsNullOrWhiteSpace(m.UnitsJson))
        {
            try
            {
                var saved = System.Text.Json.JsonSerializer
                    .Deserialize<List<MatUnitRow>>(m.UnitsJson) ?? new();
                rows.AddRange(saved
                    .Where(u => !string.IsNullOrWhiteSpace(u.UnitName))
                    .Select(u => (u.UnitName.Trim(),
                        (u.Barcode ?? string.Empty).Trim(), u.Usage)));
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
                u.Item3 ?? string.Empty)));
        return rows;
    }

    // Search finds a material by any unit barcode; the row then
    // defaults to the Sale-priority unit, changeable to any unit.
    private static bool AnyBarcode(MatRepo.MatRec m, string query) =>
        new[] { m.Unit1Barcode, m.Unit2Barcode, m.Unit3Barcode, m.Unit4Barcode, m.Unit5Barcode, m.Gtin }
            .Any(b => string.Equals(b?.Trim(), query, StringComparison.OrdinalIgnoreCase));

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

    // Same-name materials are the color/size variants of one
    // material; their colors and sizes are what the color and
    // size cells offer (plus the full color palette).
    private List<MatRepo.MatRec> Variants(MatRepo.MatRec m) =>
        Materials().Where(x => string.Equals(
            x.Name?.Trim(), m.Name?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

    private void FillRow(PrintRow row, MatRepo.MatRec m)
    {
        var units = UnitBarcodes(m);
        var variants = Variants(m);
        row.MaterialId = m.Id;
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
        row.Price = m.PriceRetail.ToString("0.00", CultureInfo.InvariantCulture);
        if (row.Copies < 1) row.Copies = 1;
        EnsureTrailingEmptyRow();
        SyncFormFromRow(row);
    }

    private void EnsureTrailingEmptyRow()
    {
        if (_schedule.Count == 0 || _schedule[^1].MaterialId != null
            || !string.IsNullOrWhiteSpace(_schedule[^1].Name))
            _schedule.Add(new PrintRow());
    }

    private void SyncFormFromRow(PrintRow row)
    {
        _materialId = row.MaterialId;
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
    // material search window with the typed text (owner rule).
    private void SearchRowMaterial(PrintRow row, string query)
    {
        query = (query ?? string.Empty).Trim();
        MatRepo.MatRec? match = null;
        if (query.Length > 0)
        {
            var all = Materials();
            match = all.FirstOrDefault(m =>
                    string.Equals(m.Code, query, StringComparison.OrdinalIgnoreCase)
                    || AnyBarcode(m, query));
            if (match == null)
            {
                var byName = all.Where(m =>
                    (m.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (m.ShortName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (m.SearchName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                    .ToList();
                if (byName.Count == 1) match = byName[0];
            }
        }
        match ??= SerWin.PickMaterial(this, query);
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
    // material's data for the column (owner spec).
    private void ScheduleGrid_PreviewMouseLeftButtonDown(
        object sender, MouseButtonEventArgs e)
    {
        var cell = CellFrom(e.OriginalSource);
        if (cell == null || cell.IsEditing) return;
        var columnIndex = _scheduleGrid.Columns.IndexOf(cell.Column);
        if (columnIndex is not (1 or 3 or 4 or 5)) return;
        if (cell.DataContext is not PrintRow row) return;
        e.Handled = true;
        if (row.MaterialId == null)
        {
            // No material yet: pick it first, then show the column.
            SearchRowMaterial(row, row.Name);
            if (row.MaterialId != null && columnIndex != 1)
                OpenCellDropdown(row, columnIndex);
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
            SearchRowMaterial(row, query);
        }
        else if (columnIndex is 1 or 3 or 4 or 5
                 && Keyboard.FocusedElement is not ComboBox { IsDropDownOpen: true })
        {
            e.Handled = true;
            if (row.MaterialId == null) SearchRowMaterial(row, row.Name);
            else OpenCellDropdown(row, columnIndex);
        }
    }

    // Applying an edited cell: unit drives the barcode, barcode
    // drives the unit, color/size switch to that variant material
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
                    if (text.Length > 0 && row.MaterialId == null)
                    {
                        var before = row.MaterialId;
                        var match = Materials().FirstOrDefault(m =>
                            string.Equals(m.Code, text, StringComparison.OrdinalIgnoreCase)
                            || AnyBarcode(m, text));
                        if (match != null && before == null) FillRow(row, match);
                    }
                    break;
                case 1:
                    row.Unit = text;
                    if (row.MaterialId != null
                        && Materials().FirstOrDefault(m => m.Id == row.MaterialId)
                            is { } byUnit)
                    {
                        var barcode = UnitBarcodes(byUnit)
                            .FirstOrDefault(u => u.Unit == text).Barcode;
                        if (!string.IsNullOrWhiteSpace(barcode))
                            row.Barcode = barcode;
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
                case 5:
                    row.Barcode = text;
                    if (row.MaterialId != null
                        && Materials().FirstOrDefault(m => m.Id == row.MaterialId)
                            is { } byBarcode)
                    {
                        var unit = UnitBarcodes(byBarcode)
                            .FirstOrDefault(u => u.Barcode == text).Unit;
                        if (!string.IsNullOrWhiteSpace(unit)) row.Unit = unit;
                    }
                    break;
            }
            if (row.MaterialId != null) SyncFormFromRow(row);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void SwitchVariant(PrintRow row)
    {
        if (row.MaterialId == null) return;
        var current = Materials().FirstOrDefault(m => m.Id == row.MaterialId);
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
        var row = _schedule.FirstOrDefault(r => r.MaterialId == null
            && string.IsNullOrWhiteSpace(r.Name)) ?? new PrintRow();
        var material = _materialId != null
            ? Materials().FirstOrDefault(m => m.Id == _materialId)
            : Materials().FirstOrDefault(m => string.Equals(
                m.Code, _txtItemCode.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        if (material != null)
        {
            FillRow(row, material);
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

    private void PrintCopies()
    {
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
                    Math.Clamp(r.Copies, 1, 500), (LabelStyle?)null)).ToList());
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

        var printed = BarcodeLabelPrinter.PrintCopies(
            this,
            T("BarcodeTool.Print"),
            name,
            code,
            priceText,
            copies,
            columns: 3);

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
            "MatCard.Color", "MatCard.SizeSpec", "Inventory.Barcode"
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
