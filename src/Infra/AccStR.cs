using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>Creates and closes accounting structures with checks shared by SQLite and PostgreSQL.</summary>
public sealed class AccountingStructureRepository
{
    private readonly string _provider;
    private readonly string _connectionString;

    public AccountingStructureRepository(string provider, string connectionString)
    {
        _provider = provider.Trim().ToLowerInvariant() switch
        {
            "sqlite" or "sqlite3" => "SQLite",
            "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
            _ => throw new NotSupportedException("Only SQLite and PostgreSQL are supported.")
        };
        _connectionString = string.IsNullOrWhiteSpace(connectionString)
            ? throw new ArgumentException("A database connection string is required.", nameof(connectionString))
            : connectionString;
    }

    public async Task<long> CreateFiscalYearAsync(Guid companyId, int year, string actor, CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (year is < 1900 or > 9998) throw new ArgumentOutOfRangeException(nameof(year));
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("Actor is required.", nameof(actor));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var yearCommand = CreateCommand(connection, transaction,
                _provider == "PostgreSQL"
                ? "INSERT INTO fiscal_years(company_id,fiscal_year,database_name,start_date,end_date,is_current,is_closed) VALUES(@company,@year,'',@start,@end,false,false) RETURNING fiscal_year_id"
                : "INSERT INTO fiscal_years(company_id,fiscal_year,database_name,start_date,end_date,is_current,is_closed) VALUES(@company,@year,'',@start,@end,0,0)");
            Add(yearCommand, "@company", CompanyValue(companyId));
            Add(yearCommand, "@year", year);
            Add(yearCommand, "@start", DateValue(new DateOnly(year, 1, 1)));
            Add(yearCommand, "@end", DateValue(new DateOnly(year, 12, 31)));
            long fiscalYearId;
            if (_provider == "PostgreSQL")
                fiscalYearId = Convert.ToInt64(await yearCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            else
            {
                await yearCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await using var idCommand = CreateCommand(connection, transaction, "SELECT last_insert_rowid()");
                fiscalYearId = Convert.ToInt64(await idCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            for (var month = 1; month <= 12; month++)
            {
                var start = new DateOnly(year, month, 1);
                var end = start.AddMonths(1).AddDays(-1);
                await using var periodCommand = CreateCommand(connection, transaction,
                    "INSERT INTO fiscal_periods(fiscal_period_id,company_id,fiscal_year_id,period_number,period_name,start_date,end_date,status) VALUES(@id,@company,@yearId,@number,@name,@start,@end,'OPEN')");
                Add(periodCommand, "@id", PeriodIdValue(Guid.NewGuid()));
                Add(periodCommand, "@company", CompanyValue(companyId));
                Add(periodCommand, "@yearId", fiscalYearId);
                Add(periodCommand, "@number", month);
                Add(periodCommand, "@name", $"{year:D4}-{month:D2}");
                Add(periodCommand, "@start", DateValue(start));
                Add(periodCommand, "@end", DateValue(end));
                await periodCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return fiscalYearId;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<Guid> CreateAccountAsync(Guid companyId, string code, string name, string accountType, bool isPostable = true, Guid? parentAccountId = null, CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Account code and name are required.");
        var type = accountType.Trim().ToUpperInvariant();
        if (type is not ("ASSET" or "LIABILITY" or "EQUITY" or "REVENUE" or "EXPENSE"))
            throw new ArgumentException("Account type must be ASSET, LIABILITY, EQUITY, REVENUE, or EXPENSE.", nameof(accountType));
        var accountId = Guid.NewGuid();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (parentAccountId.HasValue)
            {
                await using var parent = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM chart_of_accounts WHERE account_id=@parent AND company_id=@company AND is_active=" + (_provider == "PostgreSQL" ? "true" : "1") + " AND is_deleted=" + (_provider == "PostgreSQL" ? "false" : "0") + " AND is_postable=" + (_provider == "PostgreSQL" ? "false" : "0"));
                Add(parent, "@parent", AccountIdValue(parentAccountId.Value));
                Add(parent, "@company", CompanyValue(companyId));
                if (Convert.ToInt64(await parent.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("Parent account must be an active, non-postable account in the same company.");
            }
            await using var command = CreateCommand(connection, transaction,
                "INSERT INTO chart_of_accounts(account_id,company_id,account_code,account_name,account_type,parent_account_id,is_postable,is_active,is_deleted) VALUES(@id,@company,@code,@name,@type,@parent,@postable,@active,@deleted)");
            Add(command, "@id", AccountIdValue(accountId));
            Add(command, "@company", CompanyValue(companyId));
            Add(command, "@code", code.Trim());
            Add(command, "@name", name.Trim());
            Add(command, "@type", type);
            Add(command, "@parent", parentAccountId.HasValue ? AccountIdValue(parentAccountId.Value) : DBNull.Value);
            Add(command, "@postable", BoolValue(isPostable));
            Add(command, "@active", BoolValue(true));
            Add(command, "@deleted", BoolValue(false));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return accountId;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task ClosePeriodAsync(Guid fiscalPeriodId, string actor, CancellationToken cancellationToken = default)
    {
        if (fiscalPeriodId == Guid.Empty) throw new ArgumentException("Fiscal period is required.", nameof(fiscalPeriodId));
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("Actor is required.", nameof(actor));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var periodParam = PeriodIdValue(fiscalPeriodId);
            var period = await LoadPeriodAsync(connection, transaction, periodParam, cancellationToken).ConfigureAwait(false);
            if (period is null)
                throw CatalogError(ErrorCodes.PeriodNotClosable,
                    "Fiscal period {0} cannot be closed from its current state ({1}).", fiscalPeriodId.ToString(), "NOT FOUND");
            if (period.Value.Status != "OPEN")
                throw CatalogError(ErrorCodes.PeriodNotClosable,
                    "Fiscal period {0} cannot be closed from its current state ({1}).", period.Value.Name, period.Value.Status);

            // Unposted items strand inside a closed period: draft journals
            // assigned to the period, plus draft documents dated inside it
            // (docs/PERIOD_CLOSE_STUDY.md SS3). Both block the close.
            long unposted = 0;
            await using (var drafts = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM journal_entries WHERE fiscal_period_id=@period AND status=0"))
            {
                Add(drafts, "@period", periodParam);
                unposted += Convert.ToInt64(await drafts.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
            unposted += await CountDraftDocumentsAsync(connection, transaction, period.Value, cancellationToken).ConfigureAwait(false);
            if (unposted > 0)
                throw CatalogError(ErrorCodes.PeriodCloseUnpostedItems,
                    "Fiscal period {0} cannot be closed because {1} unposted item(s) are still dated inside it.", period.Value.Name, unposted);

            await using (var unbalanced = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM (SELECT e.journal_entry_id FROM journal_entries e LEFT JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id WHERE e.fiscal_period_id=@period AND e.status IN (1,2) GROUP BY e.journal_entry_id HAVING COUNT(l.journal_entry_line_id)<2 OR ABS(COALESCE(SUM(COALESCE(l.base_debit,l.debit)),0)-COALESCE(SUM(COALESCE(l.base_credit,l.credit)),0))>0.0001) x"))
            {
                Add(unbalanced, "@period", periodParam);
                var bad = Convert.ToInt64(await unbalanced.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                if (bad > 0)
                    throw CatalogError(ErrorCodes.PeriodCloseUnbalancedJournals,
                    "Fiscal period {0} cannot be closed because {1} posted journal(s) in it are not balanced.", period.Value.Name, bad);
            }
            // Enforce sequential close: earlier periods must already be closed/locked.
            await using (var order = CreateCommand(connection, transaction,
                "SELECT earlier.period_name FROM fiscal_periods target JOIN fiscal_periods earlier ON earlier.company_id=target.company_id AND earlier.start_date<target.start_date WHERE target.fiscal_period_id=@period AND earlier.status='OPEN' ORDER BY earlier.start_date LIMIT 1"))
            {
                Add(order, "@period", periodParam);
                var earlier = await order.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (earlier is not null and not DBNull)
                    throw CatalogError(ErrorCodes.PeriodCloseOutOfOrder,
                        "Fiscal period {0} cannot be closed while the earlier period {1} is still open.", period.Value.Name,
                        Convert.ToString(earlier, CultureInfo.InvariantCulture) ?? string.Empty);
            }
            // SQLite close stamp uses the fiscal_period_events timestamp
            // format (millisecond ISO) so the reopen trigger's
            // recorded_at >= closed_at comparison is exact; PostgreSQL
            // compares native timestamptz values.
            await using var update = CreateCommand(connection, transaction,
                "UPDATE fiscal_periods SET status='CLOSED',closed_by=@actor,closed_at=" + (_provider == "PostgreSQL" ? "CURRENT_TIMESTAMP" : "strftime('%Y-%m-%dT%H:%M:%fZ','now')") + " WHERE fiscal_period_id=@period AND status='OPEN'");
            Add(update, "@actor", actor.Trim());
            Add(update, "@period", periodParam);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw CatalogError(ErrorCodes.PeriodNotClosable,
                    "Fiscal period {0} cannot be closed from its current state ({1}).", period.Value.Name, period.Value.Status);
            // The CLOSE event joins the period ledger (migration 127) inside
            // the same transaction; best-effort on pre-127 databases.
            if (await TableExistsAsync(connection, transaction, "fiscal_period_events", cancellationToken).ConfigureAwait(false))
            {
                await using var evt = CreateCommand(connection, transaction,
                    "INSERT INTO fiscal_period_events (fiscal_period_id, company_id, event_type, actor, reason) VALUES (@period, @company, 'CLOSE', @actor, NULL)");
                Add(evt, "@period", periodParam);
                Add(evt, "@company", CompanyValue(period.Value.CompanyId));
                Add(evt, "@actor", actor.Trim());
                await evt.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    /// <summary>
    /// The recorded exception to a close (study SS3): reopens a CLOSED
    /// period only with a reason, writing the REOPEN row into
    /// fiscal_period_events (which is what re-arms the database reopen
    /// trigger) and a PERIOD_REOPEN row into security_audit_log, in the
    /// same transaction as the status flip. LOCKED periods stay terminal.
    /// </summary>
    public async Task ReopenPeriodAsync(Guid fiscalPeriodId, string actor, string reason, CancellationToken cancellationToken = default)
    {
        if (fiscalPeriodId == Guid.Empty) throw new ArgumentException("Fiscal period is required.", nameof(fiscalPeriodId));
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("Actor is required.", nameof(actor));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var periodParam = PeriodIdValue(fiscalPeriodId);
            var period = await LoadPeriodAsync(connection, transaction, periodParam, cancellationToken).ConfigureAwait(false);
            if (period is null)
                throw CatalogError(ErrorCodes.PeriodNotClosable,
                    "Fiscal period {0} cannot be closed from its current state ({1}).", fiscalPeriodId.ToString(), "NOT FOUND");
            if (string.IsNullOrWhiteSpace(reason))
                throw CatalogError(ErrorCodes.PeriodReopenReasonRequired,
                    "Reopening fiscal period {0} requires a recorded reason.", period.Value.Name);
            if (period.Value.Status != "CLOSED")
                throw CatalogError(ErrorCodes.PeriodNotClosable,
                    "Fiscal period {0} cannot be closed from its current state ({1}).", period.Value.Name, period.Value.Status);
            if (!await TableExistsAsync(connection, transaction, "fiscal_period_events", cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Fiscal period events are unavailable; apply migration 127 before reopening a period.");

            await using (var evt = CreateCommand(connection, transaction,
                "INSERT INTO fiscal_period_events (fiscal_period_id, company_id, event_type, actor, reason) VALUES (@period, @company, 'REOPEN', @actor, @reason)"))
            {
                Add(evt, "@period", periodParam);
                Add(evt, "@company", CompanyValue(period.Value.CompanyId));
                Add(evt, "@actor", actor.Trim());
                Add(evt, "@reason", reason.Trim());
                await evt.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await AuditTx.WriteAsync(connection, transaction, _provider,
                Convert.ToString(CompanyValue(period.Value.CompanyId), CultureInfo.InvariantCulture),
                actor, "PERIOD_REOPEN",
                $"Reopened fiscal period {period.Value.Name}: {reason.Trim()}",
                cancellationToken).ConfigureAwait(false);
            await using var update = CreateCommand(connection, transaction,
                "UPDATE fiscal_periods SET status='OPEN',closed_by=NULL,closed_at=NULL WHERE fiscal_period_id=@period AND status='CLOSED'");
            Add(update, "@period", periodParam);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw CatalogError(ErrorCodes.PeriodNotClosable,
                    "Fiscal period {0} cannot be closed from its current state ({1}).", period.Value.Name, period.Value.Status);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    // AppError convention: canonical English message (identical to the
    // catalog text) + the format args the catalog resolution applies.
    private static AppError CatalogError(string code, string format, params object[] args)
        => new AppError(code, string.Format(CultureInfo.InvariantCulture, format, args), args);

    private readonly record struct PeriodState(Guid CompanyId, string Name, DateOnly StartDate, DateOnly EndDate, string Status);

    private async Task<PeriodState?> LoadPeriodAsync(DbConnection c, DbTransaction t, object periodParam, CancellationToken ct)
    {
        await using var cmd = CreateCommand(c, t,
            "SELECT company_id, period_name, start_date, end_date, status FROM fiscal_periods WHERE fiscal_period_id=@period");
        Add(cmd, "@period", periodParam);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        var companyRaw = reader.GetValue(0);
        var companyId = companyRaw is Guid g ? g : Guid.Parse(Convert.ToString(companyRaw, CultureInfo.InvariantCulture)!);
        return new PeriodState(
            companyId,
            Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
            DateOnly.FromDateTime(Convert.ToDateTime(reader.GetValue(2), CultureInfo.InvariantCulture)),
            DateOnly.FromDateTime(Convert.ToDateTime(reader.GetValue(3), CultureInfo.InvariantCulture)),
            Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? string.Empty);
    }

    private async Task<long> CountDraftDocumentsAsync(DbConnection c, DbTransaction t, PeriodState period, CancellationToken ct)
    {
        long count = 0;
        foreach (var table in new[] { "sales_documents", "purchase_documents" })
        {
            if (!await TableExistsAsync(c, t, table, ct).ConfigureAwait(false))
                continue;
            await using var cmd = CreateCommand(c, t,
                $"SELECT COUNT(*) FROM {table} d WHERE (CAST(d.company_id AS TEXT)=@company OR d.company_id=(SELECT company_code FROM companies WHERE CAST(company_id AS TEXT)=@company)) AND LOWER(d.status)='draft' AND d.is_deleted=" + (_provider == "PostgreSQL" ? "false" : "0") + " AND d.doc_date BETWEEN @start AND @end");
            Add(cmd, "@company", period.CompanyId.ToString("D"));
            // doc_date is stored as ISO text in both dialects
            // (CommercialDocumentRepository writes docDateText).
            Add(cmd, "@start", period.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(cmd, "@end", period.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            count += Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }
        return count;
    }

    private async Task<bool> TableExistsAsync(DbConnection c, DbTransaction t, string table, CancellationToken ct)
    {
        var sql = _provider == "PostgreSQL"
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_name=@name"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@name";
        await using var cmd = CreateCommand(c, t, sql);
        Add(cmd, "@name", table);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>One line of a closing-entry preview: the amount that
    /// clears one revenue/expense account (per cost center) or the
    /// retained-earnings leg that receives the net result.</summary>
    public sealed record ClosingEntryLine(
        string AccountCode, string AccountName, string AccountType,
        string? CostCenter, decimal Debit, decimal Credit);

    /// <summary>Preview of the year-end closing entry: every
    /// revenue/expense balance still open at the year end, the
    /// closing (retained-earnings) account that receives the net
    /// result, and the balanced lines generation would post.
    /// NetProfit is positive for a profit, negative for a loss.</summary>
    public sealed record ClosingEntryPreview(
        long FiscalYearId, int FiscalYear, DateOnly EntryDate,
        string ClosingAccountCode, decimal NetProfit,
        IReadOnlyList<ClosingEntryLine> Lines);

    /// <summary>Result of generating a closing entry. Posted is
    /// false when nothing remained to clear (already closed P&amp;L):
    /// generation is then a no-op, never a zero journal.</summary>
    public sealed record ClosingEntryResult(
        bool Posted, string? DocumentNumber, decimal NetProfit,
        int LineCount);

    /// <summary>
    /// Year-end closing-entry generator (Ultimate family 2 A9,
    /// docs/ULTIMATE2_ACCOUNTING_PLAN_2026-12-30.md): the ERPNext
    /// Period Closing Voucher shape adapted to ShouTech — preview
    /// first, then one explicit balanced journal through the ONE GL
    /// posting path, dated the fiscal year end, source type YEC.
    /// Balances are cumulative to the year end in base currency,
    /// exactly the predicate CloseFiscalYearAsync enforces, grouped
    /// by account AND cost center so center reports clear too; the
    /// retained-earnings leg is booked per cost center. A later run
    /// transfers only the pending balance (late entries after an
    /// earlier closing), and a run with nothing pending posts
    /// nothing. Reversal uses the normal journal-reversal path.
    /// </summary>
    public async Task<ClosingEntryPreview> PreviewClosingEntryAsync(
        long fiscalYearId, string? closingAccountCode = null,
        CancellationToken cancellationToken = default)
    {
        if (fiscalYearId <= 0) throw new ArgumentOutOfRangeException(nameof(fiscalYearId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var preview = await BuildClosingPreviewAsync(
                connection, transaction, fiscalYearId, closingAccountCode,
                cancellationToken).ConfigureAwait(false);
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return preview;
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    public async Task<ClosingEntryResult> GenerateClosingEntryAsync(
        long fiscalYearId, string actor, string? closingAccountCode = null,
        CancellationToken cancellationToken = default)
    {
        if (fiscalYearId <= 0) throw new ArgumentOutOfRangeException(nameof(fiscalYearId));
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("Actor is required.", nameof(actor));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (preview, companyId) = await BuildClosingPreviewCoreAsync(
                connection, transaction, fiscalYearId, closingAccountCode,
                cancellationToken).ConfigureAwait(false);
            if (preview.Lines.Count == 0)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new ClosingEntryResult(false, null, 0m, 0);
            }

            // One live YEC entry per generation: the source id
            // carries the generation number so a pending-balance
            // closing after late entries is a new document, while
            // the duplicate guard in GlPosting still refuses the
            // same generation twice.
            long generation;
            await using (var count = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM journal_entries WHERE company_id=@company AND source_doc_type='YEC' AND source_doc_no LIKE @prefix"))
            {
                Add(count, "@company", CompanyValue(companyId));
                Add(count, "@prefix", $"YEC-{preview.FiscalYear}-%");
                generation = Convert.ToInt64(
                    await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture) + 1;
            }
            var sourceNo = $"YEC-{preview.FiscalYear}-{generation}";

            var baseCurrency = await ResolveBaseCurrencyAsync(
                connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            var lines = preview.Lines
                .Select(l => new ShouTech.Domain.Entities.GlLineRequest(
                    l.AccountCode, l.Debit, l.Credit, l.CostCenter,
                    $"Year-end closing {preview.FiscalYear}"))
                .ToList();
            var posted = GlPosting.PostInTransaction(
                connection, transaction, _provider,
                new ShouTech.Domain.Entities.GlDocumentRequest(
                    companyId, preview.EntryDate,
                    $"Year-end closing entry {preview.FiscalYear}",
                    "YEC", sourceNo, sourceNo,
                    baseCurrency, 1m, lines),
                actor.Trim());
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ClosingEntryResult(
                true, posted.DocumentNumber, preview.NetProfit, lines.Count);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    private async Task<ClosingEntryPreview> BuildClosingPreviewAsync(
        DbConnection c, DbTransaction t, long fiscalYearId,
        string? closingAccountCode, CancellationToken ct)
        => (await BuildClosingPreviewCoreAsync(c, t, fiscalYearId, closingAccountCode, ct)
            .ConfigureAwait(false)).Preview;

    private async Task<(ClosingEntryPreview Preview, Guid CompanyId)> BuildClosingPreviewCoreAsync(
        DbConnection c, DbTransaction t, long fiscalYearId,
        string? closingAccountCode, CancellationToken ct)
    {
        Guid companyId;
        int fiscalYear;
        DateOnly endDate;
        await using (var year = CreateCommand(c, t,
            "SELECT CAST(company_id AS TEXT), fiscal_year, CAST(end_date AS TEXT), is_closed FROM fiscal_years WHERE fiscal_year_id=@year"))
        {
            Add(year, "@year", fiscalYearId);
            await using var reader = await year.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)
                || Convert.ToBoolean(reader.GetValue(3), CultureInfo.InvariantCulture))
                throw CatalogError(ErrorCodes.ClosingYearNotOpen,
                    "A closing entry cannot be generated for fiscal year {0} because the year is closed or was not found.",
                    fiscalYearId);
            companyId = Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
            fiscalYear = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
            endDate = DateOnly.Parse(
                Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture)![..10],
                CultureInfo.InvariantCulture);
        }

        var closingCode = await ResolveClosingAccountAsync(
            c, t, companyId, closingAccountCode, ct).ConfigureAwait(false);

        var hasCostCenter = await ColumnExistsAsync(
            c, t, "journal_entry_lines", "cost_center", ct).ConfigureAwait(false);
        var centerExpr = hasCostCenter ? "l.cost_center" : "NULL";
        var balances = new List<(string Code, string Name, string Type, string? Center, decimal Balance)>();
        await using (var cmd = CreateCommand(c, t, $"""
            SELECT a.account_code, a.account_name, a.account_type, {centerExpr},
                   SUM(COALESCE(l.base_debit,l.debit)-COALESCE(l.base_credit,l.credit))
            FROM journal_entries e
            JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id=l.account_id AND a.company_id=e.company_id
            WHERE e.company_id=@company AND e.entry_date<=@end AND e.status IN (1,2)
              AND a.account_type IN ('REVENUE','EXPENSE')
            GROUP BY a.account_code, a.account_name, a.account_type, {centerExpr}
            HAVING ABS(SUM(COALESCE(l.base_debit,l.debit)-COALESCE(l.base_credit,l.credit))) > 0.0001
            ORDER BY a.account_code, {centerExpr}
            """))
        {
            Add(cmd, "@company", CompanyValue(companyId));
            Add(cmd, "@end", DateValue(endDate));
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                balances.Add((
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                    reader.IsDBNull(3) ? null
                        : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Math.Round(Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                        4, MidpointRounding.AwayFromZero)));
            }
        }

        var lines = new List<ClosingEntryLine>();
        foreach (var b in balances)
        {
            // Clearing leg is the mirror of the open balance.
            lines.Add(b.Balance > 0m
                ? new ClosingEntryLine(b.Code, b.Name, b.Type, b.Center, 0m, b.Balance)
                : new ClosingEntryLine(b.Code, b.Name, b.Type, b.Center, -b.Balance, 0m));
        }
        // Retained-earnings leg per cost center: credit the center's
        // net profit, debit its net loss; a center that nets to zero
        // needs no leg (its clearing lines already balance).
        foreach (var group in balances.GroupBy(b => b.Center))
        {
            var netProfit = -group.Sum(b => b.Balance);
            if (netProfit == 0m) continue;
            lines.Add(netProfit > 0m
                ? new ClosingEntryLine(closingCode, string.Empty, "EQUITY", group.Key, 0m, netProfit)
                : new ClosingEntryLine(closingCode, string.Empty, "EQUITY", group.Key, -netProfit, 0m));
        }

        var preview = new ClosingEntryPreview(
            fiscalYearId, fiscalYear, endDate, closingCode,
            -balances.Sum(b => b.Balance), lines);
        return (preview, companyId);
    }

    private async Task<string> ResolveClosingAccountAsync(
        DbConnection c, DbTransaction t, Guid companyId,
        string? closingAccountCode, CancellationToken ct)
    {
        var active = _provider == "PostgreSQL"
            ? "is_active=true AND is_deleted=false AND is_postable=true"
            : "is_active=1 AND is_deleted=0 AND is_postable=1";
        async Task<string?> FindAsync(string sql, string? value)
        {
            await using var cmd = CreateCommand(c, t, sql);
            Add(cmd, "@company", CompanyValue(companyId));
            if (value is not null) Add(cmd, "@value", value);
            var found = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return found is null or DBNull
                ? null : Convert.ToString(found, CultureInfo.InvariantCulture);
        }

        if (!string.IsNullOrWhiteSpace(closingAccountCode))
        {
            var code = closingAccountCode.Trim();
            var ok = await FindAsync(
                $"SELECT account_code FROM chart_of_accounts WHERE company_id=@company AND account_code=@value AND account_type='EQUITY' AND {active} LIMIT 1",
                code).ConfigureAwait(false);
            if (ok is null)
                throw CatalogError(ErrorCodes.ClosingAccountInvalid,
                    "The closing account {0} is not a postable equity account of this company.", code);
            return ok;
        }

        if (await ColumnExistsAsync(c, t, "chart_of_accounts", "account_role", ct).ConfigureAwait(false))
        {
            var byRole = await FindAsync(
                $"SELECT account_code FROM chart_of_accounts WHERE company_id=@company AND account_role='RETAINED_EARNINGS' AND account_type='EQUITY' AND {active} ORDER BY account_code LIMIT 1",
                null).ConfigureAwait(false);
            if (byRole is not null) return byRole;
        }
        foreach (var candidate in new[]
                 { GlAccounts.RetainedEarnings, GlAccounts.LegacyOpeningBalanceEquity })
        {
            var found = await FindAsync(
                $"SELECT account_code FROM chart_of_accounts WHERE company_id=@company AND account_code=@value AND account_type='EQUITY' AND {active} LIMIT 1",
                candidate).ConfigureAwait(false);
            if (found is not null) return found;
        }
        throw CatalogError(ErrorCodes.ClosingAccountInvalid,
            "The closing account {0} is not a postable equity account of this company.",
            GlAccounts.RetainedEarnings);
    }

    private async Task<string> ResolveBaseCurrencyAsync(
        DbConnection c, DbTransaction t, Guid companyId, CancellationToken ct)
    {
        if (await ColumnExistsAsync(c, t, "companies", "currency_code", ct).ConfigureAwait(false))
        {
            await using var cmd = CreateCommand(c, t,
                "SELECT currency_code FROM companies WHERE company_id=@company");
            Add(cmd, "@company", CompanyValue(companyId));
            var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            var code = value is null or DBNull
                ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(code))
                return code.Trim().ToUpperInvariant();
        }
        // Closing amounts are already base-currency amounts; without
        // a configured base currency there is no honest header label,
        // so refuse instead of inventing one.
        throw CatalogError(ErrorCodes.BaseCurrencyMissing,
            "The company base currency is not configured, so base-currency amounts cannot be labelled.");
    }

    private async Task<bool> ColumnExistsAsync(
        DbConnection c, DbTransaction t, string table, string column, CancellationToken ct)
    {
        var sql = _provider == "PostgreSQL"
            ? "SELECT COUNT(*) FROM information_schema.columns WHERE table_name=@table AND column_name=@column"
            : "SELECT COUNT(*) FROM pragma_table_info(@table) WHERE name=@column";
        await using var cmd = CreateCommand(c, t, sql);
        Add(cmd, "@table", table);
        Add(cmd, "@column", column);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture) > 0;
    }

    public async Task CloseFiscalYearAsync(long fiscalYearId, string actor, CancellationToken cancellationToken = default)
    {
        if (fiscalYearId <= 0) throw new ArgumentOutOfRangeException(nameof(fiscalYearId));
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("Actor is required.", nameof(actor));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var periods = CreateCommand(connection, transaction,
                "SELECT COUNT(*), SUM(CASE WHEN status='OPEN' THEN 1 ELSE 0 END) FROM fiscal_periods WHERE fiscal_year_id=@year"))
            {
                Add(periods, "@year", fiscalYearId);
                await using var reader = await periods.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture) != 12 || Convert.ToInt32(reader.IsDBNull(1) ? 0 : reader.GetValue(1), CultureInfo.InvariantCulture) != 0)
                    throw new InvalidOperationException("Fiscal year requires all 12 monthly periods to be closed or locked before year-end closure.");
            }
            await EnsureNoDraftsAsync(connection, transaction, "e.company_id=fy.company_id AND e.entry_date BETWEEN fy.start_date AND fy.end_date", null, cancellationToken, fiscalYearId).ConfigureAwait(false);
            await EnsurePostedJournalsBalancedAsync(connection, transaction, "e.company_id=fy.company_id AND e.entry_date BETWEEN fy.start_date AND fy.end_date", null, cancellationToken, fiscalYearId).ConfigureAwait(false);
            // Require revenue and expense balances to be cleared by a posted
            // closing entry before locking the year. Inactive or soft-deleted
            // accounts are included: deactivating an account must not let its
            // balance escape the close. Balances are judged in base currency.
            await using (var pnl = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM (SELECT a.account_id FROM fiscal_years fy JOIN journal_entries e ON e.company_id=fy.company_id AND e.entry_date <= fy.end_date AND e.status IN (1,2) JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id JOIN chart_of_accounts a ON a.account_id=l.account_id AND a.company_id=e.company_id WHERE fy.fiscal_year_id=@year AND a.account_type IN ('REVENUE','EXPENSE') GROUP BY a.account_id HAVING ABS(SUM(COALESCE(l.base_debit,l.debit)-COALESCE(l.base_credit,l.credit))) > 0.0001) unclosed"))
            {
                Add(pnl, "@year", fiscalYearId);
                if (Convert.ToInt64(await pnl.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException("Year cannot be closed: revenue/expense accounts still have balances. Post the approved income-statement closing entry first.");
            }
            // ISO stamp like the period close, so the reopen
            // trigger's recorded_at >= closed_at comparison is exact.
            await using var update = CreateCommand(connection, transaction,
                "UPDATE fiscal_years SET is_closed=" + (_provider == "PostgreSQL" ? "true" : "1") + ",closed_by=@actor,closed_at=" + (_provider == "PostgreSQL" ? "CURRENT_TIMESTAMP" : "strftime('%Y-%m-%dT%H:%M:%fZ','now')") + " WHERE fiscal_year_id=@year AND is_closed=" + (_provider == "PostgreSQL" ? "false" : "0"));
            Add(update, "@actor", actor.Trim());
            Add(update, "@year", fiscalYearId);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Fiscal year was not found or is already closed.");
            if (await TableExistsAsync(connection, transaction, "fiscal_year_events", cancellationToken).ConfigureAwait(false))
            {
                await using var evt = CreateCommand(connection, transaction,
                    "INSERT INTO fiscal_year_events (fiscal_year_id, company_id, event_type, actor, reason) " +
                    "SELECT fiscal_year_id, company_id, 'CLOSE', @actor, NULL FROM fiscal_years WHERE fiscal_year_id=@year");
                Add(evt, "@actor", actor.Trim());
                Add(evt, "@year", fiscalYearId);
                await evt.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    /// <summary>
    /// Compensating reversal of a year close (migration 188): the
    /// recorded exception to a closed year, mirroring the period
    /// reopen. A mandatory reason, a REOPEN row in
    /// fiscal_year_events (what re-arms the database trigger) and a
    /// FISCAL_YEAR_REOPEN audit row commit in the same transaction
    /// as the is_closed flip. Periods stay closed — reopening the
    /// year alone lets nothing post; each period still needs its
    /// own audited reopen, and the closing entry is then reversed
    /// through the normal journal-reversal path. Re-closing runs
    /// the full checked engine again (P&amp;L must be re-cleared).
    /// </summary>
    public async Task ReopenFiscalYearAsync(long fiscalYearId, string actor, string reason, CancellationToken cancellationToken = default)
    {
        if (fiscalYearId <= 0) throw new ArgumentOutOfRangeException(nameof(fiscalYearId));
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("Actor is required.", nameof(actor));
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("Reopening a fiscal year requires a recorded reason.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await TableExistsAsync(connection, transaction, "fiscal_year_events", cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Fiscal year events are unavailable; apply migration 188 before reopening a year.");
            string? companyText = null;
            var isClosed = false;
            await using (var check = CreateCommand(connection, transaction,
                "SELECT CAST(company_id AS TEXT), is_closed FROM fiscal_years WHERE fiscal_year_id=@year"))
            {
                Add(check, "@year", fiscalYearId);
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    companyText = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                    isClosed = Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
                }
            }
            if (companyText is null)
                throw new InvalidOperationException("Fiscal year was not found.");
            if (!isClosed)
                throw new InvalidOperationException("Fiscal year is not closed; there is nothing to reopen.");
            await using (var evt = CreateCommand(connection, transaction,
                "INSERT INTO fiscal_year_events (fiscal_year_id, company_id, event_type, actor, reason) " +
                "SELECT fiscal_year_id, company_id, 'REOPEN', @actor, @reason FROM fiscal_years WHERE fiscal_year_id=@year"))
            {
                Add(evt, "@actor", actor.Trim());
                Add(evt, "@reason", reason.Trim());
                Add(evt, "@year", fiscalYearId);
                await evt.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await AuditTx.WriteAsync(connection, transaction, _provider,
                companyText, actor, "FISCAL_YEAR_REOPEN",
                $"Reopened fiscal year {fiscalYearId}: {reason.Trim()}",
                cancellationToken).ConfigureAwait(false);
            await using var update = CreateCommand(connection, transaction,
                "UPDATE fiscal_years SET is_closed=" + (_provider == "PostgreSQL" ? "false" : "0") +
                ",closed_by=NULL,closed_at=NULL WHERE fiscal_year_id=@year AND is_closed=" + (_provider == "PostgreSQL" ? "true" : "1"));
            Add(update, "@year", fiscalYearId);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Fiscal year was not found or is not closed.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false); throw; }
    }

    private async Task EnsureNoDraftsAsync(DbConnection c, DbTransaction t, string predicate, object? period, CancellationToken ct, long? year = null)
    {
        var sql = year.HasValue
            ? "SELECT COUNT(*) FROM journal_entries e JOIN fiscal_years fy ON " + predicate + " WHERE fy.fiscal_year_id=@year AND e.status=0"
            : "SELECT COUNT(*) FROM journal_entries e WHERE " + predicate + " AND e.status=0";
        await using var cmd = CreateCommand(c,t,sql);
        if (year.HasValue) Add(cmd,"@year",year.Value); else Add(cmd,"@period",period ?? DBNull.Value);
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
            throw new InvalidOperationException("Cannot close an accounting period/year while draft journal entries remain.");
    }

    private async Task EnsurePostedJournalsBalancedAsync(DbConnection c, DbTransaction t, string predicate, object? period, CancellationToken ct, long? year = null)
    {
        var sql = year.HasValue
            ? "SELECT COUNT(*) FROM (SELECT e.journal_entry_id FROM journal_entries e JOIN fiscal_years fy ON " + predicate + " LEFT JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id WHERE fy.fiscal_year_id=@year AND e.status IN (1,2) GROUP BY e.journal_entry_id HAVING COUNT(l.journal_entry_line_id)<2 OR ABS(COALESCE(SUM(COALESCE(l.base_debit,l.debit)),0)-COALESCE(SUM(COALESCE(l.base_credit,l.credit)),0))>0.0001) x"
            : "SELECT COUNT(*) FROM (SELECT e.journal_entry_id FROM journal_entries e LEFT JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id WHERE " + predicate + " AND e.status IN (1,2) GROUP BY e.journal_entry_id HAVING COUNT(l.journal_entry_line_id)<2 OR ABS(COALESCE(SUM(COALESCE(l.base_debit,l.debit)),0)-COALESCE(SUM(COALESCE(l.base_credit,l.credit)),0))>0.0001) x";
        await using var cmd = CreateCommand(c,t,sql);
        if (year.HasValue) Add(cmd,"@year",year.Value); else Add(cmd,"@period",period ?? DBNull.Value);
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
            throw new InvalidOperationException("Cannot close accounting period/year: one or more posted journals are unbalanced.");
    }

    private DbConnection CreateConnection() => _provider == "SQLite" ? new SqliteConnection(_connectionString) : new GuardedPgConnection(_connectionString);
    private static DbCommand CreateCommand(DbConnection c, DbTransaction t, string sql) { var cmd=c.CreateCommand(); cmd.Transaction=t; cmd.CommandText=sql; return cmd; }
    private static void Add(DbCommand cmd,string name,object value) { var p=cmd.CreateParameter(); p.ParameterName=name; p.Value=value; cmd.Parameters.Add(p); }
    private object CompanyValue(Guid id) => _provider == "PostgreSQL" ? id : id.ToString();
    private object AccountIdValue(Guid id) => _provider == "PostgreSQL" ? id : id.ToString();
    private object PeriodIdValue(Guid id) => _provider == "PostgreSQL" ? id : id.ToString();
    private object DateValue(DateOnly date) => _provider == "PostgreSQL" ? date : date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    private object BoolValue(bool value) => _provider == "PostgreSQL" ? value : (value ? 1 : 0);
}
