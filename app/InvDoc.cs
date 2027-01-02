using System;
using System.Collections.Generic;
using System.Linq;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Reporting.Invoices;

/// <summary>Commercial document kinds used across sales and purchases.</summary>
public enum InvDocKind
{
    SalesInvoice = 0,
    SalesReturn = 1,
    PosSale = 2,
    PurchaseInvoice = 10,
    PurchaseReturn = 11,
    StockIn = 20,
    StockOut = 21,
    StockTransfer = 22,
    OpeningStock = 23,
    InventoryCount = 24,
    Quotation = 30
}

/// <summary>Lifecycle of a commercial document.</summary>
public enum InvDocStatus
{
    Draft = 0,
    Posted = 1,
    Cancelled = 2,
    // A dedicated stock engine has claimed the document but has not yet
    // finalized its posting state. This must never be treated as editable Draft.
    Posting = 3
}

/// <summary>
/// Payment method on commercial invoices (Phoenix-style behaviour).
/// </summary>
public enum InvPaymentMethod
{
    /// <summary>Cash - party account defaults to cash box.</summary>
    Cash = 0,
    /// <summary>Credit - party account cleared until party is chosen, then follows party AR/AP account.</summary>
    Credit = 1,
    /// <summary>Legacy cheque settlement retained for existing documents.</summary>
    Checks = 2,
    /// <summary>Card - bank card networks (K-Net, Visa, ...); settles through the bank.</summary>
    Card = 3,
    /// <summary>Bank transfer or bank settlement; party account defaults to a bank ledger.</summary>
    Bank = 4
}

/// <summary>One line on a commercial invoice / return.</summary>
public sealed class InvLine
{
    public int LineNo { get; set; }
    public long? ItemId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountPct { get; set; }
    public string TaxCode { get; set; } = string.Empty;
    public string TaxCalculationMode { get; set; } = "Exclusive";
    public decimal TaxRate { get; set; }
    public int? WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;

    /// <summary>Free-text note for this line (migration 120); shown
    /// in InvoiceWin as an optional grid column. Persisted in the
    /// line table's notes column.</summary>
    public string? Notes { get; set; }

    /// <summary>Audit line mark colour key (migration 201,
    /// Man 2026-12-24): yellow/green/red/blue/orange/purple or
    /// null. Set from the row-number cell right-click; persists
    /// on the stored line, posted documents included.</summary>
    public string? MarkColor { get; set; }

    // ---- Sales-return routing (W6, migration 100) ----------------------
    /// <summary>Condition the returned goods are in: Good (back to
    /// available stock), Quarantine (into the quarantine warehouse) or
    /// Damaged (never returns to stock; no cost reversal posts).
    /// Meaningful on SalesReturn lines only; persisted in
    /// sales_document_lines.return_condition.</summary>
    public string ReturnCondition { get; set; } = "Good";
    /// <summary>Optional per-line return-reason override (a code from
    /// srt_return_reasons); null/empty = the header reason applies.
    /// Persisted in sales_document_lines.return_reason_code.</summary>
    public string? ReturnReasonCode { get; set; }

    // ---- Batch/serial capture (Phase B 054) ---------------------------
    // Captured at posting time by the batch/serial picker (quantities in
    // the line's chosen unit for batches — StkPost restates them per
    // base unit exactly like the line quantity; serials are per unit and
    // unit-independent). Transient by design: the persisted record of a
    // posting is stock_movement_allocations, written by the engine.
    public List<ShouTech.Infrastructure.BatchAllocationRequest> BatchAllocations { get; set; } = new();
    public List<ShouTech.Infrastructure.SerialSelection> Serials { get; set; } = new();
    /// <summary>Holder of the INV.BATCH.EXPIREDOVERRIDE permission
    /// confirmed the expired-batch override for this line at capture.</summary>
    public bool AllowExpiredBatchIssue { get; set; }

    private decimal DiscountedEnteredAmount
    {
        get
        {
            var gross = Qty * UnitPrice;
            var discount = gross * (DiscountPct / 100m);
            return decimal.Round(gross - discount, 4, MidpointRounding.AwayFromZero);
        }
    }

    public decimal LineSubtotal
    {
        get
        {
            var enteredAmount = DiscountedEnteredAmount;
            if (!string.Equals(TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase) || TaxRate <= 0m)
                return enteredAmount;

            var divisor = 1m + (TaxRate / 100m);
            return decimal.Round(enteredAmount / divisor, 4, MidpointRounding.AwayFromZero);
        }
    }

    public decimal LineTax
    {
        get
        {
            var enteredAmount = DiscountedEnteredAmount;
            if (TaxRate <= 0m) return 0m;
            if (string.Equals(TaxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase))
                return decimal.Round(enteredAmount - LineSubtotal, 4, MidpointRounding.AwayFromZero);
            return decimal.Round(LineSubtotal * (TaxRate / 100m), 4, MidpointRounding.AwayFromZero);
        }
    }

    public decimal LineTotal => LineSubtotal + LineTax;
}

/// <summary>Batch/serial capture for one document line, keyed by line
/// number into <see cref="InvRepo"/> posting: what the picker collected
/// at posting time (Phase B 054).</summary>
public sealed record LineBatchSerialCapture(
    List<ShouTech.Infrastructure.BatchAllocationRequest> Batches,
    List<ShouTech.Infrastructure.SerialSelection> Serials,
    bool AllowExpiredBatchIssue);

/// <summary>One POS tender's GL leg (migration 136, transient):
/// the settlement account and gross amount, plus the commission
/// account/amount when the payment method charges commission.
/// TenderType distinguishes Cash/Card/OnAccount/Points legs.</summary>
public sealed record PosGlLeg(
    string TenderType,
    string AccountCode,
    decimal Amount,
    string? CommissionAccountCode,
    decimal CommissionAmount);

/// <summary>One payment-method allocation on a commercial invoice
/// (migration 189, owner direction 2026-12-17): the part of the
/// invoice total settled through one payment_methods row — cash,
/// K-Net, Visa, cheque, bank transfer, or CREDIT (the on-account
/// remainder that stays on the party ledger). Allocations, when
/// present, must settle the invoice total EXACTLY (credit included);
/// PaidAmount is then the collected (non-credit) part. GlAccountCode
/// / CommissionAmount / CommissionAccountCode are snapshots stamped
/// at posting from the method definition, so a later method edit —
/// or a generated reversal copying these rows — never rewrites the
/// posted settlement legs.</summary>
public sealed class InvPayAlloc
{
    public string MethodCode { get; set; } = string.Empty;
    /// <summary>payment_methods.kind snapshot (Cash/Card/Cheque/
    /// BankTransfer/Other); refreshed from the definition at save.</summary>
    public string MethodKind { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string? Reference { get; set; }
    public string? GlAccountCode { get; set; }
    public decimal CommissionAmount { get; set; }
    public string? CommissionAccountCode { get; set; }

    public bool IsCredit => string.Equals(MethodCode?.Trim(),
        PosPaymentMethodMath.CreditCode, StringComparison.OrdinalIgnoreCase);

    public InvPayAlloc Clone() => new()
    {
        MethodCode = MethodCode,
        MethodKind = MethodKind,
        Amount = Amount,
        Reference = Reference,
        GlAccountCode = GlAccountCode,
        CommissionAmount = CommissionAmount,
        CommissionAccountCode = CommissionAccountCode
    };
}

/// <summary>Pure invoice payment-allocation rules (migration 189) —
/// no I/O, so the window, SaveDraft, posting and the tests can never
/// disagree. Amounts are compared at the POS tender rounding (2dp),
/// the same exactness the till enforces.</summary>
public static class InvPayAllocMath
{
    /// <summary>Kinds carrying a payment leg. Stock entry/exit (and
    /// transfer/count/opening) are inventory-only with no journal, a
    /// quotation is not settled, and POS settles through its own
    /// tenders — none of those take allocations.</summary>
    public static bool AppliesTo(InvDocKind kind) => kind is
        InvDocKind.SalesInvoice or InvDocKind.SalesReturn or
        InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn;

    public static decimal Collected(IEnumerable<InvPayAlloc> allocs)
        => PosTenderMath.Round(allocs.Where(a => !a.IsCredit).Sum(a => a.Amount));

    public static decimal Credit(IEnumerable<InvPayAlloc> allocs)
        => PosTenderMath.Round(allocs.Where(a => a.IsCredit).Sum(a => a.Amount));

    /// <summary>Validates a non-empty allocation set against the
    /// invoice total and paid amount. Throws INV-6032 on any
    /// mismatch — an allocation set that no longer settles the total
    /// (lines edited after allocating) must be reopened, never
    /// silently rescaled.</summary>
    public static void Validate(InvDocKind kind, decimal total, decimal paidAmount,
        IReadOnlyList<InvPayAlloc> allocs)
    {
        ArgumentNullException.ThrowIfNull(allocs);
        if (allocs.Count == 0) return;
        if (!AppliesTo(kind))
            throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                $"Payment-method allocations do not apply to a {kind} document.", kind.ToString());
        foreach (var alloc in allocs)
        {
            if (string.IsNullOrWhiteSpace(alloc.MethodCode))
                throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                    "A payment allocation has no payment method.");
            if (PosTenderMath.Round(alloc.Amount) <= 0m)
                throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                    $"The {alloc.MethodCode} allocation must be greater than zero.", alloc.MethodCode);
            if (alloc.CommissionAmount < 0m || alloc.CommissionAmount > alloc.Amount)
                throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                    $"The {alloc.MethodCode} commission cannot exceed its allocation.", alloc.MethodCode);
        }
        var allocated = PosTenderMath.Round(allocs.Sum(a => a.Amount));
        if (allocated != PosTenderMath.Round(total))
            throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                $"Payment allocations {allocated} do not settle the invoice total {PosTenderMath.Round(total)} exactly. Reopen the payment methods window and allocate the full total, credit included.");
        var collected = Collected(allocs);
        if (collected != PosTenderMath.Round(paidAmount))
            throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                $"The paid amount {PosTenderMath.Round(paidAmount)} does not equal the collected allocations {collected} (cash/card/bank/cheque, credit excluded).");
    }
}

/// <summary>
/// Full commercial document model (sales or purchase).
/// Header accounts, payment method, and footer amounts follow Phoenix-style invoice windows.
/// </summary>
public sealed class InvDoc
{
    public long DocId { get; set; }
    public InvDocKind Kind { get; set; } = InvDocKind.SalesInvoice;
    public string DocNo { get; set; } = string.Empty;
    public DateTime DocDate { get; set; } = AppClock.Today;

    /// <summary>
    /// Payment due date (purchase invoices only, migration 109). Null at
    /// capture time means SaveDraft derives it: document date + the
    /// supplier's payment terms (parties.credit_days), else the document
    /// date. Persisted on purchase_documents.due_date and read back by
    /// Load; the payable aging report buckets open invoices by it.
    /// </summary>
    public DateTime? DueDate { get; set; }
    public long? PartyId { get; set; }
    public string PartyCode { get; set; } = string.Empty;
    public string PartyName { get; set; } = string.Empty;
    public int? WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public int? TargetWarehouseId { get; set; }
    public string TargetWarehouseName { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty; // blank = company currency, resolved at save (2.11)
    public decimal ExchangeRate { get; set; } = 1m;
    public string? TaxCode { get; set; }
    /// <summary>Tax system (program) chosen at the invoice tax field,
    /// persisted in tax_program_code (migration 132). Empty = the
    /// company's default tax system applies.</summary>
    public string TaxProgramCode { get; set; } = string.Empty;
    public decimal DefaultTaxRate { get; set; }
    /// <summary>Quotation validity deadline (ERPNext "Valid Till",
    /// sales-cycle G4): persisted in sales_documents.valid_till
    /// (migration 032) by InvRepo for every native document kind, but
    /// only meaningful — and only shown in InvoiceWin — for
    /// quotations. Null = no expiry set.</summary>
    public DateTime? ValidTill { get; set; }
    public string? Notes { get; set; }
    public InvDocStatus Status { get; set; } = InvDocStatus.Draft;
    public List<InvLine> Lines { get; set; } = new();

    // ---- Phoenix-style header ----
    public InvPaymentMethod PaymentMethod { get; set; } = InvPaymentMethod.Cash;
    public string ReceiptNo { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    /// <summary>I5 (migration 111): a purchase return's OWN supplier
    /// credit-note reference, stored on the PRT header in its own column
    /// — never copied from the original invoice's Reference.</summary>
    public string SupplierCreditNoteRef { get; set; } = string.Empty;
    public string BranchName { get; set; } = string.Empty;
    public string SalesRepName { get; set; } = string.Empty;
    public string CostCenter { get; set; } = string.Empty;

    /// <summary>Customer / supplier / cash / bank account - editable, driven by payment method.</summary>
    public string PartyAccountName { get; set; } = string.Empty;
    public long? PartyAccountId { get; set; }

    /// <summary>Goods / sales / purchases / returns account - default by document kind.</summary>
    public string GoodsAccountName { get; set; } = string.Empty;
    public long? GoodsAccountId { get; set; }

    /// <summary>
    /// When this document was opened/created from another invoice (return, copy, drill-down),
    /// these point at the original. Empty for a primary invoice opened directly.
    /// Phenix "original" is enabled only when OriginalDocId is set.
    /// </summary>
    public long? OriginalDocId { get; set; }
    public InvDocKind? OriginalDocKind { get; set; }
    public string OriginalDocNo { get; set; } = string.Empty;

    // ---- Sales-return completion (W6, migration 100) -------------------
    /// <summary>Header return-reason code (srt_return_reasons.code).
    /// Required on every sales return created through the supported
    /// paths (SalesReturnWin picker, SrtRepo, POS returns and generated
    /// reversals stamp OTHER). Persisted in
    /// sales_documents.return_reason_code.</summary>
    public string ReturnReasonCode { get; set; } = string.Empty;
    /// <summary>Source shape of a sales return: "INV" (invoice / POS
    /// sale), "DLV" (posted delivery with no invoice yet — OriginalDocId
    /// then points at the delivery, whose doc_kind is 'DLV' and which
    /// has no InvDocKind), or "NONE" (no-invoice walk-in return).
    /// Empty on legacy / non-return documents; persisted in
    /// sales_documents.return_source_kind.</summary>
    public string ReturnSourceKind { get; set; } = string.Empty;
    /// <summary>True for an authorized no-invoice (walk-in) return:
    /// no source document, credit goes to the party ledger only.
    /// Persisted in sales_documents.no_invoice.</summary>
    public bool NoInvoice { get; set; }
    /// <summary>Inspection workflow state (migration 100):
    /// NotRequired / PendingInspection / Inspected.</summary>
    public string InspectionStatus { get; set; } = "NotRequired";
    /// <summary>Approval workflow state (migration 100):
    /// NotRequired / PendingApproval / Approved / Rejected.</summary>
    public string ApprovalStatus { get; set; } = "NotRequired";

    // ---- Export invoice fields (W5, migration 102) ------------------
    /// <summary>True when this sales invoice is an EXPORT invoice; the
    /// shipment/customs fields below are then shown and edited on
    /// InvoiceWin. Persisted in sales_documents.is_export.</summary>
    public bool IsExport { get; set; }
    /// <summary>Incoterm code (EXW / FOB / CIF ...). sales_documents.incoterm.</summary>
    public string Incoterm { get; set; } = string.Empty;
    /// <summary>Port of loading. sales_documents.port_of_loading.</summary>
    public string PortOfLoading { get; set; } = string.Empty;
    /// <summary>Port of discharge. sales_documents.port_of_discharge.</summary>
    public string PortOfDischarge { get; set; } = string.Empty;
    /// <summary>Country of origin. sales_documents.country_of_origin.</summary>
    public string CountryOfOrigin { get; set; } = string.Empty;
    /// <summary>Customs declaration reference. sales_documents.customs_ref.</summary>
    public string CustomsRef { get; set; } = string.Empty;
    /// <summary>Vessel name / flight number. sales_documents.vessel_flight.</summary>
    public string VesselFlight { get; set; } = string.Empty;
    /// <summary>Gross weight (document unit of weight, as entered).
    /// sales_documents.gross_weight; null = not recorded.</summary>
    public decimal? GrossWeight { get; set; }
    /// <summary>Net weight. sales_documents.net_weight; null = not recorded.</summary>
    public decimal? NetWeight { get; set; }

    /// <summary>
    /// Journal voucher number created when the invoice is posted.
    /// Phenix "voucher" opens this voucher after posting.
    /// </summary>
    public string JournalDocNo { get; set; } = string.Empty;

    // ---- Homeless header facts homed (P0-3, migration 222) ----
    /// <summary>Insurance charged on the document; Additional
    /// Fields, persisted in insurance_amount, part of the total.</summary>
    public decimal InsuranceAmount { get; set; }
    /// <summary>Real print counter; incremented by InvRepo on every
    /// print, read-only in the window. print_count.</summary>
    public int PrintCount { get; set; }
    /// <summary>Stable document UUID minted at first save;
    /// doc_uuid, unique per header table, never changes on edit.</summary>
    public string DocUuid { get; set; } = string.Empty;

    /// <summary>Audit line data (INV1): who posted the document and
    /// when, loaded from the header's posted_by/posted_at columns and
    /// shown in the invoice window's footer.</summary>
    public string? PostedBy { get; set; }
    public string? PostedAt { get; set; }

    // ---- Phenix-style footer amounts ----
    /// <summary>Lines discount (absolute amount deducted from lines subtotal).</summary>
    public decimal LinesDiscountAmount { get; set; }
    /// <summary>Lines extra (absolute amount added).</summary>
    public decimal LinesExtraAmount { get; set; }
    /// <summary>Payment value / paid amount on this document.</summary>
    public decimal PaidAmount { get; set; }

    /// <summary>Payment-method split of the invoice total (migration
    /// 189), persisted in invoice_payment_allocations. Empty = the
    /// legacy single PaymentMethod leg. When present the set settles
    /// the total exactly and PaidAmount is its collected part;
    /// InvRepo derives PaidAmount / PaymentMethod from it at save.</summary>
    public List<InvPayAlloc> PaymentAllocations { get; set; } = new();

    // ---- POS split tenders (Build POS 066, transient) ------------------
    // When a POS sale / POS return is settled by MORE THAN ONE tender,
    // the single PaymentMethod cannot express the GL settlement legs.
    // PosPosting fills these two magnitudes (cash part / card part of
    // PaidAmount; the remainder of the total is the receivable leg) and
    // InvRepo.BuildGlLines posts them through the terminal's
    // configured cash/bank accounts (PosCashAccountCode /
    // PosBankAccountCode below; canonical Cash 131 / Bank 132 only as
    // the documented fallback). Null
    // on every non-POS document and on single-tender POS documents,
    // where the legacy PaymentMethod leg is already exact.
    public decimal? PosCashApplied { get; set; }
    public decimal? PosCardApplied { get; set; }
    public decimal? PosPointsApplied { get; set; }
    /// <summary>The session terminal's configured drawer cash / card
    /// bank GL accounts (pos_terminals.cash_account_code /
    /// bank_account_code), stamped by InvRepo's POS validation.
    /// Null when the terminal configures none — BuildGlLines then
    /// falls back to the canonical Cash 131 / Bank 132.</summary>
    public string? PosCashAccountCode { get; set; }
    public string? PosBankAccountCode { get; set; }
    /// <summary>Method-level GL legs stamped by InvRepo's POS
    /// validation (migration 136): settlement account + gross amount
    /// + commission account/amount per tender. When present,
    /// BuildGlLines posts these legs (settlement net of commission,
    /// commission to its expense account, points to Sales Discounts
    /// 305) instead of the legacy Cash/Bank split. Amounts are
    /// positive magnitudes on both sales and returns.</summary>
    public List<PosGlLeg>? PosTenderLegs { get; set; }

    /// <summary>POS checkout idempotency key (migration 159): one
    /// client-generated key per checkout attempt, carried from the
    /// persisted cart draft through the draft document to the posted
    /// sale (sales_documents.pos_idempotency_key, partial unique
    /// index). A retry of the same attempt — double submit, crash
    /// after posting, restored cart — resolves to the SAME document
    /// instead of posting a second sale. Null on non-POS documents;
    /// PosPosting.CompleteSale mints one when absent.</summary>
    public string? PosIdempotencyKey { get; set; }

    public string KindCode => Kind switch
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
        _ => "DOC"
    };

    public bool IsSalesSide =>
        Kind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn or InvDocKind.PosSale or InvDocKind.Quotation;

    public decimal Subtotal => Lines.Sum(l => l.LineSubtotal);
    public decimal TaxAmount => Lines.Sum(l => l.LineTax);

    /// <summary>
    /// Per-tax statement of this document (Ultimate 11.21): lines
    /// grouped by tax code, rate and calculation mode, each row
    /// naming the tax with its taxable base and amount. Screen and
    /// print render this one source, so they cannot disagree.
    /// Stock-only documents carry no tax and return no rows; a
    /// zero-rated line still names its tax at amount zero.
    /// <paramref name="nameOf"/> resolves a code to its defined
    /// name; unknown codes keep the code itself (historical rows).
    /// </summary>
    public IReadOnlyList<TaxStatementEntry> TaxStatement(Func<string, string?>? nameOf = null)
    {
        if (!InvPostingPolicy.For(Kind).Tax)
            return Array.Empty<TaxStatementEntry>();

        return Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.TaxCode) || l.TaxRate > 0m)
            .GroupBy(l => (Code: (l.TaxCode ?? string.Empty).Trim(), l.TaxRate,
                Mode: (l.TaxCalculationMode ?? "Exclusive").Trim()))
            .Select(g => new TaxStatementEntry(
                g.Key.Code,
                nameOf?.Invoke(g.Key.Code) is { Length: > 0 } name ? name
                    : g.Key.Code.Length > 0 ? g.Key.Code : "Tax",
                g.Key.TaxRate,
                g.Key.TaxRate > 0m ? TaxTreatment.Standard : TaxTreatment.ZeroRated,
                decimal.Round(g.Sum(l => l.LineSubtotal), 4, MidpointRounding.AwayFromZero),
                decimal.Round(g.Sum(l => l.LineTax), 4, MidpointRounding.AwayFromZero),
                true))
            .OrderBy(e => e.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Rate)
            .ToList()
            .AsReadOnly();
    }

    /// <summary>Lines total - lines subtotal before header discount/extra.</summary>
    public decimal LinesTotal => Subtotal;

    /// <summary>Invoice value = lines total - discount + extra + tax.</summary>
    public decimal InvoiceValue =>
        decimal.Round(Subtotal - LinesDiscountAmount + LinesExtraAmount + InsuranceAmount + TaxAmount, 4, MidpointRounding.AwayFromZero);

    /// <summary>Net after discount and extra (without separating tax if it is merged into the invoice value).</summary>
    public decimal NetAmount =>
        decimal.Round(Subtotal - LinesDiscountAmount + LinesExtraAmount + InsuranceAmount, 4, MidpointRounding.AwayFromZero);

    /// <summary>Remaining = invoice value - paid.</summary>
    public decimal RemainingAmount =>
        decimal.Round(InvoiceValue - PaidAmount, 4, MidpointRounding.AwayFromZero);

    /// <summary>Legacy grand total alias (recomputed from the in-memory lines).</summary>
    public decimal GrandTotal => InvoiceValue;

    // ---- Stored totals (Fix Phase Step 5) ----
    // The header row persisted by SaveDraft carries subtotal / tax_amount /
    // grand_total computed AT SAVE TIME from the lines + header discount /
    // extra. When a document is reloaded for POSTING, those stored figures
    // are the amounts of record: posting (GL, party_ledger, credit guard)
    // must use them exactly, never a recomputation that can drop the
    // header discount/extra (sweep I-1: a document storing 1,050 was
    // debited 1,150). Null in memory-built documents (drafts not yet
    // saved), where the recomputed value is the only one that exists.
    public decimal? StoredSubtotal { get; set; }
    public decimal? StoredTaxAmount { get; set; }
    public decimal? StoredGrandTotal { get; set; }

    /// <summary>Subtotal that posting must use: the stored figure when present.</summary>
    public decimal PostingSubtotal => StoredSubtotal ?? Subtotal;

    /// <summary>Tax amount that posting must use: the stored figure when present.</summary>
    public decimal PostingTaxAmount => StoredTaxAmount ?? TaxAmount;

    /// <summary>
    /// THE amount posting must use everywhere (GL control legs,
    /// party_ledger, credit guard, settlement cap): the stored
    /// grand_total when the document was loaded from storage; the
    /// recomputed invoice value only for a never-saved in-memory draft.
    /// </summary>
    public decimal PostingTotal => StoredGrandTotal ?? GrandTotal;

    /// <summary>
    /// Default goods / stock account caption by document kind
    /// (purchases account, purchase returns, sales, ...).
    /// </summary>
    // Man 2026-12-25: the goods account stays the sales account
    // on sales and sales-return invoices, and the purchases
    // account on purchase and purchase-return invoices — the
    // return follows the same situation as its invoice.
    public static string DefaultGoodsAccountName(InvDocKind kind) => kind switch
    {
        InvDocKind.PurchaseInvoice => "Purchases Account",
        InvDocKind.PurchaseReturn => "Purchases Account",
        InvDocKind.SalesInvoice => "Sales Account",
        InvDocKind.SalesReturn => "Sales Account",
        InvDocKind.PosSale => "POS Sales Account",
        InvDocKind.Quotation => "Sales Account",
        InvDocKind.StockIn => "Inventory Account",
        InvDocKind.StockOut => "Inventory Account",
        InvDocKind.StockTransfer => "Inventory Account",
        InvDocKind.OpeningStock => "Opening Inventory Account",
        _ => "Goods Account"
    };

    public static string DefaultCashAccountName() => AccRepo.ResolveCashAccount();
    public static string DefaultBankAccountName() => AccRepo.ResolveBankAccount();
    public static string DefaultWarehouseName() => "Main Warehouse";

    /// <summary>True for a return linked to its original document:
    /// its line numbers ARE the original invoice's line numbers
    /// (the identity return validation, already-returned quantities
    /// and purchase-return lineage all key on), never positions.</summary>
    public bool IsLinkedReturn =>
        Kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn
        && OriginalDocId is > 0;

    public void RenumberLines()
    {
        if (!IsLinkedReturn)
        {
            for (var i = 0; i < Lines.Count; i++)
                Lines[i].LineNo = i + 1;
            return;
        }

        // Linked return: preserve each line's original line number.
        // Renumbering by position destroyed the identity (a return of
        // original line 3 saved as line 1, then failed — or worse,
        // matched — the wrong original line). A line without a valid
        // unique identity (newly added, duplicated) gets a fresh
        // number past every preserved one, so posting validation
        // refuses it loudly as not-on-the-original instead of
        // silently re-pointing it at another original line.
        var used = new HashSet<int>();
        foreach (var line in Lines)
        {
            if (line.LineNo > 0 && used.Add(line.LineNo))
                continue;
            line.LineNo = 0;
        }
        var next = used.Count == 0 ? 1 : used.Max() + 1;
        foreach (var line in Lines)
        {
            if (line.LineNo == 0)
                line.LineNo = next++;
        }
    }

    public void RecalcLineTaxesFromDefault()
    {
        foreach (var line in Lines)
        {
            if (line.TaxRate == 0 && DefaultTaxRate > 0)
                line.TaxRate = DefaultTaxRate;
        }
    }

    /// <summary>Apply payment-method rules to the party account field.</summary>
    public void ApplyPaymentMethodDefaults(bool partyJustResolved = false)
    {
        switch (PaymentMethod)
        {
            case InvPaymentMethod.Cash:
                if (string.IsNullOrWhiteSpace(PartyAccountName) ||
                    string.Equals(PartyAccountName, DefaultBankAccountName(), StringComparison.OrdinalIgnoreCase) ||
                    partyJustResolved)
                    PartyAccountName = DefaultCashAccountName();
                break;
            case InvPaymentMethod.Credit:
                if (!partyJustResolved)
                    PartyAccountName = string.Empty;
                break;
            case InvPaymentMethod.Bank:
            case InvPaymentMethod.Checks:
                if (string.IsNullOrWhiteSpace(PartyAccountName) ||
                    string.Equals(PartyAccountName, DefaultCashAccountName(), StringComparison.OrdinalIgnoreCase) ||
                    partyJustResolved)
                    PartyAccountName = DefaultBankAccountName();
                break;
        }
    }
}
