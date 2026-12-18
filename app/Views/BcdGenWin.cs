using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Printing;
using ShouTech.App.Common;
using ShouTech.App.Reporting;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// Phase 7B - "Generate barcode" (Inventory > Barcode).
/// Assigns unique EAN-13 barcodes to the selected materials. The primary
/// action replaces existing barcodes; the secondary action fills missing
/// barcodes only. Generated values are written back to the material cards.
/// </summary>
public sealed class BcdGenWin : BaseWin
{
    protected override string? ScheduleTintName => "Lagoon";

    // The workflow actions stay visible in the bottom bar; the
    // remaining actions move to More by the central rule.
    protected override string[]? EssentialActionKeys => new[]
    {
        "BarcodeGen.GenerateMissing", "Common.Save", "BarcodeGen.Preview",
        "Common.Print", "Common.Refresh"
    };

    private readonly TextBox _txtPrefix = new() { Width = VisuId.FieldWidthTiny, Text = "628" };
    private readonly TextBox _txtCopies = new() { Width = VisuId.FieldWidthTiny, Text = "1" };
    private readonly Button _btnGenerateMissing = new();
    private readonly Button _btnGenerateAll = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnPreview = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnRefresh = new();
    private readonly Button _btnClose = new();
    private readonly TextBox _txtSearch = new();
    private readonly TextBlock _status = new();
    private readonly Button _btnSelectAll = new();
    private readonly Button _btnSelectNone = new();
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        IsReadOnly = false,
    };

    private readonly List<MatRow> _rows = new();
    private List<MatRow> _visible = new();
    private StoredCoRec? _companyRecord;
    private static readonly ConcurrentDictionary<string, CompositeFormat> CompositeFormats =
        new(StringComparer.Ordinal);

    public BcdGenWin()
    {
        Width = 860;
        Height = 560;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        BuildUi();
        LoadMaterials();
        ApplyFilter();
    }

    // ------------------------------------------------------------------
    // UI
    // ------------------------------------------------------------------

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        // Action bar - docked at the BOTTOM above the status line (layout rule).
        var toolbar = new WrapPanel { Margin = new Thickness(0) };
        FlowAlign.End(toolbar);

        toolbar.Children.Add(MakeLabel(L("BarcodeGen.Prefix", "Prefix:")));
        _txtPrefix.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        toolbar.Children.Add(_txtPrefix);

        toolbar.Children.Add(MakeLabel(L("BarcodeGen.Copies", "Copies:")));
        _txtCopies.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        toolbar.Children.Add(_txtCopies);

        StyleButton(_btnGenerateMissing, L("BarcodeGen.GenerateReplaceSelected", "Generate / replace barcodes for selected materials"),
            "BarcodeGen.GenerateReplaceSelected");
        _btnGenerateMissing.Click += (_, _) => Generate(overwrite: true);
        toolbar.Children.Add(_btnGenerateMissing);

        StyleButton(_btnGenerateAll, L("BarcodeGen.GenerateMissingSelected", "Generate only missing barcodes"),
            "BarcodeGen.GenerateMissingSelected");
        _btnGenerateAll.Click += (_, _) => Generate(overwrite: false);
        toolbar.Children.Add(_btnGenerateAll);

        StyleButton(_btnSave, T("Common.Save"), "Common.Save");
        _btnSave.Click += (_, _) => SaveGenerated();
        toolbar.Children.Add(_btnSave);

        StyleButton(_btnPreview, L("BarcodeGen.Preview", "Preview"), "BarcodeGen.Preview");
        _btnPreview.Click += async (_, _) => await PreviewGeneratedAsync();
        toolbar.Children.Add(_btnPreview);

        StyleButton(_btnPrint, T("Common.Print"), "Common.Print");
        _btnPrint.Click += async (_, _) => await PrintGeneratedAsync();
        toolbar.Children.Add(_btnPrint);

        StyleButton(_btnRefresh, T("Common.Refresh"), "Common.Refresh");
        _btnRefresh.Click += (_, _) => LoadMaterials();
        toolbar.Children.Add(_btnRefresh);

        StyleButton(_btnSelectAll, T("Common.SelectAll"), "Common.SelectAll");
        _btnSelectAll.Click += (_, _) => SetInclude(true);
        toolbar.Children.Add(_btnSelectAll);

        StyleButton(_btnSelectNone, T("Common.ClearAll"), "Common.ClearAll");
        _btnSelectNone.Click += (_, _) => SetInclude(false);
        toolbar.Children.Add(_btnSelectNone);

        StyleButton(_btnClose, T("Common.Close"), "Common.Close");
        _btnClose.Click += (_, _) => Close();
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

        // Search row.
        var searchPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _txtSearch.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        _txtSearch.TextChanged += (_, _) => ApplyFilter();
        var searchLabel = new TextBlock
        {
            Text = T("Buttons.Search") + ":",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        searchLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        DockPanel.SetDock(searchLabel, Dock.Left);
        searchPanel.Children.Add(searchLabel);
        searchPanel.Children.Add(_txtSearch);
        DockPanel.SetDock(searchPanel, Dock.Top);
        root.Children.Add(searchPanel);

        // Status and the bottom action bar are docked BEFORE the
        // grid. DockPanel fills its LAST child, so adding the action
        // bar last made it swallow the remaining space instead of
        // sitting at the bottom — the window looked like a bare
        // materials table with no buttons.
        _status.Margin = new Thickness(0, 8, 0, 0);
        _status.FontWeight = FontWeights.SemiBold;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        root.Children.Add(actionBar);

        // Grid fills what remains and follows the shared inventory schedule contract.
        BuildColumns();
        GridEngine.ApplyStandard(_grid, showRowNumbers: true);
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.SetResourceReference(BackgroundProperty, "SurfaceSecondaryBrush");
        _grid.SetResourceReference(ForegroundProperty, "TextPrimary");
        root.Children.Add(_grid);

        Content = root;
    }

    private void BuildColumns()
    {
        _grid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = T("Common.SelectAll"),
            Binding = new Binding(nameof(MatRow.Include))
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            }
        });
        _grid.Columns.Add(MakeCol(T("MatCard.Code"), nameof(MatRow.Code), 90));
        _grid.Columns.Add(MakeCol(T("MatCard.Name"), nameof(MatRow.Name), 230));
        var unitComboFactory = new FrameworkElementFactory(typeof(ComboBox));
        unitComboFactory.SetBinding(ItemsControl.ItemsSourceProperty,
            new Binding(nameof(MatRow.Units)));
        unitComboFactory.SetBinding(Selector.SelectedItemProperty,
            new Binding(nameof(MatRow.SelectedUnit))
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
        var unitTemplate = new DataTemplate { VisualTree = unitComboFactory };
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L("BarcodeGen.Unit", "Print unit"),
            CellTemplate = unitTemplate,
            CellEditingTemplate = unitTemplate,
            IsReadOnly = false,
            Width = new DataGridLength(125)
        });
        _grid.Columns.Add(MakeCol(T("MatCard.Barcode"), nameof(MatRow.Barcode), 150));
        _grid.Columns.Add(MakeCol(T("Reports.Col.Status"), nameof(MatRow.Status), 140));
    }

    private static DataGridTextColumn MakeCol(string header, string prop, int width)
    {
        var col = new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(prop) { Mode = BindingMode.OneWay }
        };
        col.IsReadOnly = true;
        if (width > 0)
            col.Width = new DataGridLength(width);
        return col;
    }

    // ------------------------------------------------------------------
    // Data
    // ------------------------------------------------------------------

    private async void LoadMaterials()
    {
        SetBusy(true);
        try
        {
            var companies = await CoLocalStore.LoadAsync();
            _companyRecord = companies.FirstOrDefault(c =>
                string.Equals(c.Code, CurrentCompanyCode, StringComparison.OrdinalIgnoreCase));

            // Load off the UI thread — material tables can hold tens of
            // thousands of rows in production databases.
            var materialData = await Task.Run(() =>
            {
                var materials = MatRepo.LoadAll();
                var groups = new List<ItemsGroupRepo.MatGroupRec>();
                var memberships = new List<ItemsGroupRepo.MatGroupMember>();
                try
                {
                    groups = ItemsGroupRepo.LoadAll();
                    memberships = ItemsGroupRepo.LoadMembership();
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "BcdGenWin.LoadMaterials.ItemsGroups");
                }
                return (Materials: materials, Groups: groups, Memberships: memberships);
            });
            var groupNameById = materialData.Groups.ToDictionary(
                group => group.Id,
                group => string.IsNullOrWhiteSpace(group.Name) ? group.NameEn : group.Name);
            var groupNameByCode = materialData.Groups.ToDictionary(
                group => group.Code,
                group => string.IsNullOrWhiteSpace(group.Name) ? group.NameEn : group.Name,
                StringComparer.OrdinalIgnoreCase);
            var groupNamesByMaterial = materialData.Memberships
                .GroupBy(member => member.MaterialId)
                .ToDictionary(
                    group => group.Key,
                    group => string.Join(", ", group
                        .Select(member => groupNameById.GetValueOrDefault(member.GroupId, string.Empty))
                        .Where(name => !string.IsNullOrWhiteSpace(name))));

            _rows.Clear();
            foreach (var material in materialData.Materials)
            {
                var unitRows = new List<MatUnitRow>();
                if (!string.IsNullOrWhiteSpace(material.UnitsJson))
                {
                    try { unitRows = JsonSerializer.Deserialize<List<MatUnitRow>>(material.UnitsJson) ?? new(); }
                    catch (JsonException ex)
                    {
                        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "BcdGenWin.LoadMaterials.UnitsJson");
                    }
                }

                if (unitRows.Count == 0)
                {
                    void AddLegacyUnit(string? unitName, string? barcode, decimal? retail, decimal? wholesale, decimal? sale)
                    {
                        if (string.IsNullOrWhiteSpace(unitName) && unitRows.Count > 0) return;
                        unitRows.Add(new MatUnitRow
                        {
                            UnitName = string.IsNullOrWhiteSpace(unitName) ? "Default" : unitName,
                            Barcode = barcode ?? string.Empty,
                            PriceRetail = retail,
                            PriceWholesale = wholesale,
                            PriceSale = sale
                        });
                    }
                    AddLegacyUnit(material.Unit1, material.Unit1Barcode, material.PriceRetail, material.PriceWholesale, material.PriceList);
                    AddLegacyUnit(material.Unit2, material.Unit2Barcode, null, null, null);
                    AddLegacyUnit(material.Unit3, material.Unit3Barcode, null, null, null);
                    AddLegacyUnit(material.Unit4, material.Unit4Barcode, null, null, null);
                    AddLegacyUnit(material.Unit5, material.Unit5Barcode, null, null, null);
                }

                var choices = unitRows.Where(u => u.HasContent).Select(u => new UnitChoice
                {
                    UnitName = u.UnitName,
                    Barcode = u.Barcode,
                    Factor = u.Factor ?? 1m,
                    SalePrice = u.PriceSale,
                    RetailPrice = u.PriceRetail,
                    WholesalePrice = u.PriceWholesale
                }).ToList();
                if (choices.Count == 0)
                    choices.Add(new UnitChoice { UnitName = "Default", Barcode = material.Unit1Barcode ?? string.Empty });

                var row = new MatRow
                {
                    Id = material.Id,
                    Code = material.Code,
                    Name = DisplayName(material),
                    Description = material.Description,
                    Category = material.Category ?? string.Empty,
                    ItemsGroup = groupNamesByMaterial.GetValueOrDefault(material.Id,
                        groupNameByCode.GetValueOrDefault(material.GroupCode ?? string.Empty, string.Empty)),
                    Currency = material.PriceCurrency ?? string.Empty,
                    TaxRate = material.TaxRate,
                    Units = choices
                };
                row.SelectedUnit = choices.FirstOrDefault(u =>
                    string.Equals(u.UnitName, material.DefaultUnit, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
                _rows.Add(row);
                _rows[^1].PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MatRow.Include))
                        ApplyFilter();
                };
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BcdGenWin.LoadMaterials");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
            ApplyFilter();
        }
    }

    private void SetInclude(bool include)
    {
        // Selection acts on the filtered rows the user can see.
        foreach (var row in _visible)
            row.Include = include;
        _grid.Items.Refresh();
        ApplyFilter();
    }

    private void SetBusy(bool busy)
    {
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
        _btnGenerateMissing.IsEnabled = !busy;
        _btnGenerateAll.IsEnabled = !busy;
        _btnSave.IsEnabled = !busy;
        _btnPreview.IsEnabled = !busy;
        _btnPrint.IsEnabled = !busy;
        _btnRefresh.IsEnabled = !busy;
        _btnSelectAll.IsEnabled = !busy;
        _btnSelectNone.IsEnabled = !busy;
        _grid.IsEnabled = !busy;
    }

    private static string DisplayName(Services.MatRepo.MatRec material)
    {
        return material.Name;
    }

    private void ApplyFilter()
    {
        var q = (_txtSearch.Text ?? string.Empty).Trim();
        var source = string.IsNullOrEmpty(q)
            ? _rows.ToList()
            : _rows.Where(r =>
                    (r.Code ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase)
                 || (r.Name ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase)
                 || (r.Barcode ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();

        _visible = source;
        _grid.ItemsSource = source;

        var missing = source.Count(r => string.IsNullOrWhiteSpace(r.Barcode));
        _status.Text = FormatLocalized(
                "BarcodeGen.Summary",
                "{0} of {1} material(s) shown. Missing barcode: {2}.",
                source.Count, _rows.Count, missing)
            + " " + FormatLocalized(
                "BarcodeGen.SelectedSummary", "Selected: {0}.",
                _rows.Count(r => r.Include));
    }

    // ------------------------------------------------------------------
    // Generation
    // ------------------------------------------------------------------

    private void Generate(bool overwrite)
    {
        var prefix = LangDirSv.WesternDigits(_txtPrefix.Text ?? string.Empty).Trim();
        _txtPrefix.Text = prefix;
        if (prefix.Length == 0)
            prefix = "628";

        // A GS1 company prefix must be numeric with room for the item
        // sequence and the EAN-13 checksum digit.
        if (prefix.Length < 2 || prefix.Length > 11
            || !prefix.All(c => c is >= '0' and <= '9'))
        {
            _status.Text = T("Messages.InvalidInput") + ": " + prefix;
            return;
        }

        var used = new HashSet<string>(
            _rows.SelectMany(r => r.Units.Select(u => u.Barcode))
                .Where(code => !string.IsNullOrWhiteSpace(code)),
            StringComparer.Ordinal);

        var seq = _rows.Count > 0 ? _rows.Max(r => r.Id) : 0;
        var generated = 0;
        var skipped = 0;

        var selected = _rows.Where(r => r.Include).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show(this, T("Messages.NoData"), Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var existingSelected = selected.Count(r => !string.IsNullOrWhiteSpace(r.Barcode));
        if (overwrite && existingSelected > 0)
        {
            var prompt = FormatLocalized(
                "BarcodeGen.ConfirmReplace",
                "This will replace the existing barcode for {0} selected material(s). Continue?",
                existingSelected);
            if (MessageBox.Show(this, prompt, Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }

        foreach (var row in selected)
        {
            if (!string.IsNullOrWhiteSpace(row.Barcode) && !overwrite)
            {
                skipped++;
                continue;
            }

            string candidate;
            do
            {
                seq++;
                candidate = Code128.BuildEan13(prefix, seq);
            }
            while (!used.Add(candidate));

            row.Barcode = candidate;
            row.Status = L("BarcodeGen.Generated", "Generated");
            generated++;
        }

        _status.Text = FormatLocalized(
            "BarcodeGen.Result",
            "Barcodes generated: {0}. Skipped (already coded): {1}. Total materials: {2}. Use Save to write them to the material cards.",
            generated, skipped, selected.Count);

        _grid.Items.Refresh();
    }

    // ------------------------------------------------------------------
    // Persistence
    // ------------------------------------------------------------------

    private async void SaveGenerated()
    {
        var changed = _rows.Where(r => r.Include && !string.IsNullOrWhiteSpace(r.Barcode)).ToList();
        if (changed.Count == 0)
        {
            MessageBox.Show(this, T("Messages.NoData"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SetBusy(true);
        int saved;
        int failed;
        try
        {
            var pending = changed
                .Select(r => (r.Id, Barcode: r.Barcode, UnitName: r.SelectedUnit?.UnitName ?? string.Empty))
                .ToList();

            // Persist off the UI thread. Each record is loaded fresh with
            // children included so saving the barcode never wipes prices,
            // units or extra barcodes.
            (saved, failed) = await Task.Run(() =>
            {
                var s = 0;
                var f = 0;
                foreach (var (id, barcode, unitName) in pending)
                {
                    try
                    {
                        var full = MatRepo.LoadById(id, includeChildren: true);
                        if (full == null)
                        {
                            f++;
                            continue;
                        }

                        var units = new List<MatUnitRow>();
                        if (!string.IsNullOrWhiteSpace(full.UnitsJson))
                        {
                            try { units = JsonSerializer.Deserialize<List<MatUnitRow>>(full.UnitsJson) ?? new List<MatUnitRow>(); }
                            catch (JsonException) { units.Clear(); }
                        }
                        if (units.Count == 0)
                        {
                            void AddLegacy(string? name, string? value, decimal factor)
                            {
                                if (string.IsNullOrWhiteSpace(name) && units.Count > 0) return;
                                units.Add(new MatUnitRow { UnitName = name ?? "Default", Barcode = value ?? string.Empty, Factor = factor > 0 ? factor : 1m });
                            }
                            AddLegacy(full.Unit1, full.Unit1Barcode, full.Unit1Factor);
                            AddLegacy(full.Unit2, full.Unit2Barcode, full.Unit2Factor);
                            AddLegacy(full.Unit3, full.Unit3Barcode, full.Unit3Factor);
                            AddLegacy(full.Unit4, full.Unit4Barcode, full.Unit4Factor);
                            AddLegacy(full.Unit5, full.Unit5Barcode, full.Unit5Factor);
                        }

                        var unit = units.FirstOrDefault(u =>
                            string.Equals(u.UnitName, unitName, StringComparison.OrdinalIgnoreCase));
                        if (unit is null)
                        {
                            f++;
                            continue;
                        }
                        unit.Barcode = barcode;
                        full.UnitsJson = JsonSerializer.Serialize(units);
                        var u1 = units.ElementAtOrDefault(0);
                        var u2 = units.ElementAtOrDefault(1);
                        var u3 = units.ElementAtOrDefault(2);
                        var u4 = units.ElementAtOrDefault(3);
                        var u5 = units.ElementAtOrDefault(4);
                        full.Unit1 = u1?.UnitName ?? string.Empty; full.Unit1Barcode = u1?.Barcode; full.Unit1Factor = u1?.Factor ?? 0m;
                        full.Unit2 = u2?.UnitName ?? string.Empty; full.Unit2Barcode = u2?.Barcode; full.Unit2Factor = u2?.Factor ?? 0m;
                        full.Unit3 = u3?.UnitName ?? string.Empty; full.Unit3Barcode = u3?.Barcode; full.Unit3Factor = u3?.Factor ?? 0m;
                        full.Unit4 = u4?.UnitName ?? string.Empty; full.Unit4Barcode = u4?.Barcode; full.Unit4Factor = u4?.Factor ?? 0m;
                        full.Unit5 = u5?.UnitName ?? string.Empty; full.Unit5Barcode = u5?.Barcode; full.Unit5Factor = u5?.Factor ?? 0m;
                        MatRepo.Save(full, isNew: false);
                        s++;
                    }
                    catch (Exception ex)
                    {
                        AppHost.Logging?.LogError(
                            "BarcodeGeneration",
                            $"Failed to persist generated barcode | MaterialId={id}",
                            ex);
                        f++;
                    }
                }

                return (s, f);
            });
        }
        finally
        {
            SetBusy(false);
        }

        if (saved > 0)
        {
            foreach (var row in changed)
            {
                if (row.SelectedUnit is not null)
                    row.SelectedUnit.Barcode = row.Barcode;
                row.Status = L("BarcodeGen.Saved", "Saved");
            }
            _grid.Items.Refresh();
        }
        _status.Text = FormatLocalized(
            "BarcodeGen.SavedSummary",
            "Saved to material cards: {0}. Failed: {1}.",
            saved, failed);

        // Never display a success message when every write failed or some writes failed.
        var outcomeIcon = failed == 0
            ? MessageBoxImage.Information
            : saved > 0
                ? MessageBoxImage.Warning
                : MessageBoxImage.Error;
        MessageBox.Show(
            this,
            _status.Text,
            Title,
            MessageBoxButton.OK,
            outcomeIcon);
    }

    // ------------------------------------------------------------------
    // Printing
    // ------------------------------------------------------------------

    private List<MatRow> PrintableRows()
        => _rows.Where(r => r.Include && !string.IsNullOrWhiteSpace(r.Barcode)).ToList();

    private int CopiesPerMaterial()
    {
        var text = LangDirSv.WesternDigits(_txtCopies.Text ?? string.Empty).Trim();
        _txtCopies.Text = text;
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies)
            ? Math.Clamp(copies, 1, 999)
            : 1;
    }

    private List<MatRow> ExpandedLabels()
    {
        var copies = CopiesPerMaterial();
        return PrintableRows().SelectMany(row => Enumerable.Repeat(row, copies)).ToList();
    }

    private async Task PreviewGeneratedAsync()
    {
        var labels = ExpandedLabels();
        if (labels.Count == 0)
        {
            MessageBox.Show(this, T("Messages.NoData"), Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var labelDesign = await LabelDesignRepo.ResolveDefaultAsync(CurrentCompanyCode);
        var columns = Math.Clamp(labelDesign?.RollColumns ?? 3, 1, 12);
        var previewCount = labelDesign is { CutAfterLabel: true }
            ? 1
            : Math.Min(labels.Count, columns * 4);
        var page = BuildLabelPage(labels.Take(previewCount).ToList(), labelDesign,
            printableWidth: 760, printableHeight: 1000, company: _companyRecord);
        var preview = new BcdPreviewWin(page, PrintGeneratedAsync) { Owner = this };
        preview.ShowDialog();
    }

    private async Task PrintGeneratedAsync()
    {
        var printable = ExpandedLabels();
        if (printable.Count == 0)
        {
            MessageBox.Show(this, T("Messages.NoData"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // The current company's default label design (Barcode
        // Designer) styles the roll, including its millimetre size;
        // no design keeps the historic layout. Resolution failures
        // degrade to the historic layout.
        var labelDesign = await LabelDesignRepo.ResolveDefaultAsync(CurrentCompanyCode);

        var dialog = new PrintDialog();
        if (labelDesign is { StockKind: "A4" })
        {
            dialog.PrintTicket ??= new PrintTicket();
            dialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);
            dialog.PrintTicket.PageOrientation = PageOrientation.Portrait;
        }
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var columns = ResolveLabelColumns(labelDesign, dialog.PrintableAreaWidth);
            var gap = Services.PageSetup.MmToDip(labelDesign?.GapMm ?? 0);
            var cellHeight = labelDesign is null
                ? 116
                : Services.PageSetup.MmToDip(labelDesign.Normalized().HeightMm);
            var usableHeight = Math.Max(cellHeight,
                dialog.PrintableAreaHeight - Services.PageSetup.MmToDip(
                    (labelDesign?.PageMarginTopMm ?? 0) + (labelDesign?.PageMarginBottomMm ?? 0)));
            var pitchY = Services.PageSetup.MmToDip(labelDesign is { PitchYmm: > 0 }
                ? labelDesign.PitchYmm : (labelDesign?.HeightMm ?? 0) + (labelDesign?.GapMm ?? 0));
            var rowsPerPage = Math.Max(1,
                (int)(usableHeight / Math.Max(cellHeight, pitchY)));
            if (labelDesign is { StockKind: "A4" })
                rowsPerPage = labelDesign.SheetRows;
            var perPage = labelDesign is { StockKind: "ROLL", CutAfterLabel: true } ? 1 : columns * rowsPerPage;

            for (var first = 0; first < printable.Count; first += perPage)
            {
                var page = BuildLabelPage(
                    printable.Skip(first).Take(perPage).ToList(), labelDesign,
                    dialog.PrintableAreaWidth, dialog.PrintableAreaHeight, _companyRecord);
                dialog.PrintVisual(page, Title);
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BcdGenWin.PrintGeneratedAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string CompanyDisplayName(StoredCoRec? company)
    {
        if (company is null) return string.Empty;
        var arabic = (App.CurrentLanguageCode ?? string.Empty).StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        return arabic
            ? (string.IsNullOrWhiteSpace(company.Name) ? company.NameEn : company.Name)
            : (string.IsNullOrWhiteSpace(company.NameEn) ? company.Name : company.NameEn);
    }

    private static string CompanyAddress(StoredCoRec? company)
        => company is null ? string.Empty
            : string.Join(", ", new[] { company.AddressLine1, company.AddressLine2, company.City, company.Country }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
    private static int ResolveLabelColumns(LabelDesign? design, double printableWidth)
    {
        if (design is null) return 3;
        var requested = Math.Clamp(design.RollColumns, 1, 12);
        if (design.StockKind == "A4") return requested;
        var labelWidth = Services.PageSetup.MmToDip(design.Normalized().WidthMm);
        var gap = Services.PageSetup.MmToDip(design.GapMm);
        var pitchX = Services.PageSetup.MmToDip(design.PitchXmm > 0 ? design.PitchXmm : design.WidthMm + design.GapMm);
        var margins = Services.PageSetup.MmToDip(design.PageMarginLeftMm + design.PageMarginRightMm);
        var usableWidth = Math.Max(labelWidth, printableWidth - margins);
        var fit = Math.Max(1, (int)Math.Floor(usableWidth / Math.Max(labelWidth, pitchX)));
        return Math.Clamp(Math.Min(requested, fit), 1, 12);
    }

    /// <summary>Builds one roll/sheet page. With a saved design each
    /// cell is exactly the design's millimetre size; without one the
    /// historic three-column sheet layout applies.</summary>
    private static Grid BuildLabelPage(
        List<MatRow> slice, LabelDesign? labelDesign,
        double printableWidth, double printableHeight, StoredCoRec? company = null)
    {
        var labelStyle = labelDesign?.ToStyle();
        var columns = ResolveLabelColumns(labelDesign, printableWidth);
        var gap = Services.PageSetup.MmToDip(labelDesign?.GapMm ?? 0);
        const double margin = 12;
        var cellWidth = labelDesign is null
            ? (printableWidth - margin * 2 - gap * (columns - 1)) / columns
            : Services.PageSetup.MmToDip(labelDesign.Normalized().WidthMm);
        var cellHeight = labelDesign is null
            ? 116
            : Services.PageSetup.MmToDip(labelDesign.HeightMm);
        var rows = Math.Max(1, (int)Math.Ceiling(slice.Count / (double)columns));

        var page = new Grid
        {
            Margin = labelDesign is null
                ? new Thickness(margin)
                : new Thickness(
                    Services.PageSetup.MmToDip(labelDesign.PageMarginLeftMm),
                    Services.PageSetup.MmToDip(labelDesign.PageMarginTopMm),
                    Services.PageSetup.MmToDip(labelDesign.PageMarginRightMm),
                    Services.PageSetup.MmToDip(labelDesign.PageMarginBottomMm)),
            VerticalAlignment = VerticalAlignment.Top
        };
        var pitchX = labelDesign is null ? cellWidth + gap
            : Services.PageSetup.MmToDip(labelDesign.PitchXmm > 0 ? labelDesign.PitchXmm : labelDesign.WidthMm + labelDesign.GapMm);
        var pitchY = labelDesign is null ? cellHeight + gap
            : Services.PageSetup.MmToDip(labelDesign.PitchYmm > 0 ? labelDesign.PitchYmm : labelDesign.HeightMm + labelDesign.GapMm);
        for (var c = 0; c < columns; c++)
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pitchX) });
        for (var r = 0; r < rows; r++)
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(pitchY) });

        for (var i = 0; i < slice.Count; i++)
        {
            var row = slice[i];
            var unit = row.SelectedUnit;
            var salePrice = unit?.RetailPrice ?? unit?.SalePrice ?? 0m;
            var wholesalePrice = unit?.WholesalePrice ?? 0m;
            var priceText = salePrice > 0 ? salePrice.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["MATERIAL_NAME"] = row.Name,
                ["MATERIAL_CODE"] = row.Code,
                ["BARCODE"] = row.Barcode,
                ["SALE_PRICE"] = priceText,
                ["WHOLESALE_PRICE"] = wholesalePrice > 0 ? wholesalePrice.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty,
                ["DESCRIPTION"] = row.Description,
                ["UNIT"] = unit?.UnitName ?? string.Empty,
                ["CATEGORY"] = row.Category,
                ["ITEMS_GROUP"] = row.ItemsGroup,
                ["CURRENCY"] = string.IsNullOrWhiteSpace(row.Currency) ? company?.CurrencyCode ?? string.Empty : row.Currency,
                ["TAX_RATE"] = row.TaxRate.ToString("0.##", CultureInfo.InvariantCulture) + "%",
                ["COMPANY_NAME"] = CompanyDisplayName(company),
                ["COMPANY_ADDRESS"] = CompanyAddress(company),
                ["COMPANY_PHONE"] = string.IsNullOrWhiteSpace(company?.Phone) ? company?.Mobile ?? string.Empty : company.Phone,
                ["COMPANY_TAX_NUMBER"] = company?.TaxNumber ?? string.Empty,
                ["COMPANY_EMAIL"] = company?.Email ?? string.Empty,
                ["COMPANY_WEBSITE"] = company?.Website ?? string.Empty
            };
            var cell = new Viewbox
            {
                Width = cellWidth,
                Height = cellHeight,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Top,
                Child = BarcodeLabelPrinter.BuildLabel(
                    row.Name, row.Barcode, priceText, labelStyle, values)
            };
            Grid.SetColumn(cell, i % columns);
            Grid.SetRow(cell, i / columns);
            page.Children.Add(cell);
        }
        return page;
    }

    /// <summary>Modal label preview: the same page the printer
    /// receives, with Print and Close in the bottom bar.</summary>
    private sealed class BcdPreviewWin : BaseWin
    {
        protected override bool PersistGeometry => false;
        public override string HelpTopicKey => "BcdGenWin";

        private readonly Button _printButton = new();
        private readonly Button _closeButton = new();

        public BcdPreviewWin(FrameworkElement page, Func<Task> print)
        {
            Width = 820;
            Height = 620;
            MinWidth = 480;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var root = new DockPanel { Margin = new Thickness(12) };
            var toolbar = new WrapPanel();
            FlowAlign.End(toolbar);
            StyleButton(_printButton, T("Common.Print"), "Common.Print");
            _printButton.Click += async (_, _) =>
            {
                Close();
                await print();
            };
            toolbar.Children.Add(_printButton);
            StyleButton(_closeButton, T("Common.Close"), "Common.Close");
            _closeButton.Click += (_, _) => Close();
            toolbar.Children.Add(_closeButton);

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
            root.Children.Add(new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = page
            });
            Content = root;
        }

        protected override void ApplyLocalizedText()
        {
            Title = L("BarcodeGen.Preview", "Preview");
            _printButton.Content = T("Common.Print");
            _closeButton.Content = T("Common.Close");
        }
    }

    // ------------------------------------------------------------------
    // Localization helpers
    // ------------------------------------------------------------------

    protected override void ApplyLocalizedText()
    {
        Title = L("Inventory.GenerateBarcode", "Generate barcode");
        _btnGenerateMissing.Content = L("BarcodeGen.GenerateReplaceSelected", "Generate / replace barcodes for selected materials");
        _btnGenerateAll.Content = L("BarcodeGen.GenerateMissingSelected", "Generate only missing barcodes");
        _btnSave.Content = T("Common.Save");
        _btnPreview.Content = L("BarcodeGen.Preview", "Preview");
        _btnPrint.Content = T("Common.Print");
        _btnRefresh.Content = T("Common.Refresh");
        _btnSelectAll.Content = T("Common.SelectAll");
        _btnSelectNone.Content = T("Common.ClearAll");
        _btnClose.Content = T("Common.Close");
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
        catch (Exception exL486)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL486, "BcdGenWin.L");
            return fallback;
        }
    }

    private static string FormatLocalized(string key, string fallback, params object?[] args)
    {
        var format = L(key, fallback);
        var compositeFormat = CompositeFormats.GetOrAdd(format, static value => CompositeFormat.Parse(value));
        return string.Format(CultureInfo.CurrentCulture, compositeFormat, args);
    }

    private static TextBlock MakeLabel(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 6, 0)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        return block;
    }

    private static void StyleButton(Button btn, string text, string? key = null)
    {
        btn.Content = text;
        if (key is not null)
            btn.Tag = key;
        btn.Margin = new Thickness(8, 0, 0, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    public sealed class UnitChoice
    {
        public string UnitName { get; set; } = string.Empty;
        public string Barcode { get; set; } = string.Empty;
        public decimal Factor { get; set; } = 1m;
        public decimal? SalePrice { get; set; }
        public decimal? RetailPrice { get; set; }
        public decimal? WholesalePrice { get; set; }
        public override string ToString() => UnitName;
    }

    /// <summary>Row model. Barcode and status are mutated by the generator.</summary>
    public sealed class MatRow : INotifyPropertyChanged
    {
        private bool _include = true;
        private string _barcode = string.Empty;
        private string _status = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        public bool Include
        {
            get => _include;
            set
            {
                if (_include == value) return;
                _include = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Include)));
            }
        }

        public long Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string ItemsGroup { get; set; } = string.Empty;
        public string Currency { get; set; } = string.Empty;
        public decimal TaxRate { get; set; }
        public List<UnitChoice> Units { get; set; } = new();
        private UnitChoice? _selectedUnit;
        public UnitChoice? SelectedUnit
        {
            get => _selectedUnit;
            set
            {
                if (ReferenceEquals(_selectedUnit, value)) return;
                _selectedUnit = value;
                Barcode = value?.Barcode ?? string.Empty;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedUnit)));
            }
        }

        public string Barcode
        {
            get => _barcode;
            set
            {
                if (_barcode == value) return;
                _barcode = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Barcode)));
            }
        }

        public string Status
        {
            get => _status;
            set
            {
                if (_status == value) return;
                _status = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            }
        }
    }
}
