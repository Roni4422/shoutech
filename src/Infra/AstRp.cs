using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral Fixed Assets persistence (SQLite + PostgreSQL), following
/// the JournalRepository patterns: parameterized SQL only, company scoping,
/// soft deletes, single-transaction writes with rollback. Depreciation is
/// computed by the application service and never stored.
/// </summary>
public sealed class AssetRepository : IAssetRepository
{
    private const int ListLimit = 500;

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
            $"SELECT asset_id, asset_code, asset_name, category, purchase_date, cost, salvage_value, useful_life_years, depreciation_method, location, status, notes FROM fixed_assets WHERE company_id = @company AND {NotDeleted} ORDER BY asset_code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<FixedAsset>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new FixedAsset
            {
                Id = ReadGuid(reader, 0),
                Code = ReadString(reader, 1) ?? string.Empty,
                Name = ReadString(reader, 2) ?? string.Empty,
                Category = ReadString(reader, 3),
                PurchaseDate = ReadDate(reader, 4) ?? DateOnly.FromDateTime(DateTime.Today),
                Cost = ReadDecimal(reader, 5),
                SalvageValue = ReadDecimal(reader, 6),
                UsefulLifeYears = Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
                DepreciationMethod = ReadString(reader, 8) ?? DepreciationMethods.StraightLine,
                Location = ReadString(reader, 9),
                Status = ReadString(reader, 10) ?? AssetStatuses.Active,
                Notes = ReadString(reader, 11)
            });
        }
        return result;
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
            await using (var dup = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM fixed_assets WHERE company_id = @company AND asset_code = @code AND {NotDeleted} AND asset_id <> @id"))
            {
                Add(dup, "@company", companyId.Trim());
                Add(dup, "@code", asset.Code.Trim());
                Add(dup, "@id", FormatGuid(asset.Id));
                if (Convert.ToInt64(await dup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException($"Asset code '{asset.Code.Trim()}' already exists for this company.");
            }

            long exists;
            await using (var check = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM fixed_assets WHERE company_id = @company AND asset_id = @id"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(asset.Id));
                exists = Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            if (exists == 0)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO fixed_assets (asset_id, company_id, asset_code, asset_name, category, purchase_date, cost, salvage_value, useful_life_years, depreciation_method, location, status, notes, created_by) VALUES (@id, @company, @code, @name, @category, @purchase, @cost, @salvage, @life, @method, @location, @status, @notes, @user)");
                Bind(insert, companyId, asset, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE fixed_assets SET asset_code = @code, asset_name = @name, category = @category, purchase_date = @purchase, cost = @cost, salvage_value = @salvage, useful_life_years = @life, depreciation_method = @method, location = @location, status = @status, notes = @notes, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND {NotDeleted}");
                Bind(update, companyId, asset, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Asset could not be updated (missing or deleted).");
            }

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
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"UPDATE fixed_assets SET is_deleted = {DeletedValue}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND asset_id = @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(assetId));
        Add(command, "@user", userId);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Asset was not found or is already deleted.");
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
            string assetCode;
            await using (var load = CreateCommand(connection, transaction,
                $"SELECT asset_code FROM fixed_assets WHERE company_id = @company AND asset_id = @id AND {NotDeleted}"))
            {
                Add(load, "@company", companyId.Trim());
                Add(load, "@id", FormatGuid(assetId));
                var value = await load.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is null or DBNull)
                    throw new InvalidOperationException("Asset was not found for this company.");
                assetCode = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            }

            Guid companyGuid;
            await using (var company = CreateCommand(connection, transaction,
                "SELECT company_id FROM companies WHERE company_code = @code"))
            {
                Add(company, "@code", companyId.Trim());
                var value = await company.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out companyGuid))
                    throw new InvalidOperationException($"Company '{companyId.Trim()}' could not be resolved for GL posting.");
            }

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
                Add(prior, "@accum", GlAccounts.AccumulatedDepreciation);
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
                    "SAR", 1m,
                    new List<GlLineRequest>
                    {
                        new(GlAccounts.DepreciationExpense, amount, 0m),
                        new(GlAccounts.AccumulatedDepreciation, 0m, amount)
                    }),
                userId);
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

    private void Bind(DbCommand command, string companyId, FixedAsset asset, string userId)
    {
        Add(command, "@id", FormatGuid(asset.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", asset.Code.Trim());
        Add(command, "@name", asset.Name.Trim());
        Add(command, "@category", (object?)NullIfBlank(asset.Category) ?? DBNull.Value);
        Add(command, "@purchase", asset.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@cost", asset.Cost);
        Add(command, "@salvage", asset.SalvageValue);
        Add(command, "@life", asset.UsefulLifeYears);
        Add(command, "@method", asset.DepreciationMethod);
        Add(command, "@location", (object?)NullIfBlank(asset.Location) ?? DBNull.Value);
        Add(command, "@status", asset.Status);
        Add(command, "@notes", (object?)NullIfBlank(asset.Notes) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new NpgsqlConnection(_connectionString);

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
