using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Bill of Materials master (migration 058): the reusable, versioned
/// recipe the ribbon's "Manufacturing templates" entry opens (sweep
/// MFG-6 — it previously opened a blank production order). List +
/// editor at the app standard: the header carries material (picker),
/// version, active/default flags and the output batch quantity + unit;
/// the lines carry component (picker-filled code), quantity in the
/// line's unit, scrap %, per-line warehouse and the standard cost
/// snapshot the repository takes from the valuation engine at save.
/// Explode expands the saved BOM multi-level (cycle-safe, MFG-1001)
/// into leaf requirements. Full persistence through BomService; every
/// failure is reported through AppHost.Errors with its catalog code.
/// </summary>
public sealed class BomWin : BaseWin
{
    protected override string? ScheduleTintName => "Fern";

    private readonly BomService? _service;
    private readonly List<Bom> _boms = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();
    private readonly List<(DataGridColumn Column, string Key)> _lineHeaders = new();
    private readonly List<(DataGridColumn Column, string Key)> _explosionHeaders = new();
    private readonly List<(DataGridColumn Column, string Key)> _opHeaders = new();

    private readonly DataGrid _grid = new();
    private readonly DataGrid _linesGrid = new();
    private DataGridTextColumn _componentNameColumn = null!;
    private DataGridTextColumn _componentCodeColumn = null!;
    private LookupSuggest<MfgMaterialOption>? _componentSuggest;
    private readonly DataGrid _opsGrid = new();
    private readonly DataGrid _explosionGrid = new();
    private readonly TextBlock _statusBar = new();
    private readonly ComboBox _material = new() { IsEditable = true };
    private readonly TextBox _materialName = new() { IsReadOnly = true };
    private readonly TextBox _version = new() { Text = "1" };
    private readonly TextBox _outputQty = new() { Text = "1" };
    private readonly ComboBox _outputUnit = new() { IsEditable = true };
    private readonly CheckBox _isActive = new() { IsChecked = true };
    private readonly CheckBox _isDefault = new();
    private readonly TextBox _notes = new();
    private readonly TextBox _serial = new();
    private readonly TextBox _explodeQty = new() { Text = "1" };
    private readonly Button _newButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _addLineButton = new();
    private readonly Button _removeLineButton = new();
    private readonly Button _addOpButton = new();
    private readonly Button _removeOpButton = new();
    private readonly Button _explodeButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private readonly ObservableCollection<BomLineVm> _lines = new();
    private readonly ObservableCollection<BomOpVm> _ops = new();
    private Guid? _selectedId;
    private List<MfgMaterialOption> _materialOptions = new();

    public BomWin()
    {
        _service = AppHost.Boms;
        Width = 1080;
        Height = 640;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.BomView))
        {
            MessageBox.Show(this, T("Bom.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var serialBar = CreateRecordNumberBar(
            _serial,
            offset => _ = NavigateBomsAsync(offset),
            FetchTypedBomNumberAsync,
            CurrentSerialNumber);
        DockPanel.SetDock(serialBar, Dock.Top);
        root.Children.Add(serialBar);

        var statusBorder = new Border
        {
            Child = _statusBar,
            Padding = new Thickness(2, 5, 2, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        statusBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        root.Children.Add(statusBorder);

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_newButton, "Common.New");
        StyleButton(_saveButton, "Common.Save");
        StyleButton(_deleteButton, "Common.Delete");
        StyleButton(_addLineButton, "Invoice.AddLine");
        StyleButton(_removeLineButton, "Invoice.RemoveLine");
        StyleButton(_addOpButton, "Bom.AddOperation");
        StyleButton(_removeOpButton, "Bom.RemoveOperation");
        StyleButton(_explodeButton, "Bom.Explode");
        StyleButton(_refreshButton, "Common.Refresh");
        StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _addLineButton.Click += (_, _) => AddLine();
        _removeLineButton.Click += (_, _) => RemoveLine();
        _addOpButton.Click += (_, _) => AddOperation();
        _removeOpButton.Click += (_, _) => RemoveOperation();
        _explodeButton.Click += async (_, _) => await ExplodeAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _addLineButton, _removeLineButton, _addOpButton, _removeOpButton, _explodeButton, _refreshButton, _closeButton })
            bar.Children.Add(b);
        var barBorder = new Border
        {
            Child = bar,
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        barBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(barBorder, Dock.Bottom);
        root.Children.Add(barBorder);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 340 });

        ConfigureGrid(_grid, readOnly: true);
        _grid.Columns.Add(TextCol(_headers, "Bom.Col.Material", nameof(Bom.MaterialCode), 110));
        _grid.Columns.Add(TextCol(_headers, "Bom.Col.Version", nameof(Bom.Version), 60));
        _grid.Columns.Add(TextCol(_headers, "Bom.Col.OutputQty", nameof(Bom.OutputQty), 80));
        _grid.Columns.Add(TextCol(_headers, "Bom.Col.Active", nameof(Bom.IsActive), 60));
        _grid.Columns.Add(TextCol(_headers, "Bom.Col.Default", nameof(Bom.IsDefault), 60));
        _grid.Columns.Add(TextCol(_headers, "Bom.Col.StandardUnitCost", nameof(Bom.StandardUnitCost), 100));
        _grid.SelectionChanged += (_, _) => OnBomSelected();
        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        listPanel.Children.Add(_grid);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });

        var form = CreateFormGrid(2);
        AddFormField(_labels, form, 0, 0, "Bom.Col.Material", _material);
        AddFormField(_labels, form, 0, 1, "Invoice.Col.Description", _materialName);
        AddFormField(_labels, form, 1, 0, "Bom.Col.Version", _version);
        AddFormField(_labels, form, 1, 1, "Bom.Col.OutputQty", _outputQty);
        AddFormField(_labels, form, 2, 0, "MfgOrder.Unit", _outputUnit);
        AddFormField(_labels, form, 2, 1, "Vouchers.Memo", _notes);
        AddFormElement(form, 3, 0, _isActive);
        AddFormElement(form, 3, 1, _isDefault);
        _material.SelectionChanged += (_, _) => SyncMaterialName();
        _outputUnit.ItemsSource = new[] { "PCS", "KG", "G", "L", "M", "BOX" };
        _outputUnit.Text = "PCS";
        Grid.SetRow(form, 0);
        right.Children.Add(form);

        ConfigureGrid(_linesGrid, readOnly: false);
        _linesGrid.ItemsSource = _lines;
        DataGridTableBehavior.EnableTrailingBlankRow(
            _linesGrid,
            () => new BomLineVm { LineNo = _lines.Count + 1, Qty = 0m },
            item => item is BomLineVm row
                && string.IsNullOrWhiteSpace(row.ComponentCode)
                && string.IsNullOrWhiteSpace(row.ComponentName)
                && row.Qty == 0m,
            () => !_linesGrid.IsReadOnly);
        _componentNameColumn = TextCol(_lineHeaders, "Invoice.Col.Description", nameof(BomLineVm.ComponentName), 180);
        _componentCodeColumn = TextCol(_lineHeaders, "Invoice.Col.Code", nameof(BomLineVm.ComponentCode), 110, readOnly: true);
        _linesGrid.Columns.Add(_componentNameColumn);
        _linesGrid.Columns.Add(_componentCodeColumn);
        _linesGrid.Columns.Add(TextCol(_lineHeaders, "MfgOrder.Quantity", nameof(BomLineVm.QtyText), 80));
        _linesGrid.Columns.Add(TextCol(_lineHeaders, "MfgOrder.Unit", nameof(BomLineVm.Unit), 60));
        _linesGrid.Columns.Add(TextCol(_lineHeaders, "Bom.Col.ScrapPct", nameof(BomLineVm.ScrapText), 70));
        _linesGrid.Columns.Add(TextCol(_lineHeaders, "Invoice.Warehouse", nameof(BomLineVm.Warehouse), 90));
        _linesGrid.Columns.Add(TextCol(_lineHeaders, "Bom.Col.StandardUnitCost", nameof(BomLineVm.StandardCostText), 100, readOnly: true));
        _linesGrid.PreparingCellForEdit += AttachComponentSuggestions;
        _linesGrid.CellEditEnding += OnComponentCellEditEnding;
        Grid.SetRow(_linesGrid, 1);
        right.Children.Add(_linesGrid);

        // Routing steps (migration 147): step order is the row order;
        // the work center is entered by code and resolved at save
        // (MFG-1007 when unknown).
        var opsPanel = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var opsLabel = new TextBlock { Text = T("Bom.Operations"), Tag = "Bom.Operations", Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(opsLabel, Dock.Top);
        opsPanel.Children.Add(opsLabel);
        ConfigureGrid(_opsGrid, readOnly: false);
        _opsGrid.Columns.Add(TextCol(_opHeaders, "Bom.Col.Step", nameof(BomOpVm.StepNo), 50, readOnly: true));
        _opsGrid.Columns.Add(TextCol(_opHeaders, "Bom.Col.WorkCenter", nameof(BomOpVm.WorkCenterCode), 110));
        _opsGrid.Columns.Add(TextCol(_opHeaders, "Bom.Col.Operation", nameof(BomOpVm.OperationName), 170));
        _opsGrid.Columns.Add(TextCol(_opHeaders, "Bom.Col.SetupMinutes", nameof(BomOpVm.SetupText), 100));
        _opsGrid.Columns.Add(TextCol(_opHeaders, "Bom.Col.RunMinutes", nameof(BomOpVm.RunText), 110));
        _opsGrid.ItemsSource = _ops;
        opsPanel.Children.Add(_opsGrid);
        Grid.SetRow(opsPanel, 2);
        right.Children.Add(opsPanel);

        var explosionPanel = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var explodeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        explodeRow.Children.Add(new TextBlock { Text = T("Bom.ExplodeQty"), Tag = "Bom.ExplodeQty", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        _explodeQty.Width = 90;
        explodeRow.Children.Add(_explodeQty);
        DockPanel.SetDock(explodeRow, Dock.Top);
        explosionPanel.Children.Add(explodeRow);
        ConfigureGrid(_explosionGrid, readOnly: true);
        _explosionGrid.Columns.Add(TextCol(_explosionHeaders, "Invoice.Col.Code", nameof(BomRequirement.MaterialCode), 110));
        _explosionGrid.Columns.Add(TextCol(_explosionHeaders, "MfgOrder.Quantity", nameof(BomRequirement.Qty), 90));
        _explosionGrid.Columns.Add(TextCol(_explosionHeaders, "Bom.Col.BaseQty", nameof(BomRequirement.BaseQty), 90));
        _explosionGrid.Columns.Add(TextCol(_explosionHeaders, "Bom.Col.StandardUnitCost", nameof(BomRequirement.StandardUnitCost), 100));
        _explosionGrid.Columns.Add(TextCol(_explosionHeaders, "Invoice.Col.LineTotal", nameof(BomRequirement.StandardAmount), 100));
        explosionPanel.Children.Add(_explosionGrid);
        Grid.SetRow(explosionPanel, 3);
        right.Children.Add(explosionPanel);

        Grid.SetColumn(right, 1);
        content.Children.Add(right);
        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Bom.Title");
        _isActive.Content = T("Bom.Col.Active");
        _isDefault.Content = T("Bom.Col.Default");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (column, key) in _headers.Concat(_lineHeaders).Concat(_explosionHeaders).Concat(_opHeaders))
            column.Header = T(key);
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _addLineButton, _removeLineButton, _addOpButton, _removeOpButton, _explodeButton, _refreshButton, _closeButton })
            if (b.Tag is string key)
                b.Content = T(key);
        RefreshLocalizedContent(Content as DependencyObject);
    }

    private static void RefreshLocalizedContent(DependencyObject? parent)
    {
        if (parent == null) return;
        if (parent is TextBlock tb && tb.Tag is string tKey)
            tb.Text = T(tKey);
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            RefreshLocalizedContent(System.Windows.Media.VisualTreeHelper.GetChild(parent, i));
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null)
            {
                _statusBar.Text = T("Bom.ServiceUnavailable");
                return;
            }
            _materialOptions = (await _service.GetMaterialOptionsAsync(CurrentCompanyCode)).ToList();
            _material.ItemsSource = _materialOptions.Select(m => m.Code).ToList();
            var rows = await _service.GetAllAsync(CurrentCompanyCode, includeInactive: true);
            _boms.Clear();
            _boms.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _boms;
            UpdateSerial();
            _statusBar.Text = Tf("Bom.StatusLine", _boms.Count);
        }
        catch (Exception ex)
        {
            ReportFailure("Refresh", ex);
        }
    }

    private string CurrentSerialNumber()
    {
        if (_selectedId.HasValue)
        {
            var index = _boms.FindIndex(item => item.Id == _selectedId.Value);
            if (index >= 0) return (index + 1).ToString(CultureInfo.InvariantCulture);
        }
        return (_boms.Count + 1).ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateSerial() => _serial.Text = CurrentSerialNumber();

    private Task<bool> FetchTypedBomNumberAsync(string typed)
    {
        var value = typed.Trim();
        Bom? match = null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var serial))
        {
            if (serial > 0 && serial <= _boms.Count)
                match = _boms[serial - 1];
        }
        else
        {
            match = _boms.FirstOrDefault(item =>
                string.Equals(item.MaterialCode, value, StringComparison.OrdinalIgnoreCase));
        }
        if (match is null) return Task.FromResult(false);
        SelectBom(match);
        return Task.FromResult(_selectedId == match.Id);
    }

    private Task NavigateBomsAsync(int offset)
    {
        if (_boms.Count == 0) return Task.CompletedTask;
        var currentIndex = _selectedId.HasValue ? _boms.FindIndex(item => item.Id == _selectedId.Value) : _boms.Count;
        var target = ResolveSerialNavigationTarget(currentIndex, _boms.Count, offset);
        if (target >= 0 && target < _boms.Count)
            SelectBom(_boms[target]);
        else
            UpdateSerial();
        return Task.CompletedTask;
    }

    private void SelectBom(Bom bom)
    {
        _grid.SelectedItem = bom;
        _grid.ScrollIntoView(bom);
        if (_grid.SelectedItem is not Bom)
            OnBomSelected();
    }

    private void OnBomSelected()
    {
        if (_grid.SelectedItem is not Bom bom)
            return;
        _selectedId = bom.Id;
        UpdateSerial();
        _material.Text = bom.MaterialCode;
        _materialName.Text = bom.MaterialName ?? string.Empty;
        _version.Text = bom.Version.ToString(CultureInfo.InvariantCulture);
        _outputQty.Text = bom.OutputQty.ToString("0.###", CultureInfo.InvariantCulture);
        _outputUnit.Text = bom.OutputUnit;
        _isActive.IsChecked = bom.IsActive;
        _isDefault.IsChecked = bom.IsDefault;
        _notes.Text = bom.Notes ?? string.Empty;
        _lines.Clear();
        foreach (var line in bom.Lines)
            _lines.Add(BomLineVm.From(line));
        _ops.Clear();
        foreach (var operation in bom.Operations)
            _ops.Add(BomOpVm.From(operation));
        _explosionGrid.ItemsSource = null;
    }

    private void ClearEditor()
    {
        _selectedId = null;
        _grid.SelectedItem = null;
        UpdateSerial();
        _material.Text = string.Empty;
        _materialName.Text = string.Empty;
        _version.Text = "1";
        _outputQty.Text = "1";
        _outputUnit.Text = "PCS";
        _isActive.IsChecked = true;
        _isDefault.IsChecked = false;
        _notes.Text = string.Empty;
        _lines.Clear();
        AddLine();
        _ops.Clear();
        _explosionGrid.ItemsSource = null;
    }

    private void SyncMaterialName()
    {
        var code = _material.Text.Trim();
        var option = _materialOptions.FirstOrDefault(m => string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase));
        if (option is not null)
            _materialName.Text = option.Name ?? string.Empty;
    }

    private void AddLine()
    {
        _lines.Add(new BomLineVm { Qty = 1, Unit = "KG" });
        Renumber();
    }

    private void RemoveLine()
    {
        if (_linesGrid.SelectedItem is BomLineVm selected && _lines.Count > 1)
        {
            _lines.Remove(selected);
            Renumber();
        }
    }

    private void AddOperation()
    {
        _ops.Add(new BomOpVm());
        RenumberOps();
    }

    private void RemoveOperation()
    {
        if (_opsGrid.SelectedItem is BomOpVm selected)
        {
            _ops.Remove(selected);
            RenumberOps();
        }
    }

    private void RenumberOps()
    {
        for (var i = 0; i < _ops.Count; i++)
            _ops[i].StepNo = i + 1;
    }

    private void Renumber()
    {
        for (var i = 0; i < _lines.Count; i++)
            _lines[i].LineNo = i + 1;
    }

    private async Task SaveAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Bom.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Manufacturing.BomManage))
                throw new InvalidOperationException(T("Bom.PermissionDenied"));
            _linesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            _linesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            _opsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            _opsGrid.CommitEdit(DataGridEditingUnit.Row, true);
            SyncMaterialName();
            var existing = _selectedId is Guid id ? _boms.FirstOrDefault(b => b.Id == id) : null;
            var bom = existing ?? new Bom();
            bom.MaterialCode = _material.Text.Trim();
            bom.MaterialName = NullIfBlank(_materialName.Text);
            bom.Version = int.TryParse(_version.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : 1;
            bom.OutputQty = ParseDecimal(_outputQty);
            bom.OutputUnit = string.IsNullOrWhiteSpace(_outputUnit.Text) ? "PCS" : _outputUnit.Text.Trim();
            bom.IsActive = _isActive.IsChecked == true;
            bom.IsDefault = _isDefault.IsChecked == true;
            bom.Notes = NullIfBlank(_notes.Text);
            bom.Lines.Clear();
            foreach (var vm in _lines.Where(l => !string.IsNullOrWhiteSpace(l.ComponentCode)))
            {
                bom.Lines.Add(new BomLine
                {
                    BomId = bom.Id,
                    ComponentCode = vm.ComponentCode.Trim(),
                    ComponentName = NullIfBlank(vm.ComponentName),
                    Qty = vm.Qty,
                    UnitCode = NullIfBlank(vm.Unit),
                    ScrapPct = vm.ScrapPct,
                    WarehouseCode = NullIfBlank(vm.Warehouse),
                    StandardUnitCost = vm.StandardUnitCost
                });
            }
            bom.Operations.Clear();
            foreach (var vm in _ops.Where(o => !string.IsNullOrWhiteSpace(o.OperationName) || !string.IsNullOrWhiteSpace(o.WorkCenterCode)))
            {
                bom.Operations.Add(new BomOperation
                {
                    BomId = bom.Id,
                    StepNo = vm.StepNo,
                    WorkCenterCode = vm.WorkCenterCode.Trim(),
                    OperationName = vm.OperationName.Trim(),
                    SetupMinutes = vm.SetupMinutes,
                    RunMinutesPerUnit = vm.RunMinutes
                });
            }
            await _service.SaveAsync(CurrentCompanyCode, bom, CurrentUserId);
            _selectedId = bom.Id;
            _statusBar.Text = T("Bom.Saved");
            await RefreshAsync();
            _grid.SelectedItem = _boms.FirstOrDefault(b => b.Id == bom.Id);
        }
        catch (Exception ex)
        {
            ReportFailure("Save", ex);
        }
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (_service is null || _selectedId is not Guid id)
                throw new InvalidOperationException(T("Bom.SelectFirst"));
            if (!AppHost.Permissions.Has(PermCat.Manufacturing.BomManage))
                throw new InvalidOperationException(T("Bom.PermissionDenied"));
            if (!AskConfirm("Bom.ConfirmDelete")) return;
            await _service.DeleteAsync(CurrentCompanyCode, id, CurrentUserId);
            ClearEditor();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportFailure("Delete", ex);
        }
    }

    private async Task ExplodeAsync()
    {
        try
        {
            if (_service is null || _selectedId is not Guid id)
                throw new InvalidOperationException(T("Bom.SelectFirst"));
            var qty = ParseDecimal(_explodeQty);
            if (qty <= 0)
                throw new InvalidOperationException(T("Bom.ExplodeQtyInvalid"));
            var explosion = await _service.ExplodeAsync(CurrentCompanyCode, id, qty);
            _explosionGrid.ItemsSource = explosion.Requirements;
            _statusBar.Text = Tf("Bom.ExplosionLine", explosion.Requirements.Count, explosion.TotalStandardCost);
        }
        catch (Exception ex)
        {
            ReportFailure("Explode", ex);
        }
    }

    private void ReportFailure(string operation, Exception exception)
    {
        AppHost.Errors.Report(exception is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed,
            exception, $"BomWin.{operation}");
        MessageBox.Show(this, exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static decimal ParseDecimal(TextBox box)
        => decimal.TryParse(box.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ||
           decimal.TryParse(box.Text, NumberStyles.Any, CultureInfo.CurrentCulture, out v) ? v : 0m;

    private static void ConfigureGrid(DataGrid grid, bool readOnly)
    {
        GridEngine.ApplyStandard(grid);
        grid.CanUserAddRows = false;
        grid.CanUserDeleteRows = false;
        grid.IsReadOnly = readOnly;
        grid.CanUserSortColumns = true;
        grid.CanUserReorderColumns = true;
        grid.CanUserResizeColumns = true;
        grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
    }

    private static DataGridTextColumn TextCol(List<(DataGridColumn Column, string Key)> headers, string key, string path, double width, bool readOnly = false)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(width),
            IsReadOnly = readOnly
        };
        headers.Add((column, key));
        return column;
    }

    private void AttachComponentSuggestions(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (!ReferenceEquals(e.Column, _componentNameColumn)
            || e.EditingElement is not TextBox editor
            || e.Row.Item is not BomLineVm line)
            return;

        _componentSuggest?.Detach();
        _componentSuggest = new LookupSuggest<MfgMaterialOption>(
            editor,
            query => Task.FromResult<IReadOnlyList<MfgMaterialOption>>(
                _materialOptions
                    .Where(option =>
                        (option.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                        || option.Code.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(option => option.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Take(8)
                    .ToList()),
            option => $"{option.Name ?? option.Code}  |  {option.Code}",
            option => ApplyComponent(line, option, editor));
    }

    private void OnComponentCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit
            || !ReferenceEquals(e.Column, _componentNameColumn)
            || e.Row.Item is not BomLineVm line)
            return;

        ResolveComponentName(line);
    }

    private void ResolveComponentName(BomLineVm line)
    {
        var query = line.ComponentName.Trim();
        if (query.Length == 0)
            return;

        var matches = _materialOptions.Where(option =>
            string.Equals(option.Code, query, StringComparison.OrdinalIgnoreCase)
            || string.Equals(option.Name, query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
        {
            matches = _materialOptions.Where(option =>
                (option.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || option.Code.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (matches.Count == 1)
        {
            ApplyComponent(line, matches[0], null);
            return;
        }

        var picked = SerWin.PickMaterials(this, query);
        if (picked.Count > 0)
        {
            var material = picked[0];
            ApplyComponent(line, new MfgMaterialOption(
                material.Code, material.Name, material.DefaultUnit, material.AvgCost, material.Id), null);
        }
    }

    private static void ApplyComponent(BomLineVm line, MfgMaterialOption material, TextBox? editor)
    {
        line.ComponentCode = material.Code;
        line.ComponentName = material.Name ?? material.Code;
        line.Unit = string.IsNullOrWhiteSpace(material.BaseUnit) ? "PCS" : material.BaseUnit;
        if (line.Qty <= 0m)
            line.Qty = 1m;
        line.StandardUnitCost = material.CurrentCost;
        if (editor is not null)
        {
            editor.Text = line.ComponentName;
            editor.CaretIndex = editor.Text.Length;
        }
    }


    private static void StyleButton(Button button, string key)
    {
        button.Tag = key;
        button.MinWidth = VisuId.ButtonMinWidth;
        button.MinHeight = VisuId.ControlHeight;
        button.Margin = new Thickness(8, 0, 0, 0);
        button.Padding = new Thickness(14, 0, 14, 0);
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class BomLineVm : INotifyPropertyChanged
    {
        private int _lineNo;
        private string _componentCode = "", _componentName = "", _unit = "";
        private string _warehouse = "";
        private decimal _qty = 1, _scrap, _stdCost;

        public static BomLineVm From(BomLine line) => new()
        {
            LineNo = line.LineNo,
            ComponentCode = line.ComponentCode,
            ComponentName = line.ComponentName ?? string.Empty,
            Qty = line.Qty,
            Unit = line.UnitCode ?? string.Empty,
            ScrapPct = line.ScrapPct,
            Warehouse = line.WarehouseCode ?? string.Empty,
            StandardUnitCost = line.StandardUnitCost
        };

        public int LineNo { get => _lineNo; set { _lineNo = value; OnChanged(); } }
        public string ComponentCode { get => _componentCode; set { _componentCode = value; OnChanged(); } }
        public string ComponentName { get => _componentName; set { _componentName = value; OnChanged(); } }
        public string Unit { get => _unit; set { _unit = value; OnChanged(); } }
        public string Warehouse { get => _warehouse; set { _warehouse = value; OnChanged(); } }
        public decimal Qty { get => _qty; set { _qty = value; OnChanged(nameof(QtyText)); } }
        public decimal ScrapPct { get => _scrap; set { _scrap = value; OnChanged(nameof(ScrapText)); } }
        public decimal StandardUnitCost { get => _stdCost; set { _stdCost = value; OnChanged(nameof(StandardCostText)); } }

        public string QtyText
        {
            get => _qty.ToString("0.###", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) Qty = v; }
        }
        public string ScrapText
        {
            get => _scrap.ToString("0.##", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) ScrapPct = v; }
        }
        public string StandardCostText => _stdCost.ToString("0.####", CultureInfo.InvariantCulture);

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class BomOpVm : INotifyPropertyChanged
    {
        private int _stepNo;
        private string _workCenterCode = "", _operationName = "";
        private decimal _setup, _run;

        public static BomOpVm From(BomOperation operation) => new()
        {
            StepNo = operation.StepNo,
            WorkCenterCode = operation.WorkCenterCode,
            OperationName = operation.OperationName,
            SetupMinutes = operation.SetupMinutes,
            RunMinutes = operation.RunMinutesPerUnit
        };

        public int StepNo { get => _stepNo; set { _stepNo = value; OnChanged(); } }
        public string WorkCenterCode { get => _workCenterCode; set { _workCenterCode = value; OnChanged(); } }
        public string OperationName { get => _operationName; set { _operationName = value; OnChanged(); } }
        public decimal SetupMinutes { get => _setup; set { _setup = value; OnChanged(nameof(SetupText)); } }
        public decimal RunMinutes { get => _run; set { _run = value; OnChanged(nameof(RunText)); } }

        public string SetupText
        {
            get => _setup.ToString("0.##", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) SetupMinutes = v; }
        }
        public string RunText
        {
            get => _run.ToString("0.##", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) RunMinutes = v; }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
