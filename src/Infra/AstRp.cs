using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral Fixed Assets persistence (SQLite + PostgreSQL), following
/// the JournalRepository patterns: parameterized SQL only, company scoping,
/// soft deletes, single-transaction writes with rollback. Each asset
/// carries its own asset / accumulated-depreciation / expense accounts
/// and annual rate (migration 207), and its calendar depreciation
/// schedule is persisted on save (backfilled on first read for older
/// assets) so future years are stored, not recomputed from memory.
/// </summary>
public sealed class AssetRepository : IAssetRepository
{
    private const int ListLimit = 500;

    private const string AssetColumns =
        "asset_id, asset_code, asset_name, class_code, purchase_date, cost, salvage_value, " +
        "useful_life_years, depreciation_method, location, status, notes, " +
        "acquisition_account_code, acquisition_journal_id, disposal_date, disposal_proceeds, " +
        "disposal_account_code, disposal_journal_id, asset_account_code, " +
        "accumulated_account_code, expense_account_code, depreciation_rate_percent, asset_kind, " +
        "asset_class_id, branch_code, cost_center_code, custodian";

    private readonly string _provider;
    private readonly string _connectionString;

    public AssetRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    private string NotDeleted => _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
    private string DeletedValue => _provider == "PostgreSQL" ? "true" : "1";
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";

    public async Task<IReadOnlyList<FixedAsset>> GetAllAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT {AssetColumns} FROM fixed_assets WHERE company_id = @company AND {NotDeleted} ORDER BY asset_code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<FixedAsset>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                result.Add(ReadAsset(reader));
        }
        // Assets registered before migration 207 have no stored
        // schedule yet: generate and persist it on first read so
        // future years are in the database from then on.
        await EnsureSchedulesAsync(connection, companyId, result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<IReadOnlyList<FixedAssetScheduleRow>> GetSchedulesAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        // GetAll backfills any missing schedule first.
        _ = await GetAllAsync(companyId, cancellationToken).ConfigureAwait(false);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            """
            SELECT s.asset_id, s.calendar_year, s.depreciation, s.accumulated,
                   s.book_value, s.posted_depreciation, s.journal_entry_id
            FROM fixed_asset_depreciation_schedule s
            JOIN fixed_assets a ON a.company_id = s.company_id AND a.asset_id = s.asset_id
            WHERE s.company_id = @company AND a.is_deleted = @notDeleted
            ORDER BY a.asset_code, s.calendar_year
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@notDeleted", _provider == "PostgreSQL" ? false : 0);
        var result = new List<FixedAssetScheduleRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new FixedAssetScheduleRow(
                ReadGuid(reader, 0),
                Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                ReadDecimal(reader, 2), ReadDecimal(reader, 3), ReadDecimal(reader, 4),
                ReadDecimal(reader, 5), ReadNullableGuid(reader, 6)));
        }
        return result;
    }

    private async Task EnsureSchedulesAsync(
        DbConnection connection, string companyId, IReadOnlyList<FixedAsset> assets,
        CancellationToken cancellationToken)
    {
        if (assets.Count == 0)
            return;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var asset in assets)
            {
                long count;
                await using (var check = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM fixed_asset_depreciation_schedule WHERE company_id = @company AND asset_id = @id"))
                {
                    Add(check, "@company", companyId.Trim());
                    Add(check, "@id", FormatGuid(asset.Id));
                    count = Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                }
                if (count == 0)
                    await PersistScheduleAsync(connection, transaction, companyId, asset, cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Replaces the asset's stored calendar schedule with the
    /// deterministic AssetDepreciation rows (posted amounts are
    /// re-allocated by the posting paths, never here).</summary>
    private async Task PersistScheduleAsync(
        DbConnection connection, DbTransaction transaction, string companyId, FixedAsset asset,
        CancellationToken cancellationToken)
    {
        await using (var delete = CreateCommand(connection, transaction,
            "DELETE FROM fixed_asset_depreciation_schedule WHERE company_id = @company AND asset_id = @id"))
        {
            Add(delete, "@company", companyId.Trim());
            Add(delete, "@id", FormatGuid(asset.Id));
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach (var row in AssetDepreciation.BuildCalendarSchedule(asset))
        {
            await using var insert = CreateCommand(connection, transaction,
                "INSERT INTO fixed_asset_depreciation_schedule (company_id, asset_id, calendar_year, depreciation, accumulated, book_value) VALUES (@company, @id, @year, @dep, @accum, @book)");
            Add(insert, "@company", companyId.Trim());
            Add(insert, "@id", FormatGuid(asset.Id));
            Add(insert, "@year", row.CalendarYear);
            Add(insert, "@dep", row.Depreciation);
            Add(insert, "@accum", row.Accumulated);
            Add(insert, "@book", row.BookValue);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Allocates the GL-posted accumulated figure across the
    /// stored calendar rows (earliest year first) after a depreciation
    /// posting, reversal or disposal, so the persisted schedule shows
    /// exactly how much of each year already reached the ledger.</summary>
    private async Task UpdateSchedulePostedAsync(
        DbConnection connection, DbTransaction transaction, string companyId, Guid assetId,
        decimal postedAccumulated, Guid? journalEntryId, CancellationToken cancellationToken)
    {
        var rows = new List<(int Year, decimal Accumulated)>();
        await using (var load = CreateCommand(connection, transaction,
            "SELECT calendar_year, accumulated FROM fixed_asset_depreciation_schedule WHERE company_id = @company AND asset_id = @id ORDER BY calendar_year"))
        {
            Add(load, "@company", companyId.Trim());
            Add(load, "@id", FormatGuid(assetId));
            await using var reader = await load.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add((Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture), ReadDecimal(reader, 1)));
        }
        var previousDesired = 0m;
        foreach (var (year, accumulated) in rows)
        {
            var desired = Math.Min(accumulated, Math.Max(0m, postedAccumulated));
            var posted = Math.Max(0m, desired - previousDesired);
            previousDesired = desired;
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE fixed_asset_depreciation_schedule SET posted_depreciation = @posted, journal_entry_id = @journal, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND calendar_year = @year");
            Add(update, "@posted", posted);
            Add(update, "@journal", posted > 0 && journalEntryId is Guid j ? j.ToString("D") : DBNull.Value);
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", FormatGuid(assetId));
            Add(update, "@year", year);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SaveAsync(string companyId, FixedAsset asset, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(asset);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.FixedAssetsTable, asset.Id.ToString("D"));
            await using (var dup = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM fixed_assets WHERE company_id = @company AND asset_code = @code AND {NotDeleted} AND asset_id <> @id"))
            {
                Add(dup, "@company", companyId.Trim());
                Add(dup, "@code", asset.Code.Trim());
                Add(dup, "@id", FormatGuid(asset.Id));
                if (Convert.ToInt64(await dup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException($"Asset code '{asset.Code.Trim()}' already exists for this company.");
            }

            FixedAsset? existing = null;
            await using (var check = CreateCommand(connection, transaction,
                $"SELECT {AssetColumns} FROM fixed_assets WHERE company_id = @company AND asset_id = @id AND {NotDeleted}"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(asset.Id));
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    existing = ReadAsset(reader);
            }
            var exists = existing is null ? 0 : 1;

            // GL-state guards (migration 178): Disposed is reached
            // only through DisposeAsync (which posts the disposal
            // journal) and left only through its reversal; under a
            // standing acquisition the capitalized facts (code, cost,
            // purchase date) are frozen — editing them would desync
            // the register from the AST-ACQ journal.
            if (existing is null
                && string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "A new asset cannot be registered as Disposed; register it, post its acquisition, then dispose it.");
            if (existing is not null)
            {
                if (existing.DisposalJournalId is not null
                    || string.Equals(existing.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Asset '{existing.Code}' is disposed and cannot be edited; reverse the disposal first.");
                if (string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Asset '{existing.Code}' cannot be marked Disposed by editing; use Dispose so the disposal journal posts.");
                if (existing.AcquisitionJournalId is not null
                    && (!string.Equals(asset.Code.Trim(), existing.Code, StringComparison.Ordinal)
                        || asset.Cost != existing.Cost
                        || asset.PurchaseDate != existing.PurchaseDate
                        || !string.Equals(AssetDepreciation.AssetAccount(asset),
                               AssetDepreciation.AssetAccount(existing), StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(
                        $"Asset '{existing.Code}' has a posted acquisition; its code, cost, purchase date and asset account cannot change. Reverse the acquisition first.");
                // Under live posted depreciation the schedule inputs are
                // frozen too: editing rate/method/life/salvage or the
                // depreciation accounts would desync the stored
                // schedule and the AST-DEP journals already in the GL.
                var scheduleInputsChanged =
                    asset.SalvageValue != existing.SalvageValue
                    || asset.UsefulLifeYears != existing.UsefulLifeYears
                    || asset.DepreciationRatePercent != existing.DepreciationRatePercent
                    || !string.Equals(asset.DepreciationMethod, existing.DepreciationMethod, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(AssetDepreciation.AccumulatedAccount(asset),
                           AssetDepreciation.AccumulatedAccount(existing), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(AssetDepreciation.ExpenseAccount(asset),
                           AssetDepreciation.ExpenseAccount(existing), StringComparison.OrdinalIgnoreCase);
                if (scheduleInputsChanged)
                {
                    var (guardCompanyGuid, _) = await ResolveCompanyAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
                    if (await LiveDepreciationCountAsync(connection, transaction, guardCompanyGuid, asset.Id, cancellationToken).ConfigureAwait(false) > 0)
                        throw new InvalidOperationException(
                            $"Asset '{existing.Code}' has posted depreciation; its rate, method, life, salvage and depreciation accounts cannot change. Reverse the depreciation first.");
                }
            }

            if (exists == 0)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO fixed_assets (asset_id, company_id, asset_code, asset_name, class_code, purchase_date, cost, salvage_value, useful_life_years, depreciation_method, location, status, notes, asset_account_code, accumulated_account_code, expense_account_code, depreciation_rate_percent, asset_kind, asset_class_id, branch_code, cost_center_code, custodian, created_by) VALUES (@id, @company, @code, @name, @class, @purchase, @cost, @salvage, @life, @method, @location, @status, @notes, @assetAccount, @accumAccount, @expenseAccount, @rate, @kind, @assetClass, @branch, @costCenter, @custodian, @user)");
                Bind(insert, companyId, asset, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE fixed_assets SET asset_code = @code, asset_name = @name, class_code = @class, purchase_date = @purchase, cost = @cost, salvage_value = @salvage, useful_life_years = @life, depreciation_method = @method, location = @location, status = @status, notes = @notes, asset_account_code = @assetAccount, accumulated_account_code = @accumAccount, expense_account_code = @expenseAccount, depreciation_rate_percent = @rate, asset_kind = @kind, asset_class_id = @assetClass, branch_code = @branch, cost_center_code = @costCenter, custodian = @custodian, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND {NotDeleted}");
                Bind(update, companyId, asset, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Asset could not be updated (missing or deleted).");
            }

            // Persist the calendar schedule in the same transaction:
            // future years are stored rows, not a recomputation.
            await PersistScheduleAsync(connection, transaction, companyId, asset, cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                exists == 0 ? "ASSET_CREATED" : "ASSET_UPDATED",
                $"asset={asset.Code.Trim()} cost={asset.Cost.ToString(CultureInfo.InvariantCulture)} status={asset.Status}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task SoftDeleteAsync(string companyId, Guid assetId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireUser(userId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.FixedAssetsTable, assetId.ToString("D"));
            var asset = await LoadAssetAsync(connection, transaction, companyId, assetId, cancellationToken).ConfigureAwait(false);
            // Posted GL history must never lose its register row:
            // reverse acquisition/disposal/depreciation first.
            if (asset.AcquisitionJournalId is not null || asset.DisposalJournalId is not null)
                throw new InvalidOperationException(
                    $"Asset '{asset.Code}' has posted acquisition/disposal journals and cannot be deleted; reverse them first.");
            var (companyGuid, _) = await ResolveCompanyAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            if (await LiveDepreciationCountAsync(connection, transaction, companyGuid, assetId, cancellationToken).ConfigureAwait(false) > 0)
                throw new InvalidOperationException(
                    $"Asset '{asset.Code}' has posted depreciation and cannot be deleted; reverse it first.");
            await using (var schedule = CreateCommand(connection, transaction,
                "DELETE FROM fixed_asset_depreciation_schedule WHERE company_id = @company AND asset_id = @id"))
            {
                Add(schedule, "@company", companyId.Trim());
                Add(schedule, "@id", FormatGuid(assetId));
                await schedule.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await using var command = CreateCommand(connection, transaction,
                $"UPDATE fixed_assets SET is_deleted = {DeletedValue}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND {NotDeleted}");
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(assetId));
            Add(command, "@user", userId.Trim());
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Asset was not found or is already deleted.");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "ASSET_DELETED", $"asset={asset.Code}", cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<string?> PostDepreciationAsync(string companyId, Guid assetId, decimal accumulatedDepreciation, DateOnly asOf, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (assetId == Guid.Empty) throw new ArgumentException("Asset is required.", nameof(assetId));
        if (accumulatedDepreciation <= 0) return null;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.FixedAssetsTable, assetId.ToString("D"));
            var asset = await LoadAssetAsync(connection, transaction, companyId, assetId, cancellationToken).ConfigureAwait(false);
            var assetCode = asset.Code;
            if (string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase)
                || asset.DisposalJournalId is not null)
                throw new InvalidOperationException(
                    $"Depreciation of asset '{assetCode}' cannot be posted while the asset is Disposed; its disposal closed the accumulated figure.");
            var (companyGuid, currency) = await ResolveCompanyAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);

            // Depreciation already posted for this asset: credits on the
            // accumulated-depreciation account across its LIVE AST-DEP
            // entries (reversed entries no longer count — their reversal
            // entries carry the same source link and are excluded by the
            // reversal_of_entry_id filter on the ORIGINAL entry only, so
            // sum signed: posted entries minus their reversals).
            decimal alreadyPosted = 0m;
            await using (var prior = CreateCommand(connection, transaction,
                """
                SELECT COALESCE(SUM(l.credit - l.debit), 0)
                FROM journal_entries e
                JOIN journal_entry_lines l ON l.journal_entry_id = e.journal_entry_id
                JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = e.company_id
                WHERE e.company_id = @company AND e.source_doc_type = 'AST-DEP'
                  AND e.status IN (1, 2) AND e.source_doc_id LIKE @asset AND a.account_code = @accum
                """))
            {
                Add(prior, "@company", FormatGuid(companyGuid));
                Add(prior, "@asset", assetId.ToString("D") + "@%");
                Add(prior, "@accum", AssetDepreciation.AccumulatedAccount(asset));
                alreadyPosted = Convert.ToDecimal(await prior.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            var amount = decimal.Round(accumulatedDepreciation - alreadyPosted, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid, asOf,
                    $"Depreciation {assetCode} to {asOf:yyyy-MM-dd}",
                    "AST-DEP", assetId.ToString("D") + "@" + asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), assetCode,
                    currency, 1m,
                    new List<GlLineRequest>
                    {
                        new(AssetDepreciation.ExpenseAccount(asset), amount, 0m),
                        new(AssetDepreciation.AccumulatedAccount(asset), 0m, amount)
                    }),
                userId);
            await UpdateSchedulePostedAsync(connection, transaction, companyId, assetId,
                alreadyPosted + amount, result.JournalEntryId, cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "ASSET_DEPRECIATION_POSTED",
                $"asset={assetCode} asOf={asOf:yyyy-MM-dd} amount={amount.ToString(CultureInfo.InvariantCulture)} journal={result.DocumentNumber}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result.DocumentNumber;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Reverses one posted depreciation run as a linked compensating
    /// journal in ONE transaction (docs/REVERSAL_MATRIX.md gap):
    /// GlPosting.ReverseInTransaction mirrors the original AST-DEP
    /// entry's stored lines exactly (debit/credit swapped, base
    /// amounts swapped), marks the original Reversed, links the
    /// reversal through reversal_of_entry_id, and writes the journal
    /// audit rows — the mandatory reason rides the original entry's
    /// audit detail. Because PostDepreciationAsync derives the
    /// already-posted figure from the signed GL sum, the pair nets
    /// there too: the asset card's accumulated figure and a later
    /// re-post both see the reversal, with no stored figure to desync.
    /// Guards, all before any write: mandatory reason; asset exists
    /// in the company and is not Disposed (disposal relied on its
    /// book value); the target is a live (Posted, non-reversal)
    /// AST-DEP entry of THIS asset — an already-reversed entry, a
    /// reversal entry, or another asset's entry is refused; only
    /// the LATEST live run may be reversed, because each run posts
    /// the increment over the previous ones (downstream consumption:
    /// reverse in LIFO order). A closed original fiscal period
    /// blocks through ReverseInTransaction, exactly like a journal
    /// voucher reversal.
    /// </summary>
    public async Task<string> ReverseDepreciationAsync(string companyId, Guid assetId, Guid? journalEntryId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (assetId == Guid.Empty) throw new ArgumentException("Asset is required.", nameof(assetId));
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A reversal reason is required.", nameof(reason));
        reason = reason.Trim();
        if (reason.Length > 1000)
            throw new ArgumentException("The reversal reason cannot exceed 1000 characters.", nameof(reason));
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.FixedAssetsTable, assetId.ToString("D"));
            string assetCode;
            string assetStatus;
            await using (var load = CreateCommand(connection, transaction,
                $"SELECT asset_code, status FROM fixed_assets WHERE company_id = @company AND asset_id = @id AND {NotDeleted}"))
            {
                Add(load, "@company", companyId.Trim());
                Add(load, "@id", FormatGuid(assetId));
                await using var reader = await load.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Asset was not found for this company.");
                assetCode = ReadString(reader, 0) ?? string.Empty;
                assetStatus = ReadString(reader, 1) ?? AssetStatuses.Active;
            }
            if (string.Equals(assetStatus, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Depreciation of asset '{assetCode}' cannot be reversed while the asset is Disposed; its disposal relied on the depreciated book value.");

            Guid companyGuid;
            await using (var company = CreateCommand(connection, transaction,
                "SELECT company_id FROM companies WHERE company_code = @code"))
            {
                Add(company, "@code", companyId.Trim());
                var value = await company.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out companyGuid))
                    throw new InvalidOperationException($"Company '{companyId.Trim()}' could not be resolved for GL posting.");
            }

            // Live depreciation runs of this asset, latest first. The
            // source link is '<assetId>@<asOf>' (PostDepreciationAsync);
            // reversal entries carry the same link and are excluded by
            // reversal_of_entry_id, reversed originals by status.
            var liveRuns = new List<Guid>();
            await using (var runs = CreateCommand(connection, transaction,
                """
                SELECT journal_entry_id FROM journal_entries
                WHERE company_id = @company AND source_doc_type = 'AST-DEP'
                  AND source_doc_id LIKE @asset AND status = 1
                  AND reversal_of_entry_id IS NULL
                ORDER BY entry_date DESC, created_at DESC, journal_entry_id DESC
                """))
            {
                Add(runs, "@company", FormatGuid(companyGuid));
                Add(runs, "@asset", assetId.ToString("D") + "@%");
                await using var reader = await runs.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    liveRuns.Add(ReadGuid(reader, 0));
            }

            Guid targetId;
            if (journalEntryId is Guid requested)
            {
                if (!liveRuns.Contains(requested))
                {
                    // Name the actual state: already reversed, a
                    // reversal entry itself, or not this asset's run.
                    string? state = null;
                    await using var probe = CreateCommand(connection, transaction,
                        """
                        SELECT status, reversal_of_entry_id FROM journal_entries
                        WHERE company_id = @company AND source_doc_type = 'AST-DEP'
                          AND source_doc_id LIKE @asset AND journal_entry_id = @id
                        """);
                    Add(probe, "@company", FormatGuid(companyGuid));
                    Add(probe, "@asset", assetId.ToString("D") + "@%");
                    Add(probe, "@id", FormatGuid(requested));
                    await using var reader = await probe.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        var status = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
                        state = !reader.IsDBNull(1)
                            ? "is itself a reversal entry"
                            : status == 2 ? "has already been reversed"
                            : "is not posted";
                    }
                    throw new InvalidOperationException(state is null
                        ? $"Depreciation entry was not found for asset '{assetCode}' in this company."
                        : $"Depreciation entry for asset '{assetCode}' {state} and cannot be reversed.");
                }
                if (liveRuns[0] != requested)
                    throw new InvalidOperationException(
                        $"Only the latest depreciation run of asset '{assetCode}' can be reversed; later runs posted increments over this one. Reverse them first, latest to earliest.");
                targetId = requested;
            }
            else
            {
                if (liveRuns.Count == 0)
                    throw new InvalidOperationException(
                        $"Asset '{assetCode}' has no live posted depreciation to reverse (none posted, or every run already reversed).");
                targetId = liveRuns[0];
            }

            var reversalId = GlPosting.ReverseInTransaction(
                connection, transaction, _provider, targetId, userId.Trim(),
                $"Depreciation reversal for asset {assetCode}. Reason: {reason}");

            // The stored schedule's posted allocation drops by the
            // reversed run, matching the signed GL figure.
            var assetAfter = await LoadAssetAsync(connection, transaction, companyId, assetId, cancellationToken).ConfigureAwait(false);
            var postedAfter = await AlreadyPostedDepreciationAsync(
                connection, transaction, companyGuid, assetId,
                AssetDepreciation.AccumulatedAccount(assetAfter), cancellationToken).ConfigureAwait(false);
            await UpdateSchedulePostedAsync(connection, transaction, companyId, assetId,
                postedAfter, null, cancellationToken).ConfigureAwait(false);

            string? documentNumber;
            await using (var doc = CreateCommand(connection, transaction,
                "SELECT document_number FROM journal_entries WHERE journal_entry_id = @id"))
            {
                Add(doc, "@id", FormatGuid(reversalId));
                var value = await doc.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                documentNumber = value is null or DBNull
                    ? null
                    : Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return documentNumber ?? reversalId.ToString("D");
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Posts the acquisition journal (migration 178): Dr fixed assets
    /// (1102) / Cr the counterpart the user names — payable (2201) for
    /// a credit purchase, cash/bank (131/132) when paid at once, or
    /// opening equity (2104) for an opening/contributed asset — at
    /// cost on the purchase date, in ONE transaction with the register
    /// update and the security-audit row. Guards before any write:
    /// asset live in this company, not Disposed, no acquisition
    /// already standing (the register journal id, backed by
    /// GlPosting's one-live-entry-per-source guard on AST-ACQ), cost
    /// positive, counterpart not the fixed-asset/accumulated accounts
    /// themselves. Until this posts, the register was only a list:
    /// depreciation credited 1190 for an asset 1102 never carried.
    /// </summary>
    public async Task<string> PostAcquisitionAsync(string companyId, Guid assetId, string counterpartAccountCode, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (assetId == Guid.Empty) throw new ArgumentException("Asset is required.", nameof(assetId));
        var counterpart = RequireAccountCode(counterpartAccountCode, "acquisition counterpart");
        RequireUser(userId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.FixedAssetsTable, assetId.ToString("D"));
            var asset = await LoadAssetAsync(connection, transaction, companyId, assetId, cancellationToken).ConfigureAwait(false);
            if (string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase)
                || asset.DisposalJournalId is not null)
                throw new InvalidOperationException($"Asset '{asset.Code}' is disposed; its acquisition cannot be posted.");
            if (asset.AcquisitionJournalId is not null)
                throw new InvalidOperationException($"Asset '{asset.Code}' already has a posted acquisition; reverse it before posting another.");
            if (asset.Cost <= 0)
                throw new InvalidOperationException($"Asset '{asset.Code}' has no positive cost to capitalize.");
            if (string.Equals(counterpart, AssetDepreciation.AssetAccount(asset), StringComparison.OrdinalIgnoreCase)
                || string.Equals(counterpart, AssetDepreciation.AccumulatedAccount(asset), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"The acquisition counterpart cannot be asset '{asset.Code}'s own asset or accumulated-depreciation account.");
            var (companyGuid, currency) = await ResolveCompanyAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid, asset.PurchaseDate,
                    $"Asset acquisition {asset.Code} {asset.Name}",
                    "AST-ACQ", assetId.ToString("D"), asset.Code,
                    currency, 1m,
                    new List<GlLineRequest>
                    {
                        new(AssetDepreciation.AssetAccount(asset), asset.Cost, 0m),
                        new(counterpart, 0m, asset.Cost)
                    }),
                userId.Trim());
            await UpdateAssetGlStateAsync(connection, transaction, companyId, assetId,
                "acquisition_account_code = @account, acquisition_journal_id = @journal",
                counterpart, result.JournalEntryId, userId, cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "ASSET_ACQUISITION_POSTED",
                $"asset={asset.Code} cost={asset.Cost.ToString(CultureInfo.InvariantCulture)} counterpart={counterpart} journal={result.DocumentNumber}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result.DocumentNumber;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Reverses the standing acquisition as a linked
    /// compensating journal and clears the acquisition state, in one
    /// transaction. Downstream consumption blocks it: a standing
    /// disposal or any live depreciation must be reversed first, so
    /// 1190 never carries depreciation for an asset 1102 dropped.</summary>
    public async Task<string> ReverseAcquisitionAsync(string companyId, Guid assetId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (assetId == Guid.Empty) throw new ArgumentException("Asset is required.", nameof(assetId));
        reason = RequireReason(reason);
        RequireUser(userId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.FixedAssetsTable, assetId.ToString("D"));
            var asset = await LoadAssetAsync(connection, transaction, companyId, assetId, cancellationToken).ConfigureAwait(false);
            if (asset.AcquisitionJournalId is not Guid journalId)
                throw new InvalidOperationException($"Asset '{asset.Code}' has no posted acquisition to reverse.");
            if (asset.DisposalJournalId is not null)
                throw new InvalidOperationException($"Asset '{asset.Code}' is disposed; reverse the disposal before reversing its acquisition.");
            var (companyGuid, _) = await ResolveCompanyAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            if (await LiveDepreciationCountAsync(connection, transaction, companyGuid, assetId, cancellationToken).ConfigureAwait(false) > 0)
                throw new InvalidOperationException($"Asset '{asset.Code}' has posted depreciation; reverse it before reversing the acquisition.");
            var reversalId = GlPosting.ReverseInTransaction(connection, transaction, _provider,
                journalId, userId.Trim(),
                $"Asset acquisition reversal for {asset.Code}. Reason: {reason}");
            await UpdateAssetGlStateAsync(connection, transaction, companyId, assetId,
                "acquisition_account_code = NULL, acquisition_journal_id = NULL",
                null, null, userId, cancellationToken).ConfigureAwait(false);
            var documentNumber = await JournalDocumentNumberAsync(connection, transaction, reversalId, cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "ASSET_ACQUISITION_REVERSED",
                $"asset={asset.Code} journal={documentNumber} reason={reason}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return documentNumber;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Disposes the asset in ONE transaction (migration 178): any
    /// unposted depreciation increment to the disposal date posts
    /// first (AST-DEP, same derivation as PostDepreciationAsync), then
    /// the disposal journal — Dr accumulated depreciation (1190) for
    /// the full accumulated figure, Dr the proceeds account for the
    /// proceeds, Dr loss / Cr gain on disposal (307, falling back to
    /// 518 / 306 on charts without it), Cr fixed assets (1102) at
    /// cost — and the register flips to Disposed with the disposal
    /// state recorded. Guards: acquisition must stand (1102 must
    /// carry the asset before it can leave), not already disposed,
    /// disposal not before purchase, proceeds not negative, and
    /// depreciation already posted beyond the disposal-date figure
    /// blocks (reverse the excess first) instead of disposing at a
    /// book value the GL does not hold.
    /// </summary>
    public async Task<string> DisposeAsync(string companyId, Guid assetId, DateOnly disposalDate, decimal proceeds, string proceedsAccountCode, decimal accumulatedDepreciation, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (assetId == Guid.Empty) throw new ArgumentException("Asset is required.", nameof(assetId));
        var proceedsAccount = RequireAccountCode(proceedsAccountCode, "disposal proceeds");
        if (proceeds < 0)
            throw new ArgumentException("Disposal proceeds cannot be negative.", nameof(proceeds));
        proceeds = decimal.Round(proceeds, 2, MidpointRounding.AwayFromZero);
        accumulatedDepreciation = decimal.Round(accumulatedDepreciation, 2, MidpointRounding.AwayFromZero);
        RequireUser(userId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.FixedAssetsTable, assetId.ToString("D"));
            var asset = await LoadAssetAsync(connection, transaction, companyId, assetId, cancellationToken).ConfigureAwait(false);
            if (string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase)
                || asset.DisposalJournalId is not null)
                throw new InvalidOperationException($"Asset '{asset.Code}' is already disposed.");
            if (asset.AcquisitionJournalId is null)
                throw new InvalidOperationException(
                    $"Asset '{asset.Code}' has no posted acquisition; post the acquisition (opening equity for a legacy asset) before disposing it, so the fixed-asset account carries it.");
            if (disposalDate < asset.PurchaseDate)
                throw new InvalidOperationException($"Asset '{asset.Code}' cannot be disposed before its purchase date.");
            if (accumulatedDepreciation < 0 || accumulatedDepreciation > asset.Cost)
                throw new InvalidOperationException($"Accumulated depreciation for asset '{asset.Code}' is outside its cost.");
            var (companyGuid, currency) = await ResolveCompanyAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);

            var alreadyPosted = await AlreadyPostedDepreciationAsync(
                connection, transaction, companyGuid, assetId,
                AssetDepreciation.AccumulatedAccount(asset), cancellationToken).ConfigureAwait(false);
            var increment = accumulatedDepreciation - alreadyPosted;
            if (increment < 0)
                throw new InvalidOperationException(
                    $"Asset '{asset.Code}' has more depreciation posted ({alreadyPosted.ToString(CultureInfo.InvariantCulture)}) than accumulated at the disposal date ({accumulatedDepreciation.ToString(CultureInfo.InvariantCulture)}); reverse the excess depreciation first.");
            if (increment > 0)
            {
                GlPosting.PostInTransaction(connection, transaction, _provider,
                    new GlDocumentRequest(companyGuid, disposalDate,
                        $"Depreciation {asset.Code} to {disposalDate:yyyy-MM-dd}",
                        "AST-DEP", assetId.ToString("D") + "@" + disposalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), asset.Code,
                        currency, 1m,
                        new List<GlLineRequest>
                        {
                            new(AssetDepreciation.ExpenseAccount(asset), increment, 0m),
                            new(AssetDepreciation.AccumulatedAccount(asset), 0m, increment)
                        }),
                    userId.Trim());
            }

            var bookValue = asset.Cost - accumulatedDepreciation;
            var gain = proceeds - bookValue;
            var lines = new List<GlLineRequest>();
            if (accumulatedDepreciation > 0)
                lines.Add(new GlLineRequest(AssetDepreciation.AccumulatedAccount(asset), accumulatedDepreciation, 0m));
            if (proceeds > 0)
                lines.Add(new GlLineRequest(proceedsAccount, proceeds, 0m));
            if (gain > 0)
                lines.Add(new GlLineRequest(
                    ResolveDisposalResultAccount(connection, transaction, companyGuid, gain: true), 0m, gain));
            else if (gain < 0)
                lines.Add(new GlLineRequest(
                    ResolveDisposalResultAccount(connection, transaction, companyGuid, gain: false), -gain, 0m));
            lines.Add(new GlLineRequest(AssetDepreciation.AssetAccount(asset), 0m, asset.Cost));

            var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid, disposalDate,
                    $"Asset disposal {asset.Code} {asset.Name}",
                    "AST-DISP", assetId.ToString("D"), asset.Code,
                    currency, 1m, lines),
                userId.Trim());

            await using (var update = CreateCommand(connection, transaction,
                $"UPDATE fixed_assets SET status = @status, disposal_date = @date, disposal_proceeds = @proceeds, disposal_account_code = @account, disposal_journal_id = @journal, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND {NotDeleted}"))
            {
                Add(update, "@status", AssetStatuses.Disposed);
                Add(update, "@date", disposalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(update, "@proceeds", proceeds);
                Add(update, "@account", proceedsAccount);
                Add(update, "@journal", result.JournalEntryId.ToString("D"));
                Add(update, "@user", userId.Trim());
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", FormatGuid(assetId));
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Asset could not be updated (missing or deleted).");
            }
            // Stored schedule ends at disposal: later years are
            // removed and the disposal year carries only the
            // depreciation up to the disposal date.
            await using (var truncate = CreateCommand(connection, transaction,
                "DELETE FROM fixed_asset_depreciation_schedule WHERE company_id = @company AND asset_id = @id AND calendar_year > @year"))
            {
                Add(truncate, "@company", companyId.Trim());
                Add(truncate, "@id", FormatGuid(assetId));
                Add(truncate, "@year", disposalDate.Year);
                await truncate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            var priorYearAccumulated = disposalDate.Year > asset.PurchaseDate.Year
                ? AssetDepreciation.Accumulated(asset, new DateOnly(disposalDate.Year - 1, 12, 31))
                : 0m;
            await using (var adjust = CreateCommand(connection, transaction,
                $"UPDATE fixed_asset_depreciation_schedule SET depreciation = @dep, accumulated = @accum, book_value = @book, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND calendar_year = @year"))
            {
                Add(adjust, "@dep", accumulatedDepreciation - priorYearAccumulated);
                Add(adjust, "@accum", accumulatedDepreciation);
                Add(adjust, "@book", bookValue);
                Add(adjust, "@company", companyId.Trim());
                Add(adjust, "@id", FormatGuid(assetId));
                Add(adjust, "@year", disposalDate.Year);
                await adjust.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await UpdateSchedulePostedAsync(connection, transaction, companyId, assetId,
                accumulatedDepreciation, result.JournalEntryId, cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "ASSET_DISPOSED",
                $"asset={asset.Code} date={disposalDate:yyyy-MM-dd} proceeds={proceeds.ToString(CultureInfo.InvariantCulture)} account={proceedsAccount} accumulated={accumulatedDepreciation.ToString(CultureInfo.InvariantCulture)} gainLoss={gain.ToString(CultureInfo.InvariantCulture)} journal={result.DocumentNumber}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result.DocumentNumber;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Reverses the standing disposal as a linked
    /// compensating journal, restores Active and clears the disposal
    /// state, in one transaction. Depreciation posted up to the
    /// disposal date stays (it was real for the holding period).</summary>
    public async Task<string> ReverseDisposalAsync(string companyId, Guid assetId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (assetId == Guid.Empty) throw new ArgumentException("Asset is required.", nameof(assetId));
        reason = RequireReason(reason);
        RequireUser(userId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.FixedAssetsTable, assetId.ToString("D"));
            var asset = await LoadAssetAsync(connection, transaction, companyId, assetId, cancellationToken).ConfigureAwait(false);
            if (asset.DisposalJournalId is not Guid journalId)
                throw new InvalidOperationException($"Asset '{asset.Code}' has no posted disposal to reverse.");
            var reversalId = GlPosting.ReverseInTransaction(connection, transaction, _provider,
                journalId, userId.Trim(),
                $"Asset disposal reversal for {asset.Code}. Reason: {reason}");
            await using (var update = CreateCommand(connection, transaction,
                $"UPDATE fixed_assets SET status = @status, disposal_date = NULL, disposal_proceeds = NULL, disposal_account_code = NULL, disposal_journal_id = NULL, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND {NotDeleted}"))
            {
                Add(update, "@status", AssetStatuses.Active);
                Add(update, "@user", userId.Trim());
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", FormatGuid(assetId));
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Asset could not be updated (missing or deleted).");
            }
            // Full future schedule is restored with the asset.
            await PersistScheduleAsync(connection, transaction, companyId, asset, cancellationToken).ConfigureAwait(false);
            var (reverseCompanyGuid, _) = await ResolveCompanyAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
            var postedAfterReverse = await AlreadyPostedDepreciationAsync(
                connection, transaction, reverseCompanyGuid, assetId,
                AssetDepreciation.AccumulatedAccount(asset), cancellationToken).ConfigureAwait(false);
            await UpdateSchedulePostedAsync(connection, transaction, companyId, assetId,
                postedAfterReverse, null, cancellationToken).ConfigureAwait(false);
            var documentNumber = await JournalDocumentNumberAsync(connection, transaction, reversalId, cancellationToken).ConfigureAwait(false);
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "ASSET_DISPOSAL_REVERSED",
                $"asset={asset.Code} journal={documentNumber} reason={reason}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return documentNumber;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private string ResolveDisposalResultAccount(
        DbConnection connection, DbTransaction transaction, Guid companyGuid, bool gain)
    {
        if (GlPosting.TryResolveAccount(connection, transaction, _provider, companyGuid, GlAccounts.GainOnDisposal) is not null)
            return GlAccounts.GainOnDisposal;
        var fallback = gain ? GlAccounts.OtherIncome : GlAccounts.MiscellaneousExpenses;
        if (GlPosting.TryResolveAccount(connection, transaction, _provider, companyGuid, fallback) is not null)
            return fallback;
        // Neither resolves: return the canonical code so GlPosting
        // refuses naming the account the company must create.
        return GlAccounts.GainOnDisposal;
    }

    private async Task<FixedAsset> LoadAssetAsync(
        DbConnection connection, DbTransaction transaction, string companyId, Guid assetId,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            $"SELECT {AssetColumns} FROM fixed_assets WHERE company_id = @company AND asset_id = @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(assetId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Asset was not found for this company.");
        return ReadAsset(reader);
    }

    private async Task<(Guid CompanyGuid, string Currency)> ResolveCompanyAsync(
        DbConnection connection, DbTransaction transaction, string companyId,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT company_id, currency_code FROM companies WHERE company_code = @code");
        Add(command, "@code", companyId.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            || !Guid.TryParse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture), out var companyGuid))
            throw new InvalidOperationException($"Company '{companyId.Trim()}' could not be resolved for GL posting.");
        var currency = ReadString(reader, 1);
        return (companyGuid, CoCur.Normalize(currency));
    }

    private async Task<decimal> AlreadyPostedDepreciationAsync(
        DbConnection connection, DbTransaction transaction, Guid companyGuid, Guid assetId,
        string accumulatedAccountCode, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            """
            SELECT COALESCE(SUM(l.credit - l.debit), 0)
            FROM journal_entries e
            JOIN journal_entry_lines l ON l.journal_entry_id = e.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = e.company_id
            WHERE e.company_id = @company AND e.source_doc_type = 'AST-DEP'
              AND e.status IN (1, 2) AND e.source_doc_id LIKE @asset AND a.account_code = @accum
            """);
        Add(command, "@company", FormatGuid(companyGuid));
        Add(command, "@asset", assetId.ToString("D") + "@%");
        Add(command, "@accum", accumulatedAccountCode);
        return Convert.ToDecimal(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    private async Task<long> LiveDepreciationCountAsync(
        DbConnection connection, DbTransaction transaction, Guid companyGuid, Guid assetId,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            """
            SELECT COUNT(*) FROM journal_entries
            WHERE company_id = @company AND source_doc_type = 'AST-DEP'
              AND source_doc_id LIKE @asset AND status = 1
              AND reversal_of_entry_id IS NULL
            """);
        Add(command, "@company", FormatGuid(companyGuid));
        Add(command, "@asset", assetId.ToString("D") + "@%");
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    private async Task UpdateAssetGlStateAsync(
        DbConnection connection, DbTransaction transaction, string companyId, Guid assetId,
        string assignments, string? accountCode, Guid? journalId, string userId,
        CancellationToken cancellationToken)
    {
        await using var update = CreateCommand(connection, transaction,
            $"UPDATE fixed_assets SET {assignments}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND {NotDeleted}");
        if (accountCode is not null) Add(update, "@account", accountCode);
        if (journalId is not null) Add(update, "@journal", journalId.Value.ToString("D"));
        Add(update, "@user", userId.Trim());
        Add(update, "@company", companyId.Trim());
        Add(update, "@id", FormatGuid(assetId));
        if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Asset could not be updated (missing or deleted).");
    }

    private async Task<string> JournalDocumentNumberAsync(
        DbConnection connection, DbTransaction transaction, Guid journalId,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT document_number FROM journal_entries WHERE journal_entry_id = @id");
        Add(command, "@id", FormatGuid(journalId));
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull
            ? journalId.ToString("D")
            : Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }

    private static string RequireAccountCode(string? accountCode, string role)
    {
        if (string.IsNullOrWhiteSpace(accountCode))
            throw new ArgumentException($"The {role} account is required.", nameof(accountCode));
        var code = accountCode.Trim();
        if (code is GlAccounts.FixedAssets or GlAccounts.AccumulatedDepreciation)
            throw new ArgumentException(
                $"The {role} account cannot be the fixed-asset or accumulated-depreciation account.", nameof(accountCode));
        return code;
    }

    private static string RequireReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A reversal reason is required.", nameof(reason));
        reason = reason.Trim();
        if (reason.Length > 1000)
            throw new ArgumentException("The reversal reason cannot exceed 1000 characters.", nameof(reason));
        return reason;
    }

    private static void RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
    }

    private static FixedAsset ReadAsset(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        Code = ReadString(reader, 1) ?? string.Empty,
        Name = ReadString(reader, 2) ?? string.Empty,
        Class = ReadString(reader, 3),
        PurchaseDate = ReadDate(reader, 4) ?? DateOnly.FromDateTime(AppClock.Today),
        Cost = ReadDecimal(reader, 5),
        SalvageValue = ReadDecimal(reader, 6),
        UsefulLifeYears = Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
        DepreciationMethod = ReadString(reader, 8) ?? DepreciationMethods.StraightLine,
        Location = ReadString(reader, 9),
        Status = ReadString(reader, 10) ?? AssetStatuses.Active,
        Notes = ReadString(reader, 11),
        AcquisitionAccountCode = ReadString(reader, 12),
        AcquisitionJournalId = ReadNullableGuid(reader, 13),
        DisposalDate = ReadDate(reader, 14),
        DisposalProceeds = reader.IsDBNull(15) ? null : ReadDecimal(reader, 15),
        DisposalAccountCode = ReadString(reader, 16),
        DisposalJournalId = ReadNullableGuid(reader, 17),
        AssetAccountCode = ReadString(reader, 18),
        AccumulatedAccountCode = ReadString(reader, 19),
        ExpenseAccountCode = ReadString(reader, 20),
        DepreciationRatePercent = reader.IsDBNull(21) ? null : ReadDecimal(reader, 21),
        Kind = ReadString(reader, 22) ?? AssetKinds.Fixed,
        AssetClassId = ReadNullableGuid(reader, 23),
        BranchCode = ReadString(reader, 24),
        CostCenterCode = ReadString(reader, 25),
        Custodian = ReadString(reader, 26)
    };

    private static Guid? ReadNullableGuid(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return null;
        var value = reader.GetValue(ordinal);
        return value switch
        {
            Guid g => g,
            string text when Guid.TryParse(text, out var parsed) => parsed,
            _ => null
        };
    }

    private void Bind(DbCommand command, string companyId, FixedAsset asset, string userId)
    {
        Add(command, "@id", FormatGuid(asset.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", asset.Code.Trim());
        Add(command, "@name", asset.Name.Trim());
        Add(command, "@class", (object?)NullIfBlank(asset.Class) ?? DBNull.Value);
        Add(command, "@purchase", asset.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@cost", asset.Cost);
        Add(command, "@salvage", asset.SalvageValue);
        Add(command, "@life", asset.UsefulLifeYears);
        Add(command, "@method", asset.DepreciationMethod);
        Add(command, "@location", (object?)NullIfBlank(asset.Location) ?? DBNull.Value);
        Add(command, "@status", asset.Status);
        Add(command, "@notes", (object?)NullIfBlank(asset.Notes) ?? DBNull.Value);
        Add(command, "@assetAccount", AssetDepreciation.AssetAccount(asset));
        Add(command, "@accumAccount", AssetDepreciation.AccumulatedAccount(asset));
        Add(command, "@expenseAccount", AssetDepreciation.ExpenseAccount(asset));
        Add(command, "@rate", (object?)asset.DepreciationRatePercent ?? DBNull.Value);
        Add(command, "@kind", string.IsNullOrWhiteSpace(asset.Kind) ? AssetKinds.Fixed : asset.Kind.Trim());
        Add(command, "@assetClass", (object?)FormatNullableGuid(asset.AssetClassId) ?? DBNull.Value);
        Add(command, "@branch", (object?)NullIfBlank(asset.BranchCode) ?? DBNull.Value);
        Add(command, "@costCenter", (object?)NullIfBlank(asset.CostCenterCode) ?? DBNull.Value);
        Add(command, "@custodian", (object?)NullIfBlank(asset.Custodian) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    // ------------------------------------------------ Asset classes (224)

    public async Task<IReadOnlyList<AssetClass>> GetAssetClassesAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, code, name_en, name_ar, depreciation_method, useful_life_years, salvage_pct, asset_account_code, accumulated_account_code, expense_account_code, is_active FROM asset_classes WHERE company_id = @company AND {NotDeleted} ORDER BY code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<AssetClass>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new AssetClass
            {
                Id = ReadGuid(reader, 0),
                Code = ReadString(reader, 1) ?? string.Empty,
                NameEn = ReadString(reader, 2) ?? string.Empty,
                NameAr = ReadString(reader, 3),
                DepreciationMethod = ReadString(reader, 4) ?? DepreciationMethods.StraightLine,
                UsefulLifeYears = Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
                SalvagePct = ReadDecimal(reader, 6),
                AssetAccountCode = ReadString(reader, 7),
                AccumulatedAccountCode = ReadString(reader, 8),
                ExpenseAccountCode = ReadString(reader, 9),
                IsActive = Convert.ToBoolean(reader.GetValue(10), CultureInfo.InvariantCulture)
            });
        return result;
    }

    public async Task SaveAssetClassAsync(string companyId, AssetClass assetClass, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireUser(userId);
        ArgumentNullException.ThrowIfNull(assetClass);
        if (string.IsNullOrWhiteSpace(assetClass.Code) || string.IsNullOrWhiteSpace(assetClass.NameEn))
            throw new InvalidOperationException("Asset class code and name are required.");
        if (assetClass.UsefulLifeYears <= 0)
            throw new InvalidOperationException("Asset class useful life must be positive.");
        if (assetClass.SalvagePct is < 0m or > 100m)
            throw new InvalidOperationException("Asset class salvage percent must be between 0 and 100.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var dup = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM asset_classes WHERE company_id = @company AND code = @code AND {NotDeleted} AND id <> @id");
            Add(dup, "@company", companyId.Trim());
            Add(dup, "@code", assetClass.Code.Trim());
            Add(dup, "@id", FormatGuid(assetClass.Id));
            if (Convert.ToInt64(await dup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                throw new InvalidOperationException($"Asset class code '{assetClass.Code.Trim()}' already exists.");
            await using var existsCmd = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM asset_classes WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(existsCmd, "@company", companyId.Trim());
            Add(existsCmd, "@id", FormatGuid(assetClass.Id));
            var exists = Convert.ToInt64(await existsCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0;
            var sql = exists
                ? $"UPDATE asset_classes SET code = @code, name_en = @nameEn, name_ar = @nameAr, depreciation_method = @method, useful_life_years = @life, salvage_pct = @salvagePct, asset_account_code = @assetAccount, accumulated_account_code = @accumAccount, expense_account_code = @expenseAccount, is_active = @isActive, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}"
                : "INSERT INTO asset_classes (id, company_id, code, name_en, name_ar, depreciation_method, useful_life_years, salvage_pct, asset_account_code, accumulated_account_code, expense_account_code, is_active, created_by) VALUES (@id, @company, @code, @nameEn, @nameAr, @method, @life, @salvagePct, @assetAccount, @accumAccount, @expenseAccount, @isActive, @user)";
            await using var command = CreateCommand(connection, transaction, sql);
            Add(command, "@id", FormatGuid(assetClass.Id));
            Add(command, "@company", companyId.Trim());
            Add(command, "@code", assetClass.Code.Trim());
            Add(command, "@nameEn", assetClass.NameEn.Trim());
            Add(command, "@nameAr", (object?)NullIfBlank(assetClass.NameAr) ?? DBNull.Value);
            Add(command, "@method", assetClass.DepreciationMethod);
            Add(command, "@life", assetClass.UsefulLifeYears);
            Add(command, "@salvagePct", assetClass.SalvagePct);
            Add(command, "@assetAccount", (object?)NullIfBlank(assetClass.AssetAccountCode) ?? DBNull.Value);
            Add(command, "@accumAccount", (object?)NullIfBlank(assetClass.AccumulatedAccountCode) ?? DBNull.Value);
            Add(command, "@expenseAccount", (object?)NullIfBlank(assetClass.ExpenseAccountCode) ?? DBNull.Value);
            Add(command, "@isActive", _provider == "PostgreSQL" ? assetClass.IsActive : (assetClass.IsActive ? 1 : 0));
            Add(command, "@user", userId);
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Asset class could not be saved.");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                exists ? "ASSET_CLASS_UPDATED" : "ASSET_CLASS_CREATED",
                $"asset_class={assetClass.Code.Trim()}", cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------ Transfers (224)

    public async Task<AssetTransfer> TransferAsync(string companyId, Guid assetId, string? toLocation,
        string? toBranchCode, string? toCostCenterCode, string? toCustodian,
        DateOnly transferDate, string? notes, string userId,
        CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireUser(userId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var asset = await LoadAssetAsync(connection, transaction, companyId, assetId, cancellationToken).ConfigureAwait(false);
            if (string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Asset '{asset.Code}' is disposed and cannot be transferred.");
            var transfer = new AssetTransfer(
                Guid.NewGuid(), assetId, transferDate,
                asset.Location, NullIfBlank(toLocation) ?? asset.Location,
                asset.BranchCode, NullIfBlank(toBranchCode) ?? asset.BranchCode,
                asset.CostCenterCode, NullIfBlank(toCostCenterCode) ?? asset.CostCenterCode,
                asset.Custodian, NullIfBlank(toCustodian) ?? asset.Custodian,
                NullIfBlank(notes), userId);
            if (transfer.FromLocation == transfer.ToLocation
                && transfer.FromBranchCode == transfer.ToBranchCode
                && transfer.FromCostCenterCode == transfer.ToCostCenterCode
                && transfer.FromCustodian == transfer.ToCustodian)
                throw new InvalidOperationException("The transfer changes nothing; set a new location, branch, cost centre or custodian.");
            await using var insert = CreateCommand(connection, transaction,
                "INSERT INTO asset_transfers (id, company_id, asset_id, transfer_date, from_location, to_location, from_branch_code, to_branch_code, from_cost_center_code, to_cost_center_code, from_custodian, to_custodian, notes, created_by) VALUES (@id, @company, @asset, @date, @fromLoc, @toLoc, @fromBranch, @toBranch, @fromCc, @toCc, @fromCust, @toCust, @notes, @user)");
            Add(insert, "@id", FormatGuid(transfer.Id));
            Add(insert, "@company", companyId.Trim());
            Add(insert, "@asset", FormatGuid(assetId));
            Add(insert, "@date", transferDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(insert, "@fromLoc", (object?)transfer.FromLocation ?? DBNull.Value);
            Add(insert, "@toLoc", (object?)transfer.ToLocation ?? DBNull.Value);
            Add(insert, "@fromBranch", (object?)transfer.FromBranchCode ?? DBNull.Value);
            Add(insert, "@toBranch", (object?)transfer.ToBranchCode ?? DBNull.Value);
            Add(insert, "@fromCc", (object?)transfer.FromCostCenterCode ?? DBNull.Value);
            Add(insert, "@toCc", (object?)transfer.ToCostCenterCode ?? DBNull.Value);
            Add(insert, "@fromCust", (object?)transfer.FromCustodian ?? DBNull.Value);
            Add(insert, "@toCust", (object?)transfer.ToCustodian ?? DBNull.Value);
            Add(insert, "@notes", (object?)transfer.Notes ?? DBNull.Value);
            Add(insert, "@user", userId);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE fixed_assets SET location = @loc, branch_code = @branch, cost_center_code = @cc, custodian = @cust, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND {NotDeleted}");
            Add(update, "@loc", (object?)transfer.ToLocation ?? DBNull.Value);
            Add(update, "@branch", (object?)transfer.ToBranchCode ?? DBNull.Value);
            Add(update, "@cc", (object?)transfer.ToCostCenterCode ?? DBNull.Value);
            Add(update, "@cust", (object?)transfer.ToCustodian ?? DBNull.Value);
            Add(update, "@user", userId);
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", FormatGuid(assetId));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Asset transfer could not update the register.");
            await AuditTx.WriteAsync(connection, transaction, _provider, companyId, userId,
                "ASSET_TRANSFERRED",
                $"asset={asset.Code} location={transfer.FromLocation}->{transfer.ToLocation} branch={transfer.FromBranchCode}->{transfer.ToBranchCode}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return transfer;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<AssetTransfer>> GetTransfersAsync(string companyId, Guid assetId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            "SELECT id, asset_id, transfer_date, from_location, to_location, from_branch_code, to_branch_code, from_cost_center_code, to_cost_center_code, from_custodian, to_custodian, notes, created_by FROM asset_transfers WHERE company_id = @company AND asset_id = @asset ORDER BY transfer_date, created_at");
        Add(command, "@company", companyId.Trim());
        Add(command, "@asset", FormatGuid(assetId));
        var result = new List<AssetTransfer>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new AssetTransfer(
                ReadGuid(reader, 0), ReadGuid(reader, 1),
                ReadDate(reader, 2) ?? DateOnly.FromDateTime(AppClock.Today),
                ReadString(reader, 3), ReadString(reader, 4),
                ReadString(reader, 5), ReadString(reader, 6),
                ReadString(reader, 7), ReadString(reader, 8),
                ReadString(reader, 9), ReadString(reader, 10),
                ReadString(reader, 11), ReadString(reader, 12)));
        return result;
    }

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new GuardedPgConnection(_connectionString);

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

    private object FormatGuid(Guid value) => _provider == "PostgreSQL" ? value : value.ToString();

    private object? FormatNullableGuid(Guid? value)
        => value.HasValue ? FormatGuid(value.Value) : null;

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
