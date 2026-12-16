using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShouTech.App.Common;
using ShouTech.App.Services;
using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// "Create barcode" (Inventory > Barcode) — Phase 7B role 3.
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
    // Essential print schedule (owner 2026-12-16): queue many
    // materials/copies, then print the whole schedule at once.
    public sealed class PrintRow
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Barcode { get; set; } = string.Empty;
        public string Price { get; set; } = string.Empty;
        public int Copies { get; set; } = 1;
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
        Width = 760;
        Height = 500;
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

        // Print schedule table (essential): docked above the
        // bottom command bar, full width from the window edge.
        _scheduleGrid.AutoGenerateColumns = false;
        _scheduleGrid.CanUserAddRows = false;
        _scheduleGrid.CanUserDeleteRows = true;
        _scheduleGrid.IsReadOnly = false;
        _scheduleGrid.Height = 130;
        _scheduleGrid.Margin = new Thickness(0, 8, 0, 0);
        _scheduleGrid.ItemsSource = _schedule;
        _scheduleGrid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _scheduleGrid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _scheduleGrid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _scheduleGrid.Columns.Add(new DataGridTextColumn { Header = T("Invoice.Col.Code"), Binding = new System.Windows.Data.Binding(nameof(PrintRow.Code)), Width = 110 });
        _scheduleGrid.Columns.Add(new DataGridTextColumn { Header = T("MatCard.Name"), Binding = new System.Windows.Data.Binding(nameof(PrintRow.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _scheduleGrid.Columns.Add(new DataGridTextColumn { Header = T("BarcodeTool.Value"), Binding = new System.Windows.Data.Binding(nameof(PrintRow.Barcode)), Width = 150 });
        _scheduleGrid.Columns.Add(new DataGridTextColumn { Header = T("Invoice.Col.SalePrice"), Binding = new System.Windows.Data.Binding(nameof(PrintRow.Price)), Width = 90 });
        _scheduleGrid.Columns.Add(new DataGridTextColumn { Header = T("BarcodeTool.Copies"), Binding = new System.Windows.Data.Binding(nameof(PrintRow.Copies)), Width = 80 });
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

    private void AddToSchedule()
    {
        var barcode = (_txtBarcode.Text ?? string.Empty).Trim();
        if (barcode.Length == 0)
        {
            MessageBox.Show(this, T("Messages.InvalidInput"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _ = int.TryParse(_txtCopies.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies);
        _schedule.Add(new PrintRow
        {
            Code = _txtItemCode.Text.Trim(),
            Name = _txtItemName.Text.Trim(),
            Barcode = barcode,
            Price = _chkIncludePrice.IsChecked == true ? _txtPrice.Text.Trim() : string.Empty,
            Copies = Math.Clamp(copies, 1, 500)
        });
        _scheduleGrid.SelectedItem = _schedule[^1];
        _scheduleGrid.ScrollIntoView(_schedule[^1]);
    }

    private void PrintCopies()
    {
        if (_schedule.Count > 0)
        {
            var printedSchedule = BarcodeLabelPrinter.PrintSchedule(
                this, T("BarcodeTool.Print"),
                _schedule.Select(r => (r.Name, r.Barcode,
                    string.IsNullOrWhiteSpace(r.Price) ? null : r.Price,
                    r.Copies, (LabelStyle?)null)).ToList());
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
        Title = L("Inventory.CreateBarcode", "Create barcode");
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
