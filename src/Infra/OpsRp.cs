using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral Operations persistence (SQLite + PostgreSQL): parameterized SQL
/// only, company scoping on every statement, single-transaction writes.
/// Covers bank reconciliation marks (035), POS cash closings + support tickets
/// (037), the outbound_messages outbox (006), the audit logs (001/029),
/// fiscal_years roll-over, audited compression of soft-deleted drafts and
/// transactional document-total repost.
/// </summary>
public sealed class OperationsRepository : IOperationsRepository
{
    private const int ListLimit = 1000;

    private readonly string _provider;
    private readonly string _connectionString;

    public OperationsRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider ?? throw new ArgumentNullException(nameof(provider)));
        _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
    }

    internal string Provider => _provider;
    internal string ConnectionString => _connectionString;

    private bool IsPg => _provider == "PostgreSQL";
    private string NotDeleted => IsPg ? "is_deleted = false" : "is_deleted = 0";
    private string Deleted => IsPg ? "is_deleted = true" : "is_deleted = 1";
    // sales/purchase_documents.is_deleted is INTEGER on both providers.
    private string NotDeletedInt => "is_deleted = 0";
    private string DeletedInt => "is_deleted = 1";
    private string NowExpr => IsPg ? "now()" : "datetime('now')";
    private object Bool(bool value) => IsPg ? value : (value ? 1 : 0);

    /// <summary>
    /// Callers of this repository pass the company CODE (BankRecWin passes
    /// the shell's CurrentCompanyCode), but chart_of_accounts and
    /// journal_entries are keyed by the company Guid (migration 059
    /// unification). Resolve code -&gt; Guid through the companies row for
    /// those two families; code-keyed tables (banks, marks, documents)
    /// keep using the passed value unchanged.
    /// </summary>
    private async Task<string> ResolveChartCompanyAsync(DbConnection connection, string companyId, CancellationToken ct)
    {
        var value = companyId.Trim();
        if (Guid.TryParse(value, out _))
            return value;
        if (!await TableExistsAsync(connection, "companies").ConfigureAwait(false))
            return value;
        await using var cmd = CreateCommand(connection, null,
            "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @company");
        Add(cmd, "@company", value);
        var resolved = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        var text = resolved is null or DBNull ? null : Convert.ToString(resolved, CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(text) ? value : text!;
    }

    // ------------------------------------------------------------ Bank rec

    public async Task<IReadOnlyList<BankAccountOption>> GetBankAccountsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        if (await TableExistsAsync(connection, "banks").ConfigureAwait(false))
        {
            var bankRows = await QueryOptionsAsync(connection,
                $"SELECT gl_account_code, name_en FROM banks WHERE company_id = @company AND gl_account_code IS NOT NULL AND gl_account_code <> '' AND {NotDeleted} ORDER BY name_en",
                companyId, cancellationToken).ConfigureAwait(false);
            if (bankRows.Count > 0)
                return bankRows;
        }

        // Canonical chart only (migration 059): the legacy accounts table
        // no longer exists. Reconcile-flagged accounts win; otherwise fall
        // back to postable asset accounts.
        if (await TableExistsAsync(connection, "chart_of_accounts").ConfigureAwait(false))
        {
            var chartCompany = await ResolveChartCompanyAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
            var flagged = await QueryOptionsAsync(connection,
                $"SELECT account_code, account_name FROM chart_of_accounts WHERE CAST(company_id AS TEXT) = @company AND allow_reconcile = {(IsPg ? "true" : "1")} AND {NotDeleted} ORDER BY account_code",
                chartCompany, cancellationToken).ConfigureAwait(false);
            if (flagged.Count > 0)
                return flagged;

            return await QueryOptionsAsync(connection,
                $"SELECT account_code, account_name FROM chart_of_accounts WHERE CAST(company_id AS TEXT) = @company AND account_type = 'ASSET' AND is_postable = {(IsPg ? "true" : "1")} AND {NotDeleted} ORDER BY account_code",
                chartCompany, cancellationToken).ConfigureAwait(false);
        }

        return Array.Empty<BankAccountOption>();
    }

    private async Task<List<BankAccountOption>> QueryOptionsAsync(DbConnection connection, string sql, string companyId, CancellationToken ct)
    {
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        var result = new List<BankAccountOption>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var code = ReadString(reader, 0);
            if (string.IsNullOrWhiteSpace(code))
                continue;
            var name = ReadString(reader, 1);
            result.Add(new BankAccountOption
            {
                AccountCode = code.Trim(),
                DisplayName = string.IsNullOrWhiteSpace(name) ? code.Trim() : $"{code.Trim()} - {name.Trim()}"
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<BankJournalLineRow>> GetBankJournalLinesAsync(string companyId, string accountCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(accountCode))
            throw new ArgumentException("Account code is required.", nameof(accountCode));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        // Resolve the account code to the line-level account_id values used
        // by journal_entry_lines: the canonical chart_of_accounts.account_id
        // (text/uuid). The legacy integer accounts ids are gone (059).
        var chartCompany = await ResolveChartCompanyAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        var accountIds = new List<string>();
        if (await TableExistsAsync(connection, "chart_of_accounts").ConfigureAwait(false))
        {
            await using var cmd = CreateCommand(connection, null,
                "SELECT CAST(account_id AS TEXT) FROM chart_of_accounts WHERE CAST(company_id AS TEXT) = @company AND account_code = @code");
            Add(cmd, "@company", chartCompany);
            Add(cmd, "@code", accountCode.Trim());
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var v = ReadString(r, 0);
                if (!string.IsNullOrWhiteSpace(v)) accountIds.Add(v!);
            }
        }
        // Free-entry fallback: the code itself may be the stored account_id.
        if (accountIds.Count == 0)
            accountIds.Add(accountCode.Trim());

        var inList = string.Join(", ", accountIds.Select((_, i) => $"@acct{i}"));
        var sql = $"""
            SELECT CAST(l.journal_entry_line_id AS TEXT), CAST(j.journal_entry_id AS TEXT),
                   CAST(j.entry_date AS TEXT), COALESCE(j.document_number, CAST(j.journal_entry_id AS TEXT)),
                   COALESCE(l.note, j.description), l.debit, l.credit,
                   m.statement_date, m.statement_ref, m.id
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON CAST(j.journal_entry_id AS TEXT) = CAST(l.journal_entry_id AS TEXT)
            LEFT JOIN bank_reconciliation_marks m
              ON m.company_id = @company AND m.journal_line_key = CAST(l.journal_entry_line_id AS TEXT)
            WHERE CAST(j.company_id AS TEXT) = @companyGuid AND j.status IN (1, 2) AND CAST(l.account_id AS TEXT) IN ({inList})
            ORDER BY j.entry_date, l.line_number
            """;
        // No row cap (BNK-03: the old LIMIT 1000 silently truncated the
        // book side, so every total — and any difference computed from
        // it — was wrong for accounts with more posted lines).
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        Add(command, "@companyGuid", chartCompany);
        for (var i = 0; i < accountIds.Count; i++)
            Add(command, $"@acct{i}", accountIds[i]);

        var result = new List<BankJournalLineRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var cleared = !reader.IsDBNull(9);
            result.Add(new BankJournalLineRow
            {
                LineKey = ReadString(reader, 0) ?? string.Empty,
                EntryId = ReadString(reader, 1) ?? string.Empty,
                EntryDate = ShortDate(ReadString(reader, 2)),
                DocNo = ReadString(reader, 3) ?? string.Empty,
                Memo = ReadString(reader, 4) ?? string.Empty,
                Debit = ReadDecimal(reader, 5),
                Credit = ReadDecimal(reader, 6),
                IsCleared = cleared,
                Selected = cleared,
                StatementDate = ReadString(reader, 7),
                StatementRef = ReadString(reader, 8)
            });
        }
        return result;
    }

    public async Task SaveBankMarksAsync(string companyId, IReadOnlyList<BankReconciliationMark> marks, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(marks);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var mark in marks)
            {
                // A bare mark must never steal/overwrite a statement
                // match (P1): if the book line's mark is linked to a
                // statement line, refuse whole — unmatching goes
                // through that (open) statement only.
                await using (var steal = CreateCommand(connection, transaction,
                    "SELECT statement_line_id FROM bank_reconciliation_marks WHERE company_id = @company AND journal_line_key = @key"))
                {
                    Add(steal, "@company", companyId.Trim());
                    Add(steal, "@key", mark.JournalLineKey);
                    var linked = await steal.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    if (linked is not null and not DBNull && !string.IsNullOrWhiteSpace(Convert.ToString(linked, CultureInfo.InvariantCulture)))
                        throw new AppError(ErrorCodes.BookLineAlreadyMatched,
                            $"Book line '{mark.JournalLineKey}' is already matched to a statement line and cannot be matched again. Unmatch it from its statement first.",
                            mark.JournalLineKey);
                }
                await using var cmd = CreateCommand(connection, transaction, """
                    INSERT INTO bank_reconciliation_marks
                        (id, company_id, journal_entry_id, journal_line_key, account_code, statement_date, statement_ref, cleared_amount, is_cleared, created_by)
                    VALUES (@id, @company, @entry, @key, @code, @sdate, @sref, @amount, 1, @user)
                    ON CONFLICT (company_id, journal_line_key) DO UPDATE SET
                        statement_date = EXCLUDED.statement_date,
                        statement_ref = EXCLUDED.statement_ref,
                        cleared_amount = EXCLUDED.cleared_amount,
                        is_cleared = 1,
                        updated_by = EXCLUDED.created_by,
                        updated_at = CURRENT_TIMESTAMP
                    """);
                // SQLite does not support EXCLUDED in the same way in older versions;
                // the statement above is valid for SQLite >= 3.24 and PostgreSQL.
                Add(cmd, "@id", FormatGuid(mark.Id));
                Add(cmd, "@company", companyId.Trim());
                Add(cmd, "@entry", mark.JournalEntryId);
                Add(cmd, "@key", mark.JournalLineKey);
                Add(cmd, "@code", mark.AccountCode.Trim());
                Add(cmd, "@sdate", mark.StatementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(cmd, "@sref", (object?)NullIfBlank(mark.StatementRef) ?? DBNull.Value);
                Add(cmd, "@amount", mark.ClearedAmount);
                Add(cmd, "@user", userId);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_MARK", $"Marked {marks.Count} book line(s) cleared for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task UnmarkBankLinesAsync(string companyId, IReadOnlyList<string> lineKeys, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(lineKeys);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var key in lineKeys)
            {
                // Statement-linked marks are removed only by
                // unmatching on their (open) statement — a bare
                // unmark must not break a closed statement's match.
                await using (var linked = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM bank_reconciliation_marks WHERE company_id = @company AND journal_line_key = @key AND statement_line_id IS NOT NULL"))
                {
                    Add(linked, "@company", companyId.Trim());
                    Add(linked, "@key", key);
                    if (Convert.ToInt64(await linked.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                        throw new AppError(ErrorCodes.BookLineAlreadyMatched,
                            $"Book line '{key}' is matched to a statement line; unmatch it from its statement instead of unmarking it here.",
                            key);
                }
                await using var cmd = CreateCommand(connection, transaction,
                    "DELETE FROM bank_reconciliation_marks WHERE company_id = @company AND journal_line_key = @key AND statement_line_id IS NULL");
                Add(cmd, "@company", companyId.Trim());
                Add(cmd, "@key", key);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_UNMARK", $"Unmarked {lineKeys.Count} book line(s) for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------------------ Bank statements (063)

    public async Task<Guid> SaveBankStatementAsync(string companyId, BankStatement statement, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(statement);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Closed statements are immutable (P1): the update only
            // lands on an OPEN stored row, and status is never taken
            // from the caller (Save cannot reopen). A stored row that
            // exists but is not Open is refused, not re-inserted.
            await using (var update = CreateCommand(connection, transaction, """
                UPDATE bank_statements SET account_code = @code, statement_date = @sdate, statement_ref = @sref,
                    period_from = @from, period_to = @to, opening_balance = @opening, closing_balance = @closing,
                    updated_by = @user, updated_at = CURRENT_TIMESTAMP
                WHERE company_id = @company AND id = @id AND status = 'Open' AND is_deleted = 0
                """))
            {
                BindStatement(update, companyId, statement, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1)
                {
                    await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                        "BANK_STATEMENT_SAVE",
                        $"Saved bank statement {statement.Id:D} ({statement.AccountCode.Trim()}, {statement.StatementDate:yyyy-MM-dd}) for company {companyId.Trim()}.",
                        cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return statement.Id;
                }
            }
            await using (var exists = CreateCommand(connection, transaction,
                "SELECT status FROM bank_statements WHERE company_id = @company AND id = @id AND is_deleted = 0"))
            {
                Add(exists, "@company", companyId.Trim());
                Add(exists, "@id", FormatGuid(statement.Id));
                var stored = await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (stored is not null and not DBNull)
                    throw new AppError(ErrorCodes.BankStatementClosed,
                        $"Bank statement '{statement.Id:D}' is closed and can no longer be changed. Reopen it with the BANK.RECONCILIATION.REOPEN permission and a recorded reason first.",
                        statement.Id.ToString("D"));
            }
            await using var insert = CreateCommand(connection, transaction, """
                INSERT INTO bank_statements
                    (id, company_id, account_code, statement_date, statement_ref, period_from, period_to,
                     opening_balance, closing_balance, status, created_by)
                VALUES (@id, @company, @code, @sdate, @sref, @from, @to, @opening, @closing, @status, @user)
                """);
            BindStatement(insert, companyId, statement, userId);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_STATEMENT_SAVE",
                $"Created bank statement {statement.Id:D} ({statement.AccountCode.Trim()}, {statement.StatementDate:yyyy-MM-dd}) for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return statement.Id;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private void BindStatement(DbCommand command, string companyId, BankStatement statement, string userId)
    {
        Add(command, "@id", FormatGuid(statement.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", statement.AccountCode.Trim());
        Add(command, "@sdate", statement.StatementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@sref", (object?)NullIfBlank(statement.StatementRef) ?? DBNull.Value);
        Add(command, "@from", (object?)statement.PeriodFrom?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        Add(command, "@to", (object?)statement.PeriodTo?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        Add(command, "@opening", statement.OpeningBalance);
        Add(command, "@closing", statement.ClosingBalance);
        Add(command, "@status", BankStatementStatuses.Open);
        Add(command, "@user", userId);
    }

    public async Task<IReadOnlyList<BankStatement>> GetBankStatementsAsync(string companyId, string accountCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, """
            SELECT id, account_code, statement_date, statement_ref, period_from, period_to, opening_balance, closing_balance, status
            FROM bank_statements WHERE company_id = @company AND account_code = @code AND is_deleted = 0
            ORDER BY statement_date DESC, created_at DESC
            """);
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@code", accountCode.Trim());
        var result = new List<BankStatement>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadStatement(reader));
        return result;
    }

    public async Task<BankStatement?> GetBankStatementAsync(string companyId, Guid statementId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, """
            SELECT id, account_code, statement_date, statement_ref, period_from, period_to, opening_balance, closing_balance, status
            FROM bank_statements WHERE company_id = @company AND id = @id AND is_deleted = 0
            """);
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@id", FormatGuid(statementId));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadStatement(reader) : null;
    }

    private static BankStatement ReadStatement(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        AccountCode = ReadString(reader, 1) ?? string.Empty,
        StatementDate = ReadDate(reader, 2) ?? DateOnly.MinValue,
        StatementRef = ReadString(reader, 3),
        PeriodFrom = ReadDate(reader, 4),
        PeriodTo = ReadDate(reader, 5),
        OpeningBalance = ReadDecimal(reader, 6),
        ClosingBalance = ReadDecimal(reader, 7),
        Status = ReadString(reader, 8) ?? BankStatementStatuses.Open
    };

    public async Task<Guid> AddBankStatementLineAsync(string companyId, BankStatementLine line, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(line);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureStatementOpenAsync(connection, transaction, companyId, line.StatementId, cancellationToken).ConfigureAwait(false);
            await using var cmd = CreateCommand(connection, transaction, """
                INSERT INTO bank_statement_lines
                    (id, statement_id, company_id, account_code, line_date, reference, description, amount, matched_journal_line_key, created_by)
                VALUES (@id, @statement, @company, @code, @date, @ref, @desc, @amount, NULL, @user)
                """);
            Add(cmd, "@id", FormatGuid(line.Id));
            Add(cmd, "@statement", FormatGuid(line.StatementId));
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@code", line.AccountCode.Trim());
            Add(cmd, "@date", line.LineDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(cmd, "@ref", (object?)NullIfBlank(line.Reference) ?? DBNull.Value);
            Add(cmd, "@desc", (object?)NullIfBlank(line.Description) ?? DBNull.Value);
            Add(cmd, "@amount", line.Amount);
            Add(cmd, "@user", userId);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_STATEMENT_LINE_ADD",
                $"Added statement line {line.Id:D} ({line.Amount}) to statement {line.StatementId:D} for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return line.Id;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<BankStatementLine>> GetBankStatementLinesAsync(string companyId, Guid statementId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, """
            SELECT id, statement_id, account_code, line_date, reference, description, amount, matched_journal_line_key,
                   import_key, external_id, import_batch_id
            FROM bank_statement_lines WHERE company_id = @company AND statement_id = @statement AND is_deleted = 0
            ORDER BY line_date, created_at
            """);
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@statement", FormatGuid(statementId));
        var result = new List<BankStatementLine>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new BankStatementLine
            {
                Id = ReadGuid(reader, 0),
                StatementId = ReadGuid(reader, 1),
                AccountCode = ReadString(reader, 2) ?? string.Empty,
                LineDate = ReadDate(reader, 3) ?? DateOnly.MinValue,
                Reference = ReadString(reader, 4),
                Description = ReadString(reader, 5),
                Amount = ReadDecimal(reader, 6),
                MatchedJournalLineKey = ReadString(reader, 7),
                ImportKey = ReadString(reader, 8),
                ExternalId = ReadString(reader, 9),
                ImportBatchId = reader.IsDBNull(10) ? null : ReadGuid(reader, 10)
            });
        }
        return result;
    }

    public async Task RemoveBankStatementLineAsync(string companyId, Guid lineId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Guid statementId;
            await using (var check = CreateCommand(connection, transaction,
                "SELECT CAST(statement_id AS TEXT) FROM bank_statement_lines WHERE company_id = @company AND id = @id AND is_deleted = 0"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(lineId));
                var value = await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is null or DBNull)
                    throw new InvalidOperationException("Statement line was not found for this company.");
                statementId = Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
            }
            // Closed statement lines are immutable too (P1).
            await EnsureStatementOpenAsync(connection, transaction, companyId, statementId, cancellationToken).ConfigureAwait(false);
            await using var cmd = CreateCommand(connection, transaction, """
                UPDATE bank_statement_lines SET is_deleted = {(IsPg ? "true" : "1")}, updated_by = @user, updated_at = CURRENT_TIMESTAMP
                WHERE company_id = @company AND id = @id AND is_deleted = 0 AND matched_journal_line_key IS NULL
                """);
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@id", FormatGuid(lineId));
            Add(cmd, "@user", userId);
            if (await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Statement line was not found, already removed, or is matched (unmatch it first).");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_STATEMENT_LINE_REMOVE",
                $"Removed statement line {lineId:D} from statement {statementId:D} for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task MatchBankLineAsync(string companyId, Guid statementLineId, BankReconciliationMark mark, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(mark);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The statement line must exist, belong to an OPEN statement,
            // and be currently unmatched.
            Guid statementId;
            string? existingMatch;
            await using (var check = CreateCommand(connection, transaction, """
                SELECT CAST(statement_id AS TEXT), matched_journal_line_key FROM bank_statement_lines
                WHERE company_id = @company AND id = @id AND is_deleted = 0
                """))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(statementLineId));
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Statement line was not found for this company.");
                statementId = ReadGuid(reader, 0);
                existingMatch = ReadString(reader, 1);
            }
            if (!string.IsNullOrWhiteSpace(existingMatch))
                throw new AppError(ErrorCodes.StatementLineAlreadyMatched,
                    "The statement line is already matched to a book line; unmatch it first.", statementLineId.ToString("D"));
            await EnsureStatementOpenAsync(connection, transaction, companyId, statementId, cancellationToken).ConfigureAwait(false);

            // Match stealing guard (P1), re-checked INSIDE the
            // transaction (the service's IsCleared is a stale read):
            // the book line must have NO existing mark and NO other
            // statement line may already claim it. The insert below
            // is a plain INSERT — the old ON CONFLICT upsert silently
            // moved another statement's match to this one. The
            // unique index of migration 178 is the second line.
            await using (var steal = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM bank_reconciliation_marks WHERE company_id = @company AND journal_line_key = @key"))
            {
                Add(steal, "@company", companyId.Trim());
                Add(steal, "@key", mark.JournalLineKey);
                if (Convert.ToInt64(await steal.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new AppError(ErrorCodes.BookLineAlreadyMatched,
                        $"Book line '{mark.JournalLineKey}' is already matched to a statement line and cannot be matched again. Unmatch it first; a match is never moved silently.",
                        mark.JournalLineKey);
            }
            await using (var claim = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM bank_statement_lines WHERE company_id = @company AND matched_journal_line_key = @key AND is_deleted = 0"))
            {
                Add(claim, "@company", companyId.Trim());
                Add(claim, "@key", mark.JournalLineKey);
                if (Convert.ToInt64(await claim.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new AppError(ErrorCodes.BookLineAlreadyMatched,
                        $"Book line '{mark.JournalLineKey}' is already matched to a statement line and cannot be matched again. Unmatch it first; a match is never moved silently.",
                        mark.JournalLineKey);
            }

            await using (var upsert = CreateCommand(connection, transaction, """
                INSERT INTO bank_reconciliation_marks
                    (id, company_id, journal_entry_id, journal_line_key, account_code, statement_date, statement_ref, cleared_amount, is_cleared, statement_id, statement_line_id, created_by)
                VALUES (@id, @company, @entry, @key, @code, @sdate, @sref, @amount, 1, @statement, @sline, @user)
                """))
            {
                Add(upsert, "@id", FormatGuid(mark.Id));
                Add(upsert, "@company", companyId.Trim());
                Add(upsert, "@entry", mark.JournalEntryId);
                Add(upsert, "@key", mark.JournalLineKey);
                Add(upsert, "@code", mark.AccountCode.Trim());
                Add(upsert, "@sdate", mark.StatementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(upsert, "@sref", (object?)NullIfBlank(mark.StatementRef) ?? DBNull.Value);
                Add(upsert, "@amount", mark.ClearedAmount);
                Add(upsert, "@statement", FormatGuid(statementId));
                Add(upsert, "@sline", FormatGuid(statementLineId));
                Add(upsert, "@user", userId);
                await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var link = CreateCommand(connection, transaction, """
                UPDATE bank_statement_lines SET matched_journal_line_key = @key, updated_by = @user, updated_at = CURRENT_TIMESTAMP
                WHERE company_id = @company AND id = @id AND matched_journal_line_key IS NULL AND is_deleted = 0
                """);
            Add(link, "@key", mark.JournalLineKey);
            Add(link, "@user", userId);
            Add(link, "@company", companyId.Trim());
            Add(link, "@id", FormatGuid(statementLineId));
            if (await link.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Statement line changed while matching; refresh and retry.");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_MATCH",
                $"Matched statement line {statementLineId:D} of statement {statementId:D} to book line {mark.JournalLineKey} ({mark.ClearedAmount}) for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task UnmatchBankLineAsync(string companyId, Guid statementLineId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? matchedKey;
            Guid statementId;
            await using (var check = CreateCommand(connection, transaction, """
                SELECT CAST(statement_id AS TEXT), matched_journal_line_key FROM bank_statement_lines
                WHERE company_id = @company AND id = @id AND is_deleted = 0
                """))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(statementLineId));
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Statement line was not found for this company.");
                statementId = ReadGuid(reader, 0);
                matchedKey = ReadString(reader, 1);
            }
            if (string.IsNullOrWhiteSpace(matchedKey))
                throw new InvalidOperationException("Statement line is not matched.");
            await EnsureStatementOpenAsync(connection, transaction, companyId, statementId, cancellationToken).ConfigureAwait(false);

            await using (var del = CreateCommand(connection, transaction,
                "DELETE FROM bank_reconciliation_marks WHERE company_id = @company AND journal_line_key = @key AND statement_line_id = @sline"))
            {
                Add(del, "@company", companyId.Trim());
                Add(del, "@key", matchedKey);
                Add(del, "@sline", FormatGuid(statementLineId));
                await del.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await using var unlink = CreateCommand(connection, transaction, """
                UPDATE bank_statement_lines SET matched_journal_line_key = NULL, updated_by = @user, updated_at = CURRENT_TIMESTAMP
                WHERE company_id = @company AND id = @id AND is_deleted = 0
                """);
            Add(unlink, "@user", userId);
            Add(unlink, "@company", companyId.Trim());
            Add(unlink, "@id", FormatGuid(statementLineId));
            if (await unlink.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Statement line changed while unmatching; refresh and retry.");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_UNMATCH",
                $"Unmatched statement line {statementLineId:D} of statement {statementId:D} from book line {matchedKey} for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task CloseBankStatementAsync(string companyId, Guid statementId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = CreateCommand(connection, transaction, """
                UPDATE bank_statements SET status = 'Closed', updated_by = @user, updated_at = CURRENT_TIMESTAMP
                WHERE company_id = @company AND id = @id AND status = 'Open' AND is_deleted = 0
                """);
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@id", FormatGuid(statementId));
            Add(cmd, "@user", userId);
            if (await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Statement was not found or is already closed.");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_STATEMENT_CLOSE",
                $"Closed bank statement {statementId:D} for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task ReopenBankStatementAsync(string companyId, Guid statementId, string userId, string reason, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.BankStatementReopenReasonRequired,
                $"Reopening bank statement '{statementId:D}' requires a recorded reason.",
                statementId.ToString("D"));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = CreateCommand(connection, transaction, """
                UPDATE bank_statements SET status = 'Open', updated_by = @user, updated_at = CURRENT_TIMESTAMP
                WHERE company_id = @company AND id = @id AND status = 'Closed' AND is_deleted = 0
                """);
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@id", FormatGuid(statementId));
            Add(cmd, "@user", userId);
            if (await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Statement was not found or is not closed.");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "BANK_STATEMENT_REOPEN",
                $"Reopened bank statement {statementId:D} for company {companyId.Trim()}: {reason.Trim()}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task EnsureStatementOpenAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid statementId, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, transaction,
            "SELECT status FROM bank_statements WHERE company_id = @company AND id = @id AND is_deleted = 0");
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@id", FormatGuid(statementId));
        var status = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (status is null or DBNull)
            throw new InvalidOperationException("Bank statement was not found for this company.");
        if (!string.Equals(Convert.ToString(status, CultureInfo.InvariantCulture), BankStatementStatuses.Open, StringComparison.Ordinal))
            throw new AppError(ErrorCodes.BankStatementClosed,
                $"Bank statement '{statementId:D}' is closed and can no longer be changed. Reopen it with the BANK.RECONCILIATION.REOPEN permission and a recorded reason first.",
                statementId.ToString("D"));
    }

    // ------------------------------------------------------------ Bank import (141)

    public async Task<IReadOnlyList<BankImportExistingLine>> GetBankImportExistingAsync(string companyId, string accountCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadImportExistingAsync(connection, null, companyId, accountCode, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<BankImportExistingLine>> ReadImportExistingAsync(
        DbConnection connection, DbTransaction? transaction, string companyId, string accountCode, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, transaction, """
            SELECT line_date, amount, reference, description, external_id
            FROM bank_statement_lines WHERE company_id = @company AND account_code = @code AND is_deleted = 0
            """);
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@code", accountCode.Trim());
        var result = new List<BankImportExistingLine>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new BankImportExistingLine(
                ReadDate(reader, 0) ?? DateOnly.MinValue,
                ReadDecimal(reader, 1), ReadString(reader, 2), ReadString(reader, 3), ReadString(reader, 4)));
        }
        return result;
    }

    public async Task<BankImportResult> ImportBankStatementAsync(string companyId, Guid statementId, IReadOnlyList<BankImportLine> lines, string fileName, string fileHash, string format, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(lines);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string accountCode;
            await using (var check = CreateCommand(connection, transaction,
                "SELECT account_code, status FROM bank_statements WHERE company_id = @company AND id = @id AND is_deleted = 0"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(statementId));
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new AppError(ErrorCodes.BankImportTargetInvalid,
                        "Bank statement was not found for this company.", statementId.ToString("D"));
                accountCode = ReadString(reader, 0) ?? string.Empty;
                var status = ReadString(reader, 1);
                if (!string.Equals(status, BankStatementStatuses.Open, StringComparison.Ordinal))
                    throw new AppError(ErrorCodes.BankImportTargetInvalid,
                        "Bank statement is closed; its lines can no longer change.", statementId.ToString("D"));
            }

            var valid = lines.Where(l => l.IsValid).ToList();
            var existing = await ReadImportExistingAsync(connection, transaction, companyId, accountCode, cancellationToken).ConfigureAwait(false);
            var evaluated = BankImportKeys.Evaluate(valid, existing);
            var batchId = Guid.NewGuid();
            var imported = 0;
            var duplicates = 0;
            decimal importedTotal = 0m;
            for (var i = 0; i < valid.Count; i++)
            {
                var (key, duplicate) = evaluated[i];
                if (duplicate)
                {
                    duplicates++;
                    continue;
                }
                var line = valid[i];
                await using var cmd = CreateCommand(connection, transaction, """
                    INSERT INTO bank_statement_lines
                        (id, statement_id, company_id, account_code, line_date, reference, description, amount,
                         matched_journal_line_key, import_key, external_id, import_batch_id, created_by)
                    VALUES (@id, @statement, @company, @code, @date, @ref, @desc, @amount, NULL, @key, @external, @batch, @user)
                    """);
                Add(cmd, "@id", FormatGuid(Guid.NewGuid()));
                Add(cmd, "@statement", FormatGuid(statementId));
                Add(cmd, "@company", companyId.Trim());
                Add(cmd, "@code", accountCode);
                Add(cmd, "@date", line.Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(cmd, "@ref", (object?)NullIfBlank(line.Reference) ?? DBNull.Value);
                Add(cmd, "@desc", (object?)NullIfBlank(line.Description) ?? DBNull.Value);
                Add(cmd, "@amount", line.Amount);
                Add(cmd, "@key", key);
                Add(cmd, "@external", (object?)NullIfBlank(line.ExternalId) ?? DBNull.Value);
                Add(cmd, "@batch", FormatGuid(batchId));
                Add(cmd, "@user", userId);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                imported++;
                importedTotal += line.Amount;
            }

            await using (var batch = CreateCommand(connection, transaction, """
                INSERT INTO bank_statement_imports
                    (id, company_id, account_code, statement_id, file_name, file_hash, format,
                     total_lines, imported_lines, duplicate_lines, rejected_lines, created_by)
                VALUES (@id, @company, @code, @statement, @file, @hash, @format, @total, @imported, @duplicates, 0, @user)
                """))
            {
                Add(batch, "@id", FormatGuid(batchId));
                Add(batch, "@company", companyId.Trim());
                Add(batch, "@code", accountCode);
                Add(batch, "@statement", FormatGuid(statementId));
                Add(batch, "@file", (object?)NullIfBlank(fileName) ?? DBNull.Value);
                Add(batch, "@hash", (object?)NullIfBlank(fileHash) ?? DBNull.Value);
                Add(batch, "@format", (object?)NullIfBlank(format) ?? DBNull.Value);
                Add(batch, "@total", valid.Count);
                Add(batch, "@imported", imported);
                Add(batch, "@duplicates", duplicates);
                Add(batch, "@user", userId);
                await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await AuditTx.WriteAsync(connection, transaction, _provider,
                companyId, userId, "BANK_IMPORT",
                $"Imported bank statement file '{fileName}' ({format}, sha256 {fileHash}) into statement {statementId:D}: {imported} new, {duplicates} duplicates skipped.",
                cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new BankImportResult(batchId, imported, duplicates, 0, importedTotal);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------------------ POS closing

    public async Task<PosSalesSummary> GetPosSalesSummaryAsync(string companyId, DateOnly businessDate, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, $"""
            SELECT COUNT(*), COALESCE(SUM(grand_total), 0) FROM sales_documents
            WHERE company_id = @company AND doc_kind = 'SAL' AND doc_date = @date
              AND {NotDeletedInt} AND status <> 'Cancelled'
            """);
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@date", businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return new PosSalesSummary(Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture), ReadDecimal(reader, 1));
        return new PosSalesSummary(0, 0m);
    }

    public async Task SavePosClosingAsync(string companyId, PosCashClosing closing, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(closing);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, """
            INSERT INTO pos_cash_closings
                (id, company_id, terminal_code, business_date, opened_by, closed_by, opening_amount, expected_amount, counted_amount, difference, status, notes, created_by)
            VALUES (@id, @company, @terminal, @date, @opened, @closed, @opening, @expected, @counted, @diff, @status, @notes, @user)
            """);
        Add(cmd, "@id", FormatGuid(closing.Id));
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@terminal", closing.TerminalCode.Trim());
        Add(cmd, "@date", closing.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(cmd, "@opened", (object?)NullIfBlank(closing.OpenedBy) ?? DBNull.Value);
        Add(cmd, "@closed", (object?)NullIfBlank(closing.ClosedBy) ?? DBNull.Value);
        Add(cmd, "@opening", closing.OpeningAmount);
        Add(cmd, "@expected", closing.ExpectedAmount);
        Add(cmd, "@counted", closing.CountedAmount);
        Add(cmd, "@diff", closing.Difference);
        Add(cmd, "@status", string.IsNullOrWhiteSpace(closing.Status) ? "Closed" : closing.Status);
        Add(cmd, "@notes", (object?)NullIfBlank(closing.Notes) ?? DBNull.Value);
        Add(cmd, "@user", userId);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PosCashClosing>> GetPosClosingsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, $"""
            SELECT id, terminal_code, business_date, opened_by, closed_by, opening_amount, expected_amount, counted_amount, difference, status, notes
            FROM pos_cash_closings WHERE company_id = @company ORDER BY business_date DESC, created_at DESC LIMIT {ListLimit}
            """);
        Add(cmd, "@company", companyId.Trim());
        var result = new List<PosCashClosing>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new PosCashClosing
            {
                Id = ReadGuid(reader, 0),
                TerminalCode = ReadString(reader, 1) ?? string.Empty,
                BusinessDate = ReadDate(reader, 2) ?? DateOnly.MinValue,
                OpenedBy = ReadString(reader, 3),
                ClosedBy = ReadString(reader, 4),
                OpeningAmount = ReadDecimal(reader, 5),
                ExpectedAmount = ReadDecimal(reader, 6),
                CountedAmount = ReadDecimal(reader, 7),
                Difference = ReadDecimal(reader, 8),
                Status = ReadString(reader, 9) ?? "Closed",
                Notes = ReadString(reader, 10)
            });
        }
        return result;
    }

    // ------------------------------------------------------------ Outbox

    public async Task<IReadOnlyList<OutboundMessageRow>> GetOutboundMessagesAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, $"""
            SELECT outbound_message_id, channel, recipient_address, COALESCE(subject, ''), status,
                   attempt_count, max_attempts, last_error, CAST(created_at AS TEXT), CAST(next_attempt_at AS TEXT)
            FROM outbound_messages
            WHERE (company_id IS NULL OR company_id = @company)
            ORDER BY outbound_message_id DESC LIMIT {ListLimit}
            """);
        Add(cmd, "@company", companyId.Trim());
        var result = new List<OutboundMessageRow>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new OutboundMessageRow
            {
                Id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Channel = ReadString(reader, 1) ?? string.Empty,
                Recipient = ReadString(reader, 2) ?? string.Empty,
                Subject = ReadString(reader, 3) ?? string.Empty,
                Status = ReadString(reader, 4) ?? string.Empty,
                Attempts = Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
                MaxAttempts = Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture),
                LastError = ReadString(reader, 7),
                CreatedAt = ReadString(reader, 8) ?? string.Empty,
                NextAttemptAt = ReadString(reader, 9)
            });
        }
        return result;
    }

    public async Task RetryOutboundMessageAsync(long messageId, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, $"""
            UPDATE outbound_messages
            SET status = 'QUEUED', attempt_count = 0, last_error = NULL,
                next_attempt_at = {NowExpr}, updated_at = {NowExpr}
            WHERE outbound_message_id = @id AND status = 'FAILED'
            """);
        Add(cmd, "@id", messageId);
        if (await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Only a FAILED outbound message can be retried (it may have been sent or already re-queued).");
    }

    // ------------------------------------------------------------ Audit viewers

    public async Task<IReadOnlyList<SecurityAuditRow>> GetSecurityAuditAsync(string companyId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, $"""
            SELECT security_audit_id, CAST(occurred_at AS TEXT), username, event_type, details
            FROM security_audit_log
            WHERE (company_id IS NULL OR company_id = @company OR company_id = @resolved)
              AND (@from IS NULL OR CAST(occurred_at AS TEXT) >= @from)
              AND (@to IS NULL OR CAST(occurred_at AS TEXT) < @to)
            ORDER BY occurred_at DESC, security_audit_id DESC LIMIT {ListLimit}
            """);
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@resolved", resolved);
        Add(cmd, "@from", (object?)from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        Add(cmd, "@to", (object?)to?.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        var result = new List<SecurityAuditRow>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new SecurityAuditRow
            {
                Id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                OccurredAt = ReadString(reader, 1) ?? string.Empty,
                Username = ReadString(reader, 2) ?? string.Empty,
                EventType = ReadString(reader, 3) ?? string.Empty,
                Details = ReadString(reader, 4)
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<JournalAuditRow>> GetJournalAuditAsync(string companyId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, $"""
            SELECT e.journal_audit_event_id, CAST(e.journal_entry_id AS TEXT), CAST(e.event_type AS TEXT), e.actor, CAST(e.event_at AS TEXT), e.details
            FROM journal_audit_events e
            INNER JOIN journal_entries j ON CAST(j.journal_entry_id AS TEXT) = CAST(e.journal_entry_id AS TEXT)
            WHERE (j.company_id = @company OR j.company_id = @resolved)
              AND (@from IS NULL OR CAST(e.event_at AS TEXT) >= @from)
              AND (@to IS NULL OR CAST(e.event_at AS TEXT) < @to)
            ORDER BY e.event_at DESC, e.journal_audit_event_id DESC LIMIT {ListLimit}
            """);
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@resolved", resolved);
        Add(cmd, "@from", (object?)from?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        Add(cmd, "@to", (object?)to?.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        var result = new List<JournalAuditRow>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new JournalAuditRow
            {
                Id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                EntryId = ReadString(reader, 1) ?? string.Empty,
                EventType = ReadString(reader, 2) ?? string.Empty,
                Actor = ReadString(reader, 3) ?? string.Empty,
                EventAt = ReadString(reader, 4) ?? string.Empty,
                Details = ReadString(reader, 5)
            });
        }
        return result;
    }

    // ------------------------------------------------------------ Maintenance

    public async Task VacuumAnalyzeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        // VACUUM must run outside an explicit transaction in both engines.
        // PostgreSQL performs VACUUM and ANALYZE together; SQLite uses its
        // native VACUUM followed by ANALYZE commands.
        var sql = IsPg ? "VACUUM (ANALYZE)" : "VACUUM";
        await using (var maintenance = CreateCommand(connection, null, sql))
            await maintenance.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (!IsPg)
        {
            await using var analyze = CreateCommand(connection, null, "ANALYZE");
            await analyze.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<string> GetIntegritySummaryAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        if (!IsPg)
        {
            var issues = new List<string>();
            await using (var cmd = CreateCommand(connection, null, "PRAGMA integrity_check"))
            await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var item = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
                    if (!string.Equals(item, "ok", StringComparison.OrdinalIgnoreCase))
                        issues.Add(item);
                }
            }

            var foreignKeyIssues = 0L;
            await using (var cmd = CreateCommand(connection, null, "PRAGMA foreign_key_check"))
            await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    foreignKeyIssues++;
            }

            var tables = await ScalarLongAsync(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'",
                cancellationToken).ConfigureAwait(false);
            var state = issues.Count == 0 ? "ok" : string.Join(" | ", issues);
            return $"SQLite integrity_check: {state}; foreign_key_violations: {foreignKeyIssues}; tables: {tables}";
        }

        // PostgreSQL does not expose a built-in equivalent of SQLite's
        // integrity_check for arbitrary table pages. Run read-only catalog
        // consistency checks instead; do not mislabel SELECT version() as
        // a database integrity test.
        var invalidIndexes = await ScalarLongAsync(connection, """
            SELECT COUNT(*)
            FROM pg_catalog.pg_index i
            JOIN pg_catalog.pg_class t ON t.oid = i.indrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND i.indisvalid = false
            """, cancellationToken).ConfigureAwait(false);
        var unvalidatedConstraints = await ScalarLongAsync(connection, """
            SELECT COUNT(*)
            FROM pg_catalog.pg_constraint c
            JOIN pg_catalog.pg_class t ON t.oid = c.conrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND c.convalidated = false
            """, cancellationToken).ConfigureAwait(false);
        var tablesPg = await ScalarLongAsync(connection, """
            SELECT COUNT(*)
            FROM pg_catalog.pg_class t
            JOIN pg_catalog.pg_namespace n ON n.oid = t.relnamespace
            WHERE t.relkind IN ('r', 'p')
              AND n.nspname NOT IN ('pg_catalog', 'information_schema')
            """, cancellationToken).ConfigureAwait(false);
        var statePg = invalidIndexes == 0 && unvalidatedConstraints == 0 ? "ok" : "failed";
        return $"PostgreSQL integrity_check: {statePg}; invalid_indexes: {invalidIndexes}; unvalidated_constraints: {unvalidatedConstraints}; tables: {tablesPg}";
    }

    /// <summary>
    /// Applied-migration facts from the schema_migrations bookkeeping
    /// table (maintained by both the app bootstrapper and SqlMigrator).
    /// Identical SQL in both dialects; a database whose migrations were
    /// never recorded reports zero rather than failing the health panel.
    /// </summary>
    public async Task<SchemaVersionInfo> GetSchemaVersionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var info = new SchemaVersionInfo();
        if (!await TableExistsAsync(connection, "schema_migrations").ConfigureAwait(false))
            return info;
        info.AppliedCount = (int)await ScalarLongAsync(connection,
            "SELECT COUNT(*) FROM schema_migrations", cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null,
            "SELECT COALESCE(MAX(migration_id), '') FROM schema_migrations");
        var highest = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        info.HighestMigrationId = Convert.ToString(highest, CultureInfo.InvariantCulture) ?? string.Empty;
        return info;
    }

    /// <summary>
    /// Trial-balance integrity audit (B5, read-only): posted entries
    /// (status 1 Posted + 2 Reversed original) must balance per fiscal period and individually;
    /// journal lines must never be orphaned; a posted entry must carry
    /// lines. journal_entries is Guid-keyed (059 unification) while
    /// callers pass the company code — the dual condition matches the
    /// fiscal-year queries above.
    /// </summary>
    public async Task<TrialBalanceIntegrityResult> GetTrialBalanceIntegrityAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var chart = await ResolveChartCompanyAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        const string companyCond = "(CAST(e.company_id AS TEXT) = CAST(@company AS TEXT) OR CAST(e.company_id AS TEXT) = @chart)";
        var hasPeriodCol = await ColumnExistsAsync(connection, "journal_entries", "fiscal_period_id").ConfigureAwait(false);
        var hasPeriods = await TableExistsAsync(connection, "fiscal_periods").ConfigureAwait(false);
        var periodExpr = hasPeriodCol && hasPeriods ? "COALESCE(fp.period_name, '')" : "''";
        var periodStatusExpr = hasPeriodCol && hasPeriods ? "COALESCE(fp.status, '')" : "''";
        var periodJoin = hasPeriodCol && hasPeriods
            ? "LEFT JOIN fiscal_periods fp ON CAST(fp.fiscal_period_id AS TEXT) = CAST(e.fiscal_period_id AS TEXT)"
            : string.Empty;

        var result = new TrialBalanceIntegrityResult();

        // Per-period posted totals (entries without lines contribute 0
        // through the LEFT JOIN and are counted separately below).
        var periods = new List<TrialBalancePeriodRow>();
        await using (var cmd = CreateCommand(connection, null, $"""
            SELECT {periodExpr} AS period, COUNT(DISTINCT e.journal_entry_id) AS entries,
                   COALESCE(SUM(l.debit), 0) AS dr, COALESCE(SUM(l.credit), 0) AS cr, {periodStatusExpr} AS pstatus
            FROM journal_entries e
            {periodJoin}
            LEFT JOIN journal_entry_lines l ON l.journal_entry_id = e.journal_entry_id
            WHERE {companyCond} AND e.status IN (1, 2)
            GROUP BY period, pstatus
            ORDER BY period
            """))
        {
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@chart", chart);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                periods.Add(new TrialBalancePeriodRow
                {
                    Period = ReadString(reader, 0) ?? string.Empty,
                    Entries = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Debit = Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Credit = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Status = ReadString(reader, 4) ?? string.Empty
                });
            }
        }
        result.Periods = periods;

        // Individually unbalanced posted entries (no cap: an integrity
        // failure list must be complete, however long).
        var unbalanced = new List<UnbalancedEntryRow>();
        await using (var cmd = CreateCommand(connection, null, $"""
            SELECT e.journal_entry_id, CAST(e.entry_date AS TEXT),
                   COALESCE(SUM(l.debit), 0) AS dr, COALESCE(SUM(l.credit), 0) AS cr
            FROM journal_entries e
            JOIN journal_entry_lines l ON l.journal_entry_id = e.journal_entry_id
            WHERE {companyCond} AND e.status IN (1, 2)
            GROUP BY e.journal_entry_id, e.entry_date
            HAVING ABS(COALESCE(SUM(l.debit), 0) - COALESCE(SUM(l.credit), 0)) > 0.004
            ORDER BY e.entry_date, e.journal_entry_id
            """))
        {
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@chart", chart);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                unbalanced.Add(new UnbalancedEntryRow
                {
                    EntryId = ReadString(reader, 0) ?? string.Empty,
                    EntryDate = ReadString(reader, 1) ?? string.Empty,
                    Debit = Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Credit = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture)
                });
            }
        }
        result.UnbalancedEntries = unbalanced;

        // Orphan lines: a line whose entry no longer exists (the FK
        // should make this impossible — that is the point of the check).
        await using (var cmd = CreateCommand(connection, null, """
            SELECT COUNT(*) FROM journal_entry_lines l
            LEFT JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            WHERE e.journal_entry_id IS NULL
            """))
        {
            var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            result.OrphanLineCount = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        // Posted entries carrying no lines at all.
        await using (var cmd = CreateCommand(connection, null, $"""
            SELECT COUNT(*) FROM journal_entries e
            WHERE {companyCond} AND e.status IN (1, 2)
              AND NOT EXISTS (SELECT 1 FROM journal_entry_lines l WHERE l.journal_entry_id = e.journal_entry_id)
            """))
        {
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@chart", chart);
            var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            result.PostedEntriesWithoutLines = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        return result;
    }

    // ------------------------------------------------------------ Maintenance reports

    public async Task<long> SaveMaintenanceReportAsync(
        string companyId, string userId, string provider, string status,
        int checkCount, int passedCount, int warningCount, int failedCount,
        string reportJson, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("A user is required.", nameof(userId));
        if (string.IsNullOrWhiteSpace(reportJson)) throw new ArgumentException("A report snapshot is required.", nameof(reportJson));
        if (checkCount < 0 || passedCount < 0 || warningCount < 0 || failedCount < 0 ||
            passedCount + warningCount + failedCount > checkCount)
            throw new ArgumentOutOfRangeException(nameof(checkCount), "Maintenance report counts are invalid.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, IsPg
            ? """
              INSERT INTO maintenance_reports
                (company_code, created_by, provider, status, check_count, passed_count, warning_count, failed_count, report_json)
              VALUES (@company, @user, @provider, @status, @checks, @passed, @warnings, @failed, @json)
              RETURNING report_no
              """
            : """
              INSERT INTO maintenance_reports
                (company_code, created_by, provider, status, check_count, passed_count, warning_count, failed_count, report_json)
              VALUES (@company, @user, @provider, @status, @checks, @passed, @warnings, @failed, @json)
              """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@user", userId.Trim());
        Add(command, "@provider", provider.Trim());
        Add(command, "@status", status.Trim());
        Add(command, "@checks", checkCount);
        Add(command, "@passed", passedCount);
        Add(command, "@warnings", warningCount);
        Add(command, "@failed", failedCount);
        Add(command, "@json", reportJson);
        if (IsPg)
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await using var idCommand = CreateCommand(connection, null, "SELECT last_insert_rowid()");
        return Convert.ToInt64(await idCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public async Task<IReadOnlyList<MaintenanceReportRecord>> GetMaintenanceReportsAsync(
        string companyId, int limit = 100, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var take = Math.Clamp(limit, 1, 500);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, """
            SELECT report_no, CAST(run_at AS TEXT), created_by, provider, status,
                   check_count, passed_count, warning_count, failed_count
            FROM maintenance_reports
            WHERE company_code = @company
            ORDER BY report_no DESC
            LIMIT @limit
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@limit", take);
        var rows = new List<MaintenanceReportRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(new MaintenanceReportRecord
            {
                ReportNo = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                RunAt = ReadString(reader, 1) ?? string.Empty,
                CreatedBy = ReadString(reader, 2) ?? string.Empty,
                Provider = ReadString(reader, 3) ?? string.Empty,
                Status = ReadString(reader, 4) ?? string.Empty,
                CheckCount = Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
                PassedCount = Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture),
                WarningCount = Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
                FailedCount = Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture)
            });
        return rows;
    }

    public async Task<MaintenanceReportRecord?> GetMaintenanceReportAsync(
        string companyId, long reportNo, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (reportNo <= 0) throw new ArgumentOutOfRangeException(nameof(reportNo));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, """
            SELECT report_no, CAST(run_at AS TEXT), created_by, provider, status,
                   check_count, passed_count, warning_count, failed_count, report_json
            FROM maintenance_reports
            WHERE company_code = @company AND report_no = @report
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@report", reportNo);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new MaintenanceReportRecord
        {
            ReportNo = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
            RunAt = ReadString(reader, 1) ?? string.Empty,
            CreatedBy = ReadString(reader, 2) ?? string.Empty,
            Provider = ReadString(reader, 3) ?? string.Empty,
            Status = ReadString(reader, 4) ?? string.Empty,
            CheckCount = Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
            PassedCount = Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture),
            WarningCount = Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
            FailedCount = Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
            ReportJson = ReadString(reader, 9) ?? "{}"
        };
    }

    // ------------------------------------------------------------ Fiscal roll-over

    public async Task<IReadOnlyList<FiscalYearRow>> GetFiscalYearsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        var hasClosedCols = await ColumnExistsAsync(connection, "fiscal_years", "closed_by").ConfigureAwait(false);
        var closedCols = hasClosedCols ? ", closed_by, CAST(closed_at AS TEXT)" : ", NULL, NULL";
        var hasActivation = await ColumnExistsAsync(connection, "fiscal_years", "period_end_activation").ConfigureAwait(false);
        var activationCol = hasActivation ? ", period_end_activation" : (IsPg ? ", true" : ", 1");
        await using var cmd = CreateCommand(connection, null, $"""
            SELECT fiscal_year_id, fiscal_year, CAST(start_date AS TEXT), CAST(end_date AS TEXT), is_current, is_closed {closedCols} {activationCol}
            FROM fiscal_years
            WHERE company_id = @company OR CAST(company_id AS TEXT) = @resolved
            ORDER BY fiscal_year
            """);
        Add(cmd, "@company", companyId.Trim());
        Add(cmd, "@resolved", resolved);
        var result = new List<FiscalYearRow>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new FiscalYearRow
            {
                Id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                FiscalYear = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                StartDate = (ReadString(reader, 2) ?? string.Empty),
                EndDate = (ReadString(reader, 3) ?? string.Empty),
                IsCurrent = ReadBool(reader, 4),
                IsClosed = ReadBool(reader, 5),
                ClosedBy = ReadString(reader, 6),
                ClosedAt = ReadString(reader, 7),
                PeriodEndActivation = ReadBool(reader, 8)
            });
        }
        return result;
    }

    public async Task CreateNextFiscalYearAsync(string companyId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var years = await GetFiscalYearsAsync(companyId, cancellationToken).ConfigureAwait(false);
        if (years.Count == 0)
            throw new InvalidOperationException("No fiscal year exists yet for this company; create the first year from company setup.");
        var last = years[^1];
        if (!DateOnly.TryParse(last.EndDate.Length >= 10 ? last.EndDate[..10] : last.EndDate, CultureInfo.InvariantCulture, out var lastEnd) ||
            !DateOnly.TryParse(last.StartDate.Length >= 10 ? last.StartDate[..10] : last.StartDate, CultureInfo.InvariantCulture, out var lastStart))
            throw new InvalidOperationException("The latest fiscal year has invalid dates and cannot be rolled forward.");
        var newStart = lastEnd.AddDays(1);
        var length = lastEnd.DayNumber - lastStart.DayNumber;
        var newEnd = newStart.AddDays(length);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        string dbName;
        await using (var cmd = CreateCommand(connection, null,
            "SELECT database_name FROM fiscal_years WHERE fiscal_year_id = @id"))
        {
            Add(cmd, "@id", last.Id);
            dbName = Convert.ToString(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var newYearId = await InsertFiscalYearAsync(connection, transaction, resolved, newStart, newEnd, dbName, cancellationToken).ConfigureAwait(false);
            // The rolled year must be postable: create its 12 OPEN periods
            // (previously the year was created bare and the GL period
            // resolver could never match a date inside it).
            await InsertYearPeriodsAsync(connection, transaction, resolved, newYearId, newStart, newEnd, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------------------ Rollover to a new database
    // Man 2026-12-26: opening goods at cost (card prices untouched),
    // every card rolls with its full data, account cards roll
    // WITHOUT balances, and one opening journal voucher carries
    // every account that has a debit or credit amount, saved with
    // the opening goods in the NEW database. Research/decision:
    // docs/OPENING_ROLLOVER_RESEARCH_2026-12-26.md (Al-Ameen new
    // file + opening entry + opening-goods invoices; ERPNext/Odoo
    // opening stock at valuation cost entered once; Dynamics
    // balance-sheet carry with P&L closed to retained earnings).

    /// <summary>Tables that travel to the new database: cards,
    /// settings, templates and definitions. Everything else is
    /// transactional history and stays in the source database;
    /// an unknown future table is purged rather than silently
    /// carrying balances into the new year.</summary>
    private static readonly HashSet<string> RolloverKeepTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "companies", "schema_migrations", "clock_guard", "trial_state",
        "chart_of_accounts", "cost_centers", "cost_center_allocations",
        "cost_center_allocation_lines", "currencies", "currency_rates",
        "banks", "bank_accounts", "branches", "areas",
        "items", "products", "item_classes", "item_groups",
        "item_group_items", "item_attributes", "item_extra_barcodes",
        "item_price_list", "item_suppliers", "brands",
        "units_of_measure", "customer_prices", "discount_rules",
        "group_promotion_rules", "delivery_prices",
        "parties", "party_groups", "party_addresses", "party_branches",
        "party_contacts", "customers", "suppliers", "sales_reps",
        "sales_rep_groups", "sales_rep_targets", "targets",
        "warehouses", "warehouse_bins", "bin_stock_balances",
        "bin_stock_lots", "stock_batches", "stock_batch_balances",
        "stock_serials",
        "fixed_assets", "fixed_asset_depreciation_schedule",
        "hr_departments", "hr_designations", "hr_employees",
        "hr_leave_types", "hr_salary_components", "hr_salary_structures",
        "hr_salary_structure_lines", "hr_employee_salary",
        "hr_payroll_settings", "hr_eos_tiers", "hr_tax_slab_tables",
        "hr_tax_slab_bands",
        "users", "roles", "permissions", "role_permissions",
        "user_roles", "user_permissions", "permission_groups",
        "permission_templates", "permission_template_grants",
        "user_permission_templates", "role_center_profiles",
        "user_role_center",
        "company_options", "company_tax_settings", "company_tax_rules",
        "tax_programs", "einvoice_config", "payment_methods",
        "doc_type_definitions", "number_series_config",
        "print_settings", "doc_designs", "label_designs",
        "barcode_templates", "CustomReportDefinitions",
        "CustomReportColumns", "CustomReportFilters",
        "CustomReportGroupings", "report_analysis_views",
        "report_schedules", "report_schedule_recipients",
        "pos_settings", "pos_terminals", "pos_terminal_items",
        "pos_terminal_touch", "pos_terminal_tasks", "handheld_devices",
        "mfg_work_centers", "mfg_boms", "mfg_bom_lines",
        "mfg_bom_operations", "quality_templates",
        "quality_template_lines", "quality_parameters",
        "crm_stages", "sau_sales_settings", "srt_return_reasons",
        "srt_return_settings", "sct_contracts", "sct_contract_lines",
        "sco_commission_policies", "sco_commission_policy_tiers",
        "custom_field_definitions", "custom_field_values",
        "msg_settings", "budgets", "budget_lines",
        "budget_period_amounts", "projects", "loyalty_accounts",
        "legacy_price_archive"
    };

    private sealed record RolloverAccount(
        string Id, string Code, string Type, decimal Balance, string? Role);
    private sealed record RolloverStock(
        long WarehouseId, long ItemId, string ItemCode, string ItemName,
        string Unit, decimal Qty, decimal Cost);

    public async Task<RolloverNewDbResult> RolloverToNewDatabaseAsync(
        string companyId, string userId, string targetConnectionString,
        DateOnly openingDate, string newCompanyCode, string newCompanyName,
        CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("A user is required.", nameof(userId));
        if (string.IsNullOrWhiteSpace(targetConnectionString))
            throw new ArgumentException("A target database is required.", nameof(targetConnectionString));
        if (string.IsNullOrWhiteSpace(newCompanyCode))
            throw new ArgumentException("A new company code is required.", nameof(newCompanyCode));
        if (string.IsNullOrWhiteSpace(newCompanyName))
            throw new ArgumentException("A new company name is required.", nameof(newCompanyName));

        var created = false;
        try
        {
            await CopyDatabaseAsync(targetConnectionString.Trim(), cancellationToken).ConfigureAwait(false);
            created = true;
            return await TransformRolloverCopyAsync(
                companyId.Trim(), userId.Trim(), targetConnectionString.Trim(),
                openingDate, newCompanyCode.Trim(), newCompanyName.Trim(),
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // A half-rolled database must never be mistaken for the
            // new year: remove only the target this call created.
            if (created)
                await TryRemoveRolloverTargetAsync(targetConnectionString.Trim()).ConfigureAwait(false);
            throw;
        }
    }

    private async Task CopyDatabaseAsync(string targetConnectionString, CancellationToken ct)
    {
        if (!IsPg)
        {
            var targetPath = new SqliteConnectionStringBuilder(targetConnectionString).DataSource;
            if (string.IsNullOrWhiteSpace(targetPath) || targetPath == ":memory:")
                throw new InvalidOperationException("Rollover needs a new SQLite database file path.");
            if (File.Exists(targetPath))
                throw new InvalidOperationException($"The target database '{targetPath}' already exists; rollover never overwrites a database.");
            var dir = Path.GetDirectoryName(Path.GetFullPath(targetPath));
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            await using var source = CreateConnection();
            await source.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = CreateCommand(source, null, "VACUUM INTO @target");
            Add(cmd, "@target", targetPath);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return;
        }

        var sourceDb = new NpgsqlConnectionStringBuilder(_connectionString).Database ?? string.Empty;
        var targetBuilder = new NpgsqlConnectionStringBuilder(targetConnectionString);
        var targetDb = targetBuilder.Database ?? string.Empty;
        foreach (var name in new[] { sourceDb, targetDb })
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]{0,62}$"))
                throw new InvalidOperationException($"Database name '{name}' is not a safe PostgreSQL identifier.");
        if (string.Equals(sourceDb, targetDb, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The new database must differ from the source database.");
        var maintenance = new NpgsqlConnectionStringBuilder(_connectionString) { Database = "postgres" };
        await using var connection = new GuardedPgConnection(maintenance.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using (var exists = CreateCommand(connection, null,
            "SELECT COUNT(*) FROM pg_database WHERE datname = @name"))
        {
            Add(exists, "@name", targetDb);
            if (Convert.ToInt64(await exists.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                throw new InvalidOperationException($"The target database '{targetDb}' already exists; rollover never overwrites a database.");
        }
        await using (var busy = CreateCommand(connection, null,
            "SELECT COUNT(*) FROM pg_stat_activity WHERE datname = @name AND pid <> pg_backend_pid()"))
        {
            Add(busy, "@name", sourceDb);
            if (Convert.ToInt64(await busy.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                throw new InvalidOperationException(
                    "Other connections are open on the source database. Close the other users/windows, then roll over.");
        }
        await using var create = CreateCommand(connection, null,
            $"CREATE DATABASE \"{targetDb}\" TEMPLATE \"{sourceDb}\"");
        await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task TryRemoveRolloverTargetAsync(string targetConnectionString)
    {
        try
        {
            if (!IsPg)
            {
                var path = new SqliteConnectionStringBuilder(targetConnectionString).DataSource;
                SqliteConnection.ClearAllPools();
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    File.Delete(path);
                return;
            }
            var targetDb = new NpgsqlConnectionStringBuilder(targetConnectionString).Database ?? string.Empty;
            if (!System.Text.RegularExpressions.Regex.IsMatch(targetDb, "^[A-Za-z_][A-Za-z0-9_]{0,62}$"))
                return;
            NpgsqlConnection.ClearAllPools();
            var maintenance = new NpgsqlConnectionStringBuilder(_connectionString) { Database = "postgres" };
            await using var connection = new GuardedPgConnection(maintenance.ConnectionString);
            await connection.OpenAsync().ConfigureAwait(false);
            await using var drop = CreateCommand(connection, null,
                $"DROP DATABASE IF EXISTS \"{targetDb}\" WITH (FORCE)");
            await drop.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        catch
        {
            // Best effort only; the original failure is the one reported.
        }
    }

    private DbConnection CreateTargetConnection(string connectionString) => IsPg
        ? new GuardedPgConnection(connectionString)
        : new SqliteConnection(connectionString);

    private async Task<RolloverNewDbResult> TransformRolloverCopyAsync(
        string companyCode, string userId, string targetConnectionString,
        DateOnly openingDate, string newCompanyCode, string newCompanyName,
        CancellationToken ct)
    {
        var opening = openingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await using var connection = CreateTargetConnection(targetConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        if (!IsPg)
        {
            await using var pragma = CreateCommand(connection, null, "PRAGMA foreign_keys = OFF");
            await pragma.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsPg)
            {
                await using var replica = CreateCommand(connection, tx,
                    "SET LOCAL session_replication_role = replica");
                await replica.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var companyGuidText = await ResolveCompanyIdAsync(connection, companyCode, ct, tx).ConfigureAwait(false);
            if (!Guid.TryParse(companyGuidText, out var companyGuid))
                throw new InvalidOperationException($"Company '{companyCode}' was not found in the source database.");

            await EnsureRolloverReadyAsync(connection, tx, companyCode, companyGuid, opening, ct).ConfigureAwait(false);
            var accounts = await ReadRolloverBalancesAsync(connection, tx, companyGuid, opening, ct).ConfigureAwait(false);
            var stock = await ReadRolloverStockAsync(connection, tx, companyCode, ct).ConfigureAwait(false);

            // Revenue/expense close into retained earnings; every
            // other nonzero balance travels as itself.
            var pnl = accounts.Where(a => a.Type is "REVENUE" or "EXPENSE").Sum(a => a.Balance);
            var lines = accounts
                .Where(a => a.Type is not ("REVENUE" or "EXPENSE") && a.Balance != 0m)
                .ToDictionary(a => a.Id, a => a);
            if (pnl != 0m)
            {
                var retained = accounts.FirstOrDefault(a => a.Role == "RETAINED_EARNINGS")
                    ?? accounts.FirstOrDefault(a => a.Code == GlAccounts.RetainedEarnings)
                    ?? accounts.FirstOrDefault(a => a.Code == GlAccounts.LegacyOpeningBalanceEquity)
                    ?? await FindAccountAsync(connection, tx, companyGuid,
                        GlAccounts.RetainedEarnings, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException(
                        $"Retained earnings account '{GlAccounts.RetainedEarnings}' is missing; profit/loss cannot close into the opening journal.");
                var existing = lines.TryGetValue(retained.Id, out var kept) ? kept.Balance : 0m;
                lines[retained.Id] = retained with { Balance = existing + pnl };
            }
            var openingLines = lines.Values.Where(a => a.Balance != 0m)
                .OrderBy(a => a.Code, StringComparer.Ordinal).ToList();
            var debit = openingLines.Where(a => a.Balance > 0m).Sum(a => a.Balance);
            var credit = -openingLines.Where(a => a.Balance < 0m).Sum(a => a.Balance);
            if (Math.Abs(debit - credit) > 0.0001m)
                throw new InvalidOperationException(
                    $"The source ledger does not balance before {opening}: debit {debit} against credit {credit}. Correct it before rollover.");

            var inventoryBalance = accounts
                .Where(a => a.Role == "INVENTORY" || a.Code == GlAccounts.Inventory)
                .Sum(a => a.Balance);
            var stockValue = stock.Sum(s => s.Qty * s.Cost);

            await PurgeRolloverHistoryAsync(connection, tx, ct).ConfigureAwait(false);
            await RenameRolloverCompanyAsync(connection, tx, companyCode,
                newCompanyCode, newCompanyName, openingDate, ct).ConfigureAwait(false);
            await ClearCardBalancesAsync(connection, tx, ct).ConfigureAwait(false);

            var yearEnd = openingDate.AddYears(1).AddDays(-1);
            var yearId = await InsertFiscalYearAsync(connection, tx,
                companyGuidText, openingDate, yearEnd, newCompanyCode, ct).ConfigureAwait(false);
            await InsertYearPeriodsAsync(connection, tx, companyGuidText,
                yearId, openingDate, yearEnd, ct).ConfigureAwait(false);
            await using (var current = CreateCommand(connection, tx,
                $"UPDATE fiscal_years SET is_current = {(IsPg ? "true" : "1")} WHERE fiscal_year_id = @id"))
            {
                Add(current, "@id", yearId);
                await current.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var currency = await ReadCompanyCurrencyAsync(connection, tx, companyGuid, ct).ConfigureAwait(false);
            await InsertOpeningJournalAsync(connection, tx, companyGuid, userId,
                openingDate, currency, openingLines, ct).ConfigureAwait(false);
            var (docCount, lineCount) = await InsertOpeningStockAsync(
                connection, tx, newCompanyCode, userId, openingDate, currency, stock, ct).ConfigureAwait(false);

            if (await ColumnExistsAsync(connection, "items", "qty_on_hand", tx).ConfigureAwait(false))
            {
                await using var qty = CreateCommand(connection, tx, """
                    UPDATE items SET qty_on_hand = COALESCE((
                        SELECT SUM(b.available_qty) FROM item_stock_balances b
                        WHERE b.company_id = items.company_id AND b.item_id = items.item_id), 0)
                    """);
                await qty.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await AuditTx.WriteAsync(connection, tx, _provider, companyGuidText,
                userId, "FISCAL_ROLLOVER_NEW_DB",
                $"Rolled {companyCode} into new database {newCompanyCode} at {opening}: " +
                $"{openingLines.Count} opening journal lines, {docCount} opening-goods invoices, " +
                $"stock value {stockValue}, inventory account {inventoryBalance}.",
                ct).ConfigureAwait(false);

            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new RolloverNewDbResult
            {
                NewCompanyCode = newCompanyCode,
                OpeningDate = opening,
                OpeningJournalLines = openingLines.Count,
                OpeningDebit = debit,
                OpeningCredit = credit,
                OpeningStockDocuments = docCount,
                OpeningStockLines = lineCount,
                StockValue = stockValue,
                InventoryAccountBalance = inventoryBalance,
                ClosedProfitLoss = -pnl
            };
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task EnsureRolloverReadyAsync(DbConnection connection, DbTransaction tx,
        string companyCode, Guid companyGuid, string opening, CancellationToken ct)
    {
        async Task<long> Count(string sql, params (string, object)[] ps)
        {
            await using var cmd = CreateCommand(connection, tx, sql);
            foreach (var (name, value) in ps) Add(cmd, name, value);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
        }
        object guid = IsPg ? companyGuid : companyGuid.ToString("D");

        if (await Count("SELECT COUNT(*) FROM journal_entries WHERE company_id = @g AND status = 0 AND CAST(entry_date AS TEXT) < @d",
                ("@g", guid), ("@d", opening)).ConfigureAwait(false) > 0)
            throw new InvalidOperationException("Draft journal vouchers exist before the opening date. Post or delete them before rollover.");
        if (await Count("SELECT COUNT(*) FROM journal_entries WHERE company_id = @g AND CAST(entry_date AS TEXT) >= @d",
                ("@g", guid), ("@d", opening)).ConfigureAwait(false) > 0)
            throw new InvalidOperationException("Journal vouchers exist on or after the opening date. Choose a later opening date.");
        foreach (var table in new[] { "sales_documents", "purchase_documents" })
        {
            if (!await TableExistsAsync(connection, table, tx).ConfigureAwait(false)) continue;
            if (await Count($"SELECT COUNT(*) FROM {table} WHERE company_id = @c AND status = 'Draft' AND CAST(doc_date AS TEXT) < @d",
                    ("@c", companyCode), ("@d", opening)).ConfigureAwait(false) > 0)
                throw new InvalidOperationException($"Draft documents exist in {table} before the opening date. Post or delete them before rollover.");
            if (await Count($"SELECT COUNT(*) FROM {table} WHERE company_id = @c AND CAST(doc_date AS TEXT) >= @d",
                    ("@c", companyCode), ("@d", opening)).ConfigureAwait(false) > 0)
                throw new InvalidOperationException($"Documents exist in {table} on or after the opening date. Choose a later opening date.");
        }
        if (await TableExistsAsync(connection, "item_stock_balances", tx).ConfigureAwait(false)
            && await Count("SELECT COUNT(*) FROM item_stock_balances WHERE company_id = @c AND available_qty < 0",
                ("@c", companyCode)).ConfigureAwait(false) > 0)
            throw new InvalidOperationException("Negative stock exists. Correct the stock before rollover.");
    }

    private async Task<List<RolloverAccount>> ReadRolloverBalancesAsync(
        DbConnection connection, DbTransaction tx, Guid companyGuid, string opening, CancellationToken ct)
    {
        var hasRole = await ColumnExistsAsync(connection, "chart_of_accounts", "account_role", tx).ConfigureAwait(false);
        var roleCol = hasRole ? "a.account_role" : "NULL";
        var hasBase = await ColumnExistsAsync(connection, "journal_entry_lines", "base_debit", tx).ConfigureAwait(false);
        var debitExpr = hasBase ? "COALESCE(l.base_debit, l.debit)" : "l.debit";
        var creditExpr = hasBase ? "COALESCE(l.base_credit, l.credit)" : "l.credit";
        await using var cmd = CreateCommand(connection, tx, $"""
            SELECT CAST(a.account_id AS TEXT), a.account_code, a.account_type, {roleCol},
                   COALESCE(SUM({debitExpr} - {creditExpr}), 0)
            FROM chart_of_accounts a
            LEFT JOIN journal_entry_lines l
              ON CAST(l.account_id AS TEXT) = CAST(a.account_id AS TEXT)
            LEFT JOIN journal_entries e
              ON CAST(e.journal_entry_id AS TEXT) = CAST(l.journal_entry_id AS TEXT)
             AND e.company_id = a.company_id AND e.status IN (1, 2)
             AND CAST(e.entry_date AS TEXT) < @opening
            WHERE a.company_id = @company
            GROUP BY a.account_id, a.account_code, a.account_type, {roleCol}
            """);
        Add(cmd, "@company", IsPg ? (object)companyGuid : companyGuid.ToString("D"));
        Add(cmd, "@opening", opening);
        var result = new List<RolloverAccount>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            result.Add(new RolloverAccount(
                ReadString(reader, 0) ?? string.Empty,
                ReadString(reader, 1) ?? string.Empty,
                (ReadString(reader, 2) ?? string.Empty).Trim().ToUpperInvariant(),
                ReadDecimal(reader, 4),
                ReadString(reader, 3)));
        return result;
    }

    private async Task<RolloverAccount?> FindAccountAsync(DbConnection connection,
        DbTransaction tx, Guid companyGuid, string code, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, tx,
            "SELECT CAST(account_id AS TEXT), account_type FROM chart_of_accounts WHERE company_id = @g AND account_code = @code LIMIT 1");
        Add(cmd, "@g", IsPg ? (object)companyGuid : companyGuid.ToString("D"));
        Add(cmd, "@code", code);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new RolloverAccount(ReadString(reader, 0) ?? string.Empty, code,
                (ReadString(reader, 1) ?? "EQUITY").Trim().ToUpperInvariant(), 0m, null)
            : null;
    }

    private async Task<List<RolloverStock>> ReadRolloverStockAsync(
        DbConnection connection, DbTransaction tx, string companyCode, CancellationToken ct)
    {
        var result = new List<RolloverStock>();
        if (!await TableExistsAsync(connection, "item_stock_balances", tx).ConfigureAwait(false))
            return result;
        var hasValue = await ColumnExistsAsync(connection, "item_stock_balances", "stock_value", tx).ConfigureAwait(false);
        var valueCol = hasValue ? "b.stock_value" : "NULL";
        await using var cmd = CreateCommand(connection, tx, $"""
            SELECT b.warehouse_id, b.item_id, i.code,
                   COALESCE(NULLIF(i.name_ar, ''), i.name_en, i.code),
                   COALESCE(NULLIF(i.default_unit, ''), i.unit1, ''),
                   b.available_qty, b.average_cost, {valueCol},
                   i.is_service, i.is_stocked
            FROM item_stock_balances b
            JOIN items i ON i.item_id = b.item_id AND i.company_id = b.company_id
            WHERE b.company_id = @company AND b.available_qty <> 0
            ORDER BY b.warehouse_id, i.code
            """);
        Add(cmd, "@company", companyCode);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var qty = ReadDecimal(reader, 5);
            var value = reader.IsDBNull(7) ? (decimal?)null : ReadDecimal(reader, 7);
            var cost = value is not null && qty != 0m ? value.Value / qty : ReadDecimal(reader, 6);
            var service = ReadBool(reader, 8) || !ReadBool(reader, 9);
            if (service)
                throw new InvalidOperationException(
                    $"Service/non-stock item '{ReadString(reader, 2)}' holds stock quantity {qty}; correct it before rollover.");
            if (qty > 0m && cost < 0m)
                throw new InvalidOperationException(
                    $"Item '{ReadString(reader, 2)}' has a negative stock cost; correct it before rollover.");
            result.Add(new RolloverStock(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                ReadString(reader, 2) ?? string.Empty,
                ReadString(reader, 3) ?? string.Empty,
                ReadString(reader, 4) ?? string.Empty,
                qty, cost));
        }
        return result;
    }

    private async Task<List<string>> ListTablesAsync(DbConnection connection, DbTransaction tx, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, tx, IsPg
            ? "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'"
            : "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'");
        var tables = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var name = ReadString(reader, 0);
            if (!string.IsNullOrWhiteSpace(name)
                && System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$"))
                tables.Add(name);
        }
        return tables;
    }

    private async Task<List<string>> ListColumnsAsync(DbConnection connection, DbTransaction tx,
        string table, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, tx, IsPg
            ? "SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = @t"
            : "SELECT name FROM pragma_table_info(@t)");
        Add(cmd, "@t", table);
        var columns = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var name = ReadString(reader, 0);
            if (!string.IsNullOrWhiteSpace(name)) columns.Add(name);
        }
        return columns;
    }

    private async Task PurgeRolloverHistoryAsync(DbConnection connection, DbTransaction tx, CancellationToken ct)
    {
        // No-delete guard triggers (tax register, purchase matching)
        // protect the SOURCE books; in the copy they would block the
        // purge, so they are dropped and recreated verbatim.
        var triggerSql = new List<string>();
        if (!IsPg)
        {
            await using var read = CreateCommand(connection, tx,
                "SELECT name, sql FROM sqlite_master WHERE type = 'trigger' AND sql IS NOT NULL");
            var names = new List<string>();
            await using (var reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false))
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    names.Add(ReadString(reader, 0) ?? string.Empty);
                    triggerSql.Add(ReadString(reader, 1) ?? string.Empty);
                }
            foreach (var name in names.Where(n => n.Length > 0))
            {
                await using var drop = CreateCommand(connection, tx, $"DROP TRIGGER IF EXISTS \"{name}\"");
                await drop.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        foreach (var table in await ListTablesAsync(connection, tx, ct).ConfigureAwait(false))
        {
            if (RolloverKeepTables.Contains(table)) continue;
            await using var delete = CreateCommand(connection, tx, $"DELETE FROM \"{table}\"");
            await delete.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var sql in triggerSql.Where(s => s.Length > 0))
        {
            await using var recreate = CreateCommand(connection, tx, sql);
            await recreate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task RenameRolloverCompanyAsync(DbConnection connection, DbTransaction tx,
        string oldCode, string newCode, string newName, DateOnly openingDate, CancellationToken ct)
    {
        if (!string.Equals(oldCode, newCode, StringComparison.Ordinal))
        {
            foreach (var table in await ListTablesAsync(connection, tx, ct).ConfigureAwait(false))
            {
                foreach (var column in await ListColumnsAsync(connection, tx, table, ct).ConfigureAwait(false))
                {
                    if (column is not ("company_id" or "company_code")) continue;
                    await using var update = CreateCommand(connection, tx,
                        $"UPDATE \"{table}\" SET \"{column}\" = @new WHERE CAST(\"{column}\" AS TEXT) = @old");
                    Add(update, "@new", newCode);
                    Add(update, "@old", oldCode);
                    await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }
        }
        var companyColumns = await ListColumnsAsync(connection, tx, "companies", ct).ConfigureAwait(false);
        var sets = new List<string>();
        if (companyColumns.Contains("company_name_ar")) sets.Add("company_name_ar = @name");
        if (companyColumns.Contains("fiscal_year_start")) sets.Add("fiscal_year_start = @start");
        if (companyColumns.Contains("fiscal_year_end")) sets.Add("fiscal_year_end = @end");
        if (sets.Count == 0) return;
        await using var cmd = CreateCommand(connection, tx,
            $"UPDATE companies SET {string.Join(", ", sets)} WHERE company_code = @code");
        if (companyColumns.Contains("company_name_ar")) Add(cmd, "@name", newName);
        if (companyColumns.Contains("fiscal_year_start"))
            Add(cmd, "@start", DateValue(openingDate));
        if (companyColumns.Contains("fiscal_year_end"))
            Add(cmd, "@end", DateValue(openingDate.AddYears(1).AddDays(-1)));
        Add(cmd, "@code", newCode);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task ClearCardBalancesAsync(DbConnection connection, DbTransaction tx, CancellationToken ct)
    {
        // Account/party cards roll WITHOUT amounts: the opening
        // journal is the one place balances live in the new year.
        var resets = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["parties"] = ["opening_balance_amount", "opening_balance_date", "opening_journal_id"],
            ["customers"] = ["opening_balance", "opening_balance_amount", "opening_balance_date"],
            ["suppliers"] = ["opening_balance", "opening_balance_amount", "opening_balance_date"],
            ["bank_accounts"] = ["current_balance", "balance", "opening_balance"],
            ["hr_employees"] = ["opening_balance", "advance_balance"],
            ["items"] = ["qty_on_hand"]
        };
        foreach (var (table, columns) in resets)
        {
            if (!await TableExistsAsync(connection, table, tx).ConfigureAwait(false)) continue;
            var existing = await ListColumnsAsync(connection, tx, table, ct).ConfigureAwait(false);
            foreach (var column in columns.Where(existing.Contains))
            {
                var value = column.EndsWith("_date", StringComparison.Ordinal)
                    || column.EndsWith("_id", StringComparison.Ordinal) ? "NULL" : "0";
                await using var cmd = CreateCommand(connection, tx,
                    $"UPDATE \"{table}\" SET \"{column}\" = {value}");
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private object DateValue(DateOnly date) => IsPg
        ? date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
        : date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task<string> ReadCompanyCurrencyAsync(DbConnection connection,
        DbTransaction tx, Guid companyGuid, CancellationToken ct)
    {
        if (!await ColumnExistsAsync(connection, "companies", "currency_code", tx).ConfigureAwait(false))
            return string.Empty;
        await using var cmd = CreateCommand(connection, tx,
            "SELECT currency_code FROM companies WHERE company_id = @g LIMIT 1");
        Add(cmd, "@g", IsPg ? (object)companyGuid : companyGuid.ToString("D"));
        var value = Convert.ToString(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }

    private async Task InsertOpeningJournalAsync(DbConnection connection, DbTransaction tx,
        Guid companyGuid, string userId, DateOnly openingDate, string currency,
        IReadOnlyList<RolloverAccount> lines, CancellationToken ct)
    {
        if (lines.Count == 0) return;
        var entryId = Guid.NewGuid();
        var headerColumns = await ListColumnsAsync(connection, tx, "journal_entries", ct).ConfigureAwait(false);
        var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["journal_entry_id"] = IsPg ? entryId : entryId.ToString("D"),
            ["company_id"] = IsPg ? companyGuid : companyGuid.ToString("D"),
            ["entry_date"] = DateValue(openingDate),
            ["description"] = "Opening journal voucher",
            ["status"] = 0,
            ["created_by"] = userId,
            ["document_number"] = "JV-1",
            ["source_doc_type"] = "OPN",
            ["currency_code"] = currency,
            ["exchange_rate"] = 1m
        };
        await InsertDynamicAsync(connection, tx, "journal_entries", headerColumns, values, ct).ConfigureAwait(false);

        var lineColumns = await ListColumnsAsync(connection, tx, "journal_entry_lines", ct).ConfigureAwait(false);
        var number = 0;
        foreach (var line in lines)
        {
            number++;
            var debit = line.Balance > 0m ? line.Balance : 0m;
            var credit = line.Balance < 0m ? -line.Balance : 0m;
            await InsertDynamicAsync(connection, tx, "journal_entry_lines", lineColumns,
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    ["journal_entry_id"] = IsPg ? entryId : entryId.ToString("D"),
                    ["line_number"] = number,
                    ["account_id"] = IsPg && Guid.TryParse(line.Id, out var accountGuid)
                        ? accountGuid : line.Id,
                    ["debit"] = debit,
                    ["credit"] = credit,
                    ["base_debit"] = debit,
                    ["base_credit"] = credit,
                    ["currency_code"] = currency,
                    ["exchange_rate"] = 1m,
                    ["note"] = "Opening balance"
                }, ct).ConfigureAwait(false);
        }

        var sets = new List<string> { "status = 1" };
        if (headerColumns.Contains("posted_by")) sets.Add("posted_by = @user");
        if (headerColumns.Contains("posted_at")) sets.Add($"posted_at = {NowExpr}");
        await using var post = CreateCommand(connection, tx,
            $"UPDATE journal_entries SET {string.Join(", ", sets)} WHERE journal_entry_id = @id");
        if (headerColumns.Contains("posted_by")) Add(post, "@user", userId);
        Add(post, "@id", IsPg ? (object)entryId : entryId.ToString("D"));
        await post.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<(int Docs, int Lines)> InsertOpeningStockAsync(
        DbConnection connection, DbTransaction tx, string companyCode, string userId,
        DateOnly openingDate, string currency, IReadOnlyList<RolloverStock> stock,
        CancellationToken ct)
    {
        if (stock.Count == 0) return (0, 0);
        var headerColumns = await ListColumnsAsync(connection, tx, "purchase_documents", ct).ConfigureAwait(false);
        var lineColumns = await ListColumnsAsync(connection, tx, "purchase_document_lines", ct).ConfigureAwait(false);
        var docs = 0;
        var lines = 0;
        foreach (var group in stock.GroupBy(s => s.WarehouseId).OrderBy(g => g.Key))
        {
            docs++;
            var docNo = $"OPN-{docs}";
            var total = group.Sum(s => s.Qty * s.Cost);
            var docId = await InsertDynamicAsync(connection, tx, "purchase_documents", headerColumns,
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    ["company_id"] = companyCode,
                    ["doc_kind"] = "OPN",
                    ["doc_no"] = docNo,
                    ["doc_date"] = DateValue(openingDate),
                    ["warehouse_id"] = group.Key,
                    ["currency_code"] = currency,
                    ["exchange_rate"] = 1m,
                    ["subtotal"] = total,
                    ["discount_amount"] = 0m,
                    ["tax_amount"] = 0m,
                    ["grand_total"] = total,
                    ["paid_amount"] = 0m,
                    ["status"] = "Draft",
                    ["notes"] = "Opening goods",
                    ["created_by"] = userId,
                    ["journal_doc_no"] = string.Empty,
                    ["is_deleted"] = Bool(false)
                }, ct, returnId: true).ConfigureAwait(false);

            var number = 0;
            foreach (var line in group)
            {
                number++;
                lines++;
                var lineId = await InsertDynamicAsync(connection, tx, "purchase_document_lines", lineColumns,
                    new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["doc_id"] = docId,
                        ["line_no"] = number,
                        ["item_id"] = line.ItemId,
                        ["item_code"] = line.ItemCode,
                        ["description"] = line.ItemName,
                        ["unit"] = line.Unit,
                        ["qty"] = line.Qty,
                        ["unit_price"] = line.Cost,
                        ["discount_pct"] = 0m,
                        ["tax_rate"] = 0m,
                        ["line_subtotal"] = line.Qty * line.Cost,
                        ["line_tax"] = 0m,
                        ["line_total"] = line.Qty * line.Cost,
                        ["warehouse_id"] = line.WarehouseId
                    }, ct, returnId: true).ConfigureAwait(false);

                // Stock only, at cost, through the one valuation
                // engine. No journal voucher: the inventory value
                // is already a line of the opening journal.
                StockValuationEngine.Apply(connection, tx, _provider,
                    new StockMovementRequest(
                        companyCode, line.WarehouseId, line.ItemId,
                        openingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        "OPN", docNo, QtyIn: line.Qty, QtyOut: 0m,
                        ReceiptUnitCost: line.Cost, Note: "Opening goods",
                        Actor: userId, SourceDocumentLineId: lineId));
            }

            var sets = new List<string> { "status = 'Posted'" };
            if (headerColumns.Contains("posted_by")) sets.Add("posted_by = @user");
            if (headerColumns.Contains("posted_at")) sets.Add($"posted_at = {NowExpr}");
            await using var post = CreateCommand(connection, tx,
                $"UPDATE purchase_documents SET {string.Join(", ", sets)} WHERE doc_id = @id");
            if (headerColumns.Contains("posted_by")) Add(post, "@user", userId);
            Add(post, "@id", docId);
            await post.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        return (docs, lines);
    }

    private async Task<long> InsertDynamicAsync(DbConnection connection, DbTransaction tx,
        string table, IReadOnlyList<string> existingColumns,
        IReadOnlyDictionary<string, object> values, CancellationToken ct,
        bool returnId = false)
    {
        var columns = values.Keys.Where(existingColumns.Contains).ToList();
        var sql = $"INSERT INTO \"{table}\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) " +
                  $"VALUES ({string.Join(", ", columns.Select(c => "@" + c))})" +
                  (returnId ? (IsPg ? " RETURNING doc_id" : "; SELECT last_insert_rowid()") : string.Empty);
        if (returnId && table == "purchase_document_lines")
            sql = sql.Replace("RETURNING doc_id", "RETURNING line_id", StringComparison.Ordinal);
        await using var cmd = CreateCommand(connection, tx, sql);
        foreach (var column in columns)
            Add(cmd, "@" + column, values[column]);
        if (!returnId)
        {
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return 0;
        }
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    private async Task<long> InsertFiscalYearAsync(DbConnection connection, DbTransaction transaction, string resolvedCompany, DateOnly newStart, DateOnly newEnd, string dbName, CancellationToken ct)
    {
        await using var insert = CreateCommand(connection, transaction, """
            INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
            VALUES (@company, @year, @db, @start, @end, @current, @closed)
            """ + (IsPg ? " RETURNING fiscal_year_id" : string.Empty));
        Add(insert, "@company", resolvedCompany);
        Add(insert, "@year", newStart.Year);
        Add(insert, "@db", dbName);
        Add(insert, "@start", newStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(insert, "@end", newEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(insert, "@current", Bool(false));
        Add(insert, "@closed", Bool(false));
        if (IsPg)
            return Convert.ToInt64(await insert.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await using var idCmd = CreateCommand(connection, transaction, "SELECT last_insert_rowid()");
        return Convert.ToInt64(await idCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <summary>Creates the 12 OPEN monthly periods of a fiscal year,
    /// segmented from the year's start (the accounting engine's calendar
    /// segmentation generalized to years that start mid-year); the last
    /// period is clamped to the year's end.</summary>
    private async Task InsertYearPeriodsAsync(DbConnection connection, DbTransaction transaction, string resolvedCompany, long fiscalYearId, DateOnly yearStart, DateOnly yearEnd, CancellationToken ct)
    {
        object companyValue = IsPg && Guid.TryParse(resolvedCompany, out var companyGuid) ? companyGuid : resolvedCompany;
        for (var i = 1; i <= 12; i++)
        {
            var pStart = yearStart.AddMonths(i - 1);
            if (pStart > yearEnd)
                break;
            var pEnd = pStart.AddMonths(1).AddDays(-1);
            if (pEnd > yearEnd)
                pEnd = yearEnd;
            await using var cmd = CreateCommand(connection, transaction, """
                INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
                VALUES (@id, @company, @yearId, @number, @name, @start, @end, 'OPEN')
                """);
            Add(cmd, "@id", IsPg ? (object)Guid.NewGuid() : Guid.NewGuid().ToString("D"));
            Add(cmd, "@company", companyValue);
            Add(cmd, "@yearId", fiscalYearId);
            Add(cmd, "@number", i);
            Add(cmd, "@name", pStart.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            Add(cmd, "@start", pStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(cmd, "@end", pEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Year-end closure through the ONE checked engine
    /// (AccountingStructureRepository.CloseFiscalYearAsync — the same
    /// delegation pattern ClosePeriodAsync uses): all 12 monthly periods
    /// closed/locked, no draft journals in the year, every posted
    /// journal balanced, and revenue/expense balances cleared by a
    /// posted closing entry, all enforced inside the engine's
    /// transaction before is_closed flips. This repository only proves
    /// the year belongs to the caller's company first (the engine keys
    /// by fiscal_year_id alone) and clears is_current afterwards, which
    /// the engine does not touch. Uncleared P&amp;L balances are cleared
    /// first through GenerateClosingEntryAsync below; a year that
    /// still carries them is refused instead of being silently locked.
    /// </summary>
    /// <summary>Closing-entry preview (Ultimate family 2 A9):
    /// company ownership is proven here, the checked engine builds
    /// the balanced preview; nothing is posted.</summary>
    public async Task<ClosingEntryPreviewRow> PreviewClosingEntryAsync(string companyId, long fiscalYearId, string? closingAccountCode = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        await EnsureFiscalYearOwnedAsync(companyId, fiscalYearId, cancellationToken).ConfigureAwait(false);
        var engine = new AccountingStructureRepository(_provider, _connectionString);
        var preview = await engine.PreviewClosingEntryAsync(
            fiscalYearId, closingAccountCode, cancellationToken).ConfigureAwait(false);
        return new ClosingEntryPreviewRow
        {
            FiscalYearId = preview.FiscalYearId,
            FiscalYear = preview.FiscalYear,
            EntryDate = preview.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ClosingAccountCode = preview.ClosingAccountCode,
            NetProfit = preview.NetProfit,
            Lines = preview.Lines.Select(l => new ClosingEntryLineRow
            {
                AccountCode = l.AccountCode,
                AccountName = l.AccountName,
                AccountType = l.AccountType,
                CostCenter = l.CostCenter,
                Debit = l.Debit,
                Credit = l.Credit,
            }).ToList(),
        };
    }

    /// <summary>Generates and posts the year-end closing entry
    /// through the checked engine (one balanced YEC journal dated
    /// the year end). A year whose P&amp;L is already cleared is a
    /// no-op result, never a zero journal.</summary>
    public async Task<ClosingEntryResultRow> GenerateClosingEntryAsync(string companyId, long fiscalYearId, string userId, string? closingAccountCode = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("A user is required.", nameof(userId));
        await EnsureFiscalYearOwnedAsync(companyId, fiscalYearId, cancellationToken).ConfigureAwait(false);
        var engine = new AccountingStructureRepository(_provider, _connectionString);
        var result = await engine.GenerateClosingEntryAsync(
            fiscalYearId, userId.Trim(), closingAccountCode, cancellationToken).ConfigureAwait(false);
        return new ClosingEntryResultRow
        {
            Posted = result.Posted,
            DocumentNumber = result.DocumentNumber,
            NetProfit = result.NetProfit,
            LineCount = result.LineCount,
        };
    }

    private async Task EnsureFiscalYearOwnedAsync(string companyId, long fiscalYearId, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null,
            "SELECT CAST(company_id AS TEXT) FROM fiscal_years WHERE fiscal_year_id = @id");
        Add(cmd, "@id", fiscalYearId);
        var owner = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (owner is null or DBNull)
            throw new InvalidOperationException("Fiscal year was not found.");
        var ownerText = Convert.ToString(owner, CultureInfo.InvariantCulture) ?? string.Empty;
        if (!string.Equals(ownerText, resolved, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ownerText, companyId.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Fiscal year does not belong to the current company.");
    }

    public async Task CloseFiscalYearAsync(string companyId, long fiscalYearId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("A user is required.", nameof(userId));
        await using (var connection = CreateConnection())
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
            await using var cmd = CreateCommand(connection, null, """
                SELECT CAST(company_id AS TEXT), is_closed FROM fiscal_years
                WHERE fiscal_year_id = @id
                """);
            Add(cmd, "@id", fiscalYearId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Fiscal year was not found or is already closed.");
            var owner = ReadString(reader, 0) ?? string.Empty;
            if (!string.Equals(owner, resolved, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(owner, companyId.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Fiscal year does not belong to the current company.");
            if (ReadBool(reader, 1))
                throw new InvalidOperationException("Fiscal year was not found or is already closed.");
        }
        var engine = new AccountingStructureRepository(_provider, _connectionString);
        await engine.CloseFiscalYearAsync(fiscalYearId, userId.Trim(), cancellationToken).ConfigureAwait(false);
        await using var clear = CreateConnection();
        await clear.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var update = CreateCommand(clear, null,
            "UPDATE fiscal_years SET is_current = @current WHERE fiscal_year_id = @id");
        Add(update, "@current", Bool(false));
        Add(update, "@id", fiscalYearId);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Compensating reversal of a year close: company
    /// ownership is proven here (the engine keys by fiscal_year_id
    /// alone), then the checked engine records the REOPEN event +
    /// audit row and flips is_closed in one transaction. Periods
    /// stay closed; see AccountingStructureRepository.</summary>
    public async Task ReopenFiscalYearAsync(string companyId, long fiscalYearId, string userId, string reason, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (fiscalYearId <= 0)
            throw new ArgumentException("Fiscal year is required.", nameof(fiscalYearId));
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("A user is required.", nameof(userId));
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("Reopening a fiscal year requires a recorded reason.");
        await using (var connection = CreateConnection())
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
            await using var cmd = CreateCommand(connection, null, """
                SELECT CAST(company_id AS TEXT), is_closed FROM fiscal_years
                WHERE fiscal_year_id = @id
                """);
            Add(cmd, "@id", fiscalYearId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Fiscal year was not found.");
            var owner = ReadString(reader, 0) ?? string.Empty;
            if (!string.Equals(owner, resolved, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(owner, companyId.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Fiscal year does not belong to the current company.");
            if (!ReadBool(reader, 1))
                throw new InvalidOperationException("Fiscal year is not closed; there is nothing to reopen.");
        }
        var engine = new AccountingStructureRepository(_provider, _connectionString);
        await engine.ReopenFiscalYearAsync(fiscalYearId, userId.Trim(), reason.Trim(), cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Compression

    // ---- Period close (docs/PERIOD_CLOSE_STUDY.md) ----------------------
    // Reads are served here; the close/reopen writes delegate to the one
    // existing engine (AccountingStructureRepository) after validating the
    // period belongs to the caller's company — no parallel mechanism.

    public async Task<IReadOnlyList<FiscalPeriodRow>> GetFiscalPeriodsAsync(string companyId, long fiscalYearId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, """
            SELECT CAST(fp.fiscal_period_id AS TEXT), fp.fiscal_year_id, fp.period_number, fp.period_name,
                   CAST(fp.start_date AS TEXT), CAST(fp.end_date AS TEXT), fp.status, fp.closed_by, CAST(fp.closed_at AS TEXT)
            FROM fiscal_periods fp
            WHERE fp.fiscal_year_id = @year
              AND (CAST(fp.company_id AS TEXT) = @resolved OR CAST(fp.company_id AS TEXT) = @company)
            ORDER BY fp.period_number
            """);
        Add(cmd, "@year", fiscalYearId);
        Add(cmd, "@resolved", resolved);
        Add(cmd, "@company", companyId.Trim());
        var result = new List<FiscalPeriodRow>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new FiscalPeriodRow
            {
                Id = Guid.Parse(ReadString(reader, 0) ?? string.Empty),
                FiscalYearId = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                PeriodNumber = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
                PeriodName = ReadString(reader, 3) ?? string.Empty,
                StartDate = ReadString(reader, 4) ?? string.Empty,
                EndDate = ReadString(reader, 5) ?? string.Empty,
                Status = ReadString(reader, 6) ?? string.Empty,
                ClosedBy = ReadString(reader, 7),
                ClosedAt = ReadString(reader, 8)
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<PeriodUnpostedItemRow>> GetPeriodUnpostedItemsAsync(string companyId, Guid fiscalPeriodId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var period = await LoadPeriodHeaderAsync(connection, companyId, fiscalPeriodId, cancellationToken).ConfigureAwait(false);
        var items = new List<PeriodUnpostedItemRow>();
        await using (var cmd = CreateCommand(connection, null, $"""
            SELECT e.document_number, CAST(e.entry_date AS TEXT), e.description,
                   (SELECT COALESCE(SUM(l.debit), 0) FROM journal_entry_lines l WHERE l.journal_entry_id = e.journal_entry_id)
            FROM journal_entries e
            WHERE CAST(e.fiscal_period_id AS TEXT) = @period AND e.status = 0 AND {NotDeleted}
            ORDER BY e.entry_date
            """))
        {
            Add(cmd, "@period", fiscalPeriodId.ToString("D"));
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(new PeriodUnpostedItemRow
                {
                    Kind = "JOURNAL",
                    DocKind = "JV",
                    DocNo = ReadString(reader, 0) ?? string.Empty,
                    DocDate = ReadString(reader, 1) ?? string.Empty,
                    Description = ReadString(reader, 2) ?? string.Empty,
                    Amount = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture)
                });
            }
        }
        foreach (var table in new[] { "sales_documents", "purchase_documents" })
        {
            if (!await TableExistsAsync(connection, table).ConfigureAwait(false))
                continue;
            await using var cmd = CreateCommand(connection, null, $"""
                SELECT doc_kind, doc_no, CAST(doc_date AS TEXT), party_name, grand_total
                FROM {table}
                WHERE company_id = @company AND status = 'Draft' AND {NotDeletedInt}
                  AND doc_date BETWEEN @start AND @end
                ORDER BY doc_date
                """);
            Add(cmd, "@company", period.CompanyText);
            Add(cmd, "@start", period.StartDate.Length >= 10 ? period.StartDate[..10] : period.StartDate);
            Add(cmd, "@end", period.EndDate.Length >= 10 ? period.EndDate[..10] : period.EndDate);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(new PeriodUnpostedItemRow
                {
                    Kind = "DOCUMENT",
                    DocKind = ReadString(reader, 0) ?? string.Empty,
                    DocNo = ReadString(reader, 1) ?? string.Empty,
                    DocDate = ReadString(reader, 2) ?? string.Empty,
                    Description = ReadString(reader, 3) ?? string.Empty,
                    Amount = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture)
                });
            }
        }
        return items;
    }

    public async Task ClosePeriodAsync(string companyId, Guid fiscalPeriodId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        _ = await LoadPeriodHeaderAsync(connection, companyId, fiscalPeriodId, cancellationToken).ConfigureAwait(false);
        var engine = new AccountingStructureRepository(_provider, _connectionString);
        await engine.ClosePeriodAsync(fiscalPeriodId, userId, cancellationToken).ConfigureAwait(false);
    }

    public async Task ReopenPeriodAsync(string companyId, Guid fiscalPeriodId, string userId, string reason, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        _ = await LoadPeriodHeaderAsync(connection, companyId, fiscalPeriodId, cancellationToken).ConfigureAwait(false);
        var engine = new AccountingStructureRepository(_provider, _connectionString);
        await engine.ReopenPeriodAsync(fiscalPeriodId, userId, reason, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The fiscal-period activation control (study SS7): deactivating the
    /// latest year's activation is the deliberate, audited roll-forward —
    /// in ONE transaction the latest year's flag flips OFF, the next
    /// fiscal year is created with its 12 OPEN periods (the same bounds
    /// math as CreateNextFiscalYearAsync; the new year starts activated
    /// by the migration-127 schema default), and a
    /// FISCAL_YEAR_ROLL_FORWARD row lands in security_audit_log.
    /// </summary>
    public async Task DeactivatePeriodEndAndRollForwardAsync(string companyId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var years = await GetFiscalYearsAsync(companyId, cancellationToken).ConfigureAwait(false);
        if (years.Count == 0)
            throw new InvalidOperationException("No fiscal year exists yet for this company; create the first year from company setup.");
        var last = years[^1];
        if (!last.PeriodEndActivation)
            throw new InvalidOperationException("Period-end activation is already off for the latest fiscal year.");
        if (!DateOnly.TryParse(last.EndDate.Length >= 10 ? last.EndDate[..10] : last.EndDate, CultureInfo.InvariantCulture, out var lastEnd) ||
            !DateOnly.TryParse(last.StartDate.Length >= 10 ? last.StartDate[..10] : last.StartDate, CultureInfo.InvariantCulture, out var lastStart))
            throw new InvalidOperationException("The latest fiscal year has invalid dates and cannot be rolled forward.");
        var newStart = lastEnd.AddDays(1);
        var length = lastEnd.DayNumber - lastStart.DayNumber;
        var newEnd = newStart.AddDays(length);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var resolved = await ResolveCompanyIdAsync(connection, companyId, cancellationToken).ConfigureAwait(false);
        if (!await ColumnExistsAsync(connection, "fiscal_years", "period_end_activation").ConfigureAwait(false))
            throw new InvalidOperationException("Period-end activation is unavailable; apply migration 127 first.");
        string dbName;
        await using (var cmd = CreateCommand(connection, null,
            "SELECT database_name FROM fiscal_years WHERE fiscal_year_id = @id"))
        {
            Add(cmd, "@id", last.Id);
            dbName = Convert.ToString(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var off = CreateCommand(connection, transaction,
                "UPDATE fiscal_years SET period_end_activation = @off WHERE fiscal_year_id = @id"))
            {
                Add(off, "@off", Bool(false));
                Add(off, "@id", last.Id);
                if (await off.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The latest fiscal year could not be deactivated.");
            }
            var newYearId = await InsertFiscalYearAsync(connection, transaction, resolved, newStart, newEnd, dbName, cancellationToken).ConfigureAwait(false);
            await InsertYearPeriodsAsync(connection, transaction, resolved, newYearId, newStart, newEnd, cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider,
                resolved, userId, "FISCAL_YEAR_ROLL_FORWARD",
                $"Period-end activation deactivated for fiscal year {last.FiscalYear}; rolled forward into {newStart.Year} ({newStart:yyyy-MM-dd} to {newEnd:yyyy-MM-dd}).", cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private readonly record struct PeriodHeader(string CompanyText, string PeriodName, string StartDate, string EndDate, string Status);

    /// <summary>Loads a period header and proves it belongs to the
    /// caller's company (dual-key: stored Guid text or the company code).</summary>
    private async Task<PeriodHeader> LoadPeriodHeaderAsync(DbConnection connection, string companyId, Guid fiscalPeriodId, CancellationToken ct)
    {
        var resolved = await ResolveCompanyIdAsync(connection, companyId, ct).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, """
            SELECT CAST(company_id AS TEXT), period_name, CAST(start_date AS TEXT), CAST(end_date AS TEXT), status
            FROM fiscal_periods
            WHERE CAST(fiscal_period_id AS TEXT) = @period
            """);
        Add(cmd, "@period", fiscalPeriodId.ToString("D"));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("Fiscal period was not found.");
        var companyText = ReadString(reader, 0) ?? string.Empty;
        if (!string.Equals(companyText, resolved, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(companyText, companyId.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Fiscal period does not belong to the current company.");
        return new PeriodHeader(
            companyText,
            ReadString(reader, 1) ?? string.Empty,
            ReadString(reader, 2) ?? string.Empty,
            ReadString(reader, 3) ?? string.Empty,
            ReadString(reader, 4) ?? string.Empty);
    }

    public async Task<CompressCounts> GetCompressCountsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var sales = await CountDeletedDraftsAsync(connection, "sales_documents", companyId, cancellationToken).ConfigureAwait(false);
        var purchase = await CountDeletedDraftsAsync(connection, "purchase_documents", companyId, cancellationToken).ConfigureAwait(false);
        return new CompressCounts(sales, purchase);
    }

    private async Task<int> CountDeletedDraftsAsync(DbConnection connection, string table, string companyId, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, null,
            $"SELECT COUNT(*) FROM {table} WHERE company_id = @company AND {DeletedInt} AND status = 'Draft'");
        Add(cmd, "@company", companyId.Trim());
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public async Task<int> CompressDeletedDraftsAsync(string companyId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var deleted = 0;
            deleted += await PurgeTableAsync(connection, transaction, "sales_documents", "sales_document_lines", companyId, cancellationToken).ConfigureAwait(false);
            deleted += await PurgeTableAsync(connection, transaction, "purchase_documents", "purchase_document_lines", companyId, cancellationToken).ConfigureAwait(false);

            if (deleted > 0)
                await AuditTx.WriteAsync(connection, transaction, _provider,
                    companyId, userId, "INVOICE_COMPRESS", $"Hard-deleted {deleted} soft-deleted draft document(s).",
                    cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return deleted;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<int> PurgeTableAsync(DbConnection connection, DbTransaction transaction, string table, string linesTable, string companyId, CancellationToken ct)
    {
        // Lines first (explicit, so the purge does not depend on FK cascade),
        // then the draft headers. The status/Deleted predicate is repeated on
        // both statements: posted documents can never match.
        await using (var lines = CreateCommand(connection, transaction, $"""
            DELETE FROM {linesTable} WHERE doc_id IN
                (SELECT doc_id FROM {table} WHERE company_id = @company AND {DeletedInt} AND status = 'Draft')
            """))
        {
            Add(lines, "@company", companyId.Trim());
            await lines.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using var docs = CreateCommand(connection, transaction,
            $"DELETE FROM {table} WHERE company_id = @company AND {DeletedInt} AND status = 'Draft'");
        Add(docs, "@company", companyId.Trim());
        return await docs.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Repost

    public async Task<DocumentTotalsRow?> GetDocumentTotalsAsync(string companyId, string table, string docNo, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var (docs, lines) = Tables(table);
        if (string.IsNullOrWhiteSpace(docNo))
            throw new ArgumentException("Document number is required.", nameof(docNo));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        DocumentTotalsRow? row = null;
        await using (var cmd = CreateCommand(connection, null, $"""
            SELECT doc_id, doc_kind, doc_no, CAST(doc_date AS TEXT), status, subtotal, discount_amount, tax_amount, grand_total
            FROM {docs} WHERE company_id = @company AND doc_no = @no AND {NotDeletedInt}
            ORDER BY doc_id LIMIT 1
            """))
        {
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@no", docNo.Trim());
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                row = new DocumentTotalsRow
                {
                    DocId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    DocKind = ReadString(reader, 1) ?? string.Empty,
                    DocNo = ReadString(reader, 2) ?? string.Empty,
                    DocDate = ReadString(reader, 3) ?? string.Empty,
                    Status = ReadString(reader, 4) ?? string.Empty,
                    StoredSubtotal = ReadDecimal(reader, 5),
                    StoredDiscount = ReadDecimal(reader, 6),
                    StoredTax = ReadDecimal(reader, 7),
                    StoredGrand = ReadDecimal(reader, 8)
                };
            }
        }
        if (row is null)
            return null;

        await using var linesCmd = CreateCommand(connection, null, $"""
            SELECT COUNT(*),
                   COALESCE(SUM(qty * unit_price), 0),
                   COALESCE(SUM(qty * unit_price * discount_pct / 100.0), 0),
                   COALESCE(SUM(line_tax), 0)
            FROM {lines} WHERE doc_id = @id
            """);
        Add(linesCmd, "@id", row.DocId);
        await using var linesReader = await linesCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await linesReader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            row.LineCount = Convert.ToInt32(linesReader.GetValue(0), CultureInfo.InvariantCulture);
            row.ComputedSubtotal = Math.Round(ReadDecimal(linesReader, 1), 2);
            row.ComputedDiscount = Math.Round(ReadDecimal(linesReader, 2), 2);
            row.ComputedTax = Math.Round(ReadDecimal(linesReader, 3), 2);
            row.ComputedGrand = Math.Round(row.ComputedSubtotal - row.ComputedDiscount + row.ComputedTax, 2);
        }
        return row;
    }

    public async Task ApplyRepostAsync(string companyId, string table, DocumentTotalsRow totals, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(totals);
        InvoiceTotalGuard.RequirePositiveTotal(totals.DocKind, totals.ComputedGrand, totals.DocNo);
        var (docs, _) = Tables(table);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var cmd = CreateCommand(connection, transaction, $"""
                UPDATE {docs} SET subtotal = @sub, discount_amount = @disc, tax_amount = @tax, grand_total = @grand
                WHERE company_id = @company AND doc_id = @id AND {NotDeletedInt}
                """))
            {
                Add(cmd, "@sub", totals.ComputedSubtotal);
                Add(cmd, "@disc", totals.ComputedDiscount);
                Add(cmd, "@tax", totals.ComputedTax);
                Add(cmd, "@grand", totals.ComputedGrand);
                Add(cmd, "@company", companyId.Trim());
                Add(cmd, "@id", totals.DocId);
                if (await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Document could not be reposted (missing or deleted).");
            }
            await AuditTx.WriteAsync(connection, transaction, _provider,
                companyId, userId, "INVOICE_REPOST", $"Reposted {table} document {totals.DocNo}: grand {totals.StoredGrand} -> {totals.ComputedGrand}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<DocumentTotalsRow?> GetMfgOrderTotalsAsync(string companyId, string docNo, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(docNo) || !long.TryParse(docNo.Trim(), out var docNumber))
            throw new ArgumentException("Manufacturing order number must be a whole number.", nameof(docNo));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!await TableExistsAsync(connection, "mfg_orders").ConfigureAwait(false))
            return null;

        string orderId = string.Empty;
        decimal overhead = 0m, qty = 0m;
        DocumentTotalsRow? row = null;
        await using (var cmd = CreateCommand(connection, null, $"""
            SELECT CAST(id AS TEXT), CAST(doc_date AS TEXT), status, total_cost, overhead_amount, qty
            FROM mfg_orders WHERE company_id = @company AND doc_no = @no AND {NotDeleted} LIMIT 1
            """))
        {
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@no", docNumber);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                orderId = ReadString(reader, 0) ?? string.Empty;
                row = new DocumentTotalsRow
                {
                    DocKind = "MFG",
                    DocNo = docNo.Trim(),
                    DocDate = ReadString(reader, 1) ?? string.Empty,
                    Status = ReadString(reader, 2) ?? string.Empty,
                    StoredSubtotal = ReadDecimal(reader, 3),
                    StoredGrand = ReadDecimal(reader, 3)
                };
                overhead = ReadDecimal(reader, 4);
                qty = ReadDecimal(reader, 5);
            }
        }
        if (row is null)
            return null;

        await using var linesCmd = CreateCommand(connection, null,
            "SELECT COUNT(*), COALESCE(SUM(amount), 0) FROM mfg_order_lines WHERE CAST(order_id AS TEXT) = @id");
        Add(linesCmd, "@id", orderId);
        await using var linesReader = await linesCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await linesReader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            row.LineCount = Convert.ToInt32(linesReader.GetValue(0), CultureInfo.InvariantCulture);
            var computed = Math.Round(ReadDecimal(linesReader, 1) + overhead, 2);
            row.ComputedSubtotal = computed;
            row.ComputedGrand = computed;
            row.StoredDiscount = qty; // carried for unit-cost display in the window (qty, not money)
        }
        return row;
    }

    public async Task ApplyMfgRepostAsync(string companyId, DocumentTotalsRow totals, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(totals);
        if (!long.TryParse(totals.DocNo, out var docNumber))
            throw new ArgumentException("Manufacturing order number must be a whole number.", nameof(totals));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var cmd = CreateCommand(connection, transaction, $"""
                UPDATE mfg_orders
                SET total_cost = @total,
                    unit_cost = CASE WHEN qty > 0 THEN @total / qty ELSE 0 END,
                    updated_by = @user, updated_at = {NowExpr}
                WHERE company_id = @company AND doc_no = @no AND {NotDeleted}
                """))
            {
                Add(cmd, "@total", totals.ComputedGrand);
                Add(cmd, "@user", userId);
                Add(cmd, "@company", companyId.Trim());
                Add(cmd, "@no", docNumber);
                if (await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Manufacturing order could not be reposted (missing or deleted).");
            }
            await AuditTx.WriteAsync(connection, transaction, _provider,
                companyId, userId, "MFG_REPOST", $"Reposted manufacturing order {totals.DocNo}: total cost {totals.StoredGrand} -> {totals.ComputedGrand}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static (string Docs, string Lines) Tables(string table) => table.Trim().ToLowerInvariant() switch
    {
        "sales" => ("sales_documents", "sales_document_lines"),
        "purchase" => ("purchase_documents", "purchase_document_lines"),
        _ => throw new ArgumentException("Table must be 'sales' or 'purchase'.", nameof(table))
    };

    // ------------------------------------------------------------ Support tickets

    public async Task<SupportTicket> CreateTicketAsync(string companyId, SupportTicket ticket, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(ticket);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int nextNo;
            await using (var max = CreateCommand(connection, transaction,
                "SELECT COALESCE(MAX(ticket_no), 0) FROM support_tickets WHERE company_id = @company"))
            {
                Add(max, "@company", companyId.Trim());
                nextNo = Convert.ToInt32(await max.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) + 1;
            }
            await using var cmd = CreateCommand(connection, transaction, """
                INSERT INTO support_tickets (id, company_id, ticket_no, kind, subject, body, contact_email, status, created_by)
                VALUES (@id, @company, @no, @kind, @subject, @body, @email, 'Open', @user)
                """);
            Add(cmd, "@id", FormatGuid(ticket.Id));
            Add(cmd, "@company", companyId.Trim());
            Add(cmd, "@no", nextNo);
            Add(cmd, "@kind", ticket.Kind);
            Add(cmd, "@subject", ticket.Subject.Trim());
            Add(cmd, "@body", ticket.Body.Trim());
            Add(cmd, "@email", (object?)NullIfBlank(ticket.ContactEmail) ?? DBNull.Value);
            Add(cmd, "@user", userId);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            ticket.TicketNo = nextNo;
            ticket.Status = "Open";
            return ticket;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<SupportTicket>> GetTicketsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = CreateCommand(connection, null, $"""
            SELECT id, ticket_no, kind, subject, body, contact_email, status, CAST(created_at AS TEXT)
            FROM support_tickets WHERE company_id = @company ORDER BY ticket_no DESC LIMIT {ListLimit}
            """);
        Add(cmd, "@company", companyId.Trim());
        var result = new List<SupportTicket>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new SupportTicket
            {
                Id = ReadGuid(reader, 0),
                TicketNo = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                Kind = ReadString(reader, 2) ?? SupportTicketKinds.Support,
                Subject = ReadString(reader, 3) ?? string.Empty,
                Body = ReadString(reader, 4) ?? string.Empty,
                ContactEmail = ReadString(reader, 5),
                Status = ReadString(reader, 6) ?? "Open",
                CreatedAt = ReadString(reader, 7) ?? string.Empty
            });
        }
        return result;
    }

    // ------------------------------------------------------------ Helpers

    private async Task<string> ResolveCompanyIdAsync(DbConnection connection, string companyCode, CancellationToken ct, DbTransaction? transaction = null)
    {
        try
        {
            await using var cmd = CreateCommand(connection, transaction,
                "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @code LIMIT 1");
            Add(cmd, "@code", companyCode.Trim());
            var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            var text = Convert.ToString(value, CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(text) ? companyCode.Trim() : text!;
        }
        catch
        {
            return companyCode.Trim();
        }
    }

    private async Task<bool> TableExistsAsync(DbConnection connection, string table, DbTransaction? transaction = null)
    {
        await using var cmd = CreateCommand(connection, transaction, IsPg
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = @t"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @t");
        Add(cmd, "@t", table);
        var value = await cmd.ExecuteScalarAsync().ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture) > 0;
    }

    private async Task<bool> ColumnExistsAsync(DbConnection connection, string table, string column, DbTransaction? transaction = null)
    {
        await using var cmd = CreateCommand(connection, transaction, IsPg
            ? "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = 'public' AND table_name = @t AND column_name = @c"
            : "SELECT COUNT(*) FROM pragma_table_info(@t) WHERE name = @c");
        Add(cmd, "@t", table);
        Add(cmd, "@c", column);
        var value = await cmd.ExecuteScalarAsync().ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture) > 0;
    }

    private static async Task<long> ScalarLongAsync(DbConnection connection, string sql, CancellationToken ct)
    {
        await using var cmd = CreateCommand(connection, null, sql);
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string ShortDate(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : (value.Length >= 10 ? value[..10] : value);

    private DbConnection CreateConnection() => IsPg
        ? new GuardedPgConnection(_connectionString)
        : new SqliteConnection(_connectionString);

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction != null)
            command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private object FormatGuid(Guid value) => IsPg ? value : value.ToString();

    private static Guid ReadGuid(DbDataReader reader, int ordinal)
    {
        var value = reader.GetValue(ordinal);
        return value switch
        {
            Guid g => g,
            string s when Guid.TryParse(s, out var parsed) => parsed,
            _ => Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!)
        };
    }

    private static string? ReadString(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static bool ReadBool(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return false;
        var value = reader.GetValue(ordinal);
        return value switch
        {
            bool b => b,
            string s => s is "1" or "true" or "True" or "t",
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0
        };
    }

    private static DateOnly? ReadDate(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return null;
        var value = reader.GetValue(ordinal);
        return value switch
        {
            DateOnly d => d,
            DateTime dt => DateOnly.FromDateTime(dt),
            string s when s.Length >= 10 && DateOnly.TryParse(s[..10], CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
