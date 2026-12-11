namespace ShouTech.Domain.Entities;

/// <summary>
/// Unified approval engine vocabulary (migration 176). One policy per
/// (company, document kind) replaces the fragmented per-feature gates:
/// purchase requisition chains and the optional sales approval keep their
/// native workflows, while every other document kind can opt in here.
/// A policy is OFF until an administrator enables it and defines steps,
/// so an upgrade changes no existing posting behaviour.
///
/// Document kinds are the stored doc_kind codes where one exists
/// (PUR/PO/PRQ/SAL/SO/QUO/PRT) plus the journal-family series that have
/// no commercial doc_kind: JRN (manual journal, JV series), PAY (payment
/// voucher) and RCV (receipt voucher). STK covers stock documents.
/// Amounts judged by the engine are BASE-currency amounts; consumers
/// convert before calling the gate.
/// </summary>
public static class ApprKinds
{
    public const string PurchaseInvoice = "PUR";
    public const string PurchaseOrder = "PO";
    public const string PurchaseRequisition = "PRQ";
    public const string PurchaseReturn = "PRT";
    public const string SalesInvoice = "SAL";
    public const string SalesOrder = "SO";
    public const string SalesQuotation = "QUO";
    public const string Journal = "JRN";
    public const string PaymentVoucher = "PAY";
    public const string ReceiptVoucher = "RCV";
    public const string StockDocument = "STK";

    public static readonly IReadOnlyList<string> All = new[]
    {
        PurchaseInvoice, PurchaseOrder, PurchaseRequisition, PurchaseReturn,
        SalesInvoice, SalesOrder, SalesQuotation,
        Journal, PaymentVoucher, ReceiptVoucher, StockDocument,
    };

    public static bool IsKnown(string? kind)
        => kind is not null && All.Contains(kind.Trim().ToUpperInvariant());

    public static string Normalize(string kind)
        => (kind ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>Journal source series (JV/RCV/PAY) to approval kind.</summary>
    public static string FromJournalSeries(string? series) => series switch
    {
        "PAY" => PaymentVoucher,
        "RCV" => ReceiptVoucher,
        _ => Journal,
    };
}

public static class ApprStatus
{
    public const string NotRequired = "NotRequired";
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Invalidated = "Invalidated";
    public const string Expired = "Expired";
    public const string Cancelled = "Cancelled";
}

/// <summary>Permissions seeded by migration 176.</summary>
public static class ApprPerms
{
    public const string View = "APPROVAL.VIEW";
    public const string Decide = "APPROVAL.DECIDE";
    public const string PolicyManage = "APPROVAL.POLICY.MANAGE";
    public const string DelegateManage = "APPROVAL.DELEGATE.MANAGE";
}

/// <summary>One sequential approval step. The step joins the chain when
/// the document amount reaches <see cref="MinAmount"/> and does not
/// exceed <see cref="MaxAmount"/> (the approver's authority limit; a
/// larger amount escalates past this step to higher tiers). At least one
/// of approver user / role / permission must be named; every named
/// constraint must hold for the deciding user (directly or through an
/// active delegation).</summary>
public sealed record ApprStep(
    int StepNo,
    decimal MinAmount,
    decimal? MaxAmount,
    string? ApproverUser,
    string? RoleCode,
    string? PermissionCode);

public sealed record ApprPolicy(
    string PolicyId,
    string CompanyKey,
    string DocKind,
    bool IsEnabled,
    int EscalationHours,
    int ExpiryHours,
    IReadOnlyList<ApprStep> Steps);

public sealed record ApprRequest(
    string RequestId,
    string CompanyKey,
    string DocKind,
    string DocKey,
    string DocNo,
    decimal Amount,
    string CurrencyCode,
    string Status,
    int CurrentStep,
    int TotalSteps,
    string Submitter,
    string Creator,
    string SubmittedAt,
    string? DueAt,
    string? ExpiresAt,
    bool Escalated,
    string? DecidedBy,
    string? Reason);

public sealed record ApprDelegation(
    string DelegationId,
    string CompanyKey,
    string Delegator,
    string DelegateUser,
    string? DocKind,
    string ValidFrom,
    string ValidTo,
    bool IsActive);

/// <summary>Result of a submit: NotRequired when no enabled policy tier
/// applies (posting proceeds exactly as before migration 176).</summary>
public sealed record ApprSubmitResult(string Status, string? RequestId, int TotalSteps);

public sealed record ApprDecideResult(string Status, int CurrentStep, int TotalSteps);
