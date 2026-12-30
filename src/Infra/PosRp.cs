using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infra;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral POS persistence (migration 066, docs/BUILD_POS.md):
/// parameterized SQL only, company scoping (by CODE) on every
/// statement, single-transaction writes. Sessions, tenders, held bills
/// and the Z report live here; the sale document itself posts through
/// the verified InvRepo path, which writes its tender rows and its
/// pos_session_id inside the posting transaction (the same shapes this
/// repository reads back).
/// </summary>
public sealed class PosRepository : IPosRepository
{
    private readonly string _provider;
    private readonly string _connectionString;

    public PosRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    private string NotDeleted => _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
    // sales_documents.is_deleted is INTEGER on both providers.
    private string NotDeletedInt => "is_deleted = 0";
    private string BoolTrue => _provider == "PostgreSQL" ? "true" : "1";
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";
    private object Bool(bool value) => _provider == "PostgreSQL" ? value : (value ? 1 : 0);

    // ==================================================================
    // Sessions
    // ==================================================================

    public async Task<PosSession> OpenSessionAsync(string companyId, string terminalCode, string cashier, int? warehouseId, string currencyCode, decimal openingCash, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(terminalCode)) throw new ArgumentException("A terminal code is required.", nameof(terminalCode));
        if (openingCash < 0) throw new AppError(ErrorCodes.PosSessionStateInvalid, "The opening cash count cannot be negative.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM pos_sessions WHERE company_id = @company AND terminal_code = @terminal AND status = 'Open' AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@terminal", terminalCode.Trim())).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.PosSessionAlreadyOpen,
                    $"Terminal '{terminalCode.Trim()}' already has an open session; close it before opening another.", terminalCode.Trim());
            var isPg = _provider == "PostgreSQL";
            var sesConfig = await SequenceAllocator.ReadConfigAsync(connection, transaction, isPg, companyId.Trim(), "SES",
                SequenceAllocator.DefaultConfig("SES"), cancellationToken).ConfigureAwait(false);
            var year = AppClock.Today.Year;
            var sesSegment = sesConfig.YearlySegment ? year : 0;
            var sesPrefix = sesConfig.YearlySegment ? $"SES-{year}-" : "SES-";
            var sesSeed = await CountAsync(connection, transaction,
                $"""
                SELECT COALESCE(MAX(CAST({(isPg ? "SUBSTRING(session_no FROM @start)" : "SUBSTR(session_no, @start)")} AS {(isPg ? "BIGINT" : "INTEGER")})), 0)
                FROM pos_sessions
                WHERE company_id = @company AND session_no LIKE @pattern
                  AND {(isPg ? "SUBSTRING(session_no FROM @start) ~ '^[0-9]+$'" : "SUBSTR(session_no, @start) GLOB '[0-9]*' AND SUBSTR(session_no, @start) NOT GLOB '*[^0-9]*'")}
                """,
                ("@company", companyId.Trim()), ("@pattern", $"{sesPrefix}%"), ("@start", sesPrefix.Length + 1)).ConfigureAwait(false);
            var sesAllocated = await SequenceAllocator.AllocateAsync(connection, transaction, isPg, companyId.Trim(), "SES",
                sesSegment, sesSeed, sesConfig.StartValue - 1, cancellationToken).ConfigureAwait(false);
            var session = new PosSession
            {
                SessionNo = SequenceAllocator.Format(sesConfig, sesSegment, sesAllocated),
                TerminalCode = terminalCode.Trim(),
                Cashier = cashier?.Trim() ?? string.Empty,
                WarehouseId = warehouseId,
                CurrencyCode = CoCur.ResolveOrCompany(connection, transaction, _provider, companyId, currencyCode),
                OpeningCash = openingCash,
                Status = PosSessionStatuses.Open,
                OpenedBy = userId
            };
            await ExecAsync(connection, transaction, $"""
                INSERT INTO pos_sessions
                    (id, company_id, session_no, terminal_code, cashier, warehouse_id, currency_code,
                     opening_cash, status, opened_by, created_by)
                VALUES (@id, @company, @no, @terminal, @cashier, @warehouse, @currency,
                        @opening, 'Open', @user, @user)
                """,
                ("@id", (object)FormatGuid(session.Id)), ("@company", companyId.Trim()),
                ("@no", session.SessionNo), ("@terminal", session.TerminalCode),
                ("@cashier", session.Cashier), ("@warehouse", (object?)warehouseId ?? DBNull.Value),
                ("@currency", session.CurrencyCode), ("@opening", openingCash),
                ("@user", userId)).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<PosSession?> GetOpenSessionAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, $"""
            SELECT {SessionColumns(connection, null)}
            FROM pos_sessions
            WHERE company_id = @company AND terminal_code = @terminal AND status = 'Open' AND {NotDeleted}
            ORDER BY created_at DESC LIMIT 1
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@terminal", (terminalCode ?? string.Empty).Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSession(reader) : null;
    }

    public async Task<int?> GetTerminalWarehouseIdAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(terminalCode)) return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, """
            SELECT w.warehouse_id
            FROM pos_terminals t
            INNER JOIN warehouses w
                ON w.company_id = t.company_id
               AND CAST(w.warehouse_code AS TEXT) = t.warehouse_code
               AND COALESCE(w.is_deleted, 0) = 0
               AND COALESCE(w.is_active, 1) = 1
            WHERE t.company_id = @company
              AND t.code = @terminal
              AND COALESCE(t.is_deleted, FALSE) = FALSE
              AND COALESCE(t.is_active, TRUE) = TRUE
            LIMIT 1
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@terminal", terminalCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    public async Task<PosSession?> GetSessionAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, $"""
            SELECT {SessionColumns(connection, null)}
            FROM pos_sessions WHERE company_id = @company AND id = @id AND {NotDeleted}
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(sessionId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSession(reader) : null;
    }

    public async Task<IReadOnlyList<PosSession>> GetSessionsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, $"""
            SELECT {SessionColumns(connection, null)}
            FROM pos_sessions WHERE company_id = @company AND {NotDeleted}
            ORDER BY created_at DESC LIMIT 200
            """);
        Add(command, "@company", companyId.Trim());
        var result = new List<PosSession>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadSession(reader));
        return result;
    }

    public Task<PosZReport> CloseSessionAsync(string companyId, Guid sessionId, decimal countedCash, string userId, CancellationToken cancellationToken = default)
        => CloseSessionCoreAsync(companyId, sessionId, countedCash, null, userId, cancellationToken);

    public Task<PosZReport> CloseSessionWithDenominationsAsync(string companyId, Guid sessionId,
        IReadOnlyList<PosCashDenomination> denominations, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(denominations);
        PosCashCountMath.Validate(denominations);
        return CloseSessionCoreAsync(companyId, sessionId, PosCashCountMath.Total(denominations), denominations, userId, cancellationToken);
    }

    private async Task<PosZReport> CloseSessionCoreAsync(string companyId, Guid sessionId, decimal countedCash,
        IReadOnlyList<PosCashDenomination>? denominations, string userId, CancellationToken cancellationToken)
    {
        RequireCompany(companyId);
        if (countedCash < 0) throw new AppError(ErrorCodes.PosSessionStateInvalid, "The counted cash cannot be negative.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = await GetSessionInTxAsync(connection, transaction, companyId, sessionId).ConfigureAwait(false);
            if (!string.Equals(session.Status, PosSessionStatuses.Open, StringComparison.Ordinal))
                throw new AppError(ErrorCodes.PosSessionStateInvalid, "Only an open session can be closed.", session.Status);

            var z = await BuildZReportAsync(connection, transaction, companyId, sessionId).ConfigureAwait(false);
            var variance = countedCash - z.ExpectedCash;
            // Compare-and-swap: a concurrent close that already flipped
            // the session must not mirror a second register row or post
            // a second journal (the PCL duplicate guard is the second
            // line; this check also covers zero-variance closes that
            // need no journal at all).
            var flipped = await ExecAsync(connection, transaction, $"""
                UPDATE pos_sessions
                SET status = 'Closed', counted_cash = @counted, expected_cash = @expected,
                    variance = @variance, closed_by = @user, closed_at = {NowExpr},
                    updated_by = @user, updated_at = {NowExpr}
                WHERE company_id = @company AND id = @id AND status = 'Open'
                """,
                ("@counted", countedCash), ("@expected", z.ExpectedCash), ("@variance", variance),
                ("@user", userId), ("@company", companyId.Trim()), ("@id", FormatGuid(sessionId))).ConfigureAwait(false);
            if (flipped != 1)
                throw new AppError(ErrorCodes.PosSessionStateInvalid, "Only an open session can be closed.", session.Status);

            if (denominations is not null)
            {
                // Denomination count (migration 138): the rows that
                // produced countedCash persist with the close, so the
                // Z report can always show how the drawer was counted.
                await ExecAsync(connection, transaction,
                    "DELETE FROM pos_session_denominations WHERE company_id = @company AND session_id = @session",
                    ("@company", companyId.Trim()), ("@session", FormatGuid(sessionId))).ConfigureAwait(false);
                foreach (var row in denominations.Where(r => r.Quantity > 0))
                    await ExecAsync(connection, transaction, """
                        INSERT INTO pos_session_denominations
                            (id, company_id, session_id, denomination_value, quantity, amount, created_by)
                        VALUES (@id, @company, @session, @value, @qty, @amount, @user)
                        """,
                        ("@id", (object)FormatGuid(Guid.NewGuid())), ("@company", companyId.Trim()),
                        ("@session", FormatGuid(sessionId)), ("@value", row.DenominationValue),
                        ("@qty", row.Quantity), ("@amount", row.Amount), ("@user", userId)).ConfigureAwait(false);
            }

            // The terminal's configured drawer accounts (P4): its
            // cash account — where the session's cash tenders and
            // drawer movements already posted — and its separate
            // cashbox-CLOSING account, where the counted cash closes
            // to. A terminal configuring no cash account falls back
            // to the canonical Cash 131 (the documented fallback the
            // tender/drawer legs use too, so all three agree).
            var (cashAccount, closingAccount) = await TerminalAccountsAsync(
                connection, transaction, companyId, session.TerminalCode).ConfigureAwait(false);

            // Shift-close GL (migration 185), same transaction: the
            // counted drawer must agree with the terminal cash
            // account, which already carries the session's cash
            // tenders and drawer movements. With a closing account
            // the counted cash transfers there (Dr closing / Cr cash
            // account expected) and the over/short leg makes the
            // cash-account credit equal the expectation; without one
            // only the variance journals (short: Dr 518 / Cr cash
            // account; over: Dr cash account / Cr 306) and the
            // counted cash stays in the cash account as the next
            // float. A missing account or closed fiscal period
            // refuses the close whole, exactly like a drawer
            // movement. Reopening reverses this exact PCL entry, so
            // the reversal mirrors whatever accounts the close used
            // even if the terminal is reconfigured in between.
            var journalRef = await PostSessionCloseGlAsync(connection, transaction, companyId,
                session, countedCash, z.ExpectedCash, cashAccount, closingAccount, userId).ConfigureAwait(false);
            if (journalRef is not null
                && PartyLedger.ColumnExists(connection, transaction, _provider, "pos_sessions", "journal_ref"))
                await ExecAsync(connection, transaction,
                    "UPDATE pos_sessions SET journal_ref = @journal WHERE company_id = @company AND id = @id",
                    ("@journal", journalRef), ("@company", companyId.Trim()),
                    ("@id", FormatGuid(sessionId))).ConfigureAwait(false);

            // Mirror into the day-close register (migration 037)
            // so the closings history keeps one row per close.
            var hasClosingSession = PartyLedger.ColumnExists(connection, transaction, _provider, "pos_cash_closings", "session_id");
            var hasClosingJournal = PartyLedger.ColumnExists(connection, transaction, _provider, "pos_cash_closings", "journal_ref");
            await ExecAsync(connection, transaction, $"""
                INSERT INTO pos_cash_closings
                    (id, company_id, terminal_code, business_date, opened_by, closed_by,
                     opening_amount, expected_amount, counted_amount, difference, status, notes, created_by, closing_account_code
                     {(hasClosingSession ? ", session_id" : string.Empty)}{(hasClosingJournal ? ", journal_ref" : string.Empty)})
                VALUES (@id, @company, @terminal, @date, @opened, @closed,
                        @opening, @expected, @counted, @diff, 'Closed', @notes, @user, @closingAccount
                        {(hasClosingSession ? ", @session" : string.Empty)}{(hasClosingJournal ? ", @journal" : string.Empty)})
                """,
                ("@id", (object)FormatGuid(Guid.NewGuid())), ("@company", companyId.Trim()),
                ("@terminal", session.TerminalCode), ("@date", AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ("@opened", (object?)NullIfBlank(session.OpenedBy) ?? DBNull.Value), ("@closed", userId),
                ("@opening", session.OpeningCash), ("@expected", z.ExpectedCash),
                ("@counted", countedCash), ("@diff", variance),
                ("@notes", (object)$"Session {session.SessionNo}"), ("@user", userId),
                ("@closingAccount", (object?)closingAccount ?? DBNull.Value),
                ("@session", FormatGuid(sessionId)),
                ("@journal", (object?)journalRef ?? DBNull.Value)).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            z.CountedCash = countedCash;
            z.Variance = variance;
            z.Status = PosSessionStatuses.Closed;
            z.ReportKind = PosReportKinds.Z;
            z.JournalRef = journalRef;
            z.ClosingAccountCode = closingAccount;
            if (denominations is not null)
                z.Denominations = denominations.Where(r => r.Quantity > 0)
                    .OrderByDescending(r => r.DenominationValue).ToList();
            return z;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    /// <summary>The terminal's configured (cash, closing) accounts;
    /// cash falls back to the canonical Cash 131 when the terminal
    /// configures none (or has no definition row), closing stays
    /// null. The closing column is read only when installed
    /// (migration 119).</summary>
    private async Task<(string Cash, string? Closing)> TerminalAccountsAsync(
        DbConnection connection, DbTransaction transaction, string companyId, string terminalCode)
    {
        var closingColumn = PartyLedger.ColumnExists(connection, transaction, _provider, "pos_terminals", "closing_account_code")
            ? "closing_account_code" : "NULL";
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT cash_account_code, {closingColumn} FROM pos_terminals
            WHERE company_id = @company AND code = @terminal AND {NotDeleted}
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@terminal", terminalCode);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false))
            return (GlAccounts.Cash, null);
        return (NullIfBlank(ReadString(reader, 0)) ?? GlAccounts.Cash,
                NullIfBlank(ReadString(reader, 1)));
    }

    /// <summary>Builds and posts the PCL shift-close entry, or
    /// returns null when the close needs no entry (zero variance and
    /// no closing-account transfer — the counted cash already sits
    /// in the terminal cash account). Legs are built from 2-dp
    /// rounded counted/expected so the entry balances exactly even
    /// when a typed float carried more precision; the variance leg
    /// is their rounded difference.</summary>
    private async Task<string?> PostSessionCloseGlAsync(DbConnection connection, DbTransaction transaction,
        string companyId, PosSession session, decimal countedCash, decimal expectedCash,
        string cashAccount, string? closingAccount, string userId)
    {
        var counted = PosTenderMath.Round(countedCash);
        var expected = PosTenderMath.Round(expectedCash);
        var variance = counted - expected;
        var transfer = closingAccount is not null
            && !string.Equals(closingAccount, cashAccount, StringComparison.OrdinalIgnoreCase);
        if (!transfer && variance == 0m) return null;
        if (transfer && counted == 0m && variance == 0m) return null;

        var note = $"POS session {session.SessionNo} close";
        var lines = new List<GlLineRequest>();
        if (transfer)
        {
            // Counted cash leaves the drawer for the closing account;
            // the terminal cash account is credited with the EXPECTATION, so a shortage
            // debits 518 and an overage credits 306 for the difference.
            if (counted > 0m)
                lines.Add(new GlLineRequest(closingAccount!, counted, 0m, Note: note));
            if (expected > 0m)
                lines.Add(new GlLineRequest(cashAccount, 0m, expected, Note: note));
            else if (expected < 0m)
                lines.Add(new GlLineRequest(cashAccount, -expected, 0m, Note: note));
            if (variance < 0m)
                lines.Add(new GlLineRequest(GlAccounts.MiscellaneousExpenses, -variance, 0m, Note: note));
            else if (variance > 0m)
                lines.Add(new GlLineRequest(GlAccounts.OtherIncome, 0m, variance, Note: note));
        }
        else if (variance < 0m)
        {
            lines.Add(new GlLineRequest(GlAccounts.MiscellaneousExpenses, -variance, 0m, Note: note));
            lines.Add(new GlLineRequest(cashAccount, 0m, -variance, Note: note));
        }
        else
        {
            lines.Add(new GlLineRequest(cashAccount, variance, 0m, Note: note));
            lines.Add(new GlLineRequest(GlAccounts.OtherIncome, 0m, variance, Note: note));
        }
        if (lines.Count < 2) return null;

        var companyGuid = await RequireCompanyGuidAsync(connection, transaction, companyId).ConfigureAwait(false);
        var (currency, rate) = SessionCurrencyRate(connection, transaction, companyGuid, session.CurrencyCode);
        var gl = GlPosting.PostInTransaction(connection, transaction, _provider,
            new GlDocumentRequest(companyGuid, DateOnly.FromDateTime(AppClock.Today),
                $"POS shift close {session.SessionNo}: counted {counted} expected {expected} variance {variance}",
                GlAccounts.PosSessionCloseSource, session.Id.ToString("D"), session.SessionNo,
                currency, rate, lines),
            userId);
        return gl.DocumentNumber;
    }

    /// <summary>Reverses a shift close (reopen): the PCL journal is
    /// reversed as a linked compensating entry and the session
    /// returns to Open in ONE transaction, so the drawer, the Cash
    /// account and the session state can never disagree. The
    /// reversal is dated today, posting into today's open period
    /// rather than backdating into a possibly closed close period.
    /// When the close needed no journal (or its journal was already
    /// reversed before the PCL guard existed) there is nothing to
    /// reverse and the session simply reopens — reclosing then
    /// posts a fresh PCL entry, which the duplicate guard allows
    /// because the original stands Reversed.</summary>
    public async Task<PosSession> ReopenSessionAsync(string companyId, Guid sessionId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A reason is required to reopen a closed POS session.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = await GetSessionInTxAsync(connection, transaction, companyId, sessionId).ConfigureAwait(false);
            if (!string.Equals(session.Status, PosSessionStatuses.Closed, StringComparison.Ordinal))
                throw new AppError(ErrorCodes.PosSessionStateInvalid, "Only a closed session can be reopened.", session.Status);
            if (await CountAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM pos_sessions WHERE company_id = @company AND terminal_code = @terminal AND status = 'Open' AND id <> @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@terminal", session.TerminalCode),
                    ("@id", FormatGuid(sessionId))).ConfigureAwait(false) > 0)
                throw new AppError(ErrorCodes.PosSessionAlreadyOpen,
                    $"Terminal '{session.TerminalCode}' already has an open session; close it before reopening '{session.SessionNo}'.",
                    session.TerminalCode);

            var companyGuid = await RequireCompanyGuidAsync(connection, transaction, companyId).ConfigureAwait(false);
            var closeEntry = GlPosting.FindEntryBySource(connection, transaction, _provider,
                companyGuid, GlAccounts.PosSessionCloseSource, sessionId.ToString("D"));
            if (closeEntry is Guid entryId)
                GlPosting.ReverseInTransaction(connection, transaction, _provider, entryId, userId,
                    $"POS session {session.SessionNo} reopened. Reason: {reason.Trim()}",
                    DateOnly.FromDateTime(AppClock.Today), allowPosSessionCloseReversal: true);

            var hasJournal = PartyLedger.ColumnExists(connection, transaction, _provider, "pos_sessions", "journal_ref");
            var flipped = await ExecAsync(connection, transaction, $"""
                UPDATE pos_sessions
                SET status = 'Open', counted_cash = NULL, expected_cash = NULL, variance = NULL,
                    closed_by = NULL, closed_at = NULL{(hasJournal ? ", journal_ref = NULL" : string.Empty)},
                    updated_by = @user, updated_at = {NowExpr}
                WHERE company_id = @company AND id = @id AND status = 'Closed'
                """,
                ("@user", userId), ("@company", companyId.Trim()), ("@id", FormatGuid(sessionId))).ConfigureAwait(false);
            if (flipped != 1)
                throw new AppError(ErrorCodes.PosSessionStateInvalid, "Only a closed session can be reopened.", session.Status);

            // The denomination count belonged to the reversed close;
            // a reclose recounts from a fresh sheet.
            await ExecAsync(connection, transaction,
                "DELETE FROM pos_session_denominations WHERE company_id = @company AND session_id = @session",
                ("@company", companyId.Trim()), ("@session", FormatGuid(sessionId))).ConfigureAwait(false);

            // Mark the register row reversed (never deleted: the
            // closings history keeps the close AND its reversal).
            var hasClosingSession = PartyLedger.ColumnExists(connection, transaction, _provider, "pos_cash_closings", "session_id");
            var closingId = await ScalarStringAsync(connection, transaction, hasClosingSession
                ? "SELECT id FROM pos_cash_closings WHERE company_id = @company AND session_id = @session AND status = 'Closed' ORDER BY created_at DESC LIMIT 1"
                : "SELECT id FROM pos_cash_closings WHERE company_id = @company AND terminal_code = @terminal AND notes = @notes AND status = 'Closed' ORDER BY created_at DESC LIMIT 1",
                ("@company", companyId.Trim()), ("@session", FormatGuid(sessionId)),
                ("@terminal", session.TerminalCode), ("@notes", $"Session {session.SessionNo}")).ConfigureAwait(false);
            if (closingId is not null)
                await ExecAsync(connection, transaction, $"""
                    UPDATE pos_cash_closings
                    SET status = 'Reversed', notes = @notes, updated_by = @user, updated_at = {NowExpr}
                    WHERE company_id = @company AND id = @id AND status = 'Closed'
                    """,
                    ("@notes", $"Session {session.SessionNo} reopened: {reason.Trim()}"),
                    ("@user", userId), ("@company", companyId.Trim()),
                    ("@id", _provider == "PostgreSQL" && Guid.TryParse(closingId, out var closingGuid) ? (object)closingGuid : (object)closingId)).ConfigureAwait(false);

            var reopened = await GetSessionInTxAsync(connection, transaction, companyId, sessionId).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return reopened;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    /// <summary>Company GUID for GL posting (POS tables key the
    /// company by CODE; journal entries key it by GUID).</summary>
    private async Task<Guid> RequireCompanyGuidAsync(DbConnection connection, DbTransaction transaction, string companyId)
    {
        var text = await ScalarStringAsync(connection, transaction,
            "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @company",
            ("@company", companyId.Trim())).ConfigureAwait(false);
        if (!Guid.TryParse(text, out var companyGuid))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "The POS session company was not found.");
        return companyGuid;
    }

    /// <summary>Session currency + document rate for drawer/close
    /// journals: base-currency sessions (and legacy companies with
    /// no base currency on file) journal at rate 1; a foreign
    /// session resolves its rate from the master (rate 0), never
    /// silently at 1.</summary>
    private (string Currency, decimal Rate) SessionCurrencyRate(
        DbConnection connection, DbTransaction transaction, Guid companyGuid, string? sessionCurrency)
    {
        var currency = CoCur.ResolveOrCompany(connection, transaction, _provider, companyGuid.ToString("D"), sessionCurrency);
        var baseCurrency = FxRates.ResolveBaseCurrency(connection, transaction, _provider, companyGuid);
        var rate = baseCurrency is null
            || string.Equals(currency, baseCurrency, StringComparison.OrdinalIgnoreCase) ? 1m : 0m;
        return (currency, rate);
    }

    // ==================================================================
    // Settings
    // ==================================================================

    private const string SettingsColumns =
        "allow_sessionless, default_terminal_code, default_warehouse_id, held_bills_limit, returns_window_days, " +
        "auto_print_receipt, receipt_width_mm, receipt_margin_right_mm, receipt_margin_left_mm, receipt_margin_top_mm, " +
        "receipt_header_text, receipt_footer_text, loyalty_enabled, loyalty_earn_pct, loyalty_redeem_pct, loyalty_min_points";

    private static PosSettings ReadSettings(DbDataReader reader) => new()
    {
        AllowSessionless = ReadBool(reader, 0),
        DefaultTerminalCode = ReadString(reader, 1),
        DefaultWarehouseId = reader.IsDBNull(2) ? null : Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
        HeldBillsLimit = reader.IsDBNull(3) ? 3 : Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
        ReturnsWindowDays = reader.IsDBNull(4) ? 0 : Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
        AutoPrintReceipt = reader.IsDBNull(5) || ReadBool(reader, 5),
        ReceiptWidthMm = reader.IsDBNull(6) ? 80 : Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture),
        ReceiptMarginRightMm = reader.IsDBNull(7) ? 5 : Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
        ReceiptMarginLeftMm = reader.IsDBNull(8) ? 5 : Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
        ReceiptMarginTopMm = reader.IsDBNull(9) ? 0 : Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
        ReceiptHeaderText = ReadString(reader, 10),
        ReceiptFooterText = ReadString(reader, 11),
        LoyaltyEnabled = !reader.IsDBNull(12) && ReadBool(reader, 12),
        LoyaltyEarnPct = reader.IsDBNull(13) ? 0m : ReadDecimal(reader, 13),
        LoyaltyRedeemPct = reader.IsDBNull(14) ? 0m : ReadDecimal(reader, 14),
        LoyaltyMinPoints = reader.IsDBNull(15) ? 0m : ReadDecimal(reader, 15)
    };

    private async Task<PosSettings> ReadSettingsAsync(DbConnection connection, DbTransaction? transaction, string companyId)
    {
        await using var command = CreateCommand(connection, transaction,
            $"SELECT {SettingsColumns} FROM pos_settings WHERE company_id = @company");
        Add(command, "@company", companyId.Trim());
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        return await reader.ReadAsync().ConfigureAwait(false) ? ReadSettings(reader) : new PosSettings();
    }

    public async Task<PosSettings> GetSettingsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadSettingsAsync(connection, null, companyId).ConfigureAwait(false);
    }

    public async Task SaveSettingsAsync(string companyId, PosSettings settings, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(settings);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var exists = await CountAsync(connection, null,
            "SELECT COUNT(*) FROM pos_settings WHERE company_id = @company",
            ("@company", companyId.Trim())).ConfigureAwait(false) > 0;
        var values = new (string, object)[]
        {
            ("@allow", Bool(settings.AllowSessionless)),
            ("@terminal", (object?)NullIfBlank(settings.DefaultTerminalCode) ?? DBNull.Value),
            ("@warehouse", (object?)settings.DefaultWarehouseId ?? DBNull.Value),
            ("@held", settings.HeldBillsLimit), ("@window", settings.ReturnsWindowDays),
            ("@autoprint", Bool(settings.AutoPrintReceipt)), ("@width", settings.ReceiptWidthMm),
            ("@marginR", settings.ReceiptMarginRightMm), ("@marginL", settings.ReceiptMarginLeftMm),
            ("@marginT", settings.ReceiptMarginTopMm),
            ("@header", (object?)NullIfBlank(settings.ReceiptHeaderText) ?? DBNull.Value),
            ("@footer", (object?)NullIfBlank(settings.ReceiptFooterText) ?? DBNull.Value),
            ("@loyalty", Bool(settings.LoyaltyEnabled)), ("@earn", settings.LoyaltyEarnPct),
            ("@redeem", settings.LoyaltyRedeemPct), ("@minpoints", settings.LoyaltyMinPoints),
            ("@user", userId), ("@company", companyId.Trim())
        };
        if (exists)
            await ExecAsync(connection, null, $"""
                UPDATE pos_settings SET allow_sessionless = @allow, default_terminal_code = @terminal,
                    default_warehouse_id = @warehouse, held_bills_limit = @held, returns_window_days = @window,
                    auto_print_receipt = @autoprint, receipt_width_mm = @width,
                    receipt_margin_right_mm = @marginR, receipt_margin_left_mm = @marginL,
                    receipt_margin_top_mm = @marginT, receipt_header_text = @header, receipt_footer_text = @footer,
                    loyalty_enabled = @loyalty, loyalty_earn_pct = @earn, loyalty_redeem_pct = @redeem,
                    loyalty_min_points = @minpoints, updated_by = @user, updated_at = {NowExpr}
                WHERE company_id = @company
                """, values).ConfigureAwait(false);
        else
            await ExecAsync(connection, null, $"""
                INSERT INTO pos_settings
                    (company_id, allow_sessionless, default_terminal_code, default_warehouse_id, held_bills_limit,
                     returns_window_days, auto_print_receipt, receipt_width_mm, receipt_margin_right_mm,
                     receipt_margin_left_mm, receipt_margin_top_mm, receipt_header_text, receipt_footer_text,
                     loyalty_enabled, loyalty_earn_pct, loyalty_redeem_pct, loyalty_min_points, updated_by, updated_at)
                VALUES (@company, @allow, @terminal, @warehouse, @held, @window, @autoprint, @width,
                        @marginR, @marginL, @marginT, @header, @footer, @loyalty, @earn, @redeem, @minpoints, @user, {NowExpr})
                """, values).ConfigureAwait(false);
    }

    // ==================================================================
    // Products
    // ==================================================================

    public async Task<IReadOnlyList<PosProduct>> SearchProductsAsync(string companyId, string? term, int? warehouseId = null, int limit = 60, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (limit <= 0) limit = 60;
        if (limit > 500) limit = 500;
        var tokens = SrchTok.Tokens(term);
        var text = string.Join(" ", tokens);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var deleted = _provider == "PostgreSQL" ? "COALESCE(is_deleted, false) = false" : "COALESCE(is_deleted, 0) = 0";
        var activeStockBalance = _provider == "PostgreSQL" ? "sb.is_deleted = FALSE" : "COALESCE(sb.is_deleted, 0) = 0";

        static string SearchColumn(string column)
        {
            var expression = $"LOWER(COALESCE({column}, ''))";
            var alef = '\u0627';
            foreach (var variant in new[] { '\u0622', '\u0623', '\u0625', '\u0671' })
                expression = $"REPLACE({expression}, '{variant}', '{alef}')";
            expression = $"REPLACE({expression}, '\u0649', '\u064A')";
            for (var mark = '\u064B'; mark <= '\u065F'; mark++)
                expression = $"REPLACE({expression}, '{mark}', '')";
            expression = $"REPLACE(REPLACE({expression}, '\u0670', ''), '\u0640', '')";
            return expression;
        }

        var searchColumns = new[]
        {
            "code", "name", "pos_name", "short_name", "search_name",
            "alt_code", "old_code", "supplier_code", "customer_code",
            "manufacturer_code", "hs_code", "gtin", "sku_external",
            "group_code", "class_code", "sub_class", "brand", "model", "color",
            "size_spec", "grade", "class1", "class2", "class3", "class4", "class5",
            "product_line", "abc_class", "season", "item_type", "manufacturer",
            "brand_owner", "catalogue_ref", "origin_country", "tags"
        };
        // Every unit barcode matches a scan/search; the
        // product default unit is the card sales unit, else
        // its default unit, else the first unit. The cashier
        // can change the unit on the line.
        string BarcodePredicate(string op) => string.Join(" OR ",
            Enumerable.Range(1, 5).Select(i =>
                $"{SearchColumn($"unit{i}_barcode")} {op}"));
        var priorityUnit =
            "COALESCE(NULLIF(sales_unit, ''), NULLIF(default_unit, ''), "
            + string.Join(", ", Enumerable.Range(1, 5).Select(i =>
                $"NULLIF(unit{i}, '')"))
            + ", '')";
        // Multi-part search: every typed part must match some
        // column, in any order ("عما 160 30" finds the 160*30 item).
        var predicates = string.Join(" AND ", tokens.Select((_, i) =>
            "(" + string.Join(" OR ", searchColumns.Select(column =>
                $"{SearchColumn(column)} LIKE @like{i} ESCAPE '\\'"))
            + " OR " + BarcodePredicate($"LIKE @like{i} ESCAPE '\\'") + ")"));
        var exactColumns = new[]
        {
            "code", "alt_code", "old_code", "gtin", "sku_external"
        };
        var exactPredicates = string.Join(" OR ", exactColumns.Select(column => $"{SearchColumn(column)} = @term"))
            + " OR " + BarcodePredicate("= @term");
        var orderBy = text.Length == 0
            ? "code"
            : $"CASE WHEN ({exactPredicates}) THEN 0 ELSE 1 END, code";

        var sql = $"""
            SELECT item_id, code,
                   COALESCE(NULLIF(pos_name,''), NULLIF(name,''), code),
                   COALESCE(price_list, 0),
                   {priorityUnit},
                   COALESCE(tax_rate, 0), image_path,
                   COALESCE(has_batch, FALSE), COALESCE(has_serial, FALSE),
                   COALESCE((SELECT SUM(sb.available_qty) FROM item_stock_balances sb
                       WHERE sb.company_id = items.company_id AND sb.item_id = items.item_id
                         AND (@warehouse IS NULL OR sb.warehouse_id = @warehouse)
                         AND {activeStockBalance}), 0),
                   COALESCE((SELECT SUM(sb.reserved_qty) FROM item_stock_balances sb
                       WHERE sb.company_id = items.company_id AND sb.item_id = items.item_id
                         AND (@warehouse IS NULL OR sb.warehouse_id = @warehouse)
                         AND {activeStockBalance}), 0),
                   COALESCE(is_service, FALSE), group_code
            FROM items
            WHERE company_id = @company AND {deleted}
            """ + (text.Length == 0 ? string.Empty : $" AND ({predicates})") + $"""
            ORDER BY {orderBy}
            LIMIT {limit}
            """;
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        Add(command, "@warehouse", warehouseId.HasValue ? warehouseId.Value : DBNull.Value);
        if (text.Length > 0)
        {
            for (var i = 0; i < tokens.Count; i++)
                Add(command, $"@like{i}", $"%{SrchTok.EscapeLike(tokens[i])}%");
            Add(command, "@term", tokens.Count == 1 ? tokens[0] : text);
        }
        var result = new List<PosProduct>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new PosProduct
            {
                ItemId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Code = ReadString(reader, 1) ?? string.Empty,
                Name = ReadString(reader, 2) ?? string.Empty,
                Price = ReadDecimal(reader, 3),
                Unit = ReadString(reader, 4) ?? string.Empty,
                TaxRate = ReadDecimal(reader, 5),
                ImagePath = ReadString(reader, 6),
                HasBatch = ReadBoolValue(reader.GetValue(7)),
                HasSerial = ReadBoolValue(reader.GetValue(8)),
                OnHandQty = ReadDecimal(reader, 9),
                ReservedQty = ReadDecimal(reader, 10),
                IsService = ReadBoolValue(reader.GetValue(11)),
                GroupCode = ReadString(reader, 12)
            });
        return result;
    }

    // ==================================================================
    // Tenders
    // ==================================================================

    public async Task RecordTendersAsync(string companyId, IReadOnlyList<PosTender> tenders, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(tenders);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var tender in tenders)
                await InsertTenderAsync(connection, transaction, companyId, tender, userId).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    /// <summary>The one tender INSERT shape — InvRepo's posting
    /// transaction writes the identical columns so a tender recorded at
    /// posting and one recorded here are indistinguishable.</summary>
    internal static async Task InsertTenderAsync(DbConnection connection, DbTransaction transaction, string companyId, PosTender tender, string userId)
    {
        await using var command = CreateCommand(connection, transaction, """
            INSERT INTO pos_sale_tenders
                (id, company_id, session_id, doc_id, doc_no, doc_kind, tender_type,
                 amount, tendered_amount, change_amount, card_ref, payment_method_code,
                 gl_account_code, commission_amount, points_amount, created_by)
            VALUES (@id, @company, @session, @doc, @docno, @kind, @type,
                    @amount, @tendered, @change, @ref, @method, @gl, @commission, @points, @user)
            """);
        Add(command, "@id", (object)(tender.Id == Guid.Empty ? Guid.NewGuid().ToString("D") : tender.Id.ToString("D")));
        Add(command, "@company", companyId.Trim());
        Add(command, "@session", (object?)(tender.SessionId is Guid s ? s.ToString("D") : null) ?? DBNull.Value);
        Add(command, "@doc", tender.DocId);
        Add(command, "@docno", tender.DocNo ?? string.Empty);
        Add(command, "@kind", string.IsNullOrWhiteSpace(tender.DocKind) ? "POS" : tender.DocKind);
        Add(command, "@type", tender.TenderType);
        Add(command, "@amount", tender.Amount);
        Add(command, "@tendered", (object?)tender.TenderedAmount ?? DBNull.Value);
        Add(command, "@change", tender.ChangeAmount);
        Add(command, "@ref", (object?)NullIfBlank(tender.CardRef) ?? DBNull.Value);
        Add(command, "@method", (object?)NullIfBlank(tender.PaymentMethodCode) ?? DBNull.Value);
        Add(command, "@gl", (object?)NullIfBlank(tender.GlAccountCode) ?? DBNull.Value);
        Add(command, "@commission", tender.CommissionAmount);
        Add(command, "@points", tender.PointsAmount);
        Add(command, "@user", userId);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PosTender>> GetTendersForDocAsync(string companyId, long docId, string docKind, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, $"""
            SELECT id, session_id, doc_id, doc_no, doc_kind, tender_type, amount, tendered_amount, change_amount, card_ref, payment_method_code, gl_account_code, commission_amount, points_amount
            FROM pos_sale_tenders
            WHERE company_id = @company AND doc_id = @doc AND doc_kind = @kind AND {NotDeleted}
            ORDER BY created_at, tender_type
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@doc", docId);
        Add(command, "@kind", docKind);
        var result = new List<PosTender>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadTender(reader));
        return result;
    }

    public async Task<IReadOnlyList<PosTender>> GetTendersForSessionAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadSessionTendersAsync(connection, null, companyId, sessionId).ConfigureAwait(false);
    }

    private async Task<List<PosTender>> ReadSessionTendersAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid sessionId)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT id, session_id, doc_id, doc_no, doc_kind, tender_type, amount, tendered_amount, change_amount, card_ref, payment_method_code, gl_account_code, commission_amount, points_amount
            FROM pos_sale_tenders
            WHERE company_id = @company AND session_id = @session AND {NotDeleted}
            ORDER BY created_at, tender_type
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@session", FormatGuid(sessionId));
        var result = new List<PosTender>();
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false)) result.Add(ReadTender(reader));
        return result;
    }

    // ==================================================================
    // Held bills
    // ==================================================================

    public async Task<PosHeldBill> HoldBillAsync(string companyId, PosHeldBill bill, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(bill);
        if (bill.Lines.Count == 0) throw new AppError(ErrorCodes.PosHeldBillStateInvalid, "A held bill needs at least one line.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // L4 held-bill cap, inside the hold transaction so two
            // tills cannot race past it. Scope matches the recall
            // surface: the session's held bills when a session is
            // attached, else the cashier's session-less holds.
            var settings = await ReadSettingsAsync(connection, transaction, companyId).ConfigureAwait(false);
            if (settings.HeldBillsLimit >= 0)
            {
                var heldCount = bill.SessionId is Guid heldSession
                    ? await CountAsync(connection, transaction,
                        $"SELECT COUNT(*) FROM pos_held_bills WHERE company_id = @company AND session_id = @session AND status = 'Held' AND {NotDeleted}",
                        ("@company", companyId.Trim()), ("@session", FormatGuid(heldSession))).ConfigureAwait(false)
                    : await CountAsync(connection, transaction,
                        $"SELECT COUNT(*) FROM pos_held_bills WHERE company_id = @company AND session_id IS NULL AND cashier = @cashier AND status = 'Held' AND {NotDeleted}",
                        ("@company", companyId.Trim()), ("@cashier", bill.Cashier ?? string.Empty)).ConfigureAwait(false);
                if (heldCount >= settings.HeldBillsLimit)
                    throw new AppError(ErrorCodes.PosHeldBillLimitReached,
                        $"The held-bills limit of {settings.HeldBillsLimit} has been reached; recall or cancel a held bill before holding another.",
                        settings.HeldBillsLimit.ToString(CultureInfo.InvariantCulture));
            }
            var year = AppClock.Today.Year;
            var count = await CountAsync(connection, transaction,
                "SELECT COUNT(*) FROM pos_held_bills WHERE company_id = @company AND held_no LIKE @pattern",
                ("@company", companyId.Trim()), ("@pattern", $"HLD-{year}-%")).ConfigureAwait(false);
            bill.HeldNo = $"HLD-{year}-{(count + 1).ToString("D4", CultureInfo.InvariantCulture)}";
            bill.Status = PosHeldStatuses.Held;
            await ExecAsync(connection, transaction, """
                INSERT INTO pos_held_bills
                    (id, company_id, session_id, held_no, cashier, party_id, party_code, party_name,
                     currency_code, bill_discount, notes, status, created_by)
                VALUES (@id, @company, @session, @no, @cashier, @party, @pcode, @pname,
                        @currency, @discount, @notes, 'Held', @user)
                """,
                ("@id", (object)FormatGuid(bill.Id)), ("@company", companyId.Trim()),
                ("@session", (object?)(bill.SessionId is Guid s ? FormatGuid(s) : null) ?? DBNull.Value),
                ("@no", bill.HeldNo), ("@cashier", bill.Cashier ?? string.Empty),
                ("@party", (object?)bill.PartyId ?? DBNull.Value),
                ("@pcode", (object?)NullIfBlank(bill.PartyCode) ?? DBNull.Value),
                ("@pname", (object?)NullIfBlank(bill.PartyName) ?? DBNull.Value),
                ("@currency", CoCur.ResolveOrCompany(connection, transaction, _provider, companyId, bill.CurrencyCode)),
                ("@discount", bill.BillDiscount), ("@notes", (object?)NullIfBlank(bill.Notes) ?? DBNull.Value),
                ("@user", userId)).ConfigureAwait(false);
            var lineNo = 0;
            foreach (var line in bill.Lines)
            {
                line.LineNo = ++lineNo;
                await ExecAsync(connection, transaction, """
                    INSERT INTO pos_held_bill_lines
                        (id, held_id, line_no, item_id, item_code, description, unit,
                         qty, unit_price, discount_pct, tax_rate, warehouse_id)
                    VALUES (@id, @held, @no, @mid, @mcode, @desc, @unit, @qty, @price, @disc, @tax, @wh)
                    """,
                    ("@id", (object)Guid.NewGuid().ToString("D")), ("@held", FormatGuid(bill.Id)),
                    ("@no", line.LineNo), ("@mid", (object?)line.ItemId ?? DBNull.Value),
                    ("@mcode", (object?)NullIfBlank(line.ItemCode) ?? DBNull.Value),
                    ("@desc", line.Description ?? string.Empty), ("@unit", (object?)NullIfBlank(line.Unit) ?? DBNull.Value),
                    ("@qty", line.Qty), ("@price", line.UnitPrice), ("@disc", line.DiscountPct),
                    ("@tax", line.TaxRate), ("@wh", (object?)line.WarehouseId ?? DBNull.Value)).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return bill;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<IReadOnlyList<PosHeldBill>> GetHeldBillsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, $"""
            SELECT id FROM pos_held_bills
            WHERE company_id = @company AND status = 'Held' AND {NotDeleted}
            ORDER BY created_at
            """);
        Add(command, "@company", companyId.Trim());
        var ids = new List<Guid>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) ids.Add(ReadGuid(reader, 0));
        var result = new List<PosHeldBill>();
        foreach (var id in ids)
        {
            var bill = await GetHeldBillAsync(companyId, id, cancellationToken).ConfigureAwait(false);
            if (bill is not null) result.Add(bill);
        }
        return result;
    }

    public async Task<PosHeldBill?> GetHeldBillAsync(string companyId, Guid heldId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        PosHeldBill? bill;
        await using (var command = CreateCommand(connection, null, $"""
            SELECT id, session_id, held_no, cashier, party_id, party_code, party_name,
                   currency_code, bill_discount, notes, status, CAST(created_at AS TEXT)
            FROM pos_held_bills WHERE company_id = @company AND id = @id AND {NotDeleted}
            """))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(heldId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
            bill = new PosHeldBill
            {
                Id = ReadGuid(reader, 0), SessionId = ReadGuidOrNull(reader, 1),
                HeldNo = ReadString(reader, 2) ?? string.Empty, Cashier = ReadString(reader, 3) ?? string.Empty,
                PartyId = reader.IsDBNull(4) ? null : Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture),
                PartyCode = ReadString(reader, 5), PartyName = ReadString(reader, 6),
                CurrencyCode = ReadString(reader, 7) ?? string.Empty, BillDiscount = ReadDecimal(reader, 8),
                Notes = ReadString(reader, 9), Status = ReadString(reader, 10) ?? PosHeldStatuses.Held,
                CreatedAt = ReadString(reader, 11)
            };
        }
        await using (var command = CreateCommand(connection, null, """
            SELECT line_no, item_id, item_code, description, unit, qty, unit_price, discount_pct, tax_rate, warehouse_id
            FROM pos_held_bill_lines WHERE held_id = @held ORDER BY line_no
            """))
        {
            Add(command, "@held", FormatGuid(heldId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                bill.Lines.Add(new PosHeldLine
                {
                    LineNo = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    ItemId = reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    ItemCode = ReadString(reader, 2), Description = ReadString(reader, 3) ?? string.Empty,
                    Unit = ReadString(reader, 4), Qty = ReadDecimal(reader, 5), UnitPrice = ReadDecimal(reader, 6),
                    DiscountPct = ReadDecimal(reader, 7), TaxRate = ReadDecimal(reader, 8),
                    WarehouseId = reader.IsDBNull(9) ? null : Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture)
                });
        }
        return bill;
    }

    public async Task<PosHeldBill> RecallHeldBillAsync(string companyId, Guid heldId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var bill = await GetHeldBillAsync(companyId, heldId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.PosHeldBillNotFound, "The held bill was not found for this company.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, $"""
            UPDATE pos_held_bills SET status = 'Recalled', updated_by = @user, updated_at = {NowExpr}
            WHERE company_id = @company AND id = @id AND status = 'Held' AND {NotDeleted}
            """);
        Add(command, "@user", userId);
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(heldId));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new AppError(ErrorCodes.PosHeldBillStateInvalid,
                $"Held bill '{bill.HeldNo}' is '{bill.Status}' and cannot be recalled again.", bill.HeldNo);
        bill.Status = PosHeldStatuses.Recalled;
        return bill;
    }

    public async Task CancelHeldBillAsync(string companyId, Guid heldId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, $"""
            UPDATE pos_held_bills SET status = 'Cancelled', updated_by = @user, updated_at = {NowExpr}
            WHERE company_id = @company AND id = @id AND status = 'Held' AND {NotDeleted}
            """);
        Add(command, "@user", userId);
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(heldId));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new AppError(ErrorCodes.PosHeldBillStateInvalid, "Only a held bill can be cancelled.");
    }

    // ==================================================================
    // Returns / Z
    // ==================================================================

    public async Task<PosOriginalBill?> GetOriginalBillAsync(string companyId, string docNo, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(docNo)) return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        PosOriginalBill? bill;
        await using (var command = CreateCommand(connection, null, $"""
            SELECT doc_id, doc_no, doc_date, party_id, party_code, party_name, currency_code, exchange_rate,
                   discount_amount, extra_amount, grand_total, paid_amount, pos_session_id, COALESCE(tax_program_code, '')
            FROM sales_documents
            WHERE company_id = @company AND doc_kind = 'POS' AND doc_no = @no
              AND status = 'Posted' AND {NotDeletedInt}
            """))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@no", docNo.Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
            bill = new PosOriginalBill
            {
                DocId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                DocNo = ReadString(reader, 1) ?? string.Empty,
                DocDate = ReadString(reader, 2) ?? string.Empty,
                PartyId = reader.IsDBNull(3) ? null : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                PartyCode = ReadString(reader, 4), PartyName = ReadString(reader, 5),
                CurrencyCode = ReadString(reader, 6) ?? string.Empty,
                ExchangeRate = reader.IsDBNull(7) ? 1m : ReadDecimal(reader, 7),
                DiscountAmount = ReadDecimal(reader, 8), ExtraAmount = ReadDecimal(reader, 9),
                GrandTotal = ReadDecimal(reader, 10), PaidAmount = ReadDecimal(reader, 11),
                SessionId = ReadGuidOrNull(reader, 12),
                TaxProgramCode = ReadString(reader, 13) ?? string.Empty
            };
        }
        // L4 returns window: a bill older than the configured
        // window cannot be returned against (0 = no limit). Posting
        // re-checks inside its transaction, so this early refusal
        // and the posting guard can never disagree.
        var settings = await ReadSettingsAsync(connection, null, companyId).ConfigureAwait(false);
        if (settings.ReturnsWindowDays > 0 &&
            DateTime.TryParse(bill.DocDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var docDate) &&
            (AppClock.Today - docDate.Date).Days > settings.ReturnsWindowDays)
            throw new AppError(ErrorCodes.PosReturnWindowExpired,
                $"Bill {bill.DocNo} is outside the {settings.ReturnsWindowDays}-day POS returns window.",
                bill.DocNo, settings.ReturnsWindowDays.ToString(CultureInfo.InvariantCulture));
        // Already-returned quantities: posted SRT documents whose
        // original is this bill; their lines keep the ORIGINAL line
        // numbers (PosPosting builds them that way), so a per-line_no
        // sum is the returned quantity in the original line's unit.
        var returned = new Dictionary<int, decimal>();
        await using (var command = CreateCommand(connection, null, $"""
            SELECT l.line_no, COALESCE(SUM(l.qty), 0)
            FROM sales_document_lines l
            JOIN sales_documents d ON d.doc_id = l.doc_id
            WHERE d.company_id = @company AND d.doc_kind = 'SRT' AND d.original_doc_id = @orig
              AND d.status = 'Posted' AND d.{NotDeletedInt}
            GROUP BY l.line_no
            """))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@orig", bill.DocId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                returned[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] = ReadDecimal(reader, 1);
        }
        await using (var command = CreateCommand(connection, null, """
            SELECT line_no, item_id, item_code, description, unit, qty, unit_price, discount_pct, tax_rate, warehouse_id, tax_calculation_mode, COALESCE(tax_code, '')
            FROM sales_document_lines WHERE doc_id = @doc ORDER BY line_no
            """))
        {
            Add(command, "@doc", bill.DocId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var lineNo = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
                bill.Lines.Add(new PosReturnableLine(
                    lineNo,
                    reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    ReadString(reader, 2) ?? string.Empty, ReadString(reader, 3) ?? string.Empty,
                    ReadString(reader, 4), ReadDecimal(reader, 5), ReadDecimal(reader, 6),
                    ReadDecimal(reader, 7), ReadDecimal(reader, 8),
                    reader.IsDBNull(9) ? null : Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
                    returned.GetValueOrDefault(lineNo))
                {
                    TaxCalculationMode = ReadString(reader, 10) ?? "Exclusive",
                    TaxCode = ReadString(reader, 11) ?? string.Empty
                });
            }
        }
        return bill;
    }

    public async Task<PosZReport> GetZReportAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await BuildZReportAsync(connection, null, companyId, sessionId).ConfigureAwait(false);
    }

    public async Task<PosZReport> GetXReportAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        // X is a pure snapshot: the same build as Z, no state change.
        // BuildZReportAsync stamps kind X while the session is open
        // and Z once closed, so an X read can never close anything.
        return await GetZReportAsync(companyId, sessionId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<PosCashDenomination>> ReadDenominationsAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid sessionId)
    {
        var rows = new List<PosCashDenomination>();
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT denomination_value, quantity FROM pos_session_denominations
            WHERE company_id = @company AND session_id = @session AND {NotDeleted}
            ORDER BY denomination_value DESC
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@session", FormatGuid(sessionId));
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
            rows.Add(new PosCashDenomination
            {
                DenominationValue = ReadDecimal(reader, 0),
                Quantity = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture)
            });
        return rows;
    }

    public async Task<IReadOnlyList<decimal>> GetDenominationTemplateAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var values = new List<decimal>();
        await using (var command = CreateCommand(connection, null, $"""
            SELECT DISTINCT d.denomination_value
            FROM pos_session_denominations d
            JOIN pos_sessions s ON s.id = d.session_id AND s.company_id = d.company_id
            WHERE d.company_id = @company AND s.terminal_code = @terminal AND s.status = 'Closed'
              AND d.{NotDeleted}
            ORDER BY d.denomination_value DESC
            """))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@terminal", (terminalCode ?? string.Empty).Trim());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                values.Add(ReadDecimal(reader, 0));
        }
        return values.Count > 0 ? values : PosCashCountMath.DefaultDenominations;
    }

    // ==================================================================
    // Payment methods / terminal tasks / touch (migrations 136-137)
    // ==================================================================

    public async Task<IReadOnlyList<PosPaymentMethod>> GetPosPaymentMethodsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadPosPaymentMethodsAsync(connection, null, companyId).ConfigureAwait(false);
    }

    internal async Task<List<PosPaymentMethod>> ReadPosPaymentMethodsAsync(DbConnection connection, DbTransaction? transaction, string companyId)
    {
        // Company rows override the global defaults by code (the
        // payment_methods company_id '' = global shape).
        var byCode = new Dictionary<string, PosPaymentMethod>(StringComparer.OrdinalIgnoreCase);
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT code, name_en, name_ar, kind, gl_account_code, settlement_bank_code,
                   commission_pct, commission_cap, commission_account_code, requires_reference, commission_fixed,
                   shortcut, pos_sort_order, company_id
            FROM payment_methods
            WHERE (company_id = '' OR company_id = @company) AND is_pos_enabled = {BoolTrue}
              AND COALESCE(is_active, {BoolTrue}) = {BoolTrue} AND {NotDeleted}
            ORDER BY CASE WHEN company_id = '' THEN 0 ELSE 1 END, pos_sort_order, code
            """);
        Add(command, "@company", companyId.Trim());
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            var method = new PosPaymentMethod
            {
                Code = ReadString(reader, 0) ?? string.Empty,
                NameEn = ReadString(reader, 1) ?? string.Empty,
                NameAr = ReadString(reader, 2),
                Kind = ReadString(reader, 3) ?? "Other",
                GlAccountCode = ReadString(reader, 4),
                SettlementBankCode = ReadString(reader, 5),
                CommissionPct = reader.IsDBNull(6) ? 0m : ReadDecimal(reader, 6),
                CommissionCap = reader.IsDBNull(7) ? 0m : ReadDecimal(reader, 7),
                CommissionAccountCode = ReadString(reader, 8),
                RequiresReference = !reader.IsDBNull(9) && ReadBool(reader, 9),
                CommissionFixed = reader.IsDBNull(10) ? 0m : ReadDecimal(reader, 10),
                Shortcut = ReadString(reader, 11),
                SortOrder = reader.IsDBNull(12) ? 0 : Convert.ToInt32(reader.GetValue(12), CultureInfo.InvariantCulture)
            };
            if (method.Code.Length > 0) byCode[method.Code] = method;
        }
        return byCode.Values.OrderBy(m => m.SortOrder).ThenBy(m => m.Code, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<PosTerminalTask> DefaultTerminalTasks(string terminalCode) => new()
    {
        new() { TerminalCode = terminalCode, OperationKey = PosTaskOperations.Products, SortOrder = 10 },
        new() { TerminalCode = terminalCode, OperationKey = PosTaskOperations.Session, SortOrder = 20 },
        new() { TerminalCode = terminalCode, OperationKey = PosTaskOperations.HoldBill, SortOrder = 30 },
        new() { TerminalCode = terminalCode, OperationKey = PosTaskOperations.RecallHeld, SortOrder = 40 },
        new() { TerminalCode = terminalCode, OperationKey = PosTaskOperations.PosReturn, SortOrder = 50 },
        new() { TerminalCode = terminalCode, OperationKey = PosTaskOperations.ClearSale, SortOrder = 60 },
        new() { TerminalCode = terminalCode, OperationKey = PosTaskOperations.Checkout, SortOrder = 70 }
    };

    public async Task<IReadOnlyList<PosTerminalTask>> GetTerminalTasksAsync(string companyId, string terminalCode, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(terminalCode)) throw new AppError(ErrorCodes.PosTerminalTaskInvalid, "A terminal code is required for POS tasks.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = await ReadTerminalTasksAsync(connection, transaction, companyId, terminalCode.Trim()).ConfigureAwait(false);
            if (existing.Count == 0)
            {
                foreach (var task in DefaultTerminalTasks(terminalCode.Trim()))
                    await InsertTerminalTaskAsync(connection, transaction, companyId, task, userId).ConfigureAwait(false);
                existing = DefaultTerminalTasks(terminalCode.Trim());
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return existing;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    private async Task<List<PosTerminalTask>> ReadTerminalTasksAsync(DbConnection connection, DbTransaction? transaction, string companyId, string terminalCode)
    {
        var rows = new List<PosTerminalTask>();
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT terminal_code, operation_key, shortcut, group_key, colour, sort_order, is_visible
            FROM pos_terminal_tasks
            WHERE company_id = @company AND terminal_code = @terminal AND {NotDeleted}
            ORDER BY sort_order, operation_key
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@terminal", terminalCode);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
            rows.Add(new PosTerminalTask
            {
                TerminalCode = ReadString(reader, 0) ?? terminalCode,
                OperationKey = ReadString(reader, 1) ?? string.Empty,
                Shortcut = ReadString(reader, 2),
                GroupKey = ReadString(reader, 3),
                Colour = ReadString(reader, 4),
                SortOrder = reader.IsDBNull(5) ? 0 : Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
                IsVisible = reader.IsDBNull(6) || ReadBool(reader, 6)
            });
        return rows;
    }

    private async Task InsertTerminalTaskAsync(DbConnection connection, DbTransaction transaction, string companyId, PosTerminalTask task, string userId)
    {
        await ExecAsync(connection, transaction, """
            INSERT INTO pos_terminal_tasks
                (id, company_id, terminal_code, operation_key, shortcut, group_key, colour, sort_order, is_visible, created_by)
            VALUES (@id, @company, @terminal, @op, @shortcut, @group, @colour, @sort, @visible, @user)
            """,
            ("@id", (object)FormatGuid(Guid.NewGuid())), ("@company", companyId.Trim()),
            ("@terminal", task.TerminalCode), ("@op", task.OperationKey),
            ("@shortcut", (object?)NullIfBlank(task.Shortcut) ?? DBNull.Value),
            ("@group", (object?)NullIfBlank(task.GroupKey) ?? DBNull.Value),
            ("@colour", (object?)NullIfBlank(task.Colour) ?? DBNull.Value),
            ("@sort", task.SortOrder), ("@visible", Bool(task.IsVisible)), ("@user", userId)).ConfigureAwait(false);
    }

    public async Task SaveTerminalTasksAsync(string companyId, string terminalCode, IReadOnlyList<PosTerminalTask> tasks, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(tasks);
        if (string.IsNullOrWhiteSpace(terminalCode)) throw new AppError(ErrorCodes.PosTerminalTaskInvalid, "A terminal code is required for POS tasks.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            if (!PosTaskOperations.All.Contains(task.OperationKey, StringComparer.OrdinalIgnoreCase))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, $"POS task operation '{task.OperationKey}' is not implemented by the POS window.", task.OperationKey);
            if (!seen.Add(task.OperationKey))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, $"POS task operation '{task.OperationKey}' appears twice for this terminal.", task.OperationKey);
        }
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ExecAsync(connection, transaction,
                "DELETE FROM pos_terminal_tasks WHERE company_id = @company AND terminal_code = @terminal",
                ("@company", companyId.Trim()), ("@terminal", terminalCode.Trim())).ConfigureAwait(false);
            foreach (var task in tasks.OrderBy(t => t.SortOrder).ThenBy(t => t.OperationKey, StringComparer.OrdinalIgnoreCase))
            {
                task.TerminalCode = terminalCode.Trim();
                await InsertTerminalTaskAsync(connection, transaction, companyId, task, userId).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<PosTerminalTouch> GetTerminalTouchAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var touch = new PosTerminalTouch { TerminalCode = (terminalCode ?? string.Empty).Trim() };
        if (touch.TerminalCode.Length == 0) return touch;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, $"""
            SELECT product_button_width, product_button_height, show_product_images, show_product_stock,
                   touch_enabled, show_item_groups, show_customer_field, show_rep_field, show_discount_field
            FROM pos_terminal_touch WHERE company_id = @company AND terminal_code = @terminal AND {NotDeleted}
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@terminal", touch.TerminalCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return touch;
        touch.ProductButtonWidth = reader.IsDBNull(0) ? 140 : Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
        touch.ProductButtonHeight = reader.IsDBNull(1) ? 96 : Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
        touch.ShowProductImages = reader.IsDBNull(2) || ReadBool(reader, 2);
        touch.ShowProductStock = reader.IsDBNull(3) || ReadBool(reader, 3);
        touch.TouchEnabled = reader.IsDBNull(4) || ReadBool(reader, 4);
        touch.ShowItemGroups = !reader.IsDBNull(5) && ReadBool(reader, 5);
        touch.ShowCustomerField = reader.IsDBNull(6) || ReadBool(reader, 6);
        touch.ShowRepField = reader.IsDBNull(7) || ReadBool(reader, 7);
        touch.ShowDiscountField = reader.IsDBNull(8) || ReadBool(reader, 8);
        return touch;
    }

    public async Task SaveTerminalTouchAsync(string companyId, PosTerminalTouch touch, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(touch);
        if (string.IsNullOrWhiteSpace(touch.TerminalCode)) throw new AppError(ErrorCodes.PosTerminalTaskInvalid, "A terminal code is required for POS touch settings.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var exists = await CountAsync(connection, null,
            "SELECT COUNT(*) FROM pos_terminal_touch WHERE company_id = @company AND terminal_code = @terminal",
            ("@company", companyId.Trim()), ("@terminal", touch.TerminalCode.Trim())).ConfigureAwait(false) > 0;
        if (exists)
            await ExecAsync(connection, null, $"""
                UPDATE pos_terminal_touch SET product_button_width = @w, product_button_height = @h,
                    show_product_images = @images, show_product_stock = @stock,
                    touch_enabled = @touchEnabled, show_item_groups = @groups,
                    show_customer_field = @showCustomer, show_rep_field = @showRep,
                    show_discount_field = @showDiscount,
                    updated_by = @user, updated_at = {NowExpr}
                WHERE company_id = @company AND terminal_code = @terminal
                """,
                ("@w", touch.ProductButtonWidth), ("@h", touch.ProductButtonHeight),
                ("@images", Bool(touch.ShowProductImages)), ("@stock", Bool(touch.ShowProductStock)),
                ("@touchEnabled", Bool(touch.TouchEnabled)), ("@groups", Bool(touch.ShowItemGroups)),
                ("@showCustomer", Bool(touch.ShowCustomerField)), ("@showRep", Bool(touch.ShowRepField)),
                ("@showDiscount", Bool(touch.ShowDiscountField)),
                ("@user", userId), ("@company", companyId.Trim()), ("@terminal", touch.TerminalCode.Trim())).ConfigureAwait(false);
        else
            await ExecAsync(connection, null, $"""
                INSERT INTO pos_terminal_touch
                    (id, company_id, terminal_code, product_button_width, product_button_height,
                     show_product_images, show_product_stock, touch_enabled, show_item_groups,
                     show_customer_field, show_rep_field, show_discount_field,
                     created_by, updated_by, updated_at)
                VALUES (@id, @company, @terminal, @w, @h, @images, @stock, @touchEnabled, @groups,
                        @showCustomer, @showRep, @showDiscount, @user, @user, {NowExpr})
                """,
                ("@id", (object)FormatGuid(Guid.NewGuid())), ("@company", companyId.Trim()),
                ("@terminal", touch.TerminalCode.Trim()), ("@w", touch.ProductButtonWidth),
                ("@h", touch.ProductButtonHeight), ("@images", Bool(touch.ShowProductImages)),
                ("@stock", Bool(touch.ShowProductStock)),
                ("@touchEnabled", Bool(touch.TouchEnabled)), ("@groups", Bool(touch.ShowItemGroups)),
                ("@showCustomer", Bool(touch.ShowCustomerField)), ("@showRep", Bool(touch.ShowRepField)),
                ("@showDiscount", Bool(touch.ShowDiscountField)),
                ("@user", userId)).ConfigureAwait(false);
    }

    private async Task<PosZReport> BuildZReportAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid sessionId)
    {
        var session = await GetSessionInTxAsync(connection, transaction, companyId, sessionId).ConfigureAwait(false);
        var z = new PosZReport
        {
            SessionId = sessionId, SessionNo = session.SessionNo,
            TerminalCode = session.TerminalCode, Cashier = session.Cashier,
            Status = session.Status, OpeningCash = session.OpeningCash,
            CountedCash = session.CountedCash, JournalRef = session.JournalRef
        };
        await using (var command = CreateCommand(connection, transaction, $"""
            SELECT doc_kind, COUNT(*), COALESCE(SUM(grand_total), 0), COALESCE(SUM(tax_amount), 0), COALESCE(SUM(discount_amount), 0)
            FROM sales_documents
            WHERE company_id = @company AND pos_session_id = @session AND status = 'Posted' AND {NotDeletedInt}
              AND doc_kind IN ('POS', 'SRT')
            GROUP BY doc_kind
            """))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@session", FormatGuid(sessionId));
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                var kind = ReadString(reader, 0);
                if (kind == "POS")
                {
                    z.SalesCount = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                    z.SalesTotal = ReadDecimal(reader, 2);
                    z.TaxTotal += ReadDecimal(reader, 3);
                    z.DiscountTotal += ReadDecimal(reader, 4);
                }
                else if (kind == "SRT")
                {
                    z.ReturnsCount = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                    z.ReturnsTotal = ReadDecimal(reader, 2);
                    z.TaxTotal -= ReadDecimal(reader, 3);
                    z.DiscountTotal -= ReadDecimal(reader, 4);
                }
            }
        }
        var tenders = await ReadSessionTendersAsync(connection, transaction, companyId, sessionId).ConfigureAwait(false);
        z.CashTendered = tenders.Where(t => t.DocKind == "POS" && t.TenderType == PosTenderTypes.Cash).Sum(t => t.Amount);
        z.CardTendered = tenders.Where(t => t.DocKind == "POS" && t.TenderType == PosTenderTypes.Card).Sum(t => t.Amount);
        z.OnAccountTendered = tenders.Where(t => t.DocKind == "POS" && t.TenderType == PosTenderTypes.OnAccount).Sum(t => t.Amount);
        z.CashRefunded = -tenders.Where(t => t.DocKind == "SRT" && t.TenderType == PosTenderTypes.Cash).Sum(t => t.Amount);
        z.CardRefunded = -tenders.Where(t => t.DocKind == "SRT" && t.TenderType == PosTenderTypes.Card).Sum(t => t.Amount);
        z.PointsTendered = tenders.Where(t => t.DocKind == "POS" && t.TenderType == PosTenderTypes.Points).Sum(t => t.Amount);
        z.PointsRefunded = -tenders.Where(t => t.DocKind == "SRT" && t.TenderType == PosTenderTypes.Points).Sum(t => t.Amount);
        z.CommissionTotal = tenders.Sum(t => t.CommissionAmount);
        z.MethodTotals = tenders
            .GroupBy(t => (Code: string.IsNullOrWhiteSpace(t.PaymentMethodCode) ? t.TenderType : t.PaymentMethodCode!.Trim(), t.TenderType))
            .Select(g => new PosMethodTotal
            {
                PaymentMethodCode = g.Key.Code,
                TenderType = g.Key.TenderType,
                SalesAmount = g.Where(t => t.DocKind == "POS").Sum(t => t.Amount),
                RefundAmount = -g.Where(t => t.DocKind == "SRT").Sum(t => t.Amount),
                CommissionAmount = g.Sum(t => t.CommissionAmount)
            })
            .OrderBy(m => m.PaymentMethodCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Loyalty movements booked by this session's documents
        // (migration 136 entry kinds; manual LoyaltyWin entries carry
        // no POS source document and never appear here).
        await using (var command = CreateCommand(connection, transaction, """
            SELECT COALESCE(SUM(CASE WHEN e.entry_kind = 'PosEarn' THEN e.points ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN e.entry_kind = 'PosRedeem' THEN -e.points ELSE 0 END), 0)
            FROM loyalty_entries e
            JOIN sales_documents d ON d.doc_id = e.source_doc_id
            WHERE e.company_id = @company AND d.company_id = @company AND d.pos_session_id = @session
              AND e.entry_kind IN ('PosEarn', 'PosRedeem')
            """))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@session", FormatGuid(sessionId));
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            if (await reader.ReadAsync().ConfigureAwait(false))
            {
                z.LoyaltyEarned = ReadDecimal(reader, 0);
                z.LoyaltyRedeemed = ReadDecimal(reader, 1);
            }
        }
        z.Denominations = await ReadDenominationsAsync(connection, transaction, companyId, sessionId).ConfigureAwait(false);
        z.ReportKind = string.Equals(session.Status, PosSessionStatuses.Closed, StringComparison.Ordinal)
            ? PosReportKinds.Z : PosReportKinds.X;
        // Paid-outs (migration 104): cash that left the drawer for
        // till expenses reduces the expectation exactly like a refund.
        var expenses = await ReadSessionExpensesAsync(connection, transaction, companyId, sessionId).ConfigureAwait(false);
        z.PaidOutsCount = expenses.Count(e => e.MovementKind == PosDrawerMovementKinds.Out);
        z.PaidOutsTotal = expenses.Where(e => e.MovementKind == PosDrawerMovementKinds.Out).Sum(e => e.Amount);
        z.PaidInsCount = expenses.Count(e => e.MovementKind == PosDrawerMovementKinds.In);
        z.PaidInsTotal = expenses.Where(e => e.MovementKind == PosDrawerMovementKinds.In).Sum(e => e.Amount);
        z.ExpectedCash = PosTenderMath.ExpectedCash(session.OpeningCash, tenders, z.PaidOutsTotal, z.PaidInsTotal);
        z.Variance = session.CountedCash is decimal counted ? counted - z.ExpectedCash : null;
        return z;
    }

    private async Task<PosSession> GetSessionInTxAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid sessionId)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT {SessionColumns(connection, transaction)}
            FROM pos_sessions WHERE company_id = @company AND id = @id AND {NotDeleted}
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(sessionId));
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "The POS session was not found for this company.");
        return ReadSession(reader);
    }

    // ==================================================================
    // Session paid-outs (migration 104)
    // ==================================================================

    public Task<PosSessionExpense> RecordSessionExpenseAsync(string companyId, Guid sessionId, decimal amount, string reason, string? referenceNo, string userId, CancellationToken cancellationToken = default)
        => RecordSessionDrawerMovementAsync(companyId, sessionId, PosDrawerMovementKinds.Out, amount, reason, referenceNo, userId, cancellationToken);

    public async Task<PosSessionExpense> RecordSessionDrawerMovementAsync(string companyId, Guid sessionId, string movementKind, decimal amount, string reason, string? referenceNo, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var kind = (movementKind ?? string.Empty).Trim().ToUpperInvariant();
        if (!PosDrawerMovementKinds.IsValid(kind))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, $"Unknown drawer movement kind '{movementKind}'.", movementKind ?? string.Empty);
        if (amount <= 0) throw new AppError(ErrorCodes.PosSessionStateInvalid, "A drawer movement amount must be positive.");
        if (string.IsNullOrWhiteSpace(reason)) throw new AppError(ErrorCodes.PosSessionStateInvalid, "A drawer movement needs a reason.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string status, sessionCurrency, terminalCode;
            await using (var sessionCmd = CreateCommand(connection, transaction,
                $"SELECT status, COALESCE(currency_code, ''), COALESCE(terminal_code, '') FROM pos_sessions WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(sessionCmd, "@company", companyId.Trim());
                Add(sessionCmd, "@id", FormatGuid(sessionId));
                await using var sessionReader = await sessionCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await sessionReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new AppError(ErrorCodes.PosSessionStateInvalid, "The POS session was not found for this company.");
                status = ReadString(sessionReader, 0) ?? string.Empty;
                sessionCurrency = ReadString(sessionReader, 1) ?? string.Empty;
                terminalCode = ReadString(sessionReader, 2) ?? string.Empty;
            }
            if (!string.Equals(status, PosSessionStatuses.Open, StringComparison.Ordinal))
                throw new AppError(ErrorCodes.PosSessionStateInvalid, "Drawer movements can only be recorded against an open session.", status);
            var year = AppClock.Today.Year;
            var prefix = kind == PosDrawerMovementKinds.In ? "PIN" : "EXP";
            var count = await CountAsync(connection, transaction,
                "SELECT COUNT(*) FROM pos_session_expenses WHERE company_id = @company AND expense_no LIKE @pattern",
                ("@company", companyId.Trim()), ("@pattern", $"{prefix}-{year}-%")).ConfigureAwait(false);
            var expense = new PosSessionExpense
            {
                SessionId = sessionId,
                ExpenseNo = $"{prefix}-{year}-{(count + 1).ToString("D4", CultureInfo.InvariantCulture)}",
                MovementKind = kind,
                Amount = amount,
                Reason = reason.Trim(),
                ReferenceNo = NullIfBlank(referenceNo),
                CreatedBy = userId
            };
            await ExecAsync(connection, transaction, """
                INSERT INTO pos_session_expenses
                    (id, company_id, session_id, expense_no, movement_kind, amount, reason, reference_no, created_by)
                VALUES (@id, @company, @session, @no, @kind, @amount, @reason, @ref, @user)
                """,
                ("@id", (object)FormatGuid(expense.Id)), ("@company", companyId.Trim()),
                ("@session", FormatGuid(sessionId)), ("@no", expense.ExpenseNo), ("@kind", kind),
                ("@amount", expense.Amount), ("@reason", expense.Reason),
                ("@ref", (object?)expense.ReferenceNo ?? DBNull.Value), ("@user", userId)).ConfigureAwait(false);

            // Drawer GL (migration 180), same transaction: cash that
            // leaves/enters the drawer is an accounting event, not
            // only a Z-report reconciliation line. OUT pays a till
            // expense from the terminal's configured cash account
            // (canonical Cash 131 fallback); IN tops the float up
            // against the drawer clearing account. A missing account
            // or closed fiscal period refuses the movement whole.
            var companyGuid = await RequireCompanyGuidAsync(connection, transaction, companyId).ConfigureAwait(false);
            var (drawerCash, _) = await TerminalAccountsAsync(
                connection, transaction, companyId, terminalCode).ConfigureAwait(false);
            var glLines = kind == PosDrawerMovementKinds.In
                ? new List<GlLineRequest>
                  {
                      new(drawerCash, amount, 0m, Note: expense.Reason),
                      new(GlAccounts.PosDrawerClearing, 0m, amount, Note: expense.Reason)
                  }
                : new List<GlLineRequest>
                  {
                      new(GlAccounts.MiscellaneousExpenses, amount, 0m, Note: expense.Reason),
                      new(drawerCash, 0m, amount, Note: expense.Reason)
                  };
            // The drawer amount is in session currency. Base-currency
            // sessions (and legacy companies with no base currency on
            // file) journal at rate 1; a foreign-currency session
            // resolves its rate from the master, never silently at 1.
            var (drawerCurrency, drawerRate) = SessionCurrencyRate(connection, transaction, companyGuid, sessionCurrency);
            var gl = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid, DateOnly.FromDateTime(AppClock.Today),
                    $"POS drawer {(kind == PosDrawerMovementKinds.In ? "paid-in" : "paid-out")} {expense.ExpenseNo}: {expense.Reason}",
                    "PDR", expense.Id.ToString("D"), expense.ExpenseNo,
                    drawerCurrency, drawerRate, glLines),
                userId);
            expense.JournalRef = gl.DocumentNumber;
            if (PartyLedger.ColumnExists(connection, transaction, _provider, "pos_session_expenses", "journal_ref"))
                await ExecAsync(connection, transaction,
                    "UPDATE pos_session_expenses SET journal_ref = @journal WHERE company_id = @company AND id = @id",
                    ("@journal", gl.DocumentNumber), ("@company", companyId.Trim()),
                    ("@id", (object)FormatGuid(expense.Id))).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return expense;
        }
        catch { await RollbackAsync(transaction).ConfigureAwait(false); throw; }
    }

    public async Task<IReadOnlyList<PosSessionExpense>> GetSessionExpensesAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadSessionExpensesAsync(connection, null, companyId, sessionId).ConfigureAwait(false);
    }

    private async Task<List<PosSessionExpense>> ReadSessionExpensesAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid sessionId)
    {
        var journalColumn = PartyLedger.ColumnExists(connection, transaction, _provider, "pos_session_expenses", "journal_ref")
            ? "journal_ref" : "NULL";
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT id, session_id, expense_no, amount, reason, reference_no, created_by, CAST(created_at AS TEXT), movement_kind, {journalColumn}
            FROM pos_session_expenses
            WHERE company_id = @company AND session_id = @session AND {NotDeleted}
            ORDER BY created_at, expense_no
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@session", FormatGuid(sessionId));
        var result = new List<PosSessionExpense>();
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
            result.Add(new PosSessionExpense
            {
                Id = ReadGuid(reader, 0), SessionId = ReadGuid(reader, 1),
                ExpenseNo = ReadString(reader, 2) ?? string.Empty, Amount = ReadDecimal(reader, 3),
                Reason = ReadString(reader, 4) ?? string.Empty, ReferenceNo = ReadString(reader, 5),
                CreatedBy = ReadString(reader, 6), CreatedAt = ReadString(reader, 7),
                MovementKind = ReadString(reader, 8) ?? PosDrawerMovementKinds.Out,
                JournalRef = ReadString(reader, 9)
            });
        return result;
    }

    // ==================================================================
    // Discount limits (migration 104)
    // ==================================================================

    public async Task<decimal?> GetDiscountLimitPctAsync(string companyId, string username, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(username)) return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var userLimit = await ScalarDecimalOrNullAsync(connection, null,
            "SELECT max_discount_pct FROM pos_discount_limits WHERE company_id = @company AND subject_kind = 'USER' AND subject_key = @key",
            ("@company", companyId.Trim()), ("@key", username.Trim())).ConfigureAwait(false);
        if (userLimit is not null) return userLimit;
        // The highest ROLE row among the cashier's roles in this
        // company (users join companies by CODE, the Auth.cs shape).
        return await ScalarDecimalOrNullAsync(connection, null, """
            SELECT MAX(l.max_discount_pct)
            FROM pos_discount_limits l
            JOIN companies c ON c.company_code = @company
            JOIN users u ON u.company_id = c.company_id AND u.username = @key
            JOIN user_roles ur ON ur.user_id = u.user_id
            JOIN roles r ON r.role_id = ur.role_id AND r.company_id = c.company_id
            WHERE l.company_id = @company AND l.subject_kind = 'ROLE' AND l.subject_key = r.role_code
            """,
            ("@company", companyId.Trim()), ("@key", username.Trim())).ConfigureAwait(false);
    }

    public async Task SaveDiscountLimitAsync(string companyId, string subjectKind, string subjectKey, decimal maxDiscountPct, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (subjectKind is not (PosDiscountLimitSubjects.User or PosDiscountLimitSubjects.Role))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, $"Unknown discount-limit subject kind '{subjectKind}'.", subjectKind ?? string.Empty);
        if (string.IsNullOrWhiteSpace(subjectKey))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A discount-limit subject key (username or role code) is required.");
        if (maxDiscountPct < 0m || maxDiscountPct > 100m)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A discount limit must be between 0 and 100 percent.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var exists = await CountAsync(connection, null,
            "SELECT COUNT(*) FROM pos_discount_limits WHERE company_id = @company AND subject_kind = @kind AND subject_key = @key",
            ("@company", companyId.Trim()), ("@kind", subjectKind), ("@key", subjectKey.Trim())).ConfigureAwait(false) > 0;
        if (exists)
            await ExecAsync(connection, null, $"""
                UPDATE pos_discount_limits SET max_discount_pct = @pct, updated_by = @user, updated_at = {NowExpr}
                WHERE company_id = @company AND subject_kind = @kind AND subject_key = @key
                """,
                ("@pct", maxDiscountPct), ("@user", userId), ("@company", companyId.Trim()),
                ("@kind", subjectKind), ("@key", subjectKey.Trim())).ConfigureAwait(false);
        else
            await ExecAsync(connection, null, $"""
                INSERT INTO pos_discount_limits (company_id, subject_kind, subject_key, max_discount_pct, updated_by, updated_at)
                VALUES (@company, @kind, @key, @pct, @user, {NowExpr})
                """,
                ("@company", companyId.Trim()), ("@kind", subjectKind), ("@key", subjectKey.Trim()),
                ("@pct", maxDiscountPct), ("@user", userId)).ConfigureAwait(false);
    }

    // ==================================================================
    // Performance (migration 104)
    // ==================================================================

    public async Task<IReadOnlyList<PosPerformanceRow>> GetPerformanceAsync(string companyId, DateTime from, DateTime to, string? terminalCode, string? cashier, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var expenseDate = _provider == "PostgreSQL" ? "CAST(e.created_at AS DATE)" : "date(e.created_at)";
        // One row per (terminal, cashier): documents carry their
        // session (pos_session_id, 066), so sales/returns/discounts
        // group through the session that ran them; paid-outs group
        // through their own session. Sessions with only paid-outs in
        // the period still appear (the second UNION arm).
        await using var command = CreateCommand(connection, null, $"""
            SELECT s.terminal_code, s.cashier,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'POS' THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'POS' THEN d.grand_total ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN d.grand_total ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'POS' THEN d.discount_amount ELSE 0 END), 0)
                   - COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN d.discount_amount ELSE 0 END), 0),
                   COALESCE((SELECT SUM(e.amount) FROM pos_session_expenses e
                             WHERE e.company_id = @company AND e.session_id = s.id AND e.{NotDeleted}
                               AND e.movement_kind = 'OUT'
                               AND {expenseDate} >= @efrom AND {expenseDate} <= @eto), 0),
                   COALESCE((SELECT SUM(e.amount) FROM pos_session_expenses e
                             WHERE e.company_id = @company AND e.session_id = s.id AND e.{NotDeleted}
                               AND e.movement_kind = 'IN'
                               AND {expenseDate} >= @efrom AND {expenseDate} <= @eto), 0)
            FROM pos_sessions s
            JOIN sales_documents d ON d.company_id = @company AND d.pos_session_id = s.id
                 AND d.status = 'Posted' AND d.{NotDeletedInt} AND d.doc_kind IN ('POS', 'SRT')
            WHERE s.company_id = @company AND s.{NotDeleted}
              AND d.doc_date >= @from AND d.doc_date <= @to
              AND (@terminal = '' OR s.terminal_code = @terminal)
              AND (@cashier = '' OR s.cashier = @cashier)
            GROUP BY s.id, s.terminal_code, s.cashier
            UNION ALL
            SELECT s.terminal_code, s.cashier, 0, 0, 0, 0, 0,
                   COALESCE(SUM(CASE WHEN e.movement_kind = 'OUT' THEN e.amount ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN e.movement_kind = 'IN' THEN e.amount ELSE 0 END), 0)
            FROM pos_sessions s
            JOIN pos_session_expenses e ON e.company_id = @company AND e.session_id = s.id AND e.{NotDeleted}
            WHERE s.company_id = @company AND s.{NotDeleted}
              AND {expenseDate} >= @efrom AND {expenseDate} <= @eto
              AND (@terminal = '' OR s.terminal_code = @terminal)
              AND (@cashier = '' OR s.cashier = @cashier)
              AND NOT EXISTS (SELECT 1 FROM sales_documents d2
                              WHERE d2.company_id = @company AND d2.pos_session_id = s.id
                                AND d2.status = 'Posted' AND d2.{NotDeletedInt} AND d2.doc_kind IN ('POS', 'SRT')
                                AND d2.doc_date >= @from AND d2.doc_date <= @to)
            GROUP BY s.id, s.terminal_code, s.cashier
            ORDER BY 1, 2
            """);
        Add(command, "@company", companyId.Trim());
        // doc_date is ISO text in both dialects; the expense date is
        // text in SQLite (date()) but a real DATE in PostgreSQL
        // (CAST), so the expense range gets provider-shaped params.
        Add(command, "@from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@to", to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@efrom", _provider == "PostgreSQL" ? (object)from.Date : from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@eto", _provider == "PostgreSQL" ? (object)to.Date : to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@terminal", (terminalCode ?? string.Empty).Trim());
        Add(command, "@cashier", (cashier ?? string.Empty).Trim());
        // A session can legitimately appear once per arm only (the
        // arms are disjoint), but two sessions of the same cashier on
        // the same terminal must MERGE into one row.
        var byKey = new Dictionary<(string, string), PosPerformanceRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var key = (ReadString(reader, 0) ?? string.Empty, ReadString(reader, 1) ?? string.Empty);
            if (!byKey.TryGetValue(key, out var row))
                byKey[key] = row = new PosPerformanceRow { TerminalCode = key.Item1, Cashier = key.Item2 };
            row.SalesCount += Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
            row.GrossSales += ReadDecimal(reader, 3);
            row.ReturnsCount += Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture);
            row.ReturnsTotal += ReadDecimal(reader, 5);
            row.DiscountsGiven += ReadDecimal(reader, 6);
            row.PaidOuts += ReadDecimal(reader, 7);
            row.PaidIns += ReadDecimal(reader, 8);
        }
        return byKey.Values.OrderBy(r => r.TerminalCode).ThenBy(r => r.Cashier).ToList();
    }

    private static async Task<decimal?> ScalarDecimalOrNullAsync(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return result is null or DBNull ? null : Convert.ToDecimal(result, CultureInfo.InvariantCulture);
    }

    // ==================================================================
    // Helpers (HrRepository shape)
    // ==================================================================

    /// <summary>Session select list; journal_ref (migration 185) is
    /// read only when the column exists, so a pre-185 database still
    /// opens sessions instead of failing every read.</summary>
    private string SessionColumns(DbConnection connection, DbTransaction? transaction)
        => "id, session_no, terminal_code, cashier, warehouse_id, currency_code, opening_cash, "
           + "status, CAST(opened_at AS TEXT), opened_by, CAST(closed_at AS TEXT), closed_by, "
           + "counted_cash, expected_cash, variance, notes, "
           + (PartyLedger.ColumnExists(connection, transaction, _provider, "pos_sessions", "journal_ref")
               ? "journal_ref" : "NULL");

    private static PosSession ReadSession(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0), SessionNo = ReadString(reader, 1) ?? string.Empty,
        TerminalCode = ReadString(reader, 2) ?? string.Empty, Cashier = ReadString(reader, 3) ?? string.Empty,
        WarehouseId = reader.IsDBNull(4) ? null : Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
        CurrencyCode = ReadString(reader, 5) ?? string.Empty, OpeningCash = ReadDecimal(reader, 6),
        Status = ReadString(reader, 7) ?? PosSessionStatuses.Open, OpenedAt = ReadString(reader, 8),
        OpenedBy = ReadString(reader, 9), ClosedAt = ReadString(reader, 10), ClosedBy = ReadString(reader, 11),
        CountedCash = reader.IsDBNull(12) ? null : ReadDecimal(reader, 12),
        ExpectedCash = reader.IsDBNull(13) ? null : ReadDecimal(reader, 13),
        Variance = reader.IsDBNull(14) ? null : ReadDecimal(reader, 14),
        Notes = ReadString(reader, 15),
        JournalRef = reader.FieldCount > 16 ? ReadString(reader, 16) : null
    };

    private static PosTender ReadTender(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0), SessionId = ReadGuidOrNull(reader, 1),
        DocId = Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
        DocNo = ReadString(reader, 3) ?? string.Empty, DocKind = ReadString(reader, 4) ?? "POS",
        TenderType = ReadString(reader, 5) ?? PosTenderTypes.Cash, Amount = ReadDecimal(reader, 6),
        TenderedAmount = reader.IsDBNull(7) ? null : ReadDecimal(reader, 7),
        ChangeAmount = ReadDecimal(reader, 8), CardRef = ReadString(reader, 9),
        PaymentMethodCode = reader.FieldCount > 10 ? ReadString(reader, 10) : null,
        GlAccountCode = reader.FieldCount > 11 ? ReadString(reader, 11) : null,
        CommissionAmount = reader.FieldCount > 12 && !reader.IsDBNull(12) ? ReadDecimal(reader, 12) : 0m,
        PointsAmount = reader.FieldCount > 13 && !reader.IsDBNull(13) ? ReadDecimal(reader, 13) : 0m
    };

    private static async Task<long> CountAsync(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return result is null or DBNull ? 0 : Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static async Task<string?> ScalarStringAsync(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private static async Task<int> ExecAsync(DbConnection connection, DbTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static async Task RollbackAsync(DbTransaction transaction)
    {
        try { await transaction.RollbackAsync().ConfigureAwait(false); }
        catch (InvalidOperationException) { /* already completed */ }
    }

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    // ==================================================================
    // Activity audit (migration 220, append-only)
    // ==================================================================

    public async Task RecordActivityAsync(string companyId, PosActivityEvent activity, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(activity);
        if (!PosActivityTypes.All.Contains(activity.EventType))
            throw new ArgumentException($"Unknown POS activity type '{activity.EventType}'.", nameof(activity));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, """
            INSERT INTO pos_activity_events
                (id, company_id, session_id, session_no, terminal_code, user_id,
                 event_type, cart_key, doc_no, item_code, item_name,
                 before_value, after_value, total_before, total_after, reason, at_utc)
            VALUES
                (@id, @company, @session, @sessionNo, @terminal, @user,
                 @type, @cart, @doc, @itemCode, @itemName,
                 @before, @after, @totalBefore, @totalAfter, @reason, @at)
            """);
        Add(command, "@id", string.IsNullOrWhiteSpace(activity.Id) ? Guid.NewGuid().ToString("D") : activity.Id);
        Add(command, "@company", companyId.Trim());
        Add(command, "@session", (object?)NullIfBlank(activity.SessionId) ?? DBNull.Value);
        Add(command, "@sessionNo", (object?)NullIfBlank(activity.SessionNo) ?? DBNull.Value);
        Add(command, "@terminal", activity.TerminalCode?.Trim() ?? string.Empty);
        Add(command, "@user", activity.UserId?.Trim() ?? string.Empty);
        Add(command, "@type", activity.EventType);
        Add(command, "@cart", (object?)NullIfBlank(activity.CartKey) ?? DBNull.Value);
        Add(command, "@doc", (object?)NullIfBlank(activity.DocNo) ?? DBNull.Value);
        Add(command, "@itemCode", (object?)NullIfBlank(activity.ItemCode) ?? DBNull.Value);
        Add(command, "@itemName", (object?)NullIfBlank(activity.ItemName) ?? DBNull.Value);
        Add(command, "@before", (object?)activity.BeforeValue ?? DBNull.Value);
        Add(command, "@after", (object?)activity.AfterValue ?? DBNull.Value);
        Add(command, "@totalBefore", (object?)activity.TotalBefore ?? DBNull.Value);
        Add(command, "@totalAfter", (object?)activity.TotalAfter ?? DBNull.Value);
        Add(command, "@reason", (object?)NullIfBlank(activity.Reason) ?? DBNull.Value);
        Add(command, "@at", string.IsNullOrWhiteSpace(activity.AtUtc)
            ? AppClock.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
            : activity.AtUtc);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PosActivityEvent>> ListActivityAsync(string companyId,
        string? sessionId = null, string? terminalCode = null, string? userId = null,
        string? eventType = null, string? fromUtc = null, string? toUtc = null,
        int limit = 500, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var sql = new StringBuilder("""
            SELECT id, session_id, session_no, terminal_code, user_id, event_type,
                   cart_key, doc_no, item_code, item_name, before_value, after_value,
                   total_before, total_after, reason, at_utc
            FROM pos_activity_events WHERE company_id = @company
            """);
        var filters = new List<(string Name, object Value)>();
        void Filter(string column, string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            sql.Append($" AND {column} = @{name}");
            filters.Add(("@" + name, value.Trim()));
        }
        Filter("session_id", "session", sessionId);
        Filter("terminal_code", "terminal", terminalCode);
        Filter("user_id", "user", userId);
        Filter("event_type", "type", eventType);
        if (!string.IsNullOrWhiteSpace(fromUtc)) { sql.Append(" AND at_utc >= @from"); filters.Add(("@from", fromUtc.Trim())); }
        if (!string.IsNullOrWhiteSpace(toUtc)) { sql.Append(" AND at_utc <= @to"); filters.Add(("@to", toUtc.Trim())); }
        sql.Append(" ORDER BY at_utc DESC, id DESC LIMIT @limit");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, sql.ToString());
        Add(command, "@company", companyId.Trim());
        foreach (var (name, value) in filters) Add(command, name, value);
        Add(command, "@limit", Math.Clamp(limit, 1, 5000));
        var rows = new List<PosActivityEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(new PosActivityEvent
            {
                Id = ReadString(reader, 0) ?? string.Empty,
                SessionId = ReadString(reader, 1),
                SessionNo = ReadString(reader, 2),
                TerminalCode = ReadString(reader, 3) ?? string.Empty,
                UserId = ReadString(reader, 4) ?? string.Empty,
                EventType = ReadString(reader, 5) ?? string.Empty,
                CartKey = ReadString(reader, 6),
                DocNo = ReadString(reader, 7),
                ItemCode = ReadString(reader, 8),
                ItemName = ReadString(reader, 9),
                BeforeValue = ReadString(reader, 10),
                AfterValue = ReadString(reader, 11),
                TotalBefore = reader.IsDBNull(12) ? null : ReadDecimal(reader, 12),
                TotalAfter = reader.IsDBNull(13) ? null : ReadDecimal(reader, 13),
                Reason = ReadString(reader, 14),
                AtUtc = ReadString(reader, 15) ?? string.Empty
            });
        return rows;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new GuardedPgConnection(_connectionString);

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction != null) command.Transaction = transaction;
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

    private object FormatGuid(Guid value) => _provider == "PostgreSQL" ? value : value.ToString("D");

    private static Guid ReadGuidValue(object value) => value switch
    {
        Guid g => g,
        string s when Guid.TryParse(s, out var parsed) => parsed,
        _ => Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!)
    };

    private static Guid ReadGuid(DbDataReader reader, int ordinal) => ReadGuidValue(reader.GetValue(ordinal));

    private static Guid? ReadGuidOrNull(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : ReadGuidValue(reader.GetValue(ordinal));

    private static string? ReadString(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static bool ReadBool(DbDataReader reader, int ordinal)
        => !reader.IsDBNull(ordinal) && ReadBoolValue(reader.GetValue(ordinal));

    private static bool ReadBoolValue(object value) => value switch
    {
        bool b => b,
        long l => l != 0,
        int i => i != 0,
        _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture)
    };

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
