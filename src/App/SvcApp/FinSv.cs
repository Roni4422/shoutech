// Finance application services: journal, budgets, reconciliation.
// Merged 2026-12-25 (architecture/file-budget stage): JrnSv.cs, BudSv.cs, RecSv.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

// ========== JrnSv.cs ==========
namespace ShouTech.Application.Services
{
public sealed record JournalLineRequest(Guid AccountId, decimal Debit, decimal Credit, string? Note = null, string? CostCenter = null, string? InvoiceRef = null, string? MarkColor = null, string? ProjectId = null);

public sealed class JournalService
{
    private readonly IJournalRepository _repository;
    private readonly Func<string, bool>? _hasPermission;

    /// <param name="hasPermission">Session permission predicate supplied by
    /// the composition root (AppHost.Permissions.Has). When supplied, every
    /// mutation is gated at this service entry — a window check alone is
    /// never the barrier. Null only for trusted internal/test hosts.</param>
    public JournalService(IJournalRepository repository, Func<string, bool>? hasPermission = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasPermission = hasPermission;
    }

    private void Require(string permission)
    {
        if (_hasPermission is not null && !_hasPermission(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{permission}' permission.");
    }

    public Task<JournalEntrySnapshot?> FindByIdAsync(
        Guid companyId,
        Guid journalEntryId,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));
        return _repository.FindByIdAsync(companyId, journalEntryId, cancellationToken);
    }

    public Task<JournalEntrySnapshot?> FindByDocumentNumberAsync(
        Guid companyId,
        string documentNumber,
        CancellationToken cancellationToken = default)
        => FindByDocumentNumberAsync(companyId, documentNumber, null, cancellationToken);

    public Task<JournalEntrySnapshot?> FindByDocumentNumberAsync(
        Guid companyId,
        string documentNumber,
        DateOnly? entryDate,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(documentNumber)) throw new ArgumentException("Document number is required.", nameof(documentNumber));
        return _repository.FindByDocumentNumberAsync(companyId, documentNumber.Trim(), entryDate, cancellationToken);
    }

    public Task<string?> FindAdjacentDocumentNumberAsync(
        Guid companyId,
        string currentDocumentNumber,
        string seriesPrefix,
        int offset,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(seriesPrefix)) throw new ArgumentException("Series prefix is required.", nameof(seriesPrefix));
        return _repository.FindAdjacentDocumentNumberAsync(companyId, currentDocumentNumber, seriesPrefix, offset, cancellationToken);
    }

    public Task<IReadOnlyList<CashMovementRow>> ListSourceVouchersForDateAsync(
        Guid companyId,
        DateOnly entryDate,
        IReadOnlyList<string> seriesPrefixes,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        return _repository.ListSourceVouchersForDateAsync(companyId, entryDate, seriesPrefixes, cancellationToken);
    }

    public async Task<Guid> CreateDraftAsync(
        Guid companyId,
        DateOnly entryDate,
        string description,
        string userId,
        IEnumerable<JournalLineRequest> lines,
        CancellationToken cancellationToken = default,
        string? referenceNumber = null,
        string currencyCode = "",
        decimal exchangeRate = 1m,
        string? documentNumber = null,
        VoucherPartyLinkRequest? partyLink = null,
        string? sourceSeries = null)
    {
        Require("ACC.JOURNAL.CREATE");
        ArgumentNullException.ThrowIfNull(lines);
        currencyCode = await ResolveCurrencyAsync(companyId, currencyCode, cancellationToken).ConfigureAwait(false);

        var entry = new JournalEntry(entryDate, description, referenceNumber, currencyCode, exchangeRate, documentNumber);
        foreach (var line in lines)
            entry.AddLine(line.AccountId, line.Debit, line.Credit, line.Note, line.CostCenter, line.InvoiceRef, line.MarkColor, line.ProjectId);

        entry.EnsureBalanced();
        await _repository.SaveDraftAsync(companyId, entry, userId, cancellationToken, partyLink, sourceSeries).ConfigureAwait(false);
        return entry.Id;
    }

    public async Task UpdateDraftAsync(
        Guid companyId,
        Guid journalEntryId,
        DateOnly entryDate,
        string description,
        string userId,
        IEnumerable<JournalLineRequest> lines,
        CancellationToken cancellationToken = default,
        string? referenceNumber = null,
        string currencyCode = "",
        decimal exchangeRate = 1m)
    {
        Require("ACC.JOURNAL.UPDATE");
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));
        ArgumentNullException.ThrowIfNull(lines);
        currencyCode = await ResolveCurrencyAsync(companyId, currencyCode, cancellationToken).ConfigureAwait(false);

        var entry = new JournalEntry(entryDate, description, referenceNumber, currencyCode, exchangeRate);
        foreach (var line in lines)
            entry.AddLine(line.AccountId, line.Debit, line.Credit, line.Note, line.CostCenter, line.InvoiceRef, line.MarkColor, line.ProjectId);

        entry.EnsureBalanced();
        await _repository.UpdateDraftAsync(companyId, journalEntryId, entry, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Blank currency means the company currency chosen at
    /// company creation (Man 2026-12-30, 2.11), resolved from the
    /// company row; a company without a currency fails closed with a
    /// declared error, never a hardcoded default.</summary>
    private async Task<string> ResolveCurrencyAsync(Guid companyId, string currencyCode, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(currencyCode)) return currencyCode.Trim().ToUpperInvariant();
        var company = await _repository.GetCompanyCurrencyAsync(companyId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(company) || company.Trim().Length != 3)
            throw new InvalidOperationException(
                "The open company has no currency (companies.currency_code is blank). " +
                "Set the company currency; no default currency is assumed.");
        return company.Trim().ToUpperInvariant();
    }

    public Task<IReadOnlyList<BudgetWarning>> PostAsync(
        Guid journalEntryId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        Require("ACC.JOURNAL.POST");
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));
        return _repository.PostAsync(journalEntryId, userId, cancellationToken);
    }

    public Task<Guid> ReverseAsync(
        Guid journalEntryId,
        string userId,
        string? details = null,
        CancellationToken cancellationToken = default)
    {
        Require("ACC.JOURNAL.REVERSE");
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));
        return _repository.ReverseAsync(journalEntryId, userId, details, cancellationToken);
    }
}
}

// ========== BudSv.cs ==========
namespace ShouTech.Application.Services
{
/// <summary>
/// Budgets application service (Phase B 055). All invariants are
/// validated here before the repository is touched (the repository
/// re-checks company scope and account ownership inside its transaction
/// as a second line of defence):
///   * a budget names a fiscal year of its company and carries at least
///     one line;
///   * a line's dimension matches the budget's BudgetAgainst kind
///     (CostCenter lines carry a center and no project, Account lines
///     carry neither, Project lines carry a project and no center) and
///     no two lines of a budget share the same (account, dimension);
///   * a monthly distribution, when present, covers periods 1-12 with
///     non-negative amounts summing exactly to the line's annual amount
///     (no rows at all = the equal-split rule the guard applies).
/// </summary>
public sealed class BudgetService
{
    private readonly IBudgetRepository _repository;
    private readonly Func<string, bool> _hasPermission;

    public BudgetService(IBudgetRepository repository, Func<string, bool> hasPermission)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasPermission = hasPermission ?? throw new ArgumentNullException(nameof(hasPermission));
    }

    public Task<IReadOnlyList<Budget>> GetAllAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.VIEW");
        return _repository.GetAllAsync(RequireCompany(companyId), cancellationToken);
    }

    public Task<IReadOnlyList<BudgetVarianceRow>> GetVarianceAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.VIEW");
        return _repository.GetVarianceAsync(RequireCompany(companyId), cancellationToken);
    }

    public Task<IReadOnlyList<BudgetFiscalYear>> GetFiscalYearsAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.VIEW");
        return _repository.GetFiscalYearsAsync(RequireCompany(companyId), cancellationToken);
    }

    public Task<IReadOnlyList<BudgetAccountOption>> GetAccountsAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.VIEW");
        return _repository.GetAccountsAsync(RequireCompany(companyId), cancellationToken);
    }

    public Task<IReadOnlyList<BudgetDimensionOption>> GetCostCentersAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.VIEW");
        return _repository.GetCostCentersAsync(RequireCompany(companyId), cancellationToken);
    }

    public Task<IReadOnlyList<BudgetDimensionOption>> GetProjectsAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.VIEW");
        return _repository.GetProjectsAsync(RequireCompany(companyId), cancellationToken);
    }

    public async Task<Guid> SaveAsync(Guid companyId, Budget budget, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.EDIT");
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(budget);
        if (string.IsNullOrWhiteSpace(budget.Name))
            throw new InvalidOperationException("Budget name is required.");
        if (budget.FiscalYearId <= 0)
            throw new InvalidOperationException("A fiscal year is required.");
        if (!BudgetAgainstKinds.All.Contains(budget.BudgetAgainst))
            throw new InvalidOperationException($"Unknown budget-against kind '{budget.BudgetAgainst}'.");
        if (!BudgetStatuses.All.Contains(budget.Status))
            throw new InvalidOperationException($"Unknown budget status '{budget.Status}'.");
        if (!BudgetActions.All.Contains(budget.ActionAnnual))
            throw new InvalidOperationException($"Unknown annual action '{budget.ActionAnnual}'.");
        if (!BudgetActions.All.Contains(budget.ActionMonthly))
            throw new InvalidOperationException($"Unknown monthly action '{budget.ActionMonthly}'.");
        if (budget.Lines.Count == 0)
            throw new InvalidOperationException("A budget requires at least one line.");

        var seen = new HashSet<(Guid, string, string)>();
        foreach (var line in budget.Lines)
        {
            if (line.AccountId == Guid.Empty)
                throw new InvalidOperationException("Every budget line requires an account.");
            if (line.AnnualAmount < 0)
                throw new InvalidOperationException("Budget line amounts cannot be negative.");
            switch (budget.BudgetAgainst)
            {
                case BudgetAgainstKinds.CostCenter:
                    if (string.IsNullOrWhiteSpace(line.CostCenterId))
                        throw new InvalidOperationException("A cost-center budget line requires a cost center.");
                    if (!string.IsNullOrWhiteSpace(line.ProjectId))
                        throw new InvalidOperationException("A cost-center budget line cannot carry a project.");
                    break;
                case BudgetAgainstKinds.Account:
                    if (!string.IsNullOrWhiteSpace(line.CostCenterId) || !string.IsNullOrWhiteSpace(line.ProjectId))
                        throw new InvalidOperationException("An account budget line carries no cost center or project.");
                    break;
                case BudgetAgainstKinds.Project:
                    if (string.IsNullOrWhiteSpace(line.ProjectId))
                        throw new InvalidOperationException("A project budget line requires a project.");
                    if (!string.IsNullOrWhiteSpace(line.CostCenterId))
                        throw new InvalidOperationException("A project budget line cannot carry a cost center.");
                    break;
            }
            var key = (line.AccountId,
                line.CostCenterId?.Trim() ?? string.Empty,
                line.ProjectId?.Trim() ?? string.Empty);
            if (!seen.Add(key))
                throw new InvalidOperationException(
                    $"Duplicate budget line for account '{line.AccountCode}' with the same dimension.");
            foreach (var (periodNo, amount) in line.PeriodAmounts)
            {
                if (periodNo is < 1 or > 12)
                    throw new InvalidOperationException("Monthly distribution periods must be between 1 and 12.");
                if (amount < 0)
                    throw new InvalidOperationException("Monthly distribution amounts cannot be negative.");
            }
            if (line.PeriodAmounts.Count > 0 &&
                Math.Abs(line.PeriodAmounts.Values.Sum() - line.AnnualAmount) > 0.01m)
                throw new InvalidOperationException(
                    $"The monthly distribution of account '{line.AccountCode}' must sum to its annual amount ({line.AnnualAmount}).");
        }

        budget.Name = budget.Name.Trim();
        await _repository.SaveAsync(companyId, budget, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        return budget.Id;
    }

    public Task DeleteAsync(Guid companyId, Guid budgetId, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.EDIT");
        if (budgetId == Guid.Empty)
            throw new ArgumentException("Budget is required.", nameof(budgetId));
        return _repository.SoftDeleteAsync(RequireCompany(companyId), budgetId, RequireUser(userId), cancellationToken);
    }

    public Task SetStatusAsync(Guid companyId, Guid budgetId, string status, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("ACC.BUDGET.ACTIVATE");
        if (budgetId == Guid.Empty)
            throw new ArgumentException("Budget is required.", nameof(budgetId));
        if (!BudgetStatuses.All.Contains(status))
            throw new InvalidOperationException($"Unknown budget status '{status}'.");
        return _repository.SetStatusAsync(RequireCompany(companyId), budgetId, status, RequireUser(userId), cancellationToken);
    }

    private void RequirePermission(string permission)
    {
        if (!_hasPermission(permission))
            throw new UnauthorizedAccessException($"Permission required: {permission}.");
    }

    private static Guid RequireCompany(Guid companyId)
        => companyId == Guid.Empty
            ? throw new ArgumentException("Company is required.", nameof(companyId))
            : companyId;

    private static string RequireUser(string userId)
        => string.IsNullOrWhiteSpace(userId)
            ? throw new ArgumentException("User is required.", nameof(userId))
            : userId.Trim();
}
}

// ========== RecSv.cs ==========
namespace ShouTech.Application.Services
{
/// <summary>
/// Payment Reconciliation application service. Validation here is the first
/// line of defence; the repository re-reads and re-validates every amount
/// inside the allocation transaction before writing.
/// </summary>
public sealed class ReconciliationService
{
    private readonly IReconciliationRepository _repository;

    public ReconciliationService(IReconciliationRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public Task<IReadOnlyList<OpenDocumentRow>> GetOpenDocumentsAsync(string companyId, string partyKind, CancellationToken cancellationToken = default)
    {
        RequirePartyKind(partyKind);
        return _repository.GetOpenDocumentsAsync(RequireCompany(companyId), partyKind, cancellationToken);
    }

    public Task<IReadOnlyList<UnallocatedPaymentRow>> GetPaymentsAsync(string companyId, string partyKind, CancellationToken cancellationToken = default)
    {
        RequirePartyKind(partyKind);
        return _repository.GetPaymentsAsync(RequireCompany(companyId), partyKind, cancellationToken);
    }

    public Task<Guid> AllocateAsync(string companyId, string partyKind, long paymentLedgerId, string docTable, long docId, decimal amount, string userId, string? note = null, decimal discountAmount = 0m, decimal? docAmount = null, bool settlementDiscountAuthorized = false, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequirePartyKind(partyKind);
        if (paymentLedgerId <= 0)
            throw new ArgumentException("A payment entry is required.", nameof(paymentLedgerId));
        if (docId <= 0)
            throw new ArgumentException("A document is required.", nameof(docId));
        if (docTable is not ("SALES" or "PURCHASE"))
            throw new ArgumentException("Document table must be SALES or PURCHASE.", nameof(docTable));
        if (amount < 0 || (amount == 0 && discountAmount <= 0))
            throw new InvalidOperationException("Allocation amount must be greater than zero.");
        if (discountAmount < 0)
            throw new InvalidOperationException("Settlement discount cannot be negative.");
        // W8 backstop: the window checks SALES.SETTLEMENT.DISCOUNT via
        // the audited PermServ.Require (which logs the denial); a direct
        // service caller with a discount but no authorization is refused
        // here too, so the discount can never slip in unaudited.
        if (discountAmount > 0 && !settlementDiscountAuthorized)
            throw new InvalidOperationException(
                "A settlement discount requires the SALES.SETTLEMENT.DISCOUNT permission.");
        if (docAmount is <= 0)
            throw new InvalidOperationException("Document allocation amount must be greater than zero.");
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return _repository.AllocateAsync(companyId, partyKind, paymentLedgerId, docTable, docId, amount, userId, note, discountAmount, docAmount, cancellationToken);
    }

    /// <summary>Atomic plan allocation: validates every row first,
    /// then commits the whole plan in one transaction.</summary>
    public Task AllocateBatchAsync(string companyId, string partyKind, long paymentLedgerId,
        IReadOnlyList<(string DocTable, long DocId, decimal Amount, decimal DiscountAmount, decimal? DocAmount)> plan,
        string userId, string? note, bool settlementDiscountAuthorized = false, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequirePartyKind(partyKind);
        if (paymentLedgerId <= 0)
            throw new ArgumentException("A payment entry is required.", nameof(paymentLedgerId));
        if (plan.Count == 0)
            throw new InvalidOperationException("An allocation plan is required.");
        foreach (var row in plan)
        {
            if (row.DocId <= 0)
                throw new ArgumentException("A document is required.", nameof(plan));
            if (row.DocTable is not ("SALES" or "PURCHASE"))
                throw new ArgumentException("Document table must be SALES or PURCHASE.", nameof(plan));
            if (row.Amount < 0 || (row.Amount == 0 && row.DiscountAmount <= 0))
                throw new InvalidOperationException("Allocation amount must be greater than zero.");
            if (row.DiscountAmount < 0)
                throw new InvalidOperationException("Settlement discount cannot be negative.");
            if (row.DiscountAmount > 0 && !settlementDiscountAuthorized)
                throw new InvalidOperationException("A settlement discount requires the SALES.SETTLEMENT.DISCOUNT permission.");
            if (row.DocAmount is <= 0)
                throw new InvalidOperationException("Document allocation amount must be greater than zero.");
        }
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return _repository.AllocateBatchAsync(companyId, partyKind, paymentLedgerId, plan, userId, note, cancellationToken);
    }

    /// <summary>
    /// W8 FIFO suggestion: distributes a payment amount across one
    /// party's open documents, oldest due first (due_date, falling back
    /// to doc_date), each line capped at the document's open amount.
    /// Same-currency documents only — a cross-currency line needs a
    /// document-currency amount the suggestion cannot price without a
    /// rate decision, so those stay manual single allocations. Pure
    /// computation over the caller's already-loaded rows: the window
    /// shows the plan for editing and saves through AllocateAsync.
    /// </summary>
    public static IReadOnlyList<(OpenDocumentRow Document, decimal Amount)> SuggestFifo(
        IEnumerable<OpenDocumentRow> documents, long partyId, string paymentCurrency, decimal paymentAvailable)
    {
        var plan = new List<(OpenDocumentRow, decimal)>();
        if (paymentAvailable <= 0)
            return plan;
        var remaining = paymentAvailable;
        foreach (var doc in documents
            .Where(d => d.PartyId == partyId
                && d.OpenAmount > 0.005m
                && string.Equals(d.CurrencyCode.Trim(), paymentCurrency.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.FifoDate)
            .ThenBy(d => d.DocId))
        {
            if (remaining <= 0.005m)
                break;
            var take = Math.Min(doc.OpenAmount, remaining);
            plan.Add((doc, take));
            remaining -= take;
        }
        return plan;
    }

    public Task<Guid> UnallocateAsync(string companyId, Guid allocationId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (allocationId == Guid.Empty)
            throw new ArgumentException("An allocation is required.", nameof(allocationId));
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return _repository.UnallocateAsync(companyId, allocationId, userId, cancellationToken);
    }

    public Task<Guid> UnallocateLatestAdvanceAsync(string companyId, long paymentLedgerId, string docTable, long docId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (paymentLedgerId <= 0)
            throw new ArgumentException("A payment entry is required.", nameof(paymentLedgerId));
        if (docId <= 0)
            throw new ArgumentException("A document is required.", nameof(docId));
        if (docTable is not ("SALES" or "PURCHASE"))
            throw new ArgumentException("Document table must be SALES or PURCHASE.", nameof(docTable));
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return _repository.UnallocateLatestAdvanceAsync(companyId, paymentLedgerId, docTable, docId, userId, cancellationToken);
    }

    /// <summary>Refunds a customer advance's unapplied remainder
    /// (migration 165). The window checks ACC.PAYREC.REFUND_ADVANCE
    /// through the audited PermServ.Require; a direct service caller
    /// without that authorization is refused here too, so cash can
    /// never leave unaudited. The repository re-validates the
    /// available balance inside the refund transaction.</summary>
    public Task<Guid> RefundCustomerAdvanceAsync(string companyId, long advanceLedgerId, decimal amount, string cashAccountCode, string userId, string? note = null, bool refundAuthorized = false, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (advanceLedgerId <= 0)
            throw new ArgumentException("A customer advance entry is required.", nameof(advanceLedgerId));
        if (amount <= 0)
            throw new InvalidOperationException("Refund amount must be greater than zero.");
        if (string.IsNullOrWhiteSpace(cashAccountCode))
            throw new InvalidOperationException("A cash/bank account is required for the refund.");
        if (!refundAuthorized)
            throw new InvalidOperationException(
                "Refunding a customer advance requires the ACC.PAYREC.REFUND_ADVANCE permission.");
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return _repository.RefundCustomerAdvanceAsync(companyId, advanceLedgerId, amount, cashAccountCode.Trim(), userId, note, null, cancellationToken);
    }

    /// <summary>P1 (migration 182): refunds a supplier (PO) advance's
    /// unapplied remainder. The window checks
    /// ACC.PAYREC.REFUND_SUPPLIER_ADVANCE through the audited
    /// PermServ.Require; a direct service caller without that
    /// authorization is refused here too.</summary>
    public Task<Guid> RefundSupplierAdvanceAsync(string companyId, long advanceLedgerId, decimal amount, string cashAccountCode, string userId, string? note = null, bool refundAuthorized = false, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (advanceLedgerId <= 0)
            throw new ArgumentException("A supplier advance entry is required.", nameof(advanceLedgerId));
        if (amount <= 0)
            throw new InvalidOperationException("Refund amount must be greater than zero.");
        if (string.IsNullOrWhiteSpace(cashAccountCode))
            throw new InvalidOperationException("A cash/bank account is required for the refund.");
        if (!refundAuthorized)
            throw new InvalidOperationException(
                "Refunding a supplier advance requires the ACC.PAYREC.REFUND_SUPPLIER_ADVANCE permission.");
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return _repository.RefundSupplierAdvanceAsync(companyId, advanceLedgerId, amount, cashAccountCode.Trim(), userId, note, null, cancellationToken);
    }

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static void RequirePartyKind(string partyKind)
    {
        if (partyKind is not ("C" or "S"))
            throw new ArgumentException("Party kind must be 'C' (customer) or 'S' (supplier).", nameof(partyKind));
    }
}
}
