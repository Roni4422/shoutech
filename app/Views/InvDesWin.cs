using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using ShouTech.App.Reporting;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Invoice Designer (services phase B3): banded print designs for
/// the six printable document kinds, stored per company in
/// doc_designs (migration 116) and applied by InvPrn on the real
/// print/PDF path. The design surface edits the band toggles, the
/// lines-band columns (field / caption / width / visibility, with
/// reorder) and the header color; the preview renders a sample
/// document through InvPrn.BuildPreviewPage — the production page
/// builder, not a mock. Designs export/import as encrypted .inv
/// files (DesignFileSvc). QR placement is intentionally absent: the
/// repo has no QR encoder (recorded in SERVICES_GAP_INVENTORY).
/// </summary>
public sealed class InvDesWin : BaseWin
{
    protected override string? ScheduleTintName => "Zephyr";

    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly ComboBox _kind = new();
    private readonly ListBox _designs = new();
    private readonly TextBox _name = new();
    private readonly TextBox _headerColor = new();
    private readonly CheckBox _showAddress = new();
    private readonly CheckBox _showParty = new();
    private readonly CheckBox _showMeta = new();
    private readonly CheckBox _showTax = new();
    private readonly CheckBox _showWords = new();
    private readonly CheckBox _showNotes = new();
    private readonly CheckBox _showSignatures = new();
    private readonly CheckBox _showBarcode = new();
    private readonly ComboBox _paper = new();
    private readonly TextBox _pageWidthMm = new();
    private readonly TextBox _pageHeightMm = new();
    private readonly CheckBox _landscape = new();
    private readonly TextBox _marginTopMm = new();
    private readonly TextBox _marginBottomMm = new();
    private readonly TextBox _marginLeftMm = new();
    private readonly TextBox _marginRightMm = new();
    private readonly TextBox _scalePercent = new();
    private readonly TextBox _copies = new();
    private readonly CheckBox _repeatHeader = new();
    private readonly CheckBox _repeatFooter = new();
    private readonly CheckBox _pageNumbers = new();
    private readonly CheckBox _thermalCut = new();
    private readonly TextBox _labelColumns = new();
    private readonly TextBox _labelGapMm = new();
    private readonly DataGrid _columnsGrid = new();
    private readonly Border _previewHost = new();
    private readonly LabelDesignSurface _surface = new();
    private List<LabelDesignElement> _elements = new();
    private readonly TextBlock _statusBar = new();

    private readonly Button _newButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _copyButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _defaultButton = new();
    private readonly Button _previewButton = new();
    private readonly Button _exportButton = new();
    private readonly Button _importButton = new();
    private readonly Button _upButton = new();
    private readonly Button _downButton = new();
    private readonly Button _addColumnButton = new();
    private readonly Button _removeColumnButton = new();
    private readonly Button _closeButton = new();

    private readonly ObservableCollection<DocDesignColumn> _columns = new();
    private IReadOnlyList<DocDesignListItem> _items = Array.Empty<DocDesignListItem>();
    private int? _editingId;
    private Guid _companyId;
    private string? _companyAddress;
    private PageSetup _loadedPageSetup = PageSetup.Default();

    public InvDesWin()
    {
        Width = 1180;
        Height = 720;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    // CA1863: cache CompositeFormat instances for repeated format strings.
    private static readonly ConcurrentDictionary<string, CompositeFormat> CompositeFormats =
        new(StringComparer.Ordinal);

    private static string FormatLocalized(string pattern, params object?[] args)
    {
        if (string.IsNullOrEmpty(pattern))
            return string.Empty;
        var compositeFormat = CompositeFormats.GetOrAdd(
            pattern, static value => CompositeFormat.Parse(value));
        return string.Format(CultureInfo.CurrentCulture, compositeFormat, args);
    }

    private static int UserId => int.TryParse(AppState.CurrentUser?.Id, out var id) ? id : 0;

    private sealed record KindChoice(DocDesignKind Kind, string Display)
    {
        public override string ToString() => Display;
    }

    private DocDesignKind SelectedKind =>
        _kind.SelectedItem is KindChoice choice ? choice.Kind : DocDesignKind.SalesInvoice;

    private string KindKey => DocDesignKinds.Key(SelectedKind);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Reporting.DesignerView))
        {
            MessageBox.Show(this, T("InvDesigner.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }

        _kind.ItemsSource = DocDesignKinds.All
            .Select(k => new KindChoice(k, T("InvDesigner.Kind" + k)))
            .ToList();
        _kind.SelectedIndex = 0;
        _paper.ItemsSource = PageSetup.PaperKeys;
        _paper.SelectedItem = PageSetup.PaperA4;
        _paper.SelectionChanged += (_, _) =>
        {
            if (_paper.SelectedItem is string key)
            {
                var preset = PageSetup.ForPaper(key);
                _pageWidthMm.Text = preset.WidthMm.ToString(CultureInfo.InvariantCulture);
                _pageHeightMm.Text = preset.HeightMm.ToString(CultureInfo.InvariantCulture);
            }
        };

        var companies = await CoLocalStore.LoadAsync();
        var rec = companies.FirstOrDefault(c =>
            string.Equals(c.Code, CurrentCompanyCode, StringComparison.OrdinalIgnoreCase));
        if (rec != null)
        {
            _companyId = rec.CompanyId;
            var cityCountry = string.Join(", ",
                new[] { rec.City, rec.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var parts = new[] { rec.AddressLine1, rec.AddressLine2, cityCountry }
                .Where(s => !string.IsNullOrWhiteSpace(s));
            var address = string.Join("\n", parts);
            _companyAddress = address.Length == 0 ? null : address;
        }

        LoadDesignIntoForm(DocDesign.BuiltInDefault(), null);
        await RefreshListAsync();
        RefreshPreview();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_newButton, "Common.New");
        F2Ui.StyleButton(_saveButton, "Common.Save");
        F2Ui.StyleButton(_copyButton, "InvDesigner.Copy");
        F2Ui.StyleButton(_deleteButton, "Common.Delete");
        F2Ui.StyleButton(_defaultButton, "InvDesigner.SetDefault");
        F2Ui.StyleButton(_previewButton, "InvDesigner.Preview");
        F2Ui.StyleButton(_exportButton, "InvDesigner.ExportDesign");
        F2Ui.StyleButton(_importButton, "InvDesigner.ImportDesign");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => { LoadDesignIntoForm(DocDesign.BuiltInDefault(), null); RefreshPreview(); };
        _saveButton.Click += async (_, _) => await SaveAsync();
        _copyButton.Click += async (_, _) => await CopyAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _defaultButton.Click += async (_, _) => await SetDefaultAsync();
        _previewButton.Click += (_, _) => RefreshPreview();
        _exportButton.Click += (_, _) => ExportDesign();
        _importButton.Click += async (_, _) => await ImportDesignAsync();
        _closeButton.Click += (_, _) => Close();
        // Bottom-buttons rule (owner, restated 2026-11-24): every
        // command — including the columns editor's Up/Down/Add/
        // Remove — lives in this one bottom bar, exclusively.
        root.Children.Add(F2Ui.BottomBar(_newButton, _saveButton, _copyButton, _deleteButton,
            _defaultButton, _previewButton, _exportButton, _importButton,
            _upButton, _downButton, _addColumnButton, _removeColumnButton, _closeButton));

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.2, GridUnitType.Star) });

        // Left: kind + design list + band/page form. The form
        // scrolls so the page-setup fields stay reachable at the
        // window minimum without clipping the design list.
        var left = new Grid { Margin = new Thickness(0, 0, 12, 0) };
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(140) });
        var form = F2Ui.CreateFormGrid(1);
        _kind.SelectionChanged += async (_, _) => await RefreshListAsync();
        F2Ui.AddField(_labels, form, 0, 0, "InvDesigner.Kind", _kind);
        F2Ui.AddField(_labels, form, 1, 0, "InvDesigner.Name", _name);
        F2Ui.AddField(_labels, form, 2, 0, "InvDesigner.HeaderColor", _headerColor);
        F2Ui.AddField(_labels, form, 3, 0, "InvDesigner.ShowCompanyAddress", _showAddress);
        F2Ui.AddField(_labels, form, 4, 0, "InvDesigner.ShowParty", _showParty);
        F2Ui.AddField(_labels, form, 5, 0, "InvDesigner.ShowMeta", _showMeta);
        F2Ui.AddField(_labels, form, 6, 0, "InvDesigner.ShowTax", _showTax);
        F2Ui.AddField(_labels, form, 7, 0, "InvDesigner.ShowWords", _showWords);
        F2Ui.AddField(_labels, form, 8, 0, "InvDesigner.ShowNotes", _showNotes);
        F2Ui.AddField(_labels, form, 9, 0, "InvDesigner.ShowSignatures", _showSignatures);
        F2Ui.AddField(_labels, form, 10, 0, "InvDesigner.ShowBarcode", _showBarcode);
        F2Ui.AddField(_labels, form, 11, 0, "PrnDes.Paper", _paper);
        F2Ui.AddField(_labels, form, 12, 0, "PrnDes.PageWidthMm", _pageWidthMm);
        F2Ui.AddField(_labels, form, 13, 0, "PrnDes.PageHeightMm", _pageHeightMm);
        F2Ui.AddField(_labels, form, 14, 0, "PrnDes.Landscape", _landscape);
        F2Ui.AddField(_labels, form, 15, 0, "PrnDes.MarginTopMm", _marginTopMm);
        F2Ui.AddField(_labels, form, 16, 0, "PrnDes.MarginBottomMm", _marginBottomMm);
        F2Ui.AddField(_labels, form, 17, 0, "PrnDes.MarginLeftMm", _marginLeftMm);
        F2Ui.AddField(_labels, form, 18, 0, "PrnDes.MarginRightMm", _marginRightMm);
        F2Ui.AddField(_labels, form, 19, 0, "PrnDes.ScalePercent", _scalePercent);
        F2Ui.AddField(_labels, form, 20, 0, "PrnDes.Copies", _copies);
        F2Ui.AddField(_labels, form, 21, 0, "PrnDes.RepeatHeader", _repeatHeader);
        F2Ui.AddField(_labels, form, 22, 0, "PrnDes.RepeatFooter", _repeatFooter);
        F2Ui.AddField(_labels, form, 23, 0, "PrnDes.PageNumbers", _pageNumbers);
        F2Ui.AddField(_labels, form, 24, 0, "PrnDes.ThermalCut", _thermalCut);
        F2Ui.AddField(_labels, form, 25, 0, "PrnDes.LabelColumns", _labelColumns);
        F2Ui.AddField(_labels, form, 26, 0, "PrnDes.LabelGapMm", _labelGapMm);
        var formScroll = new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(formScroll, 0);
        left.Children.Add(formScroll);
        _designs.SelectionChanged += async (_, _) => await OnDesignSelectedAsync();
        Grid.SetRow(_designs, 1);
        left.Children.Add(_designs);
        Grid.SetRow(left, 0);
        Grid.SetColumn(left, 0);
        Grid.SetRowSpan(left, 2);
        content.Children.Add(left);

        // Right top: lines-band columns editor (its buttons are in
        // the window's bottom bar — see BuildUi's bar above).
        var columnsPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        F2Ui.StyleButton(_upButton, "InvDesigner.MoveUp");
        F2Ui.StyleButton(_downButton, "InvDesigner.MoveDown");
        F2Ui.StyleButton(_addColumnButton, "InvDesigner.AddColumn");
        F2Ui.StyleButton(_removeColumnButton, "InvDesigner.RemoveColumn");
        _upButton.Click += (_, _) => MoveColumn(-1);
        _downButton.Click += (_, _) => MoveColumn(1);
        _addColumnButton.Click += (_, _) => _columns.Add(new DocDesignColumn
        {
            FieldKey = "Description",
            Caption = "Description",
            Width = 1,
            Visible = true
        });
        _removeColumnButton.Click += (_, _) =>
        {
            if (_columnsGrid.SelectedItem is DocDesignColumn col)
                _columns.Remove(col);
        };

        F2Ui.ConfigureGrid(_columnsGrid);
        _columnsGrid.AutoGenerateColumns = false;
        _columnsGrid.CanUserAddRows = false;
        _columnsGrid.CanUserDeleteRows = false;
        _columnsGrid.ItemsSource = _columns;
        columnsPanel.Children.Add(_columnsGrid);
        Grid.SetRow(columnsPanel, 0);
        Grid.SetColumn(columnsPanel, 1);
        content.Children.Add(columnsPanel);

        // Right bottom: the SAME general designer surface as the
        // barcode label (field cubes -> linked elements), plus a
        // live preview tab through the production renderer.
        _previewHost.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(0xE8, 0xEE, 0xF3));
        _surface.SetFields(DocDesign.Variables);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = T("BarcodeDesign.Surface.Fields"), Content = _surface });
        tabs.Items.Add(new TabItem { Header = T("InvDesigner.Preview"), Content = _previewHost });
        Grid.SetRow(tabs, 1);
        Grid.SetColumn(tabs, 1);
        content.Children.Add(tabs);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("InvDesigner.Title");
        var buttons = new[]
        {
            _newButton, _saveButton, _copyButton, _deleteButton, _defaultButton,
            _previewButton, _exportButton, _importButton, _closeButton,
            _upButton, _downButton, _addColumnButton, _removeColumnButton
        };
        F2Ui.ApplyTexts(_labels, _headers, buttons, T);

        _columnsGrid.Columns.Clear();
        // Search cell, never a combo column (Man 2026-12-25).
        var fieldColumn = GridSrchCell.Column(
            T("InvDesigner.Field"), 140, nameof(DocDesignColumn.FieldKey));
        _columnsGrid.Columns.Add(fieldColumn);
        GridSrchCell.Attach<string>(_columnsGrid, fieldColumn,
            () => DocDesign.LineFieldKeys, k => k, k => k,
            (row, match) => ((DocDesignColumn)row).FieldKey = match);
        _columnsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("InvDesigner.Caption"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            Binding = new Binding(nameof(DocDesignColumn.Caption))
        });
        _columnsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("InvDesigner.Width"),
            Width = new DataGridLength(70),
            Binding = new Binding(nameof(DocDesignColumn.Width))
        });
        _columnsGrid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = T("InvDesigner.Visible"),
            Width = new DataGridLength(60),
            Binding = new Binding(nameof(DocDesignColumn.Visible))
        });
        RefreshListDisplay();
    }

    private void RefreshListDisplay()
    {
        var selectedId = (_designs.SelectedItem as DesignListEntry)?.Item.DesignID;
        _designs.ItemsSource = _items
            .Select(i => new DesignListEntry(i, i.DesignName + (i.IsDefault ? " " + T("InvDesigner.DefaultSuffix") : string.Empty)))
            .ToList();
        if (selectedId is int id)
            _designs.SelectedItem = (_designs.ItemsSource as List<DesignListEntry>)?
                .FirstOrDefault(e => e.Item.DesignID == id);
    }

    private sealed record DesignListEntry(DocDesignListItem Item, string Display)
    {
        public override string ToString() => Display;
    }

    private void MoveColumn(int delta)
    {
        if (_columnsGrid.SelectedItem is not DocDesignColumn col)
            return;
        var index = _columns.IndexOf(col);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _columns.Count)
            return;
        _columns.Move(index, target);
        _columnsGrid.SelectedItem = col;
    }

    private async Task RefreshListAsync()
    {
        try
        {
            _items = await DocDesignRepo.ListAsync(_companyId, KindKey);
            RefreshListDisplay();
            _statusBar.Text = $"{_items.Count} · {KindKey}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "InvDesWin.RefreshListAsync");
            _statusBar.Text = ex.Message;
        }
    }

    private async Task OnDesignSelectedAsync()
    {
        try
        {
            if (_designs.SelectedItem is not DesignListEntry entry)
                return;
            var payload = await DocDesignRepo.LoadPayloadAsync(entry.Item.DesignID);
            var design = payload is null ? null : DocDesign.FromJson(payload);
            if (design is null)
                throw new InvalidOperationException(T("InvDesigner.DesignImportFailed"));
            LoadDesignIntoForm(design, entry.Item.DesignID);
            RefreshPreview();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void LoadDesignIntoForm(DocDesign design, int? id)
    {
        _editingId = id;
        _name.Text = design.Name;
        _headerColor.Text = design.HeaderBackColor;
        _showAddress.IsChecked = design.ShowCompanyAddress;
        _showParty.IsChecked = design.ShowPartyBlock;
        _showMeta.IsChecked = design.ShowDocMeta;
        _showTax.IsChecked = design.ShowTaxBlock;
        _showWords.IsChecked = design.ShowAmountInWords;
        _showNotes.IsChecked = design.ShowNotes;
        _showSignatures.IsChecked = design.ShowSignatures;
        _showBarcode.IsChecked = design.ShowBarcode;
        LoadPageSetupIntoForm(design.PageSetup);
        _elements = design.Elements ?? new List<LabelDesignElement>();
        RefreshSurface(design.PageSetup);
        _columns.Clear();
        foreach (var col in design.Columns)
        {
            _columns.Add(new DocDesignColumn
            {
                FieldKey = col.FieldKey,
                Caption = col.Caption,
                Width = col.Width,
                Visible = col.Visible
            });
        }
    }

    private void LoadPageSetupIntoForm(PageSetup? setup)
    {
        setup = (setup ?? PageSetup.Default()).Normalized();
        _loadedPageSetup = setup;
        _paper.SelectedItem = setup.PaperKey;
        _pageWidthMm.Text = setup.WidthMm.ToString(CultureInfo.InvariantCulture);
        _pageHeightMm.Text = setup.HeightMm.ToString(CultureInfo.InvariantCulture);
        _landscape.IsChecked = setup.Landscape;
        _marginTopMm.Text = setup.MarginTopMm.ToString(CultureInfo.InvariantCulture);
        _marginBottomMm.Text = setup.MarginBottomMm.ToString(CultureInfo.InvariantCulture);
        _marginLeftMm.Text = setup.MarginLeftMm.ToString(CultureInfo.InvariantCulture);
        _marginRightMm.Text = setup.MarginRightMm.ToString(CultureInfo.InvariantCulture);
        _scalePercent.Text = setup.ScalePercent.ToString(CultureInfo.InvariantCulture);
        _copies.Text = setup.Copies.ToString(CultureInfo.InvariantCulture);
        _repeatHeader.IsChecked = setup.RepeatHeader;
        _repeatFooter.IsChecked = setup.RepeatFooter;
        _pageNumbers.IsChecked = setup.ShowPageNumbers;
        _thermalCut.IsChecked = setup.ThermalCut;
        _labelColumns.Text = setup.LabelColumns.ToString(CultureInfo.InvariantCulture);
        _labelGapMm.Text = setup.LabelGapMm.ToString(CultureInfo.InvariantCulture);
    }

    private PageSetup PageSetupFromForm()
    {
        static double Num(TextBox box, double fallback)
            => double.TryParse(box.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
                ? v
                : fallback;
        var setup = PageSetup.ForPaper(_paper.SelectedItem as string ?? PageSetup.PaperA4);
        setup.WidthMm = Num(_pageWidthMm, setup.WidthMm);
        setup.HeightMm = Num(_pageHeightMm, setup.HeightMm);
        if (setup.PaperKey is PageSetup.PaperA4 or PageSetup.PaperA5 or PageSetup.PaperA3 or
                PageSetup.PaperLetter or PageSetup.PaperLegal &&
            (Math.Abs(setup.WidthMm - PageSetup.ForPaper(setup.PaperKey).WidthMm) > 0.01 ||
             Math.Abs(setup.HeightMm - PageSetup.ForPaper(setup.PaperKey).HeightMm) > 0.01))
            setup.PaperKey = PageSetup.PaperCustom;
        setup.Landscape = _landscape.IsChecked == true;
        setup.MarginTopMm = Num(_marginTopMm, setup.MarginTopMm);
        setup.MarginBottomMm = Num(_marginBottomMm, setup.MarginBottomMm);
        setup.MarginLeftMm = Num(_marginLeftMm, setup.MarginLeftMm);
        setup.MarginRightMm = Num(_marginRightMm, setup.MarginRightMm);
        setup.ScalePercent = Num(_scalePercent, 100);
        setup.Copies = int.TryParse(_copies.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies)
            ? copies
            : 1;
        setup.RepeatHeader = _repeatHeader.IsChecked == true;
        setup.RepeatFooter = _repeatFooter.IsChecked == true;
        setup.ShowPageNumbers = _pageNumbers.IsChecked == true;
        setup.ThermalCut = _thermalCut.IsChecked == true;
        setup.LabelColumns = int.TryParse(_labelColumns.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cols)
            ? cols
            : 1;
        setup.LabelGapMm = Num(_labelGapMm, setup.LabelGapMm);
        // Printer/collate/condition/direction/background are edited
        // in the unified designer (PrnDesWin); preserve them here so
        // saving bands/columns never drops them.
        setup.PrinterName = _loadedPageSetup.PrinterName;
        setup.Collate = _loadedPageSetup.Collate;
        setup.SeparateJobPerCopy = _loadedPageSetup.SeparateJobPerCopy;
        setup.PrintCondition = _loadedPageSetup.PrintCondition;
        setup.PageType = _loadedPageSetup.PageType;
        setup.PageName = _loadedPageSetup.PageName;
        setup.Direction = _loadedPageSetup.Direction;
        setup.RollPrinting = _loadedPageSetup.RollPrinting;
        setup.DesignHeightMm = _loadedPageSetup.DesignHeightMm;
        setup.BackgroundImageBase64 = _loadedPageSetup.BackgroundImageBase64;
        return setup.Normalized();
    }

    /// <summary>Reads the form back into a design; validates the
    /// name and every column field against the line-field catalog.</summary>
    private DocDesign DesignFromForm()
    {
        var name = _name.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException(T("InvDesigner.NameRequired"));
        foreach (var col in _columns)
        {
            if (!DocDesign.IsKnownField(col.FieldKey))
                throw new InvalidOperationException(
                    FormatLocalized(T("InvDesigner.UnknownField"), col.FieldKey));
        }

        return new DocDesign
        {
            Name = name,
            HeaderBackColor = string.IsNullOrWhiteSpace(_headerColor.Text) ? "#51708E" : _headerColor.Text.Trim(),
            ShowCompanyAddress = _showAddress.IsChecked == true,
            ShowPartyBlock = _showParty.IsChecked == true,
            ShowDocMeta = _showMeta.IsChecked == true,
            ShowTaxBlock = _showTax.IsChecked == true,
            ShowAmountInWords = _showWords.IsChecked == true,
            ShowNotes = _showNotes.IsChecked == true,
            ShowSignatures = _showSignatures.IsChecked == true,
            ShowBarcode = _showBarcode.IsChecked == true,
            PageSetup = PageSetupFromForm(),
            Elements = _elements,
            Columns = _columns.Select(c => new DocDesignColumn
            {
                FieldKey = c.FieldKey,
                Caption = c.Caption,
                Width = c.Width <= 0 ? 1 : c.Width,
                Visible = c.Visible
            }).ToList()
        };
    }

    private static bool CanManage =>
        AppHost.Permissions.Has(PermCat.Reporting.DesignerManage);

    private async Task SaveAsync()
    {
        try
        {
            if (!CanManage)
                throw new InvalidOperationException(T("InvDesigner.PermissionDenied"));
            var design = DesignFromForm();
            var makeDefault = _items.Count == 0 && _editingId is null;
            _editingId = await DocDesignRepo.SaveAsync(
                _companyId, KindKey, design, makeDefault, _editingId, UserId);
            _statusBar.Text = T("InvDesigner.Saved");
            await RefreshListAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task CopyAsync()
    {
        try
        {
            if (!CanManage)
                throw new InvalidOperationException(T("InvDesigner.PermissionDenied"));
            var design = DesignFromForm();
            design.Name += " (2)";
            _editingId = await DocDesignRepo.SaveAsync(
                _companyId, KindKey, design, makeDefault: false, existingId: null, UserId);
            _name.Text = design.Name;
            _statusBar.Text = T("InvDesigner.Saved");
            await RefreshListAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (!CanManage)
                throw new InvalidOperationException(T("InvDesigner.PermissionDenied"));
            if (_editingId is not int id)
                throw new InvalidOperationException(T("InvDesigner.SelectFirst"));
            await DocDesignRepo.DeleteAsync(id, UserId);
            _editingId = null;
            _statusBar.Text = T("InvDesigner.Deleted");
            await RefreshListAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task SetDefaultAsync()
    {
        try
        {
            if (!CanManage)
                throw new InvalidOperationException(T("InvDesigner.PermissionDenied"));
            if (_editingId is not int id)
                throw new InvalidOperationException(T("InvDesigner.SelectFirst"));
            await DocDesignRepo.SetDefaultAsync(id, _companyId, KindKey, UserId);
            _statusBar.Text = T("InvDesigner.DefaultSet");
            await RefreshListAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void RefreshSurface(PageSetup? setup)
    {
        setup = (setup ?? PageSetup.Default()).Normalized();
        _surface.SetDesign(new LabelDesign
        {
            Name = _name.Text,
            WidthMm = setup.WidthMm,
            HeightMm = setup.HeightMm,
            Elements = _elements
        }, new Dictionary<string, string>
        {
            ["COMPANY_NAME"] = CurrentCompanyDisplay,
            ["COMPANY_ADDRESS"] = _companyAddress ?? string.Empty,
            ["DOC_NO"] = "SAL-1001",
            ["DOC_DATE"] = AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["PARTY_NAME"] = "Customer", ["PARTY_CODE"] = "C-1001",
            ["WAREHOUSE"] = "Main", ["CURRENCY"] = CoCcy.Code(),
            ["SUBTOTAL"] = "100.000", ["TAX_AMOUNT"] = "0.000",
            ["GRAND_TOTAL"] = "100.000", ["PAGE_NO"] = "1"
        });
    }

    private void RefreshPreview()
    {
        try
        {
            var design = DesignFromForm();
            var pages = InvPrn.BuildPreviewPages(
                BuildSampleDoc(SelectedKind), CurrentCompanyDisplay, design, _companyAddress);
            var stack = new StackPanel();
            foreach (var page in pages)
                stack.Children.Add(new Viewbox
                {
                    Child = page,
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    Margin = new Thickness(8)
                });
            _previewHost.Child = new ScrollViewer
            {
                Content = stack,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
        }
        catch (Exception ex)
        {
            _statusBar.Text = ex.Message;
        }
    }

    /// <summary>Sample document for the preview — clearly sample
    /// data, rendered through the production page builder.</summary>
    private static InvDoc BuildSampleDoc(DocDesignKind kind)
    {
        var docKind = DocDesignKinds.DocumentKind(kind);
        var purchase = kind is DocDesignKind.PurchaseInvoice or DocDesignKind.PurchaseReturn;
        var doc = new InvDoc
        {
            Kind = docKind,
            DocNo = $"{docKind switch
            {
                InvDocKind.SalesInvoice => "SAL",
                InvDocKind.PurchaseInvoice => "PUR",
                InvDocKind.SalesReturn => "SRT",
                InvDocKind.PurchaseReturn => "PRT",
                InvDocKind.StockIn => "ENT",
                _ => "EXT"
            }}-1001",
            DocDate = AppClock.Today,
            PartyCode = purchase ? "S-100" : "C-100",
            PartyName = purchase ? "Sample Supplier" : "Sample Customer",
            WarehouseName = "Main Warehouse",
            CurrencyCode = CoCcy.Code(),
            Notes = "Sample notes for preview."
        };
        doc.Lines.Add(new InvLine
        {
            LineNo = 1,
            ItemCode = "M-001",
            Description = "Sample item A",
            Unit = "pcs",
            Qty = 2,
            UnitPrice = 150m,
            TaxRate = 15m,
            WarehouseName = "Main Warehouse"
        });
        doc.Lines.Add(new InvLine
        {
            LineNo = 2,
            ItemCode = "M-002",
            Description = "Sample item B",
            Unit = "pcs",
            Qty = 3,
            UnitPrice = 40m,
            DiscountPct = 10m,
            TaxRate = 15m,
            WarehouseName = "Main Warehouse"
        });
        return doc;
    }

    private void ExportDesign()
    {
        try
        {
            var design = DesignFromForm();
            var target = PrnTgts.ForInvoiceKind(KindKey);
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
                throw new InvalidOperationException(T("InvDesigner.DesignExportFailed"));
            _statusBar.Text = T("InvDesigner.DesignExported");
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task ImportDesignAsync()
    {
        try
        {
            if (!CanManage)
                throw new InvalidOperationException(T("InvDesigner.PermissionDenied"));
            var target = PrnTgts.ForInvoiceKind(KindKey);
            var dialog = new OpenFileDialog
            {
                Filter = DesignFileSvc.FilterForTarget(target)
            };
            if (dialog.ShowDialog(this) != true)
                return;
            var json = DesignFileSvc.ImportForTarget(dialog.FileName, target, out var designName);
            var design = json is null ? null : DocDesign.FromJson(json);
            if (design is null)
                throw new InvalidOperationException(T("InvDesigner.DesignImportFailed"));
            if (!string.IsNullOrWhiteSpace(designName))
                design.Name = designName;
            _editingId = await DocDesignRepo.SaveAsync(
                _companyId, KindKey, design, makeDefault: false, existingId: null, UserId);
            LoadDesignIntoForm(design, _editingId);
            _statusBar.Text = T("InvDesigner.DesignImported");
            await RefreshListAsync();
            RefreshPreview();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }
}
