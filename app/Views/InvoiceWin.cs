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

    private readonly InvDoc _doc;
    private readonly ObservableCollection<LineVm> _lines = new();

    // ---- Right header (document + payment) ----
    private readonly ComboBox _cmbPayment = new();
    private readonly TextBox _txtDocNo = new();
    private string _previewDocNo = string.Empty;
    private string _editSnapshot = string.Empty;
    private readonly DatePicker _dtDate = new() { SelectedDate = DateTime.Today };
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
    private readonly DataGridComboBoxColumn _taxCodeColumn = new();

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
    private readonly List<Button> _navButtons = new();
    private Grid? _docNoHost;
    private readonly Button _btnColumns = new();
    private readonly Button _btnCollect = new();
    private readonly TextBox _txtQuickSearch = new();
    private readonly TextBlock _lblAudit = new() { Margin = new Thickness(8, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<TaxSvc.TaxCodeRec> _taxCodes = Array.Empty<TaxSvc.TaxCodeRec>();
    private readonly TextBox _txtReceiptNo = new();
    private readonly TextBox _txtReference = new();
    private readonly TextBox _txtBranch = new();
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
    private LookupSuggest<MatRepo.MatLookupRec>? _materialSuggest;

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
    /// from TaxSvc.GetMaterialCost (the pricing guard's valuation
    /// chain, fail-soft): a line without a resolvable cost shows —.
    /// No sales margin-visibility permission exists in the catalog, so
    /// the column shows for every user (owner decision pending).</summary>
    private readonly DataGridTextColumn _marginColumn = new();
    private readonly TextBox _txtTotalMargin = new() { IsReadOnly = true };

    // ---- Notes / grid / actions ----
    private readonly TextBox _txtNotes = new() { AcceptsReturn = true };
    private readonly Expander _advancedDetails = new() { IsExpanded = false, Margin = new Thickness(0, 3, 0, 0) };
    private readonly DataGrid _grid = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnPost = new();
    private readonly Button _btnReverse = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnPrint = new();
    private readonly Button _btnPreview = new();
    private readonly Button _btnPdf = new();
    private readonly Button _btnAddLine = new();
    private readonly Button _btnRemoveLine = new();
    private readonly Button _btnFindMaterial = new();
    /// <summary>Phenix "voucher" - journal voucher after post.</summary>
    private readonly Button _btnVoucher = new();
    /// <summary>Phenix "original" - original invoice when opened from a linked document.</summary>
    private readonly Button _btnOriginal = new();
    private readonly Button _btnInstallments = new();
    private readonly Button _btnAttachments = new();
    /// <summary>Gulf e-invoicing (migration 142): generates and, for
    /// Saudi invoices with onboarding complete, submits the e-invoice
    /// for the posted document; the status label beside the document
    /// status shows the stored submission state.</summary>
    private readonly Button _btnEinv = new();
    private readonly TextBlock _lblEinvStatus = new() { Margin = new Thickness(8, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };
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
    private readonly TextBox _txtRemaining = new() { IsReadOnly = true };
    private readonly TextBox _txtLinesExtra = new() { Text = "0" };
    private readonly TextBox _txtNet = new() { IsReadOnly = true };
    private readonly TextBlock _lblStatus = new() { Margin = new Thickness(8, 4, 0, 0), VerticalAlignment = VerticalAlignment.Center };

    private bool _forceReadOnly;
    private bool _allowDelete = true;
    // A SalesInvoice created by POS keeps its SAL accounting kind but
    // uses the POS permission family when opened from POS history.
    private bool _posOrigin;
    private bool _syncingPayment;
    private bool _syncingDocumentDate;

    /// <summary>W5: live margin applies to selling documents priced
    /// against stock cost — sales invoices and quotations.</summary>
    private bool MarginApplies => _doc.Kind is InvDocKind.SalesInvoice or InvDocKind.Quotation;

    public InvoiceWin() : this(InvDocKind.SalesInvoice) { }

    public InvoiceWin(InvDocKind kind) : this(kind, allowHistoricalPosSale: false) { }

    private InvoiceWin(InvDocKind kind, bool allowHistoricalPosSale)
    {
        if (kind == InvDocKind.PosSale && !allowHistoricalPosSale)
            throw new ArgumentException("Point-of-sale documents must use the POS checkout workflow.", nameof(kind));

        _doc = new InvDoc
        {
            Kind = kind,
            TaxProgramCode = TaxSvc.GetDefaultProgramCode(),
            CurrencyCode = UsrPref.Load().CurrencyCode,
            WarehouseName = InvDoc.DefaultWarehouseName(),
            GoodsAccountName = InvDoc.DefaultGoodsAccountName(kind),
            PaymentMethod = InvPaymentMethod.Cash,
            PartyAccountName = InvDoc.DefaultCashAccountName()
        };
        _doc.DefaultTaxRate = TaxSvc.GetDefaultRate(_doc.TaxProgramCode, _doc.DocDate);
        _taxPrograms = TaxSvc.LoadPrograms();
        _taxCodes = TaxSvc.LoadCodes(_doc.DocDate, _doc.TaxProgramCode);

        Width = 1100;
        Height = 700;
        MinWidth = 660;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = WindowTitleFor(kind);

        BuildUi();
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
    public InvoiceWin(long docId, InvDocKind kind = InvDocKind.SalesInvoice, bool readOnly = false, bool allowDelete = true, bool posOrigin = false)
        : this(kind, allowHistoricalPosSale: kind == InvDocKind.PosSale)
    {
        _forceReadOnly = readOnly;
        _allowDelete = allowDelete;
        _posOrigin = posOrigin;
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
                ApplyParty(party.LedgerId > 0 ? party.LedgerId : null, party.Code, name);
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
                    ApplyParty(party.LedgerId > 0 ? party.LedgerId : null, party.Code, name);
                }));

        _txtParty.LostFocus += (_, _) => ResolveParty();

        Task<IReadOnlyList<AccRepo.AccRec>> SearchAccountsAsync(string query)
            => Task.Run<IReadOnlyList<AccRepo.AccRec>>(() =>
            {
                IReadOnlyList<AccRepo.AccRec> accounts;
                lock (_lookupCacheLock)
                {
                    _accountLookupCache ??= AccRepo.LoadAll()
                        .Where(account => string.Equals(account.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    accounts = _accountLookupCache;
                }
                return LookupSearch.Rank(
                    accounts,
                    query,
                    account => $"{account.Code} {account.Name} {account.NameEn}",
                    account => account.Code,
                    take: 8);
            });

        _ = new LookupSuggest<AccRepo.AccRec>(
            _txtPartyAccount,
            SearchAccountsAsync,
            account => AccRepo.FormatAccountDisplay(account),
            account => _txtPartyAccount.Text = AccRepo.FormatAccountDisplay(account),
            query => ContextSearch.Account(this, query,
                account => _txtPartyAccount.Text = AccRepo.FormatAccountDisplay(account)));
        _ = new LookupSuggest<AccRepo.AccRec>(
            _txtGoodsAccount,
            SearchAccountsAsync,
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
            _doc.DocDate = _dtDate.SelectedDate ?? DateTime.Today;
            RefreshTaxCodes(_doc.DocDate);
            RefreshEquivalence();
            RefreshTotals();
        };

        void OnFooterEdit(object s, TextChangedEventArgs e) => RefreshTotalsFromFooterInputs();
        _txtLinesDiscount.TextChanged += OnFooterEdit;
        _txtLinesExtra.TextChanged += OnFooterEdit;
        _txtPaid.TextChanged += OnFooterEdit;
        _txtPaymentValue.TextChanged += (_, _) =>
        {
            // Payment value mirrors the paid amount when the user edits either.
            if (_txtPaymentValue.IsFocused)
                _txtPaid.Text = _txtPaymentValue.Text;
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

        _taxCodeColumn.ItemsSource = _taxCodes;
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
        var rate = CardStore.ResolveEquivalence(_doc.CurrencyCode, _doc.DocDate);
        if (rate is decimal value)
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
    private void ResolveAccountField(TextBox field, bool fromSearch)
    {
        var text = field.Text.Trim();
        if (!fromSearch)
        {
            if (text.Length == 0)
                return;
            var match = AccRepo.MatchAccount(text);
            if (match is { Kind: AccRepo.AccountMatchKind.Exact or AccRepo.AccountMatchKind.UniquePartial, Account: not null })
            {
                field.Text = AccRepo.FormatAccountDisplay(match.Account);
                return;
            }
        }
        var pick = CoaWin.ShowPicker(this, text);
        if (pick is not null)
        {
            var selected = AccRepo.MatchAccount(pick.Code).Account;
            field.Text = selected is not null
                ? AccRepo.FormatAccountDisplay(selected)
                : pick.DisplayName;
        }
    }

    private bool EnsureCreditCustomer()
    {
        if (_doc.Kind != InvDocKind.SalesInvoice || _doc.PaymentMethod != InvPaymentMethod.Credit)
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
        _doc.PaymentMethod = tag switch
        {
            "Credit" => InvPaymentMethod.Credit,
            "Checks" => InvPaymentMethod.Checks,
            _ => InvPaymentMethod.Cash
        };

        switch (_doc.PaymentMethod)
        {
            case InvPaymentMethod.Cash:
                _txtPartyAccount.Text = InvDoc.DefaultCashAccountName();
                break;
            case InvPaymentMethod.Credit:
                // Clears the customer account; when a customer is selected it is filled with their name
                _txtPartyAccount.Text = string.IsNullOrWhiteSpace(_doc.PartyName)
                    ? string.Empty
                    : _doc.PartyName;
                break;
            case InvPaymentMethod.Checks:
                _txtPartyAccount.Text = InvDoc.DefaultBankAccountName();
                break;
        }

        ApplyAccountGate();
    }

    private void BuildUi()
    {
        // Root: three star bands + action bar at the BOTTOM (layout rule).
        // The schedule dominates the window (owner comparison with the
        // Al-Ameen invoice, 2026-12-01: numbered banded rows fill the
        // middle of the window, header and totals stay compact around
        // it). Bands are 2.2* / 4.6* / 1.7*: the lines schedule takes
        // over half the height so its rows present as a schedule at
        // once; the header and bottom bands scroll internally when
        // squeezed to the 660x360 minimum — nothing is ever clipped
        // and no header field is removed.
        var root = new Grid { Margin = new Thickness(4) };
        var compactInvoice = _doc.Kind is InvDocKind.SalesInvoice
            or InvDocKind.PurchaseInvoice or InvDocKind.SalesReturn or InvDocKind.PurchaseReturn;
        var headerWeight = compactInvoice ? 1.8 : 2.2;
        var linesWeight = compactInvoice ? 5.1 : 4.6;
        var totalsWeight = compactInvoice ? 1.6 : 1.7;
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(headerWeight, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(linesWeight, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(totalsWeight, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // action bar

        // ---- Toolbar ----
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0)
        };
        FlowAlign.End(toolbar);
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnPost, "Invoice.Post");
        StyleButton(_btnReverse, "Invoice.Reverse");
        _btnReverse.IsEnabled = false;
        _btnReverse.Click += (_, _) => ReverseCurrentDocument();
        StyleButton(_btnDelete, "RecycleBin.DeleteToBin");
        _btnDelete.IsEnabled = false;
        _btnDelete.Click += (_, _) => DeleteCurrentDocument();
        StyleButton(_btnPrint, "Invoice.Print");
        StyleButton(_btnPreview, "Common.Preview");
        StyleButton(_btnPdf, "Invoice.Pdf");
        StyleButton(_btnAddLine, "Invoice.AddLine");
        StyleButton(_btnRemoveLine, "Invoice.RemoveLine");
        StyleButton(_btnFindMaterial, "Invoice.FindMaterial");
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
        _btnPreview.Click += async (_, _) => await PreviewWithDesignAsync();
        _btnPdf.Click += async (_, _) => await PrintWithDesignAsync(pdf: true);

        _btnAddLine.Click += (_, _) => AddInvoiceLine();
        _btnRemoveLine.Click += (_, _) => RemoveSelectedInvoiceLine();
        _btnFindMaterial.Click += (_, _) => PickMaterial();
        foreach (var b in new[] { _btnSave, _btnPost, _btnReverse, _btnDelete, _btnPrint, _btnPreview, _btnPdf, _btnCollect, _btnAddLine, _btnRemoveLine, _btnFindMaterial, _btnSubmitApproval, _btnApproveDoc, _btnRejectDoc })
            toolbar.Children.Add(b);
        // Explorer-style bottom command bar: flat, transparent, subtle 1px top divider.
        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        Grid.SetRow(actionBar, 3);
        root.Children.Add(actionBar);

        // ---- Compact header: four essential rows, secondary details collapsed ----
        var headerHost = new Border
        {
            Child = new ScrollViewer { Content = BuildHeaderPanel(), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 0, 2),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3)
        };
        try { headerHost.SetResourceReference(Border.BorderBrushProperty, "BorderBrush"); } catch (Exception exL279) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL279, "InvoiceWin.BuildUi"); headerHost.BorderBrush = Brushes.LightGray; }
        try { headerHost.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); } catch (Exception exL280) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL280, "InvoiceWin.BuildUi"); }
        Grid.SetRow(headerHost, 0);
        root.Children.Add(headerHost);

        // ---- Main work area: invoice lines grid ----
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
        var gridDock = new DockPanel { LastChildFill = false };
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
            Text = Tf("Invoice.QuickSearch", "Quick search (F3)"),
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
        _txtQuickSearch.KeyDown += QuickSearch_KeyDown;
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
            if (e.Key == Key.F3)
            {
                _txtQuickSearch.Focus();
                _txtQuickSearch.SelectAll();
                e.Handled = true;
            }
        };
        DockPanel.SetDock(_grid, FlowDirection == FlowDirection.RightToLeft ? Dock.Right : Dock.Left);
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
        // Tab treats the invoice schedule as one stop. Once the first cell
        // receives focus, the next Tab moves to the first editable footer field.
        DataGridTableBehavior.SetTabExitTarget(
            _grid,
            FlowDirection == FlowDirection.RightToLeft ? _txtPaid : _txtLinesExtra);
        DataGridTableBehavior.SetTabReverseExitTarget(
            _grid,
            _doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PurchaseInvoice
                or InvDocKind.SalesReturn or InvDocKind.PurchaseReturn
                ? _txtNotes
                : _txtBranch);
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
        StyleButton(_btnInstallments, "Installments.Title");
        StyleButton(_btnAttachments, "PurchaseAttachments.Open");
        _btnAttachments.Visibility = _doc.Kind is InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn or InvDocKind.SalesInvoice ? Visibility.Visible : Visibility.Collapsed;
        _btnAttachments.Click += async (_, _) => await OpenPurchaseAttachmentsAsync();
        _btnVoucher.Content = Tf("Invoice.Voucher", "Voucher");
        _btnOriginal.Content = Tf("Invoice.Original", "Original");
        _btnInstallments.Content = Tf("Installments.Title", "Installments");
        _btnInstallments.Visibility = _doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PosSale
            ? Visibility.Visible : Visibility.Collapsed;
        _advancedDetails.Header = Tf("Invoice.AdditionalDetails", "Additional details");
        _btnVoucher.IsEnabled = false;
        _btnOriginal.IsEnabled = false;
        _btnInstallments.IsEnabled = false;
        _btnVoucher.Click += (_, _) => OpenVoucher();
        _btnOriginal.Click += (_, _) => OpenOriginal();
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
        Grid.SetRow(bottomHost, 2);
        root.Children.Add(bottomHost);

        Content = root;
    }

    /// <summary>
    /// Compact document header shared by sales and purchase invoices:
    /// date/number, payment/party/currency, warehouse/representative/tax,
    /// and a single-line statement remain visible. Cost center, ledger
    /// accounts, receipt/reference/branch metadata, export details and
    /// kind-specific optional fields live in a collapsed details section.
    /// The three paired columns mirror with the active RTL/LTR direction.
    /// Stock-in/material-entry documents retain their previous layout.
    /// </summary>
    private DockPanel BuildHeaderPanel()
    {
        if (_doc.Kind is not (InvDocKind.SalesInvoice or InvDocKind.PurchaseInvoice
            or InvDocKind.SalesReturn or InvDocKind.PurchaseReturn))
            return BuildLegacyHeaderPanel();

        static void Size(Control control)
        {
            control.Width = double.NaN;
            control.MinWidth = 60;
            control.Height = 26;
            control.MinHeight = 26;
            control.HorizontalAlignment = HorizontalAlignment.Stretch;
            control.VerticalContentAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(0);
        }

        foreach (var control in new Control[]
        {
            _cmbPayment, _cmbTaxSystem, _dtDate, _dtValidTill, _dtDueDate, _txtDocNo, _txtCurrency,
            _txtEquivalence, _txtTax, _txtReceiptNo, _txtReference, _txtBranch,
            _txtParty, _txtSalesRep, _txtWarehouse, _txtTargetWarehouse,
            _txtCostCenter, _txtPartyAccount, _txtGoodsAccount
        })
            Size(control);

        BuildPaymentCombo();

        var grid = new Grid { Margin = new Thickness(0), Tag = "SharedFormGrid" };
        for (var i = 0; i < 3; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(VisuId.FormLabelWidth) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (var i = 0; i < 4; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Essential transaction identity and party fields remain visible.
        AddHeaderCell(grid, 0, 0, Tf("Invoice.Date", "Date"), _dtDate);
        if (_doc.Kind == InvDocKind.PurchaseInvoice)
            AddHeaderCell(grid, 0, 2, Tf("Invoice.DueDate", "Due date"), _dtDueDate);
        AddHeaderCell(grid, 0, 4, Tf("Invoice.AutoNumber", "Auto No."), BuildDocNoField());

        AddHeaderCell(grid, 1, 0, Tf("Invoice.PaymentMethod", "Payment method"), _cmbPayment);
        AddHeaderCell(grid, 1, 2, Tf(PartyNameKey(), "Supplier"), LookupField(_txtParty, OpenPartyPicker));
        AddHeaderCell(grid, 1, 4, Tf("Invoice.Currency", "Currency"), BuildCurrencyField());

        AddHeaderCell(grid, 2, 0,
            Tf(_doc.Kind == InvDocKind.StockTransfer ? "Invoice.SourceWarehouse" : "Invoice.Warehouse", "Warehouse"),
            LookupField(_txtWarehouse, () => ResolveLookupField(_txtWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: true)));
        AddHeaderCell(grid, 2, 2, Tf("Invoice.SalesRep", "Sales rep"),
            LookupField(_txtSalesRep, () => ResolveLookupField(_txtSalesRep, CardStore.LoadSalesReps(), useCode: false, fromSearch: true)));
        AddHeaderCell(grid, 2, 4, Tf("Invoice.Tax", "Tax"), BuildTaxField());

        _txtNotes.Height = 26;
        _txtNotes.AcceptsReturn = false;
        _txtNotes.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        AddHeaderCell(grid, 3, 0, Tf("Invoice.Statement", "Statement"), _txtNotes, fieldSpan: 3);

        // Less frequently used metadata stays available without consuming
        // the working area needed by invoice lines.
        var detailsGrid = new Grid { Margin = new Thickness(0, 4, 0, 0), Tag = "SharedFormGrid" };
        for (var i = 0; i < 3; i++)
        {
            detailsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(VisuId.FormLabelWidth) });
            detailsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (var i = 0; i < 3; i++)
            detailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddHeaderCell(detailsGrid, 0, 0, Tf("Invoice.CostCenter", "Cost center"),
            LookupField(_txtCostCenter, () => ResolveLookupField(_txtCostCenter, CardStore.LoadCostCenters(), useCode: true, fromSearch: true)));
        AddHeaderCell(detailsGrid, 0, 2, Tf(PartyAccountLabelKey(), "Supplier account"),
            LookupField(_txtPartyAccount, () => ResolveAccountField(_txtPartyAccount, fromSearch: true)));
        AddHeaderCell(detailsGrid, 0, 4, Tf("Invoice.GoodsAccount", "Goods account"),
            LookupField(_txtGoodsAccount, () => ResolveAccountField(_txtGoodsAccount, fromSearch: true)));
        AddHeaderCell(detailsGrid, 1, 0, Tf("Invoice.ReceiptNo", "Receipt no."), _txtReceiptNo);
        AddHeaderCell(detailsGrid, 1, 2, Tf("Invoice.Reference", "Reference"), _txtReference);
        AddHeaderCell(detailsGrid, 1, 4, Tf("Invoice.Branch", "Branch"), _txtBranch);
        if (_doc.Kind == InvDocKind.Quotation)
            AddHeaderCell(detailsGrid, 2, 0, Tf("Invoice.ValidTill", "Valid till"), _dtValidTill);
        if (_doc.Kind == InvDocKind.StockTransfer)
            AddHeaderCell(detailsGrid, 2, 4, Tf("Invoice.TargetWarehouse", "Destination Warehouse"), _txtTargetWarehouse);

        _advancedDetails.Header = Tf("Invoice.AdditionalDetails", "Additional details");
        _advancedDetails.Content = new StackPanel
        {
            Children =
            {
                detailsGrid,
                BuildExportSection()
            }
        };

        var panel = new DockPanel { LastChildFill = true };
        var headerStack = new StackPanel();
        headerStack.Children.Add(grid);
        headerStack.Children.Add(_advancedDetails);
        panel.Children.Add(headerStack);
        return panel;
    }

    /// <summary>
    /// Non-target document kinds (stock-in/out, transfers, opening stock,
    /// inventory counts and quotations) retain their existing header layout.
    /// </summary>
    private DockPanel BuildLegacyHeaderPanel()
    {
        static void Size(Control control)
        {
            control.Width = double.NaN;
            control.MinWidth = 60;
            control.HorizontalAlignment = HorizontalAlignment.Stretch;
            control.VerticalContentAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(0);
        }

        foreach (var control in new Control[]
        {
            _cmbPayment, _dtDate, _dtValidTill, _dtDueDate, _txtCurrency,
            _txtEquivalence, _txtTax, _txtReceiptNo, _txtReference, _txtBranch,
            _txtParty, _txtSalesRep, _txtWarehouse, _txtTargetWarehouse,
            _txtCostCenter, _txtPartyAccount, _txtGoodsAccount
        })
            Size(control);

        BuildPaymentCombo();
        var grid = new Grid { Margin = new Thickness(0), Tag = "SharedFormGrid" };
        for (var i = 0; i < 3; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(VisuId.FormLabelWidth) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (var i = 0; i < 7; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddHeaderCell(grid, 0, 0, Tf("Invoice.Date", "Date"), _dtDate);
        AddHeaderCell(grid, 0, 4, Tf("Invoice.AutoNumber", "Auto No."), BuildDocNoField());
        AddHeaderCell(grid, 1, 0, Tf("Invoice.PaymentMethod", "Payment method"), _cmbPayment);
        AddHeaderCell(grid, 1, 2, Tf(PartyNameKey(), "Supplier"), LookupField(_txtParty, OpenPartyPicker));
        AddHeaderCell(grid, 2, 0, Tf("Invoice.Currency", "Currency"), BuildCurrencyField());
        AddHeaderCell(grid, 2, 2, Tf("Invoice.SalesRep", "Sales rep"),
            LookupField(_txtSalesRep, () => ResolveLookupField(_txtSalesRep, CardStore.LoadSalesReps(), useCode: false, fromSearch: true)));
        AddHeaderCell(grid, 2, 4, Tf("Invoice.Warehouse", "Warehouse"),
            LookupField(_txtWarehouse, () => ResolveLookupField(_txtWarehouse, CardStore.LoadWarehouseLookup(), useCode: false, fromSearch: true)));
        AddHeaderCell(grid, 3, 0, Tf("Invoice.Tax", "Tax"), BuildTaxField());
        AddHeaderCell(grid, 3, 2, Tf("Invoice.CostCenter", "Cost center"),
            LookupField(_txtCostCenter, () => ResolveLookupField(_txtCostCenter, CardStore.LoadCostCenters(), useCode: true, fromSearch: true)));
        AddHeaderCell(grid, 3, 4, Tf(PartyAccountLabelKey(), "Supplier account"),
            LookupField(_txtPartyAccount, () => ResolveAccountField(_txtPartyAccount, fromSearch: true)));
        _txtNotes.Height = VisuId.MultilineFieldHeight;
        _txtNotes.AcceptsReturn = true;
        _txtNotes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        AddHeaderCell(grid, 4, 0, Tf("Invoice.Statement", "Statement"), _txtNotes, fieldSpan: 3);
        AddHeaderCell(grid, 4, 4, Tf("Invoice.GoodsAccount", "Goods account"),
            LookupField(_txtGoodsAccount, () => ResolveAccountField(_txtGoodsAccount, fromSearch: true)));
        AddHeaderCell(grid, 5, 0, Tf("Invoice.ReceiptNo", "Receipt no."), _txtReceiptNo);
        AddHeaderCell(grid, 5, 2, Tf("Invoice.Reference", "Reference"), _txtReference);
        AddHeaderCell(grid, 5, 4, Tf("Invoice.Branch", "Branch"), _txtBranch);

        var panel = new DockPanel { LastChildFill = true };
        var headerStack = new StackPanel();
        headerStack.Children.Add(grid);
        panel.Children.Add(headerStack);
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
            // new system: a material line keeps its material tax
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
                    var match = string.IsNullOrWhiteSpace(line.MaterialCode)
                        ? null
                        : TaxSvc.MatchMaterial(line.MaterialCode, _doc.TaxProgramCode, _doc.DocDate);
                    if (match is { Kind: TaxSvc.MaterialMatchKind.Exact })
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
        _cmbTaxSystem.Height = 26;
        _txtTax.Height = 26;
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
        labelBlock.SetResourceReference(FrameworkElement.MarginProperty, "MarginFormLabel");
        Grid.SetRow(labelBlock, row);
        Grid.SetColumn(labelBlock, labelColumn);
        grid.Children.Add(labelBlock);

        ApplyFieldStyle(control);
        control.SetResourceReference(FrameworkElement.MarginProperty, "MarginFormField");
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
            Width = 22,
            MinWidth = 22,
            Height = 22,
            MinHeight = 22,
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
    /// common RecordNavButtonStyle used by record cards and vouchers.
    /// </summary>
    private Grid BuildDocNoField()
    {
        // Six shared navigation buttons and the document number occupy
        // the header's end side; the width accounts for the shared button size.
        var host = new Grid();
        host.SetResourceReference(WidthProperty, "RecordNavigationStripWidth");
        _docNoHost = host;
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Button Nav(string key, int delta)
        {
            var button = new Button
            {
                Tag = key,
                CommandParameter = delta,
                ToolTip = T(key),
                Focusable = true
            };
            button.SetResourceReference(StyleProperty, "RecordNavButtonStyle");
            System.Windows.Automation.AutomationProperties.SetName(button, T(key));
            button.Click += (_, _) => NavigateDocuments(delta);
            _navButtons.Add(button);
            return button;
        }

        var buttons = new[]
        {
            Nav("Common.First", int.MinValue),
            Nav("RecordNavigation.PreviousTen", -10),
            Nav("RecordNavigation.PreviousOne", -1),
            null,
            Nav("RecordNavigation.NextOne", 1),
            Nav("RecordNavigation.NextTen", 10),
            Nav("Common.Last", int.MaxValue)
        };
        for (var i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] is { } button)
            {
                Grid.SetColumn(button, i);
                host.Children.Add(button);
            }
        }
        _txtDocNo.SetResourceReference(WidthProperty, "RecordNumberFieldWidth");
        _txtDocNo.SetResourceReference(MinWidthProperty, "RecordNumberFieldWidth");
        _txtDocNo.SetResourceReference(HeightProperty, "RecordNumberFieldHeight");
        _txtDocNo.SetResourceReference(MinHeightProperty, "RecordNumberFieldHeight");
        _txtDocNo.SetResourceReference(MaxHeightProperty, "RecordNumberFieldHeight");
        _txtDocNo.TextAlignment = TextAlignment.Center;
        ApplyFieldStyle(_txtDocNo);
        Grid.SetColumn(_txtDocNo, 3);
        host.Children.Add(_txtDocNo);
        ApplyDocNoDirection();
        return host;
    }

    /// <summary>
    /// Anchors the invoice-number strip to logical start: physical right
    /// in RTL and physical left in LTR. The child strip inherits the window
    /// direction so a live language switch updates its order and glyphs.
    /// </summary>
    private void ApplyDocNoDirection()
    {
        if (_docNoHost is not null)
        {
            _docNoHost.FlowDirection = FlowDirection;
            FlowAlign.Start(_docNoHost);
        }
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
            var delta = button.CommandParameter is int value ? value : 0;
            button.IsEnabled = IsNavigationButtonEnabled(
                delta, hasPrevious, hasNext, _doc.DocId <= 0);
        }
    }

    internal static bool IsNavigationButtonEnabled(
        int delta, bool hasPrevious, bool hasNext, bool isNewDocument)
        => delta switch
        {
            int.MinValue or -10 or -1 => hasPrevious,
            1 or 10 => hasNext,
            int.MaxValue => isNewDocument ? hasPrevious : hasNext,
            _ => false
        };

    private string CurrentSerialNumber()
        => _doc.DocId > 0
            ? LangDirSv.WesternDigits(_doc.DocNo)
            : _previewDocNo;

    private string CaptureEditState()
        => string.Join("\u001f",
            _txtParty.Text, _txtNotes.Text, _txtReceiptNo.Text,
            _txtReference.Text, _txtBranch.Text, _txtSalesRep.Text,
            _txtCostCenter.Text, _txtPaid.Text,
            string.Join("\u001e", _lines.Select(line =>
                $"{line.MaterialCode}|{line.Description}|{line.QtyText}|{line.UnitPriceText}")));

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
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
        // The three situations come from the payment_methods schedule
        // (Cash/Cheque kinds) plus Credit, the party-ledger situation;
        // tags are exactly the stored payment_method values.
        var selected = (_cmbPayment.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        _cmbPayment.Items.Clear();
        foreach (var situation in CardStore.LoadPaymentSituations())
        {
            _cmbPayment.Items.Add(new ComboBoxItem
            {
                Content = Tf($"Invoice.Payment{situation}", situation),
                Tag = situation
            });
        }
        var idx = _cmbPayment.Items.Cast<ComboBoxItem>()
            .ToList().FindIndex(x => string.Equals(x.Tag?.ToString(), selected, StringComparison.Ordinal));
        _cmbPayment.SelectedIndex = idx >= 0 ? idx : 0;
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
        AddLabeledCell(colDisc, 1, Tf("Invoice.PaymentValue", "Payment amount"), _txtPaymentValue);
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
        return grid;
    }

    private void ConfigureGrid()
    {
        _grid.AutoGenerateColumns = false;
        _grid.SelectionChanged += (_, _) => PublishInfoSelection();
        _grid.CanUserAddRows = false;
        _grid.CanUserResizeRows = false;
        _grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.SelectionUnit = DataGridSelectionUnit.Cell;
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
            _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");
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
        GridEngine.ApplyStandard(_grid, "TableSurfaceBrush", "TableAlternateRowBrush");
        GridEngine.ApplyDocumentAccent(_grid, GetHeaderBrushKey(_doc.Kind));

        _grid.ItemsSource = _lines;
        _grid.Columns.Clear();

        // Six fixed invoice columns: material, first unit, quantity,
        // unit price, calculated line total and line statement.
        _descColumn = TextCol(nameof(LineVm.Description), 180, Tf("Invoice.ColMaterial", "Material"));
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
        _codeColumn = TextCol(nameof(LineVm.MaterialCode), 80, Tf("Invoice.ColCode", "Code"));
        _grid.Columns.Add(_codeColumn);
        _discountColumn = NumericTextCol(nameof(LineVm.DiscountPctText), 60, Tf("Invoice.ColDiscount", "Disc %"));
        _grid.Columns.Add(_discountColumn);
        _taxCodeColumn.Header = Tf("Invoice.ColTaxCode", "Tax system");
        _taxCodeColumn.SelectedValueBinding = new Binding(nameof(LineVm.TaxCode)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
        _taxCodeColumn.SelectedValuePath = nameof(TaxSvc.TaxCodeRec.Code);
        _taxCodeColumn.DisplayMemberPath = nameof(TaxSvc.TaxCodeRec.Name);
        _taxCodeColumn.ItemsSource = _taxCodes;
        _taxCodeColumn.Width = 125;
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
        // Every other optional column starts hidden; the chooser
        // (visibility + placement) reveals them per user.
        _codeColumn.Visibility = Visibility.Visible;
        _discountColumn.Visibility = Visibility.Collapsed;
        _taxCodeColumn.Visibility = TaxSvc.IsEnabled && _taxCodes.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        _taxRateColumn.Visibility = TaxSvc.IsEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        _warehouseColumn.Visibility = Visibility.Collapsed;
        _marginColumn.Visibility = Visibility.Collapsed;
        _barcodeColumn.Visibility = Visibility.Visible;
        _unitFactorColumn.Visibility = Visibility.Visible;

        ApplySavedColumnLayout();
        GridEngine.ApplyFillColumns(_grid, _descColumn);

        _grid.CellEditEnding += OnCellEditEnding;
        _grid.PreparingCellForEdit += AttachMaterialSuggestions;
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
        _grid.ContextMenuOpening += (_, _) => _grid.ContextMenu = BuildInvoiceLineContextMenu();
        _grid.ContextMenu = BuildInvoiceLineContextMenu();
    }

    private sealed record InvoicePriceOption(string Level, string ResourceKey, string Fallback);

    private List<InvoicePriceOption> InvoicePriceOptions()
    {
        var options = new List<InvoicePriceOption>
        {
            new("Sale", "Invoice.PriceSale", "Sale price"),
            new("Cost", "Invoice.PriceCost", "Current cost"),
            new("Work", "Invoice.PriceWork", "Work price"),
            new("Retail", "Invoice.PriceRetail", "Retail price"),
            new("Wholesale", "Invoice.PriceWholesale", "Wholesale price"),
            new("HalfWholesale", "Invoice.PriceHalfWholesale", "Half-wholesale price"),
            new("Special", "Invoice.PriceSpecial", "Special price"),
            new("Distributor", "Invoice.PriceDistributor", "Distributor price"),
            new("Export", "Invoice.PriceExport", "Export price"),
            new("Online", "Invoice.PriceOnline", "Online price"),
            new("Purchase", "Invoice.PricePurchase", "Purchase price"),
            new("LastPurchase", "Invoice.PriceLastPurchase", "Last purchase price")
        };
        if (_doc.IsSalesSide)
            options.Insert(8, new InvoicePriceOption("Customer", "Invoice.PriceCustomer", "Customer price"));
        return options;
    }

    private ContextMenu BuildInvoiceLineContextMenu()
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        MenuItem Add(string key, string fallback, Action action, bool enabled = true)
        {
            var item = new MenuItem
            {
                Header = Tf(key, fallback),
                IsEnabled = enabled,
                Padding = new Thickness(8, 2, 8, 2),
                MinHeight = 21,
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
            Header = Tf("Invoice.CtxPastePrices", "Price"),
            Padding = new Thickness(8, 2, 8, 2),
            MinHeight = 21,
            FontSize = 12,
            IsEnabled = _doc.Status == InvDocStatus.Draft &&
                        _grid.SelectedItem is LineVm &&
                        _lines.Any(x => x.MaterialId is > 0 || !string.IsNullOrWhiteSpace(x.MaterialCode))
        };
        foreach (var option in InvoicePriceOptions())
        {
            var child = new MenuItem
            {
                Header = Tf(option.ResourceKey, option.Fallback),
                Tag = option.Level,
                Padding = new Thickness(8, 2, 8, 2),
                MinHeight = 21,
                FontSize = 12
            };
            child.Click += (_, _) => ApplyInvoicePrice(option.Level, Tf(option.ResourceKey, option.Fallback));
            pastePrices.Items.Add(child);
        }
        menu.Items.Add(pastePrices);
        menu.Items.Add(new Separator { Margin = new Thickness(0, 1, 0, 1) });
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
        var index = _lines.IndexOf(source);
        _lines.Insert(index + 1, copy);
        _grid.SelectedItem = copy;
        _grid.CurrentCell = new DataGridCellInfo(copy, _descColumn);
        RefreshTotals();
    }

    private static bool IsEmptyInvoiceLine(LineVm line)
        => line.MaterialId is null && string.IsNullOrWhiteSpace(line.MaterialCode) &&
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
                Tsv(line.MaterialCode), Tsv(line.Description), Tsv(line.Unit),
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
                    Tf("Invoice.ColCode", "Code"), Tf("Invoice.ColMaterial", "Material"),
                    Tf("Invoice.ColUnit", "Unit"), Tf("Invoice.ColQty", "Qty"),
                    Tf("Invoice.ColUnitPrice", "Unit price"), Tf("Invoice.ColDiscount", "Discount %"),
                    Tf("Invoice.ColTax", "Tax %"), Tf("Invoice.ColNotes", "Notes")
                })
            };
            rows.AddRange(_lines.Select(line => string.Join("\t", new[]
            {
                Tsv(line.MaterialCode), Tsv(line.Description), Tsv(line.Unit),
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
            if (line.MaterialId is not > 0 && string.IsNullOrWhiteSpace(line.MaterialCode))
            {
                missing++;
                continue;
            }
            var price = TaxSvc.ResolveExplicitPrice(
                _doc.PartyCode, line.MaterialId, line.MaterialCode,
                priceLevel, line.Unit, _doc.CurrencyCode,
                _dtDate.SelectedDate ?? _doc.DocDate);
            if (price is not decimal value || value <= 0m)
            {
                missing++;
                continue;
            }
            line.UnitPriceText = CompanyNumberFormat.FormatMoney(value, CultureInfo.CurrentCulture);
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
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private static DataGridCell? FindVisualCell(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is DataGridCell cell) return cell;
            source = VisualTreeHelper.GetParent(source);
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

    private List<OptionalColumn> OptionalColumns() => new()
    {
        new("MaterialCode", _codeColumn, "Invoice.ColCode"),
        new("DiscountPct", _discountColumn, "Invoice.ColDiscount"),
        new("TaxCode", _taxCodeColumn, "Invoice.ColTaxCode"),
        new("TaxRate", _taxRateColumn, "Invoice.ColTax"),
        new("Margin", _marginColumn, "Invoice.ColMargin"),
        new("Warehouse", _warehouseColumn, "Invoice.ColWarehouse"),
        new("Barcode", _barcodeColumn, "Invoice.ColBarcode"),
        new("UnitFactor", _unitFactorColumn, "Invoice.ColUnitFactor"),
    };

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
            opt.Column.Visibility = rec.Visible ? Visibility.Visible : Visibility.Collapsed;
            opt.Column.DisplayIndex = 6 + rec.Order;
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
            Locked = false
        });
        var dialog = new ColChsWin(items) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        var recs = new List<WinPref.ColumnRec>();
        foreach (var (item, idx) in dialog.Result.Select((item, idx) => (item, idx)))
        {
            var opt = optionals.First(o => o.Key == item.Key);
            opt.Column.Visibility = item.Visible ? Visibility.Visible : Visibility.Collapsed;
            opt.Column.DisplayIndex = 6 + idx;
            recs.Add(new WinPref.ColumnRec
            {
                Key = item.Key,
                Visible = item.Visible,
                Order = idx,
                Width = opt.Column.ActualWidth
            });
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
            || line.MaterialId is not > 0)
            return;

        e.Handled = true;
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        PickInvoiceUnit(line);
    }

    private void LoadLineUnitOptions(LineVm line, MatRepo.MatRec? material = null)
    {
        material ??= line.MaterialId is > 0 ? MatRepo.LoadById(line.MaterialId.Value) : null;
        line.UnitOptions.Clear();
        if (material is null)
        {
            if (!string.IsNullOrWhiteSpace(line.Unit))
            {
                var factor = line.MaterialId is > 0
                    ? WarnGate.UnitEquivalent(line.MaterialId.Value, line.Unit)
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

        var currentUnit = line.Unit;
        var currentPrice = ParseDec(line.UnitPriceText, 0);
        var currentFactor = string.IsNullOrWhiteSpace(currentUnit)
            ? 1m
            : WarnGate.UnitEquivalent(material.Id, currentUnit);
        if (currentFactor <= 0) currentFactor = 1m;

        var units = new List<(string? Name, decimal Factor, string? Barcode, MatUnitRow? Row)>();
        foreach (var row in ReadMaterialUnitRows(material))
            units.Add((row.UnitName, row.Factor ?? 0m, row.Barcode, row));

        // Keep legacy columns as a fallback for older cards whose units_json
        // has not been populated yet. JSON rows are added first so their
        // unit-specific factor, barcode and prices remain authoritative.
        units.Add((material.Unit1, material.Unit1Factor, material.Unit1Barcode, null));
        units.Add((material.Unit2, material.Unit2Factor, material.Unit2Barcode, null));
        units.Add((material.Unit3, material.Unit3Factor, material.Unit3Barcode, null));
        units.Add((material.Unit4, material.Unit4Factor, material.Unit4Barcode, null));
        units.Add((material.Unit5, material.Unit5Factor, material.Unit5Barcode, null));

        var preferredUnit = _doc.IsSalesSide ? material.SalesUnit : material.PurchaseUnit;
        if (!string.IsNullOrWhiteSpace(preferredUnit))
            units.Add((preferredUnit, 0m, null, null));
        if (!string.IsNullOrWhiteSpace(material.DefaultUnit))
            units.Add((material.DefaultUnit, 0m, null, null));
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
                : WarnGate.UnitEquivalent(material.Id, name);
            if (factor <= 0) factor = 1m;

            var barcode = source.Barcode?.Trim() ?? string.Empty;
            if (barcode.Length == 0)
                barcode = material.ExtraBarcodes.FirstOrDefault(item =>
                    string.Equals(item.UnitName, name, StringComparison.OrdinalIgnoreCase))?.Barcode ?? string.Empty;
            if (barcode.Length == 0
                && string.Equals(name, material.DefaultUnit, StringComparison.OrdinalIgnoreCase))
                barcode = material.Gtin ?? string.Empty;

            var scaledPrice = currentPrice > 0
                ? currentPrice * factor / currentFactor
                : 0m;
            var specificPrice = FindUnitPrice(material, name, source.Row);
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

        var selected = line.UnitOptions.FirstOrDefault(item =>
            string.Equals(item.Unit, currentUnit, StringComparison.OrdinalIgnoreCase));
        selected ??= line.UnitOptions.FirstOrDefault(item =>
            string.Equals(item.Unit, preferredUnit, StringComparison.OrdinalIgnoreCase));
        selected ??= line.UnitOptions.FirstOrDefault();
        if (selected is not null)
        {
            // A material always enters the invoice with a real unit.
            // Prefer the current unit, then the document-side preferred
            // unit, then the first configured material unit.
            line.Unit = selected.Unit;
            line.PreviousUnit = selected.Unit;
            ApplyUnitMetadata(line, selected);

            // Purchase invoices can use the unit-specific purchase
            // price immediately. Sales pricing remains with the party
            // price resolver, which has customer and contract priority.
            if (!_doc.IsSalesSide && currentPrice <= 0 && selected.Price > 0)
                line.UnitPriceText = CompanyNumberFormat.FormatMoney(selected.Price, CultureInfo.CurrentCulture);
        }
    }

    internal static IReadOnlyList<MatUnitRow> ReadMaterialUnitRows(MatRepo.MatRec material)
    {
        if (string.IsNullOrWhiteSpace(material.UnitsJson))
            return Array.Empty<MatUnitRow>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<MatUnitRow>>(material.UnitsJson)
                ?? new List<MatUnitRow>();
        }
        catch (System.Text.Json.JsonException ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "InvoiceWin.ReadMaterialUnitRows");
            return Array.Empty<MatUnitRow>();
        }
    }

    private decimal FindUnitPrice(MatRepo.MatRec material, string unit, MatUnitRow? unitRow = null)
    {
        var levels = _doc.IsSalesSide
            ? new[] { "Customer", "Sale", "Retail", "Special", "Wholesale", "HalfWholesale", "Distributor", "Export", "Online" }
            : new[] { "Purchase", "LastPurchase" };
        var candidates = material.PriceLines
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

        if (unitRow is null)
            return 0m;
        if (!_doc.IsSalesSide)
            return unitRow.PricePurchase is > 0m ? unitRow.PricePurchase.Value : 0m;

        // The selected-unit sales resolver replaces this display fallback
        // with the party/contract/tier result after selection. Show the
        // material's own unit price here rather than scaling Unit 1's price.
        foreach (var price in new[]
        {
            unitRow.PriceSale,
            unitRow.PriceRetail,
            unitRow.PriceWholesale,
            unitRow.PriceSpecial,
            unitRow.PriceExport,
            unitRow.PriceDistributor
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
        if (line.MaterialId is not > 0)
            return;
        if (line.UnitOptions.Count == 0)
            LoadLineUnitOptions(line);
        if (line.UnitOptions.Count == 0)
            return;

        var picker = new Window
        {
            Title = Tf("Invoice.SelectUnit", "Select material unit"),
            Width = 720,
            MinWidth = 560,
            Height = 390,
            MinHeight = 280,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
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
            HeadersVisibility = DataGridHeadersVisibility.Column,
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
            if (e.Key == Key.Enter)
            {
                Accept();
                e.Handled = true;
            }
        };

        if (picker.ShowDialog() == true && picker.Tag is InvoiceUnitOption selectedUnit)
            ApplyInvoiceUnit(line, selectedUnit);
    }

    private void ApplyInvoiceUnit(LineVm line, InvoiceUnitOption selected)
    {
        var oldUnit = line.Unit;
        var oldFactor = line.MaterialId is > 0 && !string.IsNullOrWhiteSpace(oldUnit)
            ? WarnGate.UnitEquivalent(line.MaterialId.Value, oldUnit)
            : 1m;
        if (oldFactor <= 0) oldFactor = 1m;

        var price = selected.Price;
        if (_doc.IsSalesSide)
        {
            var resolution = TaxSvc.ResolveSalesPrice(
                _doc.PartyCode, line.MaterialId, line.MaterialCode,
                ParseDec(line.QtyText, 1), selected.Unit, _doc.CurrencyCode, _doc.DocDate);
            if (resolution is not null)
            {
                if (resolution.Price > 0)
                    price = resolution.Price;
                line.DiscountPctText = Math.Max(line.ManualDiscountPct, resolution.DiscountPct)
                    .ToString("0.##", CultureInfo.InvariantCulture);
            }
        }
        if (price <= 0 && ParseDec(line.UnitPriceText, 0) > 0)
            price = ParseDec(line.UnitPriceText, 0) * selected.Factor / oldFactor;

        line.Unit = selected.Unit;
        line.PreviousUnit = selected.Unit;
        if (price > 0)
            line.UnitPriceText = CompanyNumberFormat.FormatMoney(price, CultureInfo.CurrentCulture);
        line.TaxCode = selected.TaxCode;
        line.TaxRate = selected.TaxRate;
        ApplyUnitMetadata(line, selected);
        line.NotifyTotals();
        WarnDirty = true;
        RefreshTotals();
    }

    private void AttachMaterialSuggestions(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if ((!ReferenceEquals(e.Column, _descColumn) && !ReferenceEquals(e.Column, _codeColumn))
            || e.EditingElement is not TextBox editor
            || e.Row.Item is not LineVm line)
            return;

        _materialSuggest?.Detach();
        _materialSuggest = new LookupSuggest<MatRepo.MatLookupRec>(
            editor,
            query => Task.Run<IReadOnlyList<MatRepo.MatLookupRec>>(
                () => MatRepo.SearchLookup(query, 8)),
            material => $"{material.Name}  |  {material.Code}",
            selected =>
            {
                var material = MatRepo.LoadById(selected.Id);
                if (material is null)
                    return;
                var match = TaxSvc.MatchMaterial(material.Code, _doc.TaxProgramCode, _doc.DocDate);
                if (match is not null)
                    FillLineFromMatch(line, match, material);
                else
                {
                    line.MaterialId = material.Id;
                    line.MaterialCode = material.Code;
                    line.Description = material.Name;
                    line.LastMaterialText = material.Name;
                    LoadLineUnitOptions(line, material);
                }
                line.NotifyTotals();
                WarnDirty = true;
                RefreshTotals();
            },
            query => ContextSearch.Material(this, query, picked =>
            {
                ApplyPickedMaterials(line, picked);
                editor.Text = ReferenceEquals(e.Column, _descColumn)
                    ? line.Description
                    : line.MaterialCode;
                RefreshTotals();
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
                // Material entry (spec item 3): a commit in the NAME
                // or CODE cell resolves the material first, so the
                // price resolution below sees the linked material.
                if (ReferenceEquals(e.Column, _descColumn))
                    ResolveMaterialEntry(line, line.Description);
                else if (ReferenceEquals(e.Column, _codeColumn))
                    ResolveMaterialEntry(line, line.MaterialCode);

                if (ReferenceEquals(e.Column, _taxCodeColumn) && TaxSvc.IsEnabled)
                {
                    var selectedTax = _taxCodes.FirstOrDefault(x =>
                        string.Equals(x.Code, line.TaxCode, StringComparison.OrdinalIgnoreCase));
                    line.TaxRate = selectedTax?.Rate ?? 0m;
                    line.TaxCalculationMode = selectedTax?.CalculationMode ?? "Exclusive";
                }
                if (ReferenceEquals(e.Column, _discountColumn))
                    line.ManualDiscountPct = ParseDec(line.DiscountPctText, 0);
                if (ReferenceEquals(e.Column, _priceColumn)
                    && decimal.TryParse(line.UnitPriceText, NumberStyles.Any, CultureInfo.CurrentCulture, out var enteredPrice))
                    line.UnitPriceText = CompanyNumberFormat.FormatMoney(enteredPrice, CultureInfo.CurrentCulture);

                // Company file options: price behavior on unit
                // change — scale by the equivalent factor, else
                // restore the default price for the new unit.
                if (ReferenceEquals(e.Column, _unitColumn)
                    && line.MaterialId is > 0
                    && !string.Equals(line.PreviousUnit, line.Unit, StringComparison.OrdinalIgnoreCase))
                {
                    var companyOptions = CoOptSvc.Load();
                    var currentPrice = ParseDec(line.UnitPriceText, 0);
                    if (companyOptions.ScalePriceByFactorOnUnitChange && currentPrice > 0)
                    {
                        var oldEq = WarnGate.UnitEquivalent(line.MaterialId.Value, line.PreviousUnit);
                        var newEq = WarnGate.UnitEquivalent(line.MaterialId.Value, line.Unit);
                        if (oldEq > 0 && newEq > 0)
                            line.UnitPriceText = CompanyNumberFormat.FormatMoney(currentPrice * newEq / oldEq, CultureInfo.CurrentCulture);
                    }
                    else if (companyOptions.RestorePriceOnUnitChange)
                    {
                        // Zeroing lets the sales resolver below refill
                        // for the new unit; the purchase side refills
                        // from the governed price basis here.
                        line.UnitPriceText = "0";
                        if (!_doc.IsSalesSide)
                        {
                            var rematch = TaxSvc.MatchMaterial(
                                line.MaterialCode, _doc.TaxProgramCode, _doc.DocDate);
                            if (rematch is not null && rematch.Price > 0)
                                line.UnitPriceText = CompanyNumberFormat.FormatMoney(
                                    WarnGate.PurchaseDefaultPrice(rematch.Id, rematch.Price), CultureInfo.CurrentCulture);
                        }
                    }
                    line.PreviousUnit = line.Unit;
                }

                // W7a: a sales line whose material was just entered with
                // no price yet is filled from the ONE price resolver
                // (contract hook -> customer price -> price list by
                // party tier -> tier column -> material card); the
                // provenance shows in the status line, and the automatic
                // discount % from discount_rules is applied when higher.
                if (_doc.IsSalesSide && !string.IsNullOrWhiteSpace(line.MaterialCode))
                {
                    line.MaterialId = CardStore.ResolveMaterial(line.MaterialCode)?.Id ?? line.MaterialId;
                    var resolution = TaxSvc.ResolveSalesPrice(
                        _doc.PartyCode, line.MaterialId, line.MaterialCode,
                        ParseDec(line.QtyText, 1), line.Unit, _doc.CurrencyCode, _doc.DocDate);
                    if (resolution is not null)
                    {
                        if (ParseDec(line.UnitPriceText, 0) == 0 && resolution.Price > 0)
                        {
                            line.UnitPriceText = CompanyNumberFormat.FormatMoney(resolution.Price, CultureInfo.CurrentCulture);
                            _lblStatus.Text = Tf("Pricing.Resolved", "Price {0} from {1}")
                                .Replace("{0}", resolution.Price.ToString("0.####", CultureInfo.InvariantCulture))
                                .Replace("{1}", resolution.Source);
                        }
                        var effectiveDiscount = Math.Max(line.ManualDiscountPct, resolution.DiscountPct);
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
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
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

    private void ApplyParty(long? id, string code, string name)
    {
        _doc.PartyId = id;
        _doc.PartyCode = code;
        _doc.PartyName = name;
        _txtParty.Text = name;

        if (_doc.PaymentMethod == InvPaymentMethod.Credit)
            _txtPartyAccount.Text = name;
        PublishInfoSelection();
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
                MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    // ---- Global Information Window provider (INFO_WINDOW_STUDY) ----
    // The current line's material (with the document's party as
    // context, so last-price-to-this-customer resolves); with no line
    // selected, the document's party itself. No projected balance
    // here: invoice lines are mid-edit in mixed units — the
    // projection is a POS-surface behavior (PosWin).

    public InfoRef? CurrentInfoRef
        => _grid.SelectedItem is LineVm line && line.MaterialId is > 0
            ? new InfoRef(InfoKind.Material, Id: line.MaterialId)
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

        _lblStatus.Text = _doc.Status switch
        {
            InvDocStatus.Posted => Tf("Invoice.StatusPosted", "Posted"),
            InvDocStatus.Posting => Tf("Invoice.StatusPosting", "Posting — reconciliation required"),
            InvDocStatus.Cancelled => Tf("Invoice.StatusCancelled", "Cancelled"),
            _ => Tf("Invoice.StatusDraft", "Draft")
        };
        RefreshEInvoiceStatus();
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
        => CompanyNumberFormat.FormatMoney(v, CultureInfo.CurrentCulture);

    /// <summary>
    /// W5 live margin refresh: resolves each line's valuation cost
    /// ONCE per material (cached on the line view-model) through the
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
                var materialId = line.MaterialId ?? CardStore.ResolveMaterial(line.MaterialCode)?.Id;
                if (materialId is > 0 && line.CostMaterialId != materialId)
                {
                    line.MaterialId = materialId;
                    line.CostMaterialId = materialId;
                    line.UnitCost = TaxSvc.GetMaterialCost(materialId);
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
    private async Task PrintPostedInvoiceAndOpenNextAsync(long docId, InvDocKind kind)
    {
        try
        {
            // The posting transaction has already succeeded. Always offer the
            // native print dialog for the posted invoice; cancelling that dialog
            // skips printing but must not keep the posted invoice open or block
            // creation of the next invoice.
            if (EnsureDocPermission("print", "PrintPostedInvoiceAndOpenNextAsync"))
            {
                var posted = InvRepo.Load(docId, kind);
                if (posted is not null && posted.Status == InvDocStatus.Posted)
                {
                    var (design, address) = await DocDesignRepo.ResolveForPrintAsync(kind, CurrentCompanyCode);
                    _ = InvPrn.Print(posted, CurrentCompanyDisplay, design, address);
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.PrintPostedInvoice");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            // Whether printing is disabled, accepted, or cancelled, continue
            // with a fresh invoice. Never reopen or unpost the saved invoice.
            var parent = Owner;
            var next = new InvoiceWin(kind) { Owner = parent };
            next.Loaded += (_, _) => next._txtParty.Focus();
            next.Show();
            Close();
        }
    }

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
                InvPrn.Print(doc, CurrentCompanyDisplay, design, address);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.PrintWithDesignAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task PreviewWithDesignAsync()
    {
        if (!EnsureDocPermission("print", "PreviewWithDesignAsync")) return;
        try
        {
            var doc = CaptureDoc();
            var (design, address) = await DocDesignRepo.ResolveForPrintAsync(doc.Kind, CurrentCompanyCode);
            var setup = (design?.PageSetup ?? PageSetup.Default()).Normalized();
            new PrintPreviewWin(this, Title, doc.DocNo,
                pageSetup => InvPrn.CreatePaginator(doc, CurrentCompanyDisplay, design, address, pageSetup),
                setup).ShowDialog();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.PreviewWithDesignAsync");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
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
        _doc.DocDate = _dtDate.SelectedDate ?? DateTime.Today;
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
        _doc.CurrencyCode = string.IsNullOrWhiteSpace(_txtCurrency.Text)
            ? UsrPref.Load().CurrencyCode
            : _txtCurrency.Text.Trim().ToUpperInvariant();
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
        _doc.Notes = _txtNotes.Text;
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
        _doc.ReceiptNo = _txtReceiptNo.Text.Trim();
        _doc.Reference = _txtReference.Text.Trim();
        _doc.BranchName = _txtBranch.Text.Trim();
        _doc.SalesRepName = _txtSalesRep.Text.Trim();
        _doc.WarehouseName = string.IsNullOrWhiteSpace(_txtWarehouse.Text)
            ? InvDoc.DefaultWarehouseName()
            : _txtWarehouse.Text.Trim();
        _doc.CostCenter = _txtCostCenter.Text.Trim();
        _doc.PartyAccountName = _txtPartyAccount.Text.Trim();
        _doc.GoodsAccountName = string.IsNullOrWhiteSpace(_txtGoodsAccount.Text)
            ? InvDoc.DefaultGoodsAccountName(_doc.Kind)
            : _txtGoodsAccount.Text.Trim();
        _doc.LinesDiscountAmount = ParseDec(_txtLinesDiscount.Text, 0);
        _doc.LinesExtraAmount = ParseDec(_txtLinesExtra.Text, 0);
        _doc.PaidAmount = ParseDec(_txtPaid.Text, 0);
        // Blank schedule rows (the trailing next-line row) never persist.
        _doc.Lines = _lines.Where(l => !IsEmptyInvoiceLine(l)).Select(l =>
            {
                var line = l.ToLine();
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
        // lines used to persist as free text with MaterialId/WarehouseId null.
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
            // material/warehouse the user no longer sees.
            line.MaterialId = string.IsNullOrWhiteSpace(line.MaterialCode)
                ? line.MaterialId
                : CardStore.ResolveMaterial(line.MaterialCode)?.Id;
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
        if (_doc.PaymentMethod == InvPaymentMethod.Credit && _doc.PartyId is > 0)
            _doc.PartyAccountName = _doc.PartyName;
        else if (_doc.PaymentMethod == InvPaymentMethod.Cash
            && (string.IsNullOrWhiteSpace(_doc.PartyAccountName)
                || string.Equals(_doc.PartyAccountName, "Cash Account", StringComparison.OrdinalIgnoreCase)))
            _doc.PartyAccountName = InvDoc.DefaultCashAccountName();
        else if (_doc.PaymentMethod == InvPaymentMethod.Checks
            && (string.IsNullOrWhiteSpace(_doc.PartyAccountName)
                || string.Equals(_doc.PartyAccountName, "Bank Account", StringComparison.OrdinalIgnoreCase)))
            _doc.PartyAccountName = InvDoc.DefaultBankAccountName();
        _doc.GoodsAccountName = string.IsNullOrWhiteSpace(doc.GoodsAccountName)
            ? InvDoc.DefaultGoodsAccountName(doc.Kind)
            : doc.GoodsAccountName;
        _doc.LinesDiscountAmount = doc.LinesDiscountAmount;
        _doc.LinesExtraAmount = doc.LinesExtraAmount;
        _doc.PaidAmount = doc.PaidAmount;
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
        _txtSalesRep.Text = doc.SalesRepName;
        _txtWarehouse.Text = _doc.WarehouseName;
        _txtTargetWarehouse.Text = doc.TargetWarehouseName;
        _txtCostCenter.Text = doc.CostCenter;
        _txtPartyAccount.Text = doc.PartyAccountName;
        _txtGoodsAccount.Text = _doc.GoodsAccountName;
        ApplyAccountGate();
        _txtLinesDiscount.Text = FormatAmt(doc.LinesDiscountAmount);
        _txtLinesExtra.Text = FormatAmt(doc.LinesExtraAmount);
        _txtPaid.Text = FormatAmt(doc.PaidAmount);

        _syncingPayment = true;
        try
        {
            var tag = doc.PaymentMethod switch
            {
                InvPaymentMethod.Credit => "Credit",
                InvPaymentMethod.Checks => "Checks",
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
        foreach (var line in _lines.Where(item => item.MaterialId is > 0))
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

        var locked = _forceReadOnly || doc.Status is InvDocStatus.Posted or InvDocStatus.Posting or InvDocStatus.Cancelled;
        _btnSave.IsEnabled = !locked;
        _btnReverse.IsEnabled = locked && doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn or InvDocKind.PosSale;
        if (_btnReverse.IsEnabled)
        {
            try { _btnReverse.IsEnabled = !InvRepo.HasCompletedReversal(doc.DocId, doc.Kind); }
            catch (Exception exL743) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL743, "InvoiceWin.ApplyDoc"); _btnReverse.IsEnabled = false; }
        }
        _btnDelete.IsEnabled = !_forceReadOnly && _allowDelete && doc.DocId > 0;
        _btnPost.IsEnabled = !locked;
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
        if (_forceReadOnly)
            ApplyReadOnlyPresentation();
        WarnDirty = false;
        _editSnapshot = CaptureEditState();
        RefreshNavButtons();
        RefreshTotals();
    }

    private void ApplyReadOnlyPresentation()
    {
        void LockInputs(DependencyObject? parent)
        {
            if (parent is null) return;
            if (parent is DataGrid grid)
            {
                grid.IsReadOnly = true;
                grid.IsEnabled = true;
            }
            else if (parent is TextBox textBox)
            {
                textBox.IsReadOnly = true;
                textBox.IsEnabled = true;
            }
            else if (parent is Button button)
            {
                button.IsEnabled = ReferenceEquals(button, _btnPrint) || ReferenceEquals(button, _btnPreview) || ReferenceEquals(button, _btnPdf);
            }
            else if (parent is ComboBox or DatePicker or CheckBox)
            {
                if (parent is Control control) control.IsEnabled = false;
            }

            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>().ToList())
                LockInputs(child);
        }

        LockInputs(Content as DependencyObject);
        _btnSave.IsEnabled = false;
        _btnPost.IsEnabled = false;
        _btnReverse.IsEnabled = false;
        _btnDelete.IsEnabled = false;
        _btnPrint.IsEnabled = true;
        _btnPreview.IsEnabled = true;
        _btnPdf.IsEnabled = true;
        _btnCollect.IsEnabled = false;
        _btnAddLine.IsEnabled = false;
        _btnRemoveLine.IsEnabled = false;
        _btnFindMaterial.IsEnabled = false;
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
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
        MessageBox.Show(this, body, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
        _btnInstallments.IsEnabled = posted
            && _doc.DocId > 0
            && (_doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PosSale)
            && _doc.PartyId is > 0
            && _doc.RemainingAmount > 0.005m;
    }

    private async Task OpenPurchaseAttachmentsAsync()
    {
        if (_doc.Kind is not (InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn or InvDocKind.SalesInvoice) || LoadedDocumentId is not long documentId)
        {
            MessageBox.Show(this, T("OrderDoc.SaveFirst"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (AppHost.PurchaseAttachments is null || AppHost.JournalStore is null)
        {
            MessageBox.Show(this, T("PurchaseAttachments.MissingService"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var companyId = await AppHost.JournalStore.ResolveCompanyIdAsync(CurrentCompanyCode);
            // W23: sales invoices use the generalized SALDOC owner on the
            // same attachment store/window (migration 098); purchase kinds
            // keep the legacy purchase-document path.
            if (_doc.Kind == InvDocKind.SalesInvoice)
                new PurchaseAttachmentsWin(companyId, ShouTech.Domain.Entities.AttachmentOwnerKind.SalesDocument,
                    documentId.ToString(CultureInfo.InvariantCulture), CurrentUserId) { Owner = this }.ShowDialog();
            else
                new PurchaseAttachmentsWin(companyId, documentId, CurrentUserId) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenInstallments()
    {
        if (_doc.Status != InvDocStatus.Posted
            || _doc.DocId <= 0
            || _doc.Kind is not (InvDocKind.SalesInvoice or InvDocKind.PosSale))
        {
            ShowWarn("Invoice.VoucherRequiresPost");
            return;
        }

        try
        {
            var window = AppHost.ResolveCompanyService<InstallmentsWin>();
            window.PrepareFromInvoice(_doc);
            window.Owner = this;
            window.Show();
            window.Activate();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.OpenInstallments");
            MessageBox.Show(this, ex.Message, Tf("Common.Error", "Error"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(this,
                Tf("Invoice.VoucherOpenFailed", "Could not open the journal voucher.") + " " + ex.Message,
                Tf("Common.Error", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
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
            MessageBox.Show(this,
                Tf("Invoice.OriginalOpenFailed", "Could not open the original invoice.") + " " + ex.Message,
                Tf("Common.Error", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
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
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
    private string GenericPermissionFor(string action)
    {
        if (_posOrigin)
        {
            return action switch
            {
                "create" => PermCat.Pos.InvoiceCreate,
                "update" => PermCat.Documents.PosUpdate,
                "post" => PermCat.Pos.InvoiceCreate,
                "delete" => PermCat.Pos.InvoiceDelete,
                "reverse" => PermCat.Documents.PosUpdate,
                _ => PermCat.Pos.ReportsView
            };
        }

        return _doc.Kind switch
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
        InvDocKind.PosSale => action switch
        {
            "create" => PermCat.Pos.InvoiceCreate,
            "update" => PermCat.Documents.PosUpdate,
            "post" => PermCat.Pos.InvoiceCreate,
            "delete" => PermCat.Pos.InvoiceDelete,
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
            "delete" => PermCat.Inventory.StockAdjust,
            _ => PermCat.Inventory.StockView
        },
        InvDocKind.InventoryCount => action switch
        {
            "create" => PermCat.Inventory.StockCount,
            "update" => PermCat.Inventory.StockCount,
            "post" => PermCat.Inventory.StockAdjust,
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
    }

    private string? PermissionDocKindCode =>
        _posOrigin ? "POS" : DocKindCodeOf(_doc.Kind);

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
        var docCode = PermissionDocKindCode;
        bool allowed;
        if (action == "reverse")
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
        MessageBox.Show(this, T("Invoice.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>View gate: opening a document requires the DOC
    /// VIEW right for its kind or the generic family view key.</summary>
    private void OnViewGateLoaded(object sender, RoutedEventArgs e)
    {
        var generic = GenericPermissionFor("view");
        var docCode = PermissionDocKindCode;
        var allowed = docCode is null
            ? AppHost.Permissions.Has(generic)
            : AppHost.Permissions.HasDoc(PermCat.Documents.Key(docCode, "VIEW"), generic);
        if (allowed)
            return;
        var denied = new UnauthorizedAccessException($"Permission {generic} is required to open this document.");
        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, denied, "InvoiceWin.ViewGate");
        MessageBox.Show(this, T("Invoice.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        Close();
    }

    /// <summary>DOC.FIELDS probe: margin figures (the sensitive
    /// cost-derived fields) show only with the FIELDS right for this
    /// document kind or its generic family view.</summary>
    private bool HasFieldsPermission()
    {
        var docCode = PermissionDocKindCode;
        if (docCode is null) return true;
        var generic = _posOrigin
            ? PermCat.Pos.ReportsView
            : _doc.Kind == InvDocKind.Quotation ? PermCat.Sales.QuotationView : PermCat.Sales.InvoiceView;
        return AppHost.Permissions.HasDoc(PermCat.Documents.Key(docCode, "FIELDS"), generic);
    }

    /// <summary>DOC.ACCOUNT gate: the party/goods account fields are
    /// editable only with the ACCOUNT right for this document kind
    /// (generic fallback: the family update key). Reapplied wherever
    /// the fields are (re)initialized.</summary>
    private void ApplyAccountGate()
    {
        var docCode = PermissionDocKindCode;
        if (docCode is null) return;
        var generic = _posOrigin
            ? PermCat.Documents.PosUpdate
            : _doc.Kind switch
            {
                InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn => PermCat.Purchasing.InvoiceUpdate,
                InvDocKind.PosSale => PermCat.Documents.PosUpdate,
                InvDocKind.StockIn or InvDocKind.StockOut or InvDocKind.StockTransfer
                    or InvDocKind.OpeningStock or InvDocKind.InventoryCount => PermCat.Inventory.StockAdjust,
                _ => PermCat.Sales.InvoiceUpdate
            };
        var allowed = AppHost.Permissions.HasDoc(PermCat.Documents.Key(docCode, "ACCOUNT"), generic);
        _txtPartyAccount.IsEnabled = allowed;
        _txtPartyAccount.IsReadOnly = _doc.PaymentMethod == InvPaymentMethod.Credit;
        _txtGoodsAccount.IsEnabled = allowed;
    }

    /// <summary>
    /// Phase 09 (W7b) commission generation for the NATIVE posting path:
    /// InvRepo is application code with no service-level post-posting
    /// event, so the window — which already calls services after a
    /// successful post — is the least invasive seam. Sales invoices
    /// generate Sales/Profit entries; sales returns generate the
    /// negative adjustments. FAIL-SOFT by design: generation runs after
    /// the post has committed, catches everything, and reports through
    /// the error catalog — a commission failure never breaks posting.
    /// Generation is idempotent, so a repost/retry cannot double-pay.
    /// </summary>
    private static async void GenerateCommissionsFailSoft(long docId, InvDocKind kind)
    {
        try
        {
            var service = AppHost.Commissions;
            if (service is null) return;
            var user = AppState.CurrentUser?.Username ?? Environment.UserName;
            if (kind == InvDocKind.SalesInvoice)
                await service.GenerateForInvoiceAsync(CurrentCompanyCode, docId, user);
            else if (kind == InvDocKind.SalesReturn)
                await service.GenerateForReturnAsync(CurrentCompanyCode, docId, user);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.GenerateCommissionsFailSoft");
        }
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
            InvRepo.SaveDraft(doc);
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
            RefreshTotals();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.SaveDraft");
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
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
        // Posting a never-saved document saves it first (below), so the
        // create right is required for that path as well.
        if (_doc.DocId <= 0 && !EnsureDocPermission("create", "PostDoc")) return;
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
            if (doc.DocId <= 0) InvRepo.SaveDraft(doc);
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
            InvRepo.Post(doc.DocId, doc.Kind, AppState.CurrentUser?.Username ?? Environment.UserName, captures, creditOverride: creditOverride);
            doc.Status = InvDocStatus.Posted;
            GenerateCommissionsFailSoft(doc.DocId, doc.Kind);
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
            _ = PrintPostedInvoiceAndOpenNextAsync(doc.DocId, doc.Kind);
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
            MessageBox.Show(this, body, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show(this, $"{Tf(key, ex.Message)}\n[{ex.ErrorCode}]", T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.PostDoc");
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ReverseCurrentDocument()
    {
        if (_doc.DocId <= 0) return;
        if (!EnsureDocPermission("reverse", "ReverseCurrentDocument")) return;
        if (!_doc.IsSalesSide)
        {
            var permission = _doc.Kind == InvDocKind.PurchaseReturn
                ? PermCat.Purchasing.ReturnPost
                : PermCat.Purchasing.InvoicePost;
            if (!AppHost.Permissions.Require(permission, "PURCHASE", _doc.KindCode, _doc.DocId, _doc.DocNo))
                return;
        }
        if (!AskConfirm("Invoice.ConfirmReverse")) return;
        try
        {
            var reason = Tf("Invoice.ReverseReason", "User requested reversal from invoice window");
            InvRepo.ReversePostedInvoice(
                _doc.DocId,
                _doc.Kind,
                reason,
                AppState.CurrentUser?.Username ?? Environment.UserName);
            ShowInfo("Invoice.Reversed");
            _btnReverse.IsEnabled = false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.ReverseCurrentDocument");
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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
            MessageBox.Show(this, $"{info.Message} (Error {info.Code})", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "InvoiceWin.DeleteCurrentDocument");
            MessageBox.Show(this, ex.Message, T("Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ------------------------------------------------------------------
    // Material entry (owner grid spec item 3): typing a code, a
    // barcode, an exact name, or PART of a name in the NAME or CODE
    // cell resolves the material immediately when the match is
    // unambiguous (TaxSvc.MatchMaterial) and fills the line (default
    // unit, tax rate; price via the sales resolver below / the card
    // price on the purchase side). No match — or several — opens the
    // material directory as the search window, pre-filtered with the
    // typed text. The Find Material button runs the same search.
    // ------------------------------------------------------------------

    private void QuickSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        var text = _txtQuickSearch.Text.Trim();
        if (text.Length == 0)
            return;
        // Same entry pipeline as typing in the grid (spec item 3):
        // a unique/partial match fills the new line at once; no
        // match opens the material directory search.
        var line = new LineVm
        {
            TaxCode = _doc.TaxCode ?? string.Empty,
            TaxRate = _doc.DefaultTaxRate,
            TaxCalculationMode = _taxCodes.FirstOrDefault(x =>
                string.Equals(x.Code, _doc.TaxCode, StringComparison.OrdinalIgnoreCase))?.CalculationMode ?? "Exclusive",
            WarehouseName = _txtWarehouse.Text.Trim()
        };
        _lines.Add(line);
        ResolveMaterialEntry(line, text);
        if (line.MaterialId is > 0)
        {
            _txtQuickSearch.Clear();
            _grid.SelectedItem = line;
            RefreshTotals();
        }
    }

    private void OpenCollect()
    {
        // Receipt + allocation for this invoice live in PayRecWin
        // (the canonical receipts path); Collect opens it in
        // context instead of duplicating an allocation surface.
        var win = new PayRecWin(_doc.DocId > 0 ? _doc.DocId : null) { Owner = this };
        win.ShowDialog();
    }

    private void ResolveMaterialEntry(LineVm line, string? typedText)
    {
        var text = typedText?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return;
        if (string.Equals(text, line.LastMaterialText, StringComparison.Ordinal))
            return;
        line.LastMaterialText = text;

        // Composite scale labels (§3.4): a weighed label resolves by
        // its extracted material code, and the embedded weight fills
        // the line quantity — the same pre-pass the POS scan box runs.
        var (scanCode, scanQty, embeddedTotal) = TaxSvc.ParseScan(text);
        var match = TaxSvc.MatchMaterial(scanCode, _doc.TaxProgramCode, _doc.DocDate);
        if (match is { Kind: TaxSvc.MaterialMatchKind.Exact or TaxSvc.MaterialMatchKind.UniquePartial })
        {
            if (match.Id != line.MaterialId)
                FillLineFromMatch(line, match);
            if (scanQty is decimal weighedQty)
                line.QtyText = weighedQty.ToString("0.####", CultureInfo.InvariantCulture);
            RefreshResolvedMaterialLine(line, moveToQuantity: false);
            if (embeddedTotal is decimal printedTotal)
                line.UnitPriceText = printedTotal.ToString("0.####", CultureInfo.InvariantCulture);
            return;
        }

        // Commit the edited cell before opening a modal search window.
        // The picker must return a material record, which is then applied
        // directly to the same line object captured from the invoice row.
        var picked = SerWin.PickMaterials(this, scanQty is not null ? scanCode : text);
        if (picked.Count > 0)
        {
            ApplyPickedMaterials(line, picked);
            if (scanQty is decimal pickedQty)
                line.QtyText = pickedQty.ToString("0.####", CultureInfo.InvariantCulture);
            RefreshResolvedMaterialLine(line, moveToQuantity: true);
            _txtQuickSearch.Clear();
        }
        else if (line.MaterialId is not > 0)
        {
            _lblStatus.Text = Tf("Invoice.MaterialNotMatched", "Material not matched: {0}", text);
        }
    }

    private void ApplyPickedMaterials(LineVm target, IReadOnlyList<MatRepo.MatRec> picked)
    {
        if (picked.Count == 0 || !_lines.Contains(target))
            return;

        var insertAt = _lines.IndexOf(target);
        ApplyPickedMaterial(target, picked[0]);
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
            ApplyPickedMaterial(line, picked[i]);
            line.NotifyTotals();
            _lines.Insert(++insertAt, line);
        }

        _grid.Items.Refresh();
        _grid.SelectedItem = target;
        _grid.ScrollIntoView(target);
    }

    private void ApplyPickedMaterial(LineVm line, MatRepo.MatRec picked)
    {
        // Apply the selected directory record first. This keeps the
        // invoice linked even when tax matching has no active tax record.
        line.MaterialId = picked.Id;
        line.MaterialCode = picked.Code;
        line.Description = picked.Name;
        line.LastMaterialText = picked.Name;

        var material = MatRepo.LoadById(picked.Id) ?? picked;
        var match = TaxSvc.MatchMaterial(picked.Code, _doc.TaxProgramCode, _doc.DocDate);
        if (match is not null)
            FillLineFromMatch(line, match, material);
        else
            LoadLineUnitOptions(line, material);
    }

    private void RefreshResolvedMaterialLine(LineVm line, bool moveToQuantity)
    {
        line.NotifyTotals();
        _grid.Items.Refresh();
        if (!_lines.Contains(line))
            return;

        _grid.SelectedItem = line;
        _grid.ScrollIntoView(line);
        if (moveToQuantity && _qtyColumn is not null)
        {
            _grid.CurrentCell = new DataGridCellInfo(line, _qtyColumn);
            _grid.BeginEdit();
        }
    }

    private void ApplyPick(LineVm line, MatDirListItem pick)
    {
        var match = TaxSvc.MatchMaterial(pick.Code, _doc.TaxProgramCode, _doc.DocDate);
        if (match is { Kind: TaxSvc.MaterialMatchKind.Exact })
        {
            FillLineFromMatch(line, match);
            return;
        }
        line.MaterialId = pick.Id;
        line.MaterialCode = pick.Code;
        line.Description = pick.DisplayName;
        line.LastMaterialText = pick.DisplayName;
        LoadLineUnitOptions(line, MatRepo.LoadById(pick.Id));
    }

    private void FillLineFromMatch(LineVm line, TaxSvc.MaterialMatch match, MatRepo.MatRec? material = null)
    {
        line.MaterialId = match.Id;
        line.MaterialCode = match.Code;
        line.Description = match.Name;
        line.LastMaterialText = match.Name;
        if (!string.IsNullOrWhiteSpace(match.Unit))
        {
            line.Unit = match.Unit;
            line.PreviousUnit = match.Unit;
        }
        if (TaxSvc.IsEnabled)
        {
            // The match tax was resolved inside this document's tax
            // system (material code, else matching rate, else the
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
        if (!_doc.IsSalesSide && ParseDec(line.UnitPriceText, 0) == 0 && match.Price > 0)
            line.UnitPriceText = CompanyNumberFormat.FormatMoney(
                WarnGate.PurchaseDefaultPrice(match.Id, match.Price), CultureInfo.CurrentCulture);
        LoadLineUnitOptions(line, material);
    }

    private void PickMaterial()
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

            var picked = SerWin.PickMaterials(this, line.Description);
            if (picked.Count > 0)
            {
                ApplyPickedMaterials(line, picked);
                RefreshResolvedMaterialLine(line, moveToQuantity: true);
            }
            _grid.Focus();
        }
        catch (Exception exL922)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL922, "InvoiceWin.PickMaterial");
        }
    }

    private string PartyNameKey() => _doc.IsSalesSide ? "Invoice.CustomerName" : "Invoice.SupplierName";
    private string PartyAccountLabelKey() => _doc.IsSalesSide ? "Invoice.CustomerAccount" : "Invoice.SupplierAccount";

    private static string GetHeaderBrushKey(InvDocKind kind) => kind switch
    {
        InvDocKind.PurchaseInvoice => "GridAccentPurchaseBrush",
        InvDocKind.PurchaseReturn => "GridAccentPurchaseReturnBrush",
        InvDocKind.SalesInvoice => "GridAccentSalesBrush",
        InvDocKind.SalesReturn => "GridAccentSalesReturnBrush",
        InvDocKind.PosSale => "GridAccentPosBrush",
        InvDocKind.Quotation => "GridAccentQuotationBrush",
        InvDocKind.StockIn or InvDocKind.StockOut or InvDocKind.StockTransfer
            or InvDocKind.OpeningStock or InvDocKind.InventoryCount => "GridAccentInventoryBrush",
        _ => "GridAccentInventoryBrush"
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

        foreach (var btn in new[] { _btnSave, _btnPost, _btnReverse, _btnPrint, _btnPreview, _btnPdf, _btnCollect, _btnAddLine, _btnRemoveLine, _btnFindMaterial, _btnVoucher, _btnOriginal, _btnAttachments, _btnColumns, _btnEinv })
        {
            if (btn.Tag is string key)
                btn.Content = Tf(key, btn.Content?.ToString());
        }

        _btnVoucher.Content = Tf("Invoice.Voucher", "Voucher");
        _btnOriginal.Content = Tf("Invoice.Original", "Original");

        foreach (var button in _navButtons)
        {
            var key = button.Tag as string ?? "RecordNavigation.Title";
            var navDelta = button.CommandParameter is int value ? value : 0;
            button.ToolTip = T(key);
            System.Windows.Automation.AutomationProperties.SetName(button, T(key));
            if (button.Content is System.Windows.Shapes.Path path)
            {
                var pointRight = (navDelta < 0) == (FlowDirection == FlowDirection.RightToLeft);
                path.RenderTransformOrigin = new Point(0.5, 0.5);
                path.RenderTransform = pointRight ? Transform.Identity : new ScaleTransform(-1, 1);
            }
        }

        // Rebuild payment combo captions without losing selection
        var payIdx = _cmbPayment.SelectedIndex;
        BuildPaymentCombo();
        if (payIdx >= 0 && payIdx < _cmbPayment.Items.Count)
            _cmbPayment.SelectedIndex = payIdx;

        // Headers are rewritten by column IDENTITY, never by index:
        // the chooser changes DisplayIndex, so index-based header
        // assignment would mislabel columns after a reorder.
        _descColumn.Header = Tf("Invoice.ColMaterial", "Material");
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
        _grid.ContextMenu = BuildInvoiceLineContextMenu();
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
        public string PriceText => CompanyNumberFormat.FormatMoney(Price, CultureInfo.CurrentCulture);
        public string TaxRateText => TaxRate.ToString("0.##", CultureInfo.CurrentCulture);
    }

    // ---- Line view-model ----
    private sealed class LineVm : INotifyPropertyChanged
    {
        private string _materialCode = string.Empty;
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
        public long? MaterialId { get; set; }

        /// <summary>UI state only (never persisted): the unit
        /// before the latest edit, for unit-change price rules.</summary>
        public string PreviousUnit { get; set; } = string.Empty;

        /// <summary>UI state only (never persisted): the last typed
        /// material text the entry matcher already processed for this
        /// line, so tabbing through a cell does not re-run the match
        /// or re-open the search for the same text.</summary>
        public string? LastMaterialText { get; set; }
        public int? WarehouseId { get; set; }
        public string MaterialCode { get => _materialCode; set { _materialCode = value; OnPropertyChanged(); } }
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
        public string BarcodeText { get => _barcodeText; set { _barcodeText = value ?? string.Empty; OnPropertyChanged(); } }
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
                return CompanyNumberFormat.FormatMoney(line.LineTotal, CultureInfo.CurrentCulture);
            }
        }

        // ---- Live margin (W5) ----
        /// <summary>Current valuation cost per base unit, resolved
        /// through TaxSvc.GetMaterialCost; null = unavailable.</summary>
        public decimal? UnitCost { get; set; }
        /// <summary>The material the cached <see cref="UnitCost"/>
        /// belongs to; a different material re-resolves the cost.</summary>
        public long? CostMaterialId { get; set; }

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
            MaterialId = MaterialId,
            MaterialCode = MaterialCode,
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
            Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim()
        };

        public static LineVm FromLine(InvLine line) => new()
        {
            MaterialId = line.MaterialId,
            MaterialCode = line.MaterialCode,
            Description = line.Description,
            Unit = line.Unit,
            QtyText = line.Qty.ToString("0.###", CultureInfo.InvariantCulture),
            UnitPriceText = CompanyNumberFormat.FormatMoney(line.UnitPrice, CultureInfo.CurrentCulture),
            DiscountPctText = line.DiscountPct.ToString("0.##", CultureInfo.InvariantCulture),
            ManualDiscountPct = line.DiscountPct,
            TaxCode = line.TaxCode,
            TaxCalculationMode = line.TaxCalculationMode,
            TaxRateText = line.TaxRate.ToString("0.##", CultureInfo.InvariantCulture),
            WarehouseId = line.WarehouseId,
            WarehouseName = line.WarehouseName,
            ReturnCondition = line.ReturnCondition,
            ReturnReasonCode = line.ReturnReasonCode,
            Notes = line.Notes ?? string.Empty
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
