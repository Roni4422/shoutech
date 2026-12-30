namespace ShouTech.Domain.Entities;

/// <summary>Ticket kinds stored in support_tickets.kind.</summary>
public static class SupportTicketKinds
{
    public const string Support = "SUPPORT";
    public const string Suggestion = "SUGGESTION";
    public static readonly IReadOnlyList<string> All = new[] { Support, Suggestion };
}

/// <summary>A bank account choice for reconciliation (code + display name).</summary>
public sealed class BankAccountOption
{
    public string AccountCode { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}

/// <summary>
/// One posted journal line for a bank account, with its reconciliation state.
/// LineKey is CAST(journal_entry_line_id AS TEXT) — the stable surrogate key
/// documented in migration 035.
/// </summary>
public sealed class BankJournalLineRow
{
    public string LineKey { get; set; } = string.Empty;
    public string EntryId { get; set; } = string.Empty;
    public string EntryDate { get; set; } = string.Empty;
    public string DocNo { get; set; } = string.Empty;
    public string Memo { get; set; } = string.Empty;
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public bool IsCleared { get; set; }
    public string? StatementDate { get; set; }
    public string? StatementRef { get; set; }
    /// <summary>UI-only checkbox state (not persisted directly).</summary>
    public bool Selected { get; set; }
    public decimal Amount => Debit - Credit;
}

/// <summary>A persisted cleared mark (migration 035; statement link
/// added by migration 063).</summary>
public sealed class BankReconciliationMark
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string JournalEntryId { get; set; } = string.Empty;
    public string JournalLineKey { get; set; } = string.Empty;
    public string AccountCode { get; set; } = string.Empty;
    public DateOnly StatementDate { get; set; }
    public string? StatementRef { get; set; }
    public decimal ClearedAmount { get; set; }
    /// <summary>The bank statement this mark belongs to (063), when the
    /// clearing came from statement matching rather than a bare mark.</summary>
    public Guid? StatementId { get; set; }
    /// <summary>The statement line that cleared this book line (063).</summary>
    public Guid? StatementLineId { get; set; }
}

/// <summary>Statement statuses (migration 063).</summary>
public static class BankStatementStatuses
{
    public const string Open = "Open";
    public const string Closed = "Closed";
    public static readonly IReadOnlyList<string> All = new[] { Open, Closed };
}

/// <summary>
/// One bank statement (migration 063): the bank's side of a
/// reconciliation, with its own identity, period and balances. This is
/// the object whose absence made the old "Difference" identically zero
/// (BNK-01): there was no statement balance to differ from the books.
/// </summary>
public sealed class BankStatement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string AccountCode { get; set; } = string.Empty;
    public DateOnly StatementDate { get; set; }
    public string? StatementRef { get; set; }
    public DateOnly? PeriodFrom { get; set; }
    public DateOnly? PeriodTo { get; set; }
    /// <summary>Balance at the start of the statement period (the prior
    /// statement's closing balance, or the account's opening figure).</summary>
    public decimal OpeningBalance { get; set; }
    /// <summary>The closing balance AS PRINTED ON THE STATEMENT — bank
    /// data, independent of the books.</summary>
    public decimal ClosingBalance { get; set; }
    public string Status { get; set; } = BankStatementStatuses.Open;
}

/// <summary>
/// One line of a bank statement (migration 063): a movement the bank
/// recorded, entered in BankRecWin (file import is a flagged gap).
/// Amount is signed in bank-account terms: positive = money into the
/// account (a book debit), negative = money out (a book credit), so a
/// statement line matches a book line when their amounts are equal.
/// </summary>
public sealed class BankStatementLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid StatementId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public DateOnly LineDate { get; set; }
    public string? Reference { get; set; }
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    /// <summary>The book (journal) line key this statement line is
    /// matched to, or null while unmatched.</summary>
    public string? MatchedJournalLineKey { get; set; }
    public bool IsMatched => !string.IsNullOrWhiteSpace(MatchedJournalLineKey);
    /// <summary>Duplicate-detection key for imported lines (141);
    /// null for manually entered lines.</summary>
    public string? ImportKey { get; set; }
    /// <summary>The bank's own transaction id (OFX FITID) when the
    /// import format provides one (141).</summary>
    public string? ExternalId { get; set; }
    /// <summary>The import batch that brought this line in (141).</summary>
    public Guid? ImportBatchId { get; set; }
}

/// <summary>Column mapping for a delimited statement file. Column
/// indexes are 0-based; null means "detect from the header row".
/// Either AmountColumn (signed) or the Debit/Credit pair carries the
/// money; InvertAmount flips the sign convention for banks that
/// print withdrawals as positive.</summary>
public sealed class BankImportMapping
{
    public bool HasHeader { get; set; } = true;
    public char? Delimiter { get; set; }
    public int? DateColumn { get; set; }
    public int? ReferenceColumn { get; set; }
    public int? DescriptionColumn { get; set; }
    public int? AmountColumn { get; set; }
    public int? DebitColumn { get; set; }
    public int? CreditColumn { get; set; }
    public int? ExternalIdColumn { get; set; }
    public string? DateFormat { get; set; }
    public bool InvertAmount { get; set; }
}

/// <summary>One parsed statement-file row. Error is set when the row
/// could not be read as a movement; such rows block the import.</summary>
public sealed record BankImportLine(
    int SourceLine,
    DateOnly? Date,
    string? Reference,
    string? Description,
    decimal Amount,
    string? ExternalId,
    string? Error)
{
    public bool IsValid => Error is null && Date is not null && Amount != 0m;
}

/// <summary>Preview row statuses.</summary>
public static class BankImportStatuses
{
    public const string New = "New";
    public const string Duplicate = "Duplicate";
    public const string Error = "Error";
}

public sealed record BankImportPreviewRow(BankImportLine Line, string Status, string ImportKey);

/// <summary>The result of parsing + duplicate-checking a statement
/// file. Preview writes nothing; commit re-validates in its
/// transaction.</summary>
public sealed record BankImportPreview(
    string Format,
    string FileName,
    string FileHash,
    IReadOnlyList<BankImportPreviewRow> Rows,
    IReadOnlyList<string> Headers,
    BankImportMapping DetectedMapping,
    DateOnly? PeriodFrom,
    DateOnly? PeriodTo,
    decimal? ClosingBalance,
    string? ExternalAccountId)
{
    public int NewCount => Rows.Count(r => r.Status == BankImportStatuses.New);
    public int DuplicateCount => Rows.Count(r => r.Status == BankImportStatuses.Duplicate);
    public int ErrorCount => Rows.Count(r => r.Status == BankImportStatuses.Error);
    public decimal NewTotal => Rows.Where(r => r.Status == BankImportStatuses.New).Sum(r => r.Line.Amount);
}

/// <summary>Outcome of one committed import batch (141).</summary>
public sealed record BankImportResult(
    Guid BatchId, int ImportedLines, int DuplicateLines, int RejectedLines, decimal ImportedTotal);

/// <summary>One existing statement line as duplicate detection sees
/// it (account-wide, across statements).</summary>
public sealed record BankImportExistingLine(
    DateOnly Date, decimal Amount, string? Reference, string? Description, string? ExternalId);

/// <summary>One suggested statement-line → book-line pairing. A
/// suggestion changes nothing until the user confirms it through the
/// existing match path.</summary>
public sealed record BankMatchSuggestion(
    Guid StatementLineId,
    string JournalLineKey,
    string EntryId,
    string DocNo,
    string EntryDate,
    decimal Amount,
    int Score,
    string Reason);

/// <summary>
/// Duplicate identity for imported statement lines. A bank-supplied
/// external id is the identity when present. Otherwise the identity
/// is date + amount + normalized reference + normalized description,
/// counted with multiplicity inside the candidate file: two identical
/// bank fees on one day both import once, while re-importing the
/// same file (or an overlapping period) imports zero new lines.
/// </summary>
public static class BankImportKeys
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts).ToUpperInvariant();
    }

    public static string BaseKey(DateOnly date, decimal amount, string? reference, string? description, string? externalId)
    {
        var external = Normalize(externalId);
        if (external.Length > 0)
            return "EXT:" + external;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"TXN:{date:yyyy-MM-dd}|{amount:0.00}|{Normalize(reference)}|{Normalize(description)}");
    }

    public static bool IsExternal(string baseKey) => baseKey.StartsWith("EXT:", StringComparison.Ordinal);

    /// <summary>Evaluates candidates against existing lines.
    /// Returns, per candidate (valid lines only, in order), the
    /// import key to store and whether it is a duplicate.</summary>
    public static IReadOnlyList<(string Key, bool IsDuplicate)> Evaluate(
        IReadOnlyList<BankImportLine> candidates,
        IEnumerable<BankImportExistingLine> existing)
    {
        var existingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in existing)
        {
            var key = BaseKey(line.Date, line.Amount, line.Reference, line.Description, line.ExternalId);
            existingCounts[key] = existingCounts.GetValueOrDefault(key) + 1;
        }
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<(string, bool)>();
        foreach (var candidate in candidates)
        {
            var baseKey = BaseKey(candidate.Date!.Value, candidate.Amount,
                candidate.Reference, candidate.Description, candidate.ExternalId);
            var occurrence = seen.GetValueOrDefault(baseKey);
            seen[baseKey] = occurrence + 1;
            if (IsExternal(baseKey))
            {
                result.Add((baseKey, occurrence > 0 || existingCounts.ContainsKey(baseKey)));
            }
            else
            {
                var duplicate = occurrence < existingCounts.GetValueOrDefault(baseKey);
                result.Add((string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"{baseKey}#{occurrence}"), duplicate));
            }
        }
        return result;
    }
}

/// <summary>
/// Reconciliation totals for one bank account against ONE statement
/// (Step 8, BNK-01). BookBalance / ClearedTotal / UnclearedTotal are the
/// book side; StatementBalance is the statement's closing balance.
/// Difference = StatementBalance − OpeningBalance − ClearedTotal: the
/// statement movement not yet matched in the books. It is a real
/// computed quantity — non-zero whenever the bank and the books
/// disagree, moving by each matched amount as matching proceeds, and
/// legitimately zero only when the whole statement movement is matched.
/// (The pre-Step-8 formula Book − Cleared − Uncleared was identically
/// zero for every dataset and has been removed.)
/// </summary>
public sealed record BankReconciliationTotals(
    decimal BookBalance, decimal ClearedTotal, decimal UnclearedTotal,
    decimal StatementBalance, decimal OpeningBalance,
    decimal MatchedStatementTotal, decimal UnmatchedStatementTotal)
{
    public decimal Difference => StatementBalance - OpeningBalance - ClearedTotal;
    /// <summary>Statement movement (closing − opening) for comparison
    /// with the sum of the entered statement lines.</summary>
    public decimal StatementMovement => StatementBalance - OpeningBalance;
}

/// <summary>One POS cash closing (migration 037). Difference = Counted - Expected.</summary>
public sealed class PosCashClosing
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TerminalCode { get; set; } = string.Empty;
    public DateOnly BusinessDate { get; set; }
    public string? OpenedBy { get; set; }
    public string? ClosedBy { get; set; }
    public decimal OpeningAmount { get; set; }
    public decimal ExpectedAmount { get; set; }
    public decimal CountedAmount { get; set; }
    public decimal Difference { get; set; }
    public string Status { get; set; } = "Closed";
    public string? Notes { get; set; }
}

/// <summary>Expected POS sales for one business date (count + grand total).</summary>
public sealed record PosSalesSummary(int DocumentCount, decimal Total);

/// <summary>One row of the outbound_messages outbox (migration 006).</summary>
public sealed class OutboundMessageRow
{
    public long Id { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string Recipient { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public string? LastError { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string? NextAttemptAt { get; set; }
}

/// <summary>One security_audit_log row (migration 029).</summary>
public sealed class SecurityAuditRow
{
    public long Id { get; set; }
    public string OccurredAt { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? Details { get; set; }
}

/// <summary>One journal_audit_events row (001 core).</summary>
public sealed class JournalAuditRow
{
    public long Id { get; set; }
    public string EntryId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string Actor { get; set; } = string.Empty;
    public string EventAt { get; set; } = string.Empty;
    public string? Details { get; set; }
}

/// <summary>One fiscal_years row for the roll-over window.</summary>
public sealed class FiscalYearRow
{
    public long Id { get; set; }
    public int FiscalYear { get; set; }
    public string StartDate { get; set; } = string.Empty;
    public string EndDate { get; set; } = string.Empty;
    public bool IsCurrent { get; set; }
    public bool IsClosed { get; set; }
    public string? ClosedBy { get; set; }
    public string? ClosedAt { get; set; }
    /// <summary>Period-end activation control (migration 127, study SS7):
    /// ON by default for every year; deactivating it is the audited
    /// roll-forward into the next financial year.</summary>
    public bool PeriodEndActivation { get; set; } = true;
}

/// <summary>One line of a year-end closing-entry preview
/// (Ultimate family 2 A9): a revenue/expense clearing leg per
/// account and cost center, or the retained-earnings leg.</summary>
public sealed class ClosingEntryLineRow
{
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public string? CostCenter { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
}

/// <summary>Preview of the closing entry for one fiscal year:
/// balanced lines, the closing account, and net profit
/// (positive) or loss (negative) still to transfer.</summary>
public sealed class ClosingEntryPreviewRow
{
    public long FiscalYearId { get; set; }
    public int FiscalYear { get; set; }
    public string EntryDate { get; set; } = string.Empty;
    public string ClosingAccountCode { get; set; } = string.Empty;
    public decimal NetProfit { get; set; }
    public IReadOnlyList<ClosingEntryLineRow> Lines { get; set; } =
        Array.Empty<ClosingEntryLineRow>();
}

/// <summary>Result of generating a closing entry. Posted is
/// false when nothing remained to clear (no-op, no zero journal).</summary>
public sealed class ClosingEntryResultRow
{
    public bool Posted { get; set; }
    public string? DocumentNumber { get; set; }
    public decimal NetProfit { get; set; }
    public int LineCount { get; set; }
}

/// <summary>Result of rolling a company into a NEW database
/// (Man 2026-12-26): all cards/settings copied, account cards
/// without balances, one opening journal voucher with every
/// nonzero account balance, and opening-goods invoices at cost.
/// StockValue vs InventoryAccountBalance are both preserved
/// exactly; a difference is reported, never adjusted silently.</summary>
public sealed class RolloverNewDbResult
{
    public string NewCompanyCode { get; set; } = string.Empty;
    public string OpeningDate { get; set; } = string.Empty;
    public int OpeningJournalLines { get; set; }
    public decimal OpeningDebit { get; set; }
    public decimal OpeningCredit { get; set; }
    public int OpeningStockDocuments { get; set; }
    public int OpeningStockLines { get; set; }
    public decimal StockValue { get; set; }
    public decimal InventoryAccountBalance { get; set; }
    public decimal StockGlDifference => StockValue - InventoryAccountBalance;
    public decimal ClosedProfitLoss { get; set; }
}

/// <summary>One fiscal_periods row for the period-close window
/// (docs/PERIOD_CLOSE_STUDY.md).</summary>
public sealed class FiscalPeriodRow
{
    public Guid Id { get; set; }
    public long FiscalYearId { get; set; }
    public int PeriodNumber { get; set; }
    public string PeriodName { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty;
    public string EndDate { get; set; } = string.Empty;
    /// <summary>OPEN / CLOSED / LOCKED.</summary>
    public string Status { get; set; } = string.Empty;
    public string? ClosedBy { get; set; }
    public string? ClosedAt { get; set; }
}

/// <summary>One unposted item dated inside a fiscal period — a draft
/// journal assigned to the period, or a draft document dated in its
/// range. Shown by the period-close window before closing and counted
/// by the close engine's ACC-5022 refusal.</summary>
public sealed class PeriodUnpostedItemRow
{
    /// <summary>JOURNAL or DOCUMENT.</summary>
    public string Kind { get; set; } = string.Empty;
    public string DocKind { get; set; } = string.Empty;
    public string DocNo { get; set; } = string.Empty;
    public string DocDate { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Amount { get; set; }
}

/// <summary>Soft-deleted draft counts per document table (compression preview).</summary>
public sealed record CompressCounts(int SalesDrafts, int PurchaseDrafts)
{
    public int Total => SalesDrafts + PurchaseDrafts;
}

/// <summary>One fiscal period's posted totals in the trial-balance
/// integrity audit (Maintenance, services phase B5).</summary>
public sealed class TrialBalancePeriodRow
{
    /// <summary>Period name, or the no-period bucket label.</summary>
    public string Period { get; set; } = string.Empty;
    /// <summary>Fiscal period status (OPEN / CLOSED / LOCKED), or empty
    /// for the no-period bucket — reports mark closed periods.</summary>
    public string Status { get; set; } = string.Empty;
    public int Entries { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public bool IsBalanced => Math.Abs(Debit - Credit) <= 0.004m;
}

/// <summary>One posted journal entry whose lines do not balance
/// (trial-balance integrity audit detail).</summary>
public sealed class UnbalancedEntryRow
{
    public string EntryId { get; set; } = string.Empty;
    public string EntryDate { get; set; } = string.Empty;
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
}

/// <summary>Outcome of one Recalculate Costs job (the valuation
/// replay engine's result, projected into the App layer).</summary>
public sealed record RecalculationOutcome(string JobId, int MovementsReplayed, decimal ValueDelta);

/// <summary>One cost change of a recalculation preview/apply, per
/// warehouse + item: the quantity on hand and the average cost and
/// stock value before and after the replay. A change is listed when
/// the replay touched the key and its cost or value moved.</summary>
public sealed record RecalcCostChange(
    long WarehouseId, long ItemId, string ItemCode, string ItemName,
    decimal QtyOnHand, decimal OldAvgCost, decimal NewAvgCost,
    decimal OldValue, decimal NewValue, decimal ValueDelta);

/// <summary>The general-ledger adjustment one item's cost changes
/// imply: the signed value delta restated between the item's
/// inventory account (its acc_inventory, else 1203) and its offset
/// account (its acc_cogs, else 401) — the same account pairing every
/// stock-value posting in the system uses. Positive amount = inventory
/// gained value (Dr inventory / Cr offset).</summary>
public sealed record RecalcAdjustment(
    long ItemId, string ItemCode, string ItemName,
    string InventoryAccountCode, string OffsetAccountCode, decimal Amount);

/// <summary>A Recalculate Costs preview: the exact cost changes and
/// matching GL adjustments a run over the range WOULD produce.
/// Nothing is written by a preview; approval re-runs the replay and
/// posts only when the fresh result matches this preview exactly
/// (INV-6017 otherwise).</summary>
public sealed record RecalculationPreview(
    DateOnly FromDate, DateOnly ToDate, int MovementsReplayed, decimal TotalDelta,
    IReadOnlyList<RecalcCostChange> Changes, IReadOnlyList<RecalcAdjustment> Adjustments);

/// <summary>One posted GL adjustment entry of an approved
/// recalculation run, traced to its item.</summary>
public sealed record RecalcPostedEntry(
    long ItemId, string ItemCode, Guid JournalEntryId, string DocumentNumber);

/// <summary>Outcome of an approved Recalculate Costs run: the
/// persisted job id and the adjustment entries it posted (possibly
/// empty when the approved preview carried no value delta).</summary>
public sealed record RecalculationApplyResult(
    string JobId, int MovementsReplayed, decimal ValueDelta,
    IReadOnlyList<RecalcPostedEntry> PostedEntries);

/// <summary>Read-only trial-balance integrity audit result: per-period
/// posted Dr=Cr verification, orphan journal lines (a line whose entry
/// no longer exists), and posted entries carrying no lines at all.</summary>
public sealed class TrialBalanceIntegrityResult
{
    public IReadOnlyList<TrialBalancePeriodRow> Periods { get; set; } = Array.Empty<TrialBalancePeriodRow>();
    public IReadOnlyList<UnbalancedEntryRow> UnbalancedEntries { get; set; } = Array.Empty<UnbalancedEntryRow>();
    public int OrphanLineCount { get; set; }
    public int PostedEntriesWithoutLines { get; set; }
    public bool IsClean =>
        OrphanLineCount == 0 && PostedEntriesWithoutLines == 0 &&
        UnbalancedEntries.Count == 0 && Periods.All(p => p.IsBalanced);
}

/// <summary>
/// Applied-schema facts from the schema_migrations bookkeeping table
/// both migrators maintain (Tools window health panel): how many
/// migrations are applied and the highest applied migration id.
/// </summary>
public sealed class SchemaVersionInfo
{
    public int AppliedCount { get; set; }
    public string HighestMigrationId { get; set; } = string.Empty;
}

/// <summary>Stored vs recomputed totals of one commercial document (repost).</summary>
public sealed class DocumentTotalsRow
{
    public long DocId { get; set; }
    public string DocKind { get; set; } = string.Empty;
    public string DocNo { get; set; } = string.Empty;
    public string DocDate { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal StoredSubtotal { get; set; }
    public decimal StoredDiscount { get; set; }
    public decimal StoredTax { get; set; }
    public decimal StoredGrand { get; set; }
    public decimal ComputedSubtotal { get; set; }
    public decimal ComputedDiscount { get; set; }
    public decimal ComputedTax { get; set; }
    public decimal ComputedGrand { get; set; }
    public int LineCount { get; set; }
    public bool Differs =>
        Math.Abs(StoredSubtotal - ComputedSubtotal) > 0.005m ||
        Math.Abs(StoredDiscount - ComputedDiscount) > 0.005m ||
        Math.Abs(StoredTax - ComputedTax) > 0.005m ||
        Math.Abs(StoredGrand - ComputedGrand) > 0.005m;
}

/// <summary>One locally persisted support / suggestion ticket (migration 037).</summary>
public sealed class SupportTicket
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int TicketNo { get; set; }
    public string Kind { get; set; } = SupportTicketKinds.Support;
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? ContactEmail { get; set; }
    public string Status { get; set; } = "Open";
    public string CreatedAt { get; set; } = string.Empty;
}
