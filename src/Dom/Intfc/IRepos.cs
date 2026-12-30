// Repository contracts: HR, CRM, reconciliation/journal/cheque/budget.
// Merged 2026-12-25 (architecture/file-budget stage): IHrR.cs, ICrmR.cs, IReconRepo.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using ShouTech.Domain.Entities;

// ========== IHrR.cs ==========
namespace ShouTech.Domain.Interfaces
{
/// <summary>HR / Payroll persistence (migration 065, design
/// docs/BUILD_HR_DESIGN.md). HR lives in the party world, so every
/// method keys the company by its CODE — the key parties / sales_reps
/// use — unlike the journal-world repositories, which key by Guid.
/// The one journal touchpoint (payroll posting) resolves the Guid
/// inside its transaction and posts through GlPosting.</summary>
public interface IHrRepository
{
    // ---- Organisation masters -------------------------------------------
    Task<IReadOnlyList<HrDepartment>> GetDepartmentsAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveDepartmentAsync(string companyId, HrDepartment department, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteDepartmentAsync(string companyId, Guid departmentId, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HrDesignation>> GetDesignationsAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveDesignationAsync(string companyId, HrDesignation designation, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteDesignationAsync(string companyId, Guid designationId, string userId, CancellationToken cancellationToken = default);

    // ---- Employees ---------------------------------------------------------
    Task<IReadOnlyList<HrEmployee>> GetEmployeesAsync(string companyId, string? status = null, CancellationToken cancellationToken = default);
    Task<HrEmployee?> GetEmployeeAsync(string companyId, Guid employeeId, CancellationToken cancellationToken = default);
    Task SaveEmployeeAsync(string companyId, HrEmployee employee, string userId, CancellationToken cancellationToken = default);
    Task<string> NextEmployeeCodeAsync(string companyId, CancellationToken cancellationToken = default);
    Task SoftDeleteEmployeeAsync(string companyId, Guid employeeId, string userId, CancellationToken cancellationToken = default);

    // ---- Attendance ----------------------------------------------------------
    Task<IReadOnlyList<HrAttendanceRecord>> GetAttendanceAsync(string companyId, int year, int month, CancellationToken cancellationToken = default);
    /// <summary>Bulk upsert of one month's records in ONE transaction
    /// (unique key company+employee+date makes re-saving idempotent).</summary>
    Task SaveAttendanceBatchAsync(string companyId, IReadOnlyList<HrAttendanceRecord> records, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HrAttendanceSummaryRow>> GetAttendanceSummaryAsync(string companyId, int year, int month, CancellationToken cancellationToken = default);

    // ---- Leave -----------------------------------------------------------------
    /// <summary>The company's leave types; seeds the design's neutral
    /// defaults on first use for the company.</summary>
    Task<IReadOnlyList<HrLeaveType>> GetLeaveTypesAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveLeaveTypeAsync(string companyId, HrLeaveType leaveType, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteLeaveTypeAsync(string companyId, Guid leaveTypeId, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HrLeaveBalance>> GetLeaveBalancesAsync(string companyId, int year, CancellationToken cancellationToken = default);
    /// <summary>Upserts one allocation (allocated_days) for
    /// employee × type × year; used_days is never touched here.</summary>
    Task AllocateLeaveAsync(string companyId, Guid employeeId, Guid leaveTypeId, int year, decimal allocatedDays, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HrLeaveApplication>> GetLeaveApplicationsAsync(string companyId, string? status = null, CancellationToken cancellationToken = default);
    Task SaveLeaveApplicationAsync(string companyId, HrLeaveApplication application, string userId, CancellationToken cancellationToken = default);
    /// <summary>Approval in ONE transaction: status re-check, balance
    /// check (HR-1003 unless allowOverride — the service passes it only
    /// when the caller holds HR.LEAVE.OVERRIDE), balance deduction, and
    /// Leave attendance rows for the application's days.</summary>
    Task ApproveLeaveAsync(string companyId, Guid applicationId, bool allowOverride, string userId, CancellationToken cancellationToken = default);
    Task RejectLeaveAsync(string companyId, Guid applicationId, string? notes, string userId, CancellationToken cancellationToken = default);
    /// <summary>Cancels an application; an approved one restores its
    /// balance and removes exactly the attendance rows it created.</summary>
    Task CancelLeaveAsync(string companyId, Guid applicationId, string userId, CancellationToken cancellationToken = default);

    // ---- Salary components / structures / assignments -------------------------
    /// <summary>The company's component catalog; seeds the design's
    /// neutral starter set (all rates zero) on first use.</summary>
    Task<IReadOnlyList<HrSalaryComponent>> GetComponentsAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveComponentAsync(string companyId, HrSalaryComponent component, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteComponentAsync(string companyId, Guid componentId, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HrSalaryStructure>> GetStructuresAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveStructureAsync(string companyId, HrSalaryStructure structure, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteStructureAsync(string companyId, Guid structureId, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HrSalaryAssignment>> GetAssignmentsAsync(string companyId, CancellationToken cancellationToken = default);
    /// <summary>Saves an assignment; activating one deactivates the
    /// previous active assignment for the same employee (or
    /// designation), and an employee assignment syncs the employee
    /// card's base salary / currency convenience copy.</summary>
    Task SaveAssignmentAsync(string companyId, HrSalaryAssignment assignment, string userId, CancellationToken cancellationToken = default);
    Task DeactivateAssignmentAsync(string companyId, Guid assignmentId, string userId, CancellationToken cancellationToken = default);

    // ---- Payroll runs -------------------------------------------------------------
    /// <summary>Generates (or regenerates) the Draft run for a period:
    /// payslips for every eligible Active employee through the pure
    /// PayrollCalculator. A Posted run refuses with HR-1005.</summary>
    Task<HrPayrollRun> GenerateRunAsync(string companyId, int year, int month, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HrPayrollRun>> GetRunsAsync(string companyId, CancellationToken cancellationToken = default);
    Task<HrPayrollRun?> GetRunAsync(string companyId, Guid runId, CancellationToken cancellationToken = default);
    /// <summary>Replaces a DRAFT payslip's lines (exceptional-item
    /// editing) and recomputes payslip + run totals in one transaction.
    /// System lines must come back unchanged (HR-1006 otherwise).</summary>
    Task UpdatePayslipLinesAsync(string companyId, Guid payslipId, IReadOnlyList<HrPayslipLine> lines, string userId, CancellationToken cancellationToken = default);
    /// <summary>Posts a Draft run: payslips finalize and the totals post
    /// to GL through GlPosting per the component account mapping
    /// (design section 5), in ONE transaction. Returns the journal
    /// document number.</summary>
    Task<string> PostRunAsync(string companyId, Guid runId, string userId, CancellationToken cancellationToken = default);
    /// <summary>Reverses a Posted run's GL entry (GlPosting reversal)
    /// and re-opens the run + payslips to Draft, in ONE transaction.
    /// Returns the reversal journal document number.</summary>
    Task<string> ReverseRunAsync(string companyId, Guid runId, string userId, CancellationToken cancellationToken = default);

    // ---- Employee loans / advances (migration 152, stage 7) --------------------------
    /// <summary>All loans with posted-recovery totals resolved.</summary>
    Task<IReadOnlyList<HrEmployeeLoan>> GetLoansAsync(string companyId, CancellationToken cancellationToken = default);
    /// <summary>Disburses a loan in ONE transaction: the loan row plus
    /// Dr receivable / Cr payment account through GlPosting. Returns
    /// the journal document number. HR-1015 on invalid data.</summary>
    Task<string> CreateLoanAsync(string companyId, HrEmployeeLoan loan, string userId, CancellationToken cancellationToken = default);
    /// <summary>Cancels a loan with no recoveries by reversing its
    /// disbursement journal. Returns the reversal document number.</summary>
    Task<string> CancelLoanAsync(string companyId, Guid loanId, string userId, CancellationToken cancellationToken = default);

    // ---- End-of-service / final settlement (migration 173) -----------------------------
    Task<IReadOnlyList<HrFinalSettlement>> GetSettlementsAsync(string companyId, CancellationToken cancellationToken = default);
    /// <summary>Computes and stores a DRAFT final settlement snapshot
    /// (EOS tiers from payroll settings + unused paid leave + unpaid
    /// final-period salary - outstanding loans/advances). The caller
    /// supplies employee, termination date/reason, EOS factor percent
    /// and other earnings/deductions; every computed amount is the
    /// repository's. One live (Draft/Posted) settlement per employee.</summary>
    Task<HrFinalSettlement> CreateSettlementAsync(string companyId, HrFinalSettlement settlement, string userId, CancellationToken cancellationToken = default);
    /// <summary>Posts a Draft settlement in ONE transaction: GL
    /// through GlPosting, loan recoveries (loans settle), paid-leave
    /// balances consumed, employee terminated. Returns journal doc no.</summary>
    Task<string> PostSettlementAsync(string companyId, Guid settlementId, string userId, CancellationToken cancellationToken = default);
    /// <summary>Reverses a Posted settlement: GL reversal, recoveries
    /// marked Reversed (loans re-open), leave restored, employee
    /// status restored. Returns the reversal journal doc no.</summary>
    Task<string> ReverseSettlementAsync(string companyId, Guid settlementId, string userId, CancellationToken cancellationToken = default);
    /// <summary>Deletes a Draft settlement (never posted, no GL).</summary>
    Task DeleteDraftSettlementAsync(string companyId, Guid settlementId, string userId, CancellationToken cancellationToken = default);

    // ---- Reports ---------------------------------------------------------------------
    Task<IReadOnlyList<HrPayrollDeptRow>> GetPayrollSummaryByDeptAsync(string companyId, Guid runId, CancellationToken cancellationToken = default);

    // ---- Formula engine (migration 148) ----------------------------------------------
    /// <summary>The company's payroll settings; absent row = Fixed30.</summary>
    Task<HrPayrollSettings> GetPayrollSettingsAsync(string companyId, CancellationToken cancellationToken = default);
    Task SavePayrollSettingsAsync(string companyId, HrPayrollSettings settings, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HrTaxSlabTable>> GetSlabTablesAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveSlabTableAsync(string companyId, HrTaxSlabTable table, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteSlabTableAsync(string companyId, Guid tableId, string userId, CancellationToken cancellationToken = default);
    /// <summary>Bank-payment rows for a POSTED run (HR-1014 otherwise).</summary>
    Task<IReadOnlyList<HrBankFileRow>> GetBankFileRowsAsync(string companyId, Guid runId, CancellationToken cancellationToken = default);
}
}

// ========== ICrmR.cs ==========
namespace ShouTech.Domain.Interfaces
{
/// <summary>CRM persistence (migration 057). CRM lives in the party
/// world, so every method keys the company by its CODE — the key
/// parties / sales_reps are written with — unlike the journal-world
/// repositories, which key by Guid. The one deliberate exception is the
/// quotation document row (see CreateQuotationAsync): the step-9 chain
/// requires the Guid company key on sales_documents, and InvRepo.Load
/// accepts both keys, so the Guid-keyed row stays openable in
/// InvoiceWin (decision C3, docs/BUILD_PHASEB_054.md).
///
/// NO entitlement gate exists here by design: licensing/entitlement
/// work is postponed by the owner, and CRM is governed by the CRM.*
/// RBAC permissions only. Entitlement gating arrives with the
/// postponed licensing work.</summary>
public interface ICrmRepository
{
    // ---- Stages / lost reasons (per-company configuration) --------------
    /// <summary>The company's stages in sequence order. Seeds the
    /// design's default pipeline on first use for the company.</summary>
    Task<IReadOnlyList<CrmStage>> GetStagesAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveStageAsync(string companyId, CrmStage stage, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteStageAsync(string companyId, Guid stageId, string userId, CancellationToken cancellationToken = default);

    /// <summary>The company's lost reasons. Seeds the design's six
    /// defaults on first use for the company.</summary>
    Task<IReadOnlyList<CrmLostReason>> GetLostReasonsAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveLostReasonAsync(string companyId, CrmLostReason reason, string userId, CancellationToken cancellationToken = default);

    // ---- Leads -------------------------------------------------------------
    Task<IReadOnlyList<CrmLead>> GetLeadsAsync(string companyId, string? status = null, CancellationToken cancellationToken = default);
    Task<CrmLead?> GetLeadAsync(string companyId, Guid leadId, CancellationToken cancellationToken = default);
    /// <summary>Saves a lead. Throws CRM-9007 when the lead's email or
    /// phone matches another lead or an existing party (duplicate
    /// detection, gap G1) — checked inside the save transaction.</summary>
    Task SaveLeadAsync(string companyId, CrmLead lead, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteLeadAsync(string companyId, Guid leadId, string userId, CancellationToken cancellationToken = default);

    /// <summary>Finds a duplicate for a lead: the same email OR phone
    /// (phone/mobile cross-checked) on another lead or on an existing
    /// party of the company. The lead's own row (lead.Id) is excluded.
    /// Null when there is no match.</summary>
    Task<CrmDuplicateMatch?> FindLeadDuplicateAsync(string companyId, CrmLead lead, CancellationToken cancellationToken = default);

    /// <summary>Lead conversion (ONE transaction): creates the party in
    /// the unified master (parties, kind C, with its ledger_id assigned
    /// exactly like MasterCardRepository assigns it — no second party
    /// store), creates the opportunity at the first Open stage, stamps
    /// both conversion links on the lead and sets its status Converted.
    /// Throws CRM-9001 when the lead is already converted.</summary>
    Task<CrmConversionResult> ConvertLeadAsync(string companyId, Guid leadId, string userId, string currencyCode, CancellationToken cancellationToken = default);

    /// <summary>Lead conversion linked to an EXISTING party (gap G2):
    /// no new party is inserted; the opportunity is created against
    /// <paramref name="existingPartyId"/> and the lead is stamped with
    /// that party. Throws CRM-9004 when the party does not exist for
    /// the company.</summary>
    Task<CrmConversionResult> ConvertLeadToExistingPartyAsync(string companyId, Guid leadId, Guid existingPartyId, string userId, string currencyCode, CancellationToken cancellationToken = default);

    // ---- Opportunities -------------------------------------------------------
    Task<IReadOnlyList<CrmOpportunity>> GetOpportunitiesAsync(string companyId, CancellationToken cancellationToken = default);
    Task<CrmOpportunity?> GetOpportunityAsync(string companyId, Guid oppId, CancellationToken cancellationToken = default);

    /// <summary>Creates or updates an opportunity. Creation places it at
    /// its stage (defaulting probability from the stage when the caller
    /// left it at 0 on a fresh record) and writes the creation history
    /// row; updates never move the stage (stage moves go through
    /// MoveStageAsync so history is complete). The opportunity's Items
    /// (migration 092) are replaced in the SAME transaction, and when
    /// items exist ExpectedAmount is stored as the items total.</summary>
    Task SaveOpportunityAsync(string companyId, CrmOpportunity opportunity, string userId, CancellationToken cancellationToken = default);

    /// <summary>The opportunity's live items in line order.</summary>
    Task<IReadOnlyList<CrmOpportunityItem>> GetOpportunityItemsAsync(string companyId, Guid oppId, CancellationToken cancellationToken = default);
    Task SoftDeleteOpportunityAsync(string companyId, Guid oppId, string userId, CancellationToken cancellationToken = default);

    /// <summary>Moves an opportunity to a stage in ONE transaction:
    /// updates stage + probability (the stage default unless an
    /// explicit probability is given), records lost reason/notes when
    /// the target is a Lost stage (required there, CRM-9006), and
    /// appends the stage-history row.</summary>
    Task MoveStageAsync(string companyId, Guid oppId, Guid toStageId, decimal? probability,
        Guid? lostReasonId, string? lostNotes, string userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CrmStageHistoryEntry>> GetStageHistoryAsync(string companyId, Guid oppId, CancellationToken cancellationToken = default);

    /// <summary>The pipeline board: every stage (sequence order) with
    /// its live opportunities and per-column raw/weighted totals.</summary>
    Task<CrmPipelineBoard> GetPipelineAsync(string companyId, CancellationToken cancellationToken = default);

    // ---- Documents (quotation link, decision C3) ------------------------------
    /// <summary>Creates a Quotation-kind draft document for the
    /// opportunity's party and links it (ONE transaction): a
    /// sales_documents row with doc_kind 'QUO', status Draft, the
    /// company's GUID key (chain-compatible; InvRepo.Load accepts both
    /// keys), party = the opportunity party's ledger_id, plus the
    /// crm_opportunity_documents link. Per Step 5 a quotation has NO
    /// effects: this writes no party_ledger, journal or stock rows.
    /// Throws CRM-9004 when the opportunity has no party or the
    /// company's Guid cannot be resolved. Lines: explicit
    /// <paramref name="lines"/> win; otherwise the quotation is built
    /// from the opportunity's items (migration 092, discount/tax
    /// carried); only an item-less opportunity falls back to the
    /// title x expected-amount line. The document number comes from
    /// the document_number_sequences mechanism (migration 075, the
    /// InvRepo allocation pattern — never COUNT(*)+1), the exchange
    /// rate is resolved through FxRates for the opportunity currency
    /// (0 = unresolved when no rate exists anywhere, never a
    /// fabricated 1), and <paramref name="validTill"/> is stored on
    /// the quotation header when given.</summary>
    Task<CrmQuotationResult> CreateQuotationAsync(string companyId, Guid oppId, string userId,
        IReadOnlyList<CrmQuotationLine>? lines = null, DateOnly? validTill = null, CancellationToken cancellationToken = default);

    /// <summary>Records an opportunity &lt;-&gt; document link for a document
    /// that already exists (e.g. the order/invoice the step-9 chain
    /// produced from a linked quotation). Idempotent per document.</summary>
    Task LinkDocumentAsync(string companyId, Guid oppId, string linkType, long docId, string userId, CancellationToken cancellationToken = default);

    /// <summary>The opportunity's linked documents with live header
    /// facts (number, status, total) from sales_documents.</summary>
    Task<IReadOnlyList<CrmOpportunityDocument>> GetOpportunityDocumentsAsync(string companyId, Guid oppId, CancellationToken cancellationToken = default);

    // ---- Activities -------------------------------------------------------------
    Task<IReadOnlyList<CrmActivity>> GetActivitiesAsync(string companyId, bool openOnly = false, CancellationToken cancellationToken = default);

    /// <summary>Planned activities whose due moment is before
    /// <paramref name="asOf"/> ('yyyy-MM-dd' or 'yyyy-MM-dd HH:mm') —
    /// the overdue worklist data.</summary>
    Task<IReadOnlyList<CrmActivity>> GetOverdueActivitiesAsync(string companyId, string asOf, CancellationToken cancellationToken = default);

    /// <summary>Activities attached to one lead / opportunity / party.</summary>
    Task<IReadOnlyList<CrmActivity>> GetActivitiesForAsync(string companyId, Guid? leadId, Guid? oppId, Guid? partyId, CancellationToken cancellationToken = default);
    Task SaveActivityAsync(string companyId, CrmActivity activity, string userId, CancellationToken cancellationToken = default);

    /// <summary>Completes a Planned activity (status Done, completed_at
    /// stamped, result notes kept) in one transaction.</summary>
    Task CompleteActivityAsync(string companyId, Guid activityId, string? resultNotes, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteActivityAsync(string companyId, Guid activityId, string userId, CancellationToken cancellationToken = default);

    // ---- Campaigns (migration 105, sales Level 3) -------------------------------
    /// <summary>The company's campaigns in name order.</summary>
    Task<IReadOnlyList<CrmCampaign>> GetCampaignsAsync(string companyId, CancellationToken cancellationToken = default);
    Task SaveCampaignAsync(string companyId, CrmCampaign campaign, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteCampaignAsync(string companyId, Guid campaignId, string userId, CancellationToken cancellationToken = default);

    /// <summary>Outcome roll-up per campaign: linked leads, linked
    /// opportunities, and the expected amount of linked opportunities
    /// whose stage type is Won.</summary>
    Task<IReadOnlyList<CrmCampaignOutcome>> GetCampaignOutcomesAsync(string companyId, CancellationToken cancellationToken = default);

    // ---- Service requests (stage 8, migration 153) ---------------------------
    /// <summary>Service requests in worklist order (open first, then due
    /// date and priority). openOnly keeps Open/InProgress/WaitingCustomer.</summary>
    Task<IReadOnlyList<CrmServiceRequest>> GetServiceRequestsAsync(string companyId, bool openOnly = false, CancellationToken cancellationToken = default);

    /// <summary>Creates or updates a service request in ONE transaction:
    /// party (customer or supplier), warranty and contract links are
    /// verified for the company, a blank request number is allocated
    /// from the document-number sequence, duplicate numbers and
    /// reopening a Closed/Cancelled request are CRM-9009, and the linked
    /// follow-up activity is kept in step.</summary>
    Task SaveServiceRequestAsync(string companyId, CrmServiceRequest request, string userId, CancellationToken cancellationToken = default);
    Task SoftDeleteServiceRequestAsync(string companyId, Guid requestId, string userId, CancellationToken cancellationToken = default);
    Task<CrmServiceSummary> GetServiceSummaryAsync(string companyId, string asOfDate, CancellationToken cancellationToken = default);

    // ---- Lookups the windows offer ----------------------------------------------
    /// <summary>Live parties of the company (the unified master) for
    /// opportunity / activity pickers: Guid id, code, name, ledger id.</summary>
    Task<IReadOnlyList<CrmPartyOption>> GetPartyOptionsAsync(string companyId, CancellationToken cancellationToken = default);

    /// <summary>Customers AND suppliers for the service-request picker.</summary>
    Task<IReadOnlyList<CrmPartyOption>> GetAllPartyOptionsAsync(string companyId, CancellationToken cancellationToken = default);

    /// <summary>Active CORE sales reps (code + name) for assignment
    /// pickers. Reps stay core data; CRM never writes them.</summary>
    Task<IReadOnlyList<CrmRepOption>> GetRepOptionsAsync(string companyId, CancellationToken cancellationToken = default);
}
}

// ========== IReconRepo.cs ==========
namespace ShouTech.Domain.Interfaces
{
public interface IReconciliationRepository
{
    /// <summary>partyKind: "C" = customers (sales documents), "S" = suppliers (purchase documents).</summary>
    Task<IReadOnlyList<OpenDocumentRow>> GetOpenDocumentsAsync(string companyId, string partyKind, CancellationToken cancellationToken = default);

    /// <summary>partyKind: "C" = customers (credit-side ledger entries), "S" = suppliers (debit-side entries).
    /// For customers the list also carries posted credit notes (SRT, G17) at their net credit
    /// (gross credit minus refunds already paid out on the same return document).</summary>
    Task<IReadOnlyList<UnallocatedPaymentRow>> GetPaymentsAsync(string companyId, string partyKind, CancellationToken cancellationToken = default);

    /// <summary>
    /// Allocates part of a payment to an open document in ONE transaction:
    /// the payment, its prior allocations, and the document's open amount are
    /// re-read and re-validated inside the transaction before inserting the
    /// allocation and increasing the document's paid_amount.
    /// Returns the new allocation ID.
    /// W8 (migration 103): <paramref name="discountAmount"/> is a settlement
    /// discount in DOCUMENT currency (settles the document alongside the
    /// payment; posts Dr settlement discount / Cr party control in the
    /// allocation journal). <paramref name="docAmount"/> is the amount
    /// settled on the document in DOCUMENT currency for cross-currency
    /// allocations (<paramref name="amount"/> always stays the
    /// payment-currency amount consumed from the payment); it defaults to
    /// <paramref name="amount"/> and must equal it when the currencies
    /// match. The realized FX difference posts in the same journal.
    /// </summary>
    Task<Guid> AllocateAsync(string companyId, string partyKind, long paymentLedgerId, string docTable, long docId, decimal amount, string userId, string? note = null, decimal discountAmount = 0m, decimal? docAmount = null, CancellationToken cancellationToken = default);
    Task AllocateBatchAsync(string companyId, string partyKind, long paymentLedgerId, IReadOnlyList<(string DocTable, long DocId, decimal Amount, decimal DiscountAmount, decimal? DocAmount)> plan, string userId, string? note, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reverses ONE advance allocation (migration 110) in one transaction:
    /// mirrors its clearing journal, releases the document's paid_amount,
    /// writes a migration-079 audit row, and deletes the allocation —
    /// restoring the advance's available balance. Advance allocations
    /// only; returns the clearing entry's reversal journal id.
    /// </summary>
    Task<Guid> UnallocateAsync(string companyId, Guid allocationId, string userId, CancellationToken cancellationToken = default);

    /// <summary>Reverses the most recent advance allocation between one
    /// payment/advance entry and one document (the PayRecWin action).</summary>
    Task<Guid> UnallocateLatestAdvanceAsync(string companyId, long paymentLedgerId, string docTable, long docId, string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Refunds the unapplied remainder of a customer advance
    /// (migration 165) in ONE transaction: re-reads the advance and
    /// its allocations/refunds, refuses any amount beyond the
    /// unapplied, unrefunded balance (SAL-7033), posts
    /// Dr Customer Advances 2206 / Cr the chosen cash/bank account,
    /// writes the party-ledger debit, the customer_advance_refunds
    /// row, and a security audit row — all atomically. Returns the
    /// refund journal entry id; reversing that journal restores the
    /// advance balance.
    /// </summary>
    Task<Guid> RefundCustomerAdvanceAsync(string companyId, long advanceLedgerId, decimal amount, string cashAccountCode, string userId, string? note = null, DateOnly? refundDate = null, CancellationToken cancellationToken = default);

    /// <summary>P1 (migration 182): refunds a supplier (PO) advance's
    /// unapplied remainder — Dr cash/bank / Cr Advances to Suppliers
    /// (1216) through the shared GL engine, party-ledger credit and
    /// supplier_advance_refunds row in the same transaction.
    /// Allocated/refunded money is PUR-1020; a target that is not a
    /// live supplier advance is PUR-1019.</summary>
    Task<Guid> RefundSupplierAdvanceAsync(string companyId, long advanceLedgerId, decimal amount, string cashAccountCode, string userId, string? note = null, DateOnly? refundDate = null, CancellationToken cancellationToken = default);
}

// ---- merged from src/Domain/Interfaces/IJournalRepository.cs ----
public interface IJournalRepository
{
    Task<JournalEntrySnapshot?> FindByIdAsync(Guid companyId, Guid journalEntryId, CancellationToken cancellationToken = default);
    Task<JournalEntrySnapshot?> FindByDocumentNumberAsync(Guid companyId, string documentNumber, CancellationToken cancellationToken = default);
    Task<JournalEntrySnapshot?> FindByDocumentNumberAsync(Guid companyId, string documentNumber, DateOnly? entryDate, CancellationToken cancellationToken = default);
    /// <summary>Finds the first/last or adjacent existing document number in one
    /// source series. The source voucher number is used even after its GL
    /// document_number is replaced by the central JRN number.</summary>
    Task<string?> FindAdjacentDocumentNumberAsync(Guid companyId, string currentDocumentNumber, string seriesPrefix, int offset, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CashMovementRow>> ListSourceVouchersForDateAsync(Guid companyId, DateOnly entryDate, IReadOnlyList<string> seriesPrefixes, CancellationToken cancellationToken = default);
    /// <summary>Saves a draft journal entry in ONE transaction. When
    /// <paramref name="partyLink"/> is supplied (cash vouchers, G23) the
    /// voucher_party_links row is written inside that same transaction,
    /// so a draft can never exist without its intended party link.</summary>
    /// <summary>Company currency (companies.currency_code) for blank
    /// journal currency = company currency (Man 2026-12-30, 2.11).
    /// Null when unknown; the service then fails closed.</summary>
    Task<string?> GetCompanyCurrencyAsync(Guid companyId, CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(null);
    Task SaveDraftAsync(Guid companyId, JournalEntry entry, string userId, CancellationToken cancellationToken = default, VoucherPartyLinkRequest? partyLink = null, string? sourceSeries = null);
    Task UpdateDraftAsync(Guid companyId, Guid journalEntryId, JournalEntry entry, string userId, CancellationToken cancellationToken = default);
    /// <summary>Posts a draft entry. Returns the budget warnings the
    /// posting produced in Warn mode (Phase B 055, BudgetGuard) —
    /// empty when no budget warned; a Stop-mode budget refuses the
    /// posting with a cataloged AppError (ACC-5018/5019) instead.</summary>
    Task<IReadOnlyList<BudgetWarning>> PostAsync(Guid journalEntryId, string userId, CancellationToken cancellationToken = default);
    Task<Guid> ReverseAsync(Guid journalEntryId, string userId, string? details = null, CancellationToken cancellationToken = default);

    /// <summary>Posts a source document to the GL in its own transaction
    /// through the Step-3 GlPosting engine (source link, migration 060;
    /// dual base amounts, migration 062). Implemented by
    /// JournalRepository; cheque postings (Step 8) go through here so
    /// every cheque event is its own journal entry.</summary>
    Task<GlPostingResult> PostDocumentAsync(GlDocumentRequest request, string userId, CancellationToken cancellationToken = default);
}

// ---- merged from src/Domain/Interfaces/IChequeRepository.cs ----
/// <summary>
/// Persistence contract for the Cheque module (ribbon completion pass).
/// Implemented provider-neutrally (SQLite + PostgreSQL) in Infrastructure.
/// Company id here is the company code stored in cheques.company_id (the same
/// convention as projects / item stock); journal company/account
/// resolution to GUIDs is exposed separately for the journal engine.
/// </summary>
public interface IChequeRepository
{
    Task<IReadOnlyList<Cheque>> GetAllAsync(string companyId, string? status = null, string? direction = null, CancellationToken cancellationToken = default);

    Task<Cheque?> GetByIdAsync(string companyId, Guid chequeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts a batch in one transaction. The duplicate guard
    /// (company + bank + drawer + cheque no among live rows) is re-checked
    /// inside the transaction in addition to the partial unique index.
    /// </summary>
    Task InsertBatchAsync(string companyId, IReadOnlyList<Cheque> cheques, string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomic batch save: each cheque's CHQ-ISSUE GL entry, the cheque
    /// rows, party-ledger settlement rows and FIFO allocations commit
    /// in ONE transaction (no orphan GL on crash/failure). Entries are
    /// parallel to <paramref name="cheques"/>; each cheque's
    /// JournalEntryId is set from its posted entry.
    /// </summary>
    Task SaveBatchAtomicAsync(string companyId, IReadOnlyList<Cheque> cheques, IReadOnlyList<GlDocumentRequest> entries, string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Compare-and-swap lifecycle update: succeeds only when the stored status
    /// still equals <paramref name="expectedStatus"/> inside the transaction,
    /// so a stale window can never move a cheque twice.
    /// </summary>
    Task UpdateTransitionAsync(string companyId, Cheque cheque, string expectedStatus, string userId, CancellationToken cancellationToken = default);

    /// <summary>Resolves a company code to the GUID used by journal_entries.</summary>
    Task<Guid> ResolveCompanyGuidAsync(string companyCode, CancellationToken cancellationToken = default);

    /// <summary>Resolves an active, postable GL account code to its GUID.</summary>
    Task<Guid> ResolveAccountIdAsync(Guid companyGuid, string accountCode, CancellationToken cancellationToken = default);

    /// <summary>How many live cheques reference the given journal entry.
    /// Step 8 posts one entry per cheque, so a count above 1 identifies a
    /// historical (pre-Step-8) batch entry shared by siblings — such an
    /// entry must never be reversed for a single cheque.</summary>
    Task<int> CountByJournalEntryAsync(string companyId, Guid journalEntryId, CancellationToken cancellationToken = default);

    /// <summary>Executes a cheque bounce atomically in ONE transaction:
    /// status CAS (expected -> Bounced, bounce fields persisted), the
    /// optional issue-entry reversal (with its party-ledger mirror),
    /// every planned GL entry (compensating / collected clawback /
    /// fees) through GlPosting, and the CHEQUE_BOUNCE audit row. Any
    /// failure rolls the whole bounce back. Company isolation is
    /// re-checked inside the transaction.</summary>
    Task BounceAtomicAsync(string companyId, Cheque cheque, ChequeBouncePlan plan, string userId, CancellationToken cancellationToken = default);

    /// <summary>Executes a collect/clear, endorse or cancel transition
    /// atomically in ONE transaction (the bounce twin): status CAS
    /// (expected -> target, transition fields persisted), the GL
    /// effect (planned entries through GlPosting, and/or the issue
    /// entry reversal — for cancel the shared-entry decision is
    /// re-read inside the transaction), and the audit row. Any
    /// failure rolls the whole transition back. Company isolation and
    /// transition legality are re-checked inside the transaction.</summary>
    Task TransitionAtomicAsync(string companyId, Cheque cheque, ChequeTransitionPlan plan, string userId, CancellationToken cancellationToken = default);

    /// <summary>Three-way-match payment guard (PUR-1022) for a batch
    /// of outgoing cheques, checked BEFORE any GL is posted: a cheque
    /// debiting the supplier payable account (or a supplier's GL
    /// account) may not exceed that supplier's eligible
    /// (Pass/Warning/released) payable room. Non-supplier cheques and
    /// an explicitly disabled policy pass untouched.</summary>
    Task EnsureChequePaymentsAllowedAsync(string companyId, IReadOnlyList<Cheque> cheques, CancellationToken cancellationToken = default);

    /// <summary>Same guard for endorsing a received cheque to a
    /// supplier account: endorsement is payment to that supplier.</summary>
    Task EnsureChequeEndorsementAllowedAsync(string companyId, Cheque cheque, string endorsedToAccountCode, CancellationToken cancellationToken = default);

    /// <summary>Same guard re-checked when an outgoing supplier
    /// cheque clears: the bank pays out at clearance, so a cheque
    /// issued while eligible must not clear after its invoice became
    /// Blocked. The cheque itself is excluded from the outstanding
    /// commitments it is measured against.</summary>
    Task EnsureChequeClearanceAllowedAsync(string companyId, Cheque cheque, CancellationToken cancellationToken = default);
}

// ---- merged from src/Domain/Interfaces/IBudgetRepository.cs ----
/// <summary>Budget persistence (migration 055). Budgets live in the
/// journal world, so every method keys the company by its Guid —
/// unlike the master-card repositories, which key by company code.
/// The code-keyed lookups (cost centers, projects) resolve the code
/// from the companies registry inside the repository.</summary>
public interface IBudgetRepository
{
    /// <summary>All live budgets of the company with their lines and
    /// monthly distributions loaded.</summary>
    Task<IReadOnlyList<Budget>> GetAllAsync(Guid companyId, CancellationToken cancellationToken = default);

    /// <summary>Creates or replaces a budget (header + lines +
    /// distributions) in one transaction, and sets the chart budget
    /// opt-in flag on every account that gains a line.</summary>
    Task SaveAsync(Guid companyId, Budget budget, string userId, CancellationToken cancellationToken = default);

    Task SoftDeleteAsync(Guid companyId, Guid budgetId, string userId, CancellationToken cancellationToken = default);

    /// <summary>Moves a budget between Draft / Active / Closed.</summary>
    Task SetStatusAsync(Guid companyId, Guid budgetId, string status, string userId, CancellationToken cancellationToken = default);

    /// <summary>Budget vs actual for every live budget line, computed
    /// by the same actuals implementation the posting guard enforces
    /// (BudgetGuard.GetLineActuals).</summary>
    Task<IReadOnlyList<BudgetVarianceRow>> GetVarianceAsync(Guid companyId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BudgetFiscalYear>> GetFiscalYearsAsync(Guid companyId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BudgetAccountOption>> GetAccountsAsync(Guid companyId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BudgetDimensionOption>> GetCostCentersAsync(Guid companyId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BudgetDimensionOption>> GetProjectsAsync(Guid companyId, CancellationToken cancellationToken = default);
}
}
