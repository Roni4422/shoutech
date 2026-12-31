using ShouTech.Domain;
// Finance entities: budgets, cheques, reconciliation, GL posting, fixed assets.
// Merged 2026-12-25 (architecture/file-budget stage): Budget.cs, Cheque.cs, Recon.cs, GlPosting.cs, FixedAsset.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.

// ========== Budget.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>What a budget is measured against (migration 055). The value
/// is stored as text on budgets.budget_against and validated in the
/// service layer. CostCenter budgets are enforced per cost-center split,
/// Account budgets per account total; Project budgets are definable in
/// v1 (decision BG3) but cannot be enforced at posting because journal
/// lines carry no project attribution — see BudgetGuard.</summary>
public static class BudgetAgainstKinds
{
    public const string CostCenter = "CostCenter";
    public const string Account = "Account";
    public const string Project = "Project";

    public static readonly IReadOnlyList<string> All = new[] { CostCenter, Account, Project };
}

/// <summary>Budget lifecycle (migration 055). Only Active budgets are
/// enforced by BudgetGuard (the ERPNext rule: a draft budget is never
/// checked); Closed budgets are kept for variance history.</summary>
public static class BudgetStatuses
{
    public const string Draft = "Draft";
    public const string Active = "Active";
    public const string Closed = "Closed";

    public static readonly IReadOnlyList<string> All = new[] { Draft, Active, Closed };
}

/// <summary>Per-horizon control actions (migration 055): the ERPNext
/// Stop / Warn / Ignore matrix, configured independently for the annual
/// total and for the accumulated monthly total.</summary>
public static class BudgetActions
{
    public const string Stop = "Stop";
    public const string Warn = "Warn";
    public const string Ignore = "Ignore";

    public static readonly IReadOnlyList<string> All = new[] { Stop, Warn, Ignore };
}

/// <summary>A budget header: one fiscal year of control for one company,
/// against cost centers, accounts, or projects.</summary>
public sealed class Budget
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>The fiscal_years primary key (INTEGER/BIGINT identity on
    /// both providers — budgets key by the year's id, not its number).</summary>
    public long FiscalYearId { get; set; }
    /// <summary>Display label resolved by the repository (e.g. "2026").</summary>
    public string FiscalYearLabel { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BudgetAgainst { get; set; } = BudgetAgainstKinds.CostCenter;
    public string Status { get; set; } = BudgetStatuses.Draft;
    public string ActionAnnual { get; set; } = BudgetActions.Stop;
    public string ActionMonthly { get; set; } = BudgetActions.Warn;
    public string? Notes { get; set; }
    public List<BudgetLine> Lines { get; set; } = new();
}

/// <summary>One budgeted (account x dimension) amount. CostCenterId /
/// ProjectId are Guids of cost_centers.id / projects.project_id in text
/// form (the master-card id convention); both are null for an
/// Account-against line.</summary>
public sealed class BudgetLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BudgetId { get; set; }
    public Guid AccountId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public string? AccountName { get; set; }
    public string? CostCenterId { get; set; }
    public string? CostCenterCode { get; set; }
    public string? ProjectId { get; set; }
    public string? ProjectCode { get; set; }
    public decimal AnnualAmount { get; set; }
    /// <summary>Monthly distribution amounts keyed by period number
    /// (1-12). Empty = equal split of the annual amount.</summary>
    public Dictionary<int, decimal> PeriodAmounts { get; set; } = new();

    /// <summary>The line's dimension code for display (cost center or
    /// project, whichever the budget is against).</summary>
    public string? DimensionCode => CostCenterCode ?? ProjectCode;
    /// <summary>Dimension display name, resolved by the editor from
    /// the chosen cost center / project (not stored on the line).</summary>
    public string? DimensionName { get; set; }
}

/// <summary>One budget-vs-actual row (the BudgetVarWin / service answer
/// to "budget, actual, remaining, % consumed" per account x dimension x
/// fiscal year, with the accumulated-monthly pair alongside).</summary>
public sealed record BudgetVarianceRow(
    Guid BudgetId,
    string BudgetName,
    string FiscalYearLabel,
    Guid BudgetLineId,
    string AccountCode,
    string? AccountName,
    string? DimensionCode,
    string? DimensionName,
    decimal AnnualBudget,
    decimal AnnualActual,
    decimal MonthlyBudgetToDate,
    decimal MonthlyActualToDate)
{
    public decimal AnnualRemaining => AnnualBudget - AnnualActual;
    public decimal PercentConsumed => AnnualBudget == 0m
        ? (AnnualActual > 0m ? 100m : 0m)
        : Math.Round(AnnualActual * 100m / AnnualBudget, 2, MidpointRounding.AwayFromZero);
}

/// <summary>A fiscal year as the budget editor offers it: the
/// fiscal_years identity plus its display label and date span.</summary>
public sealed record BudgetFiscalYear(long Id, string Label, string StartDate, string EndDate);

/// <summary>An account as the budget line editor offers it (canonical
/// chart, postable + active only), with its budget opt-in flag.</summary>
public sealed record BudgetAccountOption(Guid Id, string Code, string Name, bool BudgetFlagged);

/// <summary>A cost center or project as the budget line editor offers
/// it: master id (text form), code, display name.</summary>
public sealed record BudgetDimensionOption(string Id, string Code, string Name);

/// <summary>A budget overrun the guard allowed through in Warn mode:
/// returned up through the posting call so the posting window can show
/// it after the entry posts (the Warned event row is the durable
/// record in budget_control_events).</summary>
public sealed record BudgetWarning(
    Guid BudgetId,
    string BudgetName,
    Guid BudgetLineId,
    string AccountCode,
    string Horizon,
    decimal BudgetAmount,
    decimal ActualBefore,
    decimal EntryAmount,
    decimal Overage);

/// <summary>One Stop-mode violation, captured by the guard before it
/// throws so the repository boundary can record the Blocked event in
/// budget_control_events after the posting transaction rolls back
/// (an in-transaction row would roll back with the posting).</summary>
public sealed record BudgetViolation(
    Guid BudgetId,
    string BudgetName,
    Guid BudgetLineId,
    string AccountCode,
    string Horizon,
    decimal BudgetAmount,
    decimal ActualBefore,
    decimal EntryAmount,
    decimal Overage,
    string ErrorCode)
{
    /// <summary>The entry whose posting was refused (filled by the
    /// guard, which knows the entry; the line-level evaluation does
    /// not need it).</summary>
    public Guid JournalEntryId { get; init; }
}
}

// ========== Cheque.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>Cheque direction: IN = received into the portfolio, OUT = issued.</summary>
public static class ChequeDirections
{
    public const string In = "IN";
    public const string Out = "OUT";

    public static readonly IReadOnlyList<string> All = new[] { In, Out };
}

/// <summary>
/// Cheque lifecycle statuses (RS-4). Incoming cheques start InPortfolio;
/// outgoing cheques start Issued. Terminal: Bounced, Endorsed,
/// Cancelled. Legal transitions are enforced by ChequeService.
/// </summary>
public static class ChequeStatuses
{
    public const string InPortfolio = "InPortfolio";
    public const string Issued = "Issued";
    public const string Deposited = "Deposited";
    public const string Cleared = "Cleared";
    public const string Bounced = "Bounced";
    public const string Endorsed = "Endorsed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> All =
        new[] { InPortfolio, Issued, Deposited, Cleared, Bounced, Endorsed, Cancelled };
}

/// <summary>One cheque in the company portfolio / issued-cheque register.</summary>
public sealed class Cheque
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Direction { get; set; } = ChequeDirections.In;
    public string ChequeNo { get; set; } = string.Empty;
    public string BankName { get; set; } = string.Empty;
    public string? BranchName { get; set; }
    public string? DrawerName { get; set; }
    public string? PartyAccountCode { get; set; }
    public string? PartyName { get; set; }
    /// <summary>Party link (migration 196): kind C for IN / S for OUT,
    /// stable parties.ledger_id, and the code snapshot. Null on
    /// party-less legacy cheques, which keep working account-only.</summary>
    public string? PartyKind { get; set; }
    public long? PartyId { get; set; }
    public string? PartyCode { get; set; }
    /// <summary>Supplier settled when an IN cheque is endorsed to them
    /// (migration 196); null = account-only endorsement.</summary>
    public long? EndorsedPartyId { get; set; }
    public string? EndorsedPartyCode { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal ExchangeRate { get; set; } = 1m;
    public DateOnly? IssueDate { get; set; }
    public DateOnly DueDate { get; set; } = DateOnly.FromDateTime(AppClock.Today);
    public string Status { get; set; } = ChequeStatuses.InPortfolio;
    public string? PortfolioAccountCode { get; set; }
    public string? DepositBankAccountCode { get; set; }
    public DateOnly? DepositDate { get; set; }
    public DateOnly? ClearanceDate { get; set; }
    public string? EndorsedToAccountCode { get; set; }
    public DateOnly? BounceDate { get; set; }
    public string? BounceReason { get; set; }
    public decimal FeesAmount { get; set; }
    /// <summary>The cheque's OWN issue journal entry (Step 8: one entry
    /// per cheque, linked via migration-060 source columns with
    /// source_doc_type CHQ-ISSUE and source_doc_id = this cheque's id).
    /// Pre-Step-8 rows may still carry a batch entry shared with sibling
    /// cheques; ChequeService detects that sharing before reversing.</summary>
    public Guid? JournalEntryId { get; set; }
    public string? Notes { get; set; }
    /// <summary>The batch voucher number shown in ChqWin (migration 063;
    /// CHQ-05: previously displayed but never persisted).</summary>
    public string? BatchDocNo { get; set; }
    /// <summary>Stop-payment note recorded when an outgoing cheque is
    /// cancelled (migration 063).</summary>
    public string? CancelReason { get; set; }
}

/// <summary>Journal source-document types for cheque postings (migration
/// 060 link columns). One live entry per (type, cheque id).</summary>
public static class ChequeSourceTypes
{
    public const string Issue = "CHQ-ISSUE";
    public const string Clear = "CHQ-CLEAR";
    public const string Bounce = "CHQ-BOUNCE";
    public const string Endorse = "CHQ-ENDORSE";
    public const string Cancel = "CHQ-CANCEL";
    public const string Fee = "CHQ-FEE";
}

/// <summary>
/// One atomic cheque-bounce unit of work, planned by ChequeService and
/// executed by the repository in ONE database transaction: the cheque
/// status compare-and-swap, the optional reversal of the cheque's own
/// issue entry, every compensating/fee GL entry, and the audit row
/// commit or roll back together — a crash or GL failure can never
/// strand a Bounced cheque without its GL (or GL without the status).
/// For a collected (Cleared) cheque <see cref="ReverseEntryId"/> is
/// null and <see cref="Entries"/> carries the clawback
/// (Dr Party / Cr deposit bank) plus any fee entry; the repository
/// re-verifies the posted CHQ-CLEAR entry inside the transaction.
/// </summary>
public sealed record ChequeBouncePlan(
    Guid CompanyGuid,
    string ExpectedStatus,
    Guid? ReverseEntryId,
    string? ReversalDetails,
    IReadOnlyList<GlDocumentRequest> Entries);

/// <summary>
/// One atomic cheque-transition unit of work (collect/clear, endorse,
/// cancel — the bounce twin), planned by ChequeService and executed by
/// the repository in ONE database transaction: the cheque status
/// compare-and-swap (with the transition fields), the GL effect and
/// the audit row commit or roll back together — a crash or GL failure
/// can never strand a Cleared/Endorsed/Cancelled cheque without its GL
/// (or GL without the status), and no compensating status rollback is
/// ever needed.
///
/// GL semantics: when <see cref="ReverseEntryId"/> is set and
/// <see cref="ReverseOnlyIfUnshared"/> is false, that entry is
/// reversed and every entry in <see cref="Entries"/> is posted. When
/// <see cref="ReverseOnlyIfUnshared"/> is true (cancel), the sharing
/// count is re-read INSIDE the transaction: an entry referenced by
/// this cheque alone is reversed outright and <see cref="Entries"/>
/// is skipped; a historical batch entry shared with siblings is left
/// untouched and <see cref="Entries"/> carries the per-cheque
/// compensating entry instead. With no <see cref="ReverseEntryId"/>
/// (clear/endorse) <see cref="Entries"/> is simply posted.
/// </summary>
public sealed record ChequeTransitionPlan(
    Guid CompanyGuid,
    string ExpectedStatus,
    string TargetStatus,
    Guid? ReverseEntryId,
    bool ReverseOnlyIfUnshared,
    string? ReversalDetails,
    IReadOnlyList<GlDocumentRequest> Entries,
    string AuditAction,
    string AuditDetails,
    // Cleared-cheque reversal (un-clear): the repository resolves the
    // cheque's one posted CHQ-CLEAR entry inside the transaction and
    // reverses it as a linked compensating entry dated
    // ReversalDate, so GL nets without rewriting the clearance.
    bool ReverseClearanceEntry = false,
    DateOnly? ReversalDate = null,
    // Endorse-to-supplier settlement: when set, the repository writes
    // the supplier party debit + FIFO allocation linked to the
    // CHQ-ENDORSE entry inside the same transaction.
    string? EndorsedPartyCode = null);
}

// ========== Recon.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>
/// One open (posted, not fully settled) sales or purchase document.
/// OpenAmount is what can still be allocated: total minus paid_amount.
/// paid_amount is the single source of truth for settlement: the allocation
/// transaction increases it, and Allocated merely reports how much of it came
/// through payment allocations (informational, never subtracted twice).
/// </summary>
public sealed record OpenDocumentRow(
    long DocId,
    string DocTable,
    string DocNo,
    DateOnly DocDate,
    long PartyId,
    string? PartyName,
    string CurrencyCode,
    decimal Total,
    decimal Paid,
    decimal Allocated,
    DateOnly? DueDate = null,
    // Withholding tax (W1, migration 114): the part of a purchase
    // invoice's total that was withheld at posting. It is owed to the
    // tax authority, never to the supplier, so it is NOT allocatable:
    // paying (Total − Withholding − Paid) settles the invoice fully.
    decimal Withholding = 0m)
{
    public decimal OpenAmount => Total - Withholding - Paid;

    /// <summary>FIFO ordering basis for allocation suggestions (W8):
    /// the due date when the document carries one (sales documents,
    /// migration 095), else the document date.</summary>
    public DateOnly FifoDate => DueDate ?? DocDate;
}

/// <summary>
/// One party-ledger payment entry (credit side for customers, debit side for
/// suppliers) with the part already consumed by allocations.
/// </summary>
public sealed record UnallocatedPaymentRow(
    long LedgerId,
    DateOnly EntryDate,
    string? DocKind,
    string? DocNo,
    long PartyId,
    string? Note,
    decimal Amount,
    decimal Allocated,
    string? PartyName = null,
    string CurrencyCode = "",
    // Advances (migrations 110/165): an 'ADV' ledger entry is a party
    // advance. For suppliers PoDocId/PoDocNo name its PO and the row
    // may only be allocated to invoices of that PO; for customers it
    // is an independent liability (2206) allocatable to the customer's
    // sales invoices, and Refunded is the part already paid back out
    // (customer_advance_refunds), which is never available again.
    bool IsAdvance = false,
    long? PoDocId = null,
    string? PoDocNo = null,
    decimal Refunded = 0m)
{
    public decimal Available => Amount - Allocated - Refunded;
}
}

// ========== GlPosting.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>One GL line requested by a document posting, by account CODE.
/// The code is resolved against the canonical chart inside the posting
/// transaction; an unresolvable code fails the whole posting (ACC-5011).</summary>
public sealed record GlLineRequest(
    string AccountCode, decimal Debit, decimal Credit,
    string? CostCenter = null, string? Note = null,
    // Project dimension (migration 223): projects.project_code for
    // the company; GlPosting validates it (ACC-5038) and persists it
    // on journal_entry_lines so project cost/WIP/margin tie to GL.
    string? ProjectCode = null);

/// <summary>A document posting request: header data plus balanced lines.
/// SourceDocType / SourceDocId / SourceDocNo link the created journal
/// entry back to its source document (migration 060).</summary>
public sealed record GlDocumentRequest(
    Guid CompanyId,
    DateOnly EntryDate,
    string Description,
    string SourceDocType,
    string SourceDocId,
    string SourceDocNo,
    string CurrencyCode,
    decimal ExchangeRate,
    IReadOnlyList<GlLineRequest> Lines);

/// <summary>Result of a document GL posting: the real journal entry.</summary>
public sealed record GlPostingResult(Guid JournalEntryId, string DocumentNumber)
{
    /// <summary>Budget warnings produced by BudgetGuard in Warn mode
    /// (Phase B 055); empty when no Active budget warned. A Stop-mode
    /// budget never reaches a result — it throws ACC-5018/5019.</summary>
    public IReadOnlyList<BudgetWarning> BudgetWarnings { get; init; } = Array.Empty<BudgetWarning>();
}
}

// ========== FixedAsset.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>Depreciation methods supported by the asset register.</summary>
public static class DepreciationMethods
{
    public const string StraightLine = "StraightLine";
    public const string DecliningBalance = "DecliningBalance";

    public static readonly IReadOnlyList<string> All = new[] { StraightLine, DecliningBalance };
}

/// <summary>Asset kinds: tangible fixed assets and intangible assets
/// (amortized with the same schedule engine).</summary>
public static class AssetKinds
{
    public const string Fixed = "Fixed";
    public const string Intangible = "Intangible";
    public static readonly IReadOnlyList<string> All = new[] { Fixed, Intangible };
}

/// <summary>Fixed-asset lifecycle statuses.</summary>
public static class AssetStatuses
{
    public const string Active = "Active";
    public const string Disposed = "Disposed";
    public const string FullyDepreciated = "FullyDepreciated";

    public static readonly IReadOnlyList<string> All = new[] { Active, Disposed, FullyDepreciated };
}

/// <summary>One persisted calendar year of an asset depreciation schedule.</summary>
public sealed record FixedAssetScheduleRow(
    Guid AssetId, int CalendarYear, decimal Depreciation,
    decimal Accumulated, decimal BookValue, decimal PostedDepreciation = 0m,
    Guid? JournalEntryId = null);

/// <summary>A registered fixed asset with its own GL accounts and
/// depreciation rate. Its calendar depreciation schedule is persisted
/// (fixed_asset_depreciation_schedule) so future years survive edits,
/// restarts and backup/restore; the calculator below is the single
/// deterministic source both the service and repository use.</summary>
public sealed class FixedAsset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Class { get; set; }
    public string Kind { get; set; } = AssetKinds.Fixed;
    public DateOnly PurchaseDate { get; set; } = DateOnly.FromDateTime(AppClock.Today);
    public decimal Cost { get; set; }
    public decimal SalvageValue { get; set; }
    public int UsefulLifeYears { get; set; } = 5;
    public string DepreciationMethod { get; set; } = DepreciationMethods.StraightLine;
    public string? Location { get; set; }
    public string Status { get; set; } = AssetStatuses.Active;
    public string? Notes { get; set; }

    // Per-asset GL accounts and rate (migration 207). Blank accounts
    // fall back to the canonical chart accounts at save time
    // (1102 fixed assets / 1190 accumulated depreciation / 505
    // depreciation expense) and are then stored explicitly, so a
    // later chart change never silently re-points an old asset.
    // DepreciationRatePercent is the annual rate entered per asset:
    // straight-line applies it to (cost - salvage),
    // declining-balance to the opening book value. Null derives the
    // rate from useful life (100/life straight, 200/life declining).
    public string? AssetAccountCode { get; set; }
    public string? AccumulatedAccountCode { get; set; }
    public string? ExpenseAccountCode { get; set; }
    public decimal? DepreciationRatePercent { get; set; }

    /// <summary>Accumulated depreciation of this asset today (capped
    /// at disposal), for the register row display.</summary>
    public decimal AccumulatedToday => AssetDepreciation.Accumulated(
        this, DisposalDate ?? DateOnly.FromDateTime(AppClock.Today));

    /// <summary>Book value of this asset today, for the register row.</summary>
    public decimal BookValueToday => Cost - AccumulatedToday;

    // Acquisition/disposal GL state (migration 179): the counterpart
    // account the acquisition credited (payable/cash/bank/opening
    // equity) and the live AST-ACQ journal; disposal mirrors it with
    // the proceeds account and the live AST-DISP journal. A journal id
    // is present exactly while that posting stands (reversal clears
    // it), which is what the posting guards key on.
    public string? AcquisitionAccountCode { get; set; }
    public Guid? AcquisitionJournalId { get; set; }
    public DateOnly? DisposalDate { get; set; }
    public decimal? DisposalProceeds { get; set; }
    public string? DisposalAccountCode { get; set; }
    public Guid? DisposalJournalId { get; set; }

    // Phenix P1 asset dimensions (migration 224): class card link,
    // branch / cost centre / custodian. Location stays free text;
    // transfers between these are logged in asset_transfers.
    public Guid? AssetClassId { get; set; }
    public string? BranchCode { get; set; }
    public string? CostCenterCode { get; set; }
    public string? Custodian { get; set; }
}

/// <summary>Asset class card (migration 224): depreciation and GL
/// account defaults a new asset of the class inherits; the asset
/// may still override per card.</summary>
public sealed class AssetClass
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string? NameAr { get; set; }
    public string DepreciationMethod { get; set; } = DepreciationMethods.StraightLine;
    public int UsefulLifeYears { get; set; } = 5;
    public decimal SalvagePct { get; set; }
    public string? AssetAccountCode { get; set; }
    public string? AccumulatedAccountCode { get; set; }
    public string? ExpenseAccountCode { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Applies class defaults to a new asset: method, life,
    /// salvage percent of cost and blank GL accounts.</summary>
    public void ApplyDefaults(FixedAsset asset)
    {
        asset.AssetClassId = Id;
        asset.Class = Code;
        asset.DepreciationMethod = DepreciationMethod;
        asset.UsefulLifeYears = UsefulLifeYears;
        if (asset.SalvageValue == 0m && SalvagePct > 0m)
            asset.SalvageValue = Math.Round(asset.Cost * SalvagePct / 100m, 2, MidpointRounding.AwayFromZero);
        asset.AssetAccountCode ??= AssetAccountCode;
        asset.AccumulatedAccountCode ??= AccumulatedAccountCode;
        asset.ExpenseAccountCode ??= ExpenseAccountCode;
    }
}

/// <summary>One logged asset transfer (migration 224).</summary>
public sealed record AssetTransfer(
    Guid Id, Guid AssetId, DateOnly TransferDate,
    string? FromLocation, string? ToLocation,
    string? FromBranchCode, string? ToBranchCode,
    string? FromCostCenterCode, string? ToCostCenterCode,
    string? FromCustodian, string? ToCustodian,
    string? Notes, string? CreatedBy);

/// <summary>
/// Deterministic depreciation engine shared by the application
/// service (display/posting amounts) and the repository (persisted
/// calendar schedule). Straight-line spreads (cost - salvage) at the
/// asset rate; declining-balance applies the rate to the opening
/// book value of each anniversary year. Depreciation is pro-rated
/// by whole elapsed months, capped so accumulated depreciation
/// never exceeds (cost - salvage) — with zero salvage it stops
/// exactly when accumulated equals cost — and the final year of
/// the effective life lands exactly on salvage value.
/// </summary>
public static class AssetDepreciation
{
    public const string DefaultAssetAccount = "1102";
    public const string DefaultAccumulatedAccount = "1190";
    public const string DefaultExpenseAccount = "505";

    public static string AssetAccount(FixedAsset asset)
        => string.IsNullOrWhiteSpace(asset.AssetAccountCode) ? DefaultAssetAccount : asset.AssetAccountCode.Trim();
    public static string AccumulatedAccount(FixedAsset asset)
        => string.IsNullOrWhiteSpace(asset.AccumulatedAccountCode) ? DefaultAccumulatedAccount : asset.AccumulatedAccountCode.Trim();
    public static string ExpenseAccount(FixedAsset asset)
        => string.IsNullOrWhiteSpace(asset.ExpenseAccountCode) ? DefaultExpenseAccount : asset.ExpenseAccountCode.Trim();

    /// <summary>Annual rate actually applied, percent.</summary>
    public static decimal EffectiveRatePercent(FixedAsset asset)
        => asset.DepreciationRatePercent
           ?? (asset.DepreciationMethod == DepreciationMethods.DecliningBalance
               ? 200m / Math.Max(1, asset.UsefulLifeYears)
               : 100m / Math.Max(1, asset.UsefulLifeYears));

    /// <summary>Years until fully depreciated. A straight-line rate
    /// defines its own life (10% = 10 years); declining-balance
    /// keeps the entered useful life as its final year so the book
    /// value still lands on salvage instead of asymptoting.</summary>
    public static int EffectiveLifeYears(FixedAsset asset)
    {
        if (asset.DepreciationRatePercent is decimal rate && rate > 0
            && asset.DepreciationMethod == DepreciationMethods.StraightLine)
            return Math.Clamp((int)Math.Ceiling(100m / rate), 1, 120);
        return Math.Clamp(asset.UsefulLifeYears, 1, 120);
    }

    /// <summary>Calendar-year schedule from the purchase year until
    /// accumulated depreciation reaches (cost - salvage): each row
    /// is that calendar year's depreciation, the running accumulated
    /// total at 31 December, and the closing book value. This is
    /// exactly the lower-table shape specified (asset, cost, 2023,
    /// 2024, 2025, 2026, accumulated) and the rows persisted for
    /// future years.</summary>
    public static IReadOnlyList<FixedAssetScheduleRow> BuildCalendarSchedule(FixedAsset asset)
    {
        var rows = new List<FixedAssetScheduleRow>();
        var depreciable = Math.Max(0m, asset.Cost - asset.SalvageValue);
        var previousAccumulated = 0m;
        var lastYear = asset.PurchaseDate.Year + EffectiveLifeYears(asset) + 1;
        for (var year = asset.PurchaseDate.Year; year <= lastYear; year++)
        {
            var accumulated = Accumulated(asset, new DateOnly(year, 12, 31));
            rows.Add(new FixedAssetScheduleRow(
                asset.Id, year,
                Round(accumulated - previousAccumulated),
                accumulated,
                Round(asset.Cost - accumulated)));
            previousAccumulated = accumulated;
            if (accumulated >= depreciable)
                break;
        }
        return rows;
    }

    /// <summary>Accumulated depreciation at a date, pro-rated by
    /// whole elapsed months and capped at (cost - salvage).</summary>
    public static decimal Accumulated(FixedAsset asset, DateOnly asOf)
    {
        var months = WholeMonthsBetween(asset.PurchaseDate, asOf);
        if (months <= 0 || asset.Cost <= asset.SalvageValue)
            return 0m;
        var lifeYears = EffectiveLifeYears(asset);
        var maxMonths = lifeYears * 12;
        if (months > maxMonths)
            months = maxMonths;

        var accumulated = 0m;
        var book = asset.Cost;
        var month = 0;
        while (month < months)
        {
            var yearIndex = month / 12 + 1;
            var monthly = YearlyDepreciation(asset, book, yearIndex, lifeYears) / 12m;
            var monthsThisYear = Math.Min(12, months - month);
            var dep = monthly * monthsThisYear;
            if (month + monthsThisYear >= maxMonths)
                dep = book - asset.SalvageValue;
            dep = Math.Min(dep, book - asset.SalvageValue);
            accumulated += dep;
            book -= dep;
            month += monthsThisYear;
        }
        return Round(Math.Min(accumulated, asset.Cost - asset.SalvageValue));
    }

    public static decimal BookValue(FixedAsset asset, DateOnly asOf)
        => Round(asset.Cost - Accumulated(asset, asOf));

    private static decimal YearlyDepreciation(FixedAsset asset, decimal openingBook, int year, int lifeYears)
    {
        var depreciable = openingBook - asset.SalvageValue;
        if (depreciable <= 0)
            return 0m;
        if (year >= lifeYears)
            return depreciable; // final year: land exactly on salvage value
        var rate = EffectiveRatePercent(asset) / 100m;
        return asset.DepreciationMethod switch
        {
            DepreciationMethods.StraightLine =>
                Math.Min((asset.Cost - asset.SalvageValue) * rate, depreciable),
            DepreciationMethods.DecliningBalance =>
                Math.Min(openingBook * rate, depreciable),
            _ => throw new InvalidOperationException($"Unknown depreciation method '{asset.DepreciationMethod}'.")
        };
    }

    private static int WholeMonthsBetween(DateOnly from, DateOnly to)
    {
        if (to <= from)
            return 0;
        // Inclusive end: 31 December completes the twelfth month of
        // an asset bought 1 January (the calendar schedule reads
        // accumulated at 31 December), and the day before a monthly
        // anniversary completes that month. Counting to+1 day makes
        // both true while anniversaries themselves stay exact.
        var end = to.AddDays(1);
        var months = (end.Year - from.Year) * 12 + (end.Month - from.Month);
        if (end.Day < from.Day)
            months--;
        return Math.Max(0, months);
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
}
