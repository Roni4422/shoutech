using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral Cheque persistence (SQLite + PostgreSQL): parameterized SQL
/// only, company scoping on every statement, single-transaction writes.
/// Lifecycle updates are compare-and-swap on the stored status so a stale
/// caller can never transition a cheque twice.
/// </summary>
public sealed class ChequeRepository : IChequeRepository
{
    private const string Columns =
        "id, direction, cheque_no, bank_name, branch_name, drawer_name, party_account_code, party_name, " +
        "amount, currency_code, exchange_rate, issue_date, due_date, status, portfolio_account_code, " +
        "deposit_bank_account_code, deposit_date, clearance_date, endorsed_to_account_code, bounce_date, " +
        "bounce_reason, fees_amount, journal_entry_id, notes, batch_doc_no, cancel_reason, " +
        "party_kind, party_id, party_code, endorsed_party_id, endorsed_party_code";

    private readonly string _provider;
    private readonly string _connectionString;

    public ChequeRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    internal string Provider => _provider;
    internal string ConnectionString => _connectionString;

    private string NotDeleted => _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";

    public async Task<IReadOnlyList<Cheque>> GetAllAsync(string companyId, string? status = null, string? direction = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var sql = $"SELECT {Columns} FROM cheques WHERE company_id = @company AND {NotDeleted}";
        if (!string.IsNullOrWhiteSpace(status)) sql += " AND status = @status";
        if (!string.IsNullOrWhiteSpace(direction)) sql += " AND direction = @direction";
        // No row cap (standing unlimited-rows rule; CHQ-13: the old
        // LIMIT 1000 silently truncated the register and its totals).
        sql += " ORDER BY due_date, cheque_no";
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(status)) Add(command, "@status", status.Trim());
        if (!string.IsNullOrWhiteSpace(direction)) Add(command, "@direction", direction.Trim());
        var result = new List<Cheque>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadCheque(reader));
        return result;
    }

    public async Task<Cheque?> GetByIdAsync(string companyId, Guid chequeId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (chequeId == Guid.Empty) throw new ArgumentException("Cheque is required.", nameof(chequeId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT {Columns} FROM cheques WHERE company_id = @company AND id = @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(chequeId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadCheque(reader) : null;
    }

    public Task InsertBatchAsync(string companyId, IReadOnlyList<Cheque> cheques, string userId, CancellationToken cancellationToken = default)
        => SaveBatchCoreAsync(companyId, cheques, entries: null, userId, cancellationToken);

    public Task SaveBatchAtomicAsync(string companyId, IReadOnlyList<Cheque> cheques, IReadOnlyList<GlDocumentRequest> entries, string userId, CancellationToken cancellationToken = default)
        => SaveBatchCoreAsync(companyId, cheques, entries, userId, cancellationToken);

    private async Task SaveBatchCoreAsync(string companyId, IReadOnlyList<Cheque> cheques, IReadOnlyList<GlDocumentRequest>? entries, string userId, CancellationToken cancellationToken)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(cheques);
        if (cheques.Count == 0) throw new InvalidOperationException("At least one cheque is required.");
        var outgoing = cheques.Where(c => c.Direction == ChequeDirections.Out).ToList();
        var companyGuid = outgoing.Count == 0
            ? Guid.Empty
            : await ResolveCompanyGuidAsync(companyId, cancellationToken).ConfigureAwait(false);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Three-way-match payment guard (PUR-1022) re-checked
            // inside the insert transaction: direct repository callers
            // cannot bypass the service-level pre-check, and the GL
            // the service posted is compensated on this failure.
            PurchaseMatchPaymentGuard.EnsureChequePaymentsAllowed(
                connection, transaction, _provider, companyId.Trim(), companyGuid,
                outgoing);
            if (entries is not null && entries.Count != cheques.Count)
                throw new InvalidOperationException("Cheque batch entries must parallel the cheques.");
            for (var i = 0; i < cheques.Count; i++)
            {
                var cheque = cheques[i];
                // Duplicate guard inside the transaction (the partial unique
                // index ux_cheques_company_bank_drawer_no is the second line).
                await using var dup = CreateCommand(connection, transaction,
                    $"SELECT COUNT(*) FROM cheques WHERE company_id = @company AND bank_name = @bank AND COALESCE(drawer_name,'') = COALESCE(@drawer,'') AND cheque_no = @no AND {NotDeleted}");
                Add(dup, "@company", companyId.Trim());
                Add(dup, "@bank", cheque.BankName.Trim());
                Add(dup, "@drawer", (object?)NullIfBlank(cheque.DrawerName) ?? DBNull.Value);
                Add(dup, "@no", cheque.ChequeNo.Trim());
                if (Convert.ToInt64(await dup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException(
                        $"Cheque '{cheque.ChequeNo.Trim()}' from drawer '{cheque.DrawerName}' at bank '{cheque.BankName.Trim()}' already exists for this company.");

                // Party link resolution fails closed BEFORE any GL
                // posts: an unknown party code never becomes free text.
                ResolvePartyLink(connection, transaction, companyId.Trim(), cheque);
                if (entries is not null)
                {
                    // ResolvePartyLink normalized blank currency to the
                    // company base; the planned entry captured the raw
                    // (possibly blank) code, so re-stamp it — otherwise
                    // GlPosting would default the journal to SAR while
                    // the party ledger carries the base currency.
                    var entry = entries[i] with { CurrencyCode = cheque.CurrencyCode };
                    var posted = GlPosting.PostInTransaction(
                        connection, transaction, _provider, entry, userId);
                    cheque.JournalEntryId = posted.JournalEntryId;
                }
                else if (!string.IsNullOrWhiteSpace(cheque.PartyCode) && cheque.JournalEntryId is null)
                {
                    throw new InvalidOperationException(
                        $"Cheque '{cheque.ChequeNo.Trim()}' names party '{cheque.PartyCode}' but carries no journal entry; party settlement requires its GL entry.");
                }

                await using var insert = CreateCommand(connection, transaction,
                    $"INSERT INTO cheques ({Columns}, company_id, created_by) VALUES (@id, @direction, @no, @bank, @branch, @drawer, @partyAcc, @partyName, @amount, @currency, @rate, @issue, @due, @status, @portfolio, @depositBank, @depositDate, @clearance, @endorsed, @bounceDate, @bounceReason, @fees, @journal, @notes, @batchDocNo, @cancelReason, @partyKind, @partyId, @partyCode, @endorsedPartyId, @endorsedPartyCode, @company, @user)");
                Bind(insert, companyId, cheque, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                // Party settlement: subledger row + FIFO allocation in
                // the same transaction as GL + cheque, so the invoice
                // settles now and cannot settle again by cash.
                if (cheque.PartyId is long partyId && cheque.JournalEntryId is Guid journalId)
                {
                    var kind = cheque.PartyKind!;
                    var currency = ResolveCurrency(connection, transaction, companyId.Trim(), cheque.CurrencyCode);
                    var (debit, credit) = PartyLedger.SettlementSides(kind, cheque.Amount);
                    var ledgerId = PartyLedger.WriteEntry(
                        connection, transaction, _provider, companyId.Trim(), kind, partyId,
                        "CHQ", null, cheque.ChequeNo,
                        FormatDate(cheque.IssueDate ?? DateOnly.FromDateTime(DateTime.Today)),
                        debit, credit, currency,
                        $"Cheque {cheque.ChequeNo} ({cheque.Direction})",
                        journalId.ToString("D"), cheque.ExchangeRate);
                    PartyLedger.AllocateFifo(
                        connection, transaction, _provider, companyId.Trim(), kind, partyId,
                        ledgerId, cheque.Amount, currency, userId,
                        $"Cheque {cheque.ChequeNo} allocation");
                }
            }
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "CHEQUE_SAVE",
                $"Saved {cheques.Count} {cheques[0].Direction} cheque(s) for company {companyId.Trim()}: {string.Join(", ", cheques.Select(c => c.ChequeNo))}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task UpdateTransitionAsync(string companyId, Cheque cheque, string expectedStatus, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(cheque);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.ChequesTable, cheque.Id.ToString("D"));
            // Re-validate the current status inside the transaction.
            string? current;
            await using (var check = CreateCommand(connection, transaction,
                $"SELECT status FROM cheques WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(cheque.Id));
                var value = await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                current = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            if (current is null)
                throw new InvalidOperationException("Cheque was not found for this company.");
            if (!string.Equals(current, expectedStatus, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Cheque status changed: expected '{expectedStatus}' but the stored status is '{current}'. Refresh and retry.");

            await using var update = CreateCommand(connection, transaction,
                $"UPDATE cheques SET status = @status, deposit_bank_account_code = @depositBank, deposit_date = @depositDate, " +
                $"clearance_date = @clearance, endorsed_to_account_code = @endorsed, bounce_date = @bounceDate, " +
                $"bounce_reason = @bounceReason, fees_amount = @fees, journal_entry_id = @journal, notes = @notes, cancel_reason = @cancelReason, " +
                $"updated_by = @user, updated_at = {NowExpr} " +
                $"WHERE company_id = @company AND id = @id AND status = @expected AND {NotDeleted}");
            Add(update, "@status", cheque.Status);
            Add(update, "@depositBank", (object?)NullIfBlank(cheque.DepositBankAccountCode) ?? DBNull.Value);
            Add(update, "@depositDate", (object?)FormatDate(cheque.DepositDate) ?? DBNull.Value);
            Add(update, "@clearance", (object?)FormatDate(cheque.ClearanceDate) ?? DBNull.Value);
            Add(update, "@endorsed", (object?)NullIfBlank(cheque.EndorsedToAccountCode) ?? DBNull.Value);
            Add(update, "@bounceDate", (object?)FormatDate(cheque.BounceDate) ?? DBNull.Value);
            Add(update, "@bounceReason", (object?)NullIfBlank(cheque.BounceReason) ?? DBNull.Value);
            Add(update, "@fees", cheque.FeesAmount);
            Add(update, "@journal", (object?)(cheque.JournalEntryId?.ToString("D")) ?? DBNull.Value);
            Add(update, "@notes", (object?)NullIfBlank(cheque.Notes) ?? DBNull.Value);
            Add(update, "@cancelReason", (object?)NullIfBlank(cheque.CancelReason) ?? DBNull.Value);
            Add(update, "@user", userId);
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", FormatGuid(cheque.Id));
            Add(update, "@expected", expectedStatus);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Cheque could not be updated (missing, deleted, or status changed).");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "CHEQUE_" + cheque.Status.ToUpperInvariant(),
                $"Cheque {cheque.ChequeNo} ({cheque.Direction}) {expectedStatus} -> {cheque.Status} for company {companyId.Trim()}.",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<Guid> ResolveCompanyGuidAsync(string companyCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new ArgumentException("Company code is required.", nameof(companyCode));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            "SELECT company_id FROM companies WHERE company_code = @code AND is_active = " +
            (_provider == "PostgreSQL" ? "true" : "1") + " AND is_deleted = " + (_provider == "PostgreSQL" ? "false" : "0"));
        Add(command, "@code", companyCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var companyId) || companyId == Guid.Empty)
            throw new InvalidOperationException($"Active company '{companyCode.Trim()}' could not be resolved to a valid database company ID.");
        return companyId;
    }

    public async Task<Guid> ResolveAccountIdAsync(Guid companyGuid, string accountCode, CancellationToken cancellationToken = default)
    {
        if (companyGuid == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyGuid));
        if (string.IsNullOrWhiteSpace(accountCode)) throw new ArgumentException("Account code is required.", nameof(accountCode));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var activePredicate = _provider == "PostgreSQL"
            ? "is_active = true AND is_deleted = false AND is_postable = true"
            : "is_active = 1 AND is_deleted = 0 AND is_postable = 1";
        await using var command = CreateCommand(connection, null,
            $"SELECT account_id FROM chart_of_accounts WHERE company_id = @company AND account_code = @code AND {activePredicate}");
        Add(command, "@company", FormatGuid(companyGuid));
        Add(command, "@code", accountCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var accountId) || accountId == Guid.Empty)
            throw new InvalidOperationException($"Account code '{accountCode.Trim()}' is missing, inactive, deleted, or not postable for this company.");
        return accountId;
    }

    public async Task EnsureChequePaymentsAllowedAsync(string companyId, IReadOnlyList<Cheque> cheques, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(cheques);
        var outgoing = cheques.Where(c => c.Direction == ChequeDirections.Out).ToList();
        if (outgoing.Count == 0) return;
        var companyGuid = await ResolveCompanyGuidAsync(companyId, cancellationToken).ConfigureAwait(false);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        PurchaseMatchPaymentGuard.EnsureChequePaymentsAllowed(
            connection, transaction, _provider, companyId.Trim(), companyGuid, outgoing);
        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public async Task EnsureChequeEndorsementAllowedAsync(string companyId, Cheque cheque, string endorsedToAccountCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(cheque);
        if (string.IsNullOrWhiteSpace(endorsedToAccountCode)) return;
        // The endorsed-to account is the payment account; the cheque's
        // own party name is the original drawer, never the supplier,
        // so only a supplier-specific GL account can identify the
        // payee — a generic payable endorsement fails closed.
        var probe = new Cheque
        {
            Direction = ChequeDirections.Out,
            ChequeNo = cheque.ChequeNo,
            PartyAccountCode = endorsedToAccountCode.Trim(),
            PartyName = null,
            DrawerName = null,
            Amount = cheque.Amount,
            CurrencyCode = cheque.CurrencyCode
        };
        await EnsureChequePaymentsAllowedAsync(companyId, new[] { probe }, cancellationToken).ConfigureAwait(false);
    }

    public async Task EnsureChequeClearanceAllowedAsync(string companyId, Cheque cheque, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(cheque);
        if (cheque.Direction != ChequeDirections.Out) return;
        var companyGuid = await ResolveCompanyGuidAsync(companyId, cancellationToken).ConfigureAwait(false);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var account = cheque.PartyAccountCode?.Trim() ?? string.Empty;
        if (account.Length > 0)
        {
            var supplier = PurchaseMatchPaymentGuard.ResolveChequeSupplier(
                connection, transaction, _provider, companyId.Trim(), companyGuid,
                account, cheque.PartyName ?? cheque.DrawerName, out var isSupplierPayment);
            if (isSupplierPayment
                && PurchaseMatchPaymentGuard.PolicyEnabled(connection, transaction, _provider, companyId.Trim()))
            {
                if (supplier is null)
                    throw new AppError(ErrorCodes.PurchaseMatchPaymentBlocked,
                        $"Cheque '{cheque.ChequeNo}' debits supplier payable account '{account}' but its party name does not identify exactly one supplier, so the three-way-match payment block cannot be verified at clearance.",
                        cheque.ChequeNo,
                        cheque.Amount.ToString("N2", CultureInfo.InvariantCulture),
                        "0", cheque.CurrencyCode);
                PurchaseMatchPaymentGuard.EnsureSupplierPaymentAllowed(
                    connection, transaction, _provider, companyId.Trim(), companyGuid,
                    supplier.Value, cheque.Amount, cheque.CurrencyCode, cheque.ChequeNo,
                    excludeChequeId: cheque.Id);
            }
        }
        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private void Bind(DbCommand command, string companyId, Cheque cheque, string userId)
    {
        Add(command, "@id", FormatGuid(cheque.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@direction", cheque.Direction);
        Add(command, "@no", cheque.ChequeNo.Trim());
        Add(command, "@bank", cheque.BankName.Trim());
        Add(command, "@branch", (object?)NullIfBlank(cheque.BranchName) ?? DBNull.Value);
        Add(command, "@drawer", (object?)NullIfBlank(cheque.DrawerName) ?? DBNull.Value);
        Add(command, "@partyAcc", (object?)NullIfBlank(cheque.PartyAccountCode) ?? DBNull.Value);
        Add(command, "@partyName", (object?)NullIfBlank(cheque.PartyName) ?? DBNull.Value);
        Add(command, "@amount", cheque.Amount);
        Add(command, "@currency", cheque.CurrencyCode.Trim().ToUpperInvariant());
        Add(command, "@rate", cheque.ExchangeRate <= 0 ? 1m : cheque.ExchangeRate);
        Add(command, "@issue", (object?)FormatDate(cheque.IssueDate) ?? DBNull.Value);
        Add(command, "@due", FormatDate(cheque.DueDate));
        Add(command, "@status", cheque.Status);
        Add(command, "@portfolio", (object?)NullIfBlank(cheque.PortfolioAccountCode) ?? DBNull.Value);
        Add(command, "@depositBank", (object?)NullIfBlank(cheque.DepositBankAccountCode) ?? DBNull.Value);
        Add(command, "@depositDate", (object?)FormatDate(cheque.DepositDate) ?? DBNull.Value);
        Add(command, "@clearance", (object?)FormatDate(cheque.ClearanceDate) ?? DBNull.Value);
        Add(command, "@endorsed", (object?)NullIfBlank(cheque.EndorsedToAccountCode) ?? DBNull.Value);
        Add(command, "@bounceDate", (object?)FormatDate(cheque.BounceDate) ?? DBNull.Value);
        Add(command, "@bounceReason", (object?)NullIfBlank(cheque.BounceReason) ?? DBNull.Value);
        Add(command, "@fees", cheque.FeesAmount);
        Add(command, "@journal", (object?)(cheque.JournalEntryId?.ToString("D")) ?? DBNull.Value);
        Add(command, "@notes", (object?)NullIfBlank(cheque.Notes) ?? DBNull.Value);
        Add(command, "@batchDocNo", (object?)NullIfBlank(cheque.BatchDocNo) ?? DBNull.Value);
        Add(command, "@cancelReason", (object?)NullIfBlank(cheque.CancelReason) ?? DBNull.Value);
        Add(command, "@partyKind", (object?)NullIfBlank(cheque.PartyKind) ?? DBNull.Value);
        Add(command, "@partyId", (object?)cheque.PartyId ?? DBNull.Value);
        Add(command, "@partyCode", (object?)NullIfBlank(cheque.PartyCode) ?? DBNull.Value);
        Add(command, "@endorsedPartyId", (object?)cheque.EndorsedPartyId ?? DBNull.Value);
        Add(command, "@endorsedPartyCode", (object?)NullIfBlank(cheque.EndorsedPartyCode) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    public async Task<int> CountByJournalEntryAsync(string companyId, Guid journalEntryId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT COUNT(*) FROM cheques WHERE company_id = @company AND journal_entry_id = @journal AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@journal", journalEntryId.ToString("D"));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <summary>Atomic bounce (P1): status CAS + optional issue-entry
    /// reversal (party-ledger mirror inside GlPosting) + planned GL
    /// entries + audit row in ONE transaction. A collected cheque's
    /// posted CHQ-CLEAR entry is re-verified inside the transaction;
    /// without it the clawback would credit a bank that never
    /// received the money, so the bounce is refused whole.</summary>
    public async Task BounceAtomicAsync(string companyId, Cheque cheque, ChequeBouncePlan plan, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(cheque);
        ArgumentNullException.ThrowIfNull(plan);
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.ChequesTable, cheque.Id.ToString("D"));
            // Re-read the stored row inside the transaction: company
            // isolation + status/direction/amount are the database's
            // truth, never the caller's possibly stale copy.
            string? currentStatus = null, direction = null;
            await using (var check = CreateCommand(connection, transaction,
                $"SELECT status, direction FROM cheques WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(cheque.Id));
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    currentStatus = ReadString(reader, 0);
                    direction = ReadString(reader, 1);
                }
            }
            if (currentStatus is null)
                throw new InvalidOperationException("Cheque was not found for this company.");
            if (!string.Equals(direction, ChequeDirections.In, StringComparison.Ordinal))
                throw new AppError(ErrorCodes.ChequeBounceInvalid,
                    $"Cheque '{cheque.ChequeNo}' cannot bounce: only incoming cheques bounce.",
                    cheque.ChequeNo, "outgoing cheque");
            if (!string.Equals(currentStatus, plan.ExpectedStatus, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Cheque status changed: expected '{plan.ExpectedStatus}' but the stored status is '{currentStatus}'. Refresh and retry.");

            if (plan.ExpectedStatus == ChequeStatuses.Cleared)
            {
                // Collected: the clearance GL must exist (posted,
                // this company, this cheque) before clawing back.
                var hasJournal = PartyLedger.TableExists(connection, transaction, _provider, "journal_entries");
                if (!hasJournal)
                    throw new AppError(ErrorCodes.ChequeBounceInvalid,
                        $"Cheque '{cheque.ChequeNo}' cannot bounce: it is marked collected but has no posted clearance entry, so there is no bank credit to claw back.",
                        cheque.ChequeNo, "no posted clearance entry");
                await using var clearCheck = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM journal_entries WHERE company_id = @company AND source_doc_type = @type AND source_doc_id = @source AND reversal_of_entry_id IS NULL AND status = 1");
                Add(clearCheck, "@company", FormatGuid(plan.CompanyGuid));
                Add(clearCheck, "@type", ChequeSourceTypes.Clear);
                Add(clearCheck, "@source", cheque.Id.ToString("D"));
                if (Convert.ToInt64(await clearCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                    throw new AppError(ErrorCodes.ChequeBounceInvalid,
                        $"Cheque '{cheque.ChequeNo}' cannot bounce: it is marked collected but has no posted clearance entry, so there is no bank credit to claw back.",
                        cheque.ChequeNo, "no posted clearance entry");
            }

            // Status CAS first: a concurrent transition loses here and
            // its GL never posts.
            await using (var update = CreateCommand(connection, transaction,
                $"UPDATE cheques SET status = @status, bounce_date = @bounceDate, bounce_reason = @bounceReason, " +
                $"fees_amount = @fees, updated_by = @user, updated_at = {NowExpr} " +
                $"WHERE company_id = @company AND id = @id AND status = @expected AND {NotDeleted}"))
            {
                Add(update, "@status", ChequeStatuses.Bounced);
                Add(update, "@bounceDate", (object?)FormatDate(cheque.BounceDate) ?? DBNull.Value);
                Add(update, "@bounceReason", (object?)NullIfBlank(cheque.BounceReason) ?? DBNull.Value);
                Add(update, "@fees", cheque.FeesAmount);
                Add(update, "@user", userId);
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", FormatGuid(cheque.Id));
                Add(update, "@expected", plan.ExpectedStatus);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Cheque could not be updated (missing, deleted, or status changed).");
            }

            var reversedIssue = false;
            if (plan.ReverseEntryId is Guid reverseId)
            {
                GlPosting.ReverseInTransaction(connection, transaction, _provider, reverseId, userId, plan.ReversalDetails, allowSettlementReversal: true);
                reversedIssue = true;
            }
            var postedEntries = new List<(GlDocumentRequest Entry, Guid Id)>();
            foreach (var entry in plan.Entries)
                postedEntries.Add((entry, GlPosting.PostInTransaction(connection, transaction, _provider, entry, userId).JournalEntryId));
            // Party subledger mirrors the compensating/clawback/fee
            // party legs; allocations reopen when the settlement itself
            // is clawed back (not for fees, and not when the issue
            // reversal already mirrored + released them).
            MirrorPartyLegs(connection, transaction, companyId.Trim(), cheque,
                postedEntries, releaseSettlement: !reversedIssue, userId);

            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "CHEQUE_BOUNCE",
                $"Cheque {cheque.ChequeNo} bounced from {plan.ExpectedStatus} for company {companyId.Trim()}" +
                (cheque.FeesAmount > 0 ? $", fees {cheque.FeesAmount}" : string.Empty) +
                (string.IsNullOrWhiteSpace(cheque.BounceReason) ? "." : $": {cheque.BounceReason}"),
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Atomic collect/endorse/cancel (the bounce twin):
    /// status CAS + GL effect + audit row in ONE transaction. There
    /// is no claim-then-post window: the CAS runs first inside the
    /// transaction, so a concurrent transition loses before any GL
    /// posts, and a GL failure (unpostable account, closed period,
    /// already-reversed issue entry) rolls the status back with it.
    /// For cancel, whether the issue entry is the cheque's own or a
    /// historical entry shared with siblings is re-read inside the
    /// transaction — a shared entry is never reversed for one cheque;
    /// the planned compensating entry posts instead.</summary>
    public async Task TransitionAtomicAsync(string companyId, Cheque cheque, ChequeTransitionPlan plan, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(cheque);
        ArgumentNullException.ThrowIfNull(plan);
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        if (plan.ReverseOnlyIfUnshared && plan.Entries.Count == 0)
            throw new InvalidOperationException(
                "A shared-entry transition plan must carry a compensating entry; without one a shared issue entry would lose this cheque's GL.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.ChequesTable, cheque.Id.ToString("D"));
            // Re-read the stored row inside the transaction: company
            // isolation + status/direction are the database's truth,
            // never the caller's possibly stale copy.
            string? currentStatus = null, direction = null;
            await using (var check = CreateCommand(connection, transaction,
                $"SELECT status, direction FROM cheques WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(cheque.Id));
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    currentStatus = ReadString(reader, 0);
                    direction = ReadString(reader, 1);
                }
            }
            if (currentStatus is null)
                throw new InvalidOperationException("Cheque was not found for this company.");
            if (!string.Equals(currentStatus, plan.ExpectedStatus, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Cheque status changed: expected '{plan.ExpectedStatus}' but the stored status is '{currentStatus}'. Refresh and retry.");
            if (!IsLegalAtomicTransition(direction, plan.ExpectedStatus, plan.TargetStatus))
                throw new InvalidOperationException(
                    $"Cheque in status '{plan.ExpectedStatus}' ({direction}) cannot move to '{plan.TargetStatus}'.");

            // Cleared-cheque reversal: resolve the cheque's ONE posted
            // CHQ-CLEAR entry inside the transaction (never a caller-
            // supplied id) and refuse while bank reconciliation holds
            // any of its lines — reversing a matched clearance would
            // strand the statement match.
            Guid? clearanceEntryId = null;
            if (plan.ReverseClearanceEntry)
            {
                if (plan.ExpectedStatus != ChequeStatuses.Cleared || plan.Entries.Count != 0)
                    throw new InvalidOperationException(
                        "A clearance-reversal plan must start from Cleared and carry no planned entries.");
                var clearIds = new List<Guid>();
                await using (var clearCheck = CreateCommand(connection, transaction,
                    "SELECT journal_entry_id FROM journal_entries WHERE company_id = @company AND source_doc_type = @type AND source_doc_id = @source AND reversal_of_entry_id IS NULL AND status = 1"))
                {
                    Add(clearCheck, "@company", FormatGuid(plan.CompanyGuid));
                    Add(clearCheck, "@type", ChequeSourceTypes.Clear);
                    Add(clearCheck, "@source", cheque.Id.ToString("D"));
                    await using var reader = await clearCheck.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        clearIds.Add(ReadGuid(reader, 0));
                }
                if (clearIds.Count != 1)
                    throw new InvalidOperationException(
                        $"Cheque '{cheque.ChequeNo}' is marked cleared but has {clearIds.Count} posted clearance entries; reconcile before reversing its clearance.");
                clearanceEntryId = clearIds[0];
                foreach (var (table, column) in new[]
                         {
                             ("bank_reconciliation_marks", "journal_line_key"),
                             ("bank_statement_lines", "matched_journal_line_key")
                         })
                {
                    if (!PartyLedger.TableExists(connection, transaction, _provider, table))
                        continue;
                    await using var matched = CreateCommand(connection, transaction,
                        $"SELECT COUNT(*) FROM {table} WHERE {column} IN " +
                        "(SELECT CAST(journal_entry_line_id AS TEXT) FROM journal_entry_lines WHERE journal_entry_id = @entry)");
                    Add(matched, "@entry", FormatGuid(clearanceEntryId.Value));
                    if (Convert.ToInt64(await matched.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                        throw new InvalidOperationException(
                            $"Cheque '{cheque.ChequeNo}' clearance is matched in bank reconciliation; unmatch it there before reversing the clearance.");
                }
            }

            // Status CAS first: a concurrent transition loses here and
            // its GL never posts. Only the transition fields are
            // written; bounce/fee/journal/notes are never touched.
            await using (var update = CreateCommand(connection, transaction,
                $"UPDATE cheques SET status = @status, deposit_bank_account_code = @depositBank, deposit_date = @depositDate, " +
                $"clearance_date = @clearance, endorsed_to_account_code = @endorsed, cancel_reason = @cancelReason, " +
                $"endorsed_party_id = @endorsedPartyId, endorsed_party_code = @endorsedPartyCode, " +
                $"updated_by = @user, updated_at = {NowExpr} " +
                $"WHERE company_id = @company AND id = @id AND status = @expected AND {NotDeleted}"))
            {
                Add(update, "@status", plan.TargetStatus);
                Add(update, "@depositBank", (object?)NullIfBlank(cheque.DepositBankAccountCode) ?? DBNull.Value);
                Add(update, "@depositDate", (object?)FormatDate(cheque.DepositDate) ?? DBNull.Value);
                Add(update, "@clearance", (object?)FormatDate(cheque.ClearanceDate) ?? DBNull.Value);
                Add(update, "@endorsed", (object?)NullIfBlank(cheque.EndorsedToAccountCode) ?? DBNull.Value);
                Add(update, "@cancelReason", (object?)NullIfBlank(cheque.CancelReason) ?? DBNull.Value);
                Add(update, "@endorsedPartyId", (object?)cheque.EndorsedPartyId ?? DBNull.Value);
                Add(update, "@endorsedPartyCode", (object?)NullIfBlank(cheque.EndorsedPartyCode) ?? DBNull.Value);
                Add(update, "@user", userId);
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", FormatGuid(cheque.Id));
                Add(update, "@expected", plan.ExpectedStatus);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Cheque could not be updated (missing, deleted, or status changed).");
            }

            if (clearanceEntryId is Guid clearId)
                GlPosting.ReverseInTransaction(connection, transaction, _provider, clearId, userId,
                    plan.ReversalDetails, plan.ReversalDate, allowSettlementReversal: true);

            var postPlannedEntries = true;
            if (plan.ReverseEntryId is Guid reverseId)
            {
                var shared = false;
                if (plan.ReverseOnlyIfUnshared)
                {
                    await using var sharing = CreateCommand(connection, transaction,
                        $"SELECT COUNT(*) FROM cheques WHERE company_id = @company AND journal_entry_id = @journal AND {NotDeleted}");
                    Add(sharing, "@company", companyId.Trim());
                    Add(sharing, "@journal", reverseId.ToString("D"));
                    shared = Convert.ToInt64(await sharing.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 1;
                }
                if (!shared)
                {
                    GlPosting.ReverseInTransaction(connection, transaction, _provider, reverseId, userId, plan.ReversalDetails, allowSettlementReversal: true);
                    // The reversal IS the GL effect; the planned
                    // entries are the shared-entry compensation and
                    // must not also post (that would double-count).
                    postPlannedEntries = !plan.ReverseOnlyIfUnshared;
                }
            }
            var postedEntries = new List<(GlDocumentRequest Entry, Guid Id)>();
            if (postPlannedEntries)
                foreach (var entry in plan.Entries)
                    postedEntries.Add((entry, GlPosting.PostInTransaction(connection, transaction, _provider, entry, userId).JournalEntryId));
            if (plan.TargetStatus == ChequeStatuses.Cancelled && postedEntries.Count > 0)
                MirrorPartyLegs(connection, transaction, companyId.Trim(), cheque,
                    postedEntries, releaseSettlement: true, userId);
            if (plan.TargetStatus == ChequeStatuses.Endorsed
                && !string.IsNullOrWhiteSpace(plan.EndorsedPartyCode)
                && postedEntries.Count > 0)
                SettleEndorsedSupplier(connection, transaction, companyId.Trim(), cheque,
                    plan.EndorsedPartyCode!.Trim(), postedEntries[0], userId);

            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                plan.AuditAction, plan.AuditDetails, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The transitions TransitionAtomicAsync may execute.
    /// Deposit (no GL) and bounce (its own atomic path) are excluded
    /// so this executor can never be used to bypass their rules.</summary>
    private static bool IsLegalAtomicTransition(string? direction, string fromStatus, string toStatus) =>
        (direction, fromStatus, toStatus) switch
        {
            (ChequeDirections.In, ChequeStatuses.Deposited, ChequeStatuses.Cleared) => true,
            (ChequeDirections.In, ChequeStatuses.InPortfolio, ChequeStatuses.Endorsed) => true,
            (ChequeDirections.Out, ChequeStatuses.Issued, ChequeStatuses.Cleared) => true,
            (ChequeDirections.Out, ChequeStatuses.Issued, ChequeStatuses.Cancelled) => true,
            (ChequeDirections.In, ChequeStatuses.Cleared, ChequeStatuses.Deposited) => true,
            (ChequeDirections.Out, ChequeStatuses.Cleared, ChequeStatuses.Issued) => true,
            _ => false
        };

    private static Cheque ReadCheque(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Direction = ReadString(reader, 1) ?? ChequeDirections.In,
        ChequeNo = ReadString(reader, 2) ?? string.Empty,
        BankName = ReadString(reader, 3) ?? string.Empty,
        BranchName = ReadString(reader, 4),
        DrawerName = ReadString(reader, 5),
        PartyAccountCode = ReadString(reader, 6),
        PartyName = ReadString(reader, 7),
        Amount = ReadDecimal(reader, 8),
        CurrencyCode = ReadString(reader, 9) ?? string.Empty,
        ExchangeRate = ReadDecimal(reader, 10),
        IssueDate = ReadDate(reader, 11),
        DueDate = ReadDate(reader, 12) ?? DateOnly.FromDateTime(DateTime.Today),
        Status = ReadString(reader, 13) ?? ChequeStatuses.InPortfolio,
        PortfolioAccountCode = ReadString(reader, 14),
        DepositBankAccountCode = ReadString(reader, 15),
        DepositDate = ReadDate(reader, 16),
        ClearanceDate = ReadDate(reader, 17),
        EndorsedToAccountCode = ReadString(reader, 18),
        BounceDate = ReadDate(reader, 19),
        BounceReason = ReadString(reader, 20),
        FeesAmount = ReadDecimal(reader, 21),
        JournalEntryId = Guid.TryParse(ReadString(reader, 22), out var j) ? j : null,
        Notes = ReadString(reader, 23),
        BatchDocNo = ReadString(reader, 24),
        CancelReason = ReadString(reader, 25),
        PartyKind = ReadString(reader, 26),
        PartyId = reader.IsDBNull(27) ? null : Convert.ToInt64(reader.GetValue(27), CultureInfo.InvariantCulture),
        PartyCode = ReadString(reader, 28),
        EndorsedPartyId = reader.IsDBNull(29) ? null : Convert.ToInt64(reader.GetValue(29), CultureInfo.InvariantCulture),
        EndorsedPartyCode = ReadString(reader, 30)
    };

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string? FormatDate(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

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

    private static DateOnly? ReadDate(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return null;
        var value = reader.GetValue(ordinal);
        return value switch
        {
            DateOnly d => d,
            DateTime dt => DateOnly.FromDateTime(dt),
            string s when s.Length >= 10 && DateOnly.TryParse(s[..10], CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }


    /// <summary>Resolves the cheque's party code to the stable ledger id
    /// inside the save transaction (kind C for IN, S for OUT) and
    /// normalizes blank currency to the company base currency. Unknown
    /// party codes fail closed; party-less cheques stay account-only.</summary>
    private void ResolvePartyLink(DbConnection connection, DbTransaction transaction, string companyCode, Cheque cheque)
    {
        cheque.CurrencyCode = ResolveCurrency(connection, transaction, companyCode, cheque.CurrencyCode);
        if (string.IsNullOrWhiteSpace(cheque.PartyCode))
        {
            cheque.PartyKind = null;
            cheque.PartyId = null;
            cheque.PartyCode = null;
            return;
        }
        var kind = cheque.Direction == ChequeDirections.In ? "C" : "S";
        if (!string.IsNullOrWhiteSpace(cheque.PartyKind)
            && !string.Equals(cheque.PartyKind.Trim(), kind, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Cheque '{cheque.ChequeNo.Trim()}' party kind '{cheque.PartyKind}' does not match its {cheque.Direction} direction (expected '{kind}').");
        var ledgerId = PartyLedger.ResolveLedgerId(
            connection, transaction, _provider, companyCode, kind, cheque.PartyCode.Trim());
        if (ledgerId is null)
            throw new InvalidOperationException(
                $"Cheque '{cheque.ChequeNo.Trim()}' party code '{cheque.PartyCode.Trim()}' was not found for this company.");
        cheque.PartyKind = kind;
        cheque.PartyId = ledgerId;
        cheque.PartyCode = cheque.PartyCode.Trim();
    }

    private string ResolveCurrency(DbConnection connection, DbTransaction transaction, string companyCode, string? currencyCode)
    {
        if (!string.IsNullOrWhiteSpace(currencyCode))
            return currencyCode.Trim().ToUpperInvariant();
        using var command = CreateCommand(connection, transaction,
            "SELECT currency_code FROM companies WHERE company_code = @company");
        Add(command, "@company", companyCode.Trim());
        var value = command.ExecuteScalar();
        var baseCurrency = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(baseCurrency))
            throw new InvalidOperationException(
                "The cheque has no currency and the company base currency is not set.");
        return baseCurrency.Trim().ToUpperInvariant();
    }

    /// <summary>Mirrors party-account legs of compensating/clawback/fee
    /// entries into party_ledger (doc_kind CHQ, journal-linked). When
    /// the settlement itself is clawed back (bounce/cancel without an
    /// issue-entry reversal), allocations from the original CHQ row
    /// are released first so invoices reopen. Fee legs mirror without
    /// releasing. Party-less cheques write nothing.</summary>
    private void MirrorPartyLegs(
        DbConnection connection, DbTransaction transaction, string companyCode,
        Cheque cheque, IReadOnlyList<(GlDocumentRequest Entry, Guid Id)> posted,
        bool releaseSettlement, string userId)
    {
        if (cheque.PartyId is not long partyId || string.IsNullOrWhiteSpace(cheque.PartyKind))
            return;
        var partyAccount = cheque.PartyAccountCode?.Trim();
        if (string.IsNullOrWhiteSpace(partyAccount))
            return;
        var currency = ResolveCurrency(connection, transaction, companyCode, cheque.CurrencyCode);
        foreach (var (entry, entryId) in posted)
        {
            var isFee = string.Equals(entry.SourceDocType, ChequeSourceTypes.Fee, StringComparison.Ordinal);
            foreach (var line in entry.Lines)
            {
                if (!string.Equals(line.AccountCode.Trim(), partyAccount, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (releaseSettlement && !isFee)
                    ReleaseOriginalSettlement(connection, transaction, companyCode, cheque, entryId, userId);
                PartyLedger.WriteEntry(
                    connection, transaction, _provider, companyCode, cheque.PartyKind!, partyId,
                    "CHQ", null, cheque.ChequeNo,
                    FormatDate(entry.EntryDate), line.Debit, line.Credit, currency,
                    entry.Description, entryId.ToString("D"), entry.ExchangeRate);
            }
        }
    }

    private void ReleaseOriginalSettlement(
        DbConnection connection, DbTransaction transaction, string companyCode,
        Cheque cheque, Guid reversalJournalId, string userId)
    {
        if (cheque.JournalEntryId is not Guid issueId)
            return;
        using var command = CreateCommand(connection, transaction,
            "SELECT ledger_id FROM party_ledger WHERE company_id = @company AND party_kind = @kind " +
            "AND party_id = @party AND doc_kind = 'CHQ' AND journal_entry_id = @journal");
        Add(command, "@company", companyCode.Trim());
        Add(command, "@kind", cheque.PartyKind!);
        Add(command, "@party", cheque.PartyId!.Value);
        Add(command, "@journal", issueId.ToString("D"));
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
            return;
        PartyLedger.ReleaseAllocationsForLedger(
            connection, transaction, _provider, companyCode,
            Convert.ToInt64(value, CultureInfo.InvariantCulture), reversalJournalId, userId);
    }

    /// <summary>Endorsement to an identified supplier settles that
    /// supplier: party debit + FIFO allocation linked to the
    /// CHQ-ENDORSE entry. The original customer settlement stands.</summary>
    private void SettleEndorsedSupplier(
        DbConnection connection, DbTransaction transaction, string companyCode,
        Cheque cheque, string endorsedPartyCode,
        (GlDocumentRequest Entry, Guid Id) posted, string userId)
    {
        var supplierId = PartyLedger.ResolveLedgerId(
            connection, transaction, _provider, companyCode, "S", endorsedPartyCode);
        if (supplierId is null)
            throw new InvalidOperationException(
                $"Endorsed party code '{endorsedPartyCode}' was not found for this company.");
        cheque.EndorsedPartyId = supplierId;
        cheque.EndorsedPartyCode = endorsedPartyCode;
        using (var update = CreateCommand(connection, transaction,
            $"UPDATE cheques SET endorsed_party_id = @partyId, endorsed_party_code = @partyCode WHERE company_id = @company AND id = @id AND {NotDeleted}"))
        {
            Add(update, "@partyId", supplierId.Value);
            Add(update, "@partyCode", endorsedPartyCode);
            Add(update, "@company", companyCode.Trim());
            Add(update, "@id", FormatGuid(cheque.Id));
            update.ExecuteNonQuery();
        }
        var currency = ResolveCurrency(connection, transaction, companyCode, cheque.CurrencyCode);
        var ledgerId = PartyLedger.WriteEntry(
            connection, transaction, _provider, companyCode, "S", supplierId.Value,
            "CHQ", null, cheque.ChequeNo,
            FormatDate(posted.Entry.EntryDate), cheque.Amount, 0m, currency,
            $"Cheque {cheque.ChequeNo} endorsed", posted.Id.ToString("D"), posted.Entry.ExchangeRate);
        PartyLedger.AllocateFifo(
            connection, transaction, _provider, companyCode, "S", supplierId.Value,
            ledgerId, cheque.Amount, currency, userId,
            $"Cheque {cheque.ChequeNo} endorsement allocation");
    }

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
