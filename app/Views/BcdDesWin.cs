using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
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
    // Six main buttons first (New/Edit/Delete/Preview/Save/Close),
    // then the designer secondaries; the rest overflow to More.
    protected override string[]? EssentialActionKeys => new[]
    {
        "Common.New", "Common.Edit", "Common.Delete", "Common.Preview",
        "BarcodeDesign.SaveDesign", "Common.Close", "Common.Print",
        "BarcodeDesign.ImportDesign", "BarcodeDesign.ExportDesign"
    };

    // Large professional design surface (owner: v3 window): opens
    // large instead of the 50% ribbon cap, free resize after.
    protected override bool WorkAreaCapExempt => true;

    // Roll-label size is entered in millimetres, never pixels.
    private readonly ComboBox _cbRollSize = new() { Width = VisuId.FieldWidthMedium };
    private readonly ComboBox _cbBarcodeUnit = new() { Width = VisuId.FieldWidthTiny };
    private string _barcodeUnit = "MM";
    private readonly TextBox _txtWidth = new() { Width = VisuId.FieldWidthTiny, Text = "38" };
    private readonly TextBox _txtHeight = new() { Width = VisuId.FieldWidthTiny, Text = "50" };
    private bool _syncingRollSize;
    private bool _suppressDesignSelection;
    private bool _loadingDesign;
    private string _loadedStockKind = "ROLL";
    private int _loadedSheetRows = 1;
    private double _loadedPitchXmm;
    private double _loadedPitchYmm;
    private readonly TextBox _txtModuleWidth = new() { Width = VisuId.FieldWidthTiny, Text = "0.53" };
    private readonly TextBox _txtBarHeight = new() { Width = VisuId.FieldWidthTiny, Text = "11.64" };
    private readonly TextBox _txtQuietZone = new() { Width = VisuId.FieldWidthTiny, Text = "2" };
    private readonly TextBox _txtRollColumns = new() { Width = VisuId.FieldWidthTiny, Text = "1" };
    private readonly TextBox _txtGapMm = new() { Width = VisuId.FieldWidthTiny, Text = "0" };
    private readonly TextBox _txtMarginLeftMm = new() { Width = VisuId.FieldWidthTiny, Text = "3" };
    private readonly TextBox _txtMarginTopMm = new() { Width = VisuId.FieldWidthTiny, Text = "3" };
    private readonly TextBox _txtMarginRightMm = new() { Width = VisuId.FieldWidthTiny, Text = "3" };
    private readonly TextBox _txtMarginBottomMm = new() { Width = VisuId.FieldWidthTiny, Text = "3" };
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
    // All item/company label data (owner 2026-12-16), mapped to
    // free-form field elements; CLASS and ITEMS_GROUP stay distinct.
    private readonly Dictionary<string, CheckBox> _extraElements = new()
    {
        ["COMPANY_NAME"] = new(),
        ["COMPANY_PHONE"] = new(),
        ["COMPANY_ADDRESS"] = new(),
        ["ITEM_CODE"] = new(),
        ["UNIT"] = new(),
        ["WHOLESALE_PRICE"] = new(),
        ["CLASS"] = new(),
        ["ITEMS_GROUP"] = new(),
        ["BRAND"] = new(),
        ["EXPIRY_DATE"] = new(),
        ["PRODUCTION_DATE"] = new(),
        ["PRINT_DATE"] = new(),
        ["COMPANY_TAX_NUMBER"] = new(),
        ["COMPANY_EMAIL"] = new(),
        ["COMPANY_WEBSITE"] = new(),
        ["CURRENCY"] = new(),
        ["DESCRIPTION"] = new(),
        ["HALF_WHOLESALE_PRICE"] = new(),
        ["PURCHASE_PRICE"] = new(),
        ["COST_PRICE"] = new(),
        ["SPECIAL_PRICE"] = new(),
        ["COLOR"] = new(),
        ["SIZE"] = new(),
        ["MODEL"] = new(),
    };
    private static readonly Dictionary<string, string> ExtraCaptionKeys = new()
    {
        ["COMPANY_NAME"] = "BarcodeDesign.ShowCompanyName",
        ["COMPANY_PHONE"] = "BarcodeDesign.ShowPhone",
        ["COMPANY_ADDRESS"] = "BarcodeDesign.ShowAddress",
        ["ITEM_CODE"] = "BarcodeDesign.ShowItemCode",
        ["UNIT"] = "BarcodeDesign.ShowUnit",
        ["WHOLESALE_PRICE"] = "BarcodeDesign.ShowWholesalePrice",
        ["CLASS"] = "BarcodeDesign.ShowClass",
        ["ITEMS_GROUP"] = "BarcodeDesign.Var.ItemsGroup",
        ["BRAND"] = "BarcodeDesign.ShowBrand",
        ["EXPIRY_DATE"] = "BarcodeDesign.ShowExpiryDate",
        ["PRODUCTION_DATE"] = "BarcodeDesign.ShowProductionDate",
        ["PRINT_DATE"] = "BarcodeDesign.ShowPrintDate",
        ["COMPANY_TAX_NUMBER"] = "BarcodeDesign.Var.CompanyTaxNumber",
        ["COMPANY_EMAIL"] = "BarcodeDesign.Var.CompanyEmail",
        ["COMPANY_WEBSITE"] = "BarcodeDesign.Var.CompanyWebsite",
        ["CURRENCY"] = "BarcodeDesign.Var.Currency",
        ["DESCRIPTION"] = "BarcodeDesign.Var.Description",
        ["HALF_WHOLESALE_PRICE"] = "BarcodeDesign.Var.HalfWholesalePrice",
        ["PURCHASE_PRICE"] = "BarcodeDesign.Var.PurchasePrice",
        ["COST_PRICE"] = "BarcodeDesign.Var.CostPrice",
        ["SPECIAL_PRICE"] = "BarcodeDesign.Var.SpecialPrice",
        ["COLOR"] = "BarcodeDesign.Var.Color",
        ["SIZE"] = "BarcodeDesign.Var.Size",
        ["MODEL"] = "BarcodeDesign.Var.Model",
    };
    private readonly Button _btnNew = new();
    private readonly Button _btnEdit = new();
    private readonly Button _btnPreview = new();
    private readonly Button _btnClose = new();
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
    private string _companyName = string.Empty;
    private string _companyAddress = string.Empty;
    private string _companyPhone = string.Empty;
    private string _companyCurrency = string.Empty;
    private string _companyTaxNumber = string.Empty;
    private string _companyEmail = string.Empty;
    private string _companyWebsite = string.Empty;

    private readonly TextBox _txtName = new() { Width = VisuId.FieldWidthMedium, Text = "Sample Product" };
    private readonly TextBox _txtPrice = new() { Width = VisuId.FieldWidthTiny, Text = "25.00" };
    private readonly TextBox _txtCode = new() { Width = VisuId.FieldWidthMedium, Text = "6281001234562" };

    private readonly LabelDesignSurface _surface = new();
    private List<LabelDesignElement> _elements = new();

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
        Width = 1180;
        Height = 720;
        // Minimum stays under the 684x384 screen-fit cap; the
        // designer opens large via WorkAreaCapExempt below and
        // the user may shrink it to the cap-safe minimum.
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        LoadDesign();
        var initialDesign = DesignFromForm(requireName: false);
        LabelDesignSurface.EnsureStarterElements(initialDesign);
        _elements = initialDesign.Elements;
        UpdatePreview();
        Loaded += OnLoaded;
    }

    private static int UserId => int.TryParse(AppState.CurrentUser?.Id, out var id) ? id : 0;

    private string CurrentSymbology => _cbSymbology.SelectedIndex switch
    {
        1 => LabelDesign.SymbologyCode39,
        2 => LabelDesign.SymbologyEan13,
        3 => LabelDesign.SymbologyQr,
        _ => LabelDesign.SymbologyCode128
    };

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
                var arabic = (App.CurrentLanguageCode ?? string.Empty).StartsWith("ar", StringComparison.OrdinalIgnoreCase);
                _companyName = arabic
                    ? (string.IsNullOrWhiteSpace(rec.Name) ? rec.NameEn : rec.Name)
                    : (string.IsNullOrWhiteSpace(rec.NameEn) ? rec.Name : rec.NameEn);
                _companyAddress = string.Join(", ", new[] { rec.AddressLine1, rec.AddressLine2, rec.City, rec.Country }
                    .Where(part => !string.IsNullOrWhiteSpace(part)));
                _companyPhone = string.IsNullOrWhiteSpace(rec.Phone) ? rec.Mobile : rec.Phone;
                _companyCurrency = rec.CurrencyCode;
                _companyTaxNumber = rec.TaxNumber;
                _companyEmail = rec.Email;
                _companyWebsite = rec.Website;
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
        _btnEdit.Content = T("Common.Edit");
        _btnPreview.Content = T("Common.Preview");
        _btnClose.Content = T("Common.Close");
        foreach (var (key, box) in _extraElements)
            box.Content = T(ExtraCaptionKeys[key]);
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
        var root = new DockPanel { Margin = new Thickness(10) };

        var actionPanel = BuildToolbar();
        actionPanel.Margin = new Thickness(0);
        FlowAlign.End(actionPanel);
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

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330), MinWidth = 300 });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 520 });

        var settingsCard = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10),
            BorderThickness = new Thickness(1)
        };
        settingsCard.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        settingsCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        settingsCard.Child = new ScrollViewer
        {
            Content = BuildSettings(),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(settingsCard, 0);
        split.Children.Add(settingsCard);

        var surfaceCard = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8),
            BorderThickness = new Thickness(1)
        };
        surfaceCard.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        surfaceCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        surfaceCard.Child = _surface;
        _surface.DesignChanged += (_, _) =>
        {
            if (_surface.CurrentDesign is { } current)
                _elements = current.Elements;
        };
        Grid.SetColumn(surfaceCard, 2);
        split.Children.Add(surfaceCard);

        root.Children.Add(split);
        Content = root;
    }

    private WrapPanel BuildToolbar()
    {
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };

        // Six main buttons, all wired in this window (central theme
        // supplies colors/state; no injected duplicates).
        StyleButton(_btnNew, T("Common.New"), "Common.New");
        _btnNew.Click += (_, _) => NewDesign();
        toolbar.Children.Add(_btnNew);

        StyleButton(_btnEdit, T("Common.Edit"), "Common.Edit");
        _btnEdit.Click += async (_, _) => await EditDesignAsync();
        toolbar.Children.Add(_btnEdit);

        StyleButton(_btnDeleteDesign, T("Common.Delete"), "Common.Delete");
        _btnDeleteDesign.Click += async (_, _) => await DeleteDesignAsync();
        toolbar.Children.Add(_btnDeleteDesign);

        StyleButton(_btnPreview, T("Common.Preview"), "Common.Preview");
        _btnPreview.Click += (_, _) => PreviewDesignedLabel();
        toolbar.Children.Add(_btnPreview);

        StyleButton(_btnSave, L("BarcodeDesign.SaveDesign", "Save design"), "BarcodeDesign.SaveDesign");
        _btnSave.Click += async (_, _) => await SaveAllAsync();
        toolbar.Children.Add(_btnSave);

        StyleButton(_btnClose, T("Common.Close"), "Common.Close");
        _btnClose.Click += (_, _) => Close();
        toolbar.Children.Add(_btnClose);

        StyleButton(_btnPrint, T("Common.Print"), "Common.Print");
        _btnPrint.Click += (_, _) => PrintDesignedLabel();
        toolbar.Children.Add(_btnPrint);

        StyleButton(_btnReset, T("Common.Refresh"), "Common.Refresh");
        _btnReset.Click += (_, _) => { ResetDesign(); UpdatePreview(); };
        toolbar.Children.Add(_btnReset);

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
        var rollSizeRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        rollSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.StockPreset", "Label stock:")));
        _cbRollSize.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        PopulateRollSizes();
        _cbRollSize.SelectionChanged += (_, _) =>
        {
            if (_syncingRollSize || _cbRollSize.SelectedItem is not RollSizeEntry entry
                || entry.WidthMm is null || entry.HeightMm is null)
                return;
            ApplyStockPreset(entry);
        };
        rollSizeRow.Children.Add(_cbRollSize);
        panel.Children.Add(rollSizeRow);

        var customSizeRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        customSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.CustomSize", "Custom (mm):")));
        _txtWidth.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        customSizeRow.Children.Add(_txtWidth);
        customSizeRow.Children.Add(MakeLabel("x"));
        _txtHeight.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        customSizeRow.Children.Add(_txtHeight);
        panel.Children.Add(customSizeRow);

        // B4: named designs (DB store) — pick one, name the working
        // design, then Save / Load / Delete / Set-default below.
        var designRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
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

        var designNameRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        designNameRow.Children.Add(MakeLabel(L("BarcodeDesign.DesignName", "Name:")));
        _txtDesignName.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        designNameRow.Children.Add(_txtDesignName);
        panel.Children.Add(designNameRow);

        // B4: symbology choice (Code 128 existing encoder, Code 39 new).
        var symbologyRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        symbologyRow.Children.Add(MakeLabel(L("BarcodeDesign.Symbology", "Symbology:")));
        _cbSymbology.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
        _cbSymbology.Items.Add("Code 128 · ISO/IEC 15417");
        _cbSymbology.Items.Add("Code 39 · ISO/IEC 16388");
        _cbSymbology.Items.Add("EAN-13 · GS1");
        _cbSymbology.Items.Add("QR Code · ISO/IEC 18004");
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
        var rollRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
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

        var marginRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        marginRow.Children.Add(MakeLabel(L("BarcodeDesign.PageMargins", "Sheet margins (mm):")));
        foreach (var field in new[] { _txtMarginLeftMm, _txtMarginTopMm, _txtMarginRightMm, _txtMarginBottomMm })
        {
            field.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
            marginRow.Children.Add(field);
        }
        marginRow.Children.Add(MakeLabel(L("BarcodeDesign.MarginOrder", "Left / Top / Right / Bottom")));
        panel.Children.Add(marginRow);

        // Barcode size (module width + bar height).
        var barcodeSizeRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        barcodeSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.BarSize", "Barcode dimensions:")));
        foreach (var unit in new[] { "MM", "IN", "MIL" }) _cbBarcodeUnit.Items.Add(unit);
        _cbBarcodeUnit.SelectedItem = "MM";
        _cbBarcodeUnit.SelectionChanged += (_, _) =>
        {
            var next = _cbBarcodeUnit.SelectedItem as string ?? "MM";
            if (next == _barcodeUnit) return;
            var moduleMm = BarcodeMeasurement.ToMillimetres(ParseOr(_txtModuleWidth.Text, 0.53), _barcodeUnit);
            var heightMm = BarcodeMeasurement.ToMillimetres(ParseOr(_txtBarHeight.Text, 11.64), _barcodeUnit);
            var quietMm = BarcodeMeasurement.ToMillimetres(ParseOr(_txtQuietZone.Text, 2), _barcodeUnit);
            _barcodeUnit = next;
            _txtModuleWidth.Text = BarcodeMeasurement.Format(moduleMm, next);
            _txtBarHeight.Text = BarcodeMeasurement.Format(heightMm, next);
            _txtQuietZone.Text = BarcodeMeasurement.Format(quietMm, next);
            UpdatePreview();
        };
        barcodeSizeRow.Children.Add(_cbBarcodeUnit);
        _txtModuleWidth.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtModuleWidth.TextChanged += (_, _) => UpdatePreview();
        barcodeSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.BarWidth", "X-dimension:")));
        barcodeSizeRow.Children.Add(_txtModuleWidth);
        _txtBarHeight.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtBarHeight.TextChanged += (_, _) => UpdatePreview();
        barcodeSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.BarHeight", "Bar height:")));
        barcodeSizeRow.Children.Add(_txtBarHeight);
        _txtQuietZone.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        barcodeSizeRow.Children.Add(MakeLabel(L("BarcodeDesign.QuietZone", "Quiet zone:")));
        barcodeSizeRow.Children.Add(_txtQuietZone);
        _txtQuietZone.TextChanged += (_, _) => UpdatePreview();
        panel.Children.Add(barcodeSizeRow);
        panel.Children.Add(MakeLabel(L("BarcodeDesign.MeasurementHint",
            "X-dimension = narrowest bar/space · 1 mil = 0.0254 mm · quiet zone is kept clear around the symbol.")));

        // Font family + size + bold.
        var fontRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        fontRow.Children.Add(MakeLabel(L("BarcodeDesign.Font", "Font:")));
        foreach (var family in new[]
                 { "Cairo", "Somar Sans", "Segoe UI", "Tahoma", "Arial", "Consolas", "Times New Roman" })
            _cbFont.Items.Add(family);
        _cbFont.SelectedIndex = 0;
        fontRow.Children.Add(_cbFont);

        foreach (var size in new[] { "10", "12", "13", "14", "16", "18", "22" })
            _cbFontSize.Items.Add(size);
        _cbFontSize.SelectedItem = "13";
        fontRow.Children.Add(MakeLabel(L("BarcodeDesign.FontSize", "Font size (pt):")));
        fontRow.Children.Add(_cbFontSize);
        _chkBold.Margin = new Thickness(8, 0, 0, 0);
        fontRow.Children.Add(_chkBold);
        panel.Children.Add(fontRow);

        // Colors.
        var colorRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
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

        var bgRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        bgRow.Children.Add(MakeLabel(L("BarcodeDesign.Background", "Background:")));
        foreach (var name in new[] { "White", "Ivory", "Light Yellow", "White Smoke" })
            _cbBackground.Items.Add(name);
        _cbBackground.SelectedIndex = 0;
        bgRow.Children.Add(_cbBackground);
        panel.Children.Add(bgRow);

        // Template fields, grouped the way the owner thinks of
        // them: company data, item data, prices. Ticking a field
        // puts it on the label template; at print time the Print
        // Barcode window fills it from each item row (name, unit,
        // copies) and the company record, once per copy.
        panel.Children.Add(MakeLabel(L("BarcodeDesign.TemplateHint",
            "Label template: tick the fields to print, drag them on the label, resize with the corner grip or the X/Y/width/height properties. Print Barcode fills them per item and copy.")));
        void FieldGroup(string captionKey, string fallback, params CheckBox[] boxes)
        {
            panel.Children.Add(MakeLabel(L(captionKey, fallback)));
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var box in boxes)
            {
                box.Margin = new Thickness(0, 0, 10, 2);
                row.Children.Add(box);
            }
            panel.Children.Add(row);
        }
        CheckBox ExtraBox(string key) => _extraElements[key];
        FieldGroup("BarcodeDesign.SectionCompany", "Company data:",
            ExtraBox("COMPANY_NAME"), ExtraBox("COMPANY_PHONE"),
            ExtraBox("COMPANY_ADDRESS"), ExtraBox("COMPANY_TAX_NUMBER"),
            ExtraBox("COMPANY_EMAIL"), ExtraBox("COMPANY_WEBSITE"),
            ExtraBox("CURRENCY"));
        FieldGroup("BarcodeDesign.SectionItem", "Item data:",
            _chkShowName, _chkShowCode, ExtraBox("ITEM_CODE"),
            ExtraBox("UNIT"), ExtraBox("DESCRIPTION"), ExtraBox("CLASS"),
            ExtraBox("ITEMS_GROUP"), ExtraBox("BRAND"), ExtraBox("COLOR"),
            ExtraBox("SIZE"), ExtraBox("MODEL"), ExtraBox("EXPIRY_DATE"),
            ExtraBox("PRODUCTION_DATE"), ExtraBox("PRINT_DATE"));
        FieldGroup("BarcodeDesign.SectionPrices", "Prices:",
            _chkShowPrice, ExtraBox("HALF_WHOLESALE_PRICE"),
            ExtraBox("WHOLESALE_PRICE"), ExtraBox("PURCHASE_PRICE"),
            ExtraBox("COST_PRICE"), ExtraBox("SPECIAL_PRICE"));

        // Sample content.
        var sep = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 8, 0, 8)
        };
        sep.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        panel.Children.Add(sep);

        panel.Children.Add(MakeLabel(L("BarcodeDesign.Sample", "Sample content:")));
        var nameRow = new WrapPanel { Margin = new Thickness(0, 1, 0, 1) };
        _txtName.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtName.TextChanged += (_, _) => UpdatePreview();
        nameRow.Children.Add(MakeLabel(T("MatCard.Name") + ":"));
        nameRow.Children.Add(_txtName);
        panel.Children.Add(nameRow);

        var priceRow = new WrapPanel { Margin = new Thickness(0, 1, 0, 1) };
        _txtPrice.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtPrice.TextChanged += (_, _) => UpdatePreview();
        priceRow.Children.Add(MakeLabel(T("Invoice.Col.SalePrice") + ":"));
        priceRow.Children.Add(_txtPrice);
        panel.Children.Add(priceRow);

        var codeRow = new WrapPanel { Margin = new Thickness(0, 1, 0, 1) };
        _txtCode.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtCode.TextChanged += (_, _) => UpdatePreview();
        codeRow.Children.Add(MakeLabel(T("BarcodeTool.Value") + ":"));
        codeRow.Children.Add(_txtCode);
        panel.Children.Add(codeRow);

        // Live updates from all styling controls.
        _txtWidth.TextChanged += (_, _) => CustomLabelSizeChanged();
        _txtHeight.TextChanged += (_, _) => CustomLabelSizeChanged();
        _txtGapMm.TextChanged += (_, _) =>
        {
            if (!_syncingRollSize && !_loadingDesign)
            {
                var gap = ParseNonNegative(_txtGapMm.Text, 0);
                _loadedPitchXmm = ParseOr(_txtWidth.Text, 38) + gap;
                _loadedPitchYmm = ParseOr(_txtHeight.Text, 50) + gap;
            }
            UpdatePreview();
        };
        _txtRollColumns.TextChanged += (_, _) => UpdatePreview();
        _txtMarginLeftMm.TextChanged += (_, _) => UpdatePreview();
        _txtMarginTopMm.TextChanged += (_, _) => UpdatePreview();
        _txtMarginRightMm.TextChanged += (_, _) => UpdatePreview();
        _txtMarginBottomMm.TextChanged += (_, _) => UpdatePreview();
        _chkCutAfterLabel.Checked += (_, _) => UpdatePreview();
        _chkCutAfterLabel.Unchecked += (_, _) => UpdatePreview();
        _cbFont.SelectionChanged += (_, _) => UpdatePreview();
        _cbFontSize.SelectionChanged += (_, _) => UpdatePreview();
        _chkBold.Checked += (_, _) => UpdatePreview();
        _chkBold.Unchecked += (_, _) => UpdatePreview();
        _cbTextColor.SelectionChanged += (_, _) => UpdatePreview();
        _cbBarColor.SelectionChanged += (_, _) => UpdatePreview();
        _cbBackground.SelectionChanged += (_, _) => UpdatePreview();
        _chkShowName.Checked += (_, _) => SetFieldVisibility("ITEM_NAME", true);
        _chkShowName.Unchecked += (_, _) => SetFieldVisibility("ITEM_NAME", false);
        _chkShowPrice.Checked += (_, _) => SetFieldVisibility("SALE_PRICE", true);
        _chkShowPrice.Unchecked += (_, _) => SetFieldVisibility("SALE_PRICE", false);
        _chkShowCode.Checked += (_, _) => SetFieldVisibility("BARCODE", true);
        _chkShowCode.Unchecked += (_, _) => SetFieldVisibility("BARCODE", false);
        foreach (var (key, box) in _extraElements)
        {
            var fieldKey = key;
            box.Checked += (_, _) => SetFieldVisibility(fieldKey, true);
            box.Unchecked += (_, _) => SetFieldVisibility(fieldKey, false);
        }

        return panel;
    }

    // ------------------------------------------------------------------
    // Live preview on the free-form surface (real barcode rendering)
    // ------------------------------------------------------------------

    private void SetFieldVisibility(string fieldKey, bool visible)
    {
        var matches = _elements
            .Where(e => e.Kind == "FIELD" && e.FieldKey == fieldKey).ToList();
        if (matches.Count == 0 && visible)
        {
            var widthMm = ParseOr(_txtWidth.Text, 38);
            var heightMm = ParseOr(_txtHeight.Text, 50);
            _elements.Add(new LabelDesignElement
            {
                Kind = "FIELD", FieldKey = fieldKey, Xmm = 2,
                Ymm = Math.Max(0, heightMm - 6),
                WidthMm = Math.Max(12, widthMm - 4), HeightMm = 5, FontSize = 9
            });
        }
        foreach (var element in matches)
            element.Visible = visible;
        UpdatePreview();
    }

    private bool Extra(string fieldKey)
        => _extraElements.TryGetValue(fieldKey, out var box) && box.IsChecked == true;

    private Dictionary<string, string> SampleValues() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["ITEM_NAME"] = _txtName.Text,
        ["ITEM_CODE"] = "MAT-0001",
        ["BARCODE"] = _txtCode.Text,
        ["GS1_LINK"] = Gs1Link.TryBuild(_txtCode.Text) ?? string.Empty,
        ["SALE_PRICE"] = _txtPrice.Text,
        ["COMPANY_NAME"] = _companyName,
        ["COMPANY_ADDRESS"] = _companyAddress,
        ["COMPANY_PHONE"] = _companyPhone,
        ["CURRENCY"] = _companyCurrency,
        ["COMPANY_TAX_NUMBER"] = _companyTaxNumber,
        ["COMPANY_EMAIL"] = _companyEmail,
        ["COMPANY_WEBSITE"] = _companyWebsite,
        ["DESCRIPTION"] = "Sample description",
        ["CLASS"] = "Class", ["ITEMS_GROUP"] = "Group",
        ["BRAND"] = "Brand", ["COLOR"] = "Color",
        ["SIZE"] = "Size", ["MODEL"] = "Model", ["UNIT"] = "PCS",
        ["WHOLESALE_PRICE"] = "20.00", ["HALF_WHOLESALE_PRICE"] = "22.00",
        ["PURCHASE_PRICE"] = "15.00", ["COST_PRICE"] = "16.00",
        ["SPECIAL_PRICE"] = "23.00", ["TAX_RATE"] = "0",
        ["BRANCH"] = string.Empty,
        ["EXPIRY_DATE"] = AppClock.Today.AddYears(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["PRODUCTION_DATE"] = AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["PRINT_DATE"] = AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
    };

    private void UpdatePreview()
    {
        try
        {
            var design = DesignFromForm(requireName: false);
            design.Elements = _elements;
            _surface.SetDesign(design, SampleValues());
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BcdDesWin.UpdatePreview");
        }
    }

    // ------------------------------------------------------------------
    // Printing the designed label
    // ------------------------------------------------------------------

    /// <summary>Edit: load the selected saved design into the
    /// surface for editing (or focus the name for a new one).</summary>
    private async Task EditDesignAsync()
    {
        if (_cbDesigns.SelectedItem is DesignEntry)
            await LoadSelectedAsync();
        _txtDesignName.Focus();
        _txtDesignName.SelectAll();
    }

    /// <summary>Preview: the exact label visual the printer
    /// receives, at its physical millimetre size.</summary>
    private void PreviewDesignedLabel()
    {
        try
        {
            var design = DesignFromForm(requireName: false);
            design.Elements = _elements;
            var visual = LabelDesignRenderer.BuildVisual(design, SampleValues());
            var host = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new Border
                {
                    Child = visual,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(24),
                    BorderThickness = new Thickness(1)
                }
            };
            ((Border)host.Content).SetResourceReference(
                Border.BorderBrushProperty, "BorderStrongBrush");
            var preview = new BcdLabelPreviewWin(host, PrintDesignedLabel) { Owner = this };
            preview.ShowDialog();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BcdDesWin.PreviewDesignedLabel");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private sealed class BcdLabelPreviewWin : BaseWin
    {
        protected override bool PersistGeometry => false;
        public override string HelpTopicKey => "BcdDesWin";
        protected override void ApplyLocalizedText() => Title = T("Common.Preview");

        public BcdLabelPreviewWin(FrameworkElement page, Action print)
        {
            Width = 640;
            Height = 560;
            MinWidth = 420;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = T("Common.Preview");

            var root = new DockPanel { Margin = new Thickness(12) };
            var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            FlowAlign.End(bar);
            var printButton = new Button
            {
                Content = T("Common.Print"), Tag = "Common.Print",
                MinWidth = VisuId.ButtonMinWidth, Margin = new Thickness(0, 0, 8, 0)
            };
            printButton.SetResourceReference(StyleProperty, "VisuButtonStyle");
            printButton.Click += (_, _) => print();
            bar.Children.Add(printButton);
            var closeButton = new Button
            {
                Content = T("Common.Close"), Tag = "Common.Close",
                MinWidth = VisuId.ButtonMinWidth
            };
            closeButton.SetResourceReference(StyleProperty, "VisuButtonStyle");
            closeButton.Click += (_, _) => Close();
            bar.Children.Add(closeButton);
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(page);
            Content = root;
        }
    }

    private void PrintDesignedLabel()
    {
        try
        {
            var design = DesignFromForm(requireName: false);
            design.Elements = _elements;
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true)
                return;

            ShouTech.App.Services.PrintSetSvc.PrintElement(dialog, LabelDesignRenderer.BuildVisual(design, SampleValues()), Title);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BcdDesWin.PrintDesignedLabel");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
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
        // Encrypted at rest (application-bound, barcode type);
        // legacy plain working files still load below.
        File.WriteAllText(DesignFile, DesignFileSvc.ProtectPayload(
            string.Join("\n", new[]
        {
            "widthMm=" + _txtWidth.Text,
            "heightMm=" + _txtHeight.Text,
            "width=" + PageSetup.MmToDip(ParseOr(_txtWidth.Text, 38)).ToString(CultureInfo.InvariantCulture),
            "height=" + PageSetup.MmToDip(ParseOr(_txtHeight.Text, 50)).ToString(CultureInfo.InvariantCulture),
            "barcodeUnit=" + _barcodeUnit,
            "moduleWidthMm=" + BarcodeMeasurement.ToMillimetres(ParseOr(_txtModuleWidth.Text, 0.53), _barcodeUnit).ToString(CultureInfo.InvariantCulture),
            "barHeightMm=" + BarcodeMeasurement.ToMillimetres(ParseOr(_txtBarHeight.Text, 11.64), _barcodeUnit).ToString(CultureInfo.InvariantCulture),
            "quietZoneMm=" + BarcodeMeasurement.ToMillimetres(ParseOr(_txtQuietZone.Text, 2), _barcodeUnit).ToString(CultureInfo.InvariantCulture),
            "stockKind=" + _loadedStockKind,
            "sheetRows=" + _loadedSheetRows,
            "pitchXmm=" + _loadedPitchXmm.ToString(CultureInfo.InvariantCulture),
            "pitchYmm=" + _loadedPitchYmm.ToString(CultureInfo.InvariantCulture),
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
            "showCompanyName=" + Extra("COMPANY_NAME"),
            "showPhone=" + Extra("COMPANY_PHONE"),
            "showAddress=" + Extra("COMPANY_ADDRESS"),
            "showItemCode=" + Extra("ITEM_CODE"),
            "showUnit=" + Extra("UNIT"),
            "showWholesalePrice=" + Extra("WHOLESALE_PRICE"),
            "showClass=" + Extra("CLASS"),
            "showItemsGroup=" + Extra("ITEMS_GROUP"),
            "showBrand=" + Extra("BRAND"),
            "showExpiryDate=" + Extra("EXPIRY_DATE"),
            "showProductionDate=" + Extra("PRODUCTION_DATE"),
            "showPrintDate=" + Extra("PRINT_DATE"),
            "rollColumns=" + _txtRollColumns.Text,
            "gapMm=" + _txtGapMm.Text,
            "pageMarginLeftMm=" + _txtMarginLeftMm.Text,
            "pageMarginTopMm=" + _txtMarginTopMm.Text,
            "pageMarginRightMm=" + _txtMarginRightMm.Text,
            "pageMarginBottomMm=" + _txtMarginBottomMm.Text,
            "cutAfterLabel=" + (_chkCutAfterLabel.IsChecked == true),
            "sampleName=" + _txtName.Text,
            "samplePrice=" + _txtPrice.Text,
            "sampleCode=" + _txtCode.Text,
            "elementsBase64=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_elements)))
        }), PrnTgts.BarcodeLabel.Key));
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
            var sawModuleWidthMm = false;
            var sawBarHeightMm = false;
            _loadingDesign = true;
            var storedText = DesignFileSvc.UnprotectPayload(
                File.ReadAllText(designPath), PrnTgts.BarcodeLabel.Key);
            if (storedText is null)
                return;
            foreach (var line in storedText.Split('\n'))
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
                    case "barcodeUnit":
                        _barcodeUnit = value.ToUpperInvariant() is "IN" or "MIL" ? value.ToUpperInvariant() : "MM";
                        _cbBarcodeUnit.SelectedItem = _barcodeUnit;
                        break;
                    case "moduleWidthMm": sawModuleWidthMm = true; _txtModuleWidth.Text = value; break;
                    case "barHeightMm": sawBarHeightMm = true; _txtBarHeight.Text = value; break;
                    case "quietZoneMm": _txtQuietZone.Text = value; break;
                    case "stockKind": _loadedStockKind = value; break;
                    case "sheetRows": _loadedSheetRows = Math.Clamp((int)ParseOr(value, 1), 1, 30); break;
                    case "pitchXmm": _loadedPitchXmm = ParseOr(value, 0); break;
                    case "pitchYmm": _loadedPitchYmm = ParseOr(value, 0); break;
                    case "moduleWidth" when !sawModuleWidthMm:
                        _txtModuleWidth.Text = FormatMm(PageSetup.DipToMm(ParseOr(value, 2)));
                        break;
                    case "barHeight" when !sawBarHeightMm:
                        _txtBarHeight.Text = FormatMm(PageSetup.DipToMm(ParseOr(value, 44)));
                        break;
                    case "symbology": _cbSymbology.SelectedIndex = value == LabelDesign.SymbologyCode39 ? 1 : value == LabelDesign.SymbologyEan13 ? 2 : value == LabelDesign.SymbologyQr ? 3 : 0; break;
                    case "font": SelectItem(_cbFont, value); break;
                    case "fontSize": SelectItem(_cbFontSize, value); break;
                    case "bold": _chkBold.IsChecked = value == "True"; break;
                    case "textColor": SelectItem(_cbTextColor, value); break;
                    case "barColor": SelectItem(_cbBarColor, value); break;
                    case "background": SelectItem(_cbBackground, value); break;
                    case "showName": _chkShowName.IsChecked = value == "True"; break;
                    case "showPrice": _chkShowPrice.IsChecked = value == "True"; break;
                    case "showCode": _chkShowCode.IsChecked = value == "True"; break;
                    case "showCompanyName": _extraElements["COMPANY_NAME"].IsChecked = value == "True"; break;
                    case "showPhone": _extraElements["COMPANY_PHONE"].IsChecked = value == "True"; break;
                    case "showAddress": _extraElements["COMPANY_ADDRESS"].IsChecked = value == "True"; break;
                    case "showItemCode": _extraElements["ITEM_CODE"].IsChecked = value == "True"; break;
                    case "showUnit": _extraElements["UNIT"].IsChecked = value == "True"; break;
                    case "showWholesalePrice": _extraElements["WHOLESALE_PRICE"].IsChecked = value == "True"; break;
                    case "showClass": _extraElements["CLASS"].IsChecked = value == "True"; break;
                    case "showItemsGroup": _extraElements["ITEMS_GROUP"].IsChecked = value == "True"; break;
                    case "showBrand": _extraElements["BRAND"].IsChecked = value == "True"; break;
                    case "showExpiryDate": _extraElements["EXPIRY_DATE"].IsChecked = value == "True"; break;
                    case "showProductionDate": _extraElements["PRODUCTION_DATE"].IsChecked = value == "True"; break;
                    case "showPrintDate": _extraElements["PRINT_DATE"].IsChecked = value == "True"; break;
                    case "rollColumns": _txtRollColumns.Text = value; break;
                    case "gapMm": _txtGapMm.Text = value; break;
                    case "pageMarginLeftMm": _txtMarginLeftMm.Text = value; break;
                    case "pageMarginTopMm": _txtMarginTopMm.Text = value; break;
                    case "pageMarginRightMm": _txtMarginRightMm.Text = value; break;
                    case "pageMarginBottomMm": _txtMarginBottomMm.Text = value; break;
                    case "cutAfterLabel": _chkCutAfterLabel.IsChecked = value == "True"; break;
                    case "sampleName": _txtName.Text = value; break;
                    case "samplePrice": _txtPrice.Text = value; break;
                    case "sampleCode": _txtCode.Text = value; break;
                    case "elementsBase64":
                        try { _elements = JsonSerializer.Deserialize<List<LabelDesignElement>>(Encoding.UTF8.GetString(Convert.FromBase64String(value))) ?? new List<LabelDesignElement>(); }
                        catch (Exception exElements)
                        {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exElements, "BcdDesWin.LoadDesign.Elements");
                            _elements = new List<LabelDesignElement>();
                        }
                        break;
                }
            }
            _loadingDesign = false;
            _txtModuleWidth.Text = BarcodeMeasurement.Format(ParseOr(_txtModuleWidth.Text, 0.53), _barcodeUnit);
            _txtBarHeight.Text = BarcodeMeasurement.Format(ParseOr(_txtBarHeight.Text, 11.64), _barcodeUnit);
            _txtQuietZone.Text = BarcodeMeasurement.Format(ParseOr(_txtQuietZone.Text, 2), _barcodeUnit);
            SyncRollPreset();
        }
        catch (Exception exL637)
        {
            _loadingDesign = false;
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
    // Named designs in the DB (B4, label_designs) + .lbl transfer.
    // The local cfg above remains the working fallback: Save writes
    // BOTH the local file and the named DB design; Load prefers the
    // design picked in the list and falls back to the local file.
    // ------------------------------------------------------------------

    private sealed record DesignEntry(LabelDesignListItem Item, string Display)
    {
        public override string ToString() => Display;
    }

    private LabelDesign DesignFromForm(bool requireName = true)
    {
        var name = _txtDesignName.Text.Trim();
        if (requireName && string.IsNullOrWhiteSpace(name))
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
            ModuleWidth = BarcodeMeasurement.ToMillimetres(ParseOr(_txtModuleWidth.Text, 0.53), _barcodeUnit),
            BarHeight = BarcodeMeasurement.ToMillimetres(ParseOr(_txtBarHeight.Text, 11.64), _barcodeUnit),
            QuietZoneMm = BarcodeMeasurement.ToMillimetres(ParseOr(_txtQuietZone.Text, 2), _barcodeUnit),
            BarcodeUnit = _barcodeUnit,
            Font = (_cbFont.SelectedItem as string) ?? "Segoe UI",
            FontSize = ParseOr(_cbFontSize.SelectedItem as string, 13),
            Bold = _chkBold.IsChecked == true,
            TextColor = (_cbTextColor.SelectedItem as string) ?? "Black",
            BarColor = (_cbBarColor.SelectedItem as string) ?? "Black",
            Background = (_cbBackground.SelectedItem as string) ?? "White",
            ShowName = _chkShowName.IsChecked == true,
            ShowPrice = _chkShowPrice.IsChecked == true,
            ShowCode = _chkShowCode.IsChecked == true,
            ShowCompanyName = Extra("COMPANY_NAME"),
            ShowPhone = Extra("COMPANY_PHONE"),
            ShowAddress = Extra("COMPANY_ADDRESS"),
            ShowItemCode = Extra("ITEM_CODE"),
            ShowUnit = Extra("UNIT"),
            ShowWholesalePrice = Extra("WHOLESALE_PRICE"),
            ShowClass = Extra("CLASS"),
            ShowBrand = Extra("BRAND"),
            ShowExpiryDate = Extra("EXPIRY_DATE"),
            ShowProductionDate = Extra("PRODUCTION_DATE"),
            ShowPrintDate = Extra("PRINT_DATE"),
            ShowHalfWholesalePrice = Extra("HALF_WHOLESALE_PRICE"),
            ShowPurchasePrice = Extra("PURCHASE_PRICE"),
            ShowCostPrice = Extra("COST_PRICE"),
            ShowSpecialPrice = Extra("SPECIAL_PRICE"),
            ShowColor = Extra("COLOR"),
            ShowSize = Extra("SIZE"),
            ShowModel = Extra("MODEL"),
            RollColumns = int.TryParse(_txtRollColumns.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rollColumns)
                ? Math.Clamp(rollColumns, 1, 12)
                : 1,
            StockKind = _loadedStockKind,
            SheetRows = _loadedSheetRows,
            PitchXmm = _loadedPitchXmm,
            PitchYmm = _loadedPitchYmm,
            GapMm = double.TryParse(_txtGapMm.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var gapMm)
                ? Math.Clamp(gapMm, 0, 50)
                : 0,
            PageMarginLeftMm = ParseNonNegative(_txtMarginLeftMm.Text, 3),
            PageMarginTopMm = ParseNonNegative(_txtMarginTopMm.Text, 3),
            PageMarginRightMm = ParseNonNegative(_txtMarginRightMm.Text, 3),
            PageMarginBottomMm = ParseNonNegative(_txtMarginBottomMm.Text, 3),
            CutAfterLabel = _chkCutAfterLabel.IsChecked == true,
            Elements = _elements
        };
    }

    private static double ParseOr(string? text, double fallback)
        => double.TryParse(LangDirSv.WesternDigits(text), NumberStyles.Number,
               CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : fallback;

    private static double ParseNonNegative(string? text, double fallback)
        => double.TryParse(LangDirSv.WesternDigits(text), NumberStyles.Number,
               CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0
            ? Math.Clamp(value, 0, 50)
            : fallback;

    private static string FormatMm(double value)
        => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private sealed record RollSizeEntry(
        double? WidthMm, double? HeightMm, string Display, string StockKind = "ROLL",
        int Columns = 1, int Rows = 1, double PitchXmm = 0, double PitchYmm = 0,
        double MarginLeftMm = 0, double MarginTopMm = 0)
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
            foreach (var preset in LabelStockCatalog.All)
                _cbRollSize.Items.Add(new RollSizeEntry(
                    preset.WidthMm, preset.HeightMm, preset.DisplayName, preset.StockKind,
                    preset.Columns, preset.Rows, preset.PitchXmm, preset.PitchYmm,
                    preset.MarginLeftMm, preset.MarginTopMm));
            _cbRollSize.Items.Add(new RollSizeEntry(null, null,
                L("BarcodeDesign.Custom", "Custom"), _loadedStockKind));
            _cbRollSize.SelectedItem = _cbRollSize.Items.Cast<RollSizeEntry>()
                .FirstOrDefault(e => e.WidthMm == selected?.WidthMm
                                     && e.HeightMm == selected?.HeightMm
                                     && e.StockKind == selected?.StockKind)
                ?? _cbRollSize.Items.Cast<RollSizeEntry>()
                    .FirstOrDefault(e => e.WidthMm == 38 && e.HeightMm == 50);
        }
        finally
        {
            _syncingRollSize = false;
        }
        SyncRollPreset();
    }

    private void ApplyStockPreset(RollSizeEntry entry)
    {
        if (entry.WidthMm is not double width || entry.HeightMm is not double height) return;
        _syncingRollSize = true;
        try
        {
            _loadedStockKind = entry.StockKind;
            _loadedSheetRows = entry.Rows;
            _loadedPitchXmm = entry.PitchXmm;
            _loadedPitchYmm = entry.PitchYmm;
            _txtRollColumns.Text = entry.Columns.ToString(CultureInfo.InvariantCulture);
            _txtGapMm.Text = FormatMm(Math.Max(0, entry.PitchXmm - width));
            _txtMarginLeftMm.Text = FormatMm(entry.MarginLeftMm);
            _txtMarginRightMm.Text = FormatMm(entry.MarginLeftMm);
            _txtMarginTopMm.Text = FormatMm(entry.MarginTopMm);
            _txtMarginBottomMm.Text = FormatMm(entry.MarginTopMm);
            _txtWidth.Text = FormatMm(width);
            _txtHeight.Text = FormatMm(height);
        }
        finally { _syncingRollSize = false; }
        SyncRollPreset();
        UpdatePreview();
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

    private void CustomLabelSizeChanged()
    {
        if (!_syncingRollSize)
        {
            _loadedStockKind = "ROLL";
            _loadedSheetRows = 1;
            _loadedPitchXmm = ParseOr(_txtWidth.Text, 38) + ParseOr(_txtGapMm.Text, 0);
            _loadedPitchYmm = ParseOr(_txtHeight.Text, 50) + ParseOr(_txtGapMm.Text, 0);
        }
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
        _elements = design.Elements ?? new List<LabelDesignElement>();
        LabelDesignSurface.EnsureStarterElements(design);
        _elements = design.Elements ?? new List<LabelDesignElement>();
        _cbSymbology.SelectedIndex = design.Symbology == LabelDesign.SymbologyCode39 ? 1 : design.Symbology == LabelDesign.SymbologyEan13 ? 2 : design.Symbology == LabelDesign.SymbologyQr ? 3 : 0;
        design.Normalized();
        _loadedStockKind = design.StockKind;
        _loadedSheetRows = design.SheetRows;
        _loadedPitchXmm = design.PitchXmm;
        _loadedPitchYmm = design.PitchYmm;
        SetRollSize(design.WidthMm, design.HeightMm);
        _barcodeUnit = design.BarcodeUnit;
        _cbBarcodeUnit.SelectedItem = _barcodeUnit;
        _txtModuleWidth.Text = BarcodeMeasurement.Format(design.ModuleWidth, _barcodeUnit);
        _txtBarHeight.Text = BarcodeMeasurement.Format(design.BarHeight, _barcodeUnit);
        _txtQuietZone.Text = BarcodeMeasurement.Format(design.QuietZoneMm, _barcodeUnit);
        SelectItem(_cbFont, design.Font);
        SelectItem(_cbFontSize, design.FontSize.ToString(CultureInfo.InvariantCulture));
        _chkBold.IsChecked = design.Bold;
        SelectItem(_cbTextColor, design.TextColor);
        SelectItem(_cbBarColor, design.BarColor);
        SelectItem(_cbBackground, design.Background);
        _chkShowName.IsChecked = design.ShowName;
        _chkShowPrice.IsChecked = design.ShowPrice;
        _chkShowCode.IsChecked = design.ShowCode;
        _extraElements["COMPANY_NAME"].IsChecked = design.ShowCompanyName;
        _extraElements["COMPANY_PHONE"].IsChecked = design.ShowPhone;
        _extraElements["COMPANY_ADDRESS"].IsChecked = design.ShowAddress;
        _extraElements["ITEM_CODE"].IsChecked = design.ShowItemCode;
        _extraElements["UNIT"].IsChecked = design.ShowUnit;
        _extraElements["WHOLESALE_PRICE"].IsChecked = design.ShowWholesalePrice;
        _extraElements["CLASS"].IsChecked = design.ShowClass;
        _extraElements["BRAND"].IsChecked = design.ShowBrand;
        _extraElements["EXPIRY_DATE"].IsChecked = design.ShowExpiryDate;
        _extraElements["PRODUCTION_DATE"].IsChecked = design.ShowProductionDate;
        _extraElements["PRINT_DATE"].IsChecked = design.ShowPrintDate;
        _extraElements["HALF_WHOLESALE_PRICE"].IsChecked = design.ShowHalfWholesalePrice;
        _extraElements["PURCHASE_PRICE"].IsChecked = design.ShowPurchasePrice;
        _extraElements["COST_PRICE"].IsChecked = design.ShowCostPrice;
        _extraElements["SPECIAL_PRICE"].IsChecked = design.ShowSpecialPrice;
        _extraElements["COLOR"].IsChecked = design.ShowColor;
        _extraElements["SIZE"].IsChecked = design.ShowSize;
        _extraElements["MODEL"].IsChecked = design.ShowModel;
        foreach (var (key, box) in _extraElements)
            if (_elements.Any(e => e.Kind == "FIELD" && e.FieldKey == key))
                box.IsChecked = _elements.Any(
                    e => e.Kind == "FIELD" && e.FieldKey == key && e.Visible);
        _txtRollColumns.Text = design.RollColumns.ToString(CultureInfo.InvariantCulture);
        _txtGapMm.Text = design.GapMm.ToString(CultureInfo.InvariantCulture);
        _txtMarginLeftMm.Text = FormatMm(design.PageMarginLeftMm);
        _txtMarginTopMm.Text = FormatMm(design.PageMarginTopMm);
        _txtMarginRightMm.Text = FormatMm(design.PageMarginRightMm);
        _txtMarginBottomMm.Text = FormatMm(design.PageMarginBottomMm);
        _chkCutAfterLabel.IsChecked = design.CutAfterLabel;
        UpdatePreview();
    }

    private async Task RefreshDesignsAsync()
    {
        _items = await LabelDesignRepo.ListCurrentAsync(CurrentCompanyCode);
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
                var design = await LabelDesignRepo.LoadDesignAsync(entry.Item.DesignID);
                if (design is null)
                    throw new InvalidOperationException(T("BarcodeDesign.DesignImportFailed"));
                // Ready designs (negative id) open as an editable
                // copy; Save stores it as the user's own design.
                ApplyDesign(design,
                    entry.Item.DesignID > 0 ? entry.Item.DesignID : null);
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
            if (entry.Item.DesignID < 0)
                throw new InvalidOperationException(T("BarcodeDesign.ReadyDesignReadOnly"));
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
            if (entry.Item.DesignID < 0)
                throw new InvalidOperationException(T("BarcodeDesign.ReadyDesignReadOnly"));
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
            var json = DesignFileSvc.ImportForTarget(dialog.FileName, PrnTgts.BarcodeLabel,
                out var designName, out var refusal);
            var design = json is null ? null : LabelDesign.FromJson(json);
            if (design is null)
                throw new InvalidOperationException(refusal == DesignFileSvc.Refusal.WrongType
                    ? T("BarcodeDesign.WrongDesignType")
                    : T("BarcodeDesign.DesignImportFailed"));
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
        _loadedStockKind = "ROLL";
        _loadedSheetRows = 1;
        _loadedPitchXmm = 38;
        _loadedPitchYmm = 50;
        _barcodeUnit = "MM";
        _cbBarcodeUnit.SelectedItem = "MM";
        SetRollSize(38, 50);
        _txtModuleWidth.Text = "0.53";
        _txtBarHeight.Text = "11.64";
        _txtQuietZone.Text = "2";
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
        foreach (var extra in _extraElements.Values)
            extra.IsChecked = false;
        _txtRollColumns.Text = "1";
        _txtGapMm.Text = "0";
        _txtMarginLeftMm.Text = "3";
        _txtMarginTopMm.Text = "3";
        _txtMarginRightMm.Text = "3";
        _txtMarginBottomMm.Text = "3";
        _chkCutAfterLabel.IsChecked = false;
        _txtName.Text = "Sample Product";
        _txtPrice.Text = "25.00";
        _txtCode.Text = "6281001234562";
        var starter = new LabelDesign { WidthMm = 38, HeightMm = 50, ShowName = true, ShowPrice = true, ShowCode = true };
        LabelDesignSurface.EnsureStarterElements(starter);
        _elements = starter.Elements;
    }

    private static TextBlock MakeLabel(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            Width = 120,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 6, 1)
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
