using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Interaction;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views
{

/// <summary>
/// Work centers master (migration 147): the machines / benches /
/// cells BOM routing steps run on, each with the hourly rate that
/// prices recorded job-card time into manufacturing cost. List +
/// editor at the app standard; full persistence through
/// MfgOpsService; every failure is reported through AppHost.Errors
/// with its catalog code.
/// </summary>
public sealed class WcWin : BaseWin
{
    protected override string? ScheduleTintName => "Fern";

    private readonly MfgOpsService? _service;
    private readonly List<WorkCenter> _centers = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly TextBlock _statusBar = new();
    private readonly TextBox _serial = new();
    private readonly TextBox _code = new();
    private readonly TextBox _name = new();
    private readonly TextBox _rate = new() { Text = "0" };
    private readonly TextBox _notes = new();
    private readonly Button _newButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private Guid? _selectedId;

    public WcWin()
    {
        _service = AppHost.MfgOps;
        Width = 820;
        Height = 460;
        MinWidth = 560;
        MinHeight = 320;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.WorkCenterView))
        {
            MessageBox.Show(this, T("MfgOps.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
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
            offset => _ = NavigateCentersAsync(offset),
            FetchTypedCenterNumberAsync,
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
        StyleButton(_refreshButton, "Common.Refresh");
        StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _refreshButton, _closeButton })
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
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 280 });

        ConfigureGrid(_grid, readOnly: true);
        _grid.Columns.Add(TextCol(_headers, "MfgOps.Code", nameof(WorkCenter.Code), 110));
        _grid.Columns.Add(TextCol(_headers, "MfgOps.Name", nameof(WorkCenter.Name), 190));
        _grid.Columns.Add(TextCol(_headers, "MfgOps.HourlyRate", nameof(WorkCenter.HourlyRate), 110));
        _grid.SelectionChanged += (_, _) => OnSelected();
        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        listPanel.Children.Add(_grid);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        var form = CreateFormGrid(1);
        AddFormField(_labels, form, 0, 0, "MfgOps.Code", _code);
        AddFormField(_labels, form, 1, 0, "MfgOps.Name", _name);
        AddFormField(_labels, form, 2, 0, "MfgOps.HourlyRate", _rate);
        AddFormField(_labels, form, 3, 0, "Vouchers.Memo", _notes);
        Grid.SetColumn(form, 1);
        content.Children.Add(form);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("MfgOps.Title");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _refreshButton, _closeButton })
            if (b.Tag is string key)
                b.Content = T(key);
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null)
            {
                _statusBar.Text = T("MfgOps.ServiceUnavailable");
                return;
            }
            var rows = await _service.GetWorkCentersAsync(CurrentCompanyCode);
            _centers.Clear();
            _centers.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _centers;
            UpdateSerial();
            _statusBar.Text = Tf("MfgOps.StatusLine", _centers.Count);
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
            var index = _centers.FindIndex(item => item.Id == _selectedId.Value);
            if (index >= 0) return (index + 1).ToString(CultureInfo.InvariantCulture);
        }
        return (_centers.Count + 1).ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateSerial() => _serial.Text = CurrentSerialNumber();

    private Task<bool> FetchTypedCenterNumberAsync(string typed)
    {
        var value = typed.Trim();
        WorkCenter? center = null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var serial))
        {
            if (serial > 0 && serial <= _centers.Count)
                center = _centers[serial - 1];
        }
        else
        {
            center = _centers.FirstOrDefault(item =>
                string.Equals(item.Code, value, StringComparison.OrdinalIgnoreCase));
        }
        if (center is null) return Task.FromResult(false);
        SelectCenter(center);
        return Task.FromResult(_selectedId == center.Id);
    }

    private Task NavigateCentersAsync(int offset)
    {
        if (_centers.Count == 0) return Task.CompletedTask;
        var currentIndex = _selectedId.HasValue ? _centers.FindIndex(item => item.Id == _selectedId.Value) : _centers.Count;
        var target = ResolveSerialNavigationTarget(currentIndex, _centers.Count, offset);
        if (target >= 0 && target < _centers.Count)
            SelectCenter(_centers[target]);
        else
            UpdateSerial();
        return Task.CompletedTask;
    }

    private void SelectCenter(WorkCenter center)
    {
        var alreadySelected = _selectedId == center.Id;
        _grid.SelectedItem = center;
        _grid.ScrollIntoView(center);
        if (alreadySelected)
            OnSelected();
    }

    private void OnSelected()
    {
        if (_grid.SelectedItem is not WorkCenter center)
            return;
        _selectedId = center.Id;
        UpdateSerial();
        _code.Text = center.Code;
        _name.Text = center.Name;
        _rate.Text = center.HourlyRate.ToString("0.####", CultureInfo.InvariantCulture);
        _notes.Text = center.Notes ?? string.Empty;
    }

    private void ClearEditor()
    {
        _selectedId = null;
        _grid.SelectedItem = null;
        UpdateSerial();
        _code.Text = string.Empty;
        _name.Text = string.Empty;
        _rate.Text = "0";
        _notes.Text = string.Empty;
    }

    private async Task SaveAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("MfgOps.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Manufacturing.WorkCenterManage))
                throw new InvalidOperationException(T("MfgOps.PermissionDenied"));
            var center = _selectedId is Guid id
                ? _centers.FirstOrDefault(c => c.Id == id) ?? new WorkCenter()
                : new WorkCenter();
            center.Code = _code.Text.Trim();
            center.Name = _name.Text.Trim();
            center.HourlyRate = ParseDecimal(_rate);
            center.Notes = NullIfBlank(_notes.Text);
            await _service.SaveWorkCenterAsync(CurrentCompanyCode, center, CurrentUserId);
            _selectedId = center.Id;
            _statusBar.Text = T("MfgOps.Saved");
            await RefreshAsync();
            _grid.SelectedItem = _centers.FirstOrDefault(c => c.Id == center.Id);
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
                throw new InvalidOperationException(T("MfgOps.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Manufacturing.WorkCenterManage))
                throw new InvalidOperationException(T("MfgOps.PermissionDenied"));
            if (!AskConfirm("MfgOps.ConfirmDelete")) return;
            await _service.DeleteWorkCenterAsync(CurrentCompanyCode, id, CurrentUserId);
            ClearEditor();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportFailure("Delete", ex);
        }
    }

    private void ReportFailure(string operation, Exception exception)
    {
        AppHost.Errors.Report(exception is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed,
            exception, $"WcWin.{operation}");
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

    private static DataGridTextColumn TextCol(List<(DataGridColumn Column, string Key)> headers, string key, string path, double width)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(width)
        };
        headers.Add((column, key));
        return column;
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
}

/// <summary>
/// Job cards execution window (migration 147): pick a confirmed /
/// in-process manufacturing order, see its routing steps as job
/// cards, start a step, record time (priced into WIP at the work
/// center's rate), and complete it with finished + scrap quantities.
/// Sequence discipline and stage discipline are enforced by the
/// service/repository (MFG-1008 / MFG-1009 / MFG-1010).
/// </summary>
public sealed class JobCardWin : BaseWin
{
    protected override string? ScheduleTintName => "Fern";

    private readonly MfgOpsService? _service;
    private readonly List<MfgOrder> _orders = new();
    private readonly List<JobCard> _cards = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly ComboBox _order = new();
    private readonly DataGrid _grid = new();
    private readonly TextBlock _statusBar = new();
    private readonly TextBox _employee = new();
    private readonly TextBox _minutes = new() { Text = "0" };
    private readonly TextBox _completedQty = new() { Text = "0" };
    private readonly TextBox _scrapQty = new() { Text = "0" };
    private readonly Button _generateButton = new();
    private readonly Button _startButton = new();
    private readonly Button _timeButton = new();
    private readonly Button _completeButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    public JobCardWin()
    {
        _service = AppHost.MfgOps;
        Width = 980;
        Height = 560;
        MinWidth = 640;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.JobCardView))
        {
            MessageBox.Show(this, T("MfgOps.JobPermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshOrdersAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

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
        StyleButton(_generateButton, "MfgOps.Generate");
        StyleButton(_startButton, "MfgOps.Start");
        StyleButton(_timeButton, "MfgOps.RecordTime");
        StyleButton(_completeButton, "MfgOps.Complete");
        StyleButton(_refreshButton, "Common.Refresh");
        StyleButton(_closeButton, "Common.Close");
        _generateButton.Click += async (_, _) => await GenerateAsync();
        _startButton.Click += async (_, _) => await StartAsync();
        _timeButton.Click += async (_, _) => await RecordTimeAsync();
        _completeButton.Click += async (_, _) => await CompleteAsync();
        _refreshButton.Click += async (_, _) => await RefreshOrdersAsync();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _generateButton, _startButton, _timeButton, _completeButton, _refreshButton, _closeButton })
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
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var form = CreateFormGrid(2);
        AddFormField(_labels, form, 0, 0, "MfgOps.Order", _order, spanPairs: 2);
        _order.SelectionChanged += async (_, _) => await RefreshCardsAsync();
        Grid.SetRow(form, 0);
        content.Children.Add(form);

        ConfigureGrid(_grid, readOnly: true);
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.Step", nameof(JobCard.StepNo), 60));
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.WorkCenter", nameof(JobCard.WorkCenterCode), 110));
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.Operation", nameof(JobCard.OperationName), 180));
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.PlannedQty", nameof(JobCard.PlannedQty), 100));
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.CompletedQty", nameof(JobCard.CompletedQty), 110));
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.ScrapQty", nameof(JobCard.ScrapQty), 90));
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.PlannedMinutes", nameof(JobCard.PlannedMinutes), 120));
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.ActualMinutes", nameof(JobCard.ActualMinutes), 120));
        _grid.Columns.Add(TextCol(_headers, "Reports.Col.OperationCost", nameof(JobCard.OperationCost), 120));
        _grid.Columns.Add(TextCol(_headers, "Vouchers.Status", nameof(JobCard.Status), 110));
        Grid.SetRow(_grid, 1);
        content.Children.Add(_grid);

        var entry = CreateFormGrid(2);
        AddFormField(_labels, entry, 0, 0, "MfgOps.Employee", _employee);
        AddFormField(_labels, entry, 0, 1, "MfgOps.Minutes", _minutes);
        AddFormField(_labels, entry, 1, 0, "Reports.Col.CompletedQty", _completedQty);
        AddFormField(_labels, entry, 1, 1, "Reports.Col.ScrapQty", _scrapQty);
        Grid.SetRow(entry, 2);
        content.Children.Add(entry);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("MfgOps.JobTitle");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[] { _generateButton, _startButton, _timeButton, _completeButton, _refreshButton, _closeButton })
            if (b.Tag is string key)
                b.Content = T(key);
    }

    private MfgOrder? SelectedOrder => _order.SelectedItem as MfgOrder;
    private JobCard? SelectedCard => _grid.SelectedItem as JobCard;

    private async Task RefreshOrdersAsync()
    {
        try
        {
            if (_service is null)
            {
                _statusBar.Text = T("MfgOps.ServiceUnavailable");
                return;
            }
            var selectedId = SelectedOrder?.Id;
            var rows = await _service.GetJobCardOrdersAsync(CurrentCompanyCode);
            _orders.Clear();
            _orders.AddRange(rows);
            _order.ItemsSource = null;
            _order.ItemsSource = _orders;
            _order.DisplayMemberPath = nameof(MfgOrder.DocNo);
            _order.SelectedItem = _orders.FirstOrDefault(o => o.Id == selectedId) ?? _orders.FirstOrDefault();
            await RefreshCardsAsync();
        }
        catch (Exception ex)
        {
            ReportFailure("RefreshOrders", ex);
        }
    }

    private async Task RefreshCardsAsync()
    {
        try
        {
            if (_service is null || SelectedOrder is not { } order)
            {
                _cards.Clear();
                _grid.ItemsSource = null;
                return;
            }
            var rows = await _service.GetJobCardsAsync(CurrentCompanyCode, order.Id);
            _cards.Clear();
            _cards.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _cards;
            _statusBar.Text = _cards.Count == 0 ? T("MfgOps.NoCards") : Tf("MfgOps.CardsLine", _cards.Count);
        }
        catch (Exception ex)
        {
            ReportFailure("RefreshCards", ex);
        }
    }

    private async Task GenerateAsync()
    {
        try
        {
            if (_service is null || SelectedOrder is not { } order)
                throw new InvalidOperationException(T("MfgOps.SelectOrder"));
            RequireExecute();
            await _service.GenerateJobCardsAsync(CurrentCompanyCode, order.Id, CurrentUserId);
            await RefreshCardsAsync();
        }
        catch (Exception ex)
        {
            ReportFailure("Generate", ex);
        }
    }

    private async Task StartAsync()
    {
        try
        {
            if (_service is null || SelectedCard is not { } card)
                throw new InvalidOperationException(T("MfgOps.SelectCard"));
            RequireExecute();
            await _service.StartJobCardAsync(CurrentCompanyCode, card.Id, CurrentUserId);
            _statusBar.Text = T("MfgOps.Started");
            await RefreshCardsAsync();
        }
        catch (Exception ex)
        {
            ReportFailure("Start", ex);
        }
    }

    private async Task RecordTimeAsync()
    {
        try
        {
            if (_service is null || SelectedCard is not { } card)
                throw new InvalidOperationException(T("MfgOps.SelectCard"));
            RequireExecute();
            var minutes = ParseDecimal(_minutes);
            if (minutes <= 0)
                throw new InvalidOperationException(T("MfgOps.MinutesInvalid"));
            var result = await _service.RecordTimeAsync(CurrentCompanyCode, card.Id, minutes,
                NullIfBlank(_employee.Text), null, CurrentUserId);
            _statusBar.Text = Tf("MfgOps.TimeRecorded", result.CostAmount);
            await RefreshCardsAsync();
        }
        catch (Exception ex)
        {
            ReportFailure("RecordTime", ex);
        }
    }

    private async Task CompleteAsync()
    {
        try
        {
            if (_service is null || SelectedCard is not { } card)
                throw new InvalidOperationException(T("MfgOps.SelectCard"));
            RequireExecute();
            var completed = ParseDecimal(_completedQty);
            var scrap = ParseDecimal(_scrapQty);
            if (completed < 0 || scrap < 0)
                throw new InvalidOperationException(T("MfgOps.QtyInvalid"));
            await _service.CompleteJobCardAsync(CurrentCompanyCode, card.Id, completed, scrap, CurrentUserId);
            _statusBar.Text = T("MfgOps.Completed");
            await RefreshCardsAsync();
        }
        catch (Exception ex)
        {
            ReportFailure("Complete", ex);
        }
    }

    private static void RequireExecute()
    {
        if (!AppHost.Permissions.Has(PermCat.Manufacturing.JobCardExecute))
            throw new InvalidOperationException(T("MfgOps.JobPermissionDenied"));
    }

    private void ReportFailure(string operation, Exception exception)
    {
        AppHost.Errors.Report(exception is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed,
            exception, $"JobCardWin.{operation}");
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

    private static DataGridTextColumn TextCol(List<(DataGridColumn Column, string Key)> headers, string key, string path, double width)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = new DataGridLength(width)
        };
        headers.Add((column, key));
        return column;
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
}

}

namespace ShouTech.App.Views.Reports
{
/// <summary>
/// Manufacturing operations report (migration 147): one row per job
/// card with planned vs actual minutes and operation cost, totals
/// through the central report base (print/export from the grid).
/// </summary>
public sealed class MfgOpsRptWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Manufacturing.OperationsReport",
        TitleTextKey = "Reports.MfgOperations",
        Columns = new RptCol[]
        {
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 130 },
            new() { Key = "Step", HeaderTextKey = "Reports.Col.Step", Type = RptColType.Text, Width = 70 },
            new() { Key = "WorkCenter", HeaderTextKey = "Reports.Col.WorkCenter", Type = RptColType.Text, Width = 130 },
            new() { Key = "Operation", HeaderTextKey = "Reports.Col.Operation", Type = RptColType.Text, Width = 180 },
            new() { Key = "PlannedQty", HeaderTextKey = "Reports.Col.PlannedQty", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "CompletedQty", HeaderTextKey = "Reports.Col.CompletedQty", Type = RptColType.FractionalNumber, Width = 120, Format = "N3" },
            new() { Key = "ScrapQty", HeaderTextKey = "Reports.Col.ScrapQty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "PlannedMinutes", HeaderTextKey = "Reports.Col.PlannedMinutes", Type = RptColType.FractionalNumber, Width = 130, Format = "N2" },
            new() { Key = "ActualMinutes", HeaderTextKey = "Reports.Col.ActualMinutes", Type = RptColType.FractionalNumber, Width = 130, Format = "N2" },
            new() { Key = "MinutesVariance", HeaderTextKey = "Reports.Col.MinutesVariance", Type = RptColType.FractionalNumber, Width = 130, Format = "N2" },
            new() { Key = "OperationCost", HeaderTextKey = "Reports.Col.OperationCost", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 110 },
        },
        Filters = Array.Empty<RptFlt>()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var raw = await RptQuery.MfgOperationsAsync(ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemCode")
        };
    }
}
}
