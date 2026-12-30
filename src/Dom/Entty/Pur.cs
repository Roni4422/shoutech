// Purchasing entities: requisition workflow, matching, landed cost.
// Merged 2026-12-25 (architecture/file-budget stage): PurReqWf.cs, PurMtP.cs, PurLdC.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.

// ========== PurReqWf.cs ==========
namespace ShouTech.Domain.Entities
{
public sealed record PurchaseRequisitionApprovalStep(int StepNo,string ApproverUserId);

/// <summary>Requisition purpose (migration 107, R5), modelled on the
/// ERPNext Item Request types ShouTech supports. Stored as text on
/// the document header; only Purchase converts to RFQ/PO in this build.</summary>
public static class PurchaseRequisitionRequestTypes
{
    public const string Purchase = "Purchase";
    public const string ItemTransfer = "ItemTransfer";
    public const string ItemIssue = "ItemIssue";
    public const string Manufacture = "Manufacture";

    public static readonly IReadOnlyList<string> All = new[] { Purchase, ItemTransfer, ItemIssue, Manufacture };

    public static string Normalize(string? value)
        => All.FirstOrDefault(x => string.Equals(x, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Purchase;
}

public sealed class PurchaseRequisitionWorkflow
{
    public long RequisitionId { get; set; }
    public Guid CompanyId { get; set; }
    public string Status { get; set; } = "Draft";
    public long? PurchaseOrderId { get; set; }
    /// <summary>The RFQ created by PRQ -> RFQ conversion (migration 107, R4).</summary>
    public long? RfqDocId { get; set; }
    /// <summary>Current approval round (migration 107, R3). Round 1 is the
    /// first submission; resubmission after rejection starts round 2+.</summary>
    public int RoundNo { get; set; } = 1;
    public List<PurchaseRequisitionApproval> Approvals { get; set; } = new();
    /// <summary>Append-only workflow event history, oldest first.</summary>
    public List<PurchaseRequisitionEvent> Events { get; set; } = new();
}
public sealed class PurchaseRequisitionApproval
{
    public long ApprovalId { get; set; }
    /// <summary>Approval round this step belongs to (migration 107, R3).</summary>
    public int RoundNo { get; set; } = 1;
    public int StepNo { get; set; }
    public string ApproverUserId { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public string? Reason { get; set; }
    public DateTime? DecidedAt { get; set; }
}
public sealed record PurchaseRequisitionEvent(long EventId,string Action,string Actor,string? Reason,DateTime CreatedAt);
public sealed record PurchaseRequisitionConversion(long PurchaseOrderId,string PurchaseOrderNo,bool FullyConverted=true);
/// <summary>One requisition line quantity selected for partial conversion
/// to a purchase order (stage 1 purchase cycle). Quantities are in the
/// requisition line unit; cumulative selections across purchase orders
/// may never exceed the approved line quantity.</summary>
public sealed record PurchaseRequisitionLineSelection(int LineNo,decimal Quantity);
public sealed record PurchaseRequisitionRfqConversion(long RfqId,string RfqNo);
}

// ========== PurMtP.cs ==========
namespace ShouTech.Domain.Entities
{
public sealed record PurchaseMatchPolicy(
    bool IsEnabled,
    bool RequireReceiptMatch,
    decimal PriceWarningPercent,
    decimal PriceBlockPercent,
    decimal TaxWarningPercent,
    decimal TaxBlockPercent,
    decimal BaseVarianceWarningAmount,
    decimal BaseVarianceBlockAmount,
    int PolicyVersion,
    // Q4 (migration 111): receipt over-delivery tolerance %. 0 = the
    // historical hard block at exactly the ordered quantity.
    decimal ReceiptOverTolerancePct = 0m)
{
    /// <summary>Owner-approved mandatory default (2026-12-10): receipt
    /// match required, price/tax variance warns above 1% and blocks
    /// payment above 5%. Base-amount thresholds 0/0 mean the percentage
    /// limits govern (no separate amount limit).</summary>
    public static PurchaseMatchPolicy Default(int policyVersion = 1) => new(
        IsEnabled: true,
        RequireReceiptMatch: true,
        PriceWarningPercent: 1m,
        PriceBlockPercent: 5m,
        TaxWarningPercent: 1m,
        TaxBlockPercent: 5m,
        BaseVarianceWarningAmount: 0m,
        BaseVarianceBlockAmount: 0m,
        PolicyVersion: policyVersion);

    public void Validate()
    {
        if (ReceiptOverTolerancePct < 0m || ReceiptOverTolerancePct > 1000m)
            throw new ArgumentOutOfRangeException(nameof(ReceiptOverTolerancePct));
        if (PriceWarningPercent < 0 || PriceBlockPercent < PriceWarningPercent)
            throw new ArgumentOutOfRangeException(nameof(PriceBlockPercent));
        if (TaxWarningPercent < 0 || TaxBlockPercent < TaxWarningPercent)
            throw new ArgumentOutOfRangeException(nameof(TaxBlockPercent));
        if (BaseVarianceWarningAmount < 0 || BaseVarianceBlockAmount < BaseVarianceWarningAmount)
            throw new ArgumentOutOfRangeException(nameof(BaseVarianceBlockAmount));
        if (PolicyVersion < 1)
            throw new ArgumentOutOfRangeException(nameof(PolicyVersion));
    }
}

public sealed record PurchaseMatchVariance(
    decimal PriceVariancePercent,
    decimal TaxVariancePercent,
    decimal AbsoluteBaseVarianceAmount,
    bool HasReceiptMatch);

public sealed record PurchaseMatchEvaluation(
    string Decision,
    IReadOnlyList<string> ReasonCodes,
    int PolicyVersion);

public static class PurchaseMatchPolicyEvaluator
{
    public static PurchaseMatchEvaluation Evaluate(
        PurchaseMatchPolicy policy,
        PurchaseMatchVariance variance)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(variance);
        policy.Validate();

        if (variance.PriceVariancePercent < 0 ||
            variance.TaxVariancePercent < 0 ||
            variance.AbsoluteBaseVarianceAmount < 0)
            throw new ArgumentOutOfRangeException(nameof(variance), "Variance values must be absolute and non-negative.");

        if (!policy.IsEnabled)
            return new PurchaseMatchEvaluation("NotConfigured", Array.Empty<string>(), policy.PolicyVersion);

        var reasons = new List<string>();
        var blocked = false;
        var warning = false;

        if (policy.RequireReceiptMatch && !variance.HasReceiptMatch)
        {
            blocked = true;
            reasons.Add("PURCHASE_RECEIPT_MATCH_REQUIRED");
        }

        EvaluateThreshold(
            variance.PriceVariancePercent,
            policy.PriceWarningPercent,
            policy.PriceBlockPercent,
            "PURCHASE_PRICE_VARIANCE_WARNING",
            "PURCHASE_PRICE_VARIANCE_BLOCKED",
            reasons,
            ref warning,
            ref blocked);

        EvaluateThreshold(
            variance.TaxVariancePercent,
            policy.TaxWarningPercent,
            policy.TaxBlockPercent,
            "PURCHASE_TAX_VARIANCE_WARNING",
            "PURCHASE_TAX_VARIANCE_BLOCKED",
            reasons,
            ref warning,
            ref blocked);

        // 0/0 is the explicit "no separate amount limit" setting used
        // by the mandatory default; otherwise every non-zero variance
        // would block regardless of the approved 1%/5% limits.
        if (policy.BaseVarianceWarningAmount > 0m || policy.BaseVarianceBlockAmount > 0m)
        EvaluateThreshold(
            variance.AbsoluteBaseVarianceAmount,
            policy.BaseVarianceWarningAmount,
            policy.BaseVarianceBlockAmount,
            "PURCHASE_BASE_VARIANCE_WARNING",
            "PURCHASE_BASE_VARIANCE_BLOCKED",
            reasons,
            ref warning,
            ref blocked);

        var decision = blocked ? "Blocked" : warning ? "Warning" : "Pass";
        return new PurchaseMatchEvaluation(decision, reasons.AsReadOnly(), policy.PolicyVersion);
    }

    private static void EvaluateThreshold(
        decimal value,
        decimal warningThreshold,
        decimal blockThreshold,
        string warningCode,
        string blockCode,
        ICollection<string> reasons,
        ref bool warning,
        ref bool blocked)
    {
        if (value > blockThreshold)
        {
            blocked = true;
            reasons.Add(blockCode);
        }
        else if (value > warningThreshold)
        {
            warning = true;
            reasons.Add(warningCode);
        }
    }
}

// ---- merged from src/Domain/Entities/PurchaseMatchEvaluationSnapshot.cs ----
public sealed record PurchaseMatchEvaluationSnapshot(
    Guid EvaluationId,
    long InvoiceDocId,
    int EvaluationVersion,
    int PolicyVersion,
    string Decision,
    IReadOnlyList<string> ReasonCodes,
    string PolicySnapshotJson,
    string ResultSnapshotJson,
    string? EvaluatedBy,
    DateTime EvaluatedAt);
}

// ========== PurLdC.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>Per-charge credit modes for landed-cost vouchers (migration 108).
/// A charge is either Unlinked (<see cref="Payable"/>: the voucher creates
/// the liability to its payee) or <see cref="Linked"/> (the liability
/// already exists on a posted supplier document; posting reclasses the
/// cost out of that document's original debit account and creates NO new
/// liability) — never both.</summary>
public static class LandedCostCreditModes
{
    /// <summary>Unlinked: the charge creates a payable — GL credit to AP
    /// control (2201) plus a party-ledger credit to the charge payee.</summary>
    public const string Payable = "Payable";

    /// <summary>Linked: the charge links to a posted supplier document that
    /// already carries the liability. Posting credits the account that
    /// document originally debited (resolved from its posted journal at
    /// draft time) and writes NO party-ledger entry, so no duplicate
    /// payable can arise.</summary>
    public const string Linked = "Linked";

    /// <summary>Legacy interim-108 mode, superseded by <see cref="Linked"/>.
    /// No longer creatable; retained only so drafts written by the interim
    /// build remain postable.</summary>
    public const string AlreadyBooked = "AlreadyBooked";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(
        new[] { Payable, Linked }, StringComparer.OrdinalIgnoreCase);
}

public sealed record PurchaseLandedCostChargeDraft(
    string ChargeCode,
    string Description,
    decimal Amount,
    string AllocationBasis,
    IReadOnlyDictionary<long, decimal>? ManualAmounts = null,
    string? ExpenseAccountCode = null,
    /// <summary>Payee party (parties.ledger_id) owed this charge; null = the
    /// (primary) receipt supplier. For Linked charges the payee is taken
    /// from the linked document's supplier.</summary>
    long? PayeePartyId = null,
    string CreditMode = LandedCostCreditModes.Payable,
    /// <summary>Posted supplier document (purchase_documents.doc_id) that
    /// already carries this charge's liability. Required for Linked
    /// charges; must be null for Payable charges.</summary>
    long? LinkedDocumentId = null);

/// <summary>One receipt contributing lines to a landed-cost voucher
/// (migration 108, L4). A null <see cref="IncludedLineIds"/> includes every
/// eligible stock-valued line of the receipt; otherwise only the listed
/// receipt line ids are allocated.</summary>
public sealed record PurchaseLandedCostReceiptSelection(
    long ReceiptDocumentId,
    IReadOnlyList<long>? IncludedLineIds = null);

/// <summary>A posted purchase receipt offered by the landed-cost receipt picker.</summary>
public sealed record PurchaseLandedCostReceiptOption(
    long ReceiptDocumentId,
    string ReceiptDocumentNumber,
    DateOnly ReceiptDate,
    long? SupplierId,
    string? SupplierName,
    string CurrencyCode,
    decimal ExchangeRate);

/// <summary>One eligible (stock-valued) receipt line offered for inclusion
/// in a landed-cost voucher.</summary>
public sealed record PurchaseLandedCostReceiptLineOption(
    long ReceiptDocumentId,
    string ReceiptDocumentNumber,
    long ReceiptLineId,
    int LineNo,
    long ItemId,
    string? ItemCode,
    string Description,
    decimal BaseQuantity,
    decimal BaseGoodsAmount);

/// <summary>A company party offered by the landed-cost payee picker
/// (PartyId is parties.ledger_id, the party-ledger key).</summary>
public sealed record PurchaseLandedCostPayeeOption(
    long PartyId,
    string? Code,
    string Name,
    string Kind);

/// <summary>A posted supplier document offered by the landed-cost link
/// picker: a document whose liability a Linked charge may consume.
/// Documents already consumed by a posted landed-cost voucher are not
/// offered.</summary>
public sealed record PurchaseLandedCostLinkableDocumentOption(
    long DocumentId,
    string DocumentNumber,
    DateOnly DocumentDate,
    long SupplierId,
    string? SupplierName,
    decimal GrandTotal);

public sealed record PurchaseLandedCostSummary(
    Guid Id,
    Guid CompanyId,
    string DocumentNumber,
    DateOnly DocumentDate,
    long ReceiptDocumentId,
    string ReceiptDocumentNumber,
    long? SupplierId,
    string? SupplierName,
    string CurrencyCode,
    decimal ExchangeRate,
    decimal TotalAmount,
    decimal TotalBaseAmount,
    string Status,
    Guid? JournalEntryId,
    Guid? ReversalId);

// ---- merged from src/Domain/Entities/PurchaseDocumentAttachment.cs ----
/// <summary>
/// Attachment owner discriminators (migration 098): the 086 attachment
/// store is generalized, not duplicated — one table/service serves
/// purchase documents (legacy default), sales documents and parties.
/// </summary>
public static class AttachmentOwnerKind
{
    public const string PurchaseDocument = "PURDOC";
    public const string SalesDocument = "SALDOC";
    public const string Party = "PARTY";
    // Migration 186 legal-hold subjects: owner_ref is the subject
    // record key (Guid text), so attachment deletion consults the
    // same hold registry as the record itself.
    public const string Cheque = "CHEQUE";
    public const string MfgOrder = "MFGORD";
    public const string JobCard = "JOBCARD";
    public const string Employee = "EMP";
    public const string PayrollRun = "PAYRUN";
    public const string FinalSettlement = "EOS";
    public const string FixedAsset = "ASSET";
    public const string CrmLead = "LEAD";
    public const string CrmOpportunity = "OPP";
    public const string CrmActivity = "ACT";
    public const string CrmCampaign = "CMP";
    public const string CrmServiceRequest = "SVC";

    /// <summary>The legal-hold registry subject table for an owner
    /// kind, or null for owners the registry does not cover.</summary>
    public static string? SubjectTableFor(string? ownerKind) => ownerKind switch
    {
        PurchaseDocument => "purchase_documents",
        SalesDocument => "sales_documents",
        Cheque => "cheques",
        MfgOrder => "mfg_orders",
        JobCard => "mfg_job_cards",
        Employee => "hr_employees",
        PayrollRun => "hr_payroll_runs",
        FinalSettlement => "hr_final_settlements",
        FixedAsset => "fixed_assets",
        CrmLead => "crm_leads",
        CrmOpportunity => "crm_opportunities",
        CrmActivity => "crm_activities",
        CrmCampaign => "crm_campaigns",
        CrmServiceRequest => "crm_service_requests",
        _ => null
    };
}

/// <summary>
/// Attachment metadata. <see cref="DocumentId"/> is the numeric owner id
/// for document owners (0 for parties); <see cref="OwnerKind"/> /
/// <see cref="OwnerRef"/> carry the generalized owner identity
/// (owner_ref = document id as text, or the party id for parties).
/// </summary>
public sealed record PurchaseDocumentAttachment(
    Guid Id, Guid CompanyId, long DocumentId, string StorageKey, string OriginalName,
    string MediaType, long ByteLength, string Sha256, string UploadedBy, DateTime UploadedAt,
    string OwnerKind = AttachmentOwnerKind.PurchaseDocument, string? OwnerRef = null);
}
