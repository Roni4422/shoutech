using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// End-of-service / final settlement (P1, migration 173): list + card
/// on the HR master pattern. Creating a draft computes EOS from the
/// company-configured tiers in payroll settings (default is a common
/// pattern, not legal advice) plus unused paid leave and unpaid final
/// salary, less outstanding loans/advances in full. Posting (separate
/// HR.SETTLEMENT.POST permission) writes the GL journal, settles the
/// loans, consumes encashed leave and terminates the employee;
/// reversing restores all of it. A posted settlement is never edited.
/// </summary>
public sealed class HrEosWin : BaseWin
{
    protected override string? ScheduleTintName => "Fern";

    private readonly HrService? _service;
    private readonly List<HrFinalSettlement> _rows = new();
    private readonly List<HrEmployee> _employees = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly TextBlock _statusBar = new();
    private readonly TextBox _settlementNo = new();
    private readonly ComboBox _employee = new();
    private readonly DatePicker _termination = new();
    private readonly TextBox _reason = new();
    private readonly TextBox _factor = new() { Text = "100" };
    private readonly TextBox _otherEarnings = new() { Text = "0" };
    private readonly TextBox _otherDeductions = new() { Text = "0" };
    private readonly TextBox _otherDeductionAccount = new();
    private readonly TextBox _notes = new();
    private readonly Button _newButton = new();
    private readonly Button _createButton = new();
    private readonly Button _postButton = new();
    private readonly Button _reverseButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();
    private Guid? _selectedId;

    public HrEosWin()
    {
        _service = AppHost.Hr;
        Width = 1180; Height = 620; MinWidth = 680; MinHeight = 380;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Hr.SettlementView))
        {
            MessageBox.Show(this, T("Hr.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(HrWinUtil.StatusBar(_statusBar));
        HrWinUtil.StyleButton(_newButton, "Common.New");
        HrWinUtil.StyleButton(_createButton, "Hr.CreateDraft");
        HrWinUtil.StyleButton(_postButton, "Hr.Post");
        HrWinUtil.StyleButton(_reverseButton, "Hr.Reverse");
        HrWinUtil.StyleButton(_deleteButton, "Hr.DeleteDraft");
        HrWinUtil.StyleButton(_refreshButton, "Common.Refresh");
        HrWinUtil.StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _createButton.Click += async (_, _) => await CreateAsync();
        _postButton.Click += async (_, _) => await PostAsync();
        _reverseButton.Click += async (_, _) => await ReverseAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(HrWinUtil.BottomBar(
            _newButton, _createButton, _postButton, _reverseButton,
            _deleteButton, _refreshButton, _closeButton));

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 320 });
        HrWinUtil.ConfigureGrid(_grid);
        _grid.Columns.Add(TextCol("Hr.SettlementNo", nameof(HrFinalSettlement.SettlementNo), 100));
        _grid.Columns.Add(TextCol("Hr.Col.Employee", nameof(HrFinalSettlement.EmployeeName), 160));
        _grid.Columns.Add(TextCol("Hr.TerminationDate", nameof(HrFinalSettlement.TerminationDate), 95));
        _grid.Columns.Add(TextCol("Hr.ServiceYears", nameof(HrFinalSettlement.ServiceYears), 80));
        _grid.Columns.Add(TextCol("Hr.EosAmount", nameof(HrFinalSettlement.EosAmount), 95));
        _grid.Columns.Add(TextCol("Hr.LeaveEncashment", nameof(HrFinalSettlement.LeaveAmount), 95));
        _grid.Columns.Add(TextCol("Hr.UnpaidSalary", nameof(HrFinalSettlement.UnpaidSalaryAmount), 95));
        _grid.Columns.Add(TextCol("Hr.LoanDeductions", nameof(HrFinalSettlement.LoanDeductions), 95));
        _grid.Columns.Add(TextCol("Hr.NetSettlement", nameof(HrFinalSettlement.NetAmount), 100));
        _grid.Columns.Add(TextCol("Hr.Col.Status", nameof(HrFinalSettlement.Status), 85));
        _grid.SelectionChanged += (_, _) => OnSelected();
        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        listPanel.Children.Add(_grid);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        var form = CreateFormGrid(1);
        AddFormField(_labels, form, 0, 0, "Hr.SettlementNo", _settlementNo);
        F2Ui.OnEnter(_settlementNo, () => F2Ui.JumpToMatch(_grid, _rows, _settlementNo.Text,
            r => $"{r.SettlementNo} {r.EmployeeName}"));
        AddFormField(_labels, form, 1, 0, "Hr.Employee", _employee);
        AddFormField(_labels, form, 2, 0, "Hr.TerminationDate", _termination);
        AddFormField(_labels, form, 3, 0, "Hr.TerminationReason", _reason);
        AddFormField(_labels, form, 4, 0, "Hr.EosFactor", _factor);
        AddFormField(_labels, form, 5, 0, "Hr.OtherEarnings", _otherEarnings);
        AddFormField(_labels, form, 6, 0, "Hr.OtherDeductions", _otherDeductions);
        AddFormField(_labels, form, 7, 0, "Hr.OtherDeductionAccount", _otherDeductionAccount);
        AddFormField(_labels, form, 8, 0, "Hr.Notes", _notes);
        _employee.DisplayMemberPath = nameof(HrEmployee.DisplayName);
        _termination.SelectedDate = AppClock.Today;
        _notes.TextWrapping = TextWrapping.Wrap;
        _notes.MinHeight = 44;
        var formScroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(formScroll, 1);
        content.Children.Add(formScroll);
        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Hr.SettlementTitle");
        foreach (var (label, key) in _labels) label.Text = T(key);
        foreach (var (column, key) in _headers) column.Header = T(key);
        foreach (var b in new[] { _newButton, _createButton, _postButton, _reverseButton, _deleteButton, _refreshButton, _closeButton })
            if (b.Tag is string key) b.Content = T(key);
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null) { _statusBar.Text = T("Hr.ServiceUnavailable"); return; }
            var rows = await _service.GetSettlementsAsync(CurrentCompanyCode);
            _rows.Clear(); _rows.AddRange(rows);
            _grid.ItemsSource = null; _grid.ItemsSource = _rows;
            var employees = await _service.GetEmployeesAsync(CurrentCompanyCode);
            _employees.Clear(); _employees.AddRange(employees);
            _employee.ItemsSource = null; _employee.ItemsSource = _employees;
            _statusBar.Text = Tf("Hr.StatusLine", _rows.Count);
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrEosWin.RefreshAsync"); }
    }

    private void OnSelected()
    {
        if (_grid.SelectedItem is not HrFinalSettlement row) return;
        _selectedId = row.Id;
        _settlementNo.Text = row.SettlementNo;
        _employee.SelectedItem = _employees.FirstOrDefault(e => e.Id == row.EmployeeId);
        _termination.SelectedDate = ParseDate(row.TerminationDate);
        _reason.Text = row.TerminationReason ?? string.Empty;
        _factor.Text = row.EosFactorPercent.ToString(CultureInfo.InvariantCulture);
        _otherEarnings.Text = row.OtherEarnings.ToString("0.00", CultureInfo.InvariantCulture);
        _otherDeductions.Text = row.OtherDeductions.ToString("0.00", CultureInfo.InvariantCulture);
        _otherDeductionAccount.Text = row.OtherDeductionAccount ?? string.Empty;
        _notes.Text = row.Notes ?? string.Empty;
        _statusBar.Text = Tf("Hr.SettlementStatusLine", row.Status,
            row.EosAmount.ToString("0.00", CultureInfo.InvariantCulture),
            row.LeaveAmount.ToString("0.00", CultureInfo.InvariantCulture),
            row.UnpaidSalaryAmount.ToString("0.00", CultureInfo.InvariantCulture),
            row.LoanDeductions.ToString("0.00", CultureInfo.InvariantCulture),
            row.NetAmount.ToString("0.00", CultureInfo.InvariantCulture),
            row.JournalDocNo ?? string.Empty);
    }

    private void ClearEditor()
    {
        _selectedId = null; _grid.SelectedItem = null;
        _settlementNo.Text = string.Empty;
        _employee.SelectedItem = null;
        _termination.SelectedDate = AppClock.Today;
        _reason.Text = string.Empty;
        _factor.Text = "100";
        _otherEarnings.Text = "0";
        _otherDeductions.Text = "0";
        _otherDeductionAccount.Text = string.Empty;
        _notes.Text = string.Empty;
    }

    private async Task CreateAsync()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Hr.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Hr.SettlementEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            if (_employee.SelectedItem is not HrEmployee employee)
                throw new InvalidOperationException(T("Hr.SelectEmployee"));
            var settlement = await _service.CreateSettlementAsync(CurrentCompanyCode, new HrFinalSettlement
            {
                SettlementNo = _settlementNo.Text.Trim(),
                EmployeeId = employee.Id,
                TerminationDate = _termination.SelectedDate is DateTime date
                    ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty,
                TerminationReason = HrWinUtil.NullIfBlank(_reason.Text),
                EosFactorPercent = ParseDecimal(_factor.Text),
                OtherEarnings = ParseDecimal(_otherEarnings.Text),
                OtherDeductions = ParseDecimal(_otherDeductions.Text),
                OtherDeductionAccount = HrWinUtil.NullIfBlank(_otherDeductionAccount.Text),
                Notes = HrWinUtil.NullIfBlank(_notes.Text)
            }, CurrentUserId);
            _selectedId = settlement.Id;
            await RefreshAsync();
            _grid.SelectedItem = _rows.FirstOrDefault(r => r.Id == settlement.Id);
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrEosWin.CreateAsync"); }
    }

    private async Task PostAsync()
    {
        try
        {
            if (_service is null || _selectedId is not Guid id)
                throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Hr.SettlementPost)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            var doc = await _service.PostSettlementAsync(CurrentCompanyCode, id, CurrentUserId);
            _statusBar.Text = Tf("Hr.PostedLine", doc);
            await RefreshAsync();
            F2Ui.SelectRow(_grid, _rows.FirstOrDefault(r => r.Id == id));
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrEosWin.PostAsync"); }
    }

    private async Task ReverseAsync()
    {
        try
        {
            if (_service is null || _selectedId is not Guid id)
                throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Hr.SettlementPost)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            var doc = await _service.ReverseSettlementAsync(CurrentCompanyCode, id, CurrentUserId);
            _statusBar.Text = Tf("Hr.ReversedLine", doc);
            await RefreshAsync();
            F2Ui.SelectRow(_grid, _rows.FirstOrDefault(r => r.Id == id));
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrEosWin.ReverseAsync"); }
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (_service is null || _selectedId is not Guid id)
                throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Hr.SettlementEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            await _service.DeleteDraftSettlementAsync(CurrentCompanyCode, id, CurrentUserId);
            ClearEditor();
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrEosWin.DeleteAsync"); }
    }

    private DataGridTextColumn TextCol(string key, string path, double width)
    {
        var column = new DataGridTextColumn { Binding = new Binding(path), Width = new DataGridLength(width) };
        _headers.Add((column, key));
        return column;
    }

    private static decimal ParseDecimal(string text)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0m;

    private static DateTime? ParseDate(string value)
        => DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;
}
