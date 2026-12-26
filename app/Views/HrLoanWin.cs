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

namespace ShouTech.App.Views;

/// <summary>
/// Employee loans / advances (stage 7, migration 152): list + card on
/// the HR master pattern. Disbursing posts Dr receivable / Cr payment
/// account through the repository in one transaction; recovery then
/// happens automatically as a LOAN_RECOVERY system line on generated
/// payslips. A disbursed loan is a document — it is not edited here;
/// cancelling (before any recovery) reverses its journal.
/// </summary>
public sealed class HrLoanWin : BaseWin
{
    protected override string? ScheduleTintName => "Fern";

    private readonly HrService? _service;
    private readonly List<HrEmployeeLoan> _rows = new();
    private readonly List<HrEmployee> _employees = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly TextBlock _statusBar = new();
    private readonly TextBox _serial = new();
    private readonly TextBox _loanNo = new();
    private readonly ComboBox _employee = new();
    private readonly ComboBox _kind = new();
    private readonly TextBox _principal = new();
    private readonly TextBox _installment = new();
    private readonly DatePicker _disbursed = new();
    private readonly DatePicker _firstRecovery = new();
    private readonly TextBox _receivable = new() { Text = HrGlAccounts.EmployeeAdvances };
    private readonly TextBox _payment = new() { Text = HrGlAccounts.Cash };
    private readonly TextBox _currency = new() { Text = "SAR" };
    private readonly TextBox _notes = new();
    private readonly Button _newButton = new();
    private readonly Button _disburseButton = new();
    private readonly Button _cancelButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();
    private Guid? _selectedId;

    public HrLoanWin()
    {
        _service = AppHost.Hr;
        Width = 1080; Height = 600; MinWidth = 640; MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Hr.LoanView))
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
        HrWinUtil.StyleButton(_disburseButton, "Hr.Disburse");
        HrWinUtil.StyleButton(_cancelButton, "Hr.CancelLoan");
        HrWinUtil.StyleButton(_refreshButton, "Common.Refresh");
        HrWinUtil.StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _disburseButton.Click += async (_, _) => await DisburseAsync();
        _cancelButton.Click += async (_, _) => await CancelAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(HrWinUtil.BottomBar(_newButton, _disburseButton, _cancelButton, _refreshButton, _closeButton));
        var serialBar = CreateRecordNumberBar(
            _serial,
            offset => _ = NavigateLoansAsync(offset),
            FetchTypedLoanNumberAsync,
            CurrentSerialNumber);
        DockPanel.SetDock(serialBar, Dock.Top);
        root.Children.Add(serialBar);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 320 });
        HrWinUtil.ConfigureGrid(_grid);
        _grid.Columns.Add(TextCol("Hr.LoanNo", nameof(HrEmployeeLoan.LoanNo), 90));
        _grid.Columns.Add(TextCol("Hr.Col.Employee", nameof(HrEmployeeLoan.EmployeeName), 170));
        _grid.Columns.Add(TextCol("Hr.Kind", nameof(HrEmployeeLoan.Kind), 80));
        _grid.Columns.Add(TextCol("Hr.Principal", nameof(HrEmployeeLoan.Principal), 100));
        _grid.Columns.Add(TextCol("Hr.Installment", nameof(HrEmployeeLoan.InstallmentAmount), 100));
        _grid.Columns.Add(TextCol("Hr.Recovered", nameof(HrEmployeeLoan.RecoveredAmount), 100));
        _grid.Columns.Add(TextCol("Hr.Outstanding", nameof(HrEmployeeLoan.Outstanding), 100));
        _grid.Columns.Add(TextCol("Hr.Col.Status", nameof(HrEmployeeLoan.Status), 90));
        _grid.SelectionChanged += (_, _) => OnSelected();
        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        listPanel.Children.Add(_grid);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        var form = CreateFormGrid(1);
        AddFormField(_labels, form, 0, 0, "Hr.LoanNo", _loanNo);
        AddFormField(_labels, form, 1, 0, "Hr.Employee", _employee);
        AddFormField(_labels, form, 2, 0, "Hr.Kind", _kind);
        AddFormField(_labels, form, 3, 0, "Hr.Principal", _principal);
        AddFormField(_labels, form, 4, 0, "Hr.Installment", _installment);
        AddFormField(_labels, form, 5, 0, "Hr.DisbursementDate", _disbursed);
        AddFormField(_labels, form, 6, 0, "Hr.FirstRecoveryDate", _firstRecovery);
        AddFormField(_labels, form, 7, 0, "Hr.ReceivableAccount", _receivable);
        AddFormField(_labels, form, 8, 0, "Hr.PaymentAccount", _payment);
        AddFormField(_labels, form, 9, 0, "Hr.Currency", _currency);
        AddFormField(_labels, form, 10, 0, "Hr.Notes", _notes);
        _employee.DisplayMemberPath = nameof(HrEmployee.DisplayName);
        _kind.ItemsSource = HrLoanKinds.All;
        _kind.SelectedItem = HrLoanKinds.Loan;
        _disbursed.SelectedDate = DateTime.Today;
        _firstRecovery.SelectedDate = DateTime.Today;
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
        Title = T("Hr.LoansTitle");
        foreach (var (label, key) in _labels) label.Text = T(key);
        foreach (var (column, key) in _headers) column.Header = T(key);
        foreach (var b in new[] { _newButton, _disburseButton, _cancelButton, _refreshButton, _closeButton })
            if (b.Tag is string key) b.Content = T(key);
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null) { _statusBar.Text = T("Hr.ServiceUnavailable"); return; }
            var rows = await _service.GetLoansAsync(CurrentCompanyCode);
            _rows.Clear(); _rows.AddRange(rows);
            _grid.ItemsSource = null; _grid.ItemsSource = _rows;
            UpdateSerial();
            if (_selectedId is Guid selectedId)
                _grid.SelectedItem = _rows.FirstOrDefault(row => row.Id == selectedId);
            var employees = await _service.GetEmployeesAsync(CurrentCompanyCode, HrEmployeeStatuses.Active);
            _employees.Clear(); _employees.AddRange(employees);
            _employee.ItemsSource = null; _employee.ItemsSource = _employees;
            _statusBar.Text = Tf("Hr.StatusLine", _rows.Count);
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrLoanWin.RefreshAsync"); }
    }

    private string CurrentSerialNumber()
    {
        if (_selectedId.HasValue)
        {
            var index = _rows.FindIndex(item => item.Id == _selectedId.Value);
            if (index >= 0) return (index + 1).ToString(CultureInfo.InvariantCulture);
        }
        return (_rows.Count + 1).ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateSerial() => _serial.Text = CurrentSerialNumber();

    private Task<bool> FetchTypedLoanNumberAsync(string typed)
    {
        var value = typed.Trim();
        HrEmployeeLoan? loan = null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var serial))
        {
            if (serial > 0 && serial <= _rows.Count)
                loan = _rows[serial - 1];
        }
        else
        {
            loan = _rows.FirstOrDefault(item =>
                string.Equals(item.LoanNo, value, StringComparison.OrdinalIgnoreCase));
        }
        if (loan is null) return Task.FromResult(false);
        SelectLoan(loan);
        return Task.FromResult(_selectedId == loan.Id);
    }

    private Task NavigateLoansAsync(int offset)
    {
        if (_rows.Count == 0) return Task.CompletedTask;
        var currentIndex = _selectedId.HasValue ? _rows.FindIndex(item => item.Id == _selectedId.Value) : _rows.Count;
        var target = ResolveSerialNavigationTarget(currentIndex, _rows.Count, offset);
        if (target >= 0 && target < _rows.Count)
            SelectLoan(_rows[target]);
        else
            UpdateSerial();
        return Task.CompletedTask;
    }

    private void SelectLoan(HrEmployeeLoan loan)
    {
        var alreadySelected = _selectedId == loan.Id;
        _grid.SelectedItem = loan;
        _grid.ScrollIntoView(loan);
        if (alreadySelected)
            OnSelected();
    }

    private void OnSelected()
    {
        if (_grid.SelectedItem is not HrEmployeeLoan row) return;
        _selectedId = row.Id;
        UpdateSerial();
        _loanNo.Text = row.LoanNo;
        _employee.SelectedItem = _employees.FirstOrDefault(e => e.Id == row.EmployeeId);
        _kind.SelectedItem = row.Kind;
        _principal.Text = row.Principal.ToString("0.00", CultureInfo.InvariantCulture);
        _installment.Text = row.InstallmentAmount.ToString("0.00", CultureInfo.InvariantCulture);
        _disbursed.SelectedDate = ParseDate(row.DisbursementDate);
        _firstRecovery.SelectedDate = ParseDate(row.FirstRecoveryDate);
        _receivable.Text = row.ReceivableAccount;
        _payment.Text = row.PaymentAccount;
        _currency.Text = row.CurrencyCode;
        _notes.Text = row.Notes ?? string.Empty;
        _statusBar.Text = Tf("Hr.LoanStatusLine", row.Status,
            row.Outstanding.ToString("0.00", CultureInfo.InvariantCulture),
            row.JournalDocNo ?? string.Empty);
    }

    private void ClearEditor()
    {
        _selectedId = null; _grid.SelectedItem = null;
        UpdateSerial();
        _loanNo.Text = string.Empty;
        _employee.SelectedItem = null;
        _kind.SelectedItem = HrLoanKinds.Loan;
        _principal.Text = string.Empty;
        _installment.Text = string.Empty;
        _disbursed.SelectedDate = DateTime.Today;
        _firstRecovery.SelectedDate = DateTime.Today;
        _receivable.Text = HrGlAccounts.EmployeeAdvances;
        _payment.Text = HrGlAccounts.Cash;
        _currency.Text = "SAR";
        _notes.Text = string.Empty;
    }

    private async Task DisburseAsync()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Hr.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Hr.LoanEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            if (_employee.SelectedItem is not HrEmployee employee)
                throw new InvalidOperationException(T("Hr.SelectEmployee"));
            var loan = new HrEmployeeLoan
            {
                LoanNo = _loanNo.Text.Trim(),
                EmployeeId = employee.Id,
                Kind = _kind.SelectedItem as string ?? HrLoanKinds.Loan,
                Principal = ParseDecimal(_principal.Text),
                InstallmentAmount = ParseDecimal(_installment.Text),
                DisbursementDate = FormatDate(_disbursed),
                FirstRecoveryDate = FormatDate(_firstRecovery),
                ReceivableAccount = _receivable.Text.Trim(),
                PaymentAccount = _payment.Text.Trim(),
                CurrencyCode = _currency.Text.Trim(),
                Notes = HrWinUtil.NullIfBlank(_notes.Text)
            };
            var doc = await _service.CreateLoanAsync(CurrentCompanyCode, loan, CurrentUserId);
            _statusBar.Text = Tf("Hr.PostedLine", doc);
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrLoanWin.DisburseAsync"); }
    }

    private async Task CancelAsync()
    {
        try
        {
            if (_service is null || _selectedId is not Guid id)
                throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Hr.LoanEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            var doc = await _service.CancelLoanAsync(CurrentCompanyCode, id, CurrentUserId);
            _statusBar.Text = Tf("Hr.ReversedLine", doc);
            ClearEditor();
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrLoanWin.CancelAsync"); }
    }

    private DataGridTextColumn TextCol(string key, string path, double width)
    {
        var column = new DataGridTextColumn { Binding = new Binding(path), Width = new DataGridLength(width) };
        _headers.Add((column, key));
        return column;
    }

    private static decimal ParseDecimal(string text)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0m;

    private static string FormatDate(DatePicker picker)
        => picker.SelectedDate is DateTime date
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : string.Empty;

    private static DateTime? ParseDate(string value)
        => DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;
}
