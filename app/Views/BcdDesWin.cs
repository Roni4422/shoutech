using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// Phase 7B - "Design barcode" (Inventory > Barcode).
/// A mini label-design page: a style toolbar at the top controls label size,
/// fonts, colors, and visible elements, with a live preview of the barcode
/// label rendered with the real Code-128 encoder. The design persists to a
/// local config file and the designed label can be printed directly.
/// </summary>
public sealed class BcdDesWin : BaseWin
{
    protected override string? ScheduleTintName => "Dapple";

    // Essential bottom actions stay visible; the rest move to More.
    protected override string[]? EssentialActionKeys => new[]
    {
        "Common.New", "BarcodeDesign.SaveDesign", "Common.Print",
        "BarcodeDesign.ImportDesign", "BarcodeDesign.ExportDesign"
    };

    // Roll-label size is entered in millimetres, never pixels.
    private readonly ComboBox _cbRollSize = new() { Width = VisuId.FieldWidthMedium };
    private readonly TextBox _txtWidth = new() { Width = VisuId.FieldWidthTiny, Text = "38" };
    private readonly TextBox _txtHeight = new() { Width = VisuId.FieldWidthTiny, Text = "50" };
    private bool _syncingRollSize;
    private bool _suppressDesignSelection;
    private readonly TextBox _txtModuleWidth = new() { Width = VisuId.FieldWidthTiny, Text = "2" };
    private readonly TextBox _txtBarHeight = new() { Width = VisuId.FieldWidthTiny, Text = "44" };
    private readonly TextBox _txtRollColumns = new() { Width = VisuId.FieldWidthTiny, Text = "3" };
    private readonly TextBox _txtGapMm = new() { Width = VisuId.FieldWidthTiny, Text = "0" };
    private readonly CheckBox _chkCutAfterLabel = new();
    private readonly ComboBox _cbFont = new() { Width = VisuId.FieldWidthShort };
    private readonly ComboBox _cbFontSize = new() { Width = VisuId.FieldWidthTiny };
    private readonly CheckBox _chkBold = new() { Content = "B", FontWeight = FontWeights.Bold, IsChecked = true };
    private readonly ComboBox _cbTextColor = new() { Width = VisuId.FieldWidthShort };
    private readonly ComboBox _cbBarColor = new() { Width = VisuId.FieldWidthShort };
    private readonly ComboBox _cbBackground = new() { Width = VisuId.FieldWidthShort };
    private readonly CheckBox _chkShowName = new() { Content = "Name", IsChecked = true };
    private readonly CheckBox _chkShowPrice = new() { Content = "Price", IsChecked = true };
    private readonly CheckBox _chkShowCode = new() { Content = "Code", IsChecked = true };
    // All item/company label data (owner 2026-12-16).
    private readonly Dictionary<string, CheckBox> _extraElements = new()
    {
        ["CompanyName"] = new() { Content = "Company name" },
        ["Phone"] = new() { Content = "Phone" },
        ["Address"] = new() { Content = "Address" },
        ["ItemCode"] = new() { Content = "Item code" },
        ["Unit"] = new() { Content = "Unit" },
        ["WholesalePrice"] = new() { Content = "Wholesale price" },
        ["Category"] = new() { Content = "Category" },
        ["Brand"] = new() { Content = "Brand" },
        ["ExpiryDate"] = new() { Content = "Expiry date" },
        ["ProductionDate"] = new() { Content = "Production date" },
        ["PrintDate"] = new() { Content = "Print date" },
    };
    private string _companyName = string.Empty;
    private string _companyPhone = string.Empty;
    private string _companyAddress = string.Empty;
    private readonly TextBlock _prevExtra = new();
    private readonly Button _btnNew = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnReset = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnDeleteDesign = new();
    private readonly Button _btnDefaultDesign = new();
    private readonly Button _btnExportDesign = new();
    private readonly Button _btnImportDesign = new();

    // B4: symbology choice + named designs in the DB (label_designs).
    private readonly ComboBox _cbSymbology = new() { Width = VisuId.FieldWidthShort };
    private readonly ComboBox _cbDesigns = new() { Width = VisuId.FieldWidthMedium };
    private readonly TextBox _txtDesignName = new() { Width = VisuId.FieldWidthMedium };
    private IReadOnlyList<LabelDesignListItem> _items = Array.Empty<LabelDesignListItem>();
    private int? _loadedDesignId;
    private Guid _companyId;

    private readonly TextBox _txtName = new() { Width = VisuId.FieldWidthMedium, Text = "Sample Product" };
    private readonly TextBox _txtPrice = new() { Width = VisuId.FieldWidthTiny, Text = "25.00" };
    private readonly TextBox _txtCode = new() { Width = VisuId.FieldWidthMedium, Text = "6281001234567" };

    private readonly Border _label = new();
    private readonly TextBlock _prevName = new();
    private readonly TextBlock _prevPrice = new();
    private readonly StackPanel _prevBars = new();
    private readonly TextBlock _prevCode = new();

    private static string DesignFolder => AppPaths.Settings;

    private static string DesignFile =>
        System.IO.Path.Combine(DesignFolder, "barcode-design.cfg");

    // Legacy roaming location, read as a fallback if the layout
    // migration could not move the design yet.
    private static string LegacyDesignFile =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ShouTech", "barcode-design.cfg");

    public BcdDesWin()
    {
        Width = 880;
        Height = 620;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        LoadDesign();
        UpdatePreview();
        Loaded += OnLoaded;
    }

    private static int UserId => int.TryParse(AppState.CurrentUser?.Id, out var id) ? id : 0;

    private string CurrentSymbology =>
        _cbSymbology.SelectedIndex == 1 ? LabelDesign.SymbologyCode39 : LabelDesign.SymbologyCode128;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var companies = await CoLocalStore.LoadAsync();
            var rec = companies.FirstOrDefault(c =>
                string.Equals(c.Code, CurrentCompanyCode, StringComparison.OrdinalIgnoreCase));
            if (rec != null)
            {
                _companyId = rec.CompanyId;
                _companyName = string.IsNullOrWhiteSpace(rec.Name) ? rec.NameEn : rec.Name;
                _companyPhone = string.IsNullOrWhiteSpace(rec.Phone) ? rec.Mobile : rec.Phone;
                _companyAddress = string.Join(" ", new[] { rec.AddressLine1, rec.AddressLine2, rec.City, rec.Country }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
                UpdatePreview();
            }
            await RefreshDesignsAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "BcdDesWin.OnLoaded");
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("Inventory.DesignBarcode", "Design and print barcode");
        _btnNew.Content = T("Common.New");
        _btnSave.Content = L("BarcodeDesign.SaveDesign", "Save design");
        PopulateRollSizes();
        _btnReset.Content = T("Common.Refresh");
        _btnPrint.Content = T("Common.Print");
        _btnDeleteDesign.Content = T("Common.Delete");
        _btnDefaultDesign.Content = T("BarcodeDesign.SetDefault");
        _btnExportDesign.Content = T("BarcodeDesign.ExportDesign");
        _btnImportDesign.Content = T("BarcodeDesign.ImportDesign");
        _chkBold.Content = T("BarcodeDesign.Bold");
        _chkShowName.Content = T("BarcodeDesign.ShowName");
        _chkShowPrice.Content = T("BarcodeDesign.ShowPrice");
        _chkShowCode.Content = T("BarcodeDesign.ShowCode");
        foreach (var (key, box) in _extraElements)
            box.Content = T("BarcodeDesign.Show" + key);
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
        catch (Exception exL91)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL91, "BcdDesWin.L");
            return fallback;
        }
    }

    // ------------------------------------------------------------------
    // UI
    // ------------------------------------------------------------------

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        foreach (var combo in new[] { _cbFont, _cbFontSize, _cbTextColor, _cbBarColor, _cbBackground })
            combo.SetResourceReference(StyleProperty, "VisuComboBoxStyle");

        // Action bar - docked at the BOTTOM (layout rule). It was previously added
        // un-docked, which DockPanel treats as Dock.Left.
        var actionPanel = BuildToolbar();
        actionPanel.Margin = new Thickness(0);
        FlowAlign.End(actionPanel);
        // Explorer-style bottom command bar: flat, transparent, subtle 1px top divider.
        var actionBar = new Border
        {
            Child = actionPanel,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);
        root.Children.Add(actionBar);

        // Main split: settings (left) + preview (right).
        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var settingsCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            BorderThickness = new Thickness(1)
        };
        settingsCard.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        settingsCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        settingsCard.Child = BuildSettings();
        Grid.SetColumn(settingsCard, 0);
        split.Children.Add(settingsCard);

        var previewCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1)
        };
        previewCard.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        previewCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var previewHost = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        previewHost.Content = BuildPreview();
        previewCard.Child = previewHost;
        Grid.SetColumn(previewCard, 2);
        split.Children.Add(previewCard);

        root.Children.Add(split);
        Content = root;
    }

    private WrapPanel BuildToolbar()
    {
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };

        StyleButton(_btnNew, T("Common.New"), "Common.New");
        _btnNew.Click += (_, _) => NewDesign();
        toolbar.Children.Add(_btnNew);

        StyleButton(_btnSave, L("BarcodeDesign.SaveDesign", "Save design"), "BarcodeDesign.SaveDesign");
        _btnSave.Click += async (_, _) => await SaveAllAsync();
        toolbar.Children.Add(_btnSave);

        StyleButton(_btnReset, T("Common.Refresh"), "Common.Refresh");
        _btnReset.Click += (_, _) => { ResetDesign(); UpdatePreview(); };
        toolbar.Children.Add(_btnReset);

        StyleButton(_btnPrint, T("Common.Print"), "Common.Print");
        _btnPrint.Click += (_, _) => PrintDesignedLabel();
        toolbar.Children.Add(_btnPrint);

        StyleButton(_btnDeleteDesign, T("Common.Delete"), "Common.Delete");
        _btnDeleteDesign.Click += async (_, _) => await DeleteDesignAsync();
        toolbar.Children.Add(_btnDeleteDesign);

        StyleButton(_btnDefaultDesign, T("BarcodeDesign.SetDefault"), "BarcodeDesign.SetDefault");
        _btnDefaultDesign.Click += async (_, _) => await SetDefaultDesignAsync();
        toolbar.Children.Add(_btnDefaultDesign);

        StyleButton(_btnExportDesign, T("BarcodeDesign.ExportDesign"), "BarcodeDesign.ExportDesign");
        _btnExportDesign.Click += (_, _) => ExportDesignFile();
        toolbar.Children.Add(_btnExportDesign);

        StyleButton(_btnImportDesign, T("BarcodeDesign.ImportDesign"), "BarcodeDesign.ImportDesign");
        _btnImportDesign.Click += async (_, _) => await ImportDesignFileAsync();
        toolbar.Children.Add(_btnImportDesign);

        return toolbar;
    }

    private StackPanel BuildSettings()
    {
        var panel = new StackPanel();

        // FIRST field in the window: the roll paper size, in
        // millimetres. Presets cover the common adhesive rolls;
        // the two fields beside it accept any custom size in mm.
        var rollSizeRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        rollSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.RollSize", "Roll size (mm):")));
        _cbRollSize.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        PopulateRollSizes();
        _cbRollSize.SelectionChanged += (_, _) =>
        {
            if (_syncingRollSize || _cbRollSize.SelectedItem is not RollSizeEntry entry
                || entry.WidthMm is null || entry.HeightMm is null)
                return;
            SetRollSize(entry.WidthMm.Value, entry.HeightMm.Value, updatePreset: false);
        };
        rollSizeRow.Children.Add(_cbRollSize);
        panel.Children.Add(rollSizeRow);

        var customSizeRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        customSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.CustomSize", "Custom (mm):")));
        _txtWidth.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        customSizeRow.Children.Add(_txtWidth);
        customSizeRow.Children.Add(MakeLabel("x"));
        _txtHeight.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        customSizeRow.Children.Add(_txtHeight);
        panel.Children.Add(customSizeRow);

        // B4: named designs (DB store) — pick one, name the working
        // design, then Save / Load / Delete / Set-default below.
        var designRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        designRow.Children.Add(MakeLabel(L("BarcodeDesign.Design", "Design:")));
        _cbDesigns.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        // Choosing a saved design loads it immediately. There is no
        // separate restore button duplicating Import: Import is the
        // one action that brings a design file in.
        _cbDesigns.SelectionChanged += async (_, _) =>
        {
            if (!_suppressDesignSelection && _cbDesigns.SelectedItem is DesignEntry)
                await LoadSelectedAsync();
        };
        designRow.Children.Add(_cbDesigns);
        panel.Children.Add(designRow);

        var designNameRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        designNameRow.Children.Add(MakeLabel(L("BarcodeDesign.DesignName", "Name:")));
        _txtDesignName.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        designNameRow.Children.Add(_txtDesignName);
        panel.Children.Add(designNameRow);

        // B4: symbology choice (Code 128 existing encoder, Code 39 new).
        var symbologyRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        symbologyRow.Children.Add(MakeLabel(L("BarcodeDesign.Symbology", "Symbology:")));
        _cbSymbology.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        _cbSymbology.Items.Add("Code 128");
        _cbSymbology.Items.Add("Code 39");
        _cbSymbology.SelectedIndex = 0;
        _cbSymbology.SelectionChanged += (_, _) => UpdatePreview();
        symbologyRow.Children.Add(_cbSymbology);
        panel.Children.Add(symbologyRow);

        _cbFont.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        _cbFontSize.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        _cbTextColor.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        _cbBarColor.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        _cbBackground.SetResourceReference(StyleProperty, "VisuComboBoxStyle");

        // Adhesive-roll layout: columns across the roll, gap, cut.
        var rollRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        rollRow.Children.Add(MakeLabel(T("PrnDes.LabelColumns") + ":"));
        _txtRollColumns.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        rollRow.Children.Add(_txtRollColumns);
        rollRow.Children.Add(MakeLabel(T("PrnDes.LabelGapMm") + ":"));
        _txtGapMm.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        rollRow.Children.Add(_txtGapMm);
        _chkCutAfterLabel.Content = T("PrnDes.CutAfterLabel");
        _chkCutAfterLabel.Margin = new Thickness(8, 0, 0, 0);
        rollRow.Children.Add(_chkCutAfterLabel);
        panel.Children.Add(rollRow);

        // Barcode size (module width + bar height).
        var barcodeSizeRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        barcodeSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.BarSize", "Barcode size:")));
        _txtModuleWidth.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtModuleWidth.TextChanged += (_, _) => UpdatePreview();
        barcodeSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.BarWidth", "width")));
        barcodeSizeRow.Children.Add(_txtModuleWidth);
        _txtBarHeight.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtBarHeight.TextChanged += (_, _) => UpdatePreview();
        barcodeSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.BarHeight", "height")));
        barcodeSizeRow.Children.Add(_txtBarHeight);
        panel.Children.Add(barcodeSizeRow);

        // Font family + size + bold.
        var fontRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        fontRow.Children.Add(MakeLabel(L("BarcodeDesign.Font", "Font:")));
        foreach (var family in new[]
                 { "Cairo", "Somar Sans", "Segoe UI", "Tahoma", "Arial", "Consolas", "Times New Roman" })
            _cbFont.Items.Add(family);
        _cbFont.SelectedIndex = 0;
        fontRow.Children.Add(_cbFont);

        foreach (var size in new[] { "10", "12", "13", "14", "16", "18", "22" })
            _cbFontSize.Items.Add(size);
        _cbFontSize.SelectedItem = "13";
        fontRow.Children.Add(MakeLabel(L("BarcodeDesign.FontSize", "Size:")));
        fontRow.Children.Add(_cbFontSize);
        _chkBold.Margin = new Thickness(8, 0, 0, 0);
        fontRow.Children.Add(_chkBold);
        panel.Children.Add(fontRow);

        // Colors.
        var colorRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        colorRow.Children.Add(MakeLabel(L("BarcodeDesign.TextColor", "Text:")));
        foreach (var name in new[] { "Black", "Dark Blue", "Dark Red", "Forest Green", "Dim Gray" })
            _cbTextColor.Items.Add(name);
        _cbTextColor.SelectedIndex = 0;
        colorRow.Children.Add(_cbTextColor);
        colorRow.Children.Add(MakeLabel(L("BarcodeDesign.BarColor", "Bars:")));
        foreach (var name in new[] { "Black", "Dark Blue", "Dark Red", "Brown" })
            _cbBarColor.Items.Add(name);
        _cbBarColor.SelectedIndex = 0;
        colorRow.Children.Add(_cbBarColor);
        panel.Children.Add(colorRow);

        var bgRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bgRow.Children.Add(MakeLabel(L("BarcodeDesign.Background", "Background:")));
        foreach (var name in new[] { "White", "Ivory", "Light Yellow", "White Smoke" })
            _cbBackground.Items.Add(name);
        _cbBackground.SelectedIndex = 0;
        bgRow.Children.Add(_cbBackground);
        panel.Children.Add(bgRow);

        // Elements.
        var elementRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        elementRow.Children.Add(MakeLabel(L("BarcodeDesign.Elements", "Elements:")));
        elementRow.Children.Add(_chkShowName);
        _chkShowPrice.Margin = new Thickness(10, 0, 0, 0);
        elementRow.Children.Add(_chkShowPrice);
        _chkShowCode.Margin = new Thickness(10, 0, 0, 0);
        elementRow.Children.Add(_chkShowCode);
        foreach (var extra in _extraElements.Values)
        {
            extra.Margin = new Thickness(10, 0, 0, 0);
            extra.Checked += (_, _) => UpdatePreview();
            extra.Unchecked += (_, _) => UpdatePreview();
            elementRow.Children.Add(extra);
        }
        panel.Children.Add(elementRow);

        // Sample content.
        var sep = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 8, 0, 8)
        };
        sep.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        panel.Children.Add(sep);

        panel.Children.Add(MakeLabel(L("BarcodeDesign.Sample", "Sample content:")));
        var nameRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        _txtName.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtName.TextChanged += (_, _) => UpdatePreview();
        nameRow.Children.Add(MakeLabel(T("MatCard.Name") + ":"));
        nameRow.Children.Add(_txtName);
        panel.Children.Add(nameRow);

        var priceRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        _txtPrice.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtPrice.TextChanged += (_, _) => UpdatePreview();
        priceRow.Children.Add(MakeLabel(T("Invoice.Col.SalePrice") + ":"));
        priceRow.Children.Add(_txtPrice);
        panel.Children.Add(priceRow);

        var codeRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        _txtCode.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtCode.TextChanged += (_, _) => UpdatePreview();
        codeRow.Children.Add(MakeLabel(T("BarcodeTool.Value") + ":"));
        codeRow.Children.Add(_txtCode);
        panel.Children.Add(codeRow);

        // Live updates from all styling controls.
        _txtWidth.TextChanged += (_, _) => { SyncRollPreset(); UpdatePreview(); };
        _txtHeight.TextChanged += (_, _) => { SyncRollPreset(); UpdatePreview(); };
        _cbFont.SelectionChanged += (_, _) => UpdatePreview();
        _cbFontSize.SelectionChanged += (_, _) => UpdatePreview();
        _chkBold.Checked += (_, _) => UpdatePreview();
        _chkBold.Unchecked += (_, _) => UpdatePreview();
        _cbTextColor.SelectionChanged += (_, _) => UpdatePreview();
        _cbBarColor.SelectionChanged += (_, _) => UpdatePreview();
        _cbBackground.SelectionChanged += (_, _) => UpdatePreview();
        _chkShowName.Checked += (_, _) => UpdatePreview();
        _chkShowName.Unchecked += (_, _) => UpdatePreview();
        _chkShowPrice.Checked += (_, _) => UpdatePreview();
        _chkShowPrice.Unchecked += (_, _) => UpdatePreview();
        _chkShowCode.Checked += (_, _) => UpdatePreview();
        _chkShowCode.Unchecked += (_, _) => UpdatePreview();

        return panel;
    }

    private StackPanel BuildPreview()
    {
        var host = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var caption = new TextBlock
        {
            Text = T("BarcodeTool.Preview"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        host.Children.Add(caption);

        _label.BorderThickness = new Thickness(1.5);
        _label.CornerRadius = new CornerRadius(5);
        _label.Padding = new Thickness(10);

        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _prevName.HorizontalAlignment = HorizontalAlignment.Center;
        _prevName.Margin = new Thickness(0, 0, 0, 4);
        content.Children.Add(_prevName);

        _prevPrice.HorizontalAlignment = HorizontalAlignment.Center;
        _prevPrice.Margin = new Thickness(0, 0, 0, 6);
        content.Children.Add(_prevPrice);

        _prevBars.Orientation = Orientation.Horizontal;
        _prevBars.HorizontalAlignment = HorizontalAlignment.Center;
        _prevBars.Margin = new Thickness(0, 0, 0, 4);
        content.Children.Add(_prevBars);

        _prevCode.FontFamily = ShouTech.App.Services.VisuId.ResolveFontFamily("MonospaceFontFamily", "Consolas");
        _prevCode.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(_prevCode);
        _prevExtra.HorizontalAlignment = HorizontalAlignment.Center;
        _prevExtra.TextAlignment = TextAlignment.Center;
        content.Children.Add(_prevExtra);

        _label.Child = content;
        host.Children.Add(_label);
        return host;
    }

    // ------------------------------------------------------------------
    // Live preview (real Code-128 rendering)
    // ------------------------------------------------------------------

    private void UpdatePreview()
    {
        // Label geometry: millimetres on the roll, converted to
        // WPF units only for rendering.
        var widthMm = ParseOr(_txtWidth.Text, 38);
        var heightMm = ParseOr(_txtHeight.Text, 50);
        _label.Width = PageSetup.MmToDip(Math.Clamp(widthMm, 10, 200));
        _label.Height = PageSetup.MmToDip(Math.Clamp(heightMm, 10, 300));
        _label.Background = BarcodeLabelPrinter.ResolveBrush(_cbBackground.SelectedItem as string, Brushes.White);
        _label.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");

        // Font styling.
        var family = new FontFamily((_cbFont.SelectedItem as string) ?? "Segoe UI");
        _ = double.TryParse(_cbFontSize.SelectedItem as string, out var size);
        if (size <= 0) size = 13;

        var textColor = BarcodeLabelPrinter.ResolveBrush(_cbTextColor.SelectedItem as string, Brushes.Black);
        var barColor = BarcodeLabelPrinter.ResolveBrush(_cbBarColor.SelectedItem as string, Brushes.Black);

        _prevName.Text = _chkShowName.IsChecked == true ? _txtName.Text : string.Empty;
        _prevName.FontFamily = family;
        _prevName.FontSize = size;
        _prevName.FontWeight = _chkBold.IsChecked == true ? FontWeights.Bold : FontWeights.Normal;
        _prevName.Foreground = textColor;

        _prevPrice.Text = _chkShowPrice.IsChecked == true ? _txtPrice.Text : string.Empty;
        _prevPrice.FontFamily = family;
        _prevPrice.FontSize = size + 1;
        _prevPrice.FontWeight = FontWeights.Bold;
        _prevPrice.Foreground = textColor;

        _prevCode.Text = _chkShowCode.IsChecked == true ? _txtCode.Text : string.Empty;
        _prevExtra.Text = string.Join("\n", ExtraSampleLines());
        _prevExtra.FontFamily = family;
        _prevExtra.FontSize = Math.Max(8, size - 2);
        _prevExtra.Foreground = textColor;
        _prevCode.FontSize = Math.Max(9, size - 2);
        _prevCode.Foreground = textColor;

        // Real bars in the chosen symbology with the chosen colors.
        _prevBars.Children.Clear();
        var code = _txtCode.Text;
        if (string.IsNullOrWhiteSpace(code)) code = "12345678";

        _ = double.TryParse(_txtModuleWidth.Text, out var moduleWidth);
        if (moduleWidth <= 0) moduleWidth = 2;
        moduleWidth = Math.Min(moduleWidth, 4);

        _ = double.TryParse(_txtBarHeight.Text, out var barHeight);
        if (barHeight <= 0) barHeight = 44;

        try
        {
            _prevBars.Children.Add(new Viewbox
            {
                Width = Math.Max(20, _label.Width - 20),
                MaxHeight = Math.Max(20, _label.Height - 62),
                Stretch = Stretch.Uniform,
                Child = BarcodeLabelPrinter.BuildBarcode(
                    CurrentSymbology,
                    code,
                    moduleWidth,
                    barHeight,
                    quietZone: 4,
                    barBrush: barColor,
                    backgroundBrush: Brushes.Transparent)
            });
        }
        catch (ArgumentException)
        {
            // The sample value cannot be encoded in the chosen
            // symbology (e.g. Code 39 charset) — the preview simply
            // shows no bars while typing; printing surfaces the error.
        }
    }

    // ------------------------------------------------------------------
    // Printing the designed label
    // ------------------------------------------------------------------


    private bool Extra(string key) => _extraElements.TryGetValue(key, out var box) && box.IsChecked == true;

    private IEnumerable<string> ExtraSampleLines()
    {
        if (Extra("CompanyName") && _companyName.Length > 0) yield return _companyName;
        if (Extra("Phone") && _companyPhone.Length > 0) yield return _companyPhone;
        if (Extra("Address") && _companyAddress.Length > 0) yield return _companyAddress;
        if (Extra("ItemCode")) yield return _txtCode.Text;
        if (Extra("Unit")) yield return "pcs";
        if (Extra("WholesalePrice")) yield return _txtPrice.Text;
        if (Extra("Category")) yield return T("Reports.Col.Category");
        if (Extra("Brand")) yield return T("MatCard.Brand");
        if (Extra("ExpiryDate")) yield return DateTime.Today.AddYears(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (Extra("ProductionDate")) yield return DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (Extra("PrintDate")) yield return DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private void PrintDesignedLabel()
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var page = BuildStyledLabel(includeMargins: true);
            dialog.PrintVisual(page, Title);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BcdDesWin.PrintDesignedLabel");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Builds a printable visual of the label using the current design.</summary>
    private System.Windows.Controls.StackPanel BuildStyledLabel(bool includeMargins)
    {
        var page = new StackPanel
        {
            Background = Brushes.White,
            Margin = includeMargins ? new Thickness(0) : default
        };

        var label = new Border
        {
            Background = BarcodeLabelPrinter.ResolveBrush(_cbBackground.SelectedItem as string, Brushes.White),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        label.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");

        label.Width = PageSetup.MmToDip(Math.Clamp(ParseOr(_txtWidth.Text, 38), 10, 200));
        label.Height = PageSetup.MmToDip(Math.Clamp(ParseOr(_txtHeight.Text, 50), 10, 300));
        label.ClipToBounds = true;

        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var family = new FontFamily((_cbFont.SelectedItem as string) ?? "Segoe UI");
        _ = double.TryParse(_cbFontSize.SelectedItem as string, out var size);
        if (size <= 0) size = 13;
        var textColor = BarcodeLabelPrinter.ResolveBrush(_cbTextColor.SelectedItem as string, Brushes.Black);
        var barColor = BarcodeLabelPrinter.ResolveBrush(_cbBarColor.SelectedItem as string, Brushes.Black);

        if (_chkShowName.IsChecked == true && !string.IsNullOrWhiteSpace(_txtName.Text))
        {
            content.Children.Add(new TextBlock
            {
                Text = _txtName.Text,
                FontFamily = family,
                FontSize = size,
                FontWeight = _chkBold.IsChecked == true ? FontWeights.Bold : FontWeights.Normal,
                Foreground = textColor,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            });
        }

        if (_chkShowPrice.IsChecked == true && !string.IsNullOrWhiteSpace(_txtPrice.Text))
        {
            content.Children.Add(new TextBlock
            {
                Text = _txtPrice.Text,
                FontFamily = family,
                FontSize = size + 1,
                FontWeight = FontWeights.Bold,
                Foreground = textColor,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        _ = double.TryParse(_txtModuleWidth.Text, out var moduleWidth);
        if (moduleWidth <= 0) moduleWidth = 2;
        _ = double.TryParse(_txtBarHeight.Text, out var barHeight);
        if (barHeight <= 0) barHeight = 56;

        content.Children.Add(new Viewbox
        {
            Width = Math.Max(20, label.Width - 20),
            MaxHeight = Math.Max(20, label.Height - 62),
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = BarcodeLabelPrinter.BuildBarcode(
                CurrentSymbology,
                _txtCode.Text,
                Math.Min(moduleWidth, 4),
                barHeight,
                quietZone: 8,
                barBrush: barColor)
        });

        if (_chkShowCode.IsChecked == true && !string.IsNullOrWhiteSpace(_txtCode.Text))
        {
            content.Children.Add(new TextBlock
            {
                Text = _txtCode.Text,
                FontFamily = ShouTech.App.Services.VisuId.ResolveFontFamily("MonospaceFontFamily", "Consolas"),
                FontSize = Math.Max(9, size - 2),
                Foreground = textColor,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }

        foreach (var line in ExtraSampleLines())
            content.Children.Add(new TextBlock
            {
                Text = line, FontFamily = family, FontSize = Math.Max(8, size - 2),
                Foreground = textColor, HorizontalAlignment = HorizontalAlignment.Center
            });
        label.Child = content;
        page.Children.Add(label);

        return page;
    }

    // ------------------------------------------------------------------
    // Design persistence
    // ------------------------------------------------------------------

    /// <summary>Writes the local working design file (the fallback
    /// store). Silent: SaveAllAsync owns the user feedback and the
    /// error reporting for the combined local + DB save.</summary>
    private void SaveDesign()
    {
        Directory.CreateDirectory(DesignFolder);
        File.WriteAllLines(DesignFile, new[]
        {
            "widthMm=" + _txtWidth.Text,
            "heightMm=" + _txtHeight.Text,
            "width=" + PageSetup.MmToDip(ParseOr(_txtWidth.Text, 38)).ToString(CultureInfo.InvariantCulture),
            "height=" + PageSetup.MmToDip(ParseOr(_txtHeight.Text, 50)).ToString(CultureInfo.InvariantCulture),
            "moduleWidth=" + _txtModuleWidth.Text,
            "barHeight=" + _txtBarHeight.Text,
            "symbology=" + CurrentSymbology,
            "font=" + (_cbFont.SelectedItem ?? string.Empty),
            "fontSize=" + (_cbFontSize.SelectedItem ?? string.Empty),
            "bold=" + (_chkBold.IsChecked == true),
            "textColor=" + (_cbTextColor.SelectedItem ?? string.Empty),
            "barColor=" + (_cbBarColor.SelectedItem ?? string.Empty),
            "background=" + (_cbBackground.SelectedItem ?? string.Empty),
            "showName=" + (_chkShowName.IsChecked == true),
            "showPrice=" + (_chkShowPrice.IsChecked == true),
            "showCode=" + (_chkShowCode.IsChecked == true),
            "rollColumns=" + _txtRollColumns.Text,
            "gapMm=" + _txtGapMm.Text,
            "cutAfterLabel=" + (_chkCutAfterLabel.IsChecked == true),
            "sampleName=" + _txtName.Text,
            "samplePrice=" + _txtPrice.Text,
            "sampleCode=" + _txtCode.Text
        });
    }

    private void LoadDesign()
    {
        try
        {
            var designPath = File.Exists(DesignFile) ? DesignFile : LegacyDesignFile;
            if (!File.Exists(designPath))
                return;

            var sawWidthMm = false;
            var sawHeightMm = false;
            foreach (var line in File.ReadAllLines(designPath))
            {
                var parts = line.Split('=', 2);
                if (parts.Length != 2)
                    continue;

                var key = parts[0];
                var value = parts[1];

                switch (key)
                {
                    case "widthMm": sawWidthMm = true; _txtWidth.Text = value; break;
                    case "heightMm": sawHeightMm = true; _txtHeight.Text = value; break;
                    // Legacy files stored screen units; recover the
                    // physical millimetre size from them.
                    case "width" when !sawWidthMm:
                        _txtWidth.Text = FormatMm(PageSetup.DipToMm(ParseOr(value, 144)));
                        break;
                    case "height" when !sawHeightMm:
                        _txtHeight.Text = FormatMm(PageSetup.DipToMm(ParseOr(value, 189)));
                        break;
                    case "moduleWidth": _txtModuleWidth.Text = value; break;
                    case "barHeight": _txtBarHeight.Text = value; break;
                    case "symbology": _cbSymbology.SelectedIndex = value == LabelDesign.SymbologyCode39 ? 1 : 0; break;
                    case "font": SelectItem(_cbFont, value); break;
                    case "fontSize": SelectItem(_cbFontSize, value); break;
                    case "bold": _chkBold.IsChecked = value == "True"; break;
                    case "textColor": SelectItem(_cbTextColor, value); break;
                    case "barColor": SelectItem(_cbBarColor, value); break;
                    case "background": SelectItem(_cbBackground, value); break;
                    case "showName": _chkShowName.IsChecked = value == "True"; break;
                    case "showPrice": _chkShowPrice.IsChecked = value == "True"; break;
                    case "showCode": _chkShowCode.IsChecked = value == "True"; break;
                    case "rollColumns": _txtRollColumns.Text = value; break;
                    case "gapMm": _txtGapMm.Text = value; break;
                    case "cutAfterLabel": _chkCutAfterLabel.IsChecked = value == "True"; break;
                    case "sampleName": _txtName.Text = value; break;
                    case "samplePrice": _txtPrice.Text = value; break;
                    case "sampleCode": _txtCode.Text = value; break;
                }
            }
            SyncRollPreset();
        }
        catch (Exception exL637)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL637, "BcdDesWin.LoadDesign");
            // A corrupt design file must never crash the window.
        }
    }

    private static void SelectItem(ComboBox combo, string value)
    {
        var index = combo.Items.IndexOf(value);
        if (index >= 0)
            combo.SelectedIndex = index;
    }

    // ------------------------------------------------------------------
    // Named designs in the DB (B4, label_designs) + .stld transfer.
    // The local cfg above remains the working fallback: Save writes
    // BOTH the local file and the named DB design; Load prefers the
    // design picked in the list and falls back to the local file.
    // ------------------------------------------------------------------

    private sealed record DesignEntry(LabelDesignListItem Item, string Display)
    {
        public override string ToString() => Display;
    }

    private LabelDesign DesignFromForm()
    {
        var name = _txtDesignName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException(T("BarcodeDesign.NameRequired"));
        var widthMm = ParseOr(_txtWidth.Text, 0);
        var heightMm = ParseOr(_txtHeight.Text, 0);
        if (widthMm < 10 || widthMm > 200 || heightMm < 10 || heightMm > 300)
            throw new InvalidOperationException(T("BarcodeDesign.InvalidRollSize"));
        return new LabelDesign
        {
            Name = name,
            Symbology = CurrentSymbology,
            WidthMm = widthMm,
            HeightMm = heightMm,
            Width = PageSetup.MmToDip(widthMm),
            Height = PageSetup.MmToDip(heightMm),
            ModuleWidth = ParseOr(_txtModuleWidth.Text, 2),
            BarHeight = ParseOr(_txtBarHeight.Text, 44),
            Font = (_cbFont.SelectedItem as string) ?? "Segoe UI",
            FontSize = ParseOr(_cbFontSize.SelectedItem as string, 13),
            Bold = _chkBold.IsChecked == true,
            TextColor = (_cbTextColor.SelectedItem as string) ?? "Black",
            BarColor = (_cbBarColor.SelectedItem as string) ?? "Black",
            Background = (_cbBackground.SelectedItem as string) ?? "White",
            ShowName = _chkShowName.IsChecked == true,
            ShowPrice = _chkShowPrice.IsChecked == true,
            ShowCode = _chkShowCode.IsChecked == true,
            ShowCompanyName = Extra("CompanyName"),
            ShowPhone = Extra("Phone"),
            ShowAddress = Extra("Address"),
            ShowItemCode = Extra("ItemCode"),
            ShowUnit = Extra("Unit"),
            ShowWholesalePrice = Extra("WholesalePrice"),
            ShowCategory = Extra("Category"),
            ShowBrand = Extra("Brand"),
            ShowExpiryDate = Extra("ExpiryDate"),
            ShowProductionDate = Extra("ProductionDate"),
            ShowPrintDate = Extra("PrintDate"),
            RollColumns = int.TryParse(_txtRollColumns.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rollColumns)
                ? Math.Clamp(rollColumns, 1, 12)
                : 1,
            GapMm = double.TryParse(_txtGapMm.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var gapMm)
                ? Math.Clamp(gapMm, 0, 50)
                : 0,
            CutAfterLabel = _chkCutAfterLabel.IsChecked == true
        };
    }

    private static double ParseOr(string? text, double fallback)
        => double.TryParse(LangDirSv.WesternDigits(text), NumberStyles.Number,
               CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : fallback;

    private static string FormatMm(double value)
        => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private sealed record RollSizeEntry(double? WidthMm, double? HeightMm, string Display)
    {
        public override string ToString() => Display;
    }

    private void PopulateRollSizes()
    {
        var selected = _cbRollSize.SelectedItem as RollSizeEntry;
        _syncingRollSize = true;
        try
        {
            _cbRollSize.Items.Clear();
            foreach (var (widthMm, heightMm) in LabelDesign.RollPresets)
                _cbRollSize.Items.Add(new RollSizeEntry(widthMm, heightMm,
                    $"{FormatMm(widthMm)} x {FormatMm(heightMm)} mm"));
            _cbRollSize.Items.Add(new RollSizeEntry(null, null,
                L("BarcodeDesign.Custom", "Custom")));
            _cbRollSize.SelectedItem = _cbRollSize.Items.Cast<RollSizeEntry>()
                .FirstOrDefault(e => e.WidthMm == selected?.WidthMm
                                     && e.HeightMm == selected?.HeightMm)
                ?? _cbRollSize.Items.Cast<RollSizeEntry>()
                    .FirstOrDefault(e => e.WidthMm == 38 && e.HeightMm == 50);
        }
        finally
        {
            _syncingRollSize = false;
        }
        SyncRollPreset();
    }

    private void SetRollSize(double widthMm, double heightMm, bool updatePreset = true)
    {
        _syncingRollSize = true;
        try
        {
            _txtWidth.Text = FormatMm(widthMm);
            _txtHeight.Text = FormatMm(heightMm);
        }
        finally
        {
            _syncingRollSize = false;
        }
        if (updatePreset)
            SyncRollPreset();
        UpdatePreview();
    }

    private void SyncRollPreset()
    {
        if (_syncingRollSize || _cbRollSize.Items.Count == 0)
            return;
        var widthMm = ParseOr(_txtWidth.Text, 0);
        var heightMm = ParseOr(_txtHeight.Text, 0);
        _syncingRollSize = true;
        try
        {
            _cbRollSize.SelectedItem = _cbRollSize.Items.Cast<RollSizeEntry>()
                .FirstOrDefault(e => e.WidthMm is double w && e.HeightMm is double h
                                     && Math.Abs(w - widthMm) < 0.01
                                     && Math.Abs(h - heightMm) < 0.01)
                ?? _cbRollSize.Items.Cast<RollSizeEntry>().Last();
        }
        finally
        {
            _syncingRollSize = false;
        }
    }

    /// <summary>Starts a brand-new design: no saved design stays
    /// loaded, so Save creates a new named design instead of
    /// overwriting the one that was open.</summary>
    private void NewDesign()
    {
        ResetDesign();
        _suppressDesignSelection = true;
        try { _cbDesigns.SelectedItem = null; }
        finally { _suppressDesignSelection = false; }
        UpdatePreview();
        _txtDesignName.Focus();
    }

    private void ApplyDesign(LabelDesign design, int? id)
    {
        _loadedDesignId = id;
        _txtDesignName.Text = design.Name;
        _cbSymbology.SelectedIndex = design.Symbology == LabelDesign.SymbologyCode39 ? 1 : 0;
        design.Normalized();
        SetRollSize(design.WidthMm, design.HeightMm);
        _txtModuleWidth.Text = design.ModuleWidth.ToString(CultureInfo.InvariantCulture);
        _txtBarHeight.Text = design.BarHeight.ToString(CultureInfo.InvariantCulture);
        SelectItem(_cbFont, design.Font);
        SelectItem(_cbFontSize, design.FontSize.ToString(CultureInfo.InvariantCulture));
        _chkBold.IsChecked = design.Bold;
        SelectItem(_cbTextColor, design.TextColor);
        SelectItem(_cbBarColor, design.BarColor);
        SelectItem(_cbBackground, design.Background);
        _chkShowName.IsChecked = design.ShowName;
        _chkShowPrice.IsChecked = design.ShowPrice;
        _chkShowCode.IsChecked = design.ShowCode;
        _extraElements["CompanyName"].IsChecked = design.ShowCompanyName;
        _extraElements["Phone"].IsChecked = design.ShowPhone;
        _extraElements["Address"].IsChecked = design.ShowAddress;
        _extraElements["ItemCode"].IsChecked = design.ShowItemCode;
        _extraElements["Unit"].IsChecked = design.ShowUnit;
        _extraElements["WholesalePrice"].IsChecked = design.ShowWholesalePrice;
        _extraElements["Category"].IsChecked = design.ShowCategory;
        _extraElements["Brand"].IsChecked = design.ShowBrand;
        _extraElements["ExpiryDate"].IsChecked = design.ShowExpiryDate;
        _extraElements["ProductionDate"].IsChecked = design.ShowProductionDate;
        _extraElements["PrintDate"].IsChecked = design.ShowPrintDate;
        _txtRollColumns.Text = design.RollColumns.ToString(CultureInfo.InvariantCulture);
        _txtGapMm.Text = design.GapMm.ToString(CultureInfo.InvariantCulture);
        _chkCutAfterLabel.IsChecked = design.CutAfterLabel;
        UpdatePreview();
    }

    private async Task RefreshDesignsAsync()
    {
        _items = await LabelDesignRepo.ListAsync(_companyId);
        var selectedId = _loadedDesignId
            ?? (_cbDesigns.SelectedItem as DesignEntry)?.Item.DesignID;
        _suppressDesignSelection = true;
        try
        {
            _cbDesigns.ItemsSource = _items
                .Select(i => new DesignEntry(i, i.DesignName + (i.IsDefault ? " " + T("BarcodeDesign.DefaultSuffix") : string.Empty)))
                .ToList();
            if (selectedId is int id)
                _cbDesigns.SelectedItem = (_cbDesigns.ItemsSource as List<DesignEntry>)?
                    .FirstOrDefault(e => e.Item.DesignID == id);
        }
        finally
        {
            _suppressDesignSelection = false;
        }
    }

    private async Task SaveAllAsync()
    {
        try
        {
            var design = DesignFromForm();
            SaveDesign(); // local working file (fallback), as before
            var makeDefault = _items.Count == 0 && _loadedDesignId is null;
            _loadedDesignId = await LabelDesignRepo.SaveAsync(
                _companyId, design, makeDefault, _loadedDesignId, UserId);
            await RefreshDesignsAsync();
            MessageBox.Show(this, T("Messages.SaveSuccess"), Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BcdDesWin.SaveAllAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task LoadSelectedAsync()
    {
        try
        {
            if (_cbDesigns.SelectedItem is DesignEntry entry)
            {
                var payload = await LabelDesignRepo.LoadPayloadAsync(entry.Item.DesignID);
                var design = payload is null ? null : LabelDesign.FromJson(payload);
                if (design is null)
                    throw new InvalidOperationException(T("BarcodeDesign.DesignImportFailed"));
                ApplyDesign(design, entry.Item.DesignID);
                return;
            }
            _loadedDesignId = null;
            LoadDesign();
            UpdatePreview();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task DeleteDesignAsync()
    {
        try
        {
            if (_cbDesigns.SelectedItem is not DesignEntry entry)
                throw new InvalidOperationException(T("BarcodeDesign.SelectDesign"));
            await LabelDesignRepo.DeleteAsync(entry.Item.DesignID, UserId);
            if (_loadedDesignId == entry.Item.DesignID)
                _loadedDesignId = null;
            await RefreshDesignsAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task SetDefaultDesignAsync()
    {
        try
        {
            if (_cbDesigns.SelectedItem is not DesignEntry entry)
                throw new InvalidOperationException(T("BarcodeDesign.SelectDesign"));
            await LabelDesignRepo.SetDefaultAsync(entry.Item.DesignID, _companyId, UserId);
            await RefreshDesignsAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void ExportDesignFile()
    {
        try
        {
            var design = DesignFromForm();
            var target = PrnTgts.BarcodeLabel;
            var dialog = new SaveFileDialog
            {
                Filter = DesignFileSvc.FilterForTarget(target),
                DefaultExt = target.Extension,
                AddExtension = true,
                OverwritePrompt = true,
                FileName = design.Name + target.Extension
            };
            if (dialog.ShowDialog(this) != true)
                return;
            if (!DesignFileSvc.ExportForTarget(dialog.FileName, target,
                    design.Name, design.ToJson()))
                throw new InvalidOperationException(T("BarcodeDesign.DesignExportFailed"));
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task ImportDesignFileAsync()
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Filter = DesignFileSvc.FilterForTarget(PrnTgts.BarcodeLabel)
            };
            if (dialog.ShowDialog(this) != true)
                return;
            var json = DesignFileSvc.ImportForTarget(dialog.FileName, PrnTgts.BarcodeLabel, out var designName);
            var design = json is null ? null : LabelDesign.FromJson(json);
            if (design is null)
                throw new InvalidOperationException(T("BarcodeDesign.DesignImportFailed"));
            if (!string.IsNullOrWhiteSpace(designName))
                design.Name = designName;
            _loadedDesignId = await LabelDesignRepo.SaveAsync(
                _companyId, design, makeDefault: false, existingId: null, UserId);
            ApplyDesign(design, _loadedDesignId);
            await RefreshDesignsAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void ResetDesign()
    {
        SetRollSize(38, 50);
        _txtModuleWidth.Text = "2";
        _txtBarHeight.Text = "44";
        _cbSymbology.SelectedIndex = 0;
        _loadedDesignId = null;
        _txtDesignName.Text = string.Empty;
        _cbFont.SelectedIndex = 0;
        _cbFontSize.SelectedItem = "13";
        _chkBold.IsChecked = true;
        _cbTextColor.SelectedIndex = 0;
        _cbBarColor.SelectedIndex = 0;
        _cbBackground.SelectedIndex = 0;
        _chkShowName.IsChecked = true;
        _chkShowPrice.IsChecked = true;
        _chkShowCode.IsChecked = true;
        _txtRollColumns.Text = "3";
        _txtGapMm.Text = "0";
        _chkCutAfterLabel.IsChecked = false;
        _txtName.Text = "Sample Product";
        _txtPrice.Text = "25.00";
        _txtCode.Text = "6281001234567";
    }

    private static TextBlock MakeLabel(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        return block;
    }

    private static void StyleButton(Button btn, string text, string? key = null)
    {
        btn.Content = text;
        if (key is not null)
            btn.Tag = key;
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }
}
