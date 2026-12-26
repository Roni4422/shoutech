using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using WpfApp = System.Windows.Application;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

public enum ChqKind
{
    Incoming,
    Outgoing
}

/// <summary>
/// Cheque batch window (RS-4): each grid row is an individual cheque sharing
/// the header context (date, portfolio/box account, currency). Save inserts
/// the batch and posts ONE receipt/payment journal entry PER CHEQUE through
/// ChequeService (Step 8: IN per cheque Dr Box, Cr Party; OUT mirrored),
/// storing that cheque's own journal_entry_id on its row — bouncing or
/// cancelling one cheque can never disturb a sibling's GL. The header
/// voucher number is persisted on every row as batch_doc_no (CHQ-05).
/// Lifecycle actions (Deposit, Clear, Bounce, Endorse, Cancel) act on the
/// selected saved cheque and are also available in the register
/// (ChqListWin); buttons are gated by kind (CHQ-08).
/// </summary>
public sealed class ChqWin : BaseWin, IWindowMode
{
    protected override string? ScheduleTintName => "Periwinkle";

    // Voucher family: purpose verbs stay visible, the rest overflow.
    protected override string[]? EssentialActionKeys => new[]
        { "Common.New", "Common.Save", "Cheques.Deposit", "Cheques.Clear", "Common.Close" };

    private readonly ChqKind _kind;

    private readonly TextBox _txtDocNo = new();
    private readonly DatePicker _dtDate = new() { SelectedDate = AppClock.Today };
    private readonly TextBox _txtBox = new();
    private readonly TextBox _txtCur = new() { Text = UsrPref.Load().CurrencyCode };
    private readonly TextBox _txtMemo = new();
    private readonly TextBox _txtDepositBank = new();
    private readonly TextBox _txtEndorseTo = new();
    private readonly TextBox _txtEndorseParty = new();
    private readonly TextBox _txtBounceFee = new();
    private readonly TextBox _txtCancelReason = new();

    private readonly Button _btnNew = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnAddChq = new();
    private readonly Button _btnRemChq = new();
    private readonly Button _btnDeposit = new();
    private readonly Button _btnClear = new();
    private readonly Button _btnReverseClearance = new();
    private readonly Button _btnBounce = new();
    private readonly Button _btnEndorse = new();
    private readonly Button _btnCancelChq = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnClose = new();

    private readonly TextBlock _lblTotCount = new();
    private readonly TextBlock _lblTotAmount = new();
    private readonly TextBlock _lblStatus = new();

    private readonly DataGrid _grid = new();

    // Grid columns by identity (owner grid spec): row numbers live
    // in the row-header column; the account column carries the
    // account-entry lookup (item 5).
    private DataGridTextColumn _chequeNoColumn = null!;
    private DataGridTextColumn _bankColumn = null!;
    private DataGridTextColumn _branchColumn = null!;
    private DataGridTextColumn _dueDateColumn = null!;
    private DataGridTextColumn _amountColumn = null!;
    private DataGridTextColumn _drawerColumn = null!;
    private DataGridTextColumn _accountColumn = null!;
    private DataGridTextColumn _partyColumn = null!;
    private DataGridTextColumn _statusColumn = null!;
    private DataGridTextColumn _memoColumn = null!;
    private LookupSuggest<AccRepo.AccRec>? _accountSuggest;
    private LookupSuggest<AccRepo.AccRec>? _boxAccountSuggest;
    private LookupSuggest<AccRepo.AccRec>? _depositBankSuggest;
    private IReadOnlyList<AccRepo.AccRec>? _accountLookupCache;
    private readonly ObservableCollection<ChqVm> _cheques = new();
    private bool _saved;
    private string _storedDocNo = string.Empty;
    private string _editSnapshot = string.Empty;

    public ChqWin() : this(ChqKind.Incoming) { }

    public ChqWin(ChqKind kind)
    {
        _kind = kind;
        Width = 980;
        Height = 600;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        AttachSerialSearch(_txtDocNo, FetchTypedBatchNumberAsync, CurrentSerialNumber);
        // CHQ-08: lifecycle buttons are kind-gated — Deposit/Endorse/
        // Bounce exist only for incoming cheques, Cancel only for
        // outgoing ones. Irrelevant verbs are not shown at all
        // (Man 2026-12-25: header/button chaos), and the remaining
        // verbs enable only from a status that legally allows them
        // (UpdateLifecycleButtons).
        if (_kind == ChqKind.Outgoing)
        {
            _btnDeposit.Visibility = Visibility.Collapsed;
            _btnBounce.Visibility = Visibility.Collapsed;
            _btnEndorse.Visibility = Visibility.Collapsed;
        }
        else
        {
            _btnCancelChq.Visibility = Visibility.Collapsed;
        }
        ApplyLocalizedText();
        ResetBatch();
        Loaded += OnLoaded;
    }

    public ChqKind Kind => _kind;

    /// <summary>DocSearch open: load THE cheque batch carrying this
    /// voucher number (batch_doc_no).</summary>
    public Task<bool> LoadByBatchNumberAsync(string batchDocNo)
        => FetchTypedBatchNumberAsync(LangDirSv.WesternDigits(batchDocNo.Trim()));

    /// <summary>Step 11 router identity (IWindowMode) — the (type, kind)
    /// key the Step-8 ShowCheque dedupe applied locally; the central
    /// WindowActivator now applies it to every mode-ful window.</summary>
    public string ModeKey => _kind.ToString();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesView))
        {
            MessageBox.Show(this, T("Cheques.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnAddChq, "Invoice.AddLine");
        StyleButton(_btnRemChq, "Invoice.RemoveLine");
        StyleButton(_btnDeposit, "Cheques.Deposit");
        StyleButton(_btnClear, "Cheques.Clear");
        StyleButton(_btnReverseClearance, "Cheques.ReverseClearance");
        StyleButton(_btnBounce, "Cheques.Bounce");
        StyleButton(_btnEndorse, "Cheques.Endorse");
        StyleButton(_btnCancelChq, "Cheques.CancelCheque");
        StyleButton(_btnPrint, "Invoice.Print");
        StyleButton(_btnClose, "Common.Close");

        _btnNew.Click += (_, _) =>
        {
            if (ConfirmDiscardEdits()) ResetBatch();
        };
        _btnSave.Click += async (_, _) => await SaveBatchAsync();
        _btnPrint.Click += (_, _) => PrintRegister();
        _btnClose.Click += (_, _) => Close();
        _btnDeposit.Click += async (_, _) => await LifecycleAsync("Deposit");
        _btnClear.Click += async (_, _) => await LifecycleAsync("Clear");
        _btnReverseClearance.Click += async (_, _) => await LifecycleAsync("ReverseClearance");
        _btnBounce.Click += async (_, _) => await LifecycleAsync("Bounce");
        _btnEndorse.Click += async (_, _) => await LifecycleAsync("Endorse");
        _btnCancelChq.Click += async (_, _) => await LifecycleAsync("Cancel");
        _btnAddChq.Click += (_, _) =>
        {
            var c = new ChqVm { LineNo = _cheques.Count + 1, DueDate = AppClock.Today.AddDays(30) };
            _cheques.Add(c);
            _grid.SelectedItem = c;
            _grid.ScrollIntoView(c);
            RefreshSummary();
        };
        _btnRemChq.Click += (_, _) =>
        {
            if (_saved) return;
            if (_grid.SelectedItem is ChqVm selected && _cheques.Count > 1)
            {
                _cheques.Remove(selected);
                Renumber();
                RefreshSummary();
            }
        };

        foreach (var b in new[] { _btnNew, _btnSave, _btnAddChq, _btnRemChq, _btnDeposit, _btnClear, _btnReverseClearance, _btnBounce, _btnEndorse, _btnCancelChq, _btnPrint, _btnClose })
            toolbar.Children.Add(b);

        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 4, 0, 0),
            Margin = new Thickness(0, 4, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);

        var footer = new Border
        {
            Margin = new Thickness(0, 4, 0, 0),
            Padding = new Thickness(6, 4, 6, 4),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var footerContent = new DockPanel();
        DockPanel.SetDock(_lblTotCount, Dock.Left);
        DockPanel.SetDock(_lblTotAmount, Dock.Right);
        footerContent.Children.Add(_lblTotCount);
        footerContent.Children.Add(_lblTotAmount);
        var footerStack = new StackPanel();
        footerStack.Children.Add(footerContent);
        footerStack.Children.Add(_lblStatus);
        footer.Child = footerStack;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(actionBar);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Serial group on its own record bar pinned to the
        // reading-direction end (the JrnWin pattern), so the header
        // fields below are not stretched around it.
        var recordBar = CreateRecordNumberBar(_txtDocNo,
            offset => _ = NavigateBatchesAsync(offset),
            FetchTypedBatchNumberAsync, CurrentSerialNumber);
        Grid.SetRow(recordBar, 0);
        body.Children.Add(recordBar);

        // Header = one shared proportional column grid (3 pairs):
        // portfolio/box widest, date medium, currency narrow; memo
        // spans the full width on its own row. No lifecycle fields
        // mixed in and no empty pair stretching fields out of
        // proportion (Man 2026-12-25: cheque header chaos).
        var headerForm = CreateFormGrid(1.4, 1.0, 0.55);
        headerForm.Margin = new Thickness(0, 0, 0, 2);
        AddFormField(headerForm, 0, 0, "Vouchers.Treasury", _txtBox);
        AddFormField(headerForm, 0, 1, "Vouchers.Date", _dtDate);
        AddFormField(headerForm, 0, 2, "Vouchers.Currency", _txtCur);
        _boxAccountSuggest = new LookupSuggest<AccRepo.AccRec>(
            _txtBox,
            query => Task.Run<IReadOnlyList<AccRepo.AccRec>>(() =>
            {
                _accountLookupCache ??= AccRepo.LoadAll()
                    .Where(account => string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(account.Status, "Active", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return LookupSearch.Rank(
                    _accountLookupCache,
                    query,
                    account => $"{account.Code} {account.Name} {account.NameEn}",
                    account => account.Code,
                    take: 8);
            }),
            AccRepo.FormatAccountDisplay,
            account => _txtBox.Text = account.Code,
            query => ContextSearch.Account(this, query, account => _txtBox.Text = account.Code));
        AddFormField(headerForm, 1, 0, "Vouchers.Memo", _txtMemo, spanPairs: 3);
        Grid.SetRow(headerForm, 1);
        body.Children.Add(headerForm);

        // Lifecycle inputs on their own proportional row, only the
        // fields this kind actually uses: incoming deposit bank /
        // endorsed-to account / endorsed party / bounce fee;
        // outgoing paying bank only (clearance credits it).
        Grid lifecycleForm;
        if (_kind == ChqKind.Incoming)
        {
            lifecycleForm = CreateFormGrid(1.2, 1.2, 0.8, 0.6);
            AddFormField(lifecycleForm, 0, 0, "Cheques.DepositBankAccount", _txtDepositBank);
            AddFormField(lifecycleForm, 0, 1, "Cheques.EndorsedToAccount", _txtEndorseTo);
            AddFormField(lifecycleForm, 0, 2, "Cheques.EndorsedPartyCode", _txtEndorseParty);
            AddFormField(lifecycleForm, 0, 3, "Cheques.BounceFee", _txtBounceFee);
        }
        else
        {
            lifecycleForm = CreateFormGrid(1.4, 1.55);
            AddFormField(lifecycleForm, 0, 0, "Cheques.PayingBankAccount", _txtDepositBank);
            AddFormField(lifecycleForm, 0, 1, "Cheques.CancelReason", _txtCancelReason);
        }
        lifecycleForm.Margin = new Thickness(0, 0, 0, 2);
        _depositBankSuggest = new LookupSuggest<AccRepo.AccRec>(
            _txtDepositBank,
            query => Task.Run<IReadOnlyList<AccRepo.AccRec>>(() =>
            {
                _accountLookupCache ??= AccRepo.LoadAll()
                    .Where(account => string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(account.Status, "Active", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return LookupSearch.Rank(
                    _accountLookupCache,
                    query,
                    account => $"{account.Code} {account.Name} {account.NameEn}",
                    account => account.Code,
                    take: 8);
            }),
            AccRepo.FormatAccountDisplay,
            account => _txtDepositBank.Text = account.Code,
            query => ContextSearch.Account(this, query, account => _txtDepositBank.Text = account.Code));
        _txtDepositBank.LostFocus += (_, _) => ResolveDepositBank();
        Grid.SetRow(lifecycleForm, 2);
        body.Children.Add(lifecycleForm);

        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");
        _grid.ItemsSource = _cheques;
        // The schedule always offers the next line: filling the last
        // row appends a fresh blank one (central behavior).
        DataGridTableBehavior.EnableTrailingBlankRow(
            _grid,
            () => new ChqVm { LineNo = _cheques.Count + 1, DueDate = AppClock.Today.AddDays(30) },
            item => item is ChqVm vm
                && string.IsNullOrWhiteSpace(vm.ChequeNo)
                && string.IsNullOrWhiteSpace(vm.AccountCode)
                && string.IsNullOrWhiteSpace(vm.BankName)
                && vm.Amount == 0,
            () => !_grid.IsReadOnly);
        // Excel-like grid (owner spec item 1): the LineNo data
        // column is dropped — numbers live in the fixed row-header
        // column (LineNo is still maintained by Renumber() and
        // persisted as before).
        GridEngine.ApplyDocumentTint(_grid, "Cheque");
        _chequeNoColumn = TextCol(nameof(ChqVm.ChequeNo), 110);
        _bankColumn = TextCol(nameof(ChqVm.BankName), 140);
        _branchColumn = TextCol(nameof(ChqVm.Branch), 100);
        _dueDateColumn = TextCol(nameof(ChqVm.DueDateText), 100);
        _amountColumn = TextCol(nameof(ChqVm.AmountText), 110, numeric: true);
        _drawerColumn = TextCol(nameof(ChqVm.Drawer), 150);
        _accountColumn = TextCol(nameof(ChqVm.AccountCode), 100);
        _partyColumn = TextCol(nameof(ChqVm.PartyCode), 100);
        _statusColumn = TextCol(nameof(ChqVm.StatusText), 110, readOnly: true);
        _memoColumn = TextCol(nameof(ChqVm.Memo), 160);
        _grid.Columns.Add(_chequeNoColumn);
        _grid.Columns.Add(_bankColumn);
        _grid.Columns.Add(_branchColumn);
        _grid.Columns.Add(_dueDateColumn);
        _grid.Columns.Add(_amountColumn);
        _grid.Columns.Add(_drawerColumn);
        _grid.Columns.Add(_accountColumn);
        _grid.Columns.Add(_partyColumn);
        _grid.Columns.Add(_statusColumn);
        _grid.Columns.Add(_memoColumn);
        _grid.CellEditEnding += OnCellEditEnding;
        _grid.SelectionChanged += (_, _) => UpdateLifecycleButtons();
        _grid.PreparingCellForEdit += AttachAccountSuggestions;
        Grid.SetRow(_grid, 3);
        body.Children.Add(_grid);

        root.Children.Add(body);
        Content = root;
    }

    private void Renumber()
    {
        for (var i = 0; i < _cheques.Count; i++)
            _cheques[i].LineNo = i + 1;
    }

    private string CurrentSerialNumber() => LangDirSv.WesternDigits(_storedDocNo);

    private string CaptureEditState()
        => string.Join("\u001f",
            _txtBox.Text, _txtMemo.Text, _txtDepositBank.Text,
            _txtEndorseTo.Text, _txtEndorseParty.Text, _txtBounceFee.Text,
            string.Join("\u001e", _cheques.Select(row =>
                $"{row.ChequeNo}|{row.BankName}|{row.Branch}|{row.Drawer}|{row.AccountCode}|{row.PartyCode}|{row.Amount}|{row.DueDate:yyyy-MM-dd}|{row.Memo}")));

    private bool ConfirmDiscardEdits()
        => _saved
           || string.Equals(_editSnapshot, CaptureEditState(), StringComparison.Ordinal)
           || DlgSvc.ConfirmDestructive(
               this, T("RecordNavigation.DiscardChanges"),
               T("RecordNavigation.Title"), "Common.Discard", "Discard");

    private async Task<bool> FetchTypedBatchNumberAsync(string typed)
    {
        try
        {
            if (AppHost.Cheques is not { } service)
                throw new InvalidOperationException(T("Cheques.ServiceUnavailable"));
            var direction = _kind == ChqKind.Incoming ? ChequeDirections.In : ChequeDirections.Out;
            var batch = (await service.GetAllAsync(CurrentCompanyCode, direction: direction))
                .Where(x => string.Equals(
                    LangDirSv.WesternDigits(x.BatchDocNo), typed,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (batch.Count == 0)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                    new InvalidOperationException($"No cheque batch carries number {typed}."),
                    "ChqWin.FetchTypedBatchNumber");
                MessageBox.Show(this, T("RecordNavigation.NotFound"), T("RecordNavigation.Title"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (_saved && string.Equals(_storedDocNo, typed, StringComparison.OrdinalIgnoreCase))
            {
                _txtDocNo.Text = CurrentSerialNumber();
                return true;
            }
            if (!ConfirmDiscardEdits()) return false;

            var first = batch[0];
            _storedDocNo = LangDirSv.WesternDigits(first.BatchDocNo ?? typed);
            _txtDocNo.Text = _storedDocNo;
            _dtDate.SelectedDate = first.IssueDate?.ToDateTime(TimeOnly.MinValue) ?? AppClock.Today;
            _txtBox.Text = first.PortfolioAccountCode ?? string.Empty;
            _txtCur.Text = first.CurrencyCode;
            _txtMemo.Text = first.Notes ?? string.Empty;
            _cheques.Clear();
            var lineNo = 0;
            foreach (var cheque in batch)
            {
                _cheques.Add(new ChqVm
                {
                    EntityId = cheque.Id,
                    LineNo = ++lineNo,
                    ChequeNo = cheque.ChequeNo,
                    BankName = cheque.BankName,
                    Branch = cheque.BranchName ?? string.Empty,
                    Drawer = cheque.DrawerName ?? cheque.PartyName ?? string.Empty,
                    AccountCode = cheque.PartyAccountCode ?? string.Empty,
                    PartyCode = cheque.PartyCode ?? string.Empty,
                    Amount = cheque.Amount,
                    DueDate = cheque.DueDate.ToDateTime(TimeOnly.MinValue),
                    Status = cheque.Status,
                    Memo = cheque.Notes ?? string.Empty
                });
            }
            _saved = true;
            _btnSave.IsEnabled = false;
            _grid.IsReadOnly = true;
            RefreshSummary();
            WarnDirty = false;
            _editSnapshot = CaptureEditState();
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "ChqWin.FetchTypedBatchNumber");
            ReportFailure("FetchTypedBatchNumber", ex);
            return false;
        }
    }

    private async Task NavigateBatchesAsync(int offset)
    {
        try
        {
            if (AppHost.Cheques is not { } service) return;
            var direction = _kind == ChqKind.Incoming ? ChequeDirections.In : ChequeDirections.Out;
            var numbers = (await service.GetAllAsync(CurrentCompanyCode, direction: direction))
                .Select(x => LangDirSv.WesternDigits(x.BatchDocNo))
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, TreeHierarchy.CodeComparer)
                .ToList();
            var index = _saved
                ? numbers.FindIndex(x => string.Equals(x, CurrentSerialNumber(), StringComparison.OrdinalIgnoreCase))
                : numbers.Count;
            if (index < 0) index = numbers.Count;
            var target = ResolveSerialNavigationTarget(index, numbers.Count, offset);
            if (target >= 0 && target < numbers.Count)
                await FetchTypedBatchNumberAsync(numbers[target]);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "ChqWin.NavigateBatches");
            ReportFailure("NavigateBatches", ex);
        }
    }

    private void ResetBatch()
    {
        // Opening starts on today (the picker's initial value);
        // New/Save keep the user's chosen working date.
        var workingDate = PreservedDocumentDate(_dtDate);
        _saved = false;
        _storedDocNo = "CHQ-" + AppClock.LocalNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
        _txtDocNo.Text = _storedDocNo;
        _dtDate.SelectedDate = workingDate;
        _txtBox.Text = string.Empty;
        _txtMemo.Text = string.Empty;
        _txtDepositBank.Text = AccRepo.MatchAccount(AccRepo.ResolveBankAccount()).Account?.Code ?? string.Empty;
        _txtEndorseTo.Text = string.Empty;
        _txtEndorseParty.Text = string.Empty;
        _txtBounceFee.Text = string.Empty;
        _txtCancelReason.Text = string.Empty;
        _cheques.Clear();
        _cheques.Add(new ChqVm { LineNo = 1, DueDate = workingDate.AddDays(30) });
        _btnSave.IsEnabled = true;
        _grid.IsReadOnly = false;
        RefreshSummary();
        WarnDirty = false;
        _editSnapshot = CaptureEditState();
    }

    private void RefreshSummary()
    {
        var count = _cheques.Count;
        var total = _cheques.Sum(c => c.Amount);
        _lblTotCount.Text = $"{T("Vouchers.ChequeNo")}: {count}";
        _lblTotAmount.Text = $"{T("Invoice.Total")}: {total:N2} {_txtCur.Text}";
        _lblTotAmount.FontWeight = FontWeights.Bold;
        _lblStatus.Text = _saved ? T("Cheques.BatchSaved") : T("Cheques.BatchDraft");
        UpdateLifecycleButtons();
    }

    /// <summary>Complete lifecycle gating (Man 2026-12-25): a verb
    /// is enabled only on a saved cheque whose status legally allows
    /// it — the same transitions ChequeService enforces — so the
    /// window never offers Deposit on a cleared cheque or Cancel on
    /// a collected one. Reverse clearance (mistaken collection) is
    /// offered from Cleared in both directions.</summary>
    private void UpdateLifecycleButtons()
    {
        var row = _grid.SelectedItem as ChqVm;
        var status = row is { EntityId: not null } ? row.Status : string.Empty;
        _btnDeposit.IsEnabled = status == ChequeStatuses.InPortfolio;
        _btnClear.IsEnabled = status == ChequeStatuses.Deposited
            || (_kind == ChqKind.Outgoing && status == ChequeStatuses.Issued);
        _btnReverseClearance.IsEnabled = status == ChequeStatuses.Cleared;
        _btnBounce.IsEnabled = status is ChequeStatuses.InPortfolio
            or ChequeStatuses.Deposited or ChequeStatuses.Cleared;
        _btnEndorse.IsEnabled = status == ChequeStatuses.InPortfolio;
        _btnCancelChq.IsEnabled = status == ChequeStatuses.Issued;
    }

    /// <summary>Exchange rate for a cheque batch: 1 for the base
    /// currency, else the currency_rates master rate on or before the
    /// issue date. A foreign-currency cheque with no master rate is
    /// refused instead of silently posting at face value.</summary>
    private static decimal ResolveChequeRate(string currency, DateTime issueDate)
    {
        var rate = CardStore.ResolveEquivalence(currency, issueDate);
        if (rate is null or <= 0)
            throw new InvalidOperationException(T("Cheques.RateMissing"));
        return rate.Value;
    }

    private async Task SaveBatchAsync()
    {
        if (_saved)
        {
            MessageBox.Show(this, T("Cheques.BatchSaved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesManage))
        {
            MessageBox.Show(this, T("Cheques.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            if (AppHost.Cheques is not { } service)
                throw new InvalidOperationException(T("Cheques.ServiceUnavailable"));
            if (string.IsNullOrWhiteSpace(CurrentCompanyCode))
                throw new InvalidOperationException(T("Cheques.NoCompany"));
            if (string.IsNullOrWhiteSpace(CurrentUserId))
                throw new InvalidOperationException(T("Cheques.NoUser"));
            if (string.IsNullOrWhiteSpace(_txtBox.Text))
                throw new InvalidOperationException(T("Cheques.BoxRequired"));
            if (_dtDate.SelectedDate is not DateTime issueDate)
                throw new InvalidOperationException(T("Cheques.DateRequired"));
            var currency = _txtCur.Text.Trim().ToUpperInvariant();
            if (currency.Length != 3)
                throw new InvalidOperationException(T("Cheques.CurrencyInvalid"));

            var rows = _cheques.Where(c => c.Amount > 0 || !string.IsNullOrWhiteSpace(c.ChequeNo)).ToList();
            if (rows.Count == 0)
                throw new InvalidOperationException(T("Vouchers.NeedLines"));

            var entities = new List<Cheque>();
            foreach (var row in rows)
            {
                var entity = new Cheque
                {
                    Direction = _kind == ChqKind.Incoming ? ChequeDirections.In : ChequeDirections.Out,
                    ChequeNo = row.ChequeNo.Trim(),
                    BankName = row.BankName.Trim(),
                    BranchName = string.IsNullOrWhiteSpace(row.Branch) ? null : row.Branch.Trim(),
                    DrawerName = string.IsNullOrWhiteSpace(row.Drawer) ? null : row.Drawer.Trim(),
                    PartyName = string.IsNullOrWhiteSpace(row.Drawer) ? null : row.Drawer.Trim(),
                    PartyAccountCode = row.AccountCode.Trim(),
                    PartyCode = string.IsNullOrWhiteSpace(row.PartyCode) ? null : row.PartyCode.Trim(),
                    Amount = row.Amount,
                    CurrencyCode = currency,
                    ExchangeRate = ResolveChequeRate(currency, issueDate),
                    IssueDate = DateOnly.FromDateTime(issueDate),
                    DueDate = DateOnly.FromDateTime(row.DueDate),
                    PortfolioAccountCode = _txtBox.Text.Trim(),
                    BatchDocNo = string.IsNullOrWhiteSpace(_storedDocNo) ? null : _storedDocNo,
                    Notes = string.IsNullOrWhiteSpace(row.Memo) ? (string.IsNullOrWhiteSpace(_txtMemo.Text) ? null : _txtMemo.Text.Trim()) : row.Memo.Trim()
                };
                row.EntityId = entity.Id;
                entities.Add(entity);
            }

            var ids = await service.SaveBatchAsync(CurrentCompanyCode, entities, _txtBox.Text.Trim(), CurrentUserId,
                DateOnly.FromDateTime(issueDate),
                string.IsNullOrWhiteSpace(_txtMemo.Text) ? null : _txtMemo.Text.Trim());
            _saved = true;
            _btnSave.IsEnabled = false;
            _grid.IsReadOnly = true;
            foreach (var row in _cheques)
                if (row.EntityId.HasValue && ids.Contains(row.EntityId.Value))
                    row.Status = _kind == ChqKind.Incoming ? ChequeStatuses.InPortfolio : ChequeStatuses.Issued;
            RefreshSummary();
            WarnDirty = false;
            _editSnapshot = CaptureEditState();
            MessageBox.Show(this, T("Cheques.BatchSaved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            // Save opens the next cheque voucher on the same working
            // date, as if New were pressed after saving.
            ResetBatch();
        }
        catch (Exception ex)
        {
            ReportFailure("SaveBatch", ex);
        }
    }

    private async Task LifecycleAsync(string action)
    {
        if (_grid.SelectedItem is not ChqVm row || !row.EntityId.HasValue)
        {
            MessageBox.Show(this, T("Cheques.SelectSavedCheque"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesManage))
        {
            MessageBox.Show(this, T("Cheques.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            if (AppHost.Cheques is not { } service)
                throw new InvalidOperationException(T("Cheques.ServiceUnavailable"));
            var today = DateOnly.FromDateTime(AppClock.Today);
            switch (action)
            {
                case "Deposit":
                    if (string.IsNullOrWhiteSpace(_txtDepositBank.Text))
                        throw new InvalidOperationException(T("Cheques.DepositBankRequired"));
                    await service.DepositAsync(CurrentCompanyCode, row.EntityId.Value, _txtDepositBank.Text.Trim(), today, CurrentUserId, transitionAuthorized: AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesManage));
                    row.Status = ChequeStatuses.Deposited;
                    break;
                case "Clear":
                    // Outgoing clearance credits the paying bank typed
                    // in the header (CHQ-04); incoming ignores it and
                    // uses the recorded deposit bank.
                    await service.ClearAsync(CurrentCompanyCode, row.EntityId.Value, today, CurrentUserId,
                        string.IsNullOrWhiteSpace(_txtDepositBank.Text) ? null : _txtDepositBank.Text.Trim(), transitionAuthorized: AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesManage));
                    row.Status = ChequeStatuses.Cleared;
                    break;
                case "Bounce":
                    var bounceFee = 0m;
                    if (!string.IsNullOrWhiteSpace(_txtBounceFee.Text)
                        && (!decimal.TryParse(_txtBounceFee.Text.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture, out bounceFee)
                            && !decimal.TryParse(_txtBounceFee.Text.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out bounceFee)
                            || bounceFee < 0))
                        throw new InvalidOperationException(T("Cheques.BounceFeeInvalid"));
                    await service.BounceAsync(CurrentCompanyCode, row.EntityId.Value, today,
                        string.IsNullOrWhiteSpace(_txtMemo.Text) ? null : _txtMemo.Text.Trim(), bounceFee, CurrentUserId,
                        bounceAuthorized: AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesManage));
                    row.Status = ChequeStatuses.Bounced;
                    break;
                case "Endorse":
                    if (string.IsNullOrWhiteSpace(_txtEndorseTo.Text))
                        throw new InvalidOperationException(T("Cheques.EndorseToRequired"));
                    await service.EndorseAsync(CurrentCompanyCode, row.EntityId.Value, _txtEndorseTo.Text.Trim(), today, CurrentUserId, transitionAuthorized: AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesManage), endorsedPartyCode: string.IsNullOrWhiteSpace(_txtEndorseParty.Text) ? null : _txtEndorseParty.Text.Trim());
                    row.Status = ChequeStatuses.Endorsed;
                    break;
                case "Cancel":
                    await service.CancelOutgoingAsync(CurrentCompanyCode, row.EntityId.Value, CurrentUserId,
                        string.IsNullOrWhiteSpace(_txtCancelReason.Text) ? null : _txtCancelReason.Text.Trim(), today, transitionAuthorized: AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesManage));
                    row.Status = ChequeStatuses.Cancelled;
                    break;
                case "ReverseClearance":
                    var reason = DlgSvc.PromptText(this, T("Cheques.ReverseClearance"),
                        T("Cheques.ReverseClearanceReason"));
                    if (reason is null) return;
                    await service.ReverseClearanceAsync(CurrentCompanyCode, row.EntityId.Value, today,
                        reason, CurrentUserId,
                        transitionAuthorized: AppHost.Permissions.Has(PermCat.Vouchers.SecuritiesManage));
                    row.Status = _kind == ChqKind.Incoming
                        ? ChequeStatuses.Deposited : ChequeStatuses.Issued;
                    break;
            }
            RefreshSummary();
        }
        catch (Exception ex)
        {
            ReportFailure(action, ex);
        }
    }

    private void ReportFailure(string operation, Exception exception)
    {
        const string errorCode = "APP-2010";
        var definition = ShouTech.App.Localization.ErrorCatalog.Resolve(errorCode);
        var context = $"Operation={operation}; Window={GetType().Name}; Company={CurrentCompanyCode}";
        AppHost.Logging?.LogError("WindowPersistence",
            $"[{definition.Code}] {definition.Name} | {context} | {exception.Message}", exception);
        MessageBox.Show(this, $"[{definition.Code}] {exception.Message}", Title,
            MessageBoxButton.OK, MessageBoxImage.Error);
    }

    // ------------------------------------------------------------------
    // Print: register-style print of the batch (JrnWin A4 pattern).
    // ------------------------------------------------------------------
    private void PrintRegister()
    {
        var page = BuildPrintPage();
        var paginator = new SinglePagePaginator(page);
        var dlg = new PrintDialog();
        PrintSetSvc.ApplyTargetPageSetup(dlg, PrnTgts.ChequeForm.Key);
        if (dlg.ShowDialog() == true)
            dlg.PrintDocument(paginator, Title);
    }

    private Border BuildPrintPage()
    {
        var root = new Border { Background = Brushes.White, Padding = new Thickness(40), Width = 794, Height = 1123 };
        var stack = new StackPanel();
        root.Child = stack;
        stack.Children.Add(new TextBlock
        {
            Text = CurrentCompanyDisplay, FontSize = 18, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x4E, 0x79))
        });
        stack.Children.Add(new TextBlock
        {
            Text = T(_kind == ChqKind.Incoming ? "Cheques.IncomingTitle" : "Cheques.OutgoingTitle"),
            FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 10)
        });
        var table = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        foreach (var width in new[] { 100, 130, 130, 90, 100, 130, 90 })
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        void Cell(int row, int col, string text, bool bold = false)
        {
            var tb = new TextBlock
            {
                Text = text, FontSize = 11, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Margin = new Thickness(3, 2, 3, 2), TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(tb, row); Grid.SetColumn(tb, col); table.Children.Add(tb);
        }
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(0, 0, T("Vouchers.ChequeNo"), true); Cell(0, 1, T("Vouchers.Bank"), true);
        Cell(0, 2, T("Vouchers.Drawer"), true); Cell(0, 3, T("Vouchers.DueDate"), true);
        Cell(0, 4, T("MfgOrder.Amount"), true); Cell(0, 5, T("Vouchers.AccountCode"), true);
        Cell(0, 6, T("Vouchers.Status"), true);
        var rowIndex = 1;
        foreach (var c in _cheques)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(rowIndex, 0, c.ChequeNo); Cell(rowIndex, 1, c.BankName); Cell(rowIndex, 2, c.Drawer);
            Cell(rowIndex, 3, c.DueDateText); Cell(rowIndex, 4, c.Amount.ToString("N2", CultureInfo.InvariantCulture));
            Cell(rowIndex, 5, c.AccountCode); Cell(rowIndex, 6, c.StatusText);
            rowIndex++;
        }
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(rowIndex, 3, T("Invoice.Total"), true);
        Cell(rowIndex, 4, _cheques.Sum(c => c.Amount).ToString("N2", CultureInfo.InvariantCulture), true);
        stack.Children.Add(table);
        return root;
    }

    private sealed class SinglePagePaginator : DocumentPaginator
    {
        private readonly FrameworkElement _page;
        public SinglePagePaginator(FrameworkElement page) => _page = page;
        public override bool IsPageCountValid => true;
        public override int PageCount => 1;
        public override Size PageSize { get; set; } = new(794, 1123);
        public override IDocumentPaginatorSource Source => null!;
        public override DocumentPage GetPage(int pageNumber)
        {
            _page.Measure(PageSize);
            _page.Arrange(new Rect(PageSize));
            _page.UpdateLayout();
            return new DocumentPage(_page);
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = T(_kind == ChqKind.Incoming ? "Cheques.IncomingTitle" : "Cheques.OutgoingTitle");
        // Headers bind by column identity (the LineNo column is gone).
        _chequeNoColumn.Header = T("Vouchers.ChequeNo");
        _bankColumn.Header = T("Vouchers.Bank");
        _branchColumn.Header = T("BankCard.Branch");
        _dueDateColumn.Header = T("Vouchers.DueDate");
        _amountColumn.Header = T("MfgOrder.Amount");
        _drawerColumn.Header = T("Vouchers.Drawer");
        _accountColumn.Header = T("Vouchers.AccountCode");
        _partyColumn.Header = T("Cheques.PartyCode");
        _statusColumn.Header = T("Vouchers.Status");
        _memoColumn.Header = T("Vouchers.Memo");
        RefreshLocalizedContent(Content as DependencyObject);
        RefreshSummary();
    }

    // Account entry (owner grid spec item 5): committing the
    // ACCOUNT cell resolves a typed code or (partial) name
    // immediately when unambiguous; otherwise the chart of accounts
    // opens as the search window, pre-filtered. The cheque row
    // carries no account-name field, so a match canonicalizes the
    // code; an unresolved code is caught by save-time resolution.
    private void AttachAccountSuggestions(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (!ReferenceEquals(e.Column, _accountColumn)
            || e.EditingElement is not TextBox editor
            || e.Row.Item is not ChqVm row)
            return;

        _accountSuggest?.Detach();
        _accountSuggest = new LookupSuggest<AccRepo.AccRec>(
            editor,
            query => Task.Run<IReadOnlyList<AccRepo.AccRec>>(() =>
            {
                _accountLookupCache ??= AccRepo.LoadAll()
                    .Where(account => string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(account.Status, "Active", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                return LookupSearch.Rank(
                    _accountLookupCache,
                    query,
                    account => $"{account.Code} {account.Name} {account.NameEn}",
                    account => account.Code,
                    take: 8);
            }),
            account => $"{account.Name}  |  {account.Code}",
            account =>
            {
                row.AccountCode = account.Code;
                row.LastAccountText = account.Code;
            },
            query => ContextSearch.Account(this, query, account =>
            {
                row.AccountCode = account.Code;
                row.LastAccountText = account.Code;
                editor.Text = account.Code;
            }));
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (e.Row.Item is ChqVm row && ReferenceEquals(e.Column, _accountColumn))
                ResolveAccountEntry(row);
            RefreshSummary();
        }));
    }

    private void ResolveDepositBank()
    {
        var text = _txtDepositBank.Text.Trim();
        if (text.Length == 0)
            return;

        var match = AccRepo.MatchAccount(text);
        if (match is { Kind: AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial, Account: not null })
        {
            _txtDepositBank.Text = match.Account.Code;
            return;
        }

        var pick = CoaWin.ShowPicker(this, text);
        if (pick is not null)
            _txtDepositBank.Text = pick.Code;
    }

    private void ResolveAccountEntry(ChqVm row)
    {
        var text = row.AccountCode?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return;
        if (string.Equals(text, row.LastAccountText, StringComparison.Ordinal))
            return;
        row.LastAccountText = text;

        var match = AccRepo.MatchAccount(text);
        if (match is { Kind: AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial, Account: not null })
        {
            row.AccountCode = match.Account.Code;
            row.LastAccountText = match.Account.Code;
            return;
        }

        var pick = CoaWin.ShowPicker(this, text);
        if (pick is not null)
        {
            row.AccountCode = pick.Code;
            row.LastAccountText = pick.Code;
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

    private static DataGridTextColumn TextCol(string path, double width, bool readOnly = false, bool numeric = false)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = width,
            IsReadOnly = readOnly
        };
        if (numeric && WpfApp.Current?.TryFindResource("VisuDataGridNumericCellStyle") is Style numericStyle)
            column.CellStyle = numericStyle;
        return column;
    }

    private sealed class ChqVm : INotifyPropertyChanged
    {
        private int _lineNo;
        private string _chequeNo = "", _bankName = "", _branch = "", _drawer = "", _accCode = "", _partyCode = "", _memo = "", _status = "";
        private DateTime _dueDate = AppClock.Today;
        private decimal _amount;

        public Guid? EntityId { get; set; }
        public int LineNo { get => _lineNo; set { _lineNo = value; OnChanged(); } }
        public string ChequeNo { get => _chequeNo; set { _chequeNo = value; OnChanged(); } }
        public string BankName { get => _bankName; set { _bankName = value; OnChanged(); } }
        public string Branch { get => _branch; set { _branch = value; OnChanged(); } }
        public string Drawer { get => _drawer; set { _drawer = value; OnChanged(); } }
        public string AccountCode { get => _accCode; set { _accCode = value; OnChanged(); } }
        public string PartyCode { get => _partyCode; set { _partyCode = value; OnChanged(); } }

        /// <summary>UI state only (never persisted): the last typed
        /// account text the entry matcher already processed.</summary>
        public string? LastAccountText { get; set; }
        public string Memo { get => _memo; set { _memo = value; OnChanged(); } }
        public string Status
        {
            get => _status;
            set { _status = value; OnChanged(); OnChanged(nameof(StatusText)); }
        }

        /// <summary>Localized lifecycle status for display; the raw
        /// status code stays the persisted/transition value.</summary>
        public string StatusText => string.IsNullOrEmpty(_status)
            ? string.Empty : T("Cheques.Status" + _status);

        public DateTime DueDate { get => _dueDate; set { _dueDate = value; OnChanged(); OnChanged(nameof(DueDateText)); } }
        public string DueDateText
        {
            get => _dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            set { if (DateTime.TryParse(value, out var d)) DueDate = d; }
        }

        public decimal Amount { get => _amount; set { _amount = value; OnChanged(nameof(AmountText)); } }
        public string AmountText
        {
            get => _amount == 0 ? "" : _amount.ToString("0.##", CultureInfo.InvariantCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) Amount = v; else Amount = 0; }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
