using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

namespace ShouTech.App.Views;

public enum CshKind
{
    Receipt,
    Payment
}

/// <summary>
/// Cash voucher (RS-3): Receipt / Payment over the journal engine.
/// Save creates a balanced draft through JournalService (Receipt: Dr Box,
/// Cr lines; Payment mirrored). Posting is blocked while the header Amount
/// differs from the sum of lines (ERPNext difference rule, tolerance 0.005);
/// the difference is shown live in the footer. Posted vouchers are read-only;
/// drafts cannot be deleted (the journal engine has no draft delete) — the
/// Delete button stays disabled with an honest explanation in the status bar.
/// </summary>
public sealed class CshWin : BaseWin, IWindowMode
{
    private static readonly ConcurrentDictionary<string, CompositeFormat> RefundMemoFormats =
        new(StringComparer.Ordinal);
    protected override string? ScheduleTintName => "Mint";

    private readonly JournalService _journal;
    private readonly JournalRepository _store;

    private readonly CshKind _kind;

    /// <summary>The voucher kind this window was opened with (Step 11:
    /// the router's mode identity — Receipt and Payment are different
    /// documents and must never reactivate each other).</summary>
    public CshKind Kind => _kind;
    public string ModeKey => _kind.ToString();

    private readonly TextBox _txtDocNo = new();
    private readonly DatePicker _dtDate = new() { SelectedDate = DateTime.Today };
    private readonly TextBox _txtBox = new();
    private readonly TextBox _txtParty = new();
    private readonly TextBox _txtPartyCode = new();
    private readonly ComboBox _cbPartyKind = new();
    private readonly ComboBox _cbNature = new();
    private LookupSuggest<Party>? _partyNameSuggest;
    private LookupSuggest<Party>? _partyCodeSuggest;
    private readonly TextBox _txtAmount = new() { Text = "0.00" };
    private readonly TextBox _txtCur = new() { Text = UsrPref.Load().CurrencyCode };
    private readonly TextBox _txtRate = new() { Text = "1.00" };
    private readonly TextBox _txtRefNo = new();
    private readonly TextBox _txtCc = new();
    private readonly TextBox _txtMemo = new();
    // Supplier advances (migration 110, Payment mode only): flag the
    // voucher as an advance for one PO; posting debits Advances (1215).
    private readonly CheckBox _chkAdvance = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _txtPoNo = new();

    private readonly Button _btnNew = new();
    private readonly Button _btnLoad = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnPost = new();
    private readonly Button _btnReverse = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnAddLine = new();
    private readonly Button _btnRemoveLine = new();

    private readonly TextBlock _lblTotCalc = new();
    private readonly TextBlock _lblDiff = new();
    private readonly TextBlock _lblStatus = new();

    private readonly DataGrid _grid = new();

    // Grid columns by identity (owner grid spec): account first;
    // CostCenter/InvoiceRef/Memo are the optional (chooser) columns.
    private DataGridTextColumn _accountCodeColumn = null!;
    private DataGridTextColumn _accountNameColumn = null!;
    private DataGridTextColumn _amountColumn = null!;
    private DataGridTextColumn _costCenterColumn = null!;
    private DataGridTextColumn _invoiceRefColumn = null!;
    private DataGridTextColumn _memoColumn = null!;
    private LookupSuggest<AccRepo.AccRec>? _accountSuggest;
    private LookupSuggest<AccRepo.AccRec>? _boxAccountSuggest;
    private IReadOnlyList<AccRepo.AccRec>? _accountLookupCache;
    private readonly Button _btnColumns = new();

    private readonly ObservableCollection<CshLineVm> _lines = new();
    private Guid? _currentJournalId;
    private string? _installmentScheduleId;
    private bool _isPosted;
    private string _storedDocNo = string.Empty;
    private string _editSnapshot = string.Empty;

    public CshWin(CshKind kind, JournalService journal, JournalRepository store)
    {
        _kind = kind;
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Width = 1100;
        Height = 700;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        _dtDate.SelectedDateChanged += async (_, _) => await RefreshInstallmentRateAsync();
        ApplyLocalizedText();
        ResetVoucher();
        Loaded += OnLoaded;
    }

    /// <summary>Loads the exact receipt or payment voucher selected by a report drill-through.</summary>
    public async Task<bool> OpenVoucherAsync(Guid journalEntryId)
    {
        if (journalEntryId == Guid.Empty)
            return false;

        var (journal, store, _, _) = RequireJournalContext();
        var companyId = await store.ResolveCompanyIdAsync(CurrentCompanyCode);
        var snapshot = await journal.FindByIdAsync(companyId, journalEntryId);
        var sourceNumber = snapshot?.SourceDocNo ?? snapshot?.DocumentNumber;
        if (snapshot is null || string.IsNullOrWhiteSpace(sourceNumber))
            return false;

        _dtDate.SelectedDate = snapshot.EntryDate.ToDateTime(TimeOnly.MinValue);
        return await LoadVoucherAsync(sourceNumber, suppressNotFound: true, confirmDiscard: false);
    }

    /// <summary>
    /// Prepares a new receipt draft from an installment schedule row.
    /// The cash/bank account is debited and the target account is credited.
    /// No journal is created or posted until the user saves/posts the voucher.
    /// </summary>
    public async Task PrepareInstallmentReceiptAsync(
        string customerPartyCode,
        decimal installmentAmount,
        int installmentNumber,
        string installmentReference,
        string currencyCode,
        string scheduleId)
    {
        if (_kind != CshKind.Receipt)
            throw new InvalidOperationException("Installment collection must open a receipt voucher.");
        if (string.IsNullOrWhiteSpace(customerPartyCode))
            throw new ArgumentException("The installment customer code is required.", nameof(customerPartyCode));
        if (string.IsNullOrWhiteSpace(scheduleId))
            throw new ArgumentException("The installment schedule identity is required.", nameof(scheduleId));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(installmentAmount, 0m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(installmentNumber);
        var currency = (currencyCode ?? string.Empty).Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            throw new ArgumentException("A valid three-letter currency code is required.", nameof(currencyCode));

        var customer = PartyLedgerSvc.ResolveParty(customerPartyCode.Trim(), "C")
            ?? throw new InvalidOperationException($"Customer '{customerPartyCode.Trim()}' could not be resolved in the current company.");
        var settlementCode = PartyLedgerSvc.ResolveCustomerSettlementAccount(customer.LedgerId, customerPartyCode.Trim());
        var match = AccRepo.MatchAccount(settlementCode);
        if (match.Account is null
            || match.Kind is not (AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial)
            || !string.Equals(match.Account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(match.Account.Status, "Active", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The customer's settlement account must resolve to an active postable account.");

        ResetVoucher();
        _installmentScheduleId = scheduleId.Trim();
        var payerName = customer.Name;
        _txtParty.Text = payerName;
        _txtPartyCode.Text = customerPartyCode.Trim();
        _cbPartyKind.SelectedIndex = 0;
        _txtCur.Text = currency;
        await RefreshInstallmentRateAsync();
        _txtRefNo.Text = $"INS:{scheduleId.Trim()}";
        _txtRefNo.IsReadOnly = true;
        var sourceReference = (installmentReference ?? string.Empty).Trim();
        _txtMemo.Text = string.IsNullOrWhiteSpace(sourceReference)
            ? $"Payment from {payerName.Trim()} for installment {installmentNumber}"
            : $"Payment from {payerName.Trim()} for installment {installmentNumber} ({sourceReference})";
        _txtAmount.Text = CompanyNumberFormat.FormatMoney(installmentAmount, CultureInfo.CurrentCulture);

        var line = _lines[0];
        line.AccountCode = match.Account.Code;
        line.AccountName = AccountDisplayName(match.Account);
        line.LastAccountText = line.AccountName;
        line.Amount = installmentAmount;
        line.Memo = _txtMemo.Text;

        for (var i = 0; i < _cbNature.Items.Count; i++)
        {
            if (_cbNature.Items[i] is ComboBoxItem item
                && item.Tag is AccountingTransactionNature nature
                && nature == AccountingTransactionNature.CustomerSettlement)
            {
                _cbNature.SelectedIndex = i;
                break;
            }
        }

        SetReadOnly(false);
        _txtCur.IsReadOnly = true;
        _txtRate.IsReadOnly = true;
        RefreshCalculations();
        WarnDirty = true;
        _editSnapshot = CaptureEditState();
    }

    /// <summary>
    /// Prepares a customer refund as a normal payment voucher. The customer
    /// ledger is debited and the selected cash/bank account is credited.
    /// The original receipt remains posted and is referenced in the memo.
    /// </summary>
    public async Task PrepareInstallmentRefundAsync(
        string customerPartyCode,
        decimal refundAmount,
        int installmentNumber,
        string installmentReference,
        string currencyCode,
        string scheduleId,
        string originalReceiptNo)
    {
        if (_kind != CshKind.Payment)
            throw new InvalidOperationException("Installment refunds must use a payment voucher.");
        if (string.IsNullOrWhiteSpace(customerPartyCode))
            throw new ArgumentException("The installment customer code is required.", nameof(customerPartyCode));
        if (string.IsNullOrWhiteSpace(scheduleId))
            throw new ArgumentException("The installment schedule identity is required.", nameof(scheduleId));
        if (string.IsNullOrWhiteSpace(originalReceiptNo))
            throw new ArgumentException("The original receipt number is required.", nameof(originalReceiptNo));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(refundAmount, 0m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(installmentNumber);
        var currency = (currencyCode ?? string.Empty).Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            throw new ArgumentException("A valid three-letter currency code is required.", nameof(currencyCode));

        var customer = PartyLedgerSvc.ResolveParty(customerPartyCode.Trim(), "C")
            ?? throw new InvalidOperationException($"Customer '{customerPartyCode.Trim()}' could not be resolved in the current company.");
        var settlementCode = PartyLedgerSvc.ResolveCustomerSettlementAccount(customer.LedgerId, customerPartyCode.Trim());
        var match = AccRepo.MatchAccount(settlementCode);
        if (match.Account is null
            || match.Kind is not (AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial)
            || !string.Equals(match.Account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(match.Account.Status, "Active", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The customer's settlement account must resolve to an active postable account.");

        ResetVoucher();
        _installmentScheduleId = scheduleId.Trim();
        var customerName = customer.Name;
        _txtParty.Text = customerName;
        _txtPartyCode.Text = customerPartyCode.Trim();
        _cbPartyKind.SelectedIndex = 0;
        _txtCur.Text = currency;
        await RefreshInstallmentRateAsync();
        _txtRefNo.Text = $"INS-RETURN:{scheduleId.Trim()}:{originalReceiptNo.Trim()}";
        _txtRefNo.IsReadOnly = true;
        var sourceReference = (installmentReference ?? string.Empty).Trim();
        var memoTemplate = T("Installments.RefundMemo");
        var memoFormat = RefundMemoFormats.GetOrAdd(
            memoTemplate,
            static template => CompositeFormat.Parse(template));
        _txtMemo.Text = string.Format(
            CultureInfo.CurrentCulture,
            memoFormat,
            customerName.Trim(),
            installmentNumber,
            originalReceiptNo.Trim())
            + (string.IsNullOrWhiteSpace(sourceReference) ? string.Empty : $" ({sourceReference})");
        _txtAmount.Text = CompanyNumberFormat.FormatMoney(refundAmount, CultureInfo.CurrentCulture);

        var line = _lines[0];
        line.AccountCode = match.Account.Code;
        line.AccountName = AccountDisplayName(match.Account);
        line.LastAccountText = line.AccountName;
        line.Amount = refundAmount;
        line.Memo = _txtMemo.Text;

        for (var i = 0; i < _cbNature.Items.Count; i++)
        {
            if (_cbNature.Items[i] is ComboBoxItem item
                && item.Tag is AccountingTransactionNature nature
                && nature == AccountingTransactionNature.CustomerSettlement)
            {
                _cbNature.SelectedIndex = i;
                break;
            }
        }

        SetReadOnly(false);
        _txtCur.IsReadOnly = true;
        _txtRate.IsReadOnly = true;
        RefreshCalculations();
        WarnDirty = true;
        _editSnapshot = CaptureEditState();
    }

    /// <summary>
    /// Prepares the opposite customer receipt voucher that cancels a posted
    /// installment refund. The original payment voucher remains posted and
    /// is explicitly referenced by its voucher number.
    /// </summary>
    public async Task PrepareInstallmentRefundCancellationAsync(
        string customerPartyCode,
        decimal cancellationAmount,
        int installmentNumber,
        string currencyCode,
        string scheduleId,
        string originalRefundVoucherNo)
    {
        if (_kind != CshKind.Receipt)
            throw new InvalidOperationException("An installment refund cancellation must use a receipt voucher.");
        if (string.IsNullOrWhiteSpace(customerPartyCode))
            throw new ArgumentException("The installment customer code is required.", nameof(customerPartyCode));
        if (string.IsNullOrWhiteSpace(scheduleId))
            throw new ArgumentException("The installment schedule identity is required.", nameof(scheduleId));
        if (string.IsNullOrWhiteSpace(originalRefundVoucherNo))
            throw new ArgumentException("The original refund voucher number is required.", nameof(originalRefundVoucherNo));
        if (cancellationAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(cancellationAmount));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(installmentNumber);
        var currency = (currencyCode ?? string.Empty).Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            throw new ArgumentException("A valid three-letter currency code is required.", nameof(currencyCode));

        var customer = PartyLedgerSvc.ResolveParty(customerPartyCode.Trim(), "C")
            ?? throw new InvalidOperationException($"Customer '{customerPartyCode.Trim()}' could not be resolved in the current company.");
        var settlementCode = PartyLedgerSvc.ResolveCustomerSettlementAccount(customer.LedgerId, customerPartyCode.Trim());
        var match = AccRepo.MatchAccount(settlementCode);
        if (match.Account is null
            || match.Kind is not (AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial)
            || !string.Equals(match.Account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(match.Account.Status, "Active", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The customer's settlement account must resolve to an active postable account.");

        ResetVoucher();
        _installmentScheduleId = scheduleId.Trim();
        var customerName = customer.Name;
        _txtParty.Text = customerName;
        _txtPartyCode.Text = customerPartyCode.Trim();
        _cbPartyKind.SelectedIndex = 0;
        _txtCur.Text = currency;
        await RefreshInstallmentRateAsync();
        _txtRefNo.Text = $"INS-RETURN-CANCEL:{scheduleId.Trim()}:{originalRefundVoucherNo.Trim()}";
        _txtRefNo.IsReadOnly = true;
        _txtMemo.Text = $"Cancel installment refund voucher No. {originalRefundVoucherNo.Trim()} for installment {installmentNumber} ({customerName.Trim()}).";
        _txtAmount.Text = CompanyNumberFormat.FormatMoney(cancellationAmount, CultureInfo.CurrentCulture);

        var line = _lines[0];
        line.AccountCode = match.Account.Code;
        line.AccountName = AccountDisplayName(match.Account);
        line.LastAccountText = line.AccountName;
        line.Amount = cancellationAmount;
        line.Memo = _txtMemo.Text;

        for (var i = 0; i < _cbNature.Items.Count; i++)
        {
            if (_cbNature.Items[i] is ComboBoxItem item
                && item.Tag is AccountingTransactionNature nature
                && nature == AccountingTransactionNature.CustomerSettlement)
            {
                _cbNature.SelectedIndex = i;
                break;
            }
        }

        SetReadOnly(false);
        _txtRefNo.IsReadOnly = true;
        _txtAmount.IsReadOnly = true;
        _txtCur.IsReadOnly = true;
        _txtRate.IsReadOnly = true;
        RefreshCalculations();
        WarnDirty = true;
        _editSnapshot = CaptureEditState();
    }

    private async Task RefreshInstallmentRateAsync()
    {
        if (string.IsNullOrWhiteSpace(_installmentScheduleId) || _store is null)
            return;
        if (!_dtDate.SelectedDate.HasValue)
        {
            _txtRate.Text = "0";
            return;
        }

        try
        {
            var companyId = await _store.ResolveCompanyIdAsync(CurrentCompanyCode);
            var rate = await _store.ResolveDatedExchangeRateAsync(
                companyId,
                _txtCur.Text.Trim(),
                DateOnly.FromDateTime(_dtDate.SelectedDate.Value));
            _txtRate.Text = rate.ToString("0.########", CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            _txtRate.Text = "0";
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private void PopulateNatureOptions()
    {
        _cbNature.Items.Clear();
        var options = _kind == CshKind.Receipt
            ? new[]
            {
                (AccountingTransactionNature.Sale, "AccountingClassification.Sale"),
                (AccountingTransactionNature.OtherIncome, "AccountingClassification.OtherIncome"),
                (AccountingTransactionNature.InterestIncome, "AccountingClassification.InterestIncome"),
                (AccountingTransactionNature.ForeignExchangeGain, "AccountingClassification.ForeignExchangeGain"),
                (AccountingTransactionNature.CustomerSettlement, "AccountingClassification.CustomerSettlement")
            }
            : new[]
            {
                (AccountingTransactionNature.Purchase, "AccountingClassification.Purchase"),
                (AccountingTransactionNature.OtherExpense, "AccountingClassification.OtherExpense"),
                (AccountingTransactionNature.ForeignExchangeLoss, "AccountingClassification.ForeignExchangeLoss"),
                (AccountingTransactionNature.CustomerSettlement, "AccountingClassification.CustomerSettlement"),
                (AccountingTransactionNature.SupplierSettlement, "AccountingClassification.SupplierSettlement")
            };

        foreach (var (nature, key) in options)
            _cbNature.Items.Add(new ComboBoxItem { Content = T(key), Tag = nature });
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Vouchers.View))
        {
            MessageBox.Show(this, T("CashVoucher.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnLoad, "Vouchers.Load");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnPost, "Vouchers.Post");
        StyleButton(_btnReverse, "Vouchers.Reverse");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnPrint, "Invoice.Print");
        StyleButton(_btnAddLine, "Invoice.AddLine");
        StyleButton(_btnRemoveLine, "Invoice.RemoveLine");
        _btnDelete.IsEnabled = false; // Enabled when a voucher is loaded.

        _btnNew.Click += (_, _) =>
        {
            if (ConfirmDiscardEdits()) ResetVoucher();
        };
        _btnLoad.Click += async (_, _) => await FetchTypedVoucherNumberAsync(
            LangDirSv.WesternDigits(_txtDocNo.Text.Trim()));
        _btnSave.Click += async (_, _) => await SaveVoucherAsync();
        _btnPost.Click += async (_, _) => await PostVoucherAsync();
        _btnReverse.Click += async (_, _) => await ReverseVoucherAsync();
        _btnDelete.Click += (_, _) => DeleteVoucher();
        _btnPrint.Click += (_, _) => PrintVoucher();
        _btnAddLine.Click += (_, _) =>
        {
            var l = new CshLineVm { LineNo = _lines.Count + 1 };
            _lines.Add(l);
            _grid.SelectedItem = l;
            _grid.ScrollIntoView(l);
        };
        _btnRemoveLine.Click += (_, _) =>
        {
            if (_grid.SelectedItem is CshLineVm selected && _lines.Count > 1)
            {
                _lines.Remove(selected);
                RenumberLines();
                RefreshCalculations();
            }
        };
        _txtAmount.TextChanged += (_, _) => RefreshCalculations();

        foreach (var b in new[] { _btnNew, _btnLoad, _btnSave, _btnPost, _btnReverse, _btnDelete, _btnPrint, _btnAddLine, _btnRemoveLine })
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
        DockPanel.SetDock(_lblTotCalc, Dock.Left);
        DockPanel.SetDock(_lblStatus, Dock.Right);
        footerContent.Children.Add(_lblTotCalc);
        footerContent.Children.Add(_lblStatus);
        var amountForm = CreateFormGrid(1);
        _txtAmount.Width = 110;
        AddFormField(amountForm, 0, 0, "Vouchers.Amount", _txtAmount);
        amountForm.Width = 240;
        amountForm.Margin = new Thickness(0, 0, 0, 2);
        F2Ui.CompactHeaderFields(amountForm);

        var footerStack = new StackPanel();
        footerStack.Children.Add(amountForm);
        footerStack.Children.Add(footerContent);
        footerStack.Children.Add(_lblDiff);
        footer.Child = footerStack;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(actionBar);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Compact voucher header: four primary fields only. The serial
        // number remains in the shared navigation strip; secondary fields
        // live in the collapsed details section so the schedule gets the
        // same working space as invoice entry.
        var headerForm = CreateFormGrid(4);
        AddFormField(headerForm, 0, 0, "Vouchers.Date", _dtDate);
        AddFormField(headerForm, 0, 1, "Vouchers.Treasury", _txtBox);
        AddFormField(headerForm, 0, 2, _kind == CshKind.Receipt ? "Vouchers.ReceivedFrom" : "Vouchers.PaidTo", _txtParty);
        AddFormField(headerForm, 0, 3, "AccountingClassification.Nature", _cbNature);

        var detailsForm = CreateFormGrid(4);
        AddFormField(detailsForm, 0, 0, "Vouchers.Currency", _txtCur);
        AddFormField(detailsForm, 0, 1, "Vouchers.ExchangeRate", _txtRate);
        AddFormField(detailsForm, 0, 2, "Vouchers.RefNo", _txtRefNo);
        AddFormField(detailsForm, 0, 3, "Vouchers.CostCenter", _txtCc);
        AddFormField(detailsForm, 1, 0, "Vouchers.Memo", _txtMemo, spanPairs: 4);
        // Step 4: the party is a real lookup against the canonical party
        // master (code + kind), not free text — a resolved party makes the
        // voucher settle party_ledger at posting (see PartyLedgerSvc).
        _cbPartyKind.Items.Add(new ComboBoxItem { Tag = "C" });
        _cbPartyKind.Items.Add(new ComboBoxItem { Tag = "S" });
        _cbPartyKind.SelectedIndex = _kind == CshKind.Receipt ? 0 : 1;
        _cbNature.SelectedIndex = -1;
        AddFormField(detailsForm, 2, 0, "Vouchers.PartyCode", _txtPartyCode);
        AddFormField(detailsForm, 2, 1, "Vouchers.PartyKind", _cbPartyKind);
        if (_kind == CshKind.Payment)
        {
            AddFormField(detailsForm, 3, 0, "Vouchers.AdvanceForPo", _chkAdvance);
            AddFormField(detailsForm, 3, 1, "Vouchers.PurchaseOrderNo", _txtPoNo);
        }
        PopulateNatureOptions();

        F2Ui.CompactHeaderFields(headerForm);
        F2Ui.CompactHeaderFields(detailsForm);
        var detailsExpander = new Expander
        {
            Header = T("Common.More"),
            Content = detailsForm,
            IsExpanded = false,
            Margin = new Thickness(0, 2, 0, 0)
        };
        var headerContent = new StackPanel();
        headerContent.Children.Add(headerForm);
        headerContent.Children.Add(detailsExpander);
        var headerHost = F2Ui.HeaderHost(headerContent);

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

        async Task<IReadOnlyList<Party>> SearchVoucherPartiesAsync(string query)
        {
            if (PartyKind == PartyKinds.Customer && !AppHost.Permissions.Has(PermCat.Customers.View))
                return Array.Empty<Party>();
            if (PartyKind == PartyKinds.Supplier
                && !AppHost.Permissions.Has(PermCat.Purchasing.OrderView)
                && !AppHost.Permissions.Has(PermCat.Purchasing.OrderCreate))
                return Array.Empty<Party>();
            var service = AppHost.MasterCards;
            return service is null
                ? Array.Empty<Party>()
                : await service.SearchPartiesAsync(CurrentCompanyCode, PartyKind, query);
        }

        string PartySuggestionText(Party party)
        {
            var name = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(party.NameAr) ? party.NameAr : party.NameEn;
            return $"{name}  |  {party.Code}  |  {party.Phone}  |  {party.Mobile}  |  {party.Address}";
        }

        void WireVoucherPartySuggestions()
        {
            _partyNameSuggest?.Detach();
            _partyCodeSuggest?.Detach();
            _partyNameSuggest = new LookupSuggest<Party>(_txtParty, SearchVoucherPartiesAsync, PartySuggestionText, ApplyVoucherParty,
                query => ContextSearch.Party(this, PartyKind, query, ApplyVoucherParty));
            _partyCodeSuggest = new LookupSuggest<Party>(_txtPartyCode, SearchVoucherPartiesAsync, PartySuggestionText, ApplyVoucherParty,
                query => ContextSearch.Party(this, PartyKind, query, ApplyVoucherParty));
        }

        void ApplyVoucherParty(Party party)
        {
            var name = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(party.NameAr) ? party.NameAr : party.NameEn;
            _partyNameSuggest?.Detach();
            _partyCodeSuggest?.Detach();
            _txtPartyCode.Text = party.Code;
            _txtParty.Text = name;
            WireVoucherPartySuggestions();
        }

        WireVoucherPartySuggestions();
        var recordBar = CreateRecordNumberBar(
            _txtDocNo,
            offset => { _ = NavigateVouchersAsync(offset); },
            FetchTypedVoucherNumberAsync,
            CurrentSerialNumber);
        Grid.SetRow(recordBar, 0);
        body.Children.Add(recordBar);
        Grid.SetRow(headerHost, 1);
        body.Children.Add(headerHost);

        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");
        _grid.ItemsSource = _lines;
        // The schedule always offers the next line: filling the last
        // row appends a fresh blank one (central behavior).
        DataGridTableBehavior.EnableTrailingBlankRow(
            _grid,
            () => new CshLineVm { LineNo = _lines.Count + 1 },
            item => item is CshLineVm vm && string.IsNullOrWhiteSpace(vm.AccountCode) && vm.Amount == 0,
            () => !_grid.IsReadOnly);
        // Excel-like grid (owner spec item 1): line numbers live in
        // the fixed row-header column now; the LineNo data column is
        // dropped from the grid (LineNo is still maintained in code
        // and persisted as before). Account first (item 5), then the
        // amount, then the optional chooser columns (item 4).
        GridEngine.ApplyStandard(_grid, "TableSurfaceBrush", "TableAlternateRowBrush");
        GridEngine.ApplyDocumentAccent(
            _grid,
            _kind == CshKind.Receipt ? "GridAccentReceiptBrush" : "GridAccentPaymentBrush");
        _accountNameColumn = TextCol(nameof(CshLineVm.AccountName), 220);
        _accountCodeColumn = TextCol(nameof(CshLineVm.AccountCode), 120, readOnly: true);
        _amountColumn = TextCol(nameof(CshLineVm.AmountText), 110);
        if (TryFindResource("VisuDataGridNumericCellStyle") is Style cshNumStyle)
            _amountColumn.CellStyle = cshNumStyle;
        _costCenterColumn = TextCol(nameof(CshLineVm.CostCenter), 110);
        _invoiceRefColumn = TextCol(nameof(CshLineVm.InvoiceRef), 100);
        _memoColumn = TextCol(nameof(CshLineVm.Memo), 200);
        // Account name is the primary search/entry column. The matched
        // account code is populated automatically and remains visible.
        _grid.Columns.Add(_accountNameColumn);
        _grid.Columns.Add(_accountCodeColumn);
        _grid.Columns.Add(_amountColumn);
        _grid.Columns.Add(_costCenterColumn);
        _grid.Columns.Add(_invoiceRefColumn);
        _grid.Columns.Add(_memoColumn);
        ApplySavedColumnLayout();
        GridEngine.ApplyFillColumns(_grid, _accountNameColumn, _memoColumn);

        _grid.CellEditEnding += OnCellEditEnding;
        _grid.PreparingCellForEdit += AttachAccountSuggestions;

        // Column chooser at the END of the grid header strip.
        var chooserStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 2)
        };
        FlowAlign.SetAlignEnd(chooserStrip, true);
        StyleButton(_btnColumns, "Common.Columns");
        _btnColumns.Click += OnColumnsClick;
        chooserStrip.Children.Add(_btnColumns);
        var gridHost = new DockPanel
        {
            LastChildFill = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.MinWidth = 0;
        DockPanel.SetDock(chooserStrip, Dock.Top);
        gridHost.Children.Add(chooserStrip);
        gridHost.Children.Add(_grid);

        Grid.SetRow(gridHost, 2);
        body.Children.Add(gridHost);

        root.Children.Add(body);
        Content = root;
    }

    private void RenumberLines()
    {
        for (var i = 0; i < _lines.Count; i++)
            _lines[i].LineNo = i + 1;
    }

    private string CurrentSerialNumber() => LangDirSv.WesternDigits(_storedDocNo);

    private string CaptureEditState()
        => string.Join("\u001f",
            _txtBox.Text, _txtParty.Text, _txtPartyCode.Text, _txtAmount.Text,
            _txtRefNo.Text, _txtCc.Text, _txtMemo.Text, _txtPoNo.Text,
            _chkAdvance.IsChecked?.ToString() ?? string.Empty,
            (_cbNature.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty,
            string.Join("\u001e", _lines.Select(line =>
                $"{line.AccountCode}|{line.Amount}|{line.CostCenter}|{line.InvoiceRef}|{line.Memo}")));

    private bool ConfirmDiscardEdits()
        => string.Equals(_editSnapshot, CaptureEditState(), StringComparison.Ordinal)
           || DlgSvc.ConfirmDestructive(
               this, T("RecordNavigation.DiscardChanges"),
               T("RecordNavigation.Title"), "Common.Discard", "Discard");

    private IEnumerable<string> TypedNumberCandidates(string typed)
    {
        yield return typed;
        if (long.TryParse(typed, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var number))
        {
            var prefix = _kind == CshKind.Receipt ? "RCV" : "PAY";
            yield return $"{prefix}-{number.ToString(CultureInfo.InvariantCulture)}";
            yield return $"{prefix}-{number.ToString("D4", CultureInfo.InvariantCulture)}";
        }
    }

    private async Task<bool> FetchTypedVoucherNumberAsync(string typed)
    {
        foreach (var candidate in TypedNumberCandidates(typed).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await LoadVoucherAsync(candidate, suppressNotFound: true, confirmDiscard: true))
                return true;
        }
        AppHost.Errors.Report(ErrorCodes.NavigationFailed,
            new InvalidOperationException($"No voucher record carries number {typed}."),
            "CshWin.FetchTypedVoucherNumber");
        MessageBox.Show(this, T("RecordNavigation.NotFound"), T("RecordNavigation.Title"),
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>The next sequential receipt or payment voucher number from its
    /// independent company-scoped series. A failure is reported through the
    /// error catalog and leaves the field empty rather than falling
    /// back to a fabricated timestamp number.</summary>
    private string AllocateVoucherNumber()
    {
        try
        {
            if (_store is not { } store)
                throw new InvalidOperationException("The journal store is not initialized.");
            return store.PreviewDocumentNumber(
                CurrentCompanyCode, _kind == CshKind.Receipt ? "RCV" : "PAY",
                DateOnly.FromDateTime(DateTime.Today));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NumberingAllocationFailed, ex, "CshWin.AllocateVoucherNumber");
            return string.Empty;
        }
    }

    private void ResetVoucher()
    {
        _installmentScheduleId = null;
        _currentJournalId = null;
        _isPosted = false;
        _storedDocNo = LangDirSv.WesternDigits(AllocateVoucherNumber());
        _txtDocNo.Text = _storedDocNo;
        _txtDocNo.IsReadOnly = false;
        _txtRefNo.IsReadOnly = false;
        _dtDate.SelectedDate = DateTime.Today;
        var cashDisplay = AccRepo.ResolveCashAccount();
        _txtBox.Text = AccRepo.MatchAccount(cashDisplay).Account?.Code ?? string.Empty;
        _txtParty.Text = string.Empty;
        _txtPartyCode.Text = string.Empty;
        _chkAdvance.IsChecked = false;
        _txtPoNo.Text = string.Empty;
        _cbPartyKind.SelectedIndex = _kind == CshKind.Receipt ? 0 : 1;
        _cbNature.SelectedIndex = -1;
        _btnReverse.IsEnabled = false;
        _btnDelete.IsEnabled = false;
        _txtAmount.Text = "0.00";
        _txtRefNo.Text = string.Empty;
        _txtCc.Text = string.Empty;
        _txtMemo.Text = string.Empty;
        _lines.Clear();
        _lines.Add(new CshLineVm { LineNo = 1 });
        _btnSave.IsEnabled = true;
        _btnPost.IsEnabled = true;
        SetReadOnly(false);
        RefreshCalculations();
        WarnDirty = false;
        _editSnapshot = CaptureEditState();
    }

    private void SetReadOnly(bool readOnly)
    {
        _grid.IsReadOnly = readOnly;
        _dtDate.IsEnabled = !readOnly;
        _txtBox.IsReadOnly = readOnly;
        _txtParty.IsReadOnly = readOnly;
        _txtPartyCode.IsReadOnly = readOnly;
        _txtPoNo.IsReadOnly = readOnly;
        _chkAdvance.IsEnabled = !readOnly;
        _cbPartyKind.IsEnabled = !readOnly;
        _cbNature.IsEnabled = !readOnly;
        _txtAmount.IsReadOnly = readOnly;
        _txtCur.IsReadOnly = readOnly;
        _txtRate.IsReadOnly = readOnly;
        _txtRefNo.IsReadOnly = readOnly
            || _txtRefNo.Text.StartsWith("INS:", StringComparison.Ordinal)
            || _txtRefNo.Text.StartsWith("INS-RETURN:", StringComparison.Ordinal);
        _txtCc.IsReadOnly = readOnly;
        _txtMemo.IsReadOnly = readOnly;
        _btnAddLine.IsEnabled = !readOnly;
        _btnRemoveLine.IsEnabled = !readOnly;
    }

    private decimal LinesTotal() => _lines.Sum(l => l.Amount);

    private decimal HeaderAmount()
        => decimal.TryParse(_txtAmount.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ||
           decimal.TryParse(_txtAmount.Text, NumberStyles.Any, CultureInfo.CurrentCulture, out v) ? v : 0m;

    private void RefreshCalculations()
    {
        var sum = LinesTotal();
        var header = HeaderAmount();
        var diff = header - sum;
        _lblTotCalc.Text = $"{T("Invoice.Total")}: {sum:N2} {_txtCur.Text}";
        _lblDiff.Text = Math.Abs(diff) <= 0.005m
            ? $"{T("Vouchers.Balanced")} (0.00)"
            : $"{T("Vouchers.Difference")}: {diff:N2} {_txtCur.Text}";
        _lblDiff.FontWeight = Math.Abs(diff) <= 0.005m ? FontWeights.Normal : FontWeights.SemiBold;
        _lblStatus.Text = $"{T("Invoice.Status")}: {(_isPosted ? T("Invoice.StatusPosted") : T("Invoice.StatusDraft"))} · {T("CashVoucher.DeleteUnavailable")}";
    }

    private (JournalService Journal, JournalRepository Store, Guid CompanyId, string Actor) RequireJournalContext()
    {
        if (string.IsNullOrWhiteSpace(CurrentCompanyCode))
            throw new InvalidOperationException(T("CashVoucher.NoCompany"));
        if (string.IsNullOrWhiteSpace(CurrentUserId))
            throw new InvalidOperationException(T("CashVoucher.NoUser"));
        if (_store is not { } store || _journal is not { } journal)
            throw new InvalidOperationException(T("CashVoucher.ServiceUnavailable"));
        return (journal, store, Guid.Empty, CurrentUserId);
    }

    private async Task SaveVoucherAsync()
    {
        if (_currentJournalId.HasValue)
        {
            MessageBox.Show(this, T("CashVoucher.AlreadySaved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!AppHost.Permissions.Has(PermCat.Vouchers.Create))
        {
            MessageBox.Show(this, T("CashVoucher.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            var (journal, store, _, actor) = RequireJournalContext();
            if (_dtDate.SelectedDate is not DateTime selectedDate)
                throw new InvalidOperationException(T("CashVoucher.DateRequired"));
            if (string.IsNullOrWhiteSpace(_storedDocNo))
                throw new InvalidOperationException(T("CashVoucher.DocNoRequired"));
            if (string.IsNullOrWhiteSpace(_txtBox.Text))
                throw new InvalidOperationException(T("CashVoucher.BoxRequired"));
            if (string.IsNullOrWhiteSpace(_txtMemo.Text) && string.IsNullOrWhiteSpace(_txtParty.Text))
                throw new InvalidOperationException(T("CashVoucher.MemoRequired"));
            var currency = _txtCur.Text.Trim().ToUpperInvariant();
            if (currency.Length != 3 || !currency.All(char.IsAsciiLetter)
                || !CardStore.LoadCurrencies().Any(c => string.Equals(c.Code, currency, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(T("CashVoucher.CurrencyInvalid"));
            if (!decimal.TryParse(_txtRate.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) &&
                !decimal.TryParse(_txtRate.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out rate))
                throw new InvalidOperationException(T("CashVoucher.RateInvalid"));
            if (rate <= 0)
                throw new InvalidOperationException(T("CashVoucher.RateInvalid"));
            var invalidLine = _lines.FirstOrDefault(l => l.Amount <= 0
                && (!string.IsNullOrWhiteSpace(l.AccountCode) || !string.IsNullOrWhiteSpace(l.Memo) || !string.IsNullOrWhiteSpace(l.InvoiceRef)));
            if (invalidLine is not null)
                throw new InvalidOperationException($"{T("Vouchers.Amount")} — {invalidLine.LineNo}");
            var validLines = _lines.Where(l => l.Amount > 0).ToList();
            if (validLines.Count == 0)
                throw new InvalidOperationException(T("Vouchers.NeedLines"));

            // Options -> Warnings: confirm on save, duplicate
            // account, narration, cost-center imbalance, date.
            if (!ConfirmSaveGate(false)) return;
            var cashFacts = validLines.Select(l => new ShouTech.Domain.JournalLineFact(
                l.AccountCode ?? string.Empty,
                string.IsNullOrWhiteSpace(l.Memo) ? _txtMemo.Text : l.Memo,
                string.IsNullOrWhiteSpace(l.CostCenter) ? _txtCc.Text : l.CostCenter,
                _kind == CshKind.Receipt ? 0m : l.Amount,
                _kind == CshKind.Receipt ? l.Amount : 0m));
            if (!ConfirmWarnings(WarnGate.JournalWarnings(
                    cashFacts, DateOnly.FromDateTime(selectedDate))))
                return;

            var companyId = await store.ResolveCompanyIdAsync(CurrentCompanyCode);
            var boxId = await store.ResolveAccountIdAsync(companyId, _txtBox.Text.Trim());
            var requests = new List<JournalLineRequest>();
            var total = 0m;
            foreach (var line in validLines)
            {
                // An advance voucher's settlement line is the Advances
                // account by definition; default an empty account to it
                // (posting re-validates the debit lands on 1215 exactly).
                if (_chkAdvance.IsChecked == true && string.IsNullOrWhiteSpace(line.AccountCode))
                    line.AccountCode = GlAccounts.SupplierAdvances;
                if (string.IsNullOrWhiteSpace(line.AccountCode))
                    throw new InvalidOperationException($"{T("Vouchers.AccountCode")} — {line.LineNo}");
                var accountId = await store.ResolveAccountIdAsync(companyId, line.AccountCode.Trim());
                line.AccountName = await store.ResolveAccountNameAsync(companyId, line.AccountCode.Trim());
                var cc = string.IsNullOrWhiteSpace(line.CostCenter) ? _txtCc.Text.Trim() : line.CostCenter.Trim();
                var note = string.IsNullOrWhiteSpace(line.Memo) ? _txtMemo.Text.Trim() : line.Memo.Trim();
                total += line.Amount;
                requests.Add(_kind == CshKind.Receipt
                    ? new JournalLineRequest(accountId, 0m, line.Amount, note, cc, string.IsNullOrWhiteSpace(line.InvoiceRef) ? null : line.InvoiceRef.Trim())
                    : new JournalLineRequest(accountId, line.Amount, 0m, note, cc, string.IsNullOrWhiteSpace(line.InvoiceRef) ? null : line.InvoiceRef.Trim()));
            }
            // Box line last for payments / first-equivalent balancing entry:
            // the journal engine only requires balance, order is presentational.
            var boxNote = string.IsNullOrWhiteSpace(_txtMemo.Text) ? _txtParty.Text.Trim() : _txtMemo.Text.Trim();
            requests.Insert(0, _kind == CshKind.Receipt
                ? new JournalLineRequest(boxId, total, 0m, boxNote, _txtCc.Text.Trim())
                : new JournalLineRequest(boxId, 0m, total, boxNote, _txtCc.Text.Trim()));

            // Step 4: a party code, when given, must resolve against the
            // canonical party master BEFORE anything is saved — an
            // unresolved code blocks the voucher instead of silently
            // posting a GL-only entry with a free-text name (B-03/L-7).
            PartyLedgerSvc.VoucherPartyLink? partyLink = null;
            if (_chkAdvance.IsChecked == true && string.IsNullOrWhiteSpace(_txtPartyCode.Text))
                throw new InvalidOperationException(T("CashVoucher.AdvanceSupplierOnly"));
            if (!string.IsNullOrWhiteSpace(_txtPartyCode.Text))
            {
                var resolved = PartyLedgerSvc.ResolveParty(_txtPartyCode.Text.Trim(), PartyKind)
                    ?? throw new InvalidOperationException($"{T("CashVoucher.PartyNotFound")}: {_txtPartyCode.Text.Trim()}");
                long? advancePoId = null;
                string? advancePoNo = null;
                if (_chkAdvance.IsChecked == true)
                {
                    // Advance marking (Y1): the PO must resolve in this
                    // company, be Posted, and belong to the same supplier
                    // — posting enforces all of it again in-transaction.
                    if (_kind != CshKind.Payment || PartyKind != "S")
                        throw new InvalidOperationException(T("CashVoucher.AdvanceSupplierOnly"));
                    advancePoNo = _txtPoNo.Text.Trim();
                    var po = PartyLedgerSvc.ResolvePurchaseOrder(advancePoNo)
                        ?? throw new InvalidOperationException($"{T("CashVoucher.PurchaseOrderNotFound")}: {advancePoNo}");
                    if (po.PartyId != resolved.LedgerId || po.Status != "Posted")
                        throw new InvalidOperationException($"{T("CashVoucher.AdvancePoInvalid")}: {advancePoNo}");
                    advancePoId = po.DocId;
                }
                partyLink = new PartyLedgerSvc.VoucherPartyLink(
                    PartyKind, resolved.LedgerId, _txtPartyCode.Text.Trim(),
                    _kind == CshKind.Receipt ? "RCV" : "PAY", _storedDocNo, total, currency,
                    PoDocId: advancePoId, IsAdvance: advancePoId is not null, PoDocNo: advancePoNo);
                if (string.IsNullOrWhiteSpace(_txtParty.Text))
                    _txtParty.Text = resolved.Name;
            }

            if (_cbNature.SelectedItem is not ComboBoxItem natureItem ||
                natureItem.Tag is not AccountingTransactionNature declaredNature)
                throw new InvalidOperationException(T("AccountingClassification.NatureRequired"));
            if (partyLink is not null && declaredNature is not (AccountingTransactionNature.CustomerSettlement or AccountingTransactionNature.SupplierSettlement))
                throw new InvalidOperationException(T("AccountingClassification.PartyMustBeSettlement"));
            if (_chkAdvance.IsChecked == true && declaredNature != AccountingTransactionNature.SupplierSettlement)
                throw new InvalidOperationException(T("AccountingClassification.AdvanceMustBeSettlement"));

            var description = string.IsNullOrWhiteSpace(_txtMemo.Text)
                ? $"{(_kind == CshKind.Receipt ? T("Vouchers.ReceiptTitle") : T("Vouchers.PaymentTitle"))} — {_txtParty.Text.Trim()}"
                : _txtMemo.Text.Trim();
            // G23: the party link travels INTO the draft creation, so
            // JournalRepository writes voucher_party_links inside the
            // same transaction as the draft — no separate-connection
            // write afterwards, no link-less draft on a crash.
            var id = await journal.CreateDraftAsync(
                companyId, DateOnly.FromDateTime(selectedDate), description, actor, requests,
                referenceNumber: string.IsNullOrWhiteSpace(_txtRefNo.Text) ? null : _txtRefNo.Text.Trim(),
                currencyCode: currency, exchangeRate: rate,
                documentNumber: null,
                partyLink: partyLink?.ToRequest(CurrentCompanyCode),
                sourceDocType: _kind == CshKind.Receipt ? "RCV" : "PAY",
                classificationRequest: new AccountingClassificationRequest(
                    _kind == CshKind.Receipt ? AccountingSourceKind.CustomerReceipt
                        : PartyKind == "C" ? AccountingSourceKind.CustomerRefund : AccountingSourceKind.SupplierPayment,
                    declaredNature));
            WarnDirty = false;
            _currentJournalId = id;
            var saved = await journal.FindByIdAsync(companyId, id);
            if (!string.IsNullOrWhiteSpace(saved?.DocumentNumber))
            {
                _storedDocNo = LangDirSv.WesternDigits(saved.DocumentNumber);
                _txtDocNo.Text = _storedDocNo;
            }
            _editSnapshot = CaptureEditState();
            _btnSave.IsEnabled = false;
            SetReadOnly(true);
            RefreshCalculations();
            MessageBox.Show(this, $"{T("Vouchers.Saved")}\n{id:D}", Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("SaveDraft", ex);
        }
    }

    private async Task PostVoucherAsync()
    {
        if (_isPosted) return;
        if (!AppHost.Permissions.Has(PermCat.Vouchers.Post))
        {
            MessageBox.Show(this, T("CashVoucher.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // ERPNext difference rule: header Amount must equal the sum of lines.
        var diff = HeaderAmount() - LinesTotal();
        if (Math.Abs(diff) > 0.005m)
        {
            MessageBox.Show(this,
                $"{T("CashVoucher.AmountMismatch")}: {diff:N2} {_txtCur.Text.Trim()}",
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            if (!_currentJournalId.HasValue)
            {
                await SaveVoucherAsync();
                if (!_currentJournalId.HasValue) return;
            }
            if (_journal is not { } journal)
                throw new InvalidOperationException(T("CashVoucher.ServiceUnavailable"));
            if (string.IsNullOrWhiteSpace(CurrentUserId))
                throw new InvalidOperationException(T("CashVoucher.NoUser"));
            if (!AskConfirm("Vouchers.ConfirmPost")) return;
            var budgetWarnings = await journal.PostAsync(_currentJournalId.Value, CurrentUserId);
            _isPosted = true;
            _btnPost.IsEnabled = false;
            _btnReverse.IsEnabled = false;
            SetReadOnly(true);
            RefreshCalculations();
            if (budgetWarnings.Count > 0)
            {
                // Phase B 055: Warn-mode budget overruns (see JrnWin).
                var warningText = string.Join(Environment.NewLine, budgetWarnings.Select(w =>
                    Tf("Budget.WarningLine", w.BudgetName, w.Horizon, w.Overage)));
                MessageBox.Show(this, warningText, T("Budget.WarningTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                MessageBox.Show(this, T("Vouchers.Posted"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            ReportFailure("Post", ex);
        }
    }

    private async Task ReverseVoucherAsync()
    {
        if (!_currentJournalId.HasValue || !_isPosted) return;
        if (!AppHost.Permissions.Has(PermCat.Vouchers.Reverse))
        {
            MessageBox.Show(this, T("CashVoucher.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            if (_journal is not { } journal)
                throw new InvalidOperationException(T("CashVoucher.ServiceUnavailable"));
            if (string.IsNullOrWhiteSpace(CurrentUserId))
                throw new InvalidOperationException(T("CashVoucher.NoUser"));
            if (!AskConfirm("Vouchers.ConfirmReverse")) return;
            // The shared reversal core mirrors the voucher's party_ledger
            // settlement in the same transaction (migration 061 link), so
            // the party balance restores with the GL.
            await journal.ReverseAsync(_currentJournalId.Value, CurrentUserId);
            _btnReverse.IsEnabled = false;
            _btnPost.IsEnabled = false;
            RefreshCalculations();
            MessageBox.Show(this, T("Vouchers.Reversed"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportFailure("Reverse", ex);
        }
    }

    /// <summary>Soft delete (SOFT_DELETE_STUDY): the voucher moves to
    /// the recycle bin; DocBinSvc reverses its posting effects while it
    /// is binned and reinstates them on restore. The form resets.</summary>
    private void DeleteVoucher()
    {
        if (!_currentJournalId.HasValue) return;
        if (!AppHost.Permissions.Has(PermCat.Vouchers.Delete))
        {
            MessageBox.Show(this, T("CashVoucher.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!AskConfirm("RecycleBin.ConfirmDeleteJournal")) return;
        try
        {
            DocBinSvc.SoftDeleteJournal(_currentJournalId.Value,
                string.IsNullOrWhiteSpace(CurrentUserId) ? "system" : CurrentUserId);
            MessageBox.Show(this, T("RecycleBin.MovedToBin"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            ResetVoucher();
        }
        catch (Exception ex)
        {
            ReportFailure("Delete", ex);
        }
    }

    private async Task NavigateVouchersAsync(int offset)
    {
        try
        {
            var (journal, store, _, _) = RequireJournalContext();
            var companyId = await store.ResolveCompanyIdAsync(CurrentCompanyCode);
            var prefix = _kind == CshKind.Receipt ? "RCV" : "PAY";
            var target = await journal.FindAdjacentDocumentNumberAsync(
                companyId, _storedDocNo, prefix, offset);
            if (string.IsNullOrWhiteSpace(target)
                || string.Equals(target, _storedDocNo, StringComparison.OrdinalIgnoreCase))
            {
                _txtDocNo.Text = CurrentSerialNumber();
                return;
            }
            await LoadVoucherAsync(target, suppressNotFound: false, confirmDiscard: true);
        }
        catch (Exception ex)
        {
            _txtDocNo.Text = CurrentSerialNumber();
            ReportFailure("Navigate", ex);
        }
    }

    private async Task<bool> LoadVoucherAsync(
        string documentNumber,
        bool suppressNotFound,
        bool confirmDiscard)
    {
        documentNumber = LangDirSv.WesternDigits(documentNumber.Trim());
        if (string.IsNullOrWhiteSpace(documentNumber))
        {
            if (!suppressNotFound)
                MessageBox.Show(this, T("CashVoucher.DocNoRequired"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        try
        {
            var (journal, store, _, _) = RequireJournalContext();
            var companyId = await store.ResolveCompanyIdAsync(CurrentCompanyCode);
            var snapshot = await journal.FindByDocumentNumberAsync(companyId, documentNumber, DateOnly.FromDateTime(_dtDate.SelectedDate ?? DateTime.Today));
            if (snapshot is null)
            {
                if (suppressNotFound) return false;
                throw new InvalidOperationException($"{T("CashVoucher.NotFound")}: {documentNumber}");
            }
            if (_currentJournalId == snapshot.Id)
            {
                _txtDocNo.Text = CurrentSerialNumber();
                return true;
            }
            if (confirmDiscard && !ConfirmDiscardEdits())
                return false;
            _currentJournalId = snapshot.Id;
            _storedDocNo = LangDirSv.WesternDigits(snapshot.DocumentNumber ?? documentNumber);
            _txtDocNo.Text = _storedDocNo;
            _isPosted = snapshot.Status != JournalEntryStatus.Draft;
            var link = PartyLedgerSvc.LoadVoucherLink(snapshot.Id);
            if (link is not null)
            {
                _txtPartyCode.Text = link.PartyCode;
                _txtParty.Text = PartyLedgerSvc.ResolveParty(link.PartyCode, link.PartyKind)?.Name ?? string.Empty;
                _cbPartyKind.SelectedIndex = link.PartyKind == "S" ? 1 : 0;
                _chkAdvance.IsChecked = link.IsAdvance;
                _txtPoNo.Text = link.PoDocNo ?? string.Empty;
            }
            _btnReverse.IsEnabled = false;
            _btnDelete.IsEnabled = snapshot.Status != JournalEntryStatus.Reversed;
            _dtDate.SelectedDate = snapshot.EntryDate.ToDateTime(TimeOnly.MinValue);
            _txtRefNo.Text = snapshot.ReferenceNumber ?? string.Empty;
            _txtRefNo.IsReadOnly = snapshot.ReferenceNumber?.StartsWith("INS:", StringComparison.Ordinal) == true
                || snapshot.ReferenceNumber?.StartsWith("INS-RETURN:", StringComparison.Ordinal) == true;
            _txtCur.Text = snapshot.CurrencyCode;
            _txtRate.Text = snapshot.ExchangeRate.ToString("0.########", CultureInfo.InvariantCulture);
            _txtMemo.Text = snapshot.Description;
            var storedNature = snapshot.Classification?.Nature;
            _cbNature.SelectedItem = _cbNature.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is AccountingTransactionNature value && value == storedNature);

            // The box line is the single Debit line on a receipt (Credit on a
            // payment) whose amount equals the total of the remaining lines.
            var lines = snapshot.Lines.OrderBy(l => l.LineNumber).ToList();
            var total = lines.Sum(l => Math.Max(l.Debit, l.Credit));
            JournalEntryLineSnapshot? boxLine = null;
            foreach (var candidate in lines)
            {
                var amount = _kind == CshKind.Receipt ? candidate.Debit : candidate.Credit;
                var rest = lines.Where(l => l != candidate).Sum(l => _kind == CshKind.Receipt ? l.Credit : l.Debit);
                if (amount > 0 && Math.Abs(amount - rest) <= 0.005m) { boxLine = candidate; break; }
            }
            _lines.Clear();
            var lineNo = 0;
            foreach (var line in lines)
            {
                if (boxLine is not null && line == boxLine)
                {
                    _txtBox.Text = line.AccountCode;
                    continue;
                }
                _lines.Add(new CshLineVm
                {
                    LineNo = ++lineNo,
                    AccountCode = line.AccountCode,
                    AccountName = line.AccountName,
                    Amount = _kind == CshKind.Receipt ? line.Credit : line.Debit,
                    CostCenter = line.CostCenter ?? string.Empty,
                    InvoiceRef = line.InvoiceRef ?? string.Empty,
                    Memo = line.Note ?? string.Empty
                });
            }
            if (_lines.Count == 0 && lines.Count > 0)
            {
                // Fallback: no box line identified — show every line.
                _txtBox.Text = string.Empty;
                lineNo = 0;
                foreach (var line in lines)
                    _lines.Add(new CshLineVm
                    {
                        LineNo = ++lineNo,
                        AccountCode = line.AccountCode,
                        AccountName = line.AccountName,
                        Amount = Math.Max(line.Debit, line.Credit),
                        CostCenter = line.CostCenter ?? string.Empty,
                        InvoiceRef = line.InvoiceRef ?? string.Empty,
                        Memo = line.Note ?? string.Empty
                    });
            }
            var partyLinesTotal = _lines.Sum(l => l.Amount);
            _txtAmount.Text = CompanyNumberFormat.FormatMoney(partyLinesTotal > 0 ? partyLinesTotal : total / 2, CultureInfo.CurrentCulture);
            _btnSave.IsEnabled = false;
            _btnPost.IsEnabled = snapshot.Status == JournalEntryStatus.Draft;
            _txtDocNo.IsReadOnly = false;
            SetReadOnly(true);
            RefreshCalculations();
            WarnDirty = false;
            _editSnapshot = CaptureEditState();
            return true;
        }
        catch (Exception ex)
        {
            ReportFailure("LoadByDocumentNumber", ex);
            return false;
        }
    }

    private void ReportFailure(string operation, Exception exception)
    {
        if (exception is AppError appError)
        {
            // Coded business blocks (e.g. ACC-5007/5008 cost-center rules at
            // posting): localized catalog message, not the raw text.
            AppHost.Errors.Report(appError.Code, appError, $"CshWin.{operation}");
            var info = AppHost.Errors.Resolve(appError.Code, appError.Args.ToArray());
            var body = info.Message;
            if (!string.IsNullOrWhiteSpace(info.Hint))
                body += $"{Environment.NewLine}{Environment.NewLine}{info.Hint}";
            body += $"{Environment.NewLine}{Environment.NewLine}(Error {info.Code})";
            MessageBox.Show(this, body, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        const string errorCode = "APP-2010";
        var definition = ShouTech.App.Localization.ErrorCatalog.Resolve(errorCode);
        var context = $"Operation={operation}; Window={GetType().Name}; Company={CurrentCompanyCode}";
        AppHost.Logging?.LogError("WindowPersistence",
            $"[{definition.Code}] {definition.Name} | {context} | {exception.Message}", exception);
        AppHost.Logging?.LogOperation("WindowPersistence", "DatabaseOperationFailed",
            $"Code={definition.Code}; {context}; Error={exception.Message}");
        MessageBox.Show(this, $"[{definition.Code}] {exception.Message}", Title,
            MessageBoxButton.OK, MessageBoxImage.Error);
    }

    // ------------------------------------------------------------------
    // Print: formal voucher (JrnWin A4 pattern) with amount in words.
    // ------------------------------------------------------------------
    private void PrintVoucher()
    {
        var page = BuildPrintPage();
        var paginator = new SinglePagePaginator(page);
        var dlg = new PrintDialog();
        // Options-governed print behaviour (§3.3): default printer +
        // the per-user voucher copy count.
        PrintSetSvc.ApplyDialogSettings(dlg, UsrPref.Load().PrintVoucherCopies);
        PrintSetSvc.ApplyTargetPageSetup(dlg, PrnTgts.CashVoucher.Key);
        if (dlg.ShowDialog() == true)
            dlg.PrintDocument(paginator, string.IsNullOrWhiteSpace(_storedDocNo) ? Title : _storedDocNo);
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
            Text = T(_kind == CshKind.Receipt ? "Vouchers.ReceiptTitle" : "Vouchers.PaymentTitle"),
            FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 10)
        });
        void Meta(string labelKey, string value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            row.Children.Add(new TextBlock { Text = T(labelKey) + ": ", FontWeight = FontWeights.SemiBold, FontSize = 12 });
            row.Children.Add(new TextBlock { Text = value, FontSize = 12 });
            stack.Children.Add(row);
        }
        Meta("Vouchers.VoucherNo", _storedDocNo);
        Meta("Vouchers.Date", (_dtDate.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Meta("Vouchers.Treasury", _txtBox.Text.Trim());
        Meta(_kind == CshKind.Receipt ? "Vouchers.ReceivedFrom" : "Vouchers.PaidTo", _txtParty.Text.Trim());
        Meta("Vouchers.RefNo", _txtRefNo.Text.Trim());
        Meta("Vouchers.Memo", _txtMemo.Text.Trim());

        var table = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        foreach (var width in new[] { 36, 110, 200, 100, 110, 160 })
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
        Cell(0, 0, "#", true); Cell(0, 1, T("Vouchers.AccountCode"), true); Cell(0, 2, T("Vouchers.AccountName"), true);
        Cell(0, 3, T("MfgOrder.Amount"), true); Cell(0, 4, T("Vouchers.CostCenter"), true); Cell(0, 5, T("Vouchers.Memo"), true);
        var rowIndex = 1;
        foreach (var line in _lines)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(rowIndex, 0, line.LineNo.ToString(CultureInfo.InvariantCulture));
            Cell(rowIndex, 1, line.AccountCode);
            Cell(rowIndex, 2, line.AccountName);
            Cell(rowIndex, 3, CompanyNumberFormat.FormatMoney(line.Amount, CultureInfo.CurrentCulture));
            Cell(rowIndex, 4, line.CostCenter);
            Cell(rowIndex, 5, line.Memo);
            rowIndex++;
        }
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(rowIndex, 2, T("Invoice.Total"), true);
        Cell(rowIndex, 3, CompanyNumberFormat.FormatMoney(LinesTotal(), CultureInfo.CurrentCulture), true);
        stack.Children.Add(table);

        stack.Children.Add(new TextBlock
        {
            Text = $"{T("CashVoucher.AmountInWords")}: {NumWords.ToWords(HeaderAmount() > 0 ? HeaderAmount() : LinesTotal(), _txtCur.Text.Trim())}",
            FontSize = 12, FontStyle = FontStyles.Italic, Margin = new Thickness(0, 16, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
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
        Title = T(_kind == CshKind.Receipt ? "Vouchers.ReceiptTitle" : "Vouchers.PaymentTitle");
        foreach (var item in _cbNature.Items.OfType<ComboBoxItem>())
        {
            var key = item.Tag switch
            {
                AccountingTransactionNature.Sale => "AccountingClassification.Sale",
                AccountingTransactionNature.Purchase => "AccountingClassification.Purchase",
                AccountingTransactionNature.OtherIncome => "AccountingClassification.OtherIncome",
                AccountingTransactionNature.OtherExpense => "AccountingClassification.OtherExpense",
                AccountingTransactionNature.InterestIncome => "AccountingClassification.InterestIncome",
                AccountingTransactionNature.ForeignExchangeGain => "AccountingClassification.ForeignExchangeGain",
                AccountingTransactionNature.ForeignExchangeLoss => "AccountingClassification.ForeignExchangeLoss",
                AccountingTransactionNature.CustomerSettlement => "AccountingClassification.CustomerSettlement",
                AccountingTransactionNature.SupplierSettlement => "AccountingClassification.SupplierSettlement",
                _ => "AccountingClassification.Nature"
            };
            item.Content = T(key);
        }
        // Headers bind by column identity (chooser-safe).
        _accountCodeColumn.Header = T("Vouchers.AccountCode");
        _accountNameColumn.Header = T("Vouchers.AccountName");
        _amountColumn.Header = T("MfgOrder.Amount");
        _costCenterColumn.Header = T("Vouchers.CostCenter");
        _invoiceRefColumn.Header = T("Vouchers.RefNo");
        _memoColumn.Header = T("Vouchers.Memo");
        if (_cbPartyKind.Items.Count == 2)
        {
            if (_cbPartyKind.Items[0] is ComboBoxItem customer) customer.Content = T("CustCard.Customer");
            if (_cbPartyKind.Items[1] is ComboBoxItem supplier) supplier.Content = T("CustCard.Supplier");
        }
        RefreshLocalizedContent(Content as DependencyObject);
        RefreshCalculations();
    }

    // ------------------------------------------------------------------
    // Account entry (owner grid spec item 5, mirroring material
    // entry): committing the ACCOUNT cell resolves a typed code or
    // (partial) name immediately when unambiguous; otherwise the
    // chart of accounts opens as the search window, pre-filtered.
    // ------------------------------------------------------------------

    private void AttachAccountSuggestions(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (!ReferenceEquals(e.Column, _accountNameColumn)
            || e.EditingElement is not TextBox editor
            || e.Row.Item is not CshLineVm line)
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
            AccRepo.FormatAccountDisplay,
            account =>
            {
                var displayName = AccountDisplayName(account);
                ApplyAccount(line, account.Code, displayName);
                editor.Text = displayName;
            },
            query => ContextSearch.Account(this, query, account =>
            {
                var displayName = AccountDisplayName(account);
                ApplyAccount(line, account.Code, displayName);
                editor.Text = displayName;
            }));
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        WarnDirty = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (e.Row.Item is CshLineVm line && ReferenceEquals(e.Column, _accountNameColumn))
                ResolveAccountEntry(line);
            RefreshCalculations();
        }));
    }

    private void ResolveAccountEntry(CshLineVm line)
    {
        var text = line.AccountName?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return;
        if (string.Equals(text, line.LastAccountText, StringComparison.Ordinal))
            return;
        line.LastAccountText = text;

        var match = AccRepo.MatchAccount(text);
        if (match is { Kind: AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial, Account: not null })
        {
            ApplyAccount(line, match.Account.Code, AccountDisplayName(match.Account));
            return;
        }

        var pick = CoaWin.ShowPicker(this, text);
        if (pick is not null)
        {
            ApplyAccount(line, pick.Code, pick.DisplayName);
        }
        else if (string.IsNullOrWhiteSpace(line.AccountName))
        {
            _lblStatus.Text = Tf("Vouchers.AccountNotMatched", text);
        }
    }

    private static void ApplyAccount(CshLineVm line, string code, string displayName)
    {
        line.AccountCode = code;
        line.AccountName = displayName;
        line.LastAccountText = displayName;
    }

    private static string AccountDisplayName(AccRepo.AccRec account)
        => string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
            ? (!string.IsNullOrWhiteSpace(account.Name) ? account.Name : account.NameEn)
            : (!string.IsNullOrWhiteSpace(account.NameEn) ? account.NameEn : account.Name);

    // ------------------------------------------------------------------
    // Optional columns (spec item 4) via the shared ColChsWin;
    // per-user persistence through WinPref (scope per voucher kind).
    // ------------------------------------------------------------------

    private sealed record OptionalColumn(string Key, DataGridColumn Column, string HeaderKey);

    private List<OptionalColumn> OptionalColumns() => new()
    {
        new("CostCenter", _costCenterColumn, "Vouchers.CostCenter"),
        new("InvoiceRef", _invoiceRefColumn, "Vouchers.RefNo"),
        new("Memo", _memoColumn, "Vouchers.Memo"),
    };

    private string ColumnScope()
    {
        var user = AppState.CurrentUser?.Username ?? "anonymous";
        var company = AppState.CurrentCompanyCode ?? "no-company";
        return $"{company}/{user}/Vch:CshWin:{_kind}";
    }

    private void ApplySavedColumnLayout()
    {
        var saved = WinPref.LoadReportColumns(ColumnScope());
        if (saved is null || saved.Count == 0)
            return;
        var optionals = OptionalColumns();
        foreach (var rec in saved)
        {
            var opt = optionals.FirstOrDefault(o => string.Equals(o.Key, rec.Key, StringComparison.Ordinal));
            if (opt is null)
                continue;
            opt.Column.Visibility = rec.Visible ? Visibility.Visible : Visibility.Collapsed;
            opt.Column.DisplayIndex = 3 + Math.Max(0, rec.Order);
            if (rec.Width is >= 30 and <= 600)
                opt.Column.Width = new DataGridLength(rec.Width);
        }
    }

    private void OnColumnsClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var optionals = OptionalColumns();
            var items = optionals
                .OrderBy(o => o.Column.DisplayIndex)
                .Select(o => new ColChsWin.Item
                {
                    Key = o.Key,
                    Header = T(o.HeaderKey),
                    Visible = o.Column.Visibility == Visibility.Visible,
                    Locked = false
                })
                .ToList();
            var win = new ColChsWin(items) { Owner = this };
            if (win.ShowDialog() != true || win.Result is null)
                return;

            var recs = new List<WinPref.ColumnRec>();
            for (var i = 0; i < win.Result.Count; i++)
            {
                var chosen = win.Result[i];
                var opt = optionals.First(o => string.Equals(o.Key, chosen.Key, StringComparison.Ordinal));
                opt.Column.Visibility = chosen.Visible ? Visibility.Visible : Visibility.Collapsed;
                opt.Column.DisplayIndex = 3 + i;
                recs.Add(new WinPref.ColumnRec
                {
                    Key = opt.Key,
                    Visible = chosen.Visible,
                    Order = i,
                    Width = opt.Column.ActualWidth > 0 ? opt.Column.ActualWidth : opt.Column.Width.Value
                });
            }
            WinPref.SaveReportColumns(ColumnScope(), recs);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CshWin.OnColumnsClick");
        }
    }

    private string PartyKind => _cbPartyKind.SelectedIndex == 1 ? "S" : "C";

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

    private static DataGridTextColumn TextCol(string path, double width, bool readOnly = false)
        => new()
        {
            Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = width,
            IsReadOnly = readOnly
        };

    private sealed class CshLineVm : INotifyPropertyChanged
    {
        private int _lineNo;
        private string _accCode = "", _accName = "", _costCenter = "", _invoiceRef = "", _memo = "";
        private decimal _amount;

        public int LineNo { get => _lineNo; set { _lineNo = value; OnChanged(); } }
        public string AccountCode { get => _accCode; set { _accCode = value; OnChanged(); } }

        /// <summary>UI state only (never persisted): the last typed
        /// account text the entry matcher already processed.</summary>
        public string? LastAccountText { get; set; }
        public string AccountName { get => _accName; set { _accName = value; OnChanged(); } }
        public string CostCenter { get => _costCenter; set { _costCenter = value; OnChanged(); } }
        public string InvoiceRef { get => _invoiceRef; set { _invoiceRef = value; OnChanged(); } }
        public string Memo { get => _memo; set { _memo = value; OnChanged(); } }

        public decimal Amount { get => _amount; set { _amount = value; OnChanged(nameof(AmountText)); } }
        public string AmountText
        {
            get => _amount == 0 ? "" : CompanyNumberFormat.FormatMoney(_amount, CultureInfo.CurrentCulture);
            set { if (decimal.TryParse(value, NumberStyles.Any, CultureInfo.CurrentCulture, out var v) || decimal.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) Amount = v; else Amount = 0; }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
