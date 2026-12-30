using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Application.Services;

/// <summary>
/// Operations service: bank reconciliation marks, POS cash closings, outbox
/// retry, audit viewers, fiscal roll-over, invoice compression, document
/// repost and support tickets. All invariants are validated here before the
/// repository is touched; money math (closing difference, bank totals) is
/// computed here so it is unit-testable without a database.
/// </summary>
public sealed class OperationsService
{
    private readonly IOperationsRepository _repository;

    /// <summary>
    /// The Recalculate Costs engine lives in the Infrastructure layer,
    /// which this App-layer service must not reference; the host
    /// (AppHost) injects it as a delegate bound to the same
    /// provider/connection as the repository. Null in unit tests that
    /// do not exercise recalculation.
    /// </summary>
    private readonly Func<string, DateOnly, string?, string, CancellationToken, Task<RecalculationOutcome>>? _recalculateCosts;

    /// <summary>
    /// The GL-restatement flow of the same engine (feat/recalc-costs-gl),
    /// injected the same way: preview (writes nothing), apply (posts the
    /// approved preview's adjustments), and the default range (the
    /// current open fiscal period). All optional so existing hosts and
    /// unit tests keep constructing the service as before.
    /// </summary>
    private readonly Func<string, DateOnly, DateOnly, CancellationToken, Task<RecalculationPreview>>? _previewRecalculation;
    private readonly Func<string, DateOnly, DateOnly, string?, string, DateOnly, RecalculationPreview, CancellationToken, Task<RecalculationApplyResult>>? _applyRecalculation;
    private readonly Func<string, CancellationToken, Task<(DateOnly From, DateOnly To)>>? _recalculationDefaultRange;

    public OperationsService(
        IOperationsRepository repository,
        Func<string, DateOnly, string?, string, CancellationToken, Task<RecalculationOutcome>>? recalculateCosts = null,
        Func<string, DateOnly, DateOnly, CancellationToken, Task<RecalculationPreview>>? previewRecalculation = null,
        Func<string, DateOnly, DateOnly, string?, string, DateOnly, RecalculationPreview, CancellationToken, Task<RecalculationApplyResult>>? applyRecalculation = null,
        Func<string, CancellationToken, Task<(DateOnly From, DateOnly To)>>? recalculationDefaultRange = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _recalculateCosts = recalculateCosts;
        _previewRecalculation = previewRecalculation;
        _applyRecalculation = applyRecalculation;
        _recalculationDefaultRange = recalculationDefaultRange;
    }

    internal IOperationsRepository Repository => _repository;

    // ------------------------------------------------------------ Bank rec

    public Task<IReadOnlyList<BankAccountOption>> GetBankAccountsAsync(string companyId, CancellationToken ct = default)
        => _repository.GetBankAccountsAsync(RequireCompany(companyId), ct);

    public Task<IReadOnlyList<BankJournalLineRow>> GetBankJournalLinesAsync(string companyId, string accountCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accountCode))
            throw new InvalidOperationException("A bank account code is required.");
        return _repository.GetBankJournalLinesAsync(RequireCompany(companyId), accountCode.Trim(), ct);
    }

    /// <summary>
    /// Reconciliation totals against ONE bank statement (Step 8, BNK-01).
    /// Book side: book = all loaded book lines, cleared = lines matched
    /// to a statement line of THIS statement, uncleared = the rest.
    /// Statement side: the statement's own opening/closing balances and
    /// the sums of its matched/unmatched lines. Difference (on the
    /// record) = closing − opening − cleared: the statement movement
    /// not yet matched in the books — a real quantity that can be
    /// non-zero, moves by each matched amount, and is legitimately
    /// zero only at a full match. Pure function of the rows.
    /// </summary>
    public static BankReconciliationTotals ComputeTotals(
        IEnumerable<BankJournalLineRow> lines,
        BankStatement? statement,
        IEnumerable<BankStatementLine>? statementLines = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var matchedKeys = new HashSet<string>(StringComparer.Ordinal);
        decimal matchedStatement = 0m, unmatchedStatement = 0m;
        if (statementLines is not null)
        {
            foreach (var sl in statementLines)
            {
                if (sl.IsMatched)
                {
                    matchedStatement += sl.Amount;
                    matchedKeys.Add(sl.MatchedJournalLineKey!);
                }
                else
                {
                    unmatchedStatement += sl.Amount;
                }
            }
        }
        decimal book = 0m, cleared = 0m;
        foreach (var line in lines)
        {
            book += line.Amount;
            // With a statement in scope, "cleared" means matched to THIS
            // statement; without one, fall back to any persisted mark.
            var isCleared = statement is null ? line.IsCleared : matchedKeys.Contains(line.LineKey);
            if (isCleared)
                cleared += line.Amount;
        }
        return new BankReconciliationTotals(
            book, cleared, book - cleared,
            statement?.ClosingBalance ?? 0m, statement?.OpeningBalance ?? 0m,
            matchedStatement, unmatchedStatement);
    }

    // ------------------------------------------------------------ Bank statements (063)

    /// <summary>Service-layer permission gate for bank-reconciliation
    /// writes: the window checks BANK.RECONCILIATION.EXECUTE through
    /// the audited permission path; a direct service caller without
    /// that authorization is refused here too, so a closed/matched
    /// statement can never change unaudited.</summary>
    private static void RequireBankExecute(bool authorized)
    {
        if (!authorized)
            throw new AppError(ErrorCodes.PermissionDenied,
                "Bank reconciliation changes require the BANK.RECONCILIATION.EXECUTE permission.");
    }

    public async Task<Guid> SaveBankStatementAsync(string companyId, BankStatement statement, string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(statement);
        if (string.IsNullOrWhiteSpace(statement.AccountCode))
            throw new InvalidOperationException("A bank account code is required for a statement.");
        if (statement.PeriodFrom is { } from && statement.PeriodTo is { } to && to < from)
            throw new InvalidOperationException("The statement period end cannot precede its start.");
        statement.AccountCode = statement.AccountCode.Trim();
        // A closed statement is immutable and Save can never reopen
        // one by smuggling a status: status is forced Open here and
        // the repository CAS re-checks the stored status.
        statement.Status = BankStatementStatuses.Open;
        var existing = await _repository.GetBankStatementAsync(companyId, statement.Id, ct).ConfigureAwait(false);
        if (existing is not null && existing.Status != BankStatementStatuses.Open)
            throw new AppError(ErrorCodes.BankStatementClosed,
                $"Bank statement '{statement.Id:D}' is closed and can no longer be changed. Reopen it with the BANK.RECONCILIATION.REOPEN permission and a recorded reason first.",
                statement.Id.ToString("D"));
        await _repository.SaveBankStatementAsync(companyId, statement, RequireUser(userId), ct).ConfigureAwait(false);
        return statement.Id;
    }

    public Task<IReadOnlyList<BankStatement>> GetBankStatementsAsync(string companyId, string accountCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accountCode))
            throw new InvalidOperationException("A bank account code is required.");
        return _repository.GetBankStatementsAsync(RequireCompany(companyId), accountCode.Trim(), ct);
    }

    public Task<BankStatement?> GetBankStatementAsync(string companyId, Guid statementId, CancellationToken ct = default)
    {
        if (statementId == Guid.Empty) throw new ArgumentException("Statement is required.", nameof(statementId));
        return _repository.GetBankStatementAsync(RequireCompany(companyId), statementId, ct);
    }

    public async Task<Guid> AddBankStatementLineAsync(string companyId, BankStatementLine line, string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(line);
        if (line.StatementId == Guid.Empty)
            throw new InvalidOperationException("A statement line needs its statement.");
        if (string.IsNullOrWhiteSpace(line.AccountCode))
            throw new InvalidOperationException("A statement line needs an account code.");
        if (line.Amount == 0m)
            throw new InvalidOperationException("A statement line amount cannot be zero.");
        line.AccountCode = line.AccountCode.Trim();
        return await _repository.AddBankStatementLineAsync(companyId, line, RequireUser(userId), ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<BankStatementLine>> GetBankStatementLinesAsync(string companyId, Guid statementId, CancellationToken ct = default)
    {
        if (statementId == Guid.Empty) throw new ArgumentException("Statement is required.", nameof(statementId));
        return _repository.GetBankStatementLinesAsync(RequireCompany(companyId), statementId, ct);
    }

    public Task RemoveBankStatementLineAsync(string companyId, Guid lineId, string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        if (lineId == Guid.Empty) throw new ArgumentException("Statement line is required.", nameof(lineId));
        return _repository.RemoveBankStatementLineAsync(RequireCompany(companyId), lineId, RequireUser(userId), ct);
    }

    /// <summary>Matches one statement line to one book line. The two
    /// amounts must be EQUAL — a partial or mismatched match would hide
    /// exactly the discrepancy the Difference exists to surface; a
    /// genuinely different bank amount stays unmatched until the book
    /// side is corrected or an adjustment entry is posted.</summary>
    public async Task MatchBankLineAsync(string companyId, BankStatementLine statementLine, BankJournalLineRow bookLine, Guid statementId, string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(statementLine);
        ArgumentNullException.ThrowIfNull(bookLine);
        if (statementLine.IsMatched)
            throw new AppError(ErrorCodes.StatementLineAlreadyMatched,
                "The statement line is already matched to a book line; unmatch it first.", statementLine.Id.ToString("D"));
        if (bookLine.IsCleared)
            throw new AppError(ErrorCodes.BookLineAlreadyMatched,
                $"Book line '{bookLine.LineKey}' is already matched to a statement line and cannot be matched again. Unmatch it first; a match is never moved silently.",
                bookLine.LineKey);
        if (statementLine.Amount != bookLine.Amount)
            throw new InvalidOperationException(
                $"Statement amount {statementLine.Amount} does not equal the book line amount {bookLine.Amount}; only equal amounts can be matched.");
        var statement = await _repository.GetBankStatementAsync(companyId, statementId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Bank statement was not found for this company.");
        if (statement.Status != BankStatementStatuses.Open)
            throw new AppError(ErrorCodes.BankStatementClosed,
                $"Bank statement '{statementId:D}' is closed and can no longer be changed. Reopen it with the BANK.RECONCILIATION.REOPEN permission and a recorded reason first.",
                statementId.ToString("D"));
        if (statementLine.StatementId != Guid.Empty && statementLine.StatementId != statementId)
            throw new InvalidOperationException("The statement line does not belong to this statement.");
        var mark = new BankReconciliationMark
        {
            JournalEntryId = bookLine.EntryId,
            JournalLineKey = bookLine.LineKey,
            AccountCode = statement.AccountCode,
            StatementDate = statement.StatementDate,
            StatementRef = statement.StatementRef,
            ClearedAmount = bookLine.Amount,
            StatementId = statementId,
            StatementLineId = statementLine.Id
        };
        await _repository.MatchBankLineAsync(companyId, statementLine.Id, mark, RequireUser(userId), ct).ConfigureAwait(false);
    }

    public Task UnmatchBankLineAsync(string companyId, Guid statementLineId, string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        if (statementLineId == Guid.Empty) throw new ArgumentException("Statement line is required.", nameof(statementLineId));
        return _repository.UnmatchBankLineAsync(RequireCompany(companyId), statementLineId, RequireUser(userId), ct);
    }

    /// <summary>Closes a statement once it fully reconciles: the
    /// difference must be exactly zero (ACC-5016 otherwise) — a
    /// statement that still disagrees with the books stays open.</summary>
    public async Task CloseBankStatementAsync(string companyId, Guid statementId, string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        RequireCompany(companyId);
        if (statementId == Guid.Empty) throw new ArgumentException("Statement is required.", nameof(statementId));
        var statement = await _repository.GetBankStatementAsync(companyId, statementId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Bank statement was not found for this company.");
        if (statement.Status == BankStatementStatuses.Closed)
            throw new InvalidOperationException("Bank statement is already closed.");
        var bookLines = await _repository.GetBankJournalLinesAsync(companyId, statement.AccountCode, ct).ConfigureAwait(false);
        var statementLines = await _repository.GetBankStatementLinesAsync(companyId, statementId, ct).ConfigureAwait(false);
        var totals = ComputeTotals(bookLines, statement, statementLines);
        if (totals.Difference != 0m)
            throw new AppError(ErrorCodes.BankStatementNotReconciled,
                $"The statement cannot be closed: its difference is {totals.Difference}, not zero. Match the remaining statement movement first.",
                statementId.ToString("D"));
        await _repository.CloseBankStatementAsync(companyId, statementId, RequireUser(userId), ct).ConfigureAwait(false);
    }

    /// <summary>Reopens a closed statement — the ONLY way it becomes
    /// editable again. Gated on BANK.RECONCILIATION.REOPEN (separate
    /// from execute, seeded to administrators by migration 178) and a
    /// recorded reason written to the audit row in the same
    /// transaction as the status change.</summary>
    public async Task ReopenBankStatementAsync(string companyId, Guid statementId, string userId, string? reason, bool reopenAuthorized = false, CancellationToken ct = default)
    {
        if (!reopenAuthorized)
            throw new AppError(ErrorCodes.PermissionDenied,
                "Reopening a closed bank statement requires the BANK.RECONCILIATION.REOPEN permission.");
        RequireCompany(companyId);
        if (statementId == Guid.Empty) throw new ArgumentException("Statement is required.", nameof(statementId));
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.BankStatementReopenReasonRequired,
                $"Reopening bank statement '{statementId:D}' requires a recorded reason.",
                statementId.ToString("D"));
        var statement = await _repository.GetBankStatementAsync(companyId, statementId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Bank statement was not found for this company.");
        if (statement.Status != BankStatementStatuses.Closed)
            throw new InvalidOperationException("Bank statement is not closed.");
        await _repository.ReopenBankStatementAsync(companyId, statementId, RequireUser(userId), reason.Trim(), ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Bank import (141)

    /// <summary>Parses a statement file and duplicate-checks it
    /// against the account's live lines. Writes nothing. The target
    /// statement must exist for the company and be Open
    /// (ACC-5029 otherwise).</summary>
    public async Task<BankImportPreview> PreviewBankImportAsync(
        string companyId, Guid statementId, string fileName, byte[] content,
        BankImportMapping? mapping = null, CancellationToken ct = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(content);
        var statement = await RequireImportTargetAsync(companyId, statementId, ct).ConfigureAwait(false);
        var parsed = BankStatementParser.Parse(fileName, content, mapping);
        var existing = await _repository.GetBankImportExistingAsync(companyId, statement.AccountCode, ct).ConfigureAwait(false);
        var valid = parsed.Lines.Where(l => l.IsValid).ToList();
        var evaluated = BankImportKeys.Evaluate(valid, existing);
        var rows = new List<BankImportPreviewRow>();
        var validIndex = 0;
        foreach (var line in parsed.Lines)
        {
            if (!line.IsValid)
            {
                rows.Add(new BankImportPreviewRow(line, BankImportStatuses.Error, string.Empty));
                continue;
            }
            var (key, duplicate) = evaluated[validIndex++];
            rows.Add(new BankImportPreviewRow(line,
                duplicate ? BankImportStatuses.Duplicate : BankImportStatuses.New, key));
        }
        return new BankImportPreview(parsed.Format, fileName ?? string.Empty,
            BankStatementParser.Sha256Hex(content), rows, parsed.Headers, parsed.DetectedMapping,
            parsed.PeriodFrom, parsed.PeriodTo, parsed.ClosingBalance, parsed.ExternalAccountId);
    }

    /// <summary>Commits a statement import. A file with unreadable
    /// rows is refused whole (ACC-5027) so a partial import can
    /// never silently drop bank movements; duplicates are skipped
    /// and counted. Import creates no journal entries and no marks.</summary>
    public async Task<BankImportResult> ImportBankStatementAsync(
        string companyId, Guid statementId, string fileName, byte[] content,
        string userId, BankImportMapping? mapping = null, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(content);
        await RequireImportTargetAsync(companyId, statementId, ct).ConfigureAwait(false);
        var parsed = BankStatementParser.Parse(fileName, content, mapping);
        var firstError = parsed.Lines.FirstOrDefault(l => !l.IsValid);
        if (firstError is not null)
            throw new AppError(ErrorCodes.BankImportParseFailed,
                firstError.Error ?? "A statement row could not be read.", firstError.SourceLine.ToString());
        if (parsed.Lines.Count == 0)
            throw new AppError(ErrorCodes.BankImportEmpty, "The statement file contains no importable lines.");
        return await _repository.ImportBankStatementAsync(companyId, statementId, parsed.Lines,
            fileName ?? string.Empty, BankStatementParser.Sha256Hex(content), parsed.Format,
            RequireUser(userId), ct).ConfigureAwait(false);
    }

    private async Task<BankStatement> RequireImportTargetAsync(string companyId, Guid statementId, CancellationToken ct)
    {
        if (statementId == Guid.Empty)
            throw new AppError(ErrorCodes.BankImportTargetInvalid, "No import target statement was selected.");
        var statement = await _repository.GetBankStatementAsync(companyId, statementId, ct).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.BankImportTargetInvalid,
                "Bank statement was not found for this company.", statementId.ToString("D"));
        if (statement.Status != BankStatementStatuses.Open)
            throw new AppError(ErrorCodes.BankImportTargetInvalid,
                "Bank statement is closed; its lines can no longer change.", statementId.ToString("D"));
        return statement;
    }

    /// <summary>Suggests one-to-one matches between unmatched
    /// statement lines and uncleared posted GL lines of the same
    /// account. Exact amount is mandatory (the existing match rule);
    /// scoring rewards reference/cheque-number agreement first, then
    /// date closeness, then description overlap. Suggestions change
    /// nothing until confirmed.</summary>
    public async Task<IReadOnlyList<BankMatchSuggestion>> SuggestBankMatchesAsync(
        string companyId, Guid statementId, CancellationToken ct = default)
    {
        RequireCompany(companyId);
        var statement = await _repository.GetBankStatementAsync(companyId, statementId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Bank statement was not found for this company.");
        var statementLines = await _repository.GetBankStatementLinesAsync(companyId, statementId, ct).ConfigureAwait(false);
        var bookLines = await _repository.GetBankJournalLinesAsync(companyId, statement.AccountCode, ct).ConfigureAwait(false);
        var open = bookLines.Where(b => !b.IsCleared).ToList();

        var pairs = new List<(BankStatementLine Line, BankJournalLineRow Book, int Score, int DayDiff, string Reason)>();
        foreach (var line in statementLines.Where(l => !l.IsMatched))
        {
            var candidates = open.Where(b => b.Amount == line.Amount).ToList();
            foreach (var book in candidates)
            {
                var (score, reason) = ScoreMatch(line, book);
                var dayDiff = DayDifference(line.LineDate, book.EntryDate);
                if (score >= 10 || candidates.Count == 1)
                    pairs.Add((line, book, Math.Max(score, 5), dayDiff, reason));
            }
        }
        var usedLines = new HashSet<Guid>();
        var usedBooks = new HashSet<string>(StringComparer.Ordinal);
        var suggestions = new List<BankMatchSuggestion>();
        foreach (var pair in pairs.OrderByDescending(p => p.Score).ThenBy(p => p.DayDiff))
        {
            if (!usedLines.Add(pair.Line.Id) || !usedBooks.Add(pair.Book.LineKey))
                continue;
            suggestions.Add(new BankMatchSuggestion(pair.Line.Id, pair.Book.LineKey, pair.Book.EntryId,
                pair.Book.DocNo, pair.Book.EntryDate, pair.Line.Amount, pair.Score, pair.Reason));
        }
        return suggestions;
    }

    /// <summary>Confirms user-selected suggestions through the
    /// existing match path (fresh rows, amounts re-validated).
    /// Returns how many matches were made; a pair that no longer
    /// validates is skipped and reported in the failure count.</summary>
    public async Task<(int Matched, int Failed)> ConfirmBankMatchesAsync(
        string companyId, Guid statementId, IReadOnlyList<BankMatchSuggestion> selected,
        string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(selected);
        var matched = 0;
        var failed = 0;
        foreach (var suggestion in selected)
        {
            try
            {
                var statementLines = await _repository.GetBankStatementLinesAsync(companyId, statementId, ct).ConfigureAwait(false);
                var statement = await _repository.GetBankStatementAsync(companyId, statementId, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Bank statement was not found for this company.");
                var bookLines = await _repository.GetBankJournalLinesAsync(companyId, statement.AccountCode, ct).ConfigureAwait(false);
                var line = statementLines.FirstOrDefault(l => l.Id == suggestion.StatementLineId && !l.IsMatched);
                var book = bookLines.FirstOrDefault(b => b.LineKey == suggestion.JournalLineKey && !b.IsCleared);
                if (line is null || book is null)
                {
                    failed++;
                    continue;
                }
                await MatchBankLineAsync(companyId, line, book, statementId, userId, executeAuthorized, ct).ConfigureAwait(false);
                matched++;
            }
            catch (Exception ex) when (ex is AppError or InvalidOperationException)
            {
                failed++;
            }
        }
        return (matched, failed);
    }

    private static (int Score, string Reason) ScoreMatch(BankStatementLine line, BankJournalLineRow book)
    {
        var score = 0;
        var reason = "Amount";
        var reference = BankImportKeys.Normalize(line.Reference);
        var memo = BankImportKeys.Normalize(book.Memo);
        var docNo = BankImportKeys.Normalize(book.DocNo);
        if (reference.Length > 0 && (reference == docNo || memo.Contains(reference, StringComparison.Ordinal)))
        {
            score += 100;
            reason = memo.Contains("CHEQUE", StringComparison.Ordinal) ? "Cheque" : "Reference";
        }
        var dayDiff = DayDifference(line.LineDate, book.EntryDate);
        var dateScore = dayDiff == 0 ? 40 : dayDiff <= 3 ? 30 : dayDiff <= 7 ? 20 : dayDiff <= 31 ? 10 : 0;
        score += dateScore;
        if (dateScore > 0 && reason == "Amount")
            reason = "Date";
        var description = BankImportKeys.Normalize(line.Description);
        if (description.Length > 0 && memo.Length > 0)
        {
            var bookTokens = new HashSet<string>(memo.Split(' '), StringComparer.Ordinal);
            if (description.Split(' ').Any(t => t.Length >= 4 && bookTokens.Contains(t)))
            {
                score += 15;
                if (reason == "Amount")
                    reason = "Description";
            }
        }
        return (score, reason);
    }

    private static int DayDifference(DateOnly lineDate, string entryDate)
        => DateOnly.TryParseExact(entryDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var bookDate)
            ? Math.Abs(lineDate.DayNumber - bookDate.DayNumber)
            : int.MaxValue;

    public async Task SaveBankMarksAsync(string companyId, IReadOnlyList<BankReconciliationMark> marks, string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(marks);
        foreach (var mark in marks)
        {
            if (string.IsNullOrWhiteSpace(mark.JournalLineKey))
                throw new InvalidOperationException("Every reconciliation mark needs a journal line.");
            if (string.IsNullOrWhiteSpace(mark.AccountCode))
                throw new InvalidOperationException("Every reconciliation mark needs an account code.");
        }
        await _repository.SaveBankMarksAsync(companyId, marks, RequireUser(userId), ct).ConfigureAwait(false);
    }

    public Task UnmarkBankLinesAsync(string companyId, IReadOnlyList<string> lineKeys, string userId, bool executeAuthorized = false, CancellationToken ct = default)
    {
        RequireBankExecute(executeAuthorized);
        ArgumentNullException.ThrowIfNull(lineKeys);
        if (lineKeys.Count == 0)
            throw new InvalidOperationException("Select at least one cleared line to unmark.");
        return _repository.UnmarkBankLinesAsync(RequireCompany(companyId), lineKeys, RequireUser(userId), ct);
    }

    // ------------------------------------------------------------ POS closing

    public Task<PosSalesSummary> GetPosSalesSummaryAsync(string companyId, DateOnly businessDate, CancellationToken ct = default)
        => _repository.GetPosSalesSummaryAsync(RequireCompany(companyId), businessDate, ct);

    /// <summary>Expected cash = opening float + POS sales for the date.</summary>
    public static decimal ComputeExpected(decimal openingAmount, PosSalesSummary sales) => openingAmount + sales.Total;

    /// <summary>Closing difference = counted - expected (negative = short).</summary>
    public static decimal ComputeDifference(decimal countedAmount, decimal expectedAmount) => countedAmount - expectedAmount;

    public async Task<Guid> SavePosClosingAsync(string companyId, PosCashClosing closing, string userId, CancellationToken ct = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(closing);
        if (string.IsNullOrWhiteSpace(closing.TerminalCode))
            throw new InvalidOperationException("Terminal code is required.");
        if (closing.OpeningAmount < 0 || closing.ExpectedAmount < 0 || closing.CountedAmount < 0)
            throw new InvalidOperationException("Closing amounts cannot be negative.");
        closing.TerminalCode = closing.TerminalCode.Trim();
        closing.Difference = ComputeDifference(closing.CountedAmount, closing.ExpectedAmount);
        await _repository.SavePosClosingAsync(companyId, closing, RequireUser(userId), ct).ConfigureAwait(false);
        return closing.Id;
    }

    public Task<IReadOnlyList<PosCashClosing>> GetPosClosingsAsync(string companyId, CancellationToken ct = default)
        => _repository.GetPosClosingsAsync(RequireCompany(companyId), ct);

    // ------------------------------------------------------------ Outbox / audit

    public Task<IReadOnlyList<OutboundMessageRow>> GetOutboundMessagesAsync(string companyId, CancellationToken ct = default)
        => _repository.GetOutboundMessagesAsync(RequireCompany(companyId), ct);

    public Task RetryOutboundMessageAsync(long messageId, CancellationToken ct = default)
    {
        if (messageId <= 0)
            throw new ArgumentException("Message is required.", nameof(messageId));
        return _repository.RetryOutboundMessageAsync(messageId, ct);
    }

    public Task<IReadOnlyList<SecurityAuditRow>> GetSecurityAuditAsync(string companyId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
        => _repository.GetSecurityAuditAsync(RequireCompany(companyId), from, to, ct);

    public Task<IReadOnlyList<JournalAuditRow>> GetJournalAuditAsync(string companyId, DateOnly? from, DateOnly? to, CancellationToken ct = default)
        => _repository.GetJournalAuditAsync(RequireCompany(companyId), from, to, ct);

    // ------------------------------------------------------------ Maintenance / fiscal

    public Task VacuumAnalyzeAsync(CancellationToken ct = default) => _repository.VacuumAnalyzeAsync(ct);
    public Task<string> GetIntegritySummaryAsync(CancellationToken ct = default) => _repository.GetIntegritySummaryAsync(ct);

    /// <summary>Read-only trial-balance integrity audit (B5).</summary>
    public Task<TrialBalanceIntegrityResult> GetTrialBalanceIntegrityAsync(string companyId, CancellationToken ct = default)
        => _repository.GetTrialBalanceIntegrityAsync(RequireCompany(companyId), ct);

    public Task<long> SaveMaintenanceReportAsync(string companyId, string userId, string provider, string status,
        int checkCount, int passedCount, int warningCount, int failedCount, string reportJson, CancellationToken ct = default)
        => _repository.SaveMaintenanceReportAsync(RequireCompany(companyId), RequireUser(userId), provider, status,
            checkCount, passedCount, warningCount, failedCount, reportJson, ct);

    public Task<IReadOnlyList<MaintenanceReportRecord>> GetMaintenanceReportsAsync(string companyId, int limit = 100, CancellationToken ct = default)
        => _repository.GetMaintenanceReportsAsync(RequireCompany(companyId), limit, ct);

    public Task<MaintenanceReportRecord?> GetMaintenanceReportAsync(string companyId, long reportNo, CancellationToken ct = default)
        => _repository.GetMaintenanceReportAsync(RequireCompany(companyId), reportNo, ct);

    /// <summary>Applied-migration facts (count + highest id) for the Tools health panel.</summary>
    public Task<SchemaVersionInfo> GetSchemaVersionAsync(CancellationToken ct = default)
        => _repository.GetSchemaVersionAsync(ct);

    /// <summary>
    /// Recalculate Costs (B5): replays stock valuation for the whole
    /// company from <paramref name="fromDate"/> onward through the
    /// injected engine. The engine records the job itself
    /// (stock_revaluation_jobs) and refuses ranges touching a closed
    /// fiscal period (INV-6004).
    /// </summary>
    public async Task<RecalculationOutcome> RecalculateCostsAsync(
        string companyId, DateOnly fromDate, string? reason, string userId, CancellationToken ct = default)
    {
        var company = RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("A user is required.", nameof(userId));
        if (_recalculateCosts is null)
            throw new InvalidOperationException("Recalculate Costs is not configured for this host.");
        return await _recalculateCosts(company, fromDate, reason, userId.Trim(), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Recalculate Costs preview (feat/recalc-costs-gl): every cost
    /// change a run over the range WOULD produce and the GL adjustment
    /// each change implies. Writes nothing — no stock, no GL, no run
    /// record. The engine refuses ranges ending before a later
    /// in-scope movement (INV-6018) and ranges touching a closed
    /// period (INV-6004).
    /// </summary>
    public async Task<RecalculationPreview> PreviewRecalculationAsync(
        string companyId, DateOnly fromDate, DateOnly toDate, CancellationToken ct = default)
    {
        var company = RequireCompany(companyId);
        if (toDate < fromDate)
            throw new ArgumentException("The range end date cannot precede its start date.", nameof(toDate));
        if (_previewRecalculation is null)
            throw new InvalidOperationException("Recalculate Costs preview is not configured for this host.");
        return await _previewRecalculation(company, fromDate, toDate, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Posts the approved preview's GL adjustments as real journal
    /// entries through the central posting engine and persists the run
    /// record. The engine re-runs the replay first and posts only when
    /// the fresh result still matches the approved preview exactly
    /// (INV-6017 otherwise) — no posting without preview + approval,
    /// and no adjustment without a matching shown cost change.
    /// </summary>
    public async Task<RecalculationApplyResult> ApplyRecalculationAsync(
        string companyId, DateOnly fromDate, DateOnly toDate, string? reason, string userId,
        DateOnly entryDate, RecalculationPreview approvedPreview, CancellationToken ct = default)
    {
        var company = RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("A user is required.", nameof(userId));
        ArgumentNullException.ThrowIfNull(approvedPreview);
        if (toDate < fromDate)
            throw new ArgumentException("The range end date cannot precede its start date.", nameof(toDate));
        if (_applyRecalculation is null)
            throw new InvalidOperationException("Recalculate Costs posting is not configured for this host.");
        return await _applyRecalculation(company, fromDate, toDate, reason, userId.Trim(), entryDate, approvedPreview, ct)
            .ConfigureAwait(false);
    }

    /// <summary>The window's default recalculation range: the open
    /// fiscal period containing today.</summary>
    public async Task<(DateOnly From, DateOnly To)> GetRecalculationDefaultRangeAsync(
        string companyId, CancellationToken ct = default)
    {
        var company = RequireCompany(companyId);
        if (_recalculationDefaultRange is null)
            throw new InvalidOperationException("Recalculate Costs is not configured for this host.");
        return await _recalculationDefaultRange(company, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<FiscalYearRow>> GetFiscalYearsAsync(string companyId, CancellationToken ct = default)
        => _repository.GetFiscalYearsAsync(RequireCompany(companyId), ct);

    public Task CreateNextFiscalYearAsync(string companyId, string userId, CancellationToken ct = default)
        => _repository.CreateNextFiscalYearAsync(RequireCompany(companyId), RequireUser(userId), ct);

    public Task<RolloverNewDbResult> RolloverToNewDatabaseAsync(
        string companyId, string userId, string targetConnectionString,
        DateOnly openingDate, string newCompanyCode, string newCompanyName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetConnectionString))
            throw new ArgumentException("A target database is required.", nameof(targetConnectionString));
        if (string.IsNullOrWhiteSpace(newCompanyCode))
            throw new ArgumentException("A new company code is required.", nameof(newCompanyCode));
        if (string.IsNullOrWhiteSpace(newCompanyName))
            throw new ArgumentException("A new company name is required.", nameof(newCompanyName));
        return _repository.RolloverToNewDatabaseAsync(
            RequireCompany(companyId), RequireUser(userId),
            targetConnectionString.Trim(), openingDate,
            newCompanyCode.Trim(), newCompanyName.Trim(), ct);
    }

    public Task<ClosingEntryPreviewRow> PreviewClosingEntryAsync(string companyId, long fiscalYearId, string? closingAccountCode = null, CancellationToken ct = default)
    {
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        return _repository.PreviewClosingEntryAsync(
            RequireCompany(companyId), fiscalYearId, closingAccountCode, ct);
    }

    public Task<ClosingEntryResultRow> GenerateClosingEntryAsync(string companyId, long fiscalYearId, string userId, string? closingAccountCode = null, CancellationToken ct = default)
    {
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        return _repository.GenerateClosingEntryAsync(
            RequireCompany(companyId), fiscalYearId, RequireUser(userId),
            closingAccountCode, ct);
    }

    public Task CloseFiscalYearAsync(string companyId, long fiscalYearId, string userId, CancellationToken ct = default)
    {
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        return _repository.CloseFiscalYearAsync(RequireCompany(companyId), fiscalYearId, RequireUser(userId), ct);
    }

    public Task ReopenFiscalYearAsync(string companyId, long fiscalYearId, string userId, string reason, CancellationToken ct = default)
    {
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("Reopening a fiscal year requires a recorded reason.");
        return _repository.ReopenFiscalYearAsync(RequireCompany(companyId), fiscalYearId, RequireUser(userId), reason.Trim(), ct);
    }

    // ------------------------------------------------------------ Period close

    public Task<IReadOnlyList<FiscalPeriodRow>> GetFiscalPeriodsAsync(string companyId, long fiscalYearId, CancellationToken ct = default)
    {
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        return _repository.GetFiscalPeriodsAsync(RequireCompany(companyId), fiscalYearId, ct);
    }

    public Task<IReadOnlyList<PeriodUnpostedItemRow>> GetPeriodUnpostedItemsAsync(string companyId, Guid fiscalPeriodId, CancellationToken ct = default)
        => _repository.GetPeriodUnpostedItemsAsync(RequireCompany(companyId), fiscalPeriodId, ct);

    public Task ClosePeriodAsync(string companyId, Guid fiscalPeriodId, string userId, CancellationToken ct = default)
        => _repository.ClosePeriodAsync(RequireCompany(companyId), fiscalPeriodId, RequireUser(userId), ct);

    public Task ReopenPeriodAsync(string companyId, Guid fiscalPeriodId, string userId, string reason, CancellationToken ct = default)
        => _repository.ReopenPeriodAsync(RequireCompany(companyId), fiscalPeriodId, RequireUser(userId), reason, ct);

    public Task DeactivatePeriodEndAndRollForwardAsync(string companyId, string userId, CancellationToken ct = default)
        => _repository.DeactivatePeriodEndAndRollForwardAsync(RequireCompany(companyId), RequireUser(userId), ct);

    // ------------------------------------------------------------ Compression / repost

    public Task<CompressCounts> GetCompressCountsAsync(string companyId, CancellationToken ct = default)
        => _repository.GetCompressCountsAsync(RequireCompany(companyId), ct);

    public Task<int> CompressDeletedDraftsAsync(string companyId, string userId, CancellationToken ct = default)
        => _repository.CompressDeletedDraftsAsync(RequireCompany(companyId), RequireUser(userId), ct);

    public Task<DocumentTotalsRow?> GetDocumentTotalsAsync(string companyId, string table, string docNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(docNo))
            throw new InvalidOperationException("Document number is required.");
        return _repository.GetDocumentTotalsAsync(RequireCompany(companyId), table, docNo.Trim(), ct);
    }

    public async Task ApplyRepostAsync(string companyId, string table, DocumentTotalsRow totals, string userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(totals);
        if (!totals.Differs)
            throw new InvalidOperationException("Stored totals already match the lines; nothing to repost.");
        await _repository.ApplyRepostAsync(RequireCompany(companyId), table, totals, RequireUser(userId), ct).ConfigureAwait(false);
    }

    public Task<DocumentTotalsRow?> GetMfgOrderTotalsAsync(string companyId, string docNo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(docNo))
            throw new InvalidOperationException("Manufacturing order number is required.");
        return _repository.GetMfgOrderTotalsAsync(RequireCompany(companyId), docNo.Trim(), ct);
    }

    public async Task ApplyMfgRepostAsync(string companyId, DocumentTotalsRow totals, string userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(totals);
        if (!totals.Differs)
            throw new InvalidOperationException("Stored totals already match the lines; nothing to repost.");
        await _repository.ApplyMfgRepostAsync(RequireCompany(companyId), totals, RequireUser(userId), ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Support tickets

    public async Task<SupportTicket> CreateTicketAsync(string companyId, SupportTicket ticket, string userId, CancellationToken ct = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(ticket);
        if (!SupportTicketKinds.All.Contains(ticket.Kind))
            throw new InvalidOperationException($"Unknown ticket kind '{ticket.Kind}'.");
        if (string.IsNullOrWhiteSpace(ticket.Subject))
            throw new InvalidOperationException("Ticket subject is required.");
        if (string.IsNullOrWhiteSpace(ticket.Body))
            throw new InvalidOperationException("Ticket details are required.");
        if (!string.IsNullOrWhiteSpace(ticket.ContactEmail) && !ticket.ContactEmail.Contains('@'))
            throw new InvalidOperationException("Contact e-mail does not look valid.");
        ticket.Subject = ticket.Subject.Trim();
        ticket.Body = ticket.Body.Trim();
        return await _repository.CreateTicketAsync(companyId, ticket, RequireUser(userId), ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<SupportTicket>> GetTicketsAsync(string companyId, CancellationToken ct = default)
        => _repository.GetTicketsAsync(RequireCompany(companyId), ct);

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static string RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return userId;
    }
}
