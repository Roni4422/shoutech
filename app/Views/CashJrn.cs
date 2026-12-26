using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Configuration;
using ShouTech.App.Interaction;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Cash journal (Man 2026-12-25). No start/options
/// window: it opens directly as a report AND the main entry window
/// at the same time. From date / to date default to today–today.
/// It never accepts deferred entry: every line is one journal
/// voucher whose one side is the cash account, entered in a single
/// row — account name (search cell), debit, credit, currency,
/// equivalent, statement. A debit row pays out of the cash box
/// (Dr account / Cr cash); a credit row receives into it
/// (Dr cash / Cr account). Saving posts the balanced voucher
/// immediately (CSH series). Rows created by other windows show
/// for the report but edit/delete only in their origin window;
/// deleting/editing a posted CSH row works by compensating
/// reversal, never by silent change. Buttons: the five
/// (New/Edit/Delete/Cancel/Close, Edit becomes Save while editing)
/// plus Preview/Print because it is also a report. Header
/// right-click adds/removes columns (central), header click sorts
/// and the second click reverses (central GridSortBehavior).
/// </summary>
public sealed class CashJournalWin : BaseWin
{
    protected override string? ScheduleTintName => "Teal";

    protected override string[]? EssentialActionKeys => new[]
    {
        "Common.New", "Common.Edit", "Common.Delete",
        "Common.Cancel", "Common.Preview", "Common.Print", "Common.Close"
    };

    private readonly DatePicker _from = new() { SelectedDate = AppClock.Today };
    private readonly DatePicker _to = new() { SelectedDate = AppClock.Today };
    private readonly TextBlock _lblCash = new();
    private readonly TextBlock _lblStatus = new();
    private readonly TextBlock _lblTotals = new();
    private readonly DataGrid _grid = new();
    private readonly ObservableCollection<RowVm> _rows = new();

    private readonly Button _btnNew = new();
    private readonly Button _btnEdit = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnCancel = new();
    private readonly Button _btnPreview = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnClose = new();

    private DataGridTextColumn _colDate = null!;
    private DataGridTextColumn _colDocNo = null!;
    private DataGridTextColumn _colAccount = null!;
    private DataGridTextColumn _colDebit = null!;
    private DataGridTextColumn _colCredit = null!;
    private DataGridTextColumn _colCurrency = null!;
    private DataGridTextColumn _colEquivalent = null!;
    private DataGridTextColumn _colStatement = null!;
    private DataGridTextColumn _colRate = null!;
    private DataGridTextColumn _colStatus = null!;

    // Working entry date (Man 2026-12-26): today on opening; a
    // one-day from/to choice or a saved row's edited date becomes
    // the date of the next New row instead of jumping to today.
    private DateTime _entryDate = AppClock.Today;
    private bool _syncingRange;
    private string _cashCode = string.Empty;
    private string _cashDisplay = string.Empty;
    private RowVm? _editing;
    private List<AccRepo.AccRec> _accounts = new();
    private bool _loading;

    public CashJournalWin()
    {
        Width = 980;
        Height = 600;
        MinWidth = 680;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        ApplyLocalizedText();
        Loaded += async (_, _) => await ReloadAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };

        // Header: from/to (today–today by default) + cash account.
        var header = CreateFormGrid(3);
        header.Margin = new Thickness(0, 0, 0, 4);
        AddFormField(header, 0, 0, "Reports.Filter.DateFrom", _from);
        AddFormField(header, 0, 1, "Reports.Filter.DateTo", _to);
        AddFormField(header, 0, 2, "CashJournal.CashAccount", _lblCash);
        _from.SelectedDateChanged += async (_, _) => await OnRangeChangedAsync();
        _to.SelectedDateChanged += async (_, _) => await OnRangeChangedAsync();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // Bottom: five buttons + Preview/Print, then totals/status.
        var bar = new WrapPanel();
        FlowAlign.End(bar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnEdit, "Common.Edit");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnCancel, "Common.Cancel");
        StyleButton(_btnPreview, "Common.Preview");
        StyleButton(_btnPrint, "Common.Print");
        StyleButton(_btnClose, "Common.Close");
        _btnNew.Click += (_, _) => NewRow();
        _btnEdit.Click += async (_, _) => await EditOrSaveAsync();
        _btnDelete.Click += async (_, _) => await DeleteRowAsync();
        _btnCancel.Click += async (_, _) => await CancelEditAsync();
        _btnPreview.Click += (_, _) => Preview();
        _btnPrint.Click += (_, _) => Print();
        _btnClose.Click += (_, _) => Close();
        foreach (var b in new[] { _btnNew, _btnEdit, _btnDelete, _btnCancel, _btnPreview, _btnPrint, _btnClose })
            bar.Children.Add(b);
        var actionBar = new Border
        {
            Child = bar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 4, 0, 0),
            Margin = new Thickness(0, 4, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);
        root.Children.Add(actionBar);

        var footer = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(_lblTotals, Dock.Left);
        footer.Children.Add(_lblTotals);
        _lblStatus.Margin = new Thickness(24, 0, 0, 0);
        footer.Children.Add(_lblStatus);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // Grid: Man's columns first (account, debit, credit,
        // currency, equivalent, statement); date/doc-no/rate/status
        // are optional columns via header right-click.
        _grid.ItemsSource = _rows;
        _grid.IsReadOnly = true;
        GridEngine.ApplyDocumentTint(_grid, "CashVoucher");
        _colDate = TextCol(nameof(RowVm.DateText), 95);
        _colDocNo = TextCol(nameof(RowVm.DocNo), 110);
        _colAccount = TextCol(nameof(RowVm.AccountName), 240);
        _colDebit = TextCol(nameof(RowVm.DebitText), 115);
        _colCredit = TextCol(nameof(RowVm.CreditText), 115);
        _colCurrency = TextCol(nameof(RowVm.Currency), 80);
        _colEquivalent = TextCol(nameof(RowVm.EquivalentText), 120, readOnly: true);
        _colStatement = TextCol(nameof(RowVm.Statement), 260);
        _colRate = TextCol(nameof(RowVm.RateText), 95, readOnly: true);
        _colStatus = TextCol(nameof(RowVm.StatusText), 95, readOnly: true);
        _colRate.Visibility = Visibility.Collapsed;
        _colStatus.Visibility = Visibility.Collapsed;
        foreach (var col in new[]
                 {
                     _colDate, _colDocNo, _colAccount, _colDebit, _colCredit,
                     _colCurrency, _colEquivalent, _colStatement, _colRate, _colStatus
                 })
            _grid.Columns.Add(col);
        foreach (var core in new DataGridColumn[]
                     { _colAccount, _colDebit, _colCredit, _colCurrency, _colEquivalent, _colStatement })
            DataGridTableBehavior.SetColumnMandatory(core, true);

        // Account name is a search-and-insert cell (no combos in
        // tables): type part of the name, the account is inserted.
        GridSrchCell.Attach(_grid, _colAccount,
            () => _accounts.Where(a => a.Code != _cashCode),
            a => AccRepo.FormatAccountDisplay(a),
            a => a.Code,
            (row, a) =>
            {
                var vm = (RowVm)row;
                vm.AccountCode = a.Code;
                vm.AccountName = AccRepo.FormatAccountDisplay(a);
            },
            applyBlank: row =>
            {
                var vm = (RowVm)row;
                vm.AccountCode = string.Empty;
                vm.AccountName = string.Empty;
            },
            onInvalid: () => SetStatus(T("CashJournal.AccountRequired")));
        // Currency likewise: search by code or name.
        GridSrchCell.Attach(_grid, _colCurrency,
            () => CardStore.LoadCurrencies(),
            c => c.Code,
            c => c.Code,
            (row, c) =>
            {
                var vm = (RowVm)row;
                vm.Currency = c.Code;
                vm.Rate = RateFor(c.Code, vm.Date);
                vm.RefreshEquivalent();
            },
            onInvalid: () => SetStatus(T("CashVoucher.CurrencyInvalid")));

        _grid.SelectionChanged += (_, _) => RefreshButtons();
        _rows.CollectionChanged += (_, _) => RefreshTotals();
        root.Children.Add(_grid);
        Content = root;
    }

    private static decimal RateFor(string currency, DateTime date)
    {
        var stored = WarnGate.CurrencyRate(currency, DateOnly.FromDateTime(date));
        return stored is > 0 ? stored.Value : 1m;
    }

    private async Task ReloadAsync()
    {
        if (_loading || _editing is not null)
            return;
        _loading = true;
        try
        {
            _cashDisplay = AccRepo.ResolveCashAccount();
            _cashCode = _cashDisplay.Split(" - ")[0].Trim();
            _lblCash.Text = _cashDisplay;
            _accounts = AccRepo.LoadAll()
                .Where(a => string.Equals(a.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
                            && string.Equals(a.Status, "Active", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var from = _from.SelectedDate ?? AppClock.Today;
            var to = _to.SelectedDate ?? AppClock.Today;
            if (to < from) (from, to) = (to, from);
            var raw = string.IsNullOrWhiteSpace(_cashCode)
                ? Array.Empty<IReadOnlyDictionary<string, object?>>()
                : await RptQuery.CashJournalLinesAsync(from, to, _cashCode, CancellationToken.None);
            var arabic = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);
            _rows.Clear();
            foreach (var r in raw)
            {
                var debit = Dec(r.GetValueOrDefault("Debit"));
                var credit = Dec(r.GetValueOrDefault("Credit"));
                _rows.Add(new RowVm
                {
                    EntryId = Guid.TryParse(Str(r.GetValueOrDefault("EntryId")), out var id) ? id : Guid.Empty,
                    Date = DateOf(r.GetValueOrDefault("EntryDate")),
                    DocNo = Str(r.GetValueOrDefault("DocNo")),
                    Status = (int)Dec(r.GetValueOrDefault("Status")),
                    AccountCode = Str(r.GetValueOrDefault("AccountCode")),
                    AccountName = arabic
                        ? Str(r.GetValueOrDefault("AccountNameAr"))
                        : Str(r.GetValueOrDefault("AccountNameEn")),
                    Debit = debit,
                    Credit = credit,
                    Currency = Str(r.GetValueOrDefault("Currency")),
                    Rate = Dec(r.GetValueOrDefault("Rate")) is var rate && rate > 0 ? rate : 1m,
                    Equivalent = Dec(r.GetValueOrDefault("Equivalent")),
                    Statement = Str(r.GetValueOrDefault("Statement"))
                });
            }
            SetStatus(string.IsNullOrWhiteSpace(_cashCode)
                ? T("CashJournal.NoCashAccount")
                : string.Empty);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CashJournalWin.Reload");
            SetStatus(ex.Message);
        }
        finally
        {
            _loading = false;
            RefreshTotals();
            RefreshButtons();
        }
    }

    private async Task OnRangeChangedAsync()
    {
        if (_syncingRange) return;
        if (_from.SelectedDate is { } from && _to.SelectedDate is { } to
            && from.Date == to.Date)
            _entryDate = from.Date;
        await ReloadAsync();
    }

    private void EnsureRangeIncludes(DateTime date)
    {
        var from = _from.SelectedDate ?? date;
        var to = _to.SelectedDate ?? date;
        if (date >= from.Date && date <= to.Date) return;
        _syncingRange = true;
        try
        {
            _from.SelectedDate = date < from.Date ? date : from;
            _to.SelectedDate = date > to.Date ? date : to;
        }
        finally { _syncingRange = false; }
    }

    private void NewRow()
    {
        if (_editing is not null)
            return;
        if (!AppHost.Permissions.Has(PermCat.Vouchers.Create))
        {
            SetStatus(T("CashVoucher.PermissionDenied"));
            return;
        }
        if (string.IsNullOrWhiteSpace(_cashCode))
        {
            SetStatus(T("CashJournal.NoCashAccount"));
            return;
        }
        var date = _entryDate.Date;
        EnsureRangeIncludes(date);
        var currency = UsrPref.Load().CurrencyCode;
        var row = new RowVm
        {
            Date = date,
            Currency = currency,
            Rate = RateFor(currency, date),
            IsNew = true
        };
        _rows.Add(row);
        BeginEdit(row);
        _grid.SelectedItem = row;
        _grid.ScrollIntoView(row);
        FocusCell(row, _colAccount);
    }

    private async Task EditOrSaveAsync()
    {
        if (_editing is not null)
        {
            await SaveRowAsync();
            return;
        }
        if (_grid.SelectedItem is not RowVm row)
        {
            SetStatus(T("CashJournal.SelectRow"));
            return;
        }
        if (!row.IsOwn)
        {
            SetStatus(T("CashJournal.OriginOnly"));
            return;
        }
        if (!AppHost.Permissions.Has(PermCat.Vouchers.Update))
        {
            SetStatus(T("CashVoucher.PermissionDenied"));
            return;
        }
        BeginEdit(row);
        FocusCell(row, _colAccount);
    }

    private void BeginEdit(RowVm row)
    {
        _editing = row;
        _grid.IsReadOnly = false;
        WarnDirty = true;
        RefreshButtons();
    }

    private void EndEdit()
    {
        _editing = null;
        _grid.IsReadOnly = true;
        WarnDirty = false;
        RefreshButtons();
    }

    private async Task CancelEditAsync()
    {
        if (_editing is null)
            return;
        EndEdit();
        await ReloadAsync();
    }

    private async Task SaveRowAsync()
    {
        if (_editing is not { } row)
            return;
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            if (string.IsNullOrWhiteSpace(row.AccountCode))
                throw new InvalidOperationException(T("CashJournal.AccountRequired"));
            if (row.AccountCode == _cashCode)
                throw new InvalidOperationException(T("CashJournal.CashAccountItself"));
            if (row.Debit > 0 && row.Credit > 0)
                throw new InvalidOperationException(T("CashJournal.OneSideOnly"));
            var amount = Math.Max(row.Debit, row.Credit);
            if (amount <= 0)
                throw new InvalidOperationException(T("CashJournal.AmountRequired"));
            if (string.IsNullOrWhiteSpace(CurrentCompanyCode))
                throw new InvalidOperationException(T("CashVoucher.NoCompany"));
            if (string.IsNullOrWhiteSpace(CurrentUserId))
                throw new InvalidOperationException(T("CashVoucher.NoUser"));
            if (AppHost.Journal is not { } journal || AppHost.JournalStore is not { } store)
                throw new InvalidOperationException(T("CashVoucher.ServiceUnavailable"));
            if (!row.IsNew && row.Status == 1
                && !DlgSvc.ConfirmWarning(this, T("CashJournal.ConfirmEditPosted"), T("Common.Warning")))
                return;

            var companyId = await store.ResolveCompanyIdAsync(CurrentCompanyCode);
            var cashId = await store.ResolveAccountIdAsync(companyId, _cashCode);
            var accountId = await store.ResolveAccountIdAsync(companyId, row.AccountCode);
            var statement = string.IsNullOrWhiteSpace(row.Statement)
                ? T("Reports.CashJournal")
                : row.Statement.Trim();
            // Debit row: money leaves the box (Dr account / Cr cash).
            // Credit row: money enters the box (Dr cash / Cr account).
            var lines = row.Debit > 0
                ? new[]
                {
                    new JournalLineRequest(accountId, amount, 0m, statement),
                    new JournalLineRequest(cashId, 0m, amount, statement)
                }
                : new[]
                {
                    new JournalLineRequest(cashId, amount, 0m, statement),
                    new JournalLineRequest(accountId, 0m, amount, statement)
                };
            var docNo = store.NextDocumentNumber(
                CurrentCompanyCode, "CSH", DateOnly.FromDateTime(row.Date));
            var id = await journal.CreateDraftAsync(
                companyId, DateOnly.FromDateTime(row.Date), statement, CurrentUserId, lines,
                currencyCode: row.Currency, exchangeRate: row.Rate, documentNumber: docNo);
            await journal.PostAsync(id, CurrentUserId);
            // Posted original is corrected by compensating reversal,
            // after the corrected voucher exists.
            if (!row.IsNew && row.EntryId != Guid.Empty && row.Status == 1)
                await journal.ReverseAsync(row.EntryId, CurrentUserId, statement);
            // Save opens the next entry row on the saved row's date,
            // as if New were pressed after saving (Man 2026-12-26).
            _entryDate = row.Date.Date;
            EnsureRangeIncludes(_entryDate);
            EndEdit();
            await ReloadAsync();
            if (AppHost.Permissions.Has(PermCat.Vouchers.Create))
                NewRow();
            SetStatus(T("CashJournal.Saved"));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CashJournalWin.Save");
            SetStatus(ex.Message);
        }
    }

    private async Task DeleteRowAsync()
    {
        if (_grid.SelectedItem is not RowVm row)
        {
            SetStatus(T("CashJournal.SelectRow"));
            return;
        }
        if (row.IsNew)
        {
            _rows.Remove(row);
            EndEdit();
            return;
        }
        if (!row.IsOwn)
        {
            SetStatus(T("CashJournal.OriginOnly"));
            return;
        }
        if (!AppHost.Permissions.Has(PermCat.Vouchers.Delete)
            && !AppHost.Permissions.Has(PermCat.Vouchers.Reverse))
        {
            SetStatus(T("CashVoucher.PermissionDenied"));
            return;
        }
        if (!DlgSvc.ConfirmWarning(this, T("CashJournal.ConfirmDelete"), T("Common.Warning")))
            return;
        try
        {
            if (AppHost.Journal is not { } journal)
                throw new InvalidOperationException(T("CashVoucher.ServiceUnavailable"));
            if (string.IsNullOrWhiteSpace(CurrentUserId))
                throw new InvalidOperationException(T("CashVoucher.NoUser"));
            await journal.ReverseAsync(row.EntryId, CurrentUserId, row.Statement);
            EndEdit();
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CashJournalWin.Delete");
            SetStatus(ex.Message);
        }
    }

    private XptServ.ExportModel BuildExportModel()
    {
        var cols = new List<RptCol>
        {
            new() { Key = "EntryDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 240 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120 },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120 },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 80 },
            new() { Key = "Equivalent", HeaderTextKey = "CashJournal.Equivalent", Type = RptColType.Money, Width = 120 },
            new() { Key = "Statement", HeaderTextKey = "CashJournal.Statement", Type = RptColType.Text, Width = 260 }
        };
        var rows = _rows.Where(r => !r.IsNew).Select(r =>
            (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["EntryDate"] = r.Date,
                ["DocNo"] = r.DocNo,
                ["AccountName"] = r.AccountName,
                ["Debit"] = r.Debit,
                ["Credit"] = r.Credit,
                ["Currency"] = r.Currency,
                ["Equivalent"] = r.Equivalent,
                ["Statement"] = r.Statement
            }).ToList();
        var totals = new Dictionary<string, object?>
        {
            ["AccountName"] = T("Reports.Totals"),
            ["Debit"] = _rows.Where(r => r.Status == 1).Sum(r => r.Debit),
            ["Credit"] = _rows.Where(r => r.Status == 1).Sum(r => r.Credit),
            ["Equivalent"] = _rows.Where(r => r.Status == 1).Sum(r => r.Equivalent)
        };
        var from = (_from.SelectedDate ?? AppClock.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = (_to.SelectedDate ?? AppClock.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new XptServ.ExportModel
        {
            ReportKey = "Bonds.CashJournal",
            Title = T("Reports.CashJournal"),
            CompanyName = CurrentCompanyDisplay,
            GeneratedBy = CurrentUserDisplay,
            FilterSummary = $"{T("Reports.Filter.DateFrom")}: {from}   ·   {T("Reports.Filter.DateTo")}: {to}   ·   {T("CashJournal.CashAccount")}: {_cashDisplay}",
            Columns = cols,
            Rows = rows,
            Totals = totals,
            Rtl = FlowDirection == FlowDirection.RightToLeft,
            Translate = T
        };
    }

    private void Preview()
    {
        if (_rows.All(r => r.IsNew))
        {
            ShowInfo("Report.NoData");
            return;
        }
        XptServ.Preview(this, BuildExportModel());
    }

    private void Print()
    {
        if (_rows.All(r => r.IsNew))
        {
            ShowInfo("Report.NoData");
            return;
        }
        ShowPrintDesignMenu(_btnPrint, PrnTgts.ForReport("Bonds.CashJournal"),
            setup => XptServ.Print(this, BuildExportModel(), setup));
    }

    private void RefreshButtons()
    {
        var editing = _editing is not null;
        _btnNew.IsEnabled = !editing;
        _btnEdit.Content = T(editing ? "Common.Save" : "Common.Edit");
        _btnEdit.Tag = editing ? "Common.Save" : "Common.Edit";
        _btnDelete.IsEnabled = _grid.SelectedItem is RowVm;
        _btnCancel.IsEnabled = editing;
    }

    private void RefreshTotals()
    {
        var posted = _rows.Where(r => r.Status == 1).ToList();
        var cashIn = posted.Sum(r => r.Credit > 0 ? r.Equivalent : 0m);
        var cashOut = posted.Sum(r => r.Debit > 0 ? r.Equivalent : 0m);
        _lblTotals.Text =
            $"{_rows.Count} {T("CashJournal.Rows")} · " +
            $"{T("CashJournal.CashIn")}: {cashIn:N2} · " +
            $"{T("CashJournal.CashOut")}: {cashOut:N2} · " +
            $"{T("CashJournal.Net")}: {cashIn - cashOut:N2}";
    }

    private void SetStatus(string text) => _lblStatus.Text = text;

    private void FocusCell(RowVm row, DataGridColumn column)
    {
        _grid.CurrentCell = new DataGridCellInfo(row, column);
        _grid.BeginEdit();
    }

    protected override void ApplyLocalizedText()
    {
        Title = $"{T("Reports.CashJournal")} - {CurrentCompanyDisplay}";
        _colDate.Header = T("Reports.Col.Date");
        _colDocNo.Header = T("Reports.Col.DocNo");
        _colAccount.Header = T("Reports.Col.AccountName");
        _colDebit.Header = T("Reports.Col.Debit");
        _colCredit.Header = T("Reports.Col.Credit");
        _colCurrency.Header = T("Reports.Col.Currency");
        _colEquivalent.Header = T("CashJournal.Equivalent");
        _colStatement.Header = T("CashJournal.Statement");
        _colRate.Header = T("Vouchers.ExchangeRate");
        _colStatus.Header = T("Reports.Col.Status");
        foreach (var b in new[] { _btnNew, _btnDelete, _btnCancel, _btnPreview, _btnPrint, _btnClose })
            if (b.Tag is string key)
                b.Content = T(key);
        RefreshButtons();
        RefreshTotals();
    }

    private static void StyleButton(Button btn, string key)
    {
        btn.Content = T(key);
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.Tag = key;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    private static DataGridTextColumn TextCol(string path, double width, bool readOnly = false)
        => new()
        {
            Binding = new Binding(path)
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            },
            Width = width,
            IsReadOnly = readOnly,
            SortMemberPath = path
        };

    private static string Str(object? value)
        => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private static decimal Dec(object? value)
        => value is null ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static DateTime DateOf(object? value)
        => value switch
        {
            DateTime dt => dt,
            DateOnly d => d.ToDateTime(TimeOnly.MinValue),
            _ => DateTime.TryParse(Str(value), CultureInfo.InvariantCulture,
                     DateTimeStyles.None, out var parsed) ? parsed : AppClock.Today
        };

    private sealed class RowVm : INotifyPropertyChanged
    {
        private string _accountCode = string.Empty;
        private string _accountName = string.Empty;
        private decimal _debit;
        private decimal _credit;
        private string _currency = string.Empty;
        private decimal _rate = 1m;
        private decimal _equivalent;
        private string _statement = string.Empty;

        public Guid EntryId { get; set; }
        public DateTime Date { get; set; } = AppClock.Today;
        public string DateText => Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public string DocNo { get; set; } = string.Empty;
        public int Status { get; set; }
        public bool IsNew { get; set; }
        public bool IsOwn => DocNo.StartsWith("CSH-", StringComparison.OrdinalIgnoreCase);
        public string StatusText => Status switch
        {
            1 => T("Invoice.StatusPosted"),
            2 => T("Reports.Gl.Reversed"),
            _ => T("Invoice.StatusDraft")
        };

        public string AccountCode
        {
            get => _accountCode;
            set { _accountCode = value; OnChanged(); }
        }

        public string AccountName
        {
            get => _accountName;
            set { _accountName = value; OnChanged(); }
        }

        public decimal Debit
        {
            get => _debit;
            set { _debit = value; OnChanged(); OnChanged(nameof(DebitText)); RefreshEquivalent(); }
        }

        public string DebitText
        {
            get => _debit == 0 ? string.Empty : _debit.ToString("0.##", CultureInfo.InvariantCulture);
            set => Debit = ParseAmount(value);
        }

        public decimal Credit
        {
            get => _credit;
            set { _credit = value; OnChanged(); OnChanged(nameof(CreditText)); RefreshEquivalent(); }
        }

        public string CreditText
        {
            get => _credit == 0 ? string.Empty : _credit.ToString("0.##", CultureInfo.InvariantCulture);
            set => Credit = ParseAmount(value);
        }

        public string Currency
        {
            get => _currency;
            set { _currency = value; OnChanged(); }
        }

        public decimal Rate
        {
            get => _rate;
            set { _rate = value; OnChanged(); OnChanged(nameof(RateText)); }
        }

        public string RateText => _rate.ToString("0.########", CultureInfo.InvariantCulture);

        public decimal Equivalent
        {
            get => _equivalent;
            set { _equivalent = value; OnChanged(); OnChanged(nameof(EquivalentText)); }
        }

        public string EquivalentText
            => _equivalent == 0 ? string.Empty : _equivalent.ToString("N2", CultureInfo.InvariantCulture);

        public string Statement
        {
            get => _statement;
            set { _statement = value; OnChanged(); }
        }

        public void RefreshEquivalent()
        {
            if (IsNew || Status == 0)
                Equivalent = Math.Max(_debit, _credit) * _rate;
        }

        private static decimal ParseAmount(string? text)
        {
            var clean = LangDirSv.WesternDigits(text ?? string.Empty).Replace(",", string.Empty);
            return decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)
                ? Math.Abs(v)
                : 0m;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
