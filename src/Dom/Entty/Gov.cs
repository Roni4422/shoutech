// Governance entities: approvals, contracts, recurring schedules.
// Merged 2026-12-25 (architecture/file-budget stage): Appr.cs, Contract.cs, Recur.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

// ========== Appr.cs ==========
namespace ShouTech.Domain.Entities
{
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
}

// ========== Contract.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>Contract lifecycle (owner sales spec section 10, migration
/// 101). Draft is editable; only Active contracts price, validate
/// orders and generate scheduled deliveries; Suspended pauses an
/// active contract; Expired is stamped by the status sweep when the
/// validity window passes; Completed when every line is fully
/// invoiced; Renewed is terminal for a contract replaced by a
/// successor (the successor carries renewal_of_id back to it).</summary>
public static class ContractStatuses
{
    public const string Draft = "Draft";
    public const string Active = "Active";
    public const string Suspended = "Suspended";
    public const string Expired = "Expired";
    public const string Completed = "Completed";
    public const string Renewed = "Renewed";

    public static readonly IReadOnlyList<string> All =
        new[] { Draft, Active, Suspended, Expired, Completed, Renewed };
}

/// <summary>One sales contract header (sct_contracts). Dates are
/// yyyy-MM-dd text, the document-world convention. Party is the party
/// ledger identity documents carry (party_id + optional code/name
/// snapshots).</summary>
public sealed class SalesContract
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ContractNo { get; set; } = string.Empty;
    public long? PartyId { get; set; }
    public string? PartyCode { get; set; }
    public string? PartyName { get; set; }
    public string Title { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty;
    public string EndDate { get; set; } = string.Empty;
    public string Status { get; set; } = ContractStatuses.Draft;
    public string CurrencyCode { get; set; } = "SAR";
    public string? PaymentTerms { get; set; }
    public string? GuaranteeText { get; set; }
    public decimal GuaranteeAmount { get; set; }
    public Guid? RenewalOfId { get; set; }
    public string? Notes { get; set; }
    public List<SalesContractLine> Lines { get; set; } = new();
}

/// <summary>One contracted item line (sct_contract_lines).
/// DeliveredQty / InvoicedQty are STORED progress maintained by the
/// repository refresh from posted chain documents (the per_delivered /
/// per_billed pattern); RemainingQty is computed, never stored. The
/// cadence fields drive scheduled generation: every IntervalDays from
/// NextDeliveryDate, ScheduledQty is due (capped at the remaining
/// contracted quantity).</summary>
public sealed class SalesContractLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ContractId { get; set; }
    public int LineNo { get; set; }
    public long ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? Description { get; set; }
    public string? Unit { get; set; }
    public decimal ContractedQty { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DeliveredQty { get; set; }
    public decimal InvoicedQty { get; set; }
    public string? NextDeliveryDate { get; set; }
    public int? IntervalDays { get; set; }
    public decimal ScheduledQty { get; set; }

    public decimal RemainingQty => Math.Max(0m, ContractedQty - Math.Max(DeliveredQty, InvoicedQty));
    public decimal OrderedRemainingQty(decimal orderedQty) => ContractedQty - orderedQty;
}

/// <summary>One status-history row (sct_contract_events).</summary>
public sealed class SalesContractEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ContractId { get; set; }
    public string EventKind { get; set; } = string.Empty;
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public string? Detail { get; set; }
    public string? CreatedBy { get; set; }
    public string? CreatedAt { get; set; }
}

/// <summary>Fulfillment + profitability of one contract (spec section
/// 10): contracted vs delivered vs invoiced quantities and amounts,
/// remaining quantity, invoiced revenue and the COGS the posted linked
/// invoices carried (valued stock movements, the W7b profit pattern),
/// so Margin = Revenue - Cogs.</summary>
public sealed class ContractFulfillment
{
    public Guid ContractId { get; set; }
    public string ContractNo { get; set; } = string.Empty;
    public decimal ContractedQty { get; set; }
    public decimal DeliveredQty { get; set; }
    public decimal InvoicedQty { get; set; }
    public decimal RemainingQty { get; set; }
    public decimal ContractedAmount { get; set; }
    public decimal DeliveredAmount { get; set; }
    public decimal InvoicedAmount { get; set; }
    public decimal Revenue { get; set; }
    public decimal Cogs { get; set; }
    public decimal Margin => Revenue - Cogs;
    public decimal MarginPct => Revenue > 0m ? decimal.Round(100m * (Revenue - Cogs) / Revenue, 2) : 0m;
}

/// <summary>Contract persistence contract (migration 101). Declared
/// here with the entities, the ICommRepository pattern. Company keying
/// is the party world's company CODE, except the chain-facing methods
/// (ValidateOrder / progress refresh), which accept the document's own
/// company key (Guid or code) and resolve it internally.</summary>
public interface IContractRepository
{
    Task<IReadOnlyList<SalesContract>> GetContractsAsync(string companyId, string? status = null, CancellationToken cancellationToken = default);
    Task<SalesContract?> GetContractAsync(string companyId, Guid contractId, CancellationToken cancellationToken = default);
    Task SaveContractAsync(string companyId, SalesContract contract, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteContractAsync(string companyId, Guid contractId, string userId, CancellationToken cancellationToken = default);
    Task SetStatusAsync(string companyId, Guid contractId, string toStatus, string userId, CancellationToken cancellationToken = default);
    Task<SalesContract> RenewAsync(string companyId, Guid contractId, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SalesContract>> GetExpiringAsync(string companyId, int withinDays, string asOfDate, CancellationToken cancellationToken = default);
    Task<int> ExpireOverdueAsync(string companyId, string asOfDate, string userId, CancellationToken cancellationToken = default);
    Task<ContractFulfillment?> GetFulfillmentAsync(string companyId, Guid contractId, CancellationToken cancellationToken = default);
    Task<int> GenerateDueDeliveriesAsync(string companyKey, string asOfDate, string userId, CancellationToken cancellationToken = default);
    Task RefreshProgressAsync(string companyKey, Guid contractId, CancellationToken cancellationToken = default);
}
}

// ========== Recur.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>Interval types stored in sre_recurring_schedules.interval_type (migration 106).</summary>
public static class RecurIntervalTypes
{
    public const string Daily = "Daily";
    public const string Weekly = "Weekly";
    public const string Monthly = "Monthly";
    public const string Yearly = "Yearly";

    public static readonly IReadOnlyList<string> All = new[] { Daily, Weekly, Monthly, Yearly };

    public static bool IsValid(string? value) => value is Daily or Weekly or Monthly or Yearly;
}

/// <summary>Lifecycle statuses stored in sre_recurring_schedules.status (migration 106).</summary>
public static class RecurScheduleStatus
{
    public const string Active = "Active";
    public const string Paused = "Paused";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
}

/// <summary>Outcomes stored in sre_recurring_runs.outcome (migration 106).</summary>
public static class RecurRunOutcome
{
    /// <summary>The occurrence was claimed (run row inserted, schedule advanced) but its document was not finished yet.</summary>
    public const string Pending = "Pending";
    /// <summary>The document was cloned and left as a draft.</summary>
    public const string Draft = "Draft";
    /// <summary>The document was cloned and posted through the normal post path.</summary>
    public const string Posted = "Posted";
    /// <summary>The document was cloned but posting it failed; the draft remains and the failure is recorded.</summary>
    public const string PostFailed = "PostFailed";
    /// <summary>Cloning itself failed; no document exists for this occurrence and the failure is recorded.</summary>
    public const string Failed = "Failed";
}

/// <summary>
/// One recurring sales schedule (migration 106, sre_recurring_schedules):
/// a TEMPLATE sales document (kind SO or SAL, draft or posted) cloned into
/// a new draft of the SAME kind on every due occurrence. Company keying is
/// the company CODE, the party/master-data convention (097/100).
/// </summary>
public sealed class RecurSchedule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public long TemplateDocId { get; set; }
    public string TemplateDocKind { get; set; } = string.Empty;
    public string TemplateDocNo { get; set; } = string.Empty;
    public string IntervalType { get; set; } = RecurIntervalTypes.Monthly;
    public int IntervalCount { get; set; } = 1;
    public DateOnly StartDate { get; set; }
    public DateOnly NextRunDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public int? MaxOccurrences { get; set; }
    public int OccurrencesCreated { get; set; }
    public bool AutoPost { get; set; }
    public string Status { get; set; } = RecurScheduleStatus.Active;
    public DateOnly? LastRunDate { get; set; }
    public string? LastRunStatus { get; set; }
    public long? LastGeneratedDocId { get; set; }
}

/// <summary>One claimed occurrence of a schedule (migration 106, sre_recurring_runs).</summary>
public sealed record RecurRun(
    Guid RunId,
    Guid ScheduleId,
    int OccurrenceNo,
    DateOnly RunDate,
    long? GeneratedDocId,
    string Outcome,
    string? ErrorText);

/// <summary>The tally of one generation pass (due sweep or a single Run Now).</summary>
public sealed record RecurGenerationSummary(
    int SchedulesProcessed,
    int DocumentsCreated,
    int DocumentsPosted,
    int Failures,
    int SchedulesCompleted);

/// <summary>
/// Pure interval arithmetic for recurring schedules. Monthly/yearly steps
/// clamp to the target month's end, and a date that IS its month's last
/// day stays on month-ends (2026-01-31 monthly → 2026-02-28 → 2026-03-31),
/// the ERPNext recurring-invoice convention.
/// </summary>
public static class RecurScheduleMath
{
    public static DateOnly Advance(DateOnly date, string intervalType, int intervalCount)
    {
        if (intervalCount < 1)
            throw new AppError(ErrorCodes.RecurringScheduleInvalid,
                "A recurring schedule requires a positive interval count.", intervalCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return intervalType switch
        {
            RecurIntervalTypes.Daily => date.AddDays(intervalCount),
            RecurIntervalTypes.Weekly => date.AddDays(7 * intervalCount),
            RecurIntervalTypes.Monthly => AddMonthsClamped(date, intervalCount),
            RecurIntervalTypes.Yearly => AddMonthsClamped(date, 12 * intervalCount),
            _ => throw new AppError(ErrorCodes.RecurringScheduleInvalid,
                $"Recurring interval type '{intervalType}' is not supported.", intervalType ?? string.Empty)
        };
    }

    private static DateOnly AddMonthsClamped(DateOnly date, int months)
    {
        var isMonthEnd = date.Day == DateTime.DaysInMonth(date.Year, date.Month);
        var target = date.AddMonths(months); // DateOnly.AddMonths already clamps an overflowing day.
        if (isMonthEnd)
            target = new DateOnly(target.Year, target.Month, DateTime.DaysInMonth(target.Year, target.Month));
        return target;
    }
}

/// <summary>
/// Persistence for the recurring sales engine (migration 106). The
/// claim/complete split is the idempotency contract: an occurrence is
/// claimed (run row + schedule advance in ONE transaction, guarded by the
/// ux_sre_runs_schedule_occurrence unique index) BEFORE its document is
/// cloned, and completed once the clone exists — a re-run for the same
/// date therefore creates nothing new.
/// </summary>
public interface IRecurRepository
{
    Task<IReadOnlyList<RecurSchedule>> GetSchedulesAsync(string companyId, CancellationToken cancellationToken = default);
    Task<RecurSchedule?> GetScheduleAsync(string companyId, Guid scheduleId, CancellationToken cancellationToken = default);
    Task InsertScheduleAsync(string companyId, RecurSchedule schedule, string userId, CancellationToken cancellationToken = default);
    Task SetStatusAsync(string companyId, Guid scheduleId, string fromStatus, string toStatus, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RecurRun>> GetRunsAsync(string companyId, Guid scheduleId, CancellationToken cancellationToken = default);

    /// <summary>Every Active schedule (all companies) whose next run is due at <paramref name="asOf"/>.</summary>
    Task<IReadOnlyList<(string CompanyId, RecurSchedule Schedule)>> GetDueSchedulesAsync(DateOnly asOf, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically claims occurrence <paramref name="occurrenceNo"/>: inserts
    /// its Pending run row and advances the schedule (occurrences_created,
    /// next_run_date, or Completed when <paramref name="completesSchedule"/>).
    /// Returns the run id, or null when the occurrence was already claimed.
    /// </summary>
    Task<Guid?> ClaimOccurrenceAsync(string companyId, Guid scheduleId, int occurrenceNo, DateOnly runDate,
        DateOnly? newNextRunDate, bool completesSchedule, string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the finished clone on a claimed run: the generated document,
    /// its outcome, and the recurring_schedule_id stamp on the document —
    /// one transaction.
    /// </summary>
    Task CompleteOccurrenceAsync(string companyId, Guid runId, long generatedDocId, string outcome, string? errorText, string userId, CancellationToken cancellationToken = default);

    /// <summary>Records a clone failure on a claimed run and on the schedule's last-run status.</summary>
    Task FailOccurrenceAsync(string companyId, Guid runId, string errorText, string userId, CancellationToken cancellationToken = default);

    /// <summary>Resolves any company key (code or Guid text) to the company CODE via the companies registry.</summary>
    Task<string> ResolveCompanyCodeAsync(string companyKey, CancellationToken cancellationToken = default);
}
}
