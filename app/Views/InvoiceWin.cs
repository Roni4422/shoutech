using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Interaction;
using ShouTech.App.Reporting;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;

using ShouTech.Domain;
using ShouTech.Domain.Entities;
namespace ShouTech.App.Views;

/// <summary>
/// Shared editor for sales, purchase, return, and related commercial documents.
/// Header / footer layout follows Phoenix-style invoice windows:
/// right payment & document fields, middle party/rep/warehouse, left cost centre & accounts,
/// footer totals (lines total, invoice value, paid / discount, payment, remaining / extra, net).
/// </summary>
public sealed class InvoiceWin : BaseWin, IWindowMode, IInfoContextProvider
{
    protected override string? ScheduleTintName => "Mint";

    // Bottom-bar essentials stay visible; the rest overflow to More.
    protected override string[]? EssentialActionKeys => new[]
    {
        "Common.New", "Common.Save", "Invoice.Post", "Invoice.Print", "Common.Close"
    };

    private readonly InvDoc _doc;
    private readonly ObservableCollection<LineVm> _lines = new();

    // ---- Right header (document + payment) ----
    private readonly ComboBox _cmbPayment = new();
    private readonly TextBox _txtDocNo = new();
    private string _previewDocNo = string.Empty;
    private string _editSnapshot = string.Empty;
    private readonly DatePicker _dtDate = new() { SelectedDate = AppClock.Today };
    /// <summary>Y3: payment due date — purchase invoices only (migration
    /// 094). Left empty, SaveDraft derives it from the supplier's payment
    /// terms; the picked value is persisted on purchase_documents.due_date
    /// and drives the due-date payable aging.</summary>
    private readonly DatePicker _dtDueDate = new();
    private readonly TextBox _txtCurrency = new();
    /// <summary>Currency equivalence: loaded from the
    /// currency_rates master as of the document date through FxRates
    /// and persisted on the document's exchange_rate column; a manual
    /// value overrides the master rate for this document.</summary>
    private readonly TextBox _txtEquivalence = new();
    /// <summary>Tax lookup field (owner header spec 2026-12-01): shows
    /// the chosen tax code; typing matches company_tax_rules codes by
    /// code or name, the search button opens the code picker. The
    /// rate always comes from the chosen code.</summary>
    private readonly TextBox _txtTax = new();
    /// <summary>Tax system selector at the invoice tax field: the
    /// country tax program (Jordan, KSA, ...) this document is taxed
    /// under, chosen from the database tax_programs table. Defaults to
    /// the company's default tax system; the code lookup below it is
    /// filtered by the chosen system.</summary>
    private readonly ComboBox _cmbTaxSystem = new();
    private IReadOnlyList<TaxSvc.TaxProgramRec> _taxPrograms = Array.Empty<TaxSvc.TaxProgramRec>();
    private readonly DataGridTextColumn _taxCodeColumn = new();

    // Grid-spec columns (owner spec 2026-11-24 15:07): the five core
    // columns are fixed in spec order (name, qty, unit, price, total);
    // the rest are optional and managed by the column chooser with
    // per-user persistence (WinPref).
    private DataGridTextColumn _descColumn = new();
    private DataGridTextColumn _qtyColumn = new();
    private DataGridTextColumn _unitColumn = new();
    private DataGridTextColumn _priceColumn = new();
    private DataGridTextColumn _lineTotalColumn = new();
    private DataGridTextColumn _codeColumn = new();
    private DataGridTextColumn _discountColumn = new();
    private DataGridTextColumn _taxRateColumn = new();
    private DataGridTextColumn _warehouseColumn = new();
    private DataGridTextColumn _notesColumn = new();
    private DataGridTextColumn _barcodeColumn = new();
    private DataGridTextColumn _unitFactorColumn = new();
    // Item information / specification columns (Man 2026-12-25):
    // hidden by default, added or removed by right-clicking a
    // table header; populated from the item card, never typed.
    private readonly List<DataGridTextColumn> _infoColumns = new();
    private readonly List<Button> _navButtons = new();
    private Grid? _docNoHost;
    private readonly Button _btnColumns = new();
    private readonly Button _btnCollect = new();
    private readonly TextBox _txtQuickSearch = new();
    private string _lastGridSearch = string.Empty;
    private Expander? _extraFields;
    private readonly Button _btnAdditionalFields = new();
    private readonly TextBlock _lblAudit = new() { Margin = new Thickness(8, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<TaxSvc.TaxCodeRec> _taxCodes = Array.Empty<TaxSvc.TaxCodeRec>();
    private readonly TextBox _txtReceiptNo = new();
    private readonly TextBox _txtReference = new();
    private readonly TextBox _txtBranch = new();
    private readonly TextBox _txtInsurance = new();
    private readonly TextBox _txtSupplierCreditNoteRef = new();
    private readonly ComboBox _cmbReturnReason = new();
    private readonly TextBox _txtPrintCount = new() { IsReadOnly = true };
    /// <summary>G4: quotation validity deadline — shown ONLY for the
    /// Quotation kind (the StockTransfer target-warehouse pattern) and
    /// round-tripped through InvDoc.ValidTill / InvRepo.</summary>
    private readonly DatePicker _dtValidTill = new();

    // ---- Middle header ----
    /// <summary>Single customer/supplier lookup field (owner header
    /// spec 2026-12-01): exact code or unique partial match resolves
    /// against parties; the search button opens PartySearchWin. The
    /// resolved code/name/id live on the document.</summary>
    private readonly TextBox _txtParty = new();
    private readonly TextBox _txtSalesRep = new();
    private readonly TextBox _txtWarehouse = new();
    /// <summary>Step 9: destination warehouse — StockTransfer mode only.
    /// Persisted on the document (migration 064) and consumed by
    /// StkPost.PostTransfer when the transfer posts.</summary>
    private readonly TextBox _txtTargetWarehouse = new();

    // ---- Left header (accounts) ----
    private readonly TextBox _txtCostCenter = new();
    private readonly TextBox _txtPartyAccount = new();
    private readonly TextBox _txtGoodsAccount = new();
    private IReadOnlyList<AccRepo.AccRec>? _accountLookupCache;
    private readonly object _lookupCacheLock = new();
    private IReadOnlyList<CardStore.LookupRec>? _salesRepLookupCache;
    private IReadOnlyList<CardStore.LookupRec>? _warehouseLookupCache;
    private IReadOnlyList<CardStore.LookupRec>? _costCenterLookupCache;
    private LookupSuggest<MatRepo.MatLookupRec>? _itemSuggest;

    // ---- Export header (W5, migration 102) ----
    /// <summary>Export section: shown ONLY for sales invoices (the
    /// ValidTill / target-warehouse conditional-field pattern); the
    /// fields themselves appear only while the Export flag is on.
    /// Round-tripped through InvDoc / InvRepo.</summary>
    private readonly CheckBox _chkExport = new();
    private readonly TextBox _txtIncoterm = new();
    private readonly TextBox _txtPortLoading = new();
    private readonly TextBox _txtPortDischarge = new();
    private readonly TextBox _txtCountryOrigin = new();
    private readonly TextBox _txtCustomsRef = new();
    private readonly TextBox _txtVesselFlight = new();
    private readonly TextBox _txtGrossWeight = new();
    private readonly TextBox _txtNetWeight = new();
    private Grid? _exportFieldsPanel;
    private Grid? _exportSection;

    // ---- Live margin (W5) ----
    /// <summary>Per-line gross margin column + footer total. Cost comes
    /// from TaxSvc.GetItemCost (the pricing guard's valuation
    /// chain, fail-soft): a line without a resolvable cost shows —.
    /// No sales margin-visibility permission exists in the catalog, so
    /// the column shows for every user (owner decision pending).</summary>
    private readonly DataGridTextColumn _marginColumn = new();
    private readonly TextBox _txtTotalMargin = new() { IsReadOnly = true };

    // ---- Notes / grid / actions ----
    private readonly TextBox _txtNotes = new() { AcceptsReturn = true };
    private readonly DataGrid _grid = new();
    private readonly Button _btnNew = new();
    private readonly Button _btnClose = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnPost = new();
    private readonly Button _btnReverse = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnPdf = new();
    private readonly Button _btnAddLine = new();
    private readonly Button _btnRemoveLine = new();
    private readonly Button _btnFindItem = new();
    /// <summary>Phenix "voucher" - journal voucher after post.</summary>
    private readonly Button _btnVoucher = new();
    /// <summary>Phenix "original" - original invoice when opened from a linked document.</summary>
    private readonly Button _btnOriginal = new();
    /// <summary>Installments (Man 2026-12-30): secondary command
    /// beside Voucher/Original; opens the Installments window
    /// querying this invoice. Ctrl+I, left side of the keyboard.</summary>
    private readonly Button _btnInstallments = new();
    private readonly Button _btnAttachments = new();
    /// <summary>Gulf e-invoicing (migration 142): generates and, for
    /// Saudi invoices with onboarding complete, submits the e-invoice
    /// for the posted document; the status label beside the document
    /// status shows the stored submission state.</summary>
    private readonly Button _btnEinv = new();
    private readonly TextBlock _lblEinvStatus = new() { Margin = new Thickness(8, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    /// <summary>Per-tax statement under the footer totals (Ultimate
    /// 11.21): each tax named with rate, base and amount, from
    /// InvDoc.TaxStatement — the same source print renders.</summary>
    private readonly TextBlock _lblTaxStatement = new()
    {
        Margin = new Thickness(2, 4, 2, 0),
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed
    };
    /// <summary>W23 approval workflow (migration 098): submit / approve /
    /// reject for native sales invoices and quotations. The buttons act on
    /// the stored approval_state through InvRepo; posting itself enforces
    /// the company flag (SAL-7016) at the repository layer.</summary>
    private readonly Button _btnSubmitApproval = new();
    private readonly Button _btnApproveDoc = new();
    private readonly Button _btnRejectDoc = new();
    private string _approvalState = ShouTech.Domain.Entities.SalesApprovalState.NotRequired;

    // ---- Footer totals (Phenix-style three columns) ----
    private readonly TextBox _txtLinesTotal = new() { IsReadOnly = true };
    private readonly TextBox _txtInvoiceValue = new() { IsReadOnly = true };
    private readonly TextBox _txtPaid = new() { Text = "0" };
    private readonly TextBox _txtLinesDiscount = new() { Text = "0" };
    private readonly TextBox _txtPaymentValue = new() { Text = "0" };
    /// <summary>Payment-methods button beside the payment amount
    /// field (owner direction 2026-12-17, migration 189): opens the
    /// split-allocation window on every commercial invoice kind.
    /// Stock documents have no payment leg and hide it.</summary>
    private readonly Button _btnPayMethods = new();
    private readonly TextBox _txtRemaining = new() { IsReadOnly = true };
    private readonly TextBox _txtLinesExtra = new() { Text = "0" };
    private readonly TextBox _txtNet = new() { IsReadOnly = true };
    private readonly TextBlock _lblStatus = new() { Margin = new Thickness(8, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    private bool _syncingPayment;
    private bool _syncingDocumentDate;

    /// <summary>W5: live margin applies to selling documents priced
    /// against stock cost — sales invoices and quotations.</summary>
    private bool MarginApplies => _doc.Kind is InvDocKind.SalesInvoice or InvDocKind.Quotation;

    /// <summary>Warehouse transfer (Man 2026-12-25): a service
    /// invoice with no amounts — items leave the source warehouse
    /// and enter the destination warehouse, inventory only.</summary>
    private bool IsTransfer => _doc.Kind == InvDocKind.StockTransfer;

    /// <summary>Opening inventory is a one-time stock initialization.
    /// It posts opening quantities only; the opening journal already
    /// contains the inventory value, so no second voucher is created.</summary>
    private bool IsOpening => _doc.Kind == InvDocKind.OpeningStock;

    /// <summary>Stock entry / exit (Man 2026-12-25): service
    /// invoices like the transfer — items enter or leave one
    /// warehouse, inventory only, NO journal voucher and no
    /// amounts, party, payment, currency or tax fields.</summary>
    private bool IsStockDoc => _doc.Kind is InvDocKind.StockIn or InvDocKind.StockOut;

    /// <summary>Service invoices with no amounts at all:
    /// transfer, stock entry and stock exit.</summary>
    private bool IsServiceDoc => IsTransfer || IsStockDoc;

    /// <summary>Calm-header documents: service invoices plus
    /// opening inventory, which has no party, payment or tax fields.</summary>
    private bool IsCalmDoc => IsServiceDoc || IsOpening;

    public InvoiceWin() : this(InvDocKind.SalesInvoice) { }

    public InvoiceWin(InvDocKind kind) : this(kind, null) { }

    private InvoiceWin(InvDocKind kind, DateTime? initialDate)
    {
        if (kind == InvDocKind.PosSale)
            throw new ArgumentException("Point-of-sale documents must use the POS checkout workflow.", nameof(kind));

        // Company entry defaults (Options -> Company, migration
        // 162): blank fields keep the program/user default.
        var companyDefaults = CoOptSvc.Load();
        var defaultPayment = companyDefaults.DefaultPaymentKind switch
        {
            "Credit" => InvPaymentMethod.Credit,
            "Bank" or "Checks" => InvPaymentMethod.Bank,
            _ => InvPaymentMethod.Cash
        };
        _doc = new InvDoc
        {
            Kind = kind,
            // Opening a window starts on today; New/Save carry the
            // user's chosen working date into the fresh document
            // (Man 2026-12-26), so a backdated entry session stays
            // on that day until the user changes it again.
            DocDate = initialDate?.Date ?? AppClock.Today,
            TaxProgramCode = TaxSvc.GetDefaultProgramCode(),
            // The company currency is the one default (Man
            // 2026-12-30, 2.11): companies.currency_code of the open
            // company via CoCcy. No option/preference overrides it.
            CurrencyCode = CoCcy.Code(),
            WarehouseName = string.IsNullOrWhiteSpace(companyDefaults.DefaultWarehouseName)
                ? InvDoc.DefaultWarehouseName()
                : companyDefaults.DefaultWarehouseName.Trim(),
            GoodsAccountName = kind == InvDocKind.OpeningStock
                ? string.Empty
                : InvDoc.DefaultGoodsAccountName(kind),
            PaymentMethod = defaultPayment,
            PartyAccountName = defaultPayment switch
            {
                InvPaymentMethod.Bank or InvPaymentMethod.Checks => InvDoc.DefaultBankAccountName(),
                InvPaymentMethod.Credit => string.Empty,
                _ => InvDoc.DefaultCashAccountName()
            },
            SalesRepName = companyDefaults.DefaultSalesRepName?.Trim() ?? string.Empty,
            CostCenter = companyDefaults.DefaultCostCenter?.Trim() ?? string.Empty,
            DueDate = companyDefaults.DefaultDueDays > 0
                ? (initialDate?.Date ?? AppClock.Today).AddDays(companyDefaults.DefaultDueDays)
                : null
        };
        _doc.DefaultTaxRate = TaxSvc.GetDefaultRate(_doc.TaxProgramCode, _doc.DocDate);
        _taxPrograms = TaxSvc.LoadPrograms();
        _taxCodes = TaxSvc.LoadCodes(_doc.DocDate, _doc.TaxProgramCode);

        _dtDate.SelectedDate = _doc.DocDate;
        Width = 1100;
        Height = 700;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = WindowTitleFor(kind);

        BuildUi();
        _syncingPayment = true;
        try
        {
            var paymentTag = _doc.PaymentMethod == InvPaymentMethod.Checks
                ? "Bank"
                : _doc.PaymentMethod.ToString();
            var paymentIndex = _cmbPayment.Items.Cast<ComboBoxItem>()
                .ToList().FindIndex(x => string.Equals(
                    x.Tag?.ToString(), paymentTag, StringComparison.Ordinal));
            if (paymentIndex >= 0) _cmbPayment.SelectedIndex = paymentIndex;
        }
        finally { _syncingPayment = false; }
        AttachSerialSearch(
            _txtDocNo,
            typed => Task.FromResult(FetchTypedDocumentNumber(typed)),
            CurrentSerialNumber);
        Loaded += OnViewGateLoaded;
        if (TaxSvc.IsEnabled && string.IsNullOrWhiteSpace(_doc.TaxCode) && _taxCodes.Count > 0)
        {
            var defaultTax = _taxCodes.FirstOrDefault(x => x.Rate == _doc.DefaultTaxRate) ?? _taxCodes[0];
            _doc.TaxCode = defaultTax.Code;
            _doc.DefaultTaxRate = defaultTax.Rate;
        }
        RefreshTaxField();
        ApplyLanguageDirection();

        _previewDocNo = LangDirSv.WesternDigits(InvRepo.PreviewDocNo(kind));
        _txtDocNo.Text = _previewDocNo;
        _txtCurrency.Text = _doc.CurrencyCode;
        RefreshEquivalence();
        _txtWarehouse.Text = _doc.WarehouseName;
        _txtSalesRep.Text = _doc.SalesRepName;
        _txtCostCenter.Text = _doc.CostCenter;
        _dtDueDate.SelectedDate = _doc.DueDate;
        _txtGoodsAccount.Text = _doc.GoodsAccountName;
        _txtPartyAccount.Text = _doc.PartyAccountName;
        ApplyAccountGate();

        _lines.Add(new LineVm
        {
            TaxCode = _doc.TaxCode ?? string.Empty,
            TaxRate = _doc.DefaultTaxRate,
            TaxCalculationMode = _taxCodes.FirstOrDefault(x =>
                string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase))?.CalculationMode ?? "Exclusive",
            WarehouseName = _doc.WarehouseName
        });
        WireEvents();
        RefreshNavButtons();
        RefreshTotals();
        _editSnapshot = CaptureEditState();
    }

    /// <summary>
    /// Opens an EXISTING document by id (Step 9, sweep ORD-07 / I-8).
    /// The document is loaded from the database; when it cannot be
    /// found in the current company this constructor THROWS instead of
    /// silently presenting a blank new document under a fresh number —
    /// the failure mode that made DocSearch results open empty.
    /// </summary>
    public InvoiceWin(long docId, InvDocKind kind = InvDocKind.SalesInvoice) : this(kind)
    {
        var loaded = InvRepo.Load(docId, kind)
            ?? throw new InvalidOperationException($"Document {docId} ({kind}) was not found in the current company.");
        ApplyDoc(loaded);
    }

    /// <summary>The database id of the document this window actually
    /// loaded, or null for a new-document window. Lets an opener
    /// (DocSearch) prove the requested document is what opened.</summary>
    public long? LoadedDocumentId { get; private set; }

    /// <summary>Step 11 router identity (IWindowMode): the document kind
    /// plus the loaded document's identity — a window showing saved
    /// document 5 is not "the SalesInvoice window" for a request to open
    /// a NEW sales invoice, and a new-document window is not document 5.
    /// (A save updates LoadedDocumentId, so a saved window stops matching
    /// new-document requests and the next request opens a fresh form.)</summary>
    public string ModeKey => $"{_doc.Kind}:{(LoadedDocumentId?.ToString(CultureInfo.InvariantCulture) ?? "new")}";

    private void ApplyLanguageDirection()
    {
        try
        {
            // Central mechanism only: ShellContext resolves the live
            // shell language (direction included) at call time. Reading
            // App.CurrentLanguageCode here once left the header LTR in
            // Arabic when the code lagged the string catalog.
            ShellContext.ApplyToWindow(this);
        }
        catch (Exception exL132)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL132, "InvoiceWin.ApplyLanguageDirection");
            // Direction is best-effort when localization host is unavailable.
        }
    }

    private static string WindowTitleFor(InvDocKind kind) => kind switch
    {
        InvDocKind.PurchaseInvoice => Tf("Invoice.PurchaseTitle", "Purchase Invoice"),
        InvDocKind.PurchaseReturn => Tf("Invoice.PurchaseReturnTitle", "Purchase Return"),
        InvDocKind.SalesInvoice => Tf("Invoice.SalesTitle", "Sales Invoice"),
        InvDocKind.SalesReturn => Tf("Invoice.SalesReturnTitle", "Sales Return"),
        InvDocKind.Quotation => Tf("Invoices.Quotation", "Quotation"),
        _ => Tf("Invoices.Invoice", "Invoice")
    };

    private void WireEvents()
    {
        _ = new LookupSuggest<Party>(
            _txtParty,
            async query =>
            {
                var service = AppHost.MasterCards;
                if (service is null)
                    return Array.Empty<Party>();
                var kind = _doc.IsSalesSide ? PartyKinds.Customer : PartyKinds.Supplier;
                return await service.SearchPartiesAsync(CurrentCompanyCode, kind, query);
            },
            party =>
            {
                var name = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(party.NameAr)
                    ? party.NameAr
                    : party.NameEn;
                return $"{name}  |  {party.Code}  |  {party.Phone}";
            },
            party =>
            {
                var name = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(party.NameAr)
                    ? party.NameAr
                    : party.NameEn;
                ApplyParty(party.LedgerId > 0 ? party.LedgerId : null, party.Code, name, party.GlAccountCode);
            },
            query => ContextSearch.Party(
                this,
                _doc.IsSalesSide ? PartyKinds.Customer : PartyKinds.Supplier,
                query,
                party =>
                {
                    var name = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(party.NameAr)
                        ? party.NameAr
                        : party.NameEn;
                    ApplyParty(party.LedgerId > 0 ? party.LedgerId : null, party.Code, name, party.GlAccountCode);
                }));

        _txtParty.LostFocus += (_, _) => ResolveParty();

        Task<IReadOnlyList<AccRepo.AccRec>> SearchAccountsAsync(string query, bool partyAccount)
            => Task.Run<IReadOnlyList<AccRepo.AccRec>>(() =>
                LookupSearch.Rank(
                    GetAccountCandidates(partyAccount),
                    query,
                    account => $"{account.Code} {account.Name} {account.NameEn}",
                    account => account.Code,
                    take: 8));

        _ = new LookupSuggest<AccRepo.AccRec>(
            _txtPartyAccount,
            query => SearchAccountsAsync(query, partyAccount: true),
            account => AccRepo.FormatAccountDisplay(account),
            account => _txtPartyAccount.Text = AccRepo.FormatAccountDisplay(account),
            query => ResolveAccountField(_txtPartyAccount, fromSearch: true));
        _ = new LookupSuggest<AccRepo.AccRec>(
            _txtGoodsAccount,
            query => SearchAccountsAsync(query, partyAccount: false),
            account => AccRepo.FormatAccountDisplay(account),
            account => _txtGoodsAccount.Text = AccRepo.FormatAccountDisplay(account),
            query => ContextSearch.Account(this, query,
                account => _txtGoodsAccount.Text = AccRepo.FormatAccountDisplay(account)));

        _ = new LookupSuggest<CardStore.LookupRec>(
            _txtSalesRep,
            query => Task.Run<IReadOnlyList<CardStore.LookupRec>>(() =>
            {
                IReadOnlyList<CardStore.LookupRec> items;
                lock (_lookupCacheLock)
                {
                    _salesRepLookupCache ??= CardStore.LoadSalesReps();
                    items = _salesRepLookupCache;
                }
                return LookupSearch.Rank(items, query, item => item.Name, item => item.Code, take: 8);
            }),
            item => $"{item.Name}  |  {item.Code}",
            item => _txtSalesRep.Text = item.Name,
            query => PickWin.ShowPicker(this, Tf("Invoice.SalesRep", "Sales rep"),
                CardStore.LoadSalesReps(), query) is { } pick
                && (_txtSalesRep.Text = pick.Name) is not null);
        _ = new LookupSuggest<CardStore.LookupRec>(
            _txtWarehouse,
            query => Task.Run<IReadOnlyList<CardStore.LookupRec>>(() =>
            {
                IReadOnlyList<CardStore.LookupRec> items;
                lock (_lookupCacheLock)
                {
                    _warehouseLookupCache ??= CardStore.LoadWarehouseLookup();
                    items = _warehouseLookupCache;
                }
                return LookupSearch.Rank(items, query, item => item.Name, item => item.Code, take: 8);
            }),
            item => $"{item.Name}  |  {item.Code}",
            item => _txtWarehouse.Text = item.Name,
            query => PickWin.ShowPicker(this, Tf("Invoice.Warehouse", "Warehouse"),
                CardStore.LoadWarehouseLookup(), query) is { } pick
                && (_txtWarehouse.Text = pick.Name) is not null);
        _ = new LookupSuggest<CardStore.LookupRec>(
            _txtCostCenter,
            query => Task.Run<IReadOnlyList<CardStore.LookupRec>>(() =>
            {
                IReadOnlyList<CardStore.LookupRec> items;
                lock (_lookupCacheLock)
                {
                    _costCenterLookupCache ??= CardStore.LoadCostCenters();
                    items = _costCenterLookupCache;
                }
                return LookupSearch.Rank(items, query, item => item.Name, item => item.Code, take: 8);
            }),
            item => $"{item.Code}  |  {item.Name}",
            item => _txtCostCenter.Text = item.Code,
            query => PickWin.ShowPicker(this, Tf("Invoice.CostCenter", "Cost center"),
                CardStore.LoadCostCenters(), query) is { } pick
                && (_txtCostCenter.Text = pick.Code) is not null);

        _txtCurrency.LostFocus += (_, _) => ResolveCurrencyField(fromSearch: false);
        _txtTax.LostFocus += (_, _) => ResolveTaxField(fromSearch: false);
        _txtSalesRep.LostFocus += (_, _) => ResolveLookupField(_txtSalesRep, CardStore.LoadSalesReps(), useCode: false, fromSearch: false);
        _txtWarehouse.LostFocus += (_, _) => ResolveLookupField(_txtWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: false);
        _txtCostCenter.LostFocus += (_, _) => ResolveLookupField(_txtCostCenter, CardStore.LoadCostCenters(), useCode: true, fromSearch: false);
        _txtPartyAccount.LostFocus += (_, _) => ResolveAccountField(_txtPartyAccount, fromSearch: false);
        _txtGoodsAccount.LostFocus += (_, _) => ResolveAccountField(_txtGoodsAccount, fromSearch: false);

        _cmbPayment.SelectionChanged += (_, _) => OnPaymentMethodChanged();
        _dtDate.SelectedDateChanged += (_, _) =>
        {
            if (_syncingDocumentDate || _doc.Status != InvDocStatus.Draft)
                return;
            _doc.DocDate = _dtDate.SelectedDate ?? AppClock.Today;
            RefreshTaxCodes(_doc.DocDate);
            RefreshEquivalence();
            RefreshTotals();
        };

        void OnFooterEdit(object s, TextChangedEventArgs e) => RefreshTotalsFromFooterInputs();
        _txtLinesDiscount.TextChanged += OnFooterEdit;
        _txtLinesExtra.TextChanged += OnFooterEdit;
        _txtPaid.TextChanged += (_, _) =>
        {
            // A hand-typed paid amount is the single-situation path:
            // it supersedes any payment-method split (migration 189),
            // which would otherwise no longer describe the document.
            if (_txtPaid.IsFocused && _doc.PaymentAllocations.Count > 0 &&
                ParseDec(_txtPaid.Text, 0) != InvPayAllocMath.Collected(_doc.PaymentAllocations))
                _doc.PaymentAllocations.Clear();
            RefreshTotalsFromFooterInputs();
        };
        _txtPaymentValue.TextChanged += (_, _) =>
        {
            // Payment value mirrors the paid amount when the user edits either.
            // A hand-typed value here is the same single-situation path
            // as typing the paid amount: it supersedes any split
            // (migration 189) it no longer matches.
            if (_txtPaymentValue.IsFocused)
            {
                if (_doc.PaymentAllocations.Count > 0 &&
                    ParseDec(_txtPaymentValue.Text, 0) != InvPayAllocMath.Collected(_doc.PaymentAllocations))
                    _doc.PaymentAllocations.Clear();
                _txtPaid.Text = _txtPaymentValue.Text;
            }
            RefreshTotalsFromFooterInputs();
        };
    }

    private void RefreshTaxCodes(DateTime asOfDate, bool preserveUnknown = false)
    {
        var codes = TaxSvc.LoadCodes(asOfDate, _doc.TaxProgramCode).ToList();
        if (preserveUnknown &&
            !string.IsNullOrWhiteSpace(_doc.TaxCode) &&
            !codes.Any(x => string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase)))
        {
            codes.Add(new TaxSvc.TaxCodeRec(
                _doc.TaxCode,
                _doc.TaxCode + " (historical)",
                _doc.DefaultTaxRate,
                string.Empty,
                "Exclusive",
                _doc.TaxProgramCode));
        }

        if (preserveUnknown)
        {
            foreach (var line in _lines.Where(x => !string.IsNullOrWhiteSpace(x.TaxCode)))
            {
                if (codes.Any(x => string.Equals(x.Code, line.TaxCode, StringComparison.OrdinalIgnoreCase)))
                    continue;
                codes.Add(new TaxSvc.TaxCodeRec(
                    line.TaxCode,
                    line.TaxCode + " (historical)",
                    line.TaxRate,
                    string.Empty,
                    line.TaxCalculationMode,
                    _doc.TaxProgramCode));
            }
        }

        _taxCodes = codes.AsReadOnly();
        if (!preserveUnknown)
        {
            if (!string.IsNullOrWhiteSpace(_doc.TaxCode))
            {
                var selected = _taxCodes.FirstOrDefault(x =>
                    string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase));
                if (selected is null)
                {
                    _doc.TaxCode = string.Empty;
                    _doc.DefaultTaxRate = 0m;
                }
                else
                {
                    _doc.DefaultTaxRate = selected.Rate;
                }
            }

            foreach (var line in _lines)
            {
                if (string.IsNullOrWhiteSpace(line.TaxCode))
                    continue;
                var selected = _taxCodes.FirstOrDefault(x =>
                    string.Equals(x.Code, line.TaxCode, StringComparison.OrdinalIgnoreCase));
                if (selected is null)
                {
                    line.TaxCode = string.Empty;
                    line.TaxRate = 0m;
                    line.TaxCalculationMode = "Exclusive";
                    line.NotifyTotals();
                }
                else
                {
                    line.TaxRate = selected.Rate;
                    line.TaxCalculationMode = selected.CalculationMode;
                    line.NotifyTotals();
                }
            }
        }

        var hasCurrentRules = TaxSvc.IsEnabled && codes.Count > 0 && codes.Any(x => !x.Name.EndsWith(" (historical)", StringComparison.Ordinal));
        _taxCodeColumn.IsReadOnly = !hasCurrentRules;
        _txtTax.IsReadOnly = !hasCurrentRules;
        if (!hasCurrentRules && !preserveUnknown)
        {
            _doc.TaxCode = string.Empty;
            _doc.DefaultTaxRate = 0m;
        }
        RefreshTaxField();
    }

    /// <summary>Shows the document's chosen tax code in the header
    /// tax field as "name — rate%"; empty when no code applies.</summary>
    private void RefreshTaxField()
    {
        var selected = _taxCodes.FirstOrDefault(x =>
            string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase));
        _txtTax.Text = selected is null
            ? (_doc.TaxCode ?? string.Empty)
            : $"{selected.Name} — {selected.Rate.ToString("0.##", CultureInfo.InvariantCulture)}%";
    }

    /// <summary>
    /// Resolves typed tax text against the codes effective on the
    /// document date: exact code or unique partial code/name match
    /// applies immediately; anything else opens the code picker.
    /// </summary>
    private void ResolveTaxField(bool fromSearch)
    {
        if (_doc.Status != InvDocStatus.Draft || _taxCodes.Count == 0)
        {
            RefreshTaxField();
            return;
        }
        var text = _txtTax.Text.Trim();
        if (text.Length == 0 && !fromSearch)
        {
            _doc.TaxCode = string.Empty;
            _doc.DefaultTaxRate = 0m;
            RefreshTaxField();
            RefreshTotals();
            return;
        }
        var current = _taxCodes.FirstOrDefault(x =>
            string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase));
        var currentDisplay = current is null
            ? (_doc.TaxCode ?? string.Empty)
            : $"{current.Name} — {current.Rate.ToString("0.##", CultureInfo.InvariantCulture)}%";
        TaxSvc.TaxCodeRec? match = null;
        if (!fromSearch && string.Equals(text, currentDisplay, StringComparison.OrdinalIgnoreCase))
        {
            RefreshTaxField();
            return;
        }
        if (!fromSearch)
        {
            match = _taxCodes.FirstOrDefault(x =>
                string.Equals(x.Code, text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Name, text, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                var partials = _taxCodes.Where(x =>
                    x.Code.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                    x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
                match = partials.Count == 1 ? partials[0] : null;
                if (match is null)
                {
                    var pick = PickWin.ShowPicker(this, Tf("Invoice.TaxSystem", "Tax system"),
                        (partials.Count > 1 ? partials : _taxCodes)
                            .Select(x => new CardStore.LookupRec(x.Code, x.Name)).ToList(), text);
                    match = pick is null
                        ? null
                        : _taxCodes.FirstOrDefault(x => string.Equals(x.Code, pick.Code, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
        else
        {
            var filter = _taxCodes.Any(x =>
                x.Code.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) ? text : string.Empty;
            var pick = PickWin.ShowPicker(this, Tf("Invoice.TaxSystem", "Tax system"),
                _taxCodes.Select(x => new CardStore.LookupRec(x.Code, x.Name)).ToList(), filter);
            match = pick is null
                ? null
                : _taxCodes.FirstOrDefault(x => string.Equals(x.Code, pick.Code, StringComparison.OrdinalIgnoreCase));
        }
        if (match is not null)
        {
            _doc.TaxCode = match.Code;
            _doc.DefaultTaxRate = match.Rate;
            // The header code is the lines' default tax: choosing it
            // re-taxes the open lines exactly as the old combo did.
            foreach (var line in _lines)
            {
                line.TaxCode = match.Code;
                line.TaxRate = match.Rate;
                line.TaxCalculationMode = match.CalculationMode;
                line.NotifyTotals();
            }
        }
        RefreshTaxField();
        RefreshTotals();
    }

    /// <summary>Loads the equivalence for the current currency and
    /// document date from the currency_rates master (FxRates).</summary>
    private void RefreshEquivalence()
    {
        var rate = string.Equals(_doc.CurrencyCode, CoCcy.Code(), StringComparison.OrdinalIgnoreCase)
            ? 1m
            : CardStore.ResolveEquivalence(_doc.CurrencyCode, _doc.DocDate);
        if (rate is decimal value && value > 0m)
        {
            _doc.ExchangeRate = value;
            _txtEquivalence.Text = value.ToString("0.########", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Resolves the typed currency against the currencies
    /// schedule, then re-derives the equivalence for the date.</summary>
    private void ResolveCurrencyField(bool fromSearch)
    {
        var text = _txtCurrency.Text.Trim();
        var currencies = CardStore.LoadCurrencies();
        CardStore.LookupRec? match = null;
        if (fromSearch)
        {
            if (currencies.Count > 0)
            {
                var filter = currencies.Any(x =>
                    x.Code.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                    x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) ? text : string.Empty;
                match = PickWin.ShowPicker(this, Tf("Invoice.Currency", "Currency"), currencies, filter);
            }
        }
        else if (text.Length > 0)
        {
            match = currencies.FirstOrDefault(x =>
                string.Equals(x.Code, text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Name, text, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                var partials = currencies.Where(x =>
                    x.Code.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                    x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
                match = partials.Count == 1 ? partials[0] : null;
                if (match is null)
                    match = PickWin.ShowPicker(this, Tf("Invoice.Currency", "Currency"),
                        partials.Count > 1 ? partials : currencies, text);
            }
        }
        if (match is not null)
        {
            _doc.CurrencyCode = match.Code;
            _txtCurrency.Text = match.Code;
        }
        else if (!fromSearch && text.Length > 0 && currencies.Count > 0)
        {
            _txtCurrency.Text = _doc.CurrencyCode;
        }
        RefreshEquivalence();
    }

    /// <summary>
    /// Generic header lookup resolution: exact code or unique partial
    /// code/name match applies immediately; anything else opens the
    /// picker. The field stores the code or the display name per the
    /// document column's existing convention.
    /// </summary>
    private void ResolveLookupField(TextBox field, IReadOnlyList<CardStore.LookupRec> items, bool useCode, bool fromSearch)
    {
        if (items.Count == 0)
            return;
        var text = field.Text.Trim();
        CardStore.LookupRec? match;
        if (fromSearch)
        {
            var filter = items.Any(x =>
                x.Code.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) ? text : string.Empty;
            match = PickWin.ShowPicker(this, Title, items, filter);
        }
        else
        {
            if (text.Length == 0)
                return;
            match = items.FirstOrDefault(x =>
                string.Equals(x.Code, text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Name, text, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                var partials = LookupSearch.Rank(
                    items,
                    text,
                    item => item.Name,
                    item => item.Code);
                match = partials.Count == 1 ? partials[0] : null;
                if (match is null)
                    match = PickWin.ShowPicker(this, Title,
                        partials.Count > 1 ? partials : items, text);
            }
        }
        if (match is not null)
            field.Text = useCode ? match.Code : match.Name;
    }

    /// <summary>
    /// Account header fields resolve like voucher account cells:
    /// exact or unique partial match applies; otherwise the chart of
    /// accounts opens as the search window.
    /// </summary>
    private IReadOnlyList<AccRepo.AccRec> GetAccountCandidates(bool partyAccount)
    {
        IReadOnlyList<AccRepo.AccRec> accounts;
        lock (_lookupCacheLock)
        {
            _accountLookupCache ??= AccRepo.LoadAll()
                .Where(account =>
                    string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(account.Status, "Active", StringComparison.OrdinalIgnoreCase))
                .ToList();
            accounts = _accountLookupCache;
        }

        if (!partyAccount)
            return accounts;

        return _doc.PaymentMethod switch
        {
            InvPaymentMethod.Cash => accounts.Where(AccRepo.IsCashAccount).ToList(),
            InvPaymentMethod.Bank or InvPaymentMethod.Checks => accounts.Where(AccRepo.IsBankAccount).ToList(),
            InvPaymentMethod.Credit => accounts.Where(account =>
                string.Equals(account.Code,
                    AccRepo.MatchAccount(_doc.PartyAccountName).Account?.Code,
                    StringComparison.OrdinalIgnoreCase)).ToList(),
            _ => accounts
        };
    }

    private bool ResolveAccountField(TextBox field, bool fromSearch)
    {
        var text = field.Text.Trim();
        var partyAccount = ReferenceEquals(field, _txtPartyAccount);
        var candidates = GetAccountCandidates(partyAccount);
        bool IsEligible(AccRepo.AccRec? account)
            => account is not null && candidates.Any(x =>
                string.Equals(x.Code, account.Code, StringComparison.OrdinalIgnoreCase));

        if (!fromSearch && text.Length > 0)
        {
            var match = AccRepo.MatchAccount(text);
            if (match is { Kind: AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial, Account: not null }
                && IsEligible(match.Account))
            {
                field.Text = AccRepo.FormatAccountDisplay(match.Account);
                return true;
            }
        }
        else if (!fromSearch && text.Length == 0)
        {
            return false;
        }

        var choices = candidates
            .Select(account => new CardStore.LookupRec(account.Code, AccRepo.FormatAccountDisplay(account)))
            .ToList();
        var pick = PickWin.ShowPicker(this,
            partyAccount ? Tf("Invoice.PartyAccount", "Party account") : Tf("Invoice.GoodsAccount", "Goods account"),
            choices, text);
        if (pick is null)
            return false;

        var selected = AccRepo.MatchAccount(pick.Code).Account;
        if (!IsEligible(selected))
            return false;

        field.Text = AccRepo.FormatAccountDisplay(selected);
        return true;
    }

    // Man 2026-12-25: cash defaults the party account to the
    // cash box and the goods account to sales/purchases; credit
    // requires the party name (customer or supplier) and the
    // party account is that party's own account, never the cash
    // box. The same situation holds for both returns.
    private bool EnsureCreditCustomer()
    {
        var creditApplies = _doc.PaymentMethod == InvPaymentMethod.Credit ||
            InvPayAllocMath.Credit(_doc.PaymentAllocations) > 0m;
        if (_doc.Kind is not (InvDocKind.SalesInvoice or InvDocKind.SalesReturn
                or InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn) || !creditApplies)
            return true;

        if (_doc.PartyId is long partyId && partyId > 0 &&
            !string.IsNullOrWhiteSpace(_doc.PartyName))
            return true;

        ShowWarn("Invoice.CreditRequiresParty");
        _txtParty.Focus();
        return false;
    }

    private void OnPaymentMethodChanged()
    {
        if (_syncingPayment) return;
        if (_cmbPayment.SelectedItem is not ComboBoxItem item) return;

        var tag = item.Tag?.ToString() ?? "Cash";
        // Choosing a single payment situation supersedes any
        // payment-method split (migration 189); programmatic syncs
        // (load, allocation confirm) run under _syncingPayment and
        // never reach here.
        _doc.PaymentAllocations.Clear();
        _doc.PaymentMethod = tag switch
        {
            "Credit" => InvPaymentMethod.Credit,
            "Bank" => InvPaymentMethod.Bank,
            _ => InvPaymentMethod.Cash
        };

        switch (_doc.PaymentMethod)
        {
            case InvPaymentMethod.Cash:
                _txtPartyAccount.Text = InvDoc.DefaultCashAccountName();
                break;
            case InvPaymentMethod.Credit:
                // Credit uses the selected party's linked receivable or payable account.
                _txtPartyAccount.Text = string.IsNullOrWhiteSpace(_doc.PartyCode)
                    ? string.Empty
                    : ResolvePartyAccountDisplay(_doc.PartyCode);
                break;
            case InvPaymentMethod.Bank:
            case InvPaymentMethod.Checks:
                _txtPartyAccount.Text = InvDoc.DefaultBankAccountName();
                break;
        }

        ApplyAccountGate();
    }

    private void BuildUi()
    {
        // The two-row header consumes only its measured field height.
        // The remaining window height is shared 3:1 by the lines grid
        // and footer/actions. The header and footer scroll only when
        // their content exceeds the available space.
        var root = new Grid { Margin = new Thickness(0) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- Toolbar ----
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0)
        };
        FlowAlign.End(toolbar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnClose, "Common.Close");
        _btnNew.Click += (_, _) => OpenNewDocument();
        _btnClose.Click += (_, _) =>
        {
            if (ConfirmDiscardEdits())
                Close();
        };
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnPost, "Invoice.Post");
        StyleButton(_btnReverse, "Invoice.Reverse");
        _btnReverse.IsEnabled = false;
        _btnReverse.Click += (_, _) => ReverseCurrentDocument();
        StyleButton(_btnDelete, "RecycleBin.DeleteToBin");
        _btnDelete.IsEnabled = false;
        _btnDelete.Click += (_, _) => DeleteCurrentDocument();
        StyleButton(_btnPrint, "Invoice.Print");
        StyleButton(_btnPdf, "Invoice.Pdf");
        StyleButton(_btnAddLine, "Invoice.AddLine");
        StyleButton(_btnRemoveLine, "Invoice.RemoveLine");
        StyleButton(_btnFindItem, "Invoice.FindItem");
        StyleButton(_btnAdditionalFields, "Invoice.AdditionalFields");
        _btnAdditionalFields.Visibility = Visibility.Collapsed;
        _btnAdditionalFields.Click += (_, _) =>
        {
            if (_extraFields is null)
                return;
            if (_extraFields.Visibility == Visibility.Visible)
            {
                _extraFields.IsExpanded = false;
                _extraFields.Visibility = Visibility.Collapsed;
            }
            else
            {
                _extraFields.Visibility = Visibility.Visible;
                _extraFields.IsExpanded = true;
            }
        };
        StyleButton(_btnCollect, "Invoice.Collect");
        _btnCollect.Click += (_, _) => OpenCollect();
        StyleButton(_btnSubmitApproval, "SalesDoc.SubmitApproval");
        StyleButton(_btnApproveDoc, "SalesDoc.Approve");
        StyleButton(_btnRejectDoc, "SalesDoc.Reject");
        _btnSubmitApproval.Click += (_, _) => SubmitApproval();
        _btnApproveDoc.Click += (_, _) => ApproveDocument();
        _btnRejectDoc.Click += (_, _) => RejectDocument();
        _btnSave.Click += (_, _) => SaveDraft();
        _btnPost.Click += (_, _) => PostDoc();
        _btnPrint.Click += async (_, _) => await PrintWithDesignAsync(pdf: false);
        _btnPdf.Click += async (_, _) => await PrintWithDesignAsync(pdf: true);

        _btnAddLine.Click += (_, _) => AddInvoiceLine();
        _btnRemoveLine.Click += (_, _) => RemoveSelectedInvoiceLine();
        _btnFindItem.Click += (_, _) => PickItem();
        foreach (var b in new[] { _btnNew, _btnSave, _btnPost, _btnReverse, _btnDelete, _btnPrint, _btnPdf, _btnCollect, _btnAddLine, _btnRemoveLine, _btnFindItem, _btnAdditionalFields, _btnSubmitApproval, _btnApproveDoc, _btnRejectDoc, _btnClose })
            toolbar.Children.Add(b);
        if (IsCalmDoc)
        {
            // No payment to collect and no sales approval on a
            // warehouse transfer or opening inventory.
            _btnCollect.Visibility = Visibility.Collapsed;
            _btnSubmitApproval.Visibility = Visibility.Collapsed;
            _btnApproveDoc.Visibility = Visibility.Collapsed;
            _btnRejectDoc.Visibility = Visibility.Collapsed;
        }
        // Explorer-style bottom command bar: flat, transparent, subtle 1px top divider.
        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 2, 0, 0),
            Margin = new Thickness(0, 2, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        // A zero-thickness host preserves the shared scroll region
        // without drawing a panel, border, or alternate background.
        var headerHost = new Border
        {
            Child = new ScrollViewer { Content = BuildHeaderPanel(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        Grid.SetRow(headerHost, 0);
        root.Children.Add(headerHost);
        _btnAdditionalFields.Visibility = _extraFields is null
            ? Visibility.Collapsed
            : Visibility.Visible;

        // ---- Invoice lines grid ----
        ConfigureGrid();
        // The schedule always offers the next line: filling the last
        // row appends a fresh blank one (central behavior; the window
        // owns the blank row's tax/warehouse defaults).
        DataGridTableBehavior.EnableTrailingBlankRow(
            _grid,
            () => NewBlankLine(),
            item => item is LineVm vm && IsEmptyInvoiceLine(vm),
            () => !_grid.IsReadOnly);
        // Column-chooser strip: the Columns button sits at the END of
        // the grid's header strip (spec item 4), end-aligned so it
        // mirrors with the window.
        var gridDock = new DockPanel { LastChildFill = true };
        // Strip above the grid: quick search (F3) at the START side,
        // the column-chooser button at the END of the header strip
        // (owner spec items 3-4 + the Phenix F3 reference); both
        // sides mirror with the window's FlowDirection.
        var chooserStrip = new Grid { Margin = new Thickness(2) };
        chooserStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chooserStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chooserStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Use explicit columns so the localized F3 caption keeps its
        // measured width in both LTR and RTL layouts.
        var searchPanel = new Grid
        {
            MinWidth = 360,
            VerticalAlignment = VerticalAlignment.Center
        };
        searchPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        var lblSearch = new TextBlock
        {
            Text = Tf("Invoice.GridSearch", "Search in table (F3)"),
            MinWidth = 128,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.None,
            TextAlignment = TextAlignment.Right,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 2, 0)
        };
        _txtQuickSearch.Width = 220;
        _txtQuickSearch.Margin = new Thickness(2, 0, 2, 0);
        _txtQuickSearch.ToolTip = Tf("Invoice.GridSearch", "Search in table (F3)");
        _txtQuickSearch.KeyDown += QuickSearch_KeyDown;
        _txtQuickSearch.TextChanged += (_, _) =>
        {
            // Clearing the search text restores every line at once;
            // no hidden filter may make lines look deleted.
            if (_txtQuickSearch.Text.Trim().Length == 0)
            {
                _lastGridSearch = string.Empty;
                GridSearchBehavior.ClearSearch(_grid);
            }
        };
        Grid.SetColumn(_txtQuickSearch, 1);
        searchPanel.Children.Add(lblSearch);
        searchPanel.Children.Add(_txtQuickSearch);
        Grid.SetColumn(searchPanel, 0);
        chooserStrip.Children.Add(searchPanel);
        var colPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        StyleButton(_btnColumns, "Common.Columns");
        _btnColumns.Click += OnColumnsClick;
        colPanel.Children.Add(_btnColumns);
        Grid.SetColumn(colPanel, 2);
        chooserStrip.Children.Add(colPanel);
        DockPanel.SetDock(chooserStrip, Dock.Top);
        gridDock.Children.Add(chooserStrip);
        PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.I && Keyboard.Modifiers == ModifierKeys.Control
                && _btnInstallments.Visibility == Visibility.Visible)
            {
                OpenInstallments();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F3)
            {
                _txtQuickSearch.Focus();
                _txtQuickSearch.SelectAll();
                e.Handled = true;
            }
        };
        // The grid fills the whole window width (Man 2026-12-25:
        // maximized, the table began mid-window). Docking it to a
        // side sized it to its columns; as the last child it fills.
        _grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        gridDock.Children.Add(_grid);
        var gridHost = new Border
        {
            Child = gridDock,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 2),
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(2)
        };
        try { gridHost.SetResourceReference(Border.BorderBrushProperty, "BorderBrush"); } catch (Exception exL294) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL294, "InvoiceWin.BuildUi"); gridHost.BorderBrush = Brushes.Gray; }
        try { gridHost.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); } catch (Exception exL295) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL295, "InvoiceWin.BuildUi"); }
        Grid.SetRow(gridHost, 1);
        root.Children.Add(gridHost);

        // ---- Bottom band: totals + voucher/original (the statement
        // field lives in the header, owner spec 2026-12-01) ----
        var bottom = new Grid { Margin = new Thickness(0) };
        bottom.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bottom.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var footer = BuildFooterPanel();
        if (IsServiceDoc)
            footer.Visibility = Visibility.Collapsed; // no amounts
        Grid.SetRow(footer, 0);
        bottom.Children.Add(footer);

        var cmdBar = new DockPanel { Margin = new Thickness(0, 2, 0, 0), LastChildFill = true };
        var cmdRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        FlowAlign.End(cmdRight);
        StyleButton(_btnVoucher, "Invoice.Voucher");
        StyleButton(_btnOriginal, "Invoice.Original");
        StyleButton(_btnAttachments, "PurchaseAttachments.Open");
        _btnAttachments.Visibility = _doc.Kind is InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn or InvDocKind.SalesInvoice ? Visibility.Visible : Visibility.Collapsed;
        _btnAttachments.Click += async (_, _) => await OpenPurchaseAttachmentsAsync();
        _btnVoucher.Content = Tf("Invoice.Voucher", "Voucher");
        _btnOriginal.Content = Tf("Invoice.Original", "Original");
        _btnVoucher.IsEnabled = false;
        if (IsServiceDoc)
            _btnVoucher.Visibility = Visibility.Collapsed; // inventory only, no journal voucher
        _btnOriginal.IsEnabled = false;
        _btnVoucher.Click += (_, _) => OpenVoucher();
        _btnOriginal.Click += (_, _) => OpenOriginal();
        StyleButton(_btnInstallments, "Installments.Title");
        _btnInstallments.Content = Tf("Installments.Title", "Installments");
        _btnInstallments.ToolTip = "Ctrl+I";
        _btnInstallments.Visibility = _doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PurchaseInvoice or InvDocKind.PosSale
            ? Visibility.Visible : Visibility.Collapsed;
        _btnInstallments.Click += (_, _) => OpenInstallments();
        cmdRight.Children.Add(_btnVoucher);
        cmdRight.Children.Add(_btnOriginal);
        cmdRight.Children.Add(_btnInstallments);
        cmdRight.Children.Add(_btnAttachments);
        StyleButton(_btnEinv, "Invoice.EInvoice");
        _btnEinv.Content = Tf("Invoice.EInvoice", "E-Invoice");
        _btnEinv.Visibility = _doc.Kind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn
            ? Visibility.Visible : Visibility.Collapsed;
        _btnEinv.Click += async (_, _) => await SendEInvoiceAsync();
        cmdRight.Children.Add(_btnEinv);
        DockPanel.SetDock(cmdRight, Dock.Right);
        cmdBar.Children.Add(cmdRight);
        _lblStatus.VerticalAlignment = VerticalAlignment.Center;
        _lblStatus.TextWrapping = TextWrapping.Wrap;
        _lblEinvStatus.TextWrapping = TextWrapping.Wrap;
        _lblAudit.TextWrapping = TextWrapping.Wrap;
        cmdBar.Children.Add(_lblStatus);
        cmdBar.Children.Add(_lblEinvStatus);
        cmdBar.Children.Add(_lblAudit);
        Grid.SetRow(cmdBar, 1);
        bottom.Children.Add(cmdBar);



        var bottomHost = new Border
        {
            Child = new ScrollViewer { Content = bottom, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Padding = new Thickness(2),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3)
        };
        try { bottomHost.SetResourceReference(Border.BorderBrushProperty, "BorderBrush"); } catch (Exception exL356) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL356, "InvoiceWin.BuildUi"); bottomHost.BorderBrush = Brushes.LightGray; }
        try { bottomHost.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); } catch (Exception exL357) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL357, "InvoiceWin.BuildUi"); }
        var bottomArea = new Grid();
        bottomArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        bottomArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bottomHost, 0);
        bottomArea.Children.Add(bottomHost);
        Grid.SetRow(actionBar, 1);
        bottomArea.Children.Add(actionBar);
        Grid.SetRow(bottomArea, 2);
        root.Children.Add(bottomArea);

        Content = root;
    }

    /// <summary>
    /// The commercial invoice header uses two compact rows on both
    /// sides: party/date then currency/rate/payment/statement on the left,
    /// and serial/warehouse then goods-account/party-account on the right.
    /// Additional fields remain collapsed without changing persistence.
    /// </summary>
    private DockPanel BuildHeaderPanel()
    {
        static void Size(Control c)
        {
            c.Width = double.NaN;
            c.MinWidth = 60;
            c.HorizontalAlignment = HorizontalAlignment.Stretch;
            c.VerticalContentAlignment = VerticalAlignment.Center;
            c.Margin = new Thickness(0);
        }

        foreach (var control in new Control[]
        {
            _cmbPayment, _cmbReturnReason, _dtDate, _dtValidTill, _dtDueDate, _txtCurrency,
            _txtEquivalence, _txtTax, _txtReceiptNo, _txtReference, _txtBranch, _txtSupplierCreditNoteRef,
            _txtParty, _txtSalesRep, _txtWarehouse, _txtTargetWarehouse,
            _txtCostCenter, _txtPartyAccount, _txtGoodsAccount, _txtNotes
        })
            Size(control);

        if (IsTransfer)
            return BuildTransferHeaderPanel();
        if (IsStockDoc)
            return BuildStockDocHeaderPanel();
        if (IsOpening)
            return BuildOpeningHeaderPanel();
        if (_doc.Kind == InvDocKind.Quotation)
            return BuildQuotationHeaderPanel();

        BuildPaymentCombo();

        // Sales, purchase and return documents share one two-section,
        // two-row header while retaining their kind-specific field labels.
        var outer = new Grid { Margin = new Thickness(0) };
        Grid.SetIsSharedSizeScope(outer, true);
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = CreateFormGrid(1.2, 1.0, 1.0, 1.0);
        var right = CreateFormGrid(1.2, 1.0);
        for (var row = 0; row < 2; row++)
        {
            var sharedRow = $"InvoiceHeaderRow{row}";
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = sharedRow });
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = sharedRow });
        }

        AddHeaderCell(left, 0, 0, Tf(PartyNameKey(), "Customer"),
            LookupField(_txtParty, OpenPartyPicker), fieldSpan: 5);
        AddHeaderCell(left, 0, 6, Tf("Invoice.Date", "Date"), _dtDate);
        AddHeaderCell(left, 1, 0, Tf("Invoice.Currency", "Currency"),
            LookupField(_txtCurrency, () => ResolveCurrencyField(fromSearch: true)));
        AddHeaderCell(left, 1, 2, Tf("Invoice.Equivalence", "Exchange rate"), _txtEquivalence);
        AddHeaderCell(left, 1, 4, Tf("Invoice.PaymentMethod", "Payment method"), _cmbPayment);
        _txtNotes.AcceptsReturn = false;
        _txtNotes.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        AddHeaderCell(left, 1, 6, Tf("Invoice.Statement", "Statement"), _txtNotes);

        AddHeaderCell(right, 0, 0, Tf("Invoice.AutoNumber", "Serial number"), BuildDocNoField());
        AddHeaderCell(right, 0, 2, Tf("Invoice.Warehouse", "Warehouse"),
            LookupField(_txtWarehouse, () => ResolveLookupField(_txtWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: true)));
        AddHeaderCell(right, 1, 0, Tf("Invoice.GoodsAccount", "Goods account"),
            LookupField(_txtGoodsAccount, () => ResolveAccountField(_txtGoodsAccount, fromSearch: true)));
        AddHeaderCell(right, 1, 2, Tf(PartyAccountLabelKey(), "Party account"),
            LookupField(_txtPartyAccount, () => ResolveAccountField(_txtPartyAccount, fromSearch: true)));

        // Grid column zero is the reading-direction start: right in Arabic,
        // left in English, French and Turkish.
        Grid.SetColumn(right, 0);
        Grid.SetColumn(left, 1);
        outer.Children.Add(left);
        outer.Children.Add(right);

        var headerStack = new StackPanel();
        headerStack.Children.Add(outer);
        headerStack.Children.Add(BuildExtraFieldsSection());
        var panel = new DockPanel { LastChildFill = true };
        panel.Children.Add(headerStack);
        return panel;
    }

    /// <summary>Quotation has its own non-settlement header. It keeps
    /// customer, dates, currency, warehouse and statement data without
    /// showing payment or posting-account fields.</summary>
    private DockPanel BuildQuotationHeaderPanel()
    {
        var outer = new Grid { Margin = new Thickness(0) };
        Grid.SetIsSharedSizeScope(outer, true);
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = CreateFormGrid(1.2, 1.0, 1.0, 1.0);
        var right = CreateFormGrid(1.2, 1.0);
        for (var row = 0; row < 2; row++)
        {
            var sharedRow = $"QuotationHeaderRow{row}";
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = sharedRow });
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = sharedRow });
        }

        AddHeaderCell(left, 0, 0, Tf(PartyNameKey(), "Customer"),
            LookupField(_txtParty, OpenPartyPicker), fieldSpan: 5);
        AddHeaderCell(left, 0, 6, Tf("Invoice.Date", "Date"), _dtDate);
        AddHeaderCell(left, 1, 0, Tf("Invoice.Currency", "Currency"),
            LookupField(_txtCurrency, () => ResolveCurrencyField(fromSearch: true)));
        AddHeaderCell(left, 1, 2, Tf("Invoice.Equivalence", "Exchange rate"), _txtEquivalence);
        AddHeaderCell(left, 1, 4, Tf("Invoice.ValidTill", "Valid till"), _dtValidTill);
        _txtNotes.AcceptsReturn = false;
        _txtNotes.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        AddHeaderCell(left, 1, 6, Tf("Invoice.Statement", "Statement"), _txtNotes);

        AddHeaderCell(right, 0, 0, Tf("Invoice.AutoNumber", "Serial number"), BuildDocNoField());
        AddHeaderCell(right, 0, 2, Tf("Invoice.Warehouse", "Warehouse"),
            LookupField(_txtWarehouse, () => ResolveLookupField(_txtWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: true)));
        AddHeaderCell(right, 1, 0, Tf("Invoice.Reference", "Reference"), _txtReference);
        AddHeaderCell(right, 1, 2, Tf("Invoice.Branch", "Branch"), _txtBranch);

        Grid.SetColumn(right, 0);
        Grid.SetColumn(left, 1);
        outer.Children.Add(left);
        outer.Children.Add(right);

        var stack = new StackPanel();
        stack.Children.Add(outer);
        stack.Children.Add(BuildExtraFieldsSection());
        var panel = new DockPanel { LastChildFill = true };
        panel.Children.Add(stack);
        return panel;
    }

    private Grid BuildDocNoStrip()
    {
        // The navigator host is wider than a small field, so the
        // strip's end pair takes the large weight.
        var strip = CreateFormGrid(1.0, 2.0);
        strip.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddHeaderCell(strip, 0, 2, Tf("Invoice.AutoNumber", "Auto No."), BuildDocNoField());
        return strip;
    }

    /// <summary>Every commercial header field beyond Man's eight,
    /// folded collapsed under them: tax, cost center, sales rep, the
    /// purchase due date, receipt, reference,
    /// branch, and the export section. Nothing is deleted: each
    /// field keeps loading, saving and posting exactly as
    /// before, and ApplyDoc opens this section when a loaded
    /// document carries any of them.</summary>
    private Expander BuildExtraFieldsSection()
    {
        var grid = CreateFormGrid(3);
        for (var i = 0; i < 4; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddHeaderCell(grid, 0, 0, Tf("Invoice.Tax", "Tax"), BuildTaxField());
        AddHeaderCell(grid, 0, 4, Tf("Invoice.CostCenter", "Cost center"),
            LookupField(_txtCostCenter, () => ResolveLookupField(_txtCostCenter, CardStore.LoadCostCenters(), useCode: true, fromSearch: true)));

        AddHeaderCell(grid, 1, 0, Tf("Invoice.SalesRep", "Sales rep"),
            LookupField(_txtSalesRep, () => ResolveLookupField(_txtSalesRep, CardStore.LoadSalesReps(), useCode: false, fromSearch: true)));
        if (_doc.Kind == InvDocKind.PurchaseInvoice)
            AddHeaderCell(grid, 1, 2, Tf("Invoice.DueDate", "Due date"), _dtDueDate);
        if (_doc.Kind != InvDocKind.Quotation)
            AddHeaderCell(grid, 1, 4, Tf("Invoice.Branch", "Branch"), _txtBranch);

        if (_doc.Kind != InvDocKind.Quotation)
            AddHeaderCell(grid, 2, 0, Tf("Invoice.ReceiptNo", "Receipt no."), _txtReceiptNo);
        if (_doc.Kind != InvDocKind.Quotation)
            AddHeaderCell(grid, 2, 2, Tf("Invoice.Reference", "Reference"), _txtReference);
        AddHeaderCell(grid, 2, 4, Tf("Invoice.Insurance", "Insurance"), _txtInsurance);
        AddHeaderCell(grid, 3, 0, Tf("Invoice.PrintCount", "Print count"), _txtPrintCount);
        if (_doc.Kind == InvDocKind.SalesReturn)
        {
            LoadReturnReasonOptions();
            AddHeaderCell(grid, 3, 2, Tf("Invoice.ReturnReason", "Return reason"), _cmbReturnReason);
        }
        else if (_doc.Kind == InvDocKind.PurchaseReturn)
        {
            AddHeaderCell(grid, 3, 2, Tf("Invoice.SupplierCreditNoteRef", "Supplier credit note reference"), _txtSupplierCreditNoteRef);
        }

        var stack = new StackPanel();
        stack.Children.Add(grid);
        stack.Children.Add(BuildExportSection());
        var expander = new Expander
        {
            Header = Tf("Invoice.AdditionalFields", "Additional fields"),
            IsExpanded = false,
            Visibility = Visibility.Collapsed,
            Content = stack
        };
        expander.Collapsed += (_, _) =>
            expander.Visibility = Visibility.Collapsed;
        if (_doc.Kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn)
        {
            expander.Visibility = Visibility.Visible;
            expander.IsExpanded = true;
        }
        _extraFields = expander;
        return expander;
    }

    private void LoadReturnReasonOptions()
    {
        _cmbReturnReason.IsEditable = false;
        _cmbReturnReason.IsTextSearchEnabled = true;
        _cmbReturnReason.Items.Clear();
        var language = LangDirSv.GetEffectiveLanguageCode();
        foreach (var reason in SrtRepo.ListReasons())
        {
            _cmbReturnReason.Items.Add(new ComboBoxItem
            {
                Content = reason.DisplayName(language),
                Tag = reason.Code
            });
        }
    }

    private void SelectReturnReason(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            _cmbReturnReason.SelectedIndex = -1;
            return;
        }

        var item = _cmbReturnReason.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(x => string.Equals(x.Tag?.ToString(), code, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            item = new ComboBoxItem { Content = code, Tag = code };
            _cmbReturnReason.Items.Add(item);
        }
        _cmbReturnReason.SelectedItem = item;
    }

    /// <summary>Transfer header (Man 2026-12-25): only what a
    /// warehouse-to-warehouse service invoice needs, proportional
    /// and calm — source and destination warehouses wide beside the
    /// document number, date/reference/branch below, and the
    /// transfer reason/statement full width. No payment, party,
    /// currency, tax or account fields: there are no amounts.</summary>
    private DockPanel BuildTransferHeaderPanel()
    {
        var grid = CreateFormGrid(1.5, 1.5, 1.0);
        for (var i = 0; i < 3; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddHeaderCell(grid, 0, 0, Tf("Invoice.SourceWarehouse", "Source Warehouse"),
            LookupField(_txtWarehouse, () => ResolveLookupField(_txtWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: true)));
        AddHeaderCell(grid, 0, 2, Tf("Invoice.TargetWarehouse", "Destination Warehouse"),
            LookupField(_txtTargetWarehouse, () => ResolveLookupField(_txtTargetWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: true)));
        AddHeaderCell(grid, 0, 4, Tf("Invoice.AutoNumber", "Auto No."), BuildDocNoField());

        AddHeaderCell(grid, 1, 0, Tf("Invoice.Date", "Date"), _dtDate);
        AddHeaderCell(grid, 1, 2, Tf("Invoice.Reference", "Reference"), _txtReference);
        AddHeaderCell(grid, 1, 4, Tf("Invoice.Branch", "Branch"), _txtBranch);

        _txtNotes.Height = VisuId.MultilineFieldHeight;
        _txtNotes.AcceptsReturn = true;
        _txtNotes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        AddHeaderCell(grid, 2, 0, Tf("Invoice.TransferReason", "Transfer reason / statement"), _txtNotes, fieldSpan: 5);

        var panel = new DockPanel { LastChildFill = true };
        panel.Children.Add(grid);
        return panel;
    }

    /// <summary>Stock entry / exit header (Man 2026-12-25):
    /// no cash/credit first field and none of the other
    /// commercial fields — the warehouse field is necessary
    /// and the date, beside the document number. Nothing
    /// else: there are no amounts and no journal voucher.</summary>
    private DockPanel BuildStockDocHeaderPanel()
    {
        // Stock input and output share the same inventory-only fields.
        // The two sections retain a two-row rhythm without adding
        // commercial, settlement or accounting fields.
        var outer = new Grid { Margin = new Thickness(0) };
        Grid.SetIsSharedSizeScope(outer, true);
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = CreateFormGrid(1.2);
        var right = CreateFormGrid(1.2);
        for (var row = 0; row < 2; row++)
        {
            var sharedRow = $"StockHeaderRow{row}";
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = sharedRow });
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, SharedSizeGroup = sharedRow });
        }

        AddHeaderCell(left, 0, 0, Tf("Invoice.Warehouse", "Warehouse"),
            LookupField(_txtWarehouse, () => ResolveLookupField(_txtWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: true)));
        AddHeaderCell(left, 1, 0, Tf("Invoice.Date", "Date"), _dtDate);
        AddHeaderCell(right, 0, 0, Tf("Invoice.AutoNumber", "Serial number"), BuildDocNoField());

        Grid.SetColumn(right, 0);
        Grid.SetColumn(left, 1);
        outer.Children.Add(left);
        outer.Children.Add(right);

        var panel = new DockPanel { LastChildFill = true };
        panel.Children.Add(outer);
        return panel;
    }

    /// <summary>Opening inventory is a one-time stock initialization.
    /// Its header contains only warehouse, date, currency, exchange
    /// rate, serial number and an optional goods account. The goods
    /// account starts blank because its opening value is already
    /// represented in the opening journal; this document posts stock
    /// quantities only and never creates a second journal voucher.</summary>
    private DockPanel BuildOpeningHeaderPanel()
    {
        // Keep the opening header in two side-by-side sections, each
        // with exactly two compact rows. The four-field section gets
        // more width; the two-field section holds the serial and goods account.
        var outer = new Grid { Margin = new Thickness(0) };
        Grid.SetIsSharedSizeScope(outer, true);
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        var left = CreateFormGrid(1.5, 1.0, 1.0);
        var right = CreateFormGrid(1.5, 1.0);
        for (var i = 0; i < 2; i++)
        {
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        AddHeaderCell(left, 0, 0, Tf("Invoice.Warehouse", "Warehouse"),
            LookupField(_txtWarehouse, () => ResolveLookupField(_txtWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: true)));
        AddHeaderCell(left, 0, 2, Tf("Invoice.Date", "Date"), _dtDate);
        AddHeaderCell(left, 1, 0, Tf("Invoice.Currency", "Currency"), BuildCurrencyField());
        AddHeaderCell(left, 1, 2, Tf("Invoice.Equivalence", "Exchange rate"), _txtEquivalence);

        AddHeaderCell(right, 0, 0, Tf("Invoice.AutoNumber", "Serial number"), BuildDocNoField());
        AddHeaderCell(right, 1, 0, Tf("Invoice.GoodsAccount", "Goods account"),
            LookupField(_txtGoodsAccount, () => ResolveAccountField(_txtGoodsAccount, fromSearch: true)));

        // Column zero is the reading-direction start: right in Arabic,
        // left in English/French/Turkish, matching the rest of the window.
        Grid.SetColumn(right, 0);
        Grid.SetColumn(left, 1);
        outer.Children.Add(left);
        outer.Children.Add(right);

        var panel = new DockPanel { LastChildFill = true };
        panel.Children.Add(outer);
        return panel;
    }

    /// <summary>The tax field: tax-system selector (database tax
    /// programs) above the tax-code lookup with its search icon.</summary>
    private StackPanel BuildTaxField()
    {
        _cmbTaxSystem.DisplayMemberPath = nameof(TaxSvc.TaxProgramRec.ProgramName);
        _cmbTaxSystem.SelectedValuePath = nameof(TaxSvc.TaxProgramRec.ProgramCode);
        _cmbTaxSystem.ItemsSource = _taxPrograms;
        _cmbTaxSystem.SelectedValue = _doc.TaxProgramCode;
        _cmbTaxSystem.Margin = new Thickness(0, 0, 0, 2);
        _cmbTaxSystem.ToolTip = Tf("Invoice.TaxSystem", "Tax system");
        _cmbTaxSystem.SelectionChanged += (_, _) =>
        {
            if (_doc.Status != InvDocStatus.Draft) return;
            var chosen = _cmbTaxSystem.SelectedValue as string;
            if (string.IsNullOrWhiteSpace(chosen) ||
                string.Equals(chosen, _doc.TaxProgramCode, StringComparison.OrdinalIgnoreCase))
                return;
            _doc.TaxProgramCode = chosen;
            RefreshTaxCodes(_doc.DocDate);
            // Switching the system re-resolves every line INSIDE the
            // new system: a item line keeps its item tax
            // classification when the new system has that code/rate,
            // otherwise it falls to the new system's default. Header
            // follows the new system's default code.
            var def = _taxCodes.Count > 0 ? _taxCodes[0] : null;
            if (def is not null)
            {
                _doc.TaxCode = def.Code;
                _doc.DefaultTaxRate = def.Rate;
                foreach (var line in _lines)
                {
                    var match = string.IsNullOrWhiteSpace(line.ItemCode)
                        ? null
                        : TaxSvc.MatchItem(line.ItemCode, _doc.TaxProgramCode, _doc.DocDate);
                    if (match is { Kind: TaxSvc.ItemMatchKind.Exact })
                    {
                        line.TaxCode = match.TaxCode;
                        line.TaxRate = match.TaxRate;
                        line.TaxCalculationMode = match.TaxCalculationMode;
                    }
                    else
                    {
                        line.TaxCode = def.Code;
                        line.TaxRate = def.Rate;
                        line.TaxCalculationMode = def.CalculationMode;
                    }
                    line.NotifyTotals();
                }
            }
            else
            {
                _doc.TaxCode = string.Empty;
                _doc.DefaultTaxRate = 0m;
                foreach (var line in _lines)
                {
                    line.TaxCode = string.Empty;
                    line.TaxRate = 0m;
                    line.TaxCalculationMode = "Exclusive";
                    line.NotifyTotals();
                }
            }
            RefreshTaxField();
            RefreshTotals();
        };
        var stack = new StackPanel();
        stack.Children.Add(_cmbTaxSystem);
        stack.Children.Add(LookupField(_txtTax, () => ResolveTaxField(fromSearch: true)));
        return stack;
    }

    /// <summary>One header cell: side label in the group's label
    /// column, control stretching in the field column.</summary>
    private static void AddHeaderCell(Grid grid, int row, int labelColumn, string label, FrameworkElement control, int fieldSpan = 1)
    {
        var labelBlock = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        // Central label style: its triggers align the text with the
        // window's live FlowDirection (right in Arabic, left in
        // English/French/Turkish) — same as BaseWin.AddFormCell.
        labelBlock.SetResourceReference(StyleProperty, "VisuTextBlockLabelStyle");
        labelBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        labelBlock.Margin = new Thickness(0);
        Grid.SetRow(labelBlock, row);
        Grid.SetColumn(labelBlock, labelColumn);
        grid.Children.Add(labelBlock);

        ApplyFieldStyle(control);
        control.Margin = new Thickness(0);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, labelColumn + 1);
        if (fieldSpan > 1)
            Grid.SetColumnSpan(control, fieldSpan);
        grid.Children.Add(control);
    }

    /// <summary>A lookup field: the textbox plus a search-icon button
    /// at its end side, opening the field's search window.</summary>
    private static Grid LookupField(TextBox field, Action onSearch)
    {
        var host = new Grid();
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(field, 0);
        host.Children.Add(field);

        var search = new Button
        {
            Content = "\uE721",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Width = 32,
            MinWidth = 32,
            Padding = new Thickness(0),
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = T("MasterCards.Search")
        };
        search.SetResourceReference(StyleProperty, "VisuButtonStyle");
        System.Windows.Automation.AutomationProperties.SetName(search, T("MasterCards.Search"));
        search.Click += (_, _) => onSearch();
        Grid.SetColumn(search, 1);
        host.Children.Add(search);
        return host;
    }

    /// <summary>Currency lookup plus its equivalence field in one cell.</summary>
    private Grid BuildCurrencyField()
    {
        // Reserve enough width for all three elements. The previous
        // fixed 68px equivalence slot could force the localized label
        // into the currency field on compact window widths.
        var host = new Grid { MinWidth = 212 };
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 60 });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 76 });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76), MinWidth = 76 });

        var currency = LookupField(_txtCurrency, () => ResolveCurrencyField(fromSearch: true));
        Grid.SetColumn(currency, 0);
        host.Children.Add(currency);

        var equivalenceLabel = new TextBlock
        {
            Text = Tf("Invoice.Equivalence", "Equivalence"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 2, 0)
        };
        equivalenceLabel.MinWidth = 76;
        equivalenceLabel.TextWrapping = TextWrapping.NoWrap;
        equivalenceLabel.TextTrimming = TextTrimming.None;
        equivalenceLabel.TextAlignment = TextAlignment.Right;
        equivalenceLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Grid.SetColumn(equivalenceLabel, 1);
        host.Children.Add(equivalenceLabel);

        _txtEquivalence.MinWidth = 64;
        Grid.SetColumn(_txtEquivalence, 2);
        host.Children.Add(_txtEquivalence);
        return host;
    }

    /// <summary>
    /// Builds the invoice-number field with the shared six-button
    /// record navigator. Glyphs and direction are supplied by the
    /// central BaseWin navigator used by record cards and vouchers.
    /// </summary>
    private Grid BuildDocNoField()
    {
        // Six shared navigation buttons and the document number occupy
        // the header's end side; the width accounts for the shared button size.
        var host = new Grid { Width = 272 };
        _docNoHost = host;
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Button Nav(int delta)
        {
            var button = CreateNavArrowButton(delta, NavigateDocuments);
            _navButtons.Add(button);
            return button;
        }

        var buttons = new[]
        {
            Nav(int.MinValue), Nav(-10), Nav(-1), null,
            Nav(1), Nav(10), Nav(int.MaxValue)
        };
        for (var i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] is { } button)
            {
                Grid.SetColumn(button, i);
                host.Children.Add(button);
            }
        }
        _txtDocNo.TextAlignment = TextAlignment.Center;
        Grid.SetColumn(_txtDocNo, 3);
        host.Children.Add(_txtDocNo);
        ApplyDocNoDirection();
        return host;
    }

    /// <summary>
    /// Anchors the invoice-number strip to the form edge opposite the
    /// active reading direction. Button glyphs are supplied by the central
    /// BaseWin navigator and follow the window direction.
    /// </summary>
    private void ApplyDocNoDirection()
    {
        if (_docNoHost is not null)
            FlowAlign.End(_docNoHost);
        foreach (var button in _navButtons)
            if (NavArrowOffset(button.Tag as string) is int offset)
                StyleNavArrowButton(button, offset);
    }

    protected override void OnLanguageChanged() => ApplyDocNoDirection();

    /// <summary>
    /// Enables the navigation chevrons by position: all disabled for
    /// a new unsaved document; previous-side arrows disabled at the
    /// first document, next-side at the last. Existence is probed
    /// through the same repository path navigation uses, so binned
    /// documents never count.
    /// </summary>
    private void RefreshNavButtons()
    {
        if (_navButtons.Count == 0)
            return;
        var hasPrevious = false;
        var hasNext = false;
        try
        {
            if (_doc.DocId > 0)
            {
                hasPrevious = InvRepo.FindAdjacentDocumentId(_doc.DocId, _doc.Kind, -1) is not null;
                hasNext = InvRepo.FindAdjacentDocumentId(_doc.DocId, _doc.Kind, 1) is not null;
            }
            else
            {
                // New document shows last number + 1 and sits after the
                // last saved document: first/previous/last fetch saved
                // documents, next has nowhere further to go.
                hasPrevious = InvRepo.FindAdjacentDocumentId(0, _doc.Kind, int.MaxValue) is not null;
                hasNext = false;
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.RefreshNavButtons");
        }
        foreach (var button in _navButtons)
        {
            var delta = NavArrowOffset(button.Tag as string) ?? 0;
            // Last also fetches from the blank new document.
            button.IsEnabled = delta < 0 || delta == int.MaxValue
                ? hasPrevious
                : hasNext;
        }
    }

    private string CurrentSerialNumber()
        => _doc.DocId > 0
            ? LangDirSv.WesternDigits(_doc.DocNo)
            : _previewDocNo;

    private string CaptureEditState()
        => string.Join("\u001f",
            _txtParty.Text, _txtNotes.Text, _txtReceiptNo.Text,
            _txtReference.Text, _txtBranch.Text, _txtSalesRep.Text,
            _txtCostCenter.Text, _txtPaid.Text,
            string.Join(",", _doc.PaymentAllocations.Select(a => $"{a.MethodCode}:{a.Amount}")),
            string.Join("\u001e", _lines.Select(line =>
                $"{line.ItemCode}|{line.Description}|{line.QtyText}|{line.UnitPriceText}|{line.MarkColor}")));

    private bool ConfirmDiscardEdits()
        => (!WarnDirty
            && string.Equals(_editSnapshot, CaptureEditState(), StringComparison.Ordinal))
           || DlgSvc.ConfirmDestructive(
               this, T("RecordNavigation.DiscardChanges"),
               T("RecordNavigation.Title"), "Common.Discard", "Discard");

    private bool FetchTypedDocumentNumber(string typed)
    {
        try
        {
            var targetId = InvRepo.FindDocumentIdByNumber(typed, _doc.Kind);
            if (targetId is not long id)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                    new InvalidOperationException($"No document carries number {typed}."),
                    "InvoiceWin.FetchTypedDocumentNumber");
                ShowWarn("RecordNavigation.NotFound");
                return false;
            }
            if (id == _doc.DocId)
            {
                _txtDocNo.Text = CurrentSerialNumber();
                return true;
            }
            if (!ConfirmDiscardEdits())
                return false;
            var target = InvRepo.Load(id, _doc.Kind);
            if (target is null)
                return false;
            ApplyDoc(target);
            return _doc.DocId == id;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "InvoiceWin.FetchTypedDocumentNumber");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
            return false;
        }
    }

    /// <summary>
    /// W5 export section: an "Export invoice" flag plus the eight
    /// shipment/customs fields in the header's three-column scheme.
    /// The whole section exists only for sales invoices; the fields
    /// show only while the flag is on.
    /// </summary>
    private Grid BuildExportSection()
    {
        foreach (var tb in new[] { _txtIncoterm, _txtPortLoading, _txtPortDischarge, _txtCountryOrigin, _txtCustomsRef, _txtVesselFlight, _txtGrossWeight, _txtNetWeight })
        {
            tb.Width = double.NaN;
            tb.MinWidth = 60;
            tb.HorizontalAlignment = HorizontalAlignment.Stretch;
            tb.VerticalContentAlignment = VerticalAlignment.Center;
            tb.Margin = new Thickness(0);
        }

        _chkExport.Content = Tf("Invoice.ExportInvoice", "Export invoice");
        _chkExport.Margin = new Thickness(0, 2, 0, 2);
        _chkExport.Checked += (_, _) => UpdateExportVisibility();
        _chkExport.Unchecked += (_, _) => UpdateExportVisibility();

        var fields = new Grid { Margin = new Thickness(0) };
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        const double gap = 2;
        var colPorts = new Grid { Margin = new Thickness(gap) };
        for (var i = 0; i < 3; i++)
            colPorts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddLabeledCell(colPorts, 0, Tf("Invoice.Incoterm", "Incoterm"), _txtIncoterm);
        AddLabeledCell(colPorts, 1, Tf("Invoice.PortOfLoading", "Port of loading"), _txtPortLoading);
        AddLabeledCell(colPorts, 2, Tf("Invoice.PortOfDischarge", "Port of discharge"), _txtPortDischarge);

        var colCustoms = new Grid { Margin = new Thickness(gap) };
        for (var i = 0; i < 3; i++)
            colCustoms.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddLabeledCell(colCustoms, 0, Tf("Invoice.CountryOfOrigin", "Country of origin"), _txtCountryOrigin);
        AddLabeledCell(colCustoms, 1, Tf("Invoice.CustomsRef", "Customs reference"), _txtCustomsRef);
        AddLabeledCell(colCustoms, 2, Tf("Invoice.VesselFlight", "Vessel / flight"), _txtVesselFlight);

        var colWeights = new Grid { Margin = new Thickness(gap) };
        for (var i = 0; i < 2; i++)
            colWeights.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddLabeledCell(colWeights, 0, Tf("Invoice.GrossWeight", "Gross weight"), _txtGrossWeight);
        AddLabeledCell(colWeights, 1, Tf("Invoice.NetWeight", "Net weight"), _txtNetWeight);

        Grid.SetColumn(colWeights, 0);
        Grid.SetColumn(colCustoms, 1);
        Grid.SetColumn(colPorts, 2);
        fields.Children.Add(colWeights);
        fields.Children.Add(colCustoms);
        fields.Children.Add(colPorts);
        _exportFieldsPanel = fields;

        var section = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        section.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        section.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_chkExport, 0);
        section.Children.Add(_chkExport);
        Grid.SetRow(fields, 1);
        section.Children.Add(fields);
        _exportSection = section;
        UpdateExportVisibility();
        return section;
    }

    private void UpdateExportVisibility()
    {
        if (_exportSection is not null)
            _exportSection.Visibility = _doc.Kind == InvDocKind.SalesInvoice
                ? Visibility.Visible
                : Visibility.Collapsed;
        if (_exportFieldsPanel is not null)
            _exportFieldsPanel.Visibility = _chkExport.IsChecked == true
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    /// <summary>
    /// Side label + control in one form row of the host group grid: the
    /// label sits in the group's shared label column (FormLabelWidth) and
    /// the control stretches in the field column, so labels and field
    /// edges align down the whole group (Phenix rule — labels beside the
    /// field, never above it).
    /// </summary>
    private static void AddLabeledCell(Grid host, int row, string label, FrameworkElement control)
    {
        host.Tag = "SharedFormGrid";
        if (host.ColumnDefinitions.Count == 0)
        {
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ShouTech.App.Services.VisuId.FormLabelWidth) });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        var labelBlock = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            // Keep the label-to-field gap on the inner edge in both
            // directions: label is column 0, editor is column 1.
            Margin = new Thickness(0, 0, 2, 2)
        };
        labelBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Grid.SetRow(labelBlock, row);
        Grid.SetColumn(labelBlock, 0);
        host.Children.Add(labelBlock);

        ApplyFieldStyle(control);
        control.Margin = new Thickness(0, 0, 0, 2);
        Grid.SetRow(control, row);
        Grid.SetColumn(control, 1);
        host.Children.Add(control);
    }

    private void BuildPaymentCombo()
    {
        // The invoice selector has exactly three payment situations.
        // "Checks" is retained internally as the legacy bank-settlement token.
        var selected = (_cmbPayment.SelectedItem as ComboBoxItem)?.Tag?.ToString()
            ?? (_doc.PaymentMethod switch
            {
                InvPaymentMethod.Credit => "Credit",
                InvPaymentMethod.Bank or InvPaymentMethod.Checks => "Bank",
                _ => "Cash"
            });
        if (string.Equals(selected, "Checks", StringComparison.OrdinalIgnoreCase))
            selected = "Bank";
        var wasSyncing = _syncingPayment;
        _syncingPayment = true;
        try
        {
            _cmbPayment.Items.Clear();
            _cmbPayment.Items.Add(new ComboBoxItem
            {
                Content = Tf("Invoice.PaymentCash", "Cash"),
                Tag = "Cash"
            });
            _cmbPayment.Items.Add(new ComboBoxItem
            {
                Content = Tf("Invoice.PaymentCredit", "Credit"),
                Tag = "Credit"
            });
            _cmbPayment.Items.Add(new ComboBoxItem
            {
                Content = Tf("Invoice.PaymentBank", "Bank"),
                Tag = "Bank"
            });

            var idx = _cmbPayment.Items.Cast<ComboBoxItem>()
                .ToList().FindIndex(x => string.Equals(x.Tag?.ToString(), selected, StringComparison.Ordinal));
            _cmbPayment.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally { _syncingPayment = wasSyncing; }
    }

    /// <summary>Footer totals: three equal columns, uniform fields, tight spacing.</summary>
    private Grid BuildFooterPanel()
    {
        // Heights and padding come from the central styles (ControlHeight
        // 32, applied by AddLabeledCell); totals only opt into stretching.
        foreach (var tb in new[] { _txtLinesTotal, _txtInvoiceValue, _txtPaid, _txtLinesDiscount, _txtPaymentValue, _txtRemaining, _txtLinesExtra, _txtNet, _txtTotalMargin })
        {
            tb.Width = double.NaN;
            tb.MinWidth = 70;
            tb.HorizontalAlignment = HorizontalAlignment.Stretch;
            tb.VerticalContentAlignment = VerticalAlignment.Center;
            tb.Margin = new Thickness(0);
        }

        // The two hero numbers — lines total and net — take the
        // central grand-total treatment, highlighted under the
        // schedule like the sum/final pair in the Al-Ameen invoice
        // (owner comparison, 2026-12-01).
        _txtNet.SetResourceReference(FrameworkElement.StyleProperty, "VisuGrandTotalStyle");
        _txtLinesTotal.SetResourceReference(FrameworkElement.StyleProperty, "VisuGrandTotalStyle");

        var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (IsOpening)
        {
            // Opening inventory footer: the entered value only —
            // no discount, extra, payment or remaining. The opening
            // journal already carries the inventory account balance.
            var openingGrid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            openingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            openingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            openingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var openingTotals = new Grid { Margin = new Thickness(2, 0, 2, 0) };
            openingTotals.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddLabeledCell(openingTotals, 0, Tf("Invoice.LinesTotal", "Lines total"), _txtLinesTotal);
            Grid.SetColumn(openingTotals, 2);
            openingGrid.Children.Add(openingTotals);
            return openingGrid;
        }

        var colExtra = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        colExtra.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        colExtra.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        colExtra.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddLabeledCell(colExtra, 0, Tf("Invoice.LinesExtra", "Lines extra"), _txtLinesExtra);
        AddLabeledCell(colExtra, 1, Tf("Invoice.Net", "Net"), _txtNet);
        // W5 live margin total (sales invoices / quotations only).
        if (MarginApplies)
            AddLabeledCell(colExtra, 2, Tf("Invoice.TotalMargin", "Gross margin"), _txtTotalMargin);

        var colDisc = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        for (var i = 0; i < 3; i++)
            colDisc.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddLabeledCell(colDisc, 0, Tf("Invoice.LinesDiscount", "Lines discount"), _txtLinesDiscount);
        // Payment amount + its payment-methods button, adjacent in
        // one cell: the button opens the split window (InvPayWin).
        var payCell = new Grid();
        payCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        payCell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_txtPaymentValue, 0);
        payCell.Children.Add(_txtPaymentValue);
        _btnPayMethods.Content = Tf("Invoice.PayMethodsButton", "Methods");
        _btnPayMethods.Tag = "Invoice.PayMethodsButton";
        _btnPayMethods.ToolTip = Tf("Invoice.PayMethodsTitle", "Payment methods");
        _btnPayMethods.Margin = new Thickness(4, 0, 0, 0);
        _btnPayMethods.Padding = new Thickness(8, 0, 8, 0);
        _btnPayMethods.Visibility = InvPayAllocMath.AppliesTo(_doc.Kind)
            ? Visibility.Visible : Visibility.Collapsed;
        try { _btnPayMethods.SetResourceReference(StyleProperty, "VisuButtonStyle"); }
        catch (Exception exPay)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exPay, "InvoiceWin.BuildFooterPanel");
        }
        _btnPayMethods.Click += (_, _) => OpenPaymentMethods();
        Grid.SetColumn(_btnPayMethods, 1);
        payCell.Children.Add(_btnPayMethods);
        AddLabeledCell(colDisc, 1, Tf("Invoice.PaymentValue", "Payment amount"), payCell);
        AddLabeledCell(colDisc, 2, Tf("Invoice.Remaining", "Remaining"), _txtRemaining);

        var colTotals = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        for (var i = 0; i < 3; i++)
            colTotals.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddLabeledCell(colTotals, 0, Tf("Invoice.LinesTotal", "Lines total"), _txtLinesTotal);
        AddLabeledCell(colTotals, 1, Tf("Invoice.InvoiceValue", "Invoice value"), _txtInvoiceValue);
        AddLabeledCell(colTotals, 2, Tf("Invoice.Paid", "Total paid"), _txtPaid);

        Grid.SetColumn(colExtra, 0);
        Grid.SetColumn(colDisc, 1);
        Grid.SetColumn(colTotals, 2);
        grid.Children.Add(colExtra);
        grid.Children.Add(colDisc);
        grid.Children.Add(colTotals);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_lblTaxStatement, 1);
        Grid.SetColumnSpan(_lblTaxStatement, 3);
        grid.Children.Add(_lblTaxStatement);
        return grid;
    }

    private void ConfigureGrid()
    {
        _grid.AutoGenerateColumns = false;
        _grid.SelectionChanged += (_, _) => PublishInfoSelection();
        _grid.CanUserAddRows = false;
        _grid.CanUserResizeRows = false;
        _grid.HeadersVisibility = DataGridHeadersVisibility.All;
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
        _grid.AlternationCount = 2;
        _grid.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _grid.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _grid.Margin = new Thickness(0);
        try
        {
            _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
            _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
            _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
            _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
            _grid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
            _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, GridEngine.DocumentTintKey(_doc.Kind.ToString()));
        }
        catch (Exception exL546)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL546, "InvoiceWin.ConfigureGrid");
        }

        // Stable identity keeps this grid's column layout attached to the
        // invoice lines even if another table is added to the window later.
        _grid.Name = "InvoiceLinesGrid";

        // Shared grid policy: virtualization, row numbering, keyboard/context
        // behavior and the window's table palette.
        GridEngine.ApplyDocumentTint(_grid, _doc.Kind.ToString());

        _grid.ItemsSource = _lines;
        _grid.Columns.Clear();

        // Six fixed invoice columns: item, first unit, quantity,
        // unit price, calculated line total and line statement.
        _descColumn = TextCol(nameof(LineVm.Description), 180, Tf("Invoice.ColItem", "Item"));
        // The item name column takes the remaining width so the
        // table fills the window at any size instead of ending
        // mid-window (Man 2026-12-25).
        _descColumn.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        _descColumn.MinWidth = 180;
        _grid.Columns.Add(_descColumn);
        _unitColumn = TextCol(nameof(LineVm.Unit), 70, Tf("Invoice.ColUnit", "Unit"));
        _unitColumn.IsReadOnly = true;
        _grid.Columns.Add(_unitColumn);
        _qtyColumn = NumericTextCol(nameof(LineVm.QtyText), 60, Tf("Invoice.ColQty", "Qty"));
        _grid.Columns.Add(_qtyColumn);
        _priceColumn = NumericTextCol(nameof(LineVm.UnitPriceText), 90, Tf("Invoice.ColUnitPrice", "Unit price"));
        _grid.Columns.Add(_priceColumn);
        _lineTotalColumn = new DataGridTextColumn
        {
            Header = Tf("Invoice.ColLineTotal", "Line total"),
            Binding = new Binding(nameof(LineVm.LineTotalText)) { Mode = BindingMode.OneWay },
            Width = 100,
            IsReadOnly = true,
            CellStyle = TryFindResource("VisuDataGridNumericCellStyle") as Style
        };
        _grid.Columns.Add(_lineTotalColumn);
        _notesColumn = TextCol(nameof(LineVm.Notes), 150, Tf("Invoice.ColNotes", "Statement"));
        _grid.Columns.Add(_notesColumn);

        // Optional columns (spec item 4) — shown/hidden and ordered
        // through the column chooser, persisted per user (WinPref).
        _codeColumn = TextCol(nameof(LineVm.ItemCode), 80, Tf("Invoice.ColCode", "Code"));
        _grid.Columns.Add(_codeColumn);
        _discountColumn = NumericTextCol(nameof(LineVm.DiscountPctText), 60, Tf("Invoice.ColDiscount", "Disc %"));
        _grid.Columns.Add(_discountColumn);
        // Search cell, never a combo column (Man 2026-12-25):
        // typing part of the tax code or its name inserts the
        // unique code; blank clears the line tax.
        _taxCodeColumn.Header = Tf("Invoice.ColTaxCode", "Tax system");
        _taxCodeColumn.Binding = new Binding(nameof(LineVm.TaxCode)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
        _taxCodeColumn.Width = 125;
        GridSrchCell.Attach<TaxSvc.TaxCodeRec>(_grid, _taxCodeColumn,
            () => _taxCodes, x => x.Code, x => x.Code,
            (row, match) => ((LineVm)row).TaxCode = match.Code,
            row => ((LineVm)row).TaxCode = string.Empty,
            searchable: x => x.Code + " " + x.Name);
        _taxCodeColumn.IsReadOnly = !TaxSvc.IsEnabled || _taxCodes.Count == 0;
        /* Keep the tax-code column identity stable: DisplayIndex changes
           when users reorder columns, so event logic must not depend on it. */
        _grid.Columns.Add(_taxCodeColumn);
        _taxRateColumn = NumericTextCol(nameof(LineVm.TaxRateText), 60, Tf("Invoice.ColTax", "Tax %"));
        _taxRateColumn.IsReadOnly = !TaxSvc.IsEnabled || _taxCodes.Count == 0;
        _grid.Columns.Add(_taxRateColumn);
        // W5 live margin: (net unit price − current valuation cost) ×
        // qty per line, recomputed on every edit; — when no cost can
        // be resolved. Sales invoices and quotations only.
        _marginColumn.Header = Tf("Invoice.ColMargin", "Margin");
        _marginColumn.Binding = new Binding(nameof(LineVm.MarginText)) { Mode = BindingMode.OneWay };
        _marginColumn.Width = 85;
        _marginColumn.IsReadOnly = true;
        _marginColumn.CellStyle = TryFindResource("VisuDataGridNumericCellStyle") as Style;
        _marginColumn.Visibility = Visibility.Collapsed;
        _grid.Columns.Add(_marginColumn);
        _warehouseColumn = TextCol(nameof(LineVm.WarehouseName), 110, Tf("Invoice.ColWarehouse", "Warehouse"));
        _grid.Columns.Add(_warehouseColumn);
        _barcodeColumn = TextCol(nameof(LineVm.BarcodeText), 125, Tf("Invoice.ColBarcode", "Barcode"));
        _barcodeColumn.IsReadOnly = true;
        _grid.Columns.Add(_barcodeColumn);
        _unitFactorColumn = NumericTextCol(nameof(LineVm.UnitFactorText), 80, Tf("Invoice.ColUnitFactor", "Equivalent"));
        _unitFactorColumn.IsReadOnly = true;
        _grid.Columns.Add(_unitFactorColumn);
        // Item information and specifications: optional columns the
        // user adds/removes by right-clicking a table header (Man
        // 2026-12-25). Read-only card data, hidden by default.
        _infoColumns.Clear();
        foreach (var (prop, key, fallback, width) in new[]
        {
            (nameof(LineVm.ItemClass), "Specs.Class", "Class", 110.0),
            (nameof(LineVm.ItemsGroup), "Specs.ItemsGroup", "Items Group", 110.0),
            (nameof(LineVm.Brand), "Specs.Brand", "Brand", 110.0),
            (nameof(LineVm.Model), "Specs.Model", "Model", 110.0),
            (nameof(LineVm.Color), "Specs.Color", "Color", 90.0),
            (nameof(LineVm.SizeSpec), "Specs.SizeSpec", "Size / Spec", 110.0),
            (nameof(LineVm.Grade), "Specs.Grade", "Grade", 90.0),
            (nameof(LineVm.Origin), "Specs.Origin", "Country of Origin", 120.0),
            (nameof(LineVm.Manufacturer), "Specs.Manufacturer", "Manufacturer", 130.0),
            (nameof(LineVm.SpecsSummary), "Specs.Summary", "Specifications", 260.0),
        })
        {
            var col = TextCol(prop, width, Tf(key, fallback));
            col.IsReadOnly = true;
            col.Visibility = Visibility.Collapsed;
            _infoColumns.Add(col);
            _grid.Columns.Add(col);
        }
        // Every other optional column starts hidden; the chooser
        // (visibility + placement) reveals them per user.
        _codeColumn.Visibility = Visibility.Visible;
        if (IsServiceDoc)
        {
            // Default service columns exactly (Man 2026-12-25):
            // item name, unit, quantity, code, barcode. No price,
            // total, discount or tax — a transfer has no amounts.
            // Statement, equivalent and the item-information
            // columns are added by right-clicking a header.
            _descColumn.DisplayIndex = 0;
            _unitColumn.DisplayIndex = 1;
            _qtyColumn.DisplayIndex = 2;
            _codeColumn.DisplayIndex = 3;
            _barcodeColumn.DisplayIndex = 4;
            _notesColumn.DisplayIndex = 5;
            _unitFactorColumn.DisplayIndex = 6;
            for (var i = 0; i < _infoColumns.Count; i++)
                _infoColumns[i].DisplayIndex = 7 + i;
            _priceColumn.Visibility = Visibility.Collapsed;
            _lineTotalColumn.Visibility = Visibility.Collapsed;
            _notesColumn.Visibility = Visibility.Collapsed;
            _unitFactorColumn.Visibility = Visibility.Collapsed;
            _barcodeColumn.Visibility = Visibility.Visible;
        }
        if (IsOpening)
        {
            // Default opening columns (Man 2026-12-25): item name,
            // unit, quantity, unit price, line total, code,
            // barcode and the item's class (the code determines
            // the parent class). Statement, equivalent and the
            // other item information are added by right-clicking
            // a header; discount and tax never appear.
            _descColumn.DisplayIndex = 0;
            _unitColumn.DisplayIndex = 1;
            _qtyColumn.DisplayIndex = 2;
            _priceColumn.DisplayIndex = 3;
            _lineTotalColumn.DisplayIndex = 4;
            _codeColumn.DisplayIndex = 5;
            _barcodeColumn.DisplayIndex = 6;
            if (_infoColumns.Count > 0)
            {
                _infoColumns[0].DisplayIndex = 7; // class
                _infoColumns[0].Visibility = Visibility.Visible;
                for (var i = 1; i < _infoColumns.Count; i++)
                    _infoColumns[i].DisplayIndex = 7 + i;
            }
            _notesColumn.DisplayIndex = 7 + _infoColumns.Count;
            _unitFactorColumn.DisplayIndex = 8 + _infoColumns.Count;
            _notesColumn.Visibility = Visibility.Collapsed;
            _unitFactorColumn.Visibility = Visibility.Collapsed;
            _barcodeColumn.Visibility = Visibility.Visible;
        }
        _discountColumn.Visibility = Visibility.Collapsed;
        _taxCodeColumn.Visibility = !IsCalmDoc && TaxSvc.IsEnabled && _taxCodes.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        _taxRateColumn.Visibility = !IsCalmDoc && TaxSvc.IsEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        _warehouseColumn.Visibility = Visibility.Collapsed;
        _marginColumn.Visibility = Visibility.Collapsed;
        _barcodeColumn.Visibility = Visibility.Visible;
        _unitFactorColumn.Visibility = IsCalmDoc
            ? Visibility.Collapsed
            : Visibility.Visible;

        ApplySavedColumnLayout();
        if (IsOpening)
        {
            // A saved layout can never bring discount or tax into
            // opening inventory, and its default columns stay.
            foreach (var banned in new DataGridColumn[]
                     { _discountColumn, _taxCodeColumn, _taxRateColumn, _marginColumn })
            {
                banned.Visibility = Visibility.Collapsed;
                DataGridTableBehavior.SetColumnChoosable(banned, false);
            }
            foreach (var core in new DataGridColumn[]
                     { _descColumn, _unitColumn, _qtyColumn, _priceColumn,
                       _lineTotalColumn, _codeColumn, _barcodeColumn })
                core.Visibility = Visibility.Visible;
            if (_infoColumns.Count > 0)
                _infoColumns[0].Visibility = Visibility.Visible;
        }
        if (IsServiceDoc)
        {
            // A saved layout from before can never bring amounts
            // back into a transfer, and its five default columns
            // stay.
            foreach (var amount in new DataGridColumn[]
                     { _priceColumn, _lineTotalColumn, _discountColumn,
                       _taxCodeColumn, _taxRateColumn, _marginColumn })
            {
                amount.Visibility = Visibility.Collapsed;
                DataGridTableBehavior.SetColumnChoosable(amount, false);
            }
            foreach (var core in new DataGridColumn[]
                     { _descColumn, _unitColumn, _qtyColumn,
                       _codeColumn, _barcodeColumn })
                core.Visibility = Visibility.Visible;
        }

        _grid.CellEditEnding += OnCellEditEnding;
        _grid.PreparingCellForEdit += AttachItemSuggestions;
        // Reaching the price cell offers the price dropdown.
        _grid.CurrentCellChanged += (_, _) =>
        {
            if (ReferenceEquals(_grid.CurrentCell.Column, _priceColumn)
                && _grid.CurrentCell.Item is LineVm priceLine
                && _grid.IsKeyboardFocusWithin)
                Dispatcher.BeginInvoke(new Action(() => ShowPriceDropdown(priceLine)),
                    System.Windows.Threading.DispatcherPriority.Background);
        };
        _grid.PreviewKeyDown += OnInvoiceGridPreviewKeyDown;
        _grid.PreviewMouseRightButtonDown += (_, e) =>
        {
            var row = FindGridRow(e.OriginalSource as DependencyObject);
            if (row?.Item is LineVm line)
            {
                _grid.SelectedItem = line;
                var cell = FindVisualCell(e.OriginalSource as DependencyObject);
                if (cell is not null)
                    _grid.CurrentCell = new DataGridCellInfo(line, cell.Column);
            }
        };
        // Central right-mouse mechanism (Man 2026-12-24): the
        // invoice cell set registers with it, so a header
        // right-click gets the column checkbox list instead of
        // this line menu. Six fixed columns are mandatory in that
        // list; margin appears only with the fields permission.
        foreach (var core in IsServiceDoc
                     ? new DataGridColumn[]
                       { _descColumn, _unitColumn, _qtyColumn,
                         _codeColumn, _barcodeColumn }
                     : new DataGridColumn[]
                       { _descColumn, _unitColumn, _qtyColumn, _priceColumn,
                         _lineTotalColumn, _notesColumn })
            DataGridTableBehavior.SetColumnMandatory(core, true);
        DataGridTableBehavior.SetColumnChoosable(_marginColumn,
            MarginApplies && HasFieldsPermission());
        DataGridTableBehavior.SetCellMenuFactory(
            _grid, BuildInvoiceLineContextMenu);
        // Audit mark on a SAVED line writes straight to the stored
        // line (posted included); an unsaved draft line's mark
        // rides the model and persists on Save.
        DataGridTableBehavior.SetMarkPersist(_grid, (item, color) =>
            item is LineVm line && _doc.DocId > 0 && line.LineNo > 0 &&
            InvRepo.SetLineMark(_doc.Kind, _doc.DocId, line.LineNo, color,
                AppState.CurrentUser?.Username ?? Environment.UserName));
        // Central row actions (insert/delete/duplicate from the
        // row-number menu) change the collection, not a cell:
        // totals follow the collection itself.
        _lines.CollectionChanged -= LinesCollectionChanged;
        _lines.CollectionChanged += LinesCollectionChanged;
    }

    private sealed record InvoicePriceOption(string Level, string ResourceKey, string Fallback);

    private List<InvoicePriceOption> InvoicePriceOptions()
    {
        // Price types only (Man 2026-12-24): sale, purchase,
        // cost, half-wholesale, wholesale, special, average,
        // last sale to customer, last purchase from supplier — plus history-derived customer and
        // last-purchase options. Retail/work/export/online/
        // minimum/approved are deleted everywhere.
        var options = new List<InvoicePriceOption>
        {
            new("Sale", "Invoice.PriceSale", "Sale price"),
            new("HalfWholesale", "Invoice.PriceHalfWholesale", "Half-wholesale price"),
            new("Wholesale", "Invoice.PriceWholesale", "Wholesale price"),
            new("Special", "Invoice.PriceSpecial", "Special price"),
            new("AverageSale", "Invoice.PriceAverageSale", "Average sale price"),
            new("Purchase", "Invoice.PricePurchase", "Purchase price"),
            new("Cost", "Invoice.PriceCost", "Cost price"),
            new("LastCustomerSale", "Invoice.PriceLastCustomerSale", "Last sale to customer"),
            new("LastSupplierPurchase", "Invoice.PriceLastSupplierPurchase", "Last purchase from supplier")
        };
        if (_doc.IsSalesSide)
            options.Insert(6, new InvoicePriceOption("Customer", "Invoice.PriceCustomer", "Customer price"));
        return options;
    }

    private void LinesCollectionChanged(object? sender,
        System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => RefreshTotals();

    private ContextMenu BuildInvoiceLineContextMenu()
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        MenuItem Add(string key, string fallback, Action action, bool enabled = true)
        {
            // No dead entries: inapplicable actions do not appear.
            if (!enabled)
                return new MenuItem();
            var item = new MenuItem
            {
                Header = Tf(key, fallback),
                Padding = new Thickness(8, 3, 8, 3),
                MinHeight = 28,
                FontSize = 12
            };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }

        Add("Invoice.CtxAddLine", "New line", AddInvoiceLine,
            _doc.Status == InvDocStatus.Draft);
        Add("Invoice.CtxDeleteLine", "Delete line", RemoveSelectedInvoiceLine,
            _doc.Status == InvDocStatus.Draft && _grid.SelectedItem is LineVm);
        Add("Invoice.CtxDuplicateLine", "Duplicate line", DuplicateSelectedInvoiceLine,
            _doc.Status == InvDocStatus.Draft && _grid.SelectedItem is LineVm);
        menu.Items.Add(new Separator { Margin = new Thickness(0, 1, 0, 1) });
        Add("Invoice.CtxCopySelected", "Copy selected", CopySelectedInvoiceLine,
            _grid.SelectedItem is LineVm);
        Add("Invoice.CtxCopyAll", "Copy all", CopyAllInvoiceLines, _lines.Count > 0);

        var pastePrices = new MenuItem
        {
            Header = Tf("Invoice.CtxPastePrices", "Paste prices"),
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 28,
            FontSize = 12,
            IsEnabled = _doc.Status == InvDocStatus.Draft &&
                        _grid.SelectedItem is LineVm &&
                        _lines.Any(x => x.ItemId is > 0 || !string.IsNullOrWhiteSpace(x.ItemCode))
        };
        foreach (var option in InvoicePriceOptions())
        {
            var child = new MenuItem
            {
                Header = Tf(option.ResourceKey, option.Fallback),
                Tag = option.Level,
                Padding = new Thickness(8, 3, 8, 3),
                MinHeight = 28,
                FontSize = 12
            };
            child.Click += (_, _) => ApplyInvoicePrice(option.Level, Tf(option.ResourceKey, option.Fallback));
            pastePrices.Items.Add(child);
        }
        if (pastePrices.IsEnabled)
            menu.Items.Add(pastePrices);
        menu.Items.Add(new Separator { Margin = new Thickness(0, 1, 0, 1) });
        // Adapted original set (>10 options): line movement, clear,
        // information, select-all and column fitting beside the
        // entry/price actions above.
        Add("Invoice.CtxMoveUp", "Move line up", () => MoveSelectedInvoiceLine(-1),
            _doc.Status == InvDocStatus.Draft && _grid.SelectedItem is LineVm);
        Add("Invoice.CtxMoveDown", "Move line down", () => MoveSelectedInvoiceLine(1),
            _doc.Status == InvDocStatus.Draft && _grid.SelectedItem is LineVm);
        Add("Invoice.CtxClearLine", "Clear line", ClearSelectedInvoiceLine,
            _doc.Status == InvDocStatus.Draft && _grid.SelectedItem is LineVm);
        Add("Invoice.CtxInformation", "Information", ShowSelectedLineInformation,
            _grid.SelectedItem is LineVm line0 && (line0.ItemId is > 0 || !string.IsNullOrWhiteSpace(line0.ItemCode)));
        Add("Invoice.CtxSelectAll", "Select all", () => _grid.SelectAll(), _lines.Count > 0);
        Add("Common.Search", "Search", () => GridSearchBehavior.OpenSearch(_grid), _lines.Count > 0);
        Add("Invoice.CtxFitColumns", "Fit columns", FitInvoiceColumns, _grid.Columns.Count > 0);
        menu.Items.Add(new Separator { Margin = new Thickness(0, 1, 0, 1) });
        if (_grid.SelectedItem is LineVm)
            menu.Items.Add(DataGridTableBehavior.BuildMarkMenuItem(_grid));
        Add("Invoice.CtxDeleteEmpty", "Delete empty lines", DeleteEmptyInvoiceLines,
            _doc.Status == InvDocStatus.Draft && _lines.Any(IsEmptyInvoiceLine));
        Add("Invoice.CtxRecalculate", "Recalculate totals", RefreshTotals);
        return menu;
    }

    private void AddInvoiceLine()
    {
        if (_doc.Status != InvDocStatus.Draft) return;
        var line = new LineVm
        {
            TaxCode = _doc.TaxCode ?? string.Empty,
            TaxRate = _doc.DefaultTaxRate,
            TaxCalculationMode = _taxCodes.FirstOrDefault(x =>
                string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase))?.CalculationMode ?? "Exclusive",
            WarehouseName = _txtWarehouse.Text.Trim()
        };
        var selectedIndex = _grid.SelectedItem is LineVm selected ? _lines.IndexOf(selected) : -1;
        var insertAt = selectedIndex >= 0 ? selectedIndex + 1 : _lines.Count;
        _lines.Insert(insertAt, line);
        _grid.SelectedItem = line;
        _grid.CurrentCell = new DataGridCellInfo(line, _descColumn);
        _grid.ScrollIntoView(line, _descColumn);
        RefreshTotals();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _grid.Focus();
            _grid.BeginEdit();
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void RemoveSelectedInvoiceLine()
    {
        if (_doc.Status != InvDocStatus.Draft || _grid.SelectedItem is not LineVm line) return;
        _lines.Remove(line);
        RefreshTotals();
    }

    private void DuplicateSelectedInvoiceLine()
    {
        if (_doc.Status != InvDocStatus.Draft || _grid.SelectedItem is not LineVm source) return;
        var copy = LineVm.FromLine(source.ToLine());
        // A duplicated row is a NEW line: it must not claim the
        // source row's line identity (on a linked return that would
        // point two rows at one original line).
        copy.LineNo = 0;
        copy.MarkColor = null;
        var index = _lines.IndexOf(source);
        _lines.Insert(index + 1, copy);
        _grid.SelectedItem = copy;
        _grid.CurrentCell = new DataGridCellInfo(copy, _descColumn);
        RefreshTotals();
    }

    private static bool IsEmptyInvoiceLine(LineVm line)
        => line.ItemId is null && string.IsNullOrWhiteSpace(line.ItemCode) &&
           string.IsNullOrWhiteSpace(line.Description);

    private LineVm NewBlankLine() => new()
    {
        TaxCode = _doc.TaxCode ?? string.Empty,
        TaxRate = _doc.DefaultTaxRate,
        TaxCalculationMode = _taxCodes.FirstOrDefault(x =>
            string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase))?.CalculationMode ?? "Exclusive",
        WarehouseName = _doc.WarehouseName
    };

    private void DeleteEmptyInvoiceLines()
    {
        if (_doc.Status != InvDocStatus.Draft) return;
        foreach (var line in _lines.Where(IsEmptyInvoiceLine).ToList())
            _lines.Remove(line);
        RefreshTotals();
    }

    private static string Tsv(string? value)
        => (value ?? string.Empty).Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");

    private void CopySelectedInvoiceLine()
    {
        if (_grid.SelectedItem is not LineVm line) return;
        try
        {
            Clipboard.SetText(string.Join("\t", new[]
            {
                Tsv(line.ItemCode), Tsv(line.Description), Tsv(line.Unit),
                Tsv(line.QtyText), Tsv(line.UnitPriceText), Tsv(line.DiscountPctText),
                Tsv(line.TaxRateText), Tsv(line.Notes)
            }));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.CopySelectedInvoiceLine");
        }
    }

    private void CopyAllInvoiceLines()
    {
        if (_lines.Count == 0) return;
        try
        {
            var rows = new List<string>
            {
                string.Join("\t", new[]
                {
                    Tf("Invoice.ColCode", "Code"), Tf("Invoice.ColItem", "Item"),
                    Tf("Invoice.ColUnit", "Unit"), Tf("Invoice.ColQty", "Qty"),
                    Tf("Invoice.ColUnitPrice", "Unit price"), Tf("Invoice.ColDiscount", "Discount %"),
                    Tf("Invoice.ColTax", "Tax %"), Tf("Invoice.ColNotes", "Notes")
                })
            };
            rows.AddRange(_lines.Select(line => string.Join("\t", new[]
            {
                Tsv(line.ItemCode), Tsv(line.Description), Tsv(line.Unit),
                Tsv(line.QtyText), Tsv(line.UnitPriceText), Tsv(line.DiscountPctText),
                Tsv(line.TaxRateText), Tsv(line.Notes)
            })));
            Clipboard.SetText(string.Join(Environment.NewLine, rows));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.CopyAllInvoiceLines");
        }
    }

    private void MoveSelectedInvoiceLine(int delta)
    {
        if (_grid.SelectedItem is not LineVm line) return;
        var index = _lines.IndexOf(line);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _lines.Count) return;
        _lines.Move(index, target);
        _grid.SelectedItem = line;
        _grid.CurrentCell = new DataGridCellInfo(line, _descColumn);
        RefreshTotals();
    }

    private void ClearSelectedInvoiceLine()
    {
        if (_grid.SelectedItem is not LineVm line) return;
        var blank = NewBlankLine();
        var index = _lines.IndexOf(line);
        if (index < 0) return;
        _lines[index] = blank;
        _grid.SelectedItem = blank;
        _grid.CurrentCell = new DataGridCellInfo(blank, _descColumn);
        RefreshTotals();
    }

    private void ShowSelectedLineInformation()
    {
        if (_grid.SelectedItem is not LineVm line) return;
        if (line.ItemId is not > 0 && string.IsNullOrWhiteSpace(line.ItemCode))
            return;
        InfoWin.ShowFor(
            new InfoRef(InfoKind.Item, line.ItemId, line.ItemCode),
            CurrentInfoContext, this);
    }

    private void FitInvoiceColumns()
    {
        foreach (var column in _grid.Columns)
        {
            if (column.Visibility != Visibility.Visible) continue;
            column.Width = new DataGridLength(0, DataGridLengthUnitType.Auto);
        }
    }

    /// <summary>
    /// Reaching the price cell offers every price kind in a small
    /// dropdown (sale, purchase, cost, work, last purchase,
    /// supplier, approved and the sale levels). Choosing one asks
    /// the same scope question as the right-mouse price menu:
    /// Yes = that price type on every line, No = selected line.
    /// </summary>
    private void ShowPriceDropdown(LineVm line)
    {
        if (_doc.Status != InvDocStatus.Draft) return;
        if (line.ItemId is not > 0 && string.IsNullOrWhiteSpace(line.ItemCode))
            return;
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        foreach (var option in InvoicePriceOptions())
        {
            var price = TaxSvc.ResolveExplicitPrice(
                _doc.PartyCode, line.ItemId, line.ItemCode,
                option.Level, line.Unit, _doc.CurrencyCode,
                _dtDate.SelectedDate ?? _doc.DocDate);
            var label = Tf(option.ResourceKey, option.Fallback);
            var item = new MenuItem
            {
                Header = price is decimal value && value > 0m
                    ? $"{label} - {value.ToString("0.####", CultureInfo.InvariantCulture)}"
                    : label,
                IsEnabled = price is decimal enabled && enabled > 0m,
                Padding = new Thickness(8, 3, 8, 3),
                MinHeight = 28,
                FontSize = 12
            };
            var level = option.Level;
            item.Click += (_, _) =>
            {
                _grid.SelectedItem = line;
                ApplyInvoicePrice(level, label);
            };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = _grid;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void ApplyInvoicePrice(string priceLevel, string priceLabel)
    {
        if (_doc.Status != InvDocStatus.Draft || _grid.SelectedItem is not LineVm selected)
            return;

        var scope = DlgSvc.AskYesNoCancel(this, Tf("Invoice.ApplyPriceScope", "Apply this price to all invoice lines? Choose No to apply it only to the selected line."), priceLabel);
        if (scope == DlgSvc.Choice.Cancel) return;

        var targets = scope == DlgSvc.Choice.Yes
            ? _lines.ToList()
            : new List<LineVm> { selected };
        var updated = 0;
        var missing = 0;
        foreach (var line in targets)
        {
            if (line.ItemId is not > 0 && string.IsNullOrWhiteSpace(line.ItemCode))
            {
                missing++;
                continue;
            }
            var price = TaxSvc.ResolveExplicitPrice(
                _doc.PartyCode, line.ItemId, line.ItemCode,
                priceLevel, line.Unit, _doc.CurrencyCode,
                _dtDate.SelectedDate ?? _doc.DocDate);
            if (price is not decimal value || value <= 0m)
            {
                missing++;
                continue;
            }
            line.UnitPriceText = value.ToString("0.####", CultureInfo.InvariantCulture);
            line.NotifyTotals();
            updated++;
        }
        RefreshTotals();
        _lblStatus.Text = Tf("Invoice.PriceApplied", "Price applied to {0} line(s); no matching price was found for {1} line(s).")
            .Replace("{0}", updated.ToString(CultureInfo.InvariantCulture))
            .Replace("{1}", missing.ToString(CultureInfo.InvariantCulture));
    }

    private static DataGridRow? FindGridRow(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is DataGridRow row) return row;
            source = WpfTree.ParentOf(source);
        }
        return null;
    }

    private static DataGridCell? FindVisualCell(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is DataGridCell cell) return cell;
            source = WpfTree.ParentOf(source);
        }
        return null;
    }

    // ------------------------------------------------------------------
    // Optional columns: chooser + per-user persistence (spec item 4).
    // The chooser button sits at the END of the grid's header strip
    // (built in BuildUi); the five core columns never enter the
    // chooser — they are fixed by the spec. Every optional column is
    // backed by a real LineVm field; nothing is invented.
    // ------------------------------------------------------------------

    private sealed record OptionalColumn(string Key, DataGridColumn Column, string HeaderKey);

    private List<OptionalColumn> OptionalColumns()
    {
        var list = new List<OptionalColumn>
        {
            new("ItemCode", _codeColumn, "Invoice.ColCode"),
        };
        if (!IsCalmDoc)
        {
            list.Add(new("DiscountPct", _discountColumn, "Invoice.ColDiscount"));
            list.Add(new("TaxCode", _taxCodeColumn, "Invoice.ColTaxCode"));
            list.Add(new("TaxRate", _taxRateColumn, "Invoice.ColTax"));
            list.Add(new("Margin", _marginColumn, "Invoice.ColMargin"));
            list.Add(new("Warehouse", _warehouseColumn, "Invoice.ColWarehouse"));
        }
        list.Add(new("Barcode", _barcodeColumn, "Invoice.ColBarcode"));
        list.Add(new("UnitFactor", _unitFactorColumn, "Invoice.ColUnitFactor"));
        if (IsCalmDoc)
            list.Add(new("Notes", _notesColumn, "Invoice.ColNotes"));
        var infoKeys = new[]
        {
            ("ItemClass", "Specs.Class"), ("ItemsGroup", "Specs.ItemsGroup"),
            ("Brand", "Specs.Brand"), ("Model", "Specs.Model"),
            ("Color", "Specs.Color"), ("SizeSpec", "Specs.SizeSpec"),
            ("Grade", "Specs.Grade"), ("Origin", "Specs.Origin"),
            ("Manufacturer", "Specs.Manufacturer"),
            ("SpecsSummary", "Specs.Summary"),
        };
        for (var i = 0; i < _infoColumns.Count && i < infoKeys.Length; i++)
            list.Add(new(infoKeys[i].Item1, _infoColumns[i], infoKeys[i].Item2));
        return list;
    }

    private string ColumnScope()
    {
        var user = AppState.CurrentUser?.Username ?? "anonymous";
        var company = AppState.CurrentCompanyCode ?? "no-company";
        return $"{company}/{user}/Inv:{_doc.Kind}";
    }

    private void ApplySavedColumnLayout()
    {
        var saved = WinPref.LoadReportColumns(ColumnScope());
        if (saved is null || saved.Count == 0)
            return;
        var optionals = OptionalColumns().ToDictionary(o => o.Key, StringComparer.Ordinal);
        foreach (var rec in saved.OrderBy(r => r.Order))
        {
            if (!optionals.TryGetValue(rec.Key, out var opt))
                continue;
            // The margin column only exists on sales/quotation docs
            // for holders of the DOC.FIELDS right (PERM L5).
            if (opt.Key == "Margin" && (!MarginApplies || !HasFieldsPermission()))
                continue;
            opt.Column.Visibility = rec.Visible ||
                DataGridTableBehavior.GetColumnMandatory(opt.Column)
                ? Visibility.Visible
                : Visibility.Collapsed;
            opt.Column.DisplayIndex = (IsServiceDoc ? 3 : 6) + rec.Order;
            if (rec.Width is > 30 and < 600)
                opt.Column.Width = rec.Width;
        }
    }

    private void OnColumnsClick(object sender, RoutedEventArgs e)
    {
        var optionals = OptionalColumns()
            .Where(o => o.Key != "Margin" || (MarginApplies && HasFieldsPermission()))
            .OrderBy(o => o.Column.DisplayIndex)
            .ToList();
        var items = optionals.Select(o => new ColChsWin.Item
        {
            Key = o.Key,
            Header = T(o.HeaderKey),
            Visible = o.Column.Visibility == Visibility.Visible,
            Locked = DataGridTableBehavior.GetColumnMandatory(o.Column)
        });
        var dialog = new ColChsWin(items) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        var recs = new List<WinPref.ColumnRec>();
        foreach (var (item, idx) in dialog.Result.Select((item, idx) => (item, idx)))
        {
            var opt = optionals.First(o => o.Key == item.Key);
            opt.Column.Visibility = item.Visible || item.Locked
                ? Visibility.Visible
                : Visibility.Collapsed;
            opt.Column.DisplayIndex = (IsServiceDoc ? 3 : 6) + idx;
            recs.Add(GridLayoutBehavior.Capture(
                item.Key, item.Visible, idx, opt.Column));
        }
        WinPref.SaveReportColumns(ColumnScope(), recs);
    }

    private void OnInvoiceGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter
            && e.Key != Key.F4
            && !(e.Key == Key.Down && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)))
            return;
        if (!ReferenceEquals(_grid.CurrentCell.Column, _unitColumn)
            || _grid.SelectedItem is not LineVm line
            || line.ItemId is not > 0)
            return;

        e.Handled = true;
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        PickInvoiceUnit(line);
    }

    // applyDefaultUnit: a freshly entered item takes the
    // basic unit marked on its card for this side (Man
    // 2026-12-24: Sale/Both for sales, Purchase/Both for
    // purchases), else the document-side sales/purchase unit,
    // else the default unit; every unit stays in the options
    // (priority only, never exclusion). Loading a saved
    // document keeps the unit already on the line, and
    // keepCurrentUnit keeps a unit identified by its own
    // scanned/typed barcode.
    private void LoadLineUnitOptions(LineVm line, MatRepo.MatRec? item = null,
        bool applyDefaultUnit = false, bool keepCurrentUnit = false)
    {
        item ??= line.ItemId is > 0 ? MatRepo.LoadById(line.ItemId.Value) : null;
        line.UnitOptions.Clear();
        if (item is null)
        {
            if (!string.IsNullOrWhiteSpace(line.Unit))
            {
                var factor = line.ItemId is > 0
                    ? WarnGate.UnitEquivalent(line.ItemId.Value, line.Unit)
                    : 1m;
                line.UnitOptions.Add(new InvoiceUnitOption
                {
                    Unit = line.Unit,
                    Factor = factor > 0 ? factor : 1m,
                    Barcode = line.BarcodeText,
                    Price = ParseDec(line.UnitPriceText, 0),
                    TaxCode = line.TaxCode,
                    TaxRate = line.TaxRate
                });
            }
            return;
        }

        // Item information / specification columns read the card.
        line.ItemClass = item.Class ?? string.Empty;
        line.ItemsGroup = item.GroupCode ?? string.Empty;
        line.Brand = item.Brand ?? string.Empty;
        line.Model = item.Model ?? string.Empty;
        line.Color = item.Color ?? string.Empty;
        line.SizeSpec = item.SizeSpec ?? string.Empty;
        line.Grade = item.Grade ?? string.Empty;
        line.Origin = item.OriginCountry ?? string.Empty;
        line.Manufacturer = item.Manufacturer ?? string.Empty;
        line.SpecsSummary = string.Join(" · ", item.Attributes
            .Select(a => $"{a.Key}: {a.Value}"));

        var currentUnit = line.Unit;
        var currentPrice = ParseDec(line.UnitPriceText, 0);
        var currentFactor = string.IsNullOrWhiteSpace(currentUnit)
            ? 1m
            : WarnGate.UnitEquivalent(item.Id, currentUnit);
        if (currentFactor <= 0) currentFactor = 1m;

        // ALL units are offered on both sides.
        var units = new List<(string? Name, decimal Factor, string? Barcode, MatUnitRow? Row)>();
        foreach (var row in ReadItemUnitRows(item))
            units.Add((row.UnitName, row.Factor ?? 0m, row.Barcode, row));

        // Keep legacy columns as a fallback for older cards whose units_json
        // has not been populated yet. JSON rows are added first so their
        // unit-specific factor, barcode and prices remain authoritative.
        units.Add((item.Unit1, item.Unit1Factor, item.Unit1Barcode, null));
        units.Add((item.Unit2, item.Unit2Factor, item.Unit2Barcode, null));
        units.Add((item.Unit3, item.Unit3Factor, item.Unit3Barcode, null));
        units.Add((item.Unit4, item.Unit4Factor, item.Unit4Barcode, null));
        units.Add((item.Unit5, item.Unit5Factor, item.Unit5Barcode, null));

        var preferredUnit = MatRepo.MarkedUnit(item, _doc.IsSalesSide)
            ?? (_doc.IsSalesSide ? item.SalesUnit : item.PurchaseUnit);
        if (!string.IsNullOrWhiteSpace(preferredUnit)
            && units.Any(u => string.Equals(u.Name?.Trim(), preferredUnit.Trim(),
                StringComparison.OrdinalIgnoreCase)))
            units.Add((preferredUnit, 0m, null, null));
        if (!string.IsNullOrWhiteSpace(item.DefaultUnit)
            && units.Any(u => string.Equals(u.Name?.Trim(), item.DefaultUnit.Trim(),
                StringComparison.OrdinalIgnoreCase)))
            units.Add((item.DefaultUnit, 0m, null, null));
        if (!string.IsNullOrWhiteSpace(currentUnit))
            units.Add((currentUnit, 0m, line.BarcodeText, null));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in units)
        {
            var name = source.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
                continue;

            var factor = source.Factor > 0
                ? source.Factor
                : WarnGate.UnitEquivalent(item.Id, name);
            if (factor <= 0) factor = 1m;

            var barcode = source.Barcode?.Trim() ?? string.Empty;
            if (barcode.Length == 0)
                barcode = item.ExtraBarcodes.FirstOrDefault(item =>
                    string.Equals(item.UnitName, name, StringComparison.OrdinalIgnoreCase))?.Barcode ?? string.Empty;
            if (barcode.Length == 0
                && string.Equals(name, item.DefaultUnit, StringComparison.OrdinalIgnoreCase))
                barcode = item.Gtin ?? string.Empty;

            var scaledPrice = currentPrice > 0
                ? currentPrice * factor / currentFactor
                : 0m;
            var specificPrice = FindUnitPrice(item, name, source.Row);
            var price = specificPrice > 0 ? specificPrice : scaledPrice;
            line.UnitOptions.Add(new InvoiceUnitOption
            {
                Unit = name,
                Factor = factor,
                Barcode = barcode,
                Price = price,
                TaxCode = line.TaxCode,
                TaxRate = line.TaxRate
            });
        }

        // Default selection: a freshly entered item takes the
        // document-side preferred unit, then the default unit;
        // loading a saved line keeps its current unit first.
        InvoiceUnitOption? selected = null;
        if (applyDefaultUnit && keepCurrentUnit)
        {
            // The typed/scanned barcode named this unit (e.g.
            // the box); the basic-unit default must not
            // replace it with the piece.
            selected = line.UnitOptions.FirstOrDefault(option =>
                string.Equals(option.Unit, currentUnit,
                    StringComparison.OrdinalIgnoreCase));
        }
        if (applyDefaultUnit && selected is null)
        {
            selected = line.UnitOptions.FirstOrDefault(option =>
                string.Equals(option.Unit, preferredUnit,
                    StringComparison.OrdinalIgnoreCase));
            selected ??= line.UnitOptions.FirstOrDefault(option =>
                string.Equals(option.Unit, item.DefaultUnit,
                    StringComparison.OrdinalIgnoreCase));
        }
        selected ??= line.UnitOptions.FirstOrDefault(item =>
            string.Equals(item.Unit, currentUnit, StringComparison.OrdinalIgnoreCase));
        selected ??= line.UnitOptions.FirstOrDefault(item =>
            string.Equals(item.Unit, preferredUnit, StringComparison.OrdinalIgnoreCase));
        selected ??= line.UnitOptions.FirstOrDefault();
        if (selected is not null)
        {
            // A item always enters the invoice with a real unit.
            line.Unit = selected.Unit;
            line.PreviousUnit = selected.Unit;
            ApplyUnitMetadata(line, selected);

            // Purchase invoices can use the unit-specific purchase
            // price immediately — including when the default-unit
            // default replaced the auto-filled unit, whose price
            // was scaled/specific for the selected unit above.
            // Sales pricing remains with the party price resolver,
            // which has customer and contract priority.
            if (!_doc.IsSalesSide && selected.Price > 0
                && (currentPrice <= 0
                    || (applyDefaultUnit
                        && !string.Equals(selected.Unit, currentUnit,
                            StringComparison.OrdinalIgnoreCase))))
                line.UnitPriceText = selected.Price.ToString("0.####", CultureInfo.InvariantCulture);
        }
    }

    internal static IReadOnlyList<MatUnitRow> ReadItemUnitRows(MatRepo.MatRec item)
    {
        if (string.IsNullOrWhiteSpace(item.UnitsJson))
            return Array.Empty<MatUnitRow>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<MatUnitRow>>(item.UnitsJson)
                ?? new List<MatUnitRow>();
        }
        catch (System.Text.Json.JsonException ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvoiceWin.ReadItemUnitRows");
            return Array.Empty<MatUnitRow>();
        }
    }

    private decimal FindUnitPrice(MatRepo.MatRec item, string unit, MatUnitRow? unitRow = null)
    {
        // Opening goods price is COST (Man 2026-12-26), never a
        // sale or purchase price.
        var levels = IsOpening
            ? new[] { "Cost" }
            : _doc.IsSalesSide
                ? new[] { "Customer", "Sale", "HalfWholesale", "Wholesale", "Special" }
                : new[] { "Purchase", "LastPurchase" };
        var candidates = item.PriceLines
            .Where(item => item.Price > 0
                && string.Equals(item.UnitName, unit, StringComparison.OrdinalIgnoreCase)
                && IsPriceLineValid(item.ValidFrom, item.ValidTo))
            .OrderBy(item =>
            {
                var index = Array.FindIndex(levels, level =>
                    string.Equals(level, item.PriceLevel, StringComparison.OrdinalIgnoreCase));
                return index < 0 ? int.MaxValue : index;
            });
        var listedPrice = candidates.FirstOrDefault()?.Price ?? 0m;
        if (listedPrice > 0m)
            return listedPrice;

        if (IsOpening)
        {
            if (unitRow?.PriceCost is > 0m)
                return unitRow.PriceCost.Value;
            var factor = unitRow?.Factor is > 0m ? unitRow.Factor.Value : 1m;
            var cardCost = item.PriceCost > 0m ? item.PriceCost
                : item.AvgCost > 0m ? item.AvgCost : item.Cost;
            return cardCost > 0m ? cardCost * factor : 0m;
        }
        if (unitRow is null)
            return 0m;
        if (!_doc.IsSalesSide)
            return unitRow.PricePurchase is > 0m ? unitRow.PricePurchase.Value : 0m;

        // The selected-unit sales resolver replaces this display fallback
        // with the party/contract/tier result after selection. Show the
        // item's own unit price here rather than scaling Unit 1's price.
        foreach (var price in new[]
        {
            unitRow.PriceSale,
            unitRow.PriceHalfWholesale,
            unitRow.PriceWholesale,
            unitRow.PriceSpecial
        })
        {
            if (price is > 0m)
                return price.Value;
        }
        return 0m;
    }

    private bool IsPriceLineValid(string? validFrom, string? validTo)
    {
        var date = _doc.DocDate.Date;
        if (DateTime.TryParse(validFrom, CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            && from.Date > date)
            return false;
        if (DateTime.TryParse(validTo, CultureInfo.InvariantCulture, DateTimeStyles.None, out var to)
            && to.Date < date)
            return false;
        return true;
    }

    private static void ApplyUnitMetadata(LineVm line, InvoiceUnitOption option)
    {
        line.BarcodeText = option.Barcode;
        line.UnitFactorText = option.FactorText;
    }

    private void PickInvoiceUnit(LineVm line)
    {
        if (line.ItemId is not > 0)
            return;
        if (line.UnitOptions.Count == 0)
            LoadLineUnitOptions(line);
        if (line.UnitOptions.Count == 0)
            return;

        var picker = new Window
        {
            Title = Tf("Invoice.SelectUnit", "Select item unit"),
            Width = 720,
            MinWidth = 560,
            Height = 390,
            MinHeight = 280,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            FlowDirection = FlowDirection,
            FontFamily = FontFamily,
            FontSize = FontSize
        };
        picker.SetResourceReference(Window.BackgroundProperty, "BackgroundBrush");
        picker.SetResourceReference(Window.ForegroundProperty, "TextBrush");

        var root = new DockPanel { Margin = new Thickness(10), LastChildFill = true };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = FlowDirection == FlowDirection.RightToLeft
                ? HorizontalAlignment.Left // FlowAlign
                : HorizontalAlignment.Right, // FlowAlign
            Margin = new Thickness(0, 8, 0, 0)
        };
        var choose = new Button
        {
            Content = Tf("Common.Select", "Select"),
            MinWidth = 92,
            MinHeight = 28,
            Margin = new Thickness(4, 0, 0, 0),
            IsDefault = true
        };
        var cancel = new Button
        {
            Content = Tf("Common.Cancel", "Cancel"),
            MinWidth = 92,
            MinHeight = 28,
            Margin = new Thickness(4, 0, 0, 0),
            IsCancel = true
        };
        var table = new DataGrid
        {
            Name = "InvoiceUnitPickerGrid",
            AutoGenerateColumns = false,
            ItemsSource = line.UnitOptions,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserResizeRows = false,
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.All,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FlowDirection = FlowDirection,
            SelectedItem = line.UnitOptions.FirstOrDefault(item =>
                string.Equals(item.Unit, line.Unit, StringComparison.OrdinalIgnoreCase))
        };
        table.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        table.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        table.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        table.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        table.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");

        void AddColumn(string header, string binding, double width)
        {
            table.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(binding),
                Width = width,
                IsReadOnly = true
            });
        }

        AddColumn(Tf("Invoice.ColUnit", "Unit"), nameof(InvoiceUnitOption.Unit), 105);
        AddColumn(Tf("Invoice.ColUnitFactor", "Equivalent"), nameof(InvoiceUnitOption.FactorText), 90);
        AddColumn(Tf("Invoice.ColBarcode", "Barcode"), nameof(InvoiceUnitOption.Barcode), 155);
        AddColumn(Tf("Invoice.ColUnitPrice", "Unit price"), nameof(InvoiceUnitOption.PriceText), 105);
        AddColumn(Tf("Invoice.ColTaxCode", "Tax code"), nameof(InvoiceUnitOption.TaxCode), 95);
        AddColumn(Tf("Invoice.ColTax", "Tax %"), nameof(InvoiceUnitOption.TaxRateText), 70);
        GridLayoutBehavior.Attach(table, this, 0);

        void Accept()
        {
            if (table.SelectedItem is not InvoiceUnitOption selected)
                return;
            picker.Tag = selected;
            picker.DialogResult = true;
        }

        choose.Click += (_, _) => Accept();
        actions.Children.Add(choose);
        actions.Children.Add(cancel);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(table);
        picker.Content = root;
        table.MouseDoubleClick += (_, _) => Accept();
        picker.PreviewKeyDown += (_, e) =>
        {
            // A focused button (Cancel included) keeps its native
            // Enter; the picker shortcut is for the table only.
            if (e.Key == Key.Enter
                && Keyboard.FocusedElement is not Button)
            {
                Accept();
                e.Handled = true;
            }
        };

        if (picker.ShowDialog() == true && picker.Tag is InvoiceUnitOption selectedUnit)
            ApplyInvoiceUnit(line, selectedUnit);
    }

    private System.Collections.Generic.List<(long ItemId, decimal Qty)> DocumentGroupLines()
        => _lines.Where(x => x.ItemId is > 0)
            .Select(x => (x.ItemId!.Value, ParseDec(x.QtyText, 0)))
            .ToList();

    private void ApplyInvoiceUnit(LineVm line, InvoiceUnitOption selected)
    {
        var oldUnit = line.Unit;
        var oldFactor = line.ItemId is > 0 && !string.IsNullOrWhiteSpace(oldUnit)
            ? WarnGate.UnitEquivalent(line.ItemId.Value, oldUnit)
            : 1m;
        if (oldFactor <= 0) oldFactor = 1m;

        var price = selected.Price;
        if (_doc.IsSalesSide)
        {
            var resolution = TaxSvc.ResolveSalesPrice(
                _doc.PartyCode, line.ItemId, line.ItemCode,
                ParseDec(line.QtyText, 1), selected.Unit, _doc.CurrencyCode, _doc.DocDate,
                "INVOICE", DocumentGroupLines());
            if (resolution is not null)
            {
                if (resolution.Price > 0)
                    price = resolution.Price;
                line.DiscountPctText = (resolution.PromotionExclusive ? resolution.DiscountPct : Math.Max(line.ManualDiscountPct, resolution.DiscountPct))
                    .ToString("0.##", CultureInfo.InvariantCulture);
            }
        }
        if (price <= 0 && ParseDec(line.UnitPriceText, 0) > 0)
            price = ParseDec(line.UnitPriceText, 0) * selected.Factor / oldFactor;

        line.Unit = selected.Unit;
        line.PreviousUnit = selected.Unit;
        if (price > 0)
            line.UnitPriceText = price.ToString("0.####", CultureInfo.InvariantCulture);
        line.TaxCode = selected.TaxCode;
        line.TaxRate = selected.TaxRate;
        ApplyUnitMetadata(line, selected);
        line.NotifyTotals();
        WarnDirty = true;
        RefreshTotals();
    }

    private void AttachItemSuggestions(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if ((!ReferenceEquals(e.Column, _descColumn) && !ReferenceEquals(e.Column, _codeColumn))
            || e.EditingElement is not TextBox editor
            || e.Row.Item is not LineVm line)
            return;

        _itemSuggest?.Detach();
        _itemSuggest = new LookupSuggest<MatRepo.MatLookupRec>(
            editor,
            query => Task.Run<IReadOnlyList<MatRepo.MatLookupRec>>(
                () => MatRepo.SearchLookup(query, 8)),
            item => $"{item.Name}  |  {item.Code}",
            selected =>
            {
                var item = MatRepo.LoadById(selected.Id);
                if (item is null)
                    return;
                var match = TaxSvc.MatchItem(item.Code, _doc.TaxProgramCode, _doc.DocDate);
                if (match is not null)
                    FillLineFromMatch(line, match, item);
                else
                {
                    line.ItemId = item.Id;
                    line.ItemCode = item.Code;
                    line.Description = item.Name;
                    line.LastItemText = item.Name;
                    LoadLineUnitOptions(line, item, applyDefaultUnit: true);
                }
                line.NotifyTotals();
                WarnDirty = true;
                RefreshTotals();
                RefreshResolvedItemLine(line, moveToQuantity: true);
            },
            query => ContextSearch.Item(this, query, picked =>
            {
                ApplyPickedItems(line, picked);
                editor.Text = ReferenceEquals(e.Column, _descColumn)
                    ? line.Description
                    : line.ItemCode;
                RefreshTotals();
                RefreshResolvedItemLine(line, moveToQuantity: true);
            }));
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        WarnDirty = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (e.Row.Item is LineVm line)
            {
                // Item entry (spec item 3): a commit in the NAME
                // or CODE cell resolves the item first, so the
                // price resolution below sees the linked item.
                if (ReferenceEquals(e.Column, _descColumn))
                    ResolveItemEntry(line, line.Description);
                else if (ReferenceEquals(e.Column, _codeColumn))
                    ResolveItemEntry(line, line.ItemCode);

                if (ReferenceEquals(e.Column, _taxCodeColumn) && TaxSvc.IsEnabled)
                {
                    var selectedTax = _taxCodes.FirstOrDefault(x =>
                        string.Equals(x.Code, line.TaxCode, StringComparison.OrdinalIgnoreCase));
                    line.TaxRate = selectedTax?.Rate ?? 0m;
                    line.TaxCalculationMode = selectedTax?.CalculationMode ?? "Exclusive";
                }
                if (ReferenceEquals(e.Column, _discountColumn))
                    line.ManualDiscountPct = ParseDec(line.DiscountPctText, 0);

                // Company file options: price behavior on unit
                // change — scale by the equivalent factor, else
                // restore the default price for the new unit.
                if (ReferenceEquals(e.Column, _unitColumn)
                    && line.ItemId is > 0
                    && !string.Equals(line.PreviousUnit, line.Unit, StringComparison.OrdinalIgnoreCase))
                {
                    var companyOptions = CoOptSvc.Load();
                    var currentPrice = ParseDec(line.UnitPriceText, 0);
                    if (companyOptions.ScalePriceByFactorOnUnitChange && currentPrice > 0)
                    {
                        var oldEq = WarnGate.UnitEquivalent(line.ItemId.Value, line.PreviousUnit);
                        var newEq = WarnGate.UnitEquivalent(line.ItemId.Value, line.Unit);
                        if (oldEq > 0 && newEq > 0)
                            line.UnitPriceText = (currentPrice * newEq / oldEq)
                                .ToString("0.####", CultureInfo.InvariantCulture);
                    }
                    else if (companyOptions.RestorePriceOnUnitChange)
                    {
                        // Zeroing lets the sales resolver below refill
                        // for the new unit; the purchase side refills
                        // from the governed price basis here.
                        line.UnitPriceText = "0";
                        if (!_doc.IsSalesSide)
                        {
                            var rematch = TaxSvc.MatchItem(
                                line.ItemCode, _doc.TaxProgramCode, _doc.DocDate);
                            if (rematch is not null && rematch.Price > 0)
                                line.UnitPriceText = WarnGate.PurchaseDefaultPrice(rematch.Id, rematch.Price)
                                    .ToString("0.####", CultureInfo.InvariantCulture);
                        }
                    }
                    line.PreviousUnit = line.Unit;
                }

                // W7a: a sales line whose item was just entered with
                // no price yet is filled from the ONE price resolver
                // (contract hook -> customer price -> price list by
                // party tier -> tier column -> item card); the
                // provenance shows in the status line, and the automatic
                // discount % from discount_rules is applied when higher.
                if (_doc.IsSalesSide && !string.IsNullOrWhiteSpace(line.ItemCode))
                {
                    line.ItemId = CardStore.ResolveItem(line.ItemCode)?.Id ?? line.ItemId;
                    var resolution = TaxSvc.ResolveSalesPrice(
                        _doc.PartyCode, line.ItemId, line.ItemCode,
                        ParseDec(line.QtyText, 1), line.Unit, _doc.CurrencyCode, _doc.DocDate,
                        "INVOICE", DocumentGroupLines());
                    if (resolution is not null)
                    {
                        if (ParseDec(line.UnitPriceText, 0) == 0 && resolution.Price > 0)
                        {
                            line.UnitPriceText = resolution.Price.ToString("0.####", CultureInfo.InvariantCulture);
                            _lblStatus.Text = Tf("Pricing.Resolved", "Price {0} from {1}")
                                .Replace("{0}", resolution.Price.ToString("0.####", CultureInfo.InvariantCulture))
                                .Replace("{1}", resolution.Source);
                        }
                        var effectiveDiscount = resolution.PromotionExclusive ? resolution.DiscountPct : Math.Max(line.ManualDiscountPct, resolution.DiscountPct);
                        line.DiscountPctText = effectiveDiscount.ToString("0.##", CultureInfo.InvariantCulture);
                    }
                }

                line.NotifyTotals();
                RefreshTotals();
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ResolveParty()
    {
        if (_doc.PartyId is not null &&
            string.Equals(_txtParty.Text.Trim(), _doc.PartyName, StringComparison.OrdinalIgnoreCase))
            return;
        if (string.IsNullOrWhiteSpace(_txtParty.Text))
        {
            _doc.PartyId = null;
            _doc.PartyCode = string.Empty;
            _doc.PartyName = string.Empty;
            if (_doc.PaymentMethod == InvPaymentMethod.Credit)
                _txtPartyAccount.Clear();
            return;
        }
        (long? Id, string Code, string Name)? found;
        try
        {
            found = CardStore.MatchParty(_txtParty.Text, customer: _doc.IsSalesSide);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is ShouTech.Domain.AppError)
        {
            // W1: blacklisted party — clear rejection, party not applied.
            // Clear the stored identity too, so a later Save cannot post
            // against the previously selected party.
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.ResolveParty");
            _doc.PartyId = null;
            _doc.PartyCode = string.Empty;
            _doc.PartyName = string.Empty;
            if (_doc.PaymentMethod == InvPaymentMethod.Credit)
                _txtPartyAccount.Clear();
            DlgSvc.Warning(this, ex.Message, Title);
            return;
        }
        if (found is null)
        {
            if (!string.IsNullOrWhiteSpace(_txtParty.Text))
            {
                OpenPartyPicker();
                // A cancelled picker leaves the typed text unresolved;
                // do not keep the previous party's identity behind it.
                if (!string.Equals(_txtParty.Text.Trim(), _doc.PartyName, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(_txtParty.Text.Trim(), _doc.PartyCode, StringComparison.OrdinalIgnoreCase))
                {
                    _doc.PartyId = null;
                    _doc.PartyCode = string.Empty;
                    _doc.PartyName = string.Empty;
                    if (_doc.PaymentMethod == InvPaymentMethod.Credit)
                        _txtPartyAccount.Clear();
                }
            }
            return;
        }
        ApplyParty(found.Value.Id, found.Value.Code, found.Value.Name);
    }

    private void ApplyParty(long? id, string code, string name, string? glAccountCode = null)
    {
        _doc.PartyId = id;
        _doc.PartyCode = code;
        _doc.PartyName = name;
        _txtParty.Text = name;

        if (_doc.PaymentMethod == InvPaymentMethod.Credit)
            _txtPartyAccount.Text = ResolvePartyAccountDisplay(code, glAccountCode);
        PublishInfoSelection();
    }

    private string ResolvePartyAccountDisplay(string partyCode, string? glAccountCode = null)
    {
        if (string.IsNullOrWhiteSpace(partyCode))
            return string.Empty;

        var accountCode = glAccountCode?.Trim();
        if (string.IsNullOrWhiteSpace(accountCode))
        {
            var kind = _doc.IsSalesSide ? PartyKinds.Customer : PartyKinds.Supplier;
            var party = AppHost.MasterCards?.GetPartyByCodeAsync(CurrentCompanyCode, kind, partyCode)
                .GetAwaiter().GetResult();
            accountCode = party?.GlAccountCode?.Trim();
        }

        // Match the posting resolver: use the party-specific ledger when
        // configured, otherwise the company control account (AR 1201 / AP 2201).
        if (string.IsNullOrWhiteSpace(accountCode))
            accountCode = _doc.IsSalesSide ? "1201" : "2201";

        var account = AccRepo.MatchAccount(accountCode).Account;
        if (account is null ||
            !string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(account.Status, "Active", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return AccRepo.FormatAccountDisplay(account);
    }

    /// <summary>Opens the party search window (the customer field's
    /// search button and the ambiguous-match fallback).</summary>
    private void OpenPartyPicker()
    {
        var picker = new PartySearchWin
        {
            Owner = this,
            KindFilter = _doc.IsSalesSide ? PartyKinds.Customer : PartyKinds.Supplier,
            InitialQuery = _txtParty.Text.Trim()
        };
        if (picker.ShowDialog() == true && picker.SelectedPartyCode is { } code)
        {
            try
            {
                var found = TaxSvc.ResolveParty(code, customer: _doc.IsSalesSide);
                if (found is not null)
                    ApplyParty(found.Value.Id, code, found.Value.Name);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ShouTech.Domain.AppError)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.ApplyPartyByCode");
                DlgSvc.Warning(this, ex.Message, Title);
            }
        }
    }

    // ---- Global Information Window provider (INFO_WINDOW_STUDY) ----
    // The current line's item (with the document's party as
    // context, so last-price-to-this-customer resolves); with no line
    // selected, the document's party itself. No projected balance
    // here: invoice lines are mid-edit in mixed units — the
    // projection is a POS-surface behavior (PosWin).

    public InfoRef? CurrentInfoRef
        => _grid.SelectedItem is LineVm line && line.ItemId is > 0
            ? new InfoRef(InfoKind.Item, Id: line.ItemId)
            : _doc.PartyId is > 0
                ? new InfoRef(_doc.Kind.IsSales() ? InfoKind.Customer : InfoKind.Supplier, Id: _doc.PartyId)
                : null;

    public InfoContext? CurrentInfoContext
        => _doc.PartyId is > 0
            ? new InfoContext(
                PartyLedgerId: _doc.PartyId,
                PartyKind: _doc.Kind.IsSales() ? "C" : "S",
                WarehouseId: _doc.WarehouseId)
            : null;

    private void RefreshTotalsFromFooterInputs()
    {
        _doc.LinesDiscountAmount = ParseDec(_txtLinesDiscount.Text, 0);
        _doc.LinesExtraAmount = ParseDec(_txtLinesExtra.Text, 0);
        _doc.PaidAmount = ParseDec(_txtPaid.Text, 0);
        RefreshTotals();
    }

    private void RefreshTotals()
    {
        // Keep doc lines in sync for computed properties
        _doc.Lines = _lines.Select(l => l.ToLine()).ToList();
        _doc.LinesDiscountAmount = ParseDec(_txtLinesDiscount.Text, 0);
        _doc.LinesExtraAmount = ParseDec(_txtLinesExtra.Text, 0);
        _doc.PaidAmount = ParseDec(_txtPaid.Text, 0);

        _txtLinesTotal.Text = FormatAmt(_doc.LinesTotal);
        _txtInvoiceValue.Text = FormatAmt(_doc.InvoiceValue);
        _txtRemaining.Text = FormatAmt(_doc.RemainingAmount);
        _txtNet.Text = FormatAmt(_doc.NetAmount);
        if (!_txtPaymentValue.IsFocused)
            _txtPaymentValue.Text = FormatAmt(_doc.PaidAmount);
        RefreshMarginDisplay();
        RefreshTaxStatement();

        _lblStatus.Text = _doc.Status switch
        {
            InvDocStatus.Posted => Tf("Invoice.StatusPosted", "Posted"),
            InvDocStatus.Posting => Tf("Invoice.StatusPosting", "Posting — reconciliation required"),
            InvDocStatus.Cancelled => Tf("Invoice.StatusCancelled", "Cancelled"),
            _ => Tf("Invoice.StatusDraft", "Draft")
        };
        RefreshEInvoiceStatus();
    }

    /// <summary>Names each tax on the document with rate, base and
    /// amount (Ultimate 11.21). Hidden when tax is disabled for the
    /// company, on stock-only documents, or when no line carries a
    /// tax — a tax-free document invents no statement.</summary>
    private void RefreshTaxStatement()
    {
        var rows = IsServiceDoc || !TaxSvc.IsEnabled
            ? Array.Empty<TaxStatementEntry>()
            : _doc.TaxStatement(code => _taxCodes.FirstOrDefault(x =>
                string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase))?.Name);
        _lblTaxStatement.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count == 0)
        {
            _lblTaxStatement.Text = string.Empty;
            return;
        }
        _lblTaxStatement.Text = string.Join("    ", rows.Select(r =>
            $"{r.Name} {r.Rate.ToString("0.##", CultureInfo.InvariantCulture)}%: " +
            $"{Tf("Invoice.TaxBase", "base")} {FormatAmt(r.TaxableBase)} = {FormatAmt(r.Amount)}"));
    }

    /// <summary>Gulf e-invoicing (migration 142): shows the stored
    /// e-invoice state for the open document and enables the action
    /// only for posted sales documents.</summary>
    private void RefreshEInvoiceStatus()
    {
        var applies = _doc.Kind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn;
        _lblEinvStatus.Visibility = applies ? Visibility.Visible : Visibility.Collapsed;
        _btnEinv.IsEnabled = applies && _doc.Status == InvDocStatus.Posted && _doc.DocId > 0;
        if (!applies) return;
        try
        {
            var record = _doc.DocId > 0 ? EinvSvc.LatestRecord(_doc.DocId, _doc.Kind) : null;
            var state = record?.Status switch
            {
                "cleared" => Tf("Invoice.EInvoiceCleared", "cleared"),
                "reported" => Tf("Invoice.EInvoiceReported", "reported"),
                "rejected" => Tf("Invoice.EInvoiceRejected", "rejected"),
                "failed" => Tf("Invoice.EInvoiceFailed", "failed"),
                "submitted" => Tf("Invoice.EInvoiceSubmitted", "submission in flight / outcome unknown"),
                "validated" => Tf("Invoice.EInvoiceValidated", "ready to send"),
                "generated" => Tf("Invoice.EInvoiceGenerated", "generated"),
                _ => Tf("Invoice.EInvoiceNone", "not sent")
            };
            _lblEinvStatus.Text = Tf("Invoice.EInvoiceStatus", "E-invoice: {0}", state);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.RefreshEInvoiceStatus");
            _lblEinvStatus.Text = Tf("Invoice.EInvoiceStatus", "E-invoice: {0}", Tf("Invoice.EInvoiceNone", "not sent"));
        }
    }

    private async Task SendEInvoiceAsync()
    {
        try
        {
            var record = EinvSvc.Generate(_doc.DocId, _doc.Kind, CurrentUserId);
            if (record.CountryCode == "SA")
            {
                try
                {
                    record = await EinvSvc.SubmitSaudiAsync(record.SubmissionId, CurrentUserId);
                }
                catch (AppError ex) when (ex.Code is ErrorCodes.EinvoiceOnboardingRequired
                    or ErrorCodes.EinvoiceSigningUnavailable)
                {
                    // Generated and validated; submission waits for the
                    // company's onboarding credentials.
                    ReportWindowError(ex, MessageBoxImage.Information);
                }
            }
            RefreshEInvoiceStatus();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
            RefreshEInvoiceStatus();
        }
    }

    private static string FormatAmt(decimal v)
        => v.ToString("N3", CultureInfo.CurrentCulture);

    /// <summary>
    /// W5 live margin refresh: resolves each line's valuation cost
    /// ONCE per item (cached on the line view-model) through the
    /// fail-soft TaxSvc facade, then restates the footer total from
    /// the lines that have a cost. Lines without a resolvable cost
    /// keep the — placeholder and contribute nothing; when NO line
    /// has a cost the total is — too. Never throws into editing.
    /// </summary>
    private void RefreshMarginDisplay()
    {
        if (!MarginApplies) return;
        if (!HasFieldsPermission()) { _txtTotalMargin.Text = "—"; return; }
        try
        {
            var anyCost = false;
            var total = 0m;
            foreach (var line in _lines)
            {
                var itemId = line.ItemId ?? CardStore.ResolveItem(line.ItemCode)?.Id;
                if (itemId is > 0 && line.CostItemId != itemId)
                {
                    line.ItemId = itemId;
                    line.CostItemId = itemId;
                    line.UnitCost = TaxSvc.GetItemCost(itemId);
                    line.NotifyTotals();
                }
                if (line.MarginAmount is decimal margin)
                {
                    anyCost = true;
                    total += margin;
                }
            }
            _txtTotalMargin.Text = anyCost ? FormatAmt(total) : "—";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.RefreshMarginDisplay");
            _txtTotalMargin.Text = "—";
        }
    }

    /// <summary>W5: an export weight as entered — blank or unparsable
    /// means "not recorded" (null), never a fabricated zero.</summary>
    private static decimal? ParseWeight(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out var v)) return v;
        if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return v;
        return null;
    }

    /// <summary>Print / PDF through the company's default print
    /// design for this document kind (Invoice Designer, B3); no
    /// design = the built-in layout. Resolution failures degrade to
    /// the built-in layout inside DocDesignRepo (reported there).</summary>
    private async Task PrintWithDesignAsync(bool pdf)
    {
        if (!EnsureDocPermission("print", "PrintWithDesignAsync")) return;
        try
        {
            var doc = CaptureDoc();
            var (design, address) = await DocDesignRepo.ResolveForPrintAsync(doc.Kind, CurrentCompanyCode);
            if (pdf)
                InvPrn.ExportPdf(doc, CurrentCompanyDisplay, design, address);
            else
            {
                InvPrn.Print(doc, CurrentCompanyDisplay, design, address);
                if (doc.DocId > 0)
                    _txtPrintCount.Text = InvRepo.RegisterPrint(doc.DocId, doc.Kind)
                        .ToString(CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.PrintWithDesignAsync");
            DlgSvc.Error(this, ex.Message, Title);
        }
    }

    private InvDoc CaptureDoc()
    {
        // New documents show a non-consuming preview in the UI. The repository
        // allocates the actual number inside the save transaction, using the
        // document date's company sequence; existing drafts retain their number.
        // Serial field is search only: stored number comes from the
        // loaded document, never from typed search text. New documents
        // receive their allocated number inside the save transaction.
        _doc.DocNo = _doc.DocId > 0 ? _doc.DocNo : string.Empty;
        _doc.DocDate = _dtDate.SelectedDate ?? AppClock.Today;
        _doc.DueDate = _doc.Kind == InvDocKind.PurchaseInvoice ? _dtDueDate.SelectedDate?.Date : null;
        // Party code/name/id are maintained by the lookup resolution;
        // typed-but-unresolved text is captured as the name so a draft
        // never loses what the user typed.
        if (_doc.PartyId is null && !string.IsNullOrWhiteSpace(_txtParty.Text))
        {
            _doc.PartyName = _txtParty.Text.Trim();
            if (string.IsNullOrWhiteSpace(_doc.PartyCode))
                _doc.PartyCode = _txtParty.Text.Trim();
        }
        // Transfer and stock entry/exit carry no currency choice:
        // they use the company currency. Opening inventory exposes
        // currency and exchange rate explicitly, like a commercial
        // document. Commercial documents: explicit field wins,
        // blank means company currency, missing company currency
        // fails closed.
        _doc.CurrencyCode = IsServiceDoc
            ? CoCcy.Require()
            : CoCcy.OrCompany(_txtCurrency.Text);
        // Equivalence snapshot: the field value wins; an empty or
        // invalid entry falls back to the master rate for the date.
        var equivalence = ParseDec(_txtEquivalence.Text, 0m);
        _doc.ExchangeRate = equivalence > 0m
            ? equivalence
            : CardStore.ResolveEquivalence(_doc.CurrencyCode, _doc.DocDate) ?? _doc.ExchangeRate;
        var taxEnabled = TaxSvc.IsEnabled && _taxCodes.Count > 0;
        if (!taxEnabled)
        {
            _doc.TaxCode = string.Empty;
            _doc.DefaultTaxRate = 0m;
        }
        _doc.Notes = IsOpening ? string.Empty : _txtNotes.Text;
        // G4: Valid Till is captured only for quotations (the only kind
        // that shows the field); clearing the picker clears the date.
        if (_doc.Kind == InvDocKind.Quotation)
            _doc.ValidTill = _dtValidTill.SelectedDate;
        // W5: export fields are captured only for sales invoices (the
        // only kind that shows the section).
        if (_doc.Kind == InvDocKind.SalesInvoice)
        {
            _doc.IsExport = _chkExport.IsChecked == true;
            _doc.Incoterm = _txtIncoterm.Text.Trim();
            _doc.PortOfLoading = _txtPortLoading.Text.Trim();
            _doc.PortOfDischarge = _txtPortDischarge.Text.Trim();
            _doc.CountryOfOrigin = _txtCountryOrigin.Text.Trim();
            _doc.CustomsRef = _txtCustomsRef.Text.Trim();
            _doc.VesselFlight = _txtVesselFlight.Text.Trim();
            _doc.GrossWeight = ParseWeight(_txtGrossWeight.Text);
            _doc.NetWeight = ParseWeight(_txtNetWeight.Text);
        }
        _doc.ReceiptNo = IsOpening ? string.Empty : _txtReceiptNo.Text.Trim();
        if (_doc.Kind == InvDocKind.SalesReturn)
        {
            var returnReason = (_cmbReturnReason.SelectedItem as ComboBoxItem)?.Tag?.ToString();
            if (string.IsNullOrWhiteSpace(returnReason))
                throw new InvalidOperationException(Tf("Invoice.ReturnReasonRequired", "Select a return reason."));
            _doc.ReturnReasonCode = returnReason;
        }
        if (_doc.Kind == InvDocKind.PurchaseReturn)
            _doc.SupplierCreditNoteRef = _txtSupplierCreditNoteRef.Text.Trim();
        _doc.Reference = IsOpening ? string.Empty : _txtReference.Text.Trim();
        _doc.BranchName = IsOpening ? string.Empty : _txtBranch.Text.Trim();
        _doc.InsuranceAmount = IsCalmDoc ? 0m : ParseDec(_txtInsurance.Text, 0);
        _doc.SalesRepName = IsOpening ? string.Empty : _txtSalesRep.Text.Trim();
        _doc.WarehouseName = string.IsNullOrWhiteSpace(_txtWarehouse.Text)
            ? InvDoc.DefaultWarehouseName()
            : _txtWarehouse.Text.Trim();
        _doc.CostCenter = IsOpening ? string.Empty : _txtCostCenter.Text.Trim();
        _doc.PartyAccountName = IsOpening ? string.Empty : _txtPartyAccount.Text.Trim();
        _doc.GoodsAccountName = IsOpening
            ? _txtGoodsAccount.Text.Trim()
            : string.IsNullOrWhiteSpace(_txtGoodsAccount.Text)
                ? InvDoc.DefaultGoodsAccountName(_doc.Kind)
                : _txtGoodsAccount.Text.Trim();
        _doc.LinesDiscountAmount = IsCalmDoc ? 0m : ParseDec(_txtLinesDiscount.Text, 0);
        _doc.LinesExtraAmount = IsCalmDoc ? 0m : ParseDec(_txtLinesExtra.Text, 0);
        _doc.PaidAmount = IsCalmDoc ? 0m : ParseDec(_txtPaid.Text, 0);
        if (IsCalmDoc)
        {
            // No party and no tax on a warehouse transfer or on
            // opening inventory (and no amounts at all on a
            // transfer), whatever an older draft may carry.
            _doc.PartyId = null;
            _doc.PartyCode = string.Empty;
            _doc.PartyName = string.Empty;
            _doc.TaxCode = string.Empty;
            _doc.DefaultTaxRate = 0m;
            _doc.PaymentAllocations.Clear();
        }
        // Blank schedule rows (the trailing next-line row) never persist.
        _doc.Lines = _lines.Where(l => !IsEmptyInvoiceLine(l)).Select(l =>
            {
                var line = l.ToLine();
                if (IsServiceDoc)
                {
                    line.UnitPrice = 0m;
                    line.DiscountPct = 0m;
                    line.TaxCode = string.Empty;
                    line.TaxRate = 0m;
                }
                if (IsOpening)
                {
                    // Opening prices are the entered cost; no
                    // discount or tax rides on them.
                    line.DiscountPct = 0m;
                    line.TaxCode = string.Empty;
                    line.TaxRate = 0m;
                }
                if (!taxEnabled)
                {
                    line.TaxCode = string.Empty;
                    line.TaxRate = 0m;
                }
                return line;
            })
            .Where(l => !string.IsNullOrWhiteSpace(l.Description) || l.Qty != 0)
            .ToList();
        // Resolve typed codes/names to ids so stock posting and reloads work:
        // lines used to persist as free text with ItemId/WarehouseId null.
        // The visible code/name is the source of truth; a previously loaded id
        // is only the fallback when the text no longer resolves.
        _doc.WarehouseId = (int?)CardStore.ResolveWarehouseId(_doc.WarehouseName);
        // Step 9: a transfer's destination resolves the same way and
        // persists with the document (migration 064); clearing the
        // field clears the destination instead of keeping a stale id.
        if (_doc.Kind == InvDocKind.StockTransfer)
        {
            _doc.TargetWarehouseName = _txtTargetWarehouse.Text.Trim();
            _doc.TargetWarehouseId = string.IsNullOrWhiteSpace(_doc.TargetWarehouseName)
                ? null
                : (int?)CardStore.ResolveWarehouseId(_doc.TargetWarehouseName);
        }
        foreach (var line in _doc.Lines)
        {
            // A typed code/name that no longer resolves clears the id:
            // keeping the previous id would post stock against a
            // item/warehouse the user no longer sees.
            line.ItemId = string.IsNullOrWhiteSpace(line.ItemCode)
                ? line.ItemId
                : CardStore.ResolveItem(line.ItemCode)?.Id;
            line.WarehouseId = string.IsNullOrWhiteSpace(line.WarehouseName)
                ? _doc.WarehouseId
                : (int?)CardStore.ResolveWarehouseId(line.WarehouseName);
        }
        _doc.RenumberLines();
        return _doc;
    }

    private void ApplyDoc(InvDoc doc)
    {
        LoadedDocumentId = doc.DocId;
        _doc.DocId = doc.DocId;
        _doc.Kind = doc.Kind;
        _doc.TargetWarehouseId = doc.TargetWarehouseId;
        _doc.TargetWarehouseName = doc.TargetWarehouseName;
        _doc.DocNo = doc.DocNo;
        _doc.DocDate = doc.DocDate;
        _doc.DueDate = doc.DueDate;
        _doc.PartyId = doc.PartyId;
        _doc.PartyCode = doc.PartyCode;
        _doc.PartyName = doc.PartyName;
        _doc.WarehouseId = doc.WarehouseId;
        _doc.WarehouseName = string.IsNullOrWhiteSpace(doc.WarehouseName)
            ? InvDoc.DefaultWarehouseName()
            : doc.WarehouseName;
        _doc.CurrencyCode = doc.CurrencyCode;
        _doc.ExchangeRate = doc.ExchangeRate;
        _doc.DefaultTaxRate = doc.DefaultTaxRate;
        _doc.TaxCode = doc.TaxCode ?? string.Empty;
        _doc.TaxProgramCode = string.IsNullOrWhiteSpace(doc.TaxProgramCode)
            ? TaxSvc.GetDefaultProgramCode()
            : doc.TaxProgramCode;
        _cmbTaxSystem.SelectedValue = _doc.TaxProgramCode;
        _doc.Notes = doc.Notes;
        _doc.Status = doc.Status;
        _doc.PaymentMethod = doc.PaymentMethod;
        _doc.ReceiptNo = doc.ReceiptNo;
        _doc.Reference = doc.Reference;
        _doc.BranchName = doc.BranchName;
        _doc.SalesRepName = doc.SalesRepName;
        _doc.CostCenter = doc.CostCenter;
        _doc.PartyAccountName = doc.PartyAccountName;
        if (_doc.PaymentMethod == InvPaymentMethod.Credit)
            _doc.PartyAccountName = _doc.PartyId is > 0
                ? ResolvePartyAccountDisplay(_doc.PartyCode)
                : string.Empty;
        else if (_doc.PaymentMethod == InvPaymentMethod.Cash
            && (string.IsNullOrWhiteSpace(_doc.PartyAccountName)
                || string.Equals(_doc.PartyAccountName, "Cash Account", StringComparison.OrdinalIgnoreCase)))
            _doc.PartyAccountName = InvDoc.DefaultCashAccountName();
        else if ((_doc.PaymentMethod is InvPaymentMethod.Bank or InvPaymentMethod.Checks)
            && (string.IsNullOrWhiteSpace(_doc.PartyAccountName)
                || string.Equals(_doc.PartyAccountName, "Bank Account", StringComparison.OrdinalIgnoreCase)))
            _doc.PartyAccountName = InvDoc.DefaultBankAccountName();
        _doc.GoodsAccountName = IsOpening
            ? string.Equals(doc.GoodsAccountName?.Trim(), "Opening Inventory Account",
                StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : doc.GoodsAccountName ?? string.Empty
            : string.IsNullOrWhiteSpace(doc.GoodsAccountName)
                ? InvDoc.DefaultGoodsAccountName(doc.Kind)
                : doc.GoodsAccountName;
        _doc.LinesDiscountAmount = doc.LinesDiscountAmount;
        _doc.LinesExtraAmount = doc.LinesExtraAmount;
        _doc.PaidAmount = doc.PaidAmount;
        _doc.PaymentAllocations = doc.PaymentAllocations.Select(a => a.Clone()).ToList();
        _doc.ValidTill = doc.ValidTill;
        _dtValidTill.SelectedDate = doc.ValidTill;
        // W5: export header round-trip (sales invoices).
        _doc.IsExport = doc.IsExport;
        _doc.Incoterm = doc.Incoterm;
        _doc.PortOfLoading = doc.PortOfLoading;
        _doc.PortOfDischarge = doc.PortOfDischarge;
        _doc.CountryOfOrigin = doc.CountryOfOrigin;
        _doc.CustomsRef = doc.CustomsRef;
        _doc.VesselFlight = doc.VesselFlight;
        _doc.GrossWeight = doc.GrossWeight;
        _doc.NetWeight = doc.NetWeight;
        _chkExport.IsChecked = doc.IsExport;
        _txtIncoterm.Text = doc.Incoterm;
        _txtPortLoading.Text = doc.PortOfLoading;
        _txtPortDischarge.Text = doc.PortOfDischarge;
        _txtCountryOrigin.Text = doc.CountryOfOrigin;
        _txtCustomsRef.Text = doc.CustomsRef;
        _txtVesselFlight.Text = doc.VesselFlight;
        _txtGrossWeight.Text = doc.GrossWeight?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
        _txtNetWeight.Text = doc.NetWeight?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
        UpdateExportVisibility();
        _doc.ReturnReasonCode = doc.ReturnReasonCode;
        _doc.ReturnSourceKind = doc.ReturnSourceKind;
        _doc.NoInvoice = doc.NoInvoice;
        _doc.InspectionStatus = doc.InspectionStatus;
        _doc.ApprovalStatus = doc.ApprovalStatus;
        _doc.SupplierCreditNoteRef = doc.SupplierCreditNoteRef;
        SelectReturnReason(doc.ReturnReasonCode);
        _doc.OriginalDocId = doc.OriginalDocId;
        _doc.OriginalDocKind = doc.OriginalDocKind;
        _doc.OriginalDocNo = doc.OriginalDocNo;
        _doc.JournalDocNo = doc.JournalDocNo;

        _txtDocNo.Text = doc.DocNo;
        _syncingDocumentDate = true;
        try { _dtDate.SelectedDate = doc.DocDate; }
        finally { _syncingDocumentDate = false; }
        try { _dtDueDate.SelectedDate = doc.DueDate; }
        catch (ArgumentOutOfRangeException ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.LoadDocument.DueDate");
            _dtDueDate.SelectedDate = null;
        }
        _txtParty.Text = doc.PartyName;
        _txtCurrency.Text = doc.CurrencyCode;
        _txtEquivalence.Text = doc.ExchangeRate.ToString("0.########", CultureInfo.InvariantCulture);
        _txtNotes.Text = doc.Notes ?? string.Empty;
        _txtReceiptNo.Text = doc.ReceiptNo;
        _txtReference.Text = doc.Reference;
        _txtBranch.Text = doc.BranchName;
        _txtSupplierCreditNoteRef.Text = doc.SupplierCreditNoteRef;
        _txtInsurance.Text = doc.InsuranceAmount.ToString("0.##", CultureInfo.InvariantCulture);
        _txtPrintCount.Text = doc.PrintCount.ToString(CultureInfo.InvariantCulture);
        _txtSalesRep.Text = doc.SalesRepName;
        _txtWarehouse.Text = _doc.WarehouseName;
        _txtTargetWarehouse.Text = doc.TargetWarehouseName;
        _txtCostCenter.Text = doc.CostCenter;
        _txtPartyAccount.Text = doc.PartyAccountName;
        _txtGoodsAccount.Text = _doc.GoodsAccountName;
        ApplyAccountGate();
        // The eight-field header folds the rest; a document that
        // carries any folded field opens the section so nothing
        // it holds is silently hidden (Man 2026-12-26).
        if (_extraFields is not null)
        {
            var hasAdditionalData =
                doc.IsExport
                || (doc.Kind == InvDocKind.PurchaseInvoice && doc.DueDate is not null)
                || (doc.Kind != InvDocKind.Quotation && doc.ValidTill is not null)
                || !string.IsNullOrWhiteSpace(doc.SalesRepName)
                || !string.IsNullOrWhiteSpace(doc.CostCenter)
                || (doc.Kind != InvDocKind.Quotation
                    && (!string.IsNullOrWhiteSpace(doc.Reference)
                        || !string.IsNullOrWhiteSpace(doc.BranchName)))
                || !string.IsNullOrWhiteSpace(doc.ReceiptNo)
                || !string.IsNullOrWhiteSpace(doc.ReturnReasonCode)
                || !string.IsNullOrWhiteSpace(doc.SupplierCreditNoteRef)
                || !string.Equals(_doc.GoodsAccountName,
                    InvDoc.DefaultGoodsAccountName(doc.Kind),
                    StringComparison.OrdinalIgnoreCase);
            _extraFields.Visibility = hasAdditionalData
                ? Visibility.Visible
                : Visibility.Collapsed;
            _extraFields.IsExpanded = hasAdditionalData;
        }
        _txtLinesDiscount.Text = FormatAmt(doc.LinesDiscountAmount);
        _txtLinesExtra.Text = FormatAmt(doc.LinesExtraAmount);
        _txtPaid.Text = FormatAmt(doc.PaidAmount);

        _syncingPayment = true;
        try
        {
            var tag = doc.PaymentMethod switch
            {
                InvPaymentMethod.Credit => "Credit",
                InvPaymentMethod.Bank or InvPaymentMethod.Checks => "Bank",
                _ => "Cash"
            };
            var idx = _cmbPayment.Items.Cast<ComboBoxItem>()
                .ToList().FindIndex(x => string.Equals(x.Tag?.ToString(), tag, StringComparison.Ordinal));
            _cmbPayment.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally
        {
            _syncingPayment = false;
        }

        _lines.Clear();
        foreach (var line in doc.Lines)
            _lines.Add(LineVm.FromLine(line));
        foreach (var line in _lines.Where(item => item.ItemId is > 0))
            LoadLineUnitOptions(line);
        if (_lines.Count == 0)
            _lines.Add(new LineVm
            {
                TaxCode = doc.TaxCode ?? string.Empty,
                TaxRate = doc.DefaultTaxRate,
                TaxCalculationMode = _taxCodes.FirstOrDefault(x =>
                    string.Equals(x.Code, doc.TaxCode, StringComparison.OrdinalIgnoreCase))?.CalculationMode ?? "Exclusive",
                WarehouseName = _doc.WarehouseName
            });

        RefreshTaxCodes(doc.DocDate, preserveUnknown: doc.Status != InvDocStatus.Draft);

        var locked = doc.Status is InvDocStatus.Posted or InvDocStatus.Posting or InvDocStatus.Cancelled;
        // Existing POS draft: manager-only edit (service enforces too).
        var posEditLocked = doc.Kind == InvDocKind.PosSale && doc.DocId > 0
            && !AppHost.Permissions.Has(PermCat.Pos.InvoiceCorrect);
        _btnSave.IsEnabled = !locked && !posEditLocked;
        _btnReverse.IsEnabled = doc.Status == InvDocStatus.Posted && doc.Kind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn or InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn or InvDocKind.PosSale or InvDocKind.StockIn or InvDocKind.StockOut or InvDocKind.OpeningStock or InvDocKind.StockTransfer or InvDocKind.InventoryCount;
        if (_btnReverse.IsEnabled && doc.Kind == InvDocKind.PosSale)
            _btnReverse.IsEnabled = AppHost.Permissions.Has(PermCat.Pos.InvoiceCorrect);
        if (_btnReverse.IsEnabled && doc.Kind != InvDocKind.PosSale)
        {
            try { _btnReverse.IsEnabled = !InvRepo.HasCompletedReversal(doc.DocId, doc.Kind); }
            catch (Exception exL743) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL743, "InvoiceWin.ApplyDoc"); _btnReverse.IsEnabled = false; }
        }
        // POS bills never go to the recycle bin (DocBinSvc refuses);
        // correction is the manager POS return/exchange flow.
        _btnDelete.IsEnabled = doc.DocId > 0 && doc.Kind != InvDocKind.PosSale;
        _btnPost.IsEnabled = !locked && !posEditLocked;
        // Collect (Phenix reference): receipt allocation against a
        // POSTED sales invoice, through the existing PayRecWin path.
        _btnCollect.Visibility = doc.Kind == InvDocKind.SalesInvoice ? Visibility.Visible : Visibility.Collapsed;
        _btnCollect.IsEnabled = doc.Kind == InvDocKind.SalesInvoice && doc.Status == InvDocStatus.Posted;
        _lblAudit.Text = doc.Status == InvDocStatus.Posted && !string.IsNullOrWhiteSpace(doc.PostedBy)
            ? Tf("Invoice.PostedByLine", "Posted by {0} at {1}", doc.PostedBy, doc.PostedAt ?? string.Empty)
            : string.Empty;
        _grid.IsReadOnly = locked;
        UpdateVoucherOriginalButtons();
        RefreshApprovalButtons(doc);
        WarnDirty = false;
        _editSnapshot = CaptureEditState();
        RefreshNavButtons();
        RefreshTotals();
    }

    /// <summary>
    /// W23: approval buttons exist only for native sales invoices and
    /// quotations; their enablement mirrors the stored approval_state and
    /// the kind's APPROVE permission. The repository re-validates every
    /// transition, so a stale enablement can never approve by itself.
    /// </summary>
    private void RefreshApprovalButtons(InvDoc doc)
    {
        var applies = doc.Kind is InvDocKind.SalesInvoice or InvDocKind.Quotation;
        var visibility = applies ? Visibility.Visible : Visibility.Collapsed;
        _btnSubmitApproval.Visibility = visibility;
        _btnApproveDoc.Visibility = visibility;
        _btnRejectDoc.Visibility = visibility;
        if (!applies) return;
        try
        {
            _approvalState = doc.DocId > 0
                ? InvRepo.GetSalesApprovalState(doc.DocId)
                : ShouTech.Domain.Entities.SalesApprovalState.NotRequired;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.RefreshApprovalButtons");
            _approvalState = ShouTech.Domain.Entities.SalesApprovalState.NotRequired;
        }
        var draft = doc.Status == InvDocStatus.Draft;
        _btnSubmitApproval.IsEnabled = draft
            && _approvalState is ShouTech.Domain.Entities.SalesApprovalState.NotRequired or ShouTech.Domain.Entities.SalesApprovalState.Rejected;
        var canApprove = AppHost.Permissions.Has(doc.Kind == InvDocKind.Quotation
            ? PermCat.Sales.QuotationApprove
            : PermCat.Sales.InvoiceApprove);
        _btnApproveDoc.IsEnabled = draft
            && _approvalState == ShouTech.Domain.Entities.SalesApprovalState.Pending && canApprove;
        _btnRejectDoc.IsEnabled = _btnApproveDoc.IsEnabled;
    }

    private void SubmitApproval()
    {
        if (_doc.DocId <= 0) { ShowWarn("OrderDoc.SaveFirst"); return; }
        try
        {
            InvRepo.SubmitSalesForApproval(_doc.DocId, CurrentUserId);
            RefreshApprovalButtons(_doc);
            ShowInfo("SalesDoc.Submitted");
        }
        catch (AppError ex) { ShowCodedError(ex, "InvoiceWin.SubmitApproval"); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.SubmitApproval");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
        }
    }

    private void ApproveDocument()
    {
        if (_doc.DocId <= 0) { ShowWarn("OrderDoc.SaveFirst"); return; }
        try
        {
            InvRepo.ApproveSalesDocument(_doc.DocId, CurrentUserId);
            RefreshApprovalButtons(_doc);
            ShowInfo("SalesDoc.Approved");
        }
        catch (AppError ex) { ShowCodedError(ex, "InvoiceWin.ApproveDocument"); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.ApproveDocument");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
        }
    }

    private void RejectDocument()
    {
        if (_doc.DocId <= 0) { ShowWarn("OrderDoc.SaveFirst"); return; }
        var input = PromptDialog.Show(this, T("SalesDoc.RejectReason"), (T("SalesDoc.RejectReason"), string.Empty));
        var reason = input is { Length: > 0 } ? input[0] : null;
        if (string.IsNullOrWhiteSpace(reason)) { ShowWarn("SalesDoc.RejectReasonRequired"); return; }
        try
        {
            InvRepo.RejectSalesDocument(_doc.DocId, CurrentUserId, reason);
            RefreshApprovalButtons(_doc);
            ShowInfo("SalesDoc.Rejected");
        }
        catch (AppError ex) { ShowCodedError(ex, "InvoiceWin.RejectDocument"); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.RejectDocument");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
        }
    }

    /// <summary>Coded business blocks get the localized catalog message
    /// with its code (the PostDoc pattern).</summary>
    private void ShowCodedError(AppError ex, string context)
    {
        AppHost.Errors.Report(ex.Code, ex, context);
        var info = AppHost.Errors.Resolve(ex.Code, ex.Args.ToArray());
        var body = info.Message;
        if (!string.IsNullOrWhiteSpace(info.Hint))
            body += $"{Environment.NewLine}{Environment.NewLine}{info.Hint}";
        body += $"{Environment.NewLine}{Environment.NewLine}(Error {info.Code})";
        DlgSvc.Error(this, body, T("Common.Error"));
    }

    /// <summary>
    /// Voucher: enabled only after the invoice is posted (journal voucher exists).
    /// Original: enabled only when this window was opened from a linked document
    /// (return / drill-down) that points to an original invoice; disabled for a primary open.
    /// </summary>
    private void UpdateVoucherOriginalButtons()
    {
        var posted = _doc.Status == InvDocStatus.Posted;
        _btnVoucher.IsEnabled = posted && _doc.DocId > 0;
        _btnOriginal.IsEnabled = _doc.OriginalDocId is > 0;
        _btnInstallments.Visibility = _doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PurchaseInvoice or InvDocKind.PosSale
            ? Visibility.Visible : Visibility.Collapsed;
        _btnInstallments.IsEnabled = _doc.DocId > 0;
    }

    private async Task OpenPurchaseAttachmentsAsync()
    {
        if (_doc.Kind is not (InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn or InvDocKind.SalesInvoice) || LoadedDocumentId is not long documentId)
        {
            DlgSvc.Warning(this, T("OrderDoc.SaveFirst"), Title);
            return;
        }
        if (AppHost.PurchaseAttachments is null || AppHost.JournalStore is null)
        {
            DlgSvc.Warning(this, T("PurchaseAttachments.MissingService"), Title);
            return;
        }
        try
        {
            var companyId = await AppHost.JournalStore.ResolveCompanyIdAsync(CurrentCompanyCode);
            // W23: sales invoices use the generalized SALDOC owner on the
            // same attachment store/window (migration 098); purchase kinds
            // keep the legacy purchase-document path.
            if (_doc.Kind == InvDocKind.SalesInvoice)
                ShouTech.App.Services.WindowActivator.ShowModeless(new PurchaseAttachmentsWin(companyId, ShouTech.Domain.Entities.AttachmentOwnerKind.SalesDocument,
                    documentId.ToString(CultureInfo.InvariantCulture), CurrentUserId), this);
            else
                ShouTech.App.Services.WindowActivator.ShowModeless(new PurchaseAttachmentsWin(companyId, documentId, CurrentUserId), this);
        }
        catch (Exception ex)
        {
            DlgSvc.Warning(this, ex.Message, Title);
        }
    }

    private void OpenVoucher()
    {
        if (_doc.Status != InvDocStatus.Posted)
        {
            ShowWarn("Invoice.VoucherRequiresPost");
            return;
        }

        try
        {
            // Prefer stored journal number; fall back to invoice doc no as reference.
            var journalNo = string.IsNullOrWhiteSpace(_doc.JournalDocNo)
                ? _doc.DocNo
                : _doc.JournalDocNo;

            var win = AppHost.ResolveCompanyService<JrnWin>();
            win.Owner = this;
            // Best-effort: set document number field if the public surface allows it.
            try
            {
                var field = win.GetType().GetField("_txtDocNo",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (field?.GetValue(win) is TextBox txt)
                    txt.Text = journalNo;
            }
            catch (Exception exL788)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL788, "InvoiceWin.OpenVoucher");
                // JrnWin may load interactively if reflection surface changes.
            }

            win.Show();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.OpenVoucher");
            DlgSvc.Warning(this, Tf("Invoice.VoucherOpenFailed", "Could not open the journal voucher.") + " " + ex.Message, Tf("Common.Error", "Error"));
        }
    }

    /// <summary>Installments button (Man 2026-12-30): activation is
    /// the user's press — a credit invoice never gets a plan
    /// automatically, and paying it in one receipt without pressing
    /// this stays a plain one-shot settlement. Unsaved documents
    /// have no stable identity to query, so they are refused with a
    /// clear message instead of creating an orphan plan; draft /
    /// cancelled / fully paid invoices open the window, which shows
    /// the queried state and creates nothing.</summary>
    private void OpenInstallments()
    {
        if (_doc.DocId <= 0)
        {
            ShowWarn("Installments.SaveFirst");
            return;
        }
        var table = _doc.Kind == InvDocKind.PurchaseInvoice ? "PURCHASE" : "SALES";
        var win = new InstallmentsWin(table, _doc.DocId) { Owner = this };
        win.Show();
    }

    private void OpenOriginal()
    {
        if (_doc.OriginalDocId is not long originalId || originalId <= 0)
        {
            ShowWarn("Invoice.NoOriginal");
            return;
        }

        try
        {
            var kind = _doc.OriginalDocKind ?? (_doc.IsSalesSide ? InvDocKind.SalesInvoice : InvDocKind.PurchaseInvoice);
            var win = new InvoiceWin(originalId, kind)
            {
                Owner = this
            };
            win.Show();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.OpenOriginal");
            DlgSvc.Warning(this, Tf("Invoice.OriginalOpenFailed", "Could not open the original invoice.") + " " + ex.Message, Tf("Common.Error", "Error"));
        }
    }

    /// <summary>Basic bottom-bar New (owner rule 2026-12-16):
    /// a fresh document of the same kind replaces this window,
    /// after the same discard-edits confirmation navigation uses.</summary>
    private void OpenNewDocument()
        => OpenNewDocument(PreservedDocumentDate(_dtDate), confirmDiscard: true);

    private void OpenNewDocument(DateTime workingDate, bool confirmDiscard)
    {
        if (confirmDiscard && !ConfirmDiscardEdits())
            return;
        var win = new InvoiceWin(_doc.Kind, workingDate) { Owner = Owner };
        win.Show();
        Close();
    }

    private void NavigateDocuments(int offset)
    {
        try
        {
            var targetId = InvRepo.FindAdjacentDocumentId(_doc.DocId, _doc.Kind, offset);
            if (targetId is not long id || id == _doc.DocId)
            {
                _txtDocNo.Text = CurrentSerialNumber();
                RefreshNavButtons();
                return;
            }
            if (!ConfirmDiscardEdits())
            {
                _txtDocNo.Text = CurrentSerialNumber();
                return;
            }
            var target = InvRepo.Load(id, _doc.Kind);
            if (target is not null) ApplyDoc(target);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.NavigateDocuments");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
        }
    }

    /// <summary>
    /// G20: sales-document RBAC, following the CshWin/PayRecWin pattern
    /// (deny + report, never silent). Sales-side kinds check the
    /// SALES.INVOICE.* keys (quotations their SALES.QUOTATION.* create /
    /// update keys); other kinds keep their existing behaviour.
    /// Returns false when the action must not proceed.
    /// </summary>
    /// <summary>The DOC kind code of this window's document type
    /// (migration 125 family), or null for a kind outside the matrix.</summary>
    private static string? DocKindCodeOf(InvDocKind kind) => kind switch
    {
        InvDocKind.SalesInvoice => "SAL",
        InvDocKind.SalesReturn => "SRT",
        InvDocKind.PosSale => "POS",
        InvDocKind.PurchaseInvoice => "PUR",
        InvDocKind.PurchaseReturn => "PRT",
        InvDocKind.StockIn => "ENT",
        InvDocKind.StockOut => "EXT",
        InvDocKind.StockTransfer => "TRN",
        InvDocKind.OpeningStock => "OPN",
        InvDocKind.InventoryCount => "CNT",
        InvDocKind.Quotation => "QUO",
        _ => null
    };

    /// <summary>The pre-existing generic family key for an action on
    /// this window's document kind — the DOC matrix's fallback. The
    /// sales-side mappings are exactly the ones this window always
    /// enforced; purchase and stock kinds (previously ungated here)
    /// fall back to their family keys.</summary>
    private string GenericPermissionFor(string action) => _doc.Kind switch
    {
        InvDocKind.SalesInvoice => action switch
        {
            "create" => PermCat.Sales.InvoiceCreate,
            "update" => PermCat.Sales.InvoiceUpdate,
            "post" => PermCat.Sales.InvoicePost,
            "delete" => PermCat.Sales.InvoiceDelete,
            "reverse" => PermCat.Sales.InvoiceReverse,
            _ => PermCat.Sales.InvoiceView
        },
        InvDocKind.SalesReturn => action switch
        {
            "create" => PermCat.Sales.ReturnCreate,
            "update" => PermCat.Sales.ReturnCreate,
            "post" => PermCat.Sales.ReturnPost,
            "delete" => PermCat.Sales.ReturnCreate,
            "reverse" => PermCat.Sales.InvoiceReverse,
            _ => PermCat.Sales.ReturnView
        },
        // POS invoice search/edit: creating/posting a sale is the
        // cashier's work, but editing, deleting or correcting a
        // searched POS invoice is manager-only (POS.INVOICE.CORRECT,
        // enforced again in InvRepo/PosPosting). It must not fall
        // back to InvoiceCreate/ReportsView, which every cashier holds.
        InvDocKind.PosSale => action switch
        {
            "create" => PermCat.Pos.InvoiceCreate,
            "update" => PermCat.Pos.InvoiceCorrect,
            "post" => PermCat.Pos.InvoiceCreate,
            "delete" => PermCat.Pos.InvoiceCorrect,
            "reverse" => PermCat.Pos.InvoiceCorrect,
            _ => PermCat.Pos.ReportsView
        },
        InvDocKind.PurchaseInvoice => action switch
        {
            "create" => PermCat.Purchasing.InvoiceCreate,
            "update" => PermCat.Purchasing.InvoiceUpdate,
            "post" => PermCat.Purchasing.InvoicePost,
            "delete" => PermCat.Purchasing.InvoiceDelete,
            _ => PermCat.Purchasing.InvoiceView
        },
        InvDocKind.PurchaseReturn => action switch
        {
            "create" => PermCat.Purchasing.ReturnCreate,
            "update" => PermCat.Purchasing.ReturnCreate,
            "post" => PermCat.Purchasing.ReturnPost,
            "delete" => PermCat.Purchasing.ReturnCreate,
            _ => PermCat.Purchasing.ReturnView
        },
        InvDocKind.StockTransfer => action switch
        {
            "create" => PermCat.Inventory.StockTransfer,
            "update" => PermCat.Inventory.StockTransfer,
            "post" => PermCat.Inventory.StockTransfer,
            "reverse" => PermCat.Inventory.StockTransfer,
            "delete" => PermCat.Inventory.StockAdjust,
            _ => PermCat.Inventory.StockView
        },
        InvDocKind.InventoryCount => action switch
        {
            "create" => PermCat.Inventory.StockCount,
            "update" => PermCat.Inventory.StockCount,
            "post" => PermCat.Inventory.StockAdjust,
            "reverse" => PermCat.Inventory.StockAdjust,
            "delete" => PermCat.Inventory.StockAdjust,
            _ => PermCat.Inventory.StockView
        },
        InvDocKind.Quotation => action switch
        {
            "create" => PermCat.Sales.QuotationCreate,
            "update" => PermCat.Sales.QuotationUpdate,
            "post" => PermCat.Sales.InvoicePost,
            "delete" => PermCat.Sales.QuotationDelete,
            "reverse" => PermCat.Sales.InvoiceReverse,
            _ => PermCat.Sales.QuotationView
        },
        _ => action switch
        {
            // Stock entry / exit / opening: the INV.STOCK family.
            "create" => PermCat.Inventory.StockAdjust,
            "update" => PermCat.Inventory.StockAdjust,
            "post" => PermCat.Inventory.StockAdjust,
            "delete" => PermCat.Inventory.StockAdjust,
            _ => PermCat.Inventory.StockView
        }
    };

    /// <summary>
    /// Per-document-type action gate (PERM L5, study section 2.3):
    /// allowed iff the DOC key for this window's kind is NOT
    /// explicitly denied AND the user holds the DOC key OR the
    /// generic family key. Denials are audited through RequireDoc's
    /// AccessDenied event. "reverse" has no DOC operation — it keeps
    /// the generic-only path (and, off the sales side, the historical
    /// no-gate behavior).
    /// </summary>
    private bool EnsureDocPermission(string action, string operation)
    {
        var generic = GenericPermissionFor(action);
        var docCode = DocKindCodeOf(_doc.Kind);
        bool allowed;
        if (_doc.Kind == InvDocKind.PosSale && action is "update" or "delete" or "reverse")
        {
            // Manager-only, generic key alone: a DOC.POS.UPDATE grant
            // (e.g. from an old cashier template) must not widen into
            // editing a searched POS invoice.
            allowed = AppHost.Permissions.Require(generic, "SALES", _doc.KindCode, _doc.DocId, CurrentSerialNumber());
        }
        else if (action == "reverse")
        {
            allowed = !_doc.IsSalesSide || AppHost.Permissions.Has(generic);
        }
        else if (docCode is not null)
        {
            var docKey = PermCat.Documents.Key(docCode, action.ToUpperInvariant());
            allowed = AppHost.Permissions.RequireDoc(docKey, generic,
                _doc.IsSalesSide ? "SALES" : "PURCHASE", _doc.Kind.ToString(), _doc.DocId, CurrentSerialNumber());
        }
        else
        {
            allowed = AppHost.Permissions.Has(generic);
        }
        if (allowed) return true;
        var denied = new UnauthorizedAccessException($"Permission {generic} is required for {operation}.");
        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, denied, $"InvoiceWin.{operation}");
        DlgSvc.Warning(this, T("Invoice.PermissionDenied"), Title);
        return false;
    }

    /// <summary>View gate: opening a document requires the DOC
    /// VIEW right for its kind or the generic family view key.</summary>
    private void OnViewGateLoaded(object sender, RoutedEventArgs e)
    {
        var generic = GenericPermissionFor("view");
        var docCode = DocKindCodeOf(_doc.Kind);
        var allowed = docCode is null
            ? AppHost.Permissions.Has(generic)
            : AppHost.Permissions.HasDoc(PermCat.Documents.Key(docCode, "VIEW"), generic);
        if (allowed)
            return;
        var denied = new UnauthorizedAccessException($"Permission {generic} is required to open this document.");
        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, denied, "InvoiceWin.ViewGate");
        DlgSvc.Warning(this, T("Invoice.PermissionDenied"), Title);
        Close();
    }

    /// <summary>DOC.FIELDS probe: margin figures (the sensitive
    /// cost-derived fields) show only with the FIELDS right for this
    /// document kind or its generic family view.</summary>
    private bool HasFieldsPermission()
    {
        var docCode = DocKindCodeOf(_doc.Kind);
        if (docCode is null) return true;
        var generic = _doc.Kind == InvDocKind.Quotation ? PermCat.Sales.QuotationView : PermCat.Sales.InvoiceView;
        return AppHost.Permissions.HasDoc(PermCat.Documents.Key(docCode, "FIELDS"), generic);
    }

    /// <summary>DOC.ACCOUNT gate: the party/goods account fields are
    /// editable only with the ACCOUNT right for this document kind
    /// (generic fallback: the family update key). Reapplied wherever
    /// the fields are (re)initialized.</summary>
    private void ApplyAccountGate()
    {
        var docCode = DocKindCodeOf(_doc.Kind);
        if (docCode is null) return;
        var generic = _doc.Kind switch
        {
            InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn => PermCat.Purchasing.InvoiceUpdate,
            InvDocKind.StockIn or InvDocKind.StockOut or InvDocKind.StockTransfer
                or InvDocKind.OpeningStock or InvDocKind.InventoryCount => PermCat.Inventory.StockAdjust,
            _ => PermCat.Sales.InvoiceUpdate
        };
        var allowed = AppHost.Permissions.HasDoc(PermCat.Documents.Key(docCode, "ACCOUNT"), generic);
        _txtPartyAccount.IsEnabled = allowed;
        // Credit is bound to the party's configured receivable/payable
        // ledger; Cash and Bank remain editable settlement-account choices.
        _txtPartyAccount.IsReadOnly = _doc.PaymentMethod == InvPaymentMethod.Credit;
        _txtGoodsAccount.IsEnabled = allowed;
    }

    /// <summary>Opens the payment-methods split window beside the
    /// payment amount field (migration 189). Drafts allocate;
    /// posted/cancelled documents view their stored split read-only
    /// (manager/posted rules preserved — no silent edit of a posted
    /// settlement). Confirming sets the split and derives the paid
    /// amount + legacy payment situation from it; an empty confirmed
    /// set clears the split. Persistence and exact-total validation
    /// run again in InvRepo.SaveDraft/Post.</summary>
    private void OpenPaymentMethods()
    {
        if (!InvPayAllocMath.AppliesTo(_doc.Kind)) return;
        RefreshTotals();
        var readOnly = _doc.Status != InvDocStatus.Draft;
        var win = new InvPayWin(_doc.InvoiceValue, _doc.CurrencyCode,
            _doc.PaymentAllocations, readOnly) { Owner = this };
        if (win.ShowDialog() != true || readOnly) return;
        _doc.PaymentAllocations = win.Allocations;
        if (_doc.PaymentAllocations.Count > 0)
        {
            _doc.PaidAmount = InvPayAllocMath.Collected(_doc.PaymentAllocations);
            _txtPaid.Text = FormatAmt(_doc.PaidAmount);
            _txtPaymentValue.Text = FormatAmt(_doc.PaidAmount);
            var tag = _doc.PaidAmount <= 0m ? "Credit"
                : _doc.PaymentAllocations.All(a => a.IsCredit ||
                      string.Equals(a.MethodKind, "Cheque", StringComparison.OrdinalIgnoreCase))
                    ? "Checks" : "Cash";
            _syncingPayment = true;
            try
            {
                var idx = _cmbPayment.Items.Cast<ComboBoxItem>().ToList()
                    .FindIndex(x => string.Equals(x.Tag?.ToString(), tag, StringComparison.Ordinal));
                if (idx >= 0) _cmbPayment.SelectedIndex = idx;
            }
            finally { _syncingPayment = false; }
            _doc.PaymentMethod = tag switch
            {
                "Credit" => InvPaymentMethod.Credit,
                "Bank" => InvPaymentMethod.Bank,
                _ => InvPaymentMethod.Cash
            };
        }
        WarnDirty = true;
        RefreshTotals();
    }

    private void SaveDraft()
    {
        if (!EnsureDocPermission(_doc.DocId > 0 ? "update" : "create", "SaveDraft")) return;
        // Options -> Warnings: confirm on save/edit.
        if (!ConfirmSaveGate(_doc.DocId > 0)) return;
        try
        {
            ResolveParty();
            if (!EnsureCreditCustomer()) return;
            var doc = CaptureDoc();
            if (doc.Lines.Count == 0) { ShowWarn("Invoice.NeedLines"); return; }
            InvRepo.SaveDraft(doc, AppHost.Permissions.Has, AppState.CurrentUser?.Username);
            LoadedDocumentId = doc.DocId;
            _txtDocNo.Text = doc.DocNo;
            RefreshNavButtons();
            // Options -> Display: clear the statement after save.
            if (UsrPref.Load().ClearStatementAfterSave)
            {
                _txtNotes.Clear();
                _doc.Notes = string.Empty;
            }
            WarnDirty = false;
            ShowInfo("Invoice.Saved");
            // Save opens a fresh document of the same kind, exactly
            // as if New were pressed after saving, on the date the
            // user set on the saved document (Man 2026-12-26).
            OpenNewDocument(doc.DocDate, confirmDiscard: false);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.SaveDraft");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
        }
    }

    /// <summary>Minimal modal prompt (the ChqListWin/OrdWin pattern), used
    /// for the mandatory rejection reason.</summary>
    private static class PromptDialog
    {
        public static string[]? Show(Window owner, string title, params (string Label, string Value)[] fields)
        {
            var dialog = new Window
            {
                Title = title,
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Owner = owner,
                FlowDirection = owner.FlowDirection,
                ResizeMode = ResizeMode.NoResize
            };
            var panel = new StackPanel { Margin = new Thickness(12) };
            var boxes = new List<TextBox>();
            foreach (var (label, value) in fields)
            {
                panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
                var box = new TextBox { Text = value, Margin = new Thickness(0, 0, 0, 10) };
                boxes.Add(box);
                panel.Children.Add(box);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            FlowAlign.End(buttons);
            var ok = new Button { Content = T("Common.OK"), MinWidth = 84, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
            var cancel = new Button { Content = T("Common.Cancel"), MinWidth = 84, IsCancel = true };
            ok.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            return dialog.ShowDialog() == true ? boxes.Select(b => b.Text.Trim()).ToArray() : null;
        }
    }

    private void PostDoc()
    {
        if (!EnsureDocPermission("post", "PostDoc")) return;
        // Posting always persists the current edits first (below),
        // so the create/update right for that save is required as
        // well — the OrdWin save-then-post pattern.
        if (!EnsureDocPermission(_doc.DocId > 0 ? "update" : "create", "PostDoc")) return;
        if (!AskConfirm("Invoice.ConfirmPost")) return;
        TryPost(null);
    }

    private void TryPost(ShouTech.Domain.Entities.CreditOverrideContext? creditOverride)
    {
        try
        {
            ResolveParty();
            if (!EnsureCreditCustomer()) return;
            var doc = CaptureDoc();
            // Post acts on what the user sees: persist the current
            // edits first, ALWAYS — saving only a never-saved
            // document posted the stale stored draft while WarnGate
            // validated the edited one. The save also normalizes
            // the document (tax, totals, line identity), so the
            // capture/warning checks below run on exactly the
            // version InvRepo.Post will load and post. A failed
            // save aborts the post through the handlers below.
            InvRepo.SaveDraft(doc, AppHost.Permissions.Has, AppState.CurrentUser?.Username);
            LoadedDocumentId = doc.DocId;
            _txtDocNo.Text = doc.DocNo;
            // Batch/serial capture (Phase B 054): tracked lines are
            // captured in the picker before posting; cancelling the
            // picker aborts the post and keeps the draft.
            var deliveryLinked = doc.Kind == InvDocKind.SalesInvoice
                && InvRepo.IsDeliveryLinkedSalesInvoice(doc.DocId);
            // The delivery note already captured stock batches/serials and
            // issued the stock. Its invoice posts receivable, revenue and the
            // linked delivery's COGS, so do not ask for a second stock capture.
            var captures = deliveryLinked ? null : BatchSerialCaptureSvc.CaptureForPosting(doc, this);
            if (!deliveryLinked && captures is null) return;
            // Company file options: required per-line fields stop
            // posting; Options -> Warnings ask before continuing.
            var requirements = WarnGate.InvoiceRequirements(doc);
            if (requirements.Count > 0) { ShowRequirements(requirements); return; }
            if (!ConfirmWarnings(WarnGate.InvoiceWarnings(doc))) return;
            // Commissions generate inside InvRepo.Post's transaction.
            InvRepo.Post(doc.DocId, doc.Kind, AppState.CurrentUser?.Username ?? Environment.UserName, captures, creditOverride: creditOverride);
            doc.Status = InvDocStatus.Posted;
            // Reload so JournalDocNo assigned during post is visible to the voucher button.
            var reloaded = InvRepo.Load(doc.DocId, doc.Kind);
            if (reloaded is not null)
            {
                _doc.JournalDocNo = reloaded.JournalDocNo;
                _doc.Status = reloaded.Status;
            }
            WarnDirty = false;
            _btnSave.IsEnabled = false;
            _btnPost.IsEnabled = false;
            _grid.IsReadOnly = true;
            UpdateVoucherOriginalButtons();
            ShowInfo("Invoice.Posted");
            RefreshTotals();
        }
        catch (AppError ex) when (creditOverride is null
            && ex.Code == ErrorCodes.CreditLimitExceeded
            && _doc.Kind == InvDocKind.SalesInvoice
            && AppHost.Permissions.Has(PermCat.Sales.CreditOverride))
        {
            // W23 carry-over (W1 wired this in OrdWin only): the posting
            // user holds SALES.CREDIT.OVERRIDE — offer the audited override
            // instead of a dead-end ACC-5006 block. PartyCreditGuard
            // records actor + amounts in credit_overrides on the retry.
            if (!DlgSvc.ConfirmWarning(this, $"{ex.Message}\n\n{T("OrderDoc.CreditOverrideConfirm")}", Title))
                return;
            TryPost(new ShouTech.Domain.Entities.CreditOverrideContext(CurrentUserId, null, null));
        }
        catch (AppError ex)
        {
            // Coded business blocks (e.g. ACC-5006 credit limit): show the
            // localized catalog message with its numbers, not raw text.
            AppHost.Errors.Report(ex.Code, ex, "InvoiceWin.PostDoc");
            var info = AppHost.Errors.Resolve(ex.Code, ex.Args.ToArray());
            var body = info.Message;
            if (!string.IsNullOrWhiteSpace(info.Hint))
                body += $"{Environment.NewLine}{Environment.NewLine}{info.Hint}";
            body += $"{Environment.NewLine}{Environment.NewLine}(Error {info.Code})";
            DlgSvc.Error(this, body, T("Common.Error"));
        }
        catch (StkPost.StockTransferException ex)
        {
            // Step 9: transfer-engine blocks (INV-TRF-*) get the same
            // localized captions WhsWin uses for the same codes.
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.PostDoc");
            var key = ex.ErrorCode switch
            {
                "INV-TRF-004" => "Inventory.TransferInsufficientStock",
                "INV-TRF-002" => "Inventory.TransferFailed",
                _ => "Inventory.TransferInvalid"
            };
            DlgSvc.Error(this, $"{Tf(key, ex.Message)}\n[{ex.ErrorCode}]", T("Common.Error"));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.PostDoc");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
        }
    }

    private void ReverseCurrentDocument()
    {
        if (_doc.DocId <= 0) return;
        if (!EnsureDocPermission("reverse", "ReverseCurrentDocument")) return;
        if (!_doc.IsSalesSide)
        {
            // Stock documents reverse under the stock-adjustment key
            // (their posting key); purchase kinds keep theirs.
            var permission = _doc.Kind switch
            {
                InvDocKind.PurchaseReturn => PermCat.Purchasing.ReturnPost,
                InvDocKind.StockTransfer => PermCat.Inventory.StockTransfer,
                InvDocKind.StockIn or InvDocKind.StockOut or InvDocKind.OpeningStock
                    or InvDocKind.InventoryCount
                    => PermCat.Inventory.StockAdjust,
                _ => PermCat.Purchasing.InvoicePost
            };
            if (!AppHost.Permissions.Require(permission, "PURCHASE", _doc.KindCode, _doc.DocId, _doc.DocNo))
                return;
        }
        if (_doc.Kind == InvDocKind.PosSale)
        {
            // Posted POS correction keeps tenders/session settlement
            // consistent: manager return/exchange with a mandatory
            // reason, never a generic reversal or silent edit.
            ShouTech.App.Services.WindowActivator.ShowModeless(new PosReturnWin(null, _doc.DocNo, managerCorrection: true), this);
            return;
        }
        if (!AskConfirm("Invoice.ConfirmReverse")) return;
        var input = PromptDialog.Show(this, T("Invoice.Reverse"),
            (Tf("Invoice.ReverseReasonPrompt", "Reason for correction (required)"), string.Empty));
        if (input is null || string.IsNullOrWhiteSpace(input[0])) return;
        try
        {
            var reason = input[0].Trim();
            InvRepo.ReversePostedInvoice(
                _doc.DocId,
                _doc.Kind,
                reason,
                AppState.CurrentUser?.Username ?? Environment.UserName,
                AppHost.Permissions.Has);
            // The reversal document's commission effects (clawback
            // adjustment for a generated sales return, positive
            // entries for the re-invoice reversing one) were generated
            // atomically inside the reversal document's posting.
            ShowInfo("Invoice.Reversed");
            _btnReverse.IsEnabled = false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.ReverseCurrentDocument");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
        }
    }

    /// <summary>Soft delete (SOFT_DELETE_STUDY): the document moves to
    /// the recycle bin; DocBinSvc reverses its posting effects while it
    /// is binned and reinstates them on restore. The window closes —
    /// the document no longer exists in working lists.</summary>
    private void DeleteCurrentDocument()
    {
        if (_doc.DocId <= 0) return;
        if (!EnsureDocPermission("delete", "DeleteCurrentDocument")) return;
        if (!AskConfirm("RecycleBin.ConfirmDeleteDocument")) return;
        try
        {
            DocBinSvc.SoftDeleteDocument(
                _doc.DocId,
                _doc.Kind,
                AppState.CurrentUser?.Username ?? Environment.UserName);
            ShowInfo("RecycleBin.MovedToBin");
            Close();
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "InvoiceWin.DeleteCurrentDocument");
            var info = AppHost.Errors.Resolve(ex.Code, ex.Args.ToArray());
            DlgSvc.Warning(this, $"{info.Message} (Error {info.Code})", Title);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.DeleteCurrentDocument");
            DlgSvc.Error(this, ex.Message, T("Common.Error"));
        }
    }

    // ------------------------------------------------------------------
    // Item entry (owner grid spec item 3): typing a code, a
    // barcode, an exact name, or PART of a name in the NAME or CODE
    // cell resolves the item immediately when the match is
    // unambiguous (TaxSvc.MatchItem) and fills the line (default
    // unit, tax rate; price via the sales resolver below / the card
    // price on the purchase side). No match — or several — opens the
    // item directory as the search window, pre-filtered with the
    // typed text. The Find Item button runs the same search.
    // ------------------------------------------------------------------

    /// <summary>Man 2026-12-26: the search field above the grid
    /// header searches the data IN the table. Enter jumps to the
    /// first line matching the typed text in any visible column
    /// (multi-part, any order, Arabic-Indic digits converted by
    /// the central matcher) and selects its row; Enter again
    /// with the same text moves to the next match, wrapping.
    /// Escape — or clearing the text — restores every line.
    /// Find-only: lines are never filtered away, so totals and
    /// saving always see the whole document. Adding an item by
    /// search stays where it belongs: typing in the line's name
    /// cell or the Find Item button.</summary>
    private void QuickSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _txtQuickSearch.Clear();
            _lastGridSearch = string.Empty;
            GridSearchBehavior.ClearSearch(_grid);
            _grid.Focus();
            return;
        }
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        var text = _txtQuickSearch.Text.Trim();
        if (text.Length == 0)
            return;
        var next = string.Equals(text, _lastGridSearch, StringComparison.Ordinal);
        if (GridSearchBehavior.FindInGrid(_grid, text, next))
        {
            _lastGridSearch = text;
            _lblStatus.Text = string.Empty;
        }
        else
        {
            _lastGridSearch = string.Empty;
            _lblStatus.Text = Tf("Invoice.GridSearchNotFound",
                "No line in the table matches: {0}", text);
        }
    }

    private void OpenCollect()
    {
        // Receipt + allocation for this invoice live in PayRecWin
        // (the canonical receipts path); Collect opens it in
        // context instead of duplicating an allocation surface.
        ShouTech.App.Services.WindowActivator.ShowModeless(new PayRecWin(_doc.DocId > 0 ? _doc.DocId : null), this);
    }

    private void ResolveItemEntry(LineVm line, string? typedText)
    {
        var text = typedText?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return;
        if (string.Equals(text, line.LastItemText, StringComparison.Ordinal))
            return;
        line.LastItemText = text;

        // Composite scale labels (§3.4): a weighed label resolves by
        // its extracted item code, and the embedded weight fills
        // the line quantity — the same pre-pass the POS scan box runs.
        var (scanCode, scanQty, embeddedTotal) = TaxSvc.ParseScan(text);
        var match = TaxSvc.MatchItem(scanCode, _doc.TaxProgramCode, _doc.DocDate);
        if (match is { Kind: TaxSvc.ItemMatchKind.Exact or TaxSvc.ItemMatchKind.UniquePartial })
        {
            if (match.Id != line.ItemId)
            {
                // A unit barcode identifies its unit: keep it
                // instead of the card's basic-unit default.
                var matchedItem = MatRepo.LoadById(match.Id);
                var unitFromBarcode = matchedItem is not null
                    && MatRepo.UnitsOf(matchedItem).Any(unit =>
                        string.Equals(unit.Barcode?.Trim(), scanCode.Trim(),
                            StringComparison.OrdinalIgnoreCase)
                        && string.Equals(unit.UnitName.Trim(), match.Unit?.Trim(),
                            StringComparison.OrdinalIgnoreCase));
                FillLineFromMatch(line, match, matchedItem, unitFromBarcode);
            }
            if (scanQty is decimal weighedQty)
                line.QtyText = weighedQty.ToString("0.####", CultureInfo.InvariantCulture);
            RefreshResolvedItemLine(line, moveToQuantity: true);
            if (embeddedTotal is decimal printedTotal)
                line.UnitPriceText = printedTotal.ToString("0.####", CultureInfo.InvariantCulture);
            return;
        }

        // Commit the edited cell before opening a modal search window.
        // The picker must return a item record, which is then applied
        // directly to the same line object captured from the invoice row.
        var picked = SerWin.PickItems(this, scanQty is not null ? scanCode : text);
        if (picked.Count > 0)
        {
            ApplyPickedItems(line, picked);
            if (scanQty is decimal pickedQty)
                line.QtyText = pickedQty.ToString("0.####", CultureInfo.InvariantCulture);
            RefreshResolvedItemLine(line, moveToQuantity: true);
            if (embeddedTotal is decimal pickedTotal)
                line.UnitPriceText = pickedTotal.ToString("0.####", CultureInfo.InvariantCulture);
            _txtQuickSearch.Clear();
        }
        else if (line.ItemId is not > 0)
        {
            _lblStatus.Text = Tf("Invoice.ItemNotMatched", "Item not matched: {0}", text);
        }
    }

    private void ApplyPickedItems(LineVm target, IReadOnlyList<MatRepo.MatRec> picked)
    {
        if (picked.Count == 0 || !_lines.Contains(target))
            return;

        var insertAt = _lines.IndexOf(target);
        ApplyPickedItem(target, picked[0]);
        target.NotifyTotals();

        for (var i = 1; i < picked.Count; i++)
        {
            var line = new LineVm
            {
                TaxCode = _doc.TaxCode ?? string.Empty,
                TaxRate = _doc.DefaultTaxRate,
                TaxCalculationMode = _taxCodes.FirstOrDefault(x =>
                    string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase))?.CalculationMode ?? "Exclusive",
                WarehouseName = string.IsNullOrWhiteSpace(target.WarehouseName)
                    ? _txtWarehouse.Text.Trim()
                    : target.WarehouseName
            };
            ApplyPickedItem(line, picked[i]);
            line.NotifyTotals();
            _lines.Insert(++insertAt, line);
        }

        _grid.Items.Refresh();
        _grid.SelectedItem = target;
        _grid.ScrollIntoView(target);
    }

    private void ApplyPickedItem(LineVm line, MatRepo.MatRec picked)
    {
        // Apply the selected directory record first. This keeps the
        // invoice linked even when tax matching has no active tax record.
        line.ItemId = picked.Id;
        line.ItemCode = picked.Code;
        line.Description = picked.Name;
        line.LastItemText = picked.Name;

        var item = MatRepo.LoadById(picked.Id) ?? picked;
        var match = TaxSvc.MatchItem(picked.Code, _doc.TaxProgramCode, _doc.DocDate);
        if (match is not null)
            FillLineFromMatch(line, match, item);
        else
            LoadLineUnitOptions(line, item, applyDefaultUnit: true);
    }

    // Central invoice rule (all invoice types share this window):
    // once a item is found and inserted, the cursor lands in the
    // quantity cell ready to type — no arrows, no Enter needed.
    private void RefreshResolvedItemLine(LineVm line, bool moveToQuantity)
    {
        line.NotifyTotals();
        _grid.Items.Refresh();
        if (!_lines.Contains(line))
            return;

        _grid.SelectedItem = line;
        _grid.ScrollIntoView(line);
        if (!moveToQuantity || _qtyColumn is null)
            return;

        // Deferred: the item cell edit / suggestion popup / picker
        // must finish closing before focus can move to quantity.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_lines.Contains(line))
                return;
            _grid.SelectedItem = line;
            _grid.ScrollIntoView(line, _qtyColumn);
            _grid.CurrentCell = new DataGridCellInfo(line, _qtyColumn);
            _grid.Focus();
            if (_grid.BeginEdit())
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (System.Windows.Input.Keyboard.FocusedElement is TextBox quantityEditor)
                    {
                        quantityEditor.Focus();
                        quantityEditor.SelectAll();
                    }
                }), System.Windows.Threading.DispatcherPriority.Input);
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ApplyPick(LineVm line, MatDirListItem pick)
    {
        var match = TaxSvc.MatchItem(pick.Code, _doc.TaxProgramCode, _doc.DocDate);
        if (match is { Kind: TaxSvc.ItemMatchKind.Exact })
        {
            FillLineFromMatch(line, match);
            return;
        }
        line.ItemId = pick.Id;
        line.ItemCode = pick.Code;
        line.Description = pick.DisplayName;
        line.LastItemText = pick.DisplayName;
        LoadLineUnitOptions(line, MatRepo.LoadById(pick.Id), applyDefaultUnit: true);
    }

    private void FillLineFromMatch(LineVm line, TaxSvc.ItemMatch match,
        MatRepo.MatRec? item = null, bool unitFromBarcode = false)
    {
        line.ItemId = match.Id;
        line.ItemCode = match.Code;
        line.Description = match.Name;
        line.LastItemText = match.Name;
        if (!string.IsNullOrWhiteSpace(match.Unit))
        {
            line.Unit = match.Unit;
            line.PreviousUnit = match.Unit;
        }
        if (TaxSvc.IsEnabled)
        {
            // The match tax was resolved inside this document's tax
            // system (item code, else matching rate, else the
            // system default), so code, rate and mode move together.
            line.TaxCode = match.TaxCode;
            line.TaxRate = match.TaxRate;
            line.TaxCalculationMode = match.TaxCalculationMode;
            line.NotifyTotals();
        }
        // Price: on the sales side the W7a resolver below fills it
        // from the party's pricing (card price is its last fallback);
        // on the purchase side the governed price basis (Options
        // -> Defaults: Max/Middle/LastPurchase) picks the default.
        // itemsGroup default warehouse (central policy): a line still
        // carrying only the document-header warehouse takes the active
        // group's default instead, on purchase and sales alike. A line
        // warehouse the user changed away from the header is kept.
        if (string.IsNullOrWhiteSpace(line.WarehouseName)
            || string.Equals(line.WarehouseName.Trim(), _txtWarehouse.Text.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            var groupWarehouse = MatGroupRepo.DefaultWarehouseCodeFor(match.Id);
            if (!string.IsNullOrWhiteSpace(groupWarehouse))
                line.WarehouseName = groupWarehouse;
        }
        if (!IsOpening && !_doc.IsSalesSide && ParseDec(line.UnitPriceText, 0) == 0 && match.Price > 0)
            line.UnitPriceText = WarnGate.PurchaseDefaultPrice(match.Id, match.Price)
                .ToString("0.####", CultureInfo.InvariantCulture);
        // Fresh item entry: the basic unit marked on the card
        // for this side is the default, overriding the match's
        // default_unit; the user can still change it. A unit
        // identified by its own barcode is kept as scanned.
        LoadLineUnitOptions(line, item, applyDefaultUnit: true,
            keepCurrentUnit: unitFromBarcode);
    }

    private void PickItem()
    {
        if (_grid.SelectedItem is not LineVm line)
        {
            if (_lines.Count == 0)
                _lines.Add(new LineVm
                {
                    TaxCode = _doc.TaxCode ?? string.Empty,
                    TaxRate = _doc.DefaultTaxRate,
                    TaxCalculationMode = _taxCodes.FirstOrDefault(x =>
                        string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase))?.CalculationMode ?? "Exclusive",
                    WarehouseName = _txtWarehouse.Text.Trim()
                });
            line = _lines[^1];
            _grid.SelectedItem = line;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(line.WarehouseName))
                line.WarehouseName = _txtWarehouse.Text.Trim();

            var picked = SerWin.PickItems(this, line.Description);
            if (picked.Count > 0)
            {
                ApplyPickedItems(line, picked);
                RefreshResolvedItemLine(line, moveToQuantity: true);
            }
            _grid.Focus();
        }
        catch (Exception exL922)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL922, "InvoiceWin.PickItem");
        }
    }

    private string PartyNameKey() => _doc.IsSalesSide ? "Invoice.CustomerName" : "Invoice.SupplierName";
    private string PartyAccountLabelKey() => _doc.IsSalesSide ? "Invoice.CustomerAccount" : "Invoice.SupplierAccount";

    private static string GetHeaderBrushKey(InvDocKind kind) => kind switch
    {
        InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn => "AccentPrimary",
        InvDocKind.SalesInvoice or InvDocKind.SalesReturn => "AccentPrimary",
        _ => "AccentPrimary"
    };

    private static DataGridTextColumn TextCol(string path, double width, string? headerKey = null)
    {
        var col = new DataGridTextColumn
        {
            Binding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
            Width = width
        };
        if (!string.IsNullOrEmpty(headerKey))
            col.Header = headerKey; // BaseWin localization may rewrite headers when present
        return col;
    }

    private DataGridTextColumn NumericTextCol(string path, double width, string? headerKey = null)
    {
        var col = TextCol(path, width, headerKey);
        if (TryFindResource("VisuDataGridNumericCellStyle") is Style numericCellStyle)
            col.CellStyle = numericCellStyle;
        return col;
    }


    private static TextBlock SectionTitle(string key)
        => new()
        {
            Text = key,
            FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12),
            FontWeight = FontWeights.Normal,
            Margin = new Thickness(0, 0, 0, 4),
            Opacity = 0.85
        };

    private static void StyleButton(Button button, string key)
    {
        button.Tag = key;
        button.Content = Tf(key, key);
        button.MinWidth = VisuId.ButtonMinWidth;
        button.Margin = new Thickness(0, 0, 8, 0);
        try { button.SetResourceReference(StyleProperty, "VisuButtonStyle"); } catch (Exception exL983) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL983, "InvoiceWin.StyleButton"); /* theme optional */ }
    }

    private static decimal ParseDec(string? text, decimal fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out var v)) return v;
        if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return v;
        return fallback;
    }

    /// <summary>
    /// Translate with an optional English fallback when the key is still missing from Lang JSON.
    /// Format arguments apply to the translated pattern (or the fallback
    /// pattern when the key is missing), never to the fallback text as
    /// an argument — the status-line defect that printed the English
    /// fallback with its placeholder inside Arabic text.
    /// </summary>
    private static string Tf(string key, string? fallback = null, params object?[] args)
    {
        var translated = T(key);
        var format = !string.IsNullOrEmpty(translated) && !string.Equals(translated, key, StringComparison.Ordinal)
            ? translated
            : fallback ?? key;
        if (args.Length == 0)
            return format;
        try
        {
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }
        catch (FormatException ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvoiceWin.Tf");
            return format;
        }
    }

    /// <inheritdoc />
    protected override void ApplyLocalizedText()
    {
        Title = Tf(_doc.Kind switch
        {
            InvDocKind.SalesReturn => "Invoice.SalesReturnTitle",
            InvDocKind.PurchaseInvoice => "Invoice.PurchaseTitle",
            InvDocKind.PurchaseReturn => "Invoice.PurchaseReturnTitle",
            InvDocKind.StockIn => "Invoice.StockInTitle",
            InvDocKind.StockOut => "Invoice.StockOutTitle",
            InvDocKind.StockTransfer => "Invoice.StockTransferTitle",
            InvDocKind.OpeningStock => "Invoice.OpeningStockTitle",
            InvDocKind.InventoryCount => "Invoice.InventoryCountTitle",
            InvDocKind.Quotation => "Invoice.QuotationTitle",
            _ => "Invoice.SalesTitle"
        }, WindowTitleFor(_doc.Kind));

        foreach (var btn in new[] { _btnNew, _btnClose, _btnSave, _btnPost, _btnReverse, _btnDelete, _btnPrint, _btnPdf, _btnCollect, _btnAddLine, _btnRemoveLine, _btnFindItem, _btnSubmitApproval, _btnApproveDoc, _btnRejectDoc, _btnVoucher, _btnOriginal, _btnInstallments, _btnAttachments, _btnColumns, _btnEinv, _btnPayMethods })
        {
            if (btn.Tag is string key)
                btn.Content = Tf(key, btn.Content?.ToString());
        }

        _btnVoucher.Content = Tf("Invoice.Voucher", "Voucher");
        _btnOriginal.Content = Tf("Invoice.Original", "Original");

        foreach (var button in _navButtons)
            if (NavArrowOffset(button.Tag as string) is int offset)
                StyleNavArrowButton(button, offset);

        // Rebuild payment combo captions without losing selection
        var payIdx = _cmbPayment.SelectedIndex;
        BuildPaymentCombo();
        if (payIdx >= 0 && payIdx < _cmbPayment.Items.Count)
            _cmbPayment.SelectedIndex = payIdx;

        // Headers are rewritten by column IDENTITY, never by index:
        // the chooser changes DisplayIndex, so index-based header
        // assignment would mislabel columns after a reorder.
        _descColumn.Header = Tf("Invoice.ColItem", "Item");
        _qtyColumn.Header = Tf("Invoice.ColQty", "Qty");
        _unitColumn.Header = Tf("Invoice.ColUnit", "Unit");
        _priceColumn.Header = Tf("Invoice.ColUnitPrice", "Unit price");
        _lineTotalColumn.Header = Tf("Invoice.ColLineTotal", "Line total");
        _codeColumn.Header = Tf("Invoice.ColCode", "Code");
        _discountColumn.Header = Tf("Invoice.ColDiscount", "Disc %");
        _taxCodeColumn.Header = Tf("Invoice.ColTaxCode", "Tax system");
        _taxRateColumn.Header = Tf("Invoice.ColTax", "Tax %");
        _marginColumn.Header = Tf("Invoice.ColMargin", "Margin");
        _warehouseColumn.Header = Tf("Invoice.ColWarehouse", "Warehouse");
        _notesColumn.Header = Tf("Invoice.ColNotes", "Statement");
        _chkExport.Content = Tf("Invoice.ExportInvoice", "Export invoice");

        RefreshTotals();
    }

    private sealed class InvoiceUnitOption
    {
        public string Unit { get; init; } = string.Empty;
        public decimal Factor { get; init; } = 1m;
        public string Barcode { get; init; } = string.Empty;
        public decimal Price { get; init; }
        public string TaxCode { get; init; } = string.Empty;
        public decimal TaxRate { get; init; }
        public string FactorText => Factor.ToString("0.####", CultureInfo.CurrentCulture);
        public string PriceText => Price.ToString("N4", CultureInfo.CurrentCulture);
        public string TaxRateText => TaxRate.ToString("0.##", CultureInfo.CurrentCulture);
    }

    // ---- Line view-model ----
    private sealed class LineVm : INotifyPropertyChanged
    {
        private string _itemCode = string.Empty;
        private string _description = string.Empty;
        private string _unit = string.Empty;
        private string _qtyText = "1";
        private string _unitPriceText = "0";
        private string _discountPctText = "0";
        public decimal ManualDiscountPct { get; set; }
        private string _taxRateText = "0";
        private string _taxCode = string.Empty;
        private string _warehouseName = string.Empty;
        private string _notes = string.Empty;
        private string _barcodeText = string.Empty;
        private string _unitFactorText = "1";

        public ObservableCollection<InvoiceUnitOption> UnitOptions { get; } = new();
        public long? ItemId { get; set; }

        /// <summary>The document line number this row carries. On a
        /// linked return it is the ORIGINAL invoice's line number —
        /// the identity return validation keys on — so it must ride
        /// through the grid untouched (dropping it renumbered a
        /// return of original line 3 to line 1 on save).</summary>
        public int LineNo { get; set; }

        /// <summary>UI state only (never persisted): the unit
        /// before the latest edit, for unit-change price rules.</summary>
        public string PreviousUnit { get; set; } = string.Empty;

        /// <summary>UI state only (never persisted): the last typed
        /// item text the entry matcher already processed for this
        /// line, so tabbing through a cell does not re-run the match
        /// or re-open the search for the same text.</summary>
        public string? LastItemText { get; set; }
        public int? WarehouseId { get; set; }
        public string ItemCode { get => _itemCode; set { _itemCode = value; OnPropertyChanged(); } }
        public string Description { get => _description; set { _description = value; OnPropertyChanged(); } }
        public string Unit { get => _unit; set { _unit = value; OnPropertyChanged(); } }
        public string QtyText { get => _qtyText; set { _qtyText = value; OnPropertyChanged(); NotifyTotals(); } }
        public string UnitPriceText { get => _unitPriceText; set { _unitPriceText = value; OnPropertyChanged(); NotifyTotals(); } }
        public string DiscountPctText { get => _discountPctText; set { _discountPctText = value; OnPropertyChanged(); NotifyTotals(); } }
        public string TaxRateText { get => _taxRateText; set { _taxRateText = value; OnPropertyChanged(); NotifyTotals(); } }
        public string TaxCode { get => _taxCode; set { _taxCode = value ?? string.Empty; OnPropertyChanged(); } }
        public string TaxCalculationMode { get; set; } = "Exclusive";
        public string WarehouseName { get => _warehouseName; set { _warehouseName = value; OnPropertyChanged(); } }
        public string Notes { get => _notes; set { _notes = value; OnPropertyChanged(); } }
        private string? _markColor;
        /// <summary>Audit mark colour key (migration 201).</summary>
        public string? MarkColor { get => _markColor; set { _markColor = value; OnPropertyChanged(); } }
        public string BarcodeText { get => _barcodeText; set { _barcodeText = value ?? string.Empty; OnPropertyChanged(); } }
        // Item-card information for the optional header columns;
        // display only, never persisted on the document line.
        private string _itemClass = string.Empty;
        private string _itemsGroup = string.Empty;
        private string _brand = string.Empty;
        private string _model = string.Empty;
        private string _color = string.Empty;
        private string _sizeSpec = string.Empty;
        private string _grade = string.Empty;
        private string _origin = string.Empty;
        private string _manufacturer = string.Empty;
        private string _specsSummary = string.Empty;
        public string ItemClass { get => _itemClass; set { _itemClass = value ?? string.Empty; OnPropertyChanged(); } }
        public string ItemsGroup { get => _itemsGroup; set { _itemsGroup = value ?? string.Empty; OnPropertyChanged(); } }
        public string Brand { get => _brand; set { _brand = value ?? string.Empty; OnPropertyChanged(); } }
        public string Model { get => _model; set { _model = value ?? string.Empty; OnPropertyChanged(); } }
        public string Color { get => _color; set { _color = value ?? string.Empty; OnPropertyChanged(); } }
        public string SizeSpec { get => _sizeSpec; set { _sizeSpec = value ?? string.Empty; OnPropertyChanged(); } }
        public string Grade { get => _grade; set { _grade = value ?? string.Empty; OnPropertyChanged(); } }
        public string Origin { get => _origin; set { _origin = value ?? string.Empty; OnPropertyChanged(); } }
        public string Manufacturer { get => _manufacturer; set { _manufacturer = value ?? string.Empty; OnPropertyChanged(); } }
        public string SpecsSummary { get => _specsSummary; set { _specsSummary = value ?? string.Empty; OnPropertyChanged(); } }
        public string UnitFactorText { get => _unitFactorText; set { _unitFactorText = value ?? "1"; OnPropertyChanged(); } }
        // Return workflow state rides along untouched: the grid does not
        // edit it, but dropping it on save reset damaged/quarantine lines
        // to Good and let them re-enter stock.
        public string ReturnCondition { get; set; } = "Good";
        public string? ReturnReasonCode { get; set; }

        public decimal TaxRate
        {
            get => ParseDec(_taxRateText, 0);
            set => TaxRateText = value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        public string LineTotalText
        {
            get
            {
                var line = ToLine();
                return line.LineTotal.ToString("N3", CultureInfo.CurrentCulture);
            }
        }

        // ---- Live margin (W5) ----
        /// <summary>Current valuation cost per base unit, resolved
        /// through TaxSvc.GetItemCost; null = unavailable.</summary>
        public decimal? UnitCost { get; set; }
        /// <summary>The item the cached <see cref="UnitCost"/>
        /// belongs to; a different item re-resolves the cost.</summary>
        public long? CostItemId { get; set; }

        /// <summary>(Net unit price − cost) × qty, or null when the
        /// cost is unavailable. Net = price after the line discount,
        /// the same basis the pricing guard's margin rule uses.</summary>
        public decimal? MarginAmount
        {
            get
            {
                if (UnitCost is not decimal cost) return null;
                var net = ParseDec(UnitPriceText, 0) * (1m - ParseDec(DiscountPctText, 0) / 100m);
                return (net - cost) * ParseDec(QtyText, 0);
            }
        }

        public string MarginText => MarginAmount is decimal margin
            ? margin.ToString("N2", CultureInfo.CurrentCulture)
            : "—";

        public event PropertyChangedEventHandler? PropertyChanged;

        public void NotifyTotals()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LineTotalText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarginText)));
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public InvLine ToLine() => new()
        {
            LineNo = LineNo,
            ItemId = ItemId,
            ItemCode = ItemCode,
            Description = Description,
            Unit = Unit,
            Qty = ParseDec(QtyText, 0),
            UnitPrice = ParseDec(UnitPriceText, 0),
            DiscountPct = ParseDec(DiscountPctText, 0),
            TaxCode = TaxCode,
            TaxCalculationMode = TaxCalculationMode,
            TaxRate = ParseDec(TaxRateText, 0),
            WarehouseId = WarehouseId,
            WarehouseName = WarehouseName,
            ReturnCondition = ReturnCondition,
            ReturnReasonCode = ReturnReasonCode,
            Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
            MarkColor = MarkColor
        };

        public static LineVm FromLine(InvLine line) => new()
        {
            LineNo = line.LineNo,
            ItemId = line.ItemId,
            ItemCode = line.ItemCode,
            Description = line.Description,
            Unit = line.Unit,
            QtyText = line.Qty.ToString("0.###", CultureInfo.InvariantCulture),
            UnitPriceText = line.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture),
            DiscountPctText = line.DiscountPct.ToString("0.##", CultureInfo.InvariantCulture),
            ManualDiscountPct = line.DiscountPct,
            TaxCode = line.TaxCode,
            TaxCalculationMode = line.TaxCalculationMode,
            TaxRateText = line.TaxRate.ToString("0.##", CultureInfo.InvariantCulture),
            WarehouseId = line.WarehouseId,
            WarehouseName = line.WarehouseName,
            ReturnCondition = line.ReturnCondition,
            ReturnReasonCode = line.ReturnReasonCode,
            Notes = line.Notes ?? string.Empty,
            MarkColor = line.MarkColor
        };

        private static decimal ParseDec(string? text, decimal fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out var v)) return v;
            if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return v;
            return fallback;
        }
    }
}
