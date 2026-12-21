using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Text.Json;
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
            if (string.Equals(asset.Status, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A disposed status can only be set by the controlled disposal transaction.");
            if (exists != 0)
            {
                await using var lifecycle = CreateCommand(connection, transaction,
                    $"SELECT status FROM fixed_assets WHERE company_id = @company AND asset_id = @id AND {NotDeleted}");
                Add(lifecycle, "@company", companyId.Trim());
                Add(lifecycle, "@id", FormatGuid(asset.Id));
                var currentStatus = Convert.ToString(await lifecycle.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                if (string.Equals(currentStatus, AssetStatuses.Disposed, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A disposed asset is locked. Reverse its disposal before editing the asset.");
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
                throw new InvalidOperationException("Depreciation cannot be posted for a disposed asset.");
            if (accumulatedDepreciation <= 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            Guid companyGuid;
            string currencyCode;
            await using (var company = CreateCommand(connection, transaction,
                "SELECT company_id, currency_code FROM companies WHERE company_code = @code"))
            {
                Add(company, "@code", companyId.Trim());
                await using var reader = await company.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ||
                    !Guid.TryParse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture), out companyGuid))
                    throw new InvalidOperationException($"Company '{companyId.Trim()}' could not be resolved for GL posting.");
                currencyCode = ReadString(reader, 1) ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(currencyCode))
                throw new InvalidOperationException("The company base currency is not configured.");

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
                    currencyCode, 1m,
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

    public async Task SaveDepreciationProfileAsync(string companyId, AssetDepreciationProfile profile, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.ProfileId == Guid.Empty || string.IsNullOrWhiteSpace(profile.ProfileName))
            throw new ArgumentException("A valid depreciation profile name and identifier are required.", nameof(profile));
        if (profile.Basis is not ("Accounting" or "Tax" or "Management"))
            throw new ArgumentException("Unsupported depreciation basis.", nameof(profile));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var check = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM asset_depreciation_profiles WHERE company_id = @company AND profile_id = @id"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", profile.ProfileId.ToString("D"));
                var exists = Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0;
                if (exists)
                {
                    await using var update = CreateCommand(connection, transaction,
                        $"UPDATE asset_depreciation_profiles SET profile_name = @name, basis = @basis, owner_user_id = @owner, settings_json = @settings, is_default = @default, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND profile_id = @id AND is_deleted = {(_provider == "PostgreSQL" ? "FALSE" : "0")}");
                    BindProfile(update, companyId, profile, userId);
                    if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                        throw new InvalidOperationException("The depreciation profile is missing or deleted.");
                }
                else
                {
                    await using var insert = CreateCommand(connection, transaction,
                        "INSERT INTO asset_depreciation_profiles (profile_id, company_id, profile_name, basis, owner_user_id, settings_json, is_default, created_by) VALUES (@id, @company, @name, @basis, @owner, @settings, @default, @user)");
                    BindProfile(insert, companyId, profile, userId);
                    await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            if (profile.IsDefault)
            {
                await using var clear = CreateCommand(connection, transaction,
                    $"UPDATE asset_depreciation_profiles SET is_default = {(_provider == "PostgreSQL" ? "FALSE" : "0")} WHERE company_id = @company AND basis = @basis AND COALESCE(owner_user_id, '') = COALESCE(@owner, '') AND profile_id <> @id");
                Add(clear, "@company", companyId.Trim());
                Add(clear, "@basis", profile.Basis);
                Add(clear, "@id", profile.ProfileId.ToString("D"));
                Add(clear, "@owner", (object?)NullIfBlank(profile.OwnerUserId) ?? DBNull.Value);
                await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<AssetDepreciationProfile?> GetDefaultDepreciationProfileAsync(
        string companyId, string basis, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (basis is not ("Accounting" or "Tax" or "Management"))
            throw new ArgumentException("Unsupported depreciation basis.", nameof(basis));
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("A user is required to load a depreciation profile.", nameof(userId));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $@"SELECT profile_id, profile_name, basis, owner_user_id, settings_json, is_default
               FROM asset_depreciation_profiles
               WHERE company_id = @company AND basis = @basis AND {NotDeleted}
                 AND (owner_user_id = @owner OR owner_user_id IS NULL)
               ORDER BY CASE WHEN owner_user_id = @owner THEN 0 ELSE 1 END,
                        is_default DESC, updated_at DESC, created_at DESC
               LIMIT 1");
        Add(command, "@company", companyId.Trim());
        Add(command, "@basis", basis);
        Add(command, "@owner", userId.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new AssetDepreciationProfile
        {
            ProfileId = Guid.Parse(ReadString(reader, 0)!),
            ProfileName = ReadString(reader, 1) ?? string.Empty,
            Basis = ReadString(reader, 2) ?? basis,
            OwnerUserId = ReadString(reader, 3),
            SettingsJson = ReadString(reader, 4) ?? "{}",
            IsDefault = Convert.ToBoolean(reader.GetValue(5), CultureInfo.InvariantCulture)
        };
    }

    public async Task SaveDepreciationRunAsync(string companyId, AssetDepreciationRunRecord run, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(run);
        if (run.RunId == Guid.Empty || run.PeriodEnd < run.PeriodStart || run.Lines.Count == 0)
            throw new ArgumentException("A valid depreciation run with at least one line is required.", nameof(run));
        if (run.Basis is not ("Accounting" or "Tax" or "Management"))
            throw new ArgumentException("Unsupported depreciation basis.", nameof(run));
        if (run.Lines.Exists(x => x.AssetId == Guid.Empty || string.IsNullOrWhiteSpace(x.AssetCode) ||
            x.Cost < 0m || x.ResidualValue < 0m || x.RevisedAmount < 0m ||
            x.RevisedAmount > Math.Max(0m, x.Cost - x.OpeningAccumulated - x.ResidualValue)))
            throw new InvalidOperationException("The depreciation run contains an invalid line.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (run.SourceRunId.HasValue)
            {
                await using var source = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM asset_depreciation_runs WHERE company_id = @company AND run_id = @source AND basis = @basis AND is_archived = " + (_provider == "PostgreSQL" ? "TRUE" : "1"));
                Add(source, "@company", companyId.Trim());
                Add(source, "@source", run.SourceRunId.Value.ToString("D"));
                Add(source, "@basis", run.Basis);
                if (Convert.ToInt64(await source.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("The prior-year reference must be an archived run for the same company and depreciation basis.");
            }
            var existingStatus = (string?)null;
            var archived = false;
            await using (var check = CreateCommand(connection, transaction,
                "SELECT run_status, is_archived FROM asset_depreciation_runs WHERE company_id = @company AND run_id = @id"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", run.RunId.ToString("D"));
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    existingStatus = ReadString(reader, 0);
                    archived = Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
                }
            }
            if (archived || existingStatus is not null && existingStatus is not ("Draft" or "Reviewed"))
                throw new InvalidOperationException("Approved, posted, reversed, or archived depreciation runs cannot be edited. Use the original depreciation operation to create a correction.");

            if (existingStatus is null)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO asset_depreciation_runs (run_id, company_id, fiscal_year_id, basis, period_start, period_end, run_status, profile_id, source_run_id, settings_json, snapshot_json, created_by) VALUES (@id, @company, @year, @basis, @start, @end, 'Draft', @profile, @source, @settings, @snapshot, @user)");
                BindRun(insert, companyId, run, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE asset_depreciation_runs SET fiscal_year_id = @year, basis = @basis, period_start = @start, period_end = @end, profile_id = @profile, source_run_id = @source, settings_json = @settings, snapshot_json = @snapshot, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND run_id = @id AND run_status IN ('Draft','Reviewed') AND is_archived = {(_provider == "PostgreSQL" ? "FALSE" : "0")}");
                BindRun(update, companyId, run, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The depreciation run is no longer editable.");
                await using var deleteLines = CreateCommand(connection, transaction,
                    "DELETE FROM asset_depreciation_run_lines WHERE run_id = @run");
                Add(deleteLines, "@run", run.RunId.ToString("D"));
                await deleteLines.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var line in run.Lines)
            {
                await using var insertLine = CreateCommand(connection, transaction,
                    "INSERT INTO asset_depreciation_run_lines (run_line_id, run_id, asset_id, parent_asset_id, asset_code, asset_name, method, cost, residual_value, opening_accumulated, calculated_amount, revised_amount, closing_accumulated, closing_book_value, adjustment_reason, source_reference) VALUES (@line, @run, @asset, @parent, @code, @name, @method, @cost, @residual, @opening, @calculated, @revised, @closingAccum, @closingBook, @reason, @source)");
                Add(insertLine, "@line", line.RunLineId.ToString("D"));
                Add(insertLine, "@run", run.RunId.ToString("D"));
                Add(insertLine, "@asset", line.AssetId.ToString("D"));
                Add(insertLine, "@parent", (object?)line.ParentAssetId?.ToString("D") ?? DBNull.Value);
                Add(insertLine, "@code", line.AssetCode);
                Add(insertLine, "@name", line.AssetName);
                Add(insertLine, "@method", line.Method);
                Add(insertLine, "@cost", line.Cost);
                Add(insertLine, "@residual", line.ResidualValue);
                Add(insertLine, "@opening", line.OpeningAccumulated);
                Add(insertLine, "@calculated", line.CalculatedAmount);
                Add(insertLine, "@revised", line.RevisedAmount);
                Add(insertLine, "@closingAccum", line.ClosingAccumulated);
                Add(insertLine, "@closingBook", line.ClosingBookValue);
                Add(insertLine, "@reason", (object?)NullIfBlank(line.AdjustmentReason) ?? DBNull.Value);
                Add(insertLine, "@source", (object?)NullIfBlank(line.SourceReference) ?? DBNull.Value);
                await insertLine.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task ApproveDepreciationRunAsync(string companyId, Guid runId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"UPDATE asset_depreciation_runs SET run_status = 'Approved', updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND run_id = @id AND run_status IN ('Draft','Reviewed') AND is_archived = {(_provider == "PostgreSQL" ? "FALSE" : "0")}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", runId.ToString("D"));
        Add(command, "@user", userId);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Only an editable depreciation draft can be approved.");
    }

    public async Task ArchiveDepreciationRunAsync(string companyId, Guid runId, Guid? sourceRunId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (sourceRunId.HasValue)
            {
                await using var source = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM asset_depreciation_runs WHERE company_id = @company AND run_id = @source AND is_archived = " + (_provider == "PostgreSQL" ? "TRUE" : "1"));
                Add(source, "@company", companyId.Trim());
                Add(source, "@source", sourceRunId.Value.ToString("D"));
                if (Convert.ToInt64(await source.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("The prior-year reference must be an archived run from the same company.");
            }
            await using var archive = CreateCommand(connection, transaction,
                $"UPDATE asset_depreciation_runs SET is_archived = {(_provider == "PostgreSQL" ? "TRUE" : "1")}, archived_at = {NowExpr}, source_run_id = COALESCE(@source, source_run_id), updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND run_id = @id AND run_status = 'Posted' AND is_archived = {(_provider == "PostgreSQL" ? "FALSE" : "0")}");
            Add(archive, "@source", (object?)sourceRunId?.ToString("D") ?? DBNull.Value);
            Add(archive, "@user", userId);
            Add(archive, "@company", companyId.Trim());
            Add(archive, "@id", runId.ToString("D"));
            if (await archive.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Only an approved or posted depreciation run can be archived.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<int> ArchivePostedDepreciationRunsAsync(
        string companyId, DateOnly periodStart, DateOnly periodEnd, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (periodEnd < periodStart)
            throw new ArgumentException("The fiscal year end must not precede its start.", nameof(periodEnd));
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("A user is required to archive depreciation references.", nameof(userId));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $@"UPDATE asset_depreciation_runs
               SET is_archived = {(_provider == "PostgreSQL" ? "TRUE" : "1")},
                   archived_at = {NowExpr}, updated_by = @user, updated_at = {NowExpr}
               WHERE company_id = @company AND run_status = 'Posted'
                 AND is_archived = {(_provider == "PostgreSQL" ? "FALSE" : "0")}
                 AND period_end >= @start AND period_end <= @end");
        Add(command, "@company", companyId.Trim());
        Add(command, "@user", userId.Trim());
        Add(command, "@start", _provider == "PostgreSQL" ? periodStart : periodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@end", _provider == "PostgreSQL" ? periodEnd : periodEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssetDepreciationRunRecord>> GetArchivedDepreciationRunsAsync(string companyId, string basis, DateOnly beforeDate, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var runs = new List<AssetDepreciationRunRecord>();
        await using (var command = CreateCommand(connection, null,
            $"SELECT run_id, fiscal_year_id, basis, period_start, period_end, run_status, profile_id, source_run_id, settings_json, snapshot_json, journal_entry_id, journal_document_no, is_archived, reversal_entry_id, reversal_reason, reversed_at, reversed_by FROM asset_depreciation_runs WHERE company_id = @company AND basis = @basis AND is_archived = {(_provider == "PostgreSQL" ? "TRUE" : "1")} AND period_end < @before ORDER BY period_end DESC, archived_at DESC, created_at DESC LIMIT 100"))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@basis", basis);
            Add(command, "@before", _provider == "PostgreSQL" ? beforeDate : beforeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                runs.Add(new AssetDepreciationRunRecord
                {
                    RunId = Guid.Parse(ReadString(reader, 0)!),
                    FiscalYearId = ReadString(reader, 1),
                    Basis = ReadString(reader, 2) ?? basis,
                    PeriodStart = ReadDate(reader, 3) ?? DateOnly.MinValue,
                    PeriodEnd = ReadDate(reader, 4) ?? DateOnly.MinValue,
                    Status = ReadString(reader, 5) ?? "Archived",
                    ProfileId = Guid.TryParse(ReadString(reader, 6), out var profileId) ? profileId : null,
                    SourceRunId = Guid.TryParse(ReadString(reader, 7), out var sourceId) ? sourceId : null,
                    SettingsJson = ReadString(reader, 8) ?? "{}",
                    SnapshotJson = ReadString(reader, 9) ?? "{}",
                    JournalEntryId = ReadString(reader, 10),
                    JournalDocumentNo = ReadString(reader, 11),
                    IsArchived = Convert.ToBoolean(reader.GetValue(12), CultureInfo.InvariantCulture),
                    ReversalEntryId = ReadString(reader, 13),
                    ReversalReason = ReadString(reader, 14),
                    ReversedAt = reader.IsDBNull(15) ? null : Convert.ToDateTime(reader.GetValue(15), CultureInfo.InvariantCulture),
                    ReversedBy = ReadString(reader, 16)
                });
            }
        }
        foreach (var run in runs)
        {
            await using var lines = CreateCommand(connection, null,
                "SELECT run_line_id, asset_id, parent_asset_id, asset_code, asset_name, method, cost, residual_value, opening_accumulated, calculated_amount, revised_amount, closing_accumulated, closing_book_value, adjustment_reason, source_reference FROM asset_depreciation_run_lines WHERE run_id = @run ORDER BY asset_code");
            Add(lines, "@run", run.RunId.ToString("D"));
            await using var reader = await lines.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                run.Lines.Add(new AssetDepreciationRunLineRecord
                {
                    RunLineId = Guid.Parse(ReadString(reader, 0)!),
                    AssetId = Guid.Parse(ReadString(reader, 1)!),
                    ParentAssetId = Guid.TryParse(ReadString(reader, 2), out var parentId) ? parentId : null,
                    AssetCode = ReadString(reader, 3) ?? string.Empty,
                    AssetName = ReadString(reader, 4) ?? string.Empty,
                    Method = ReadString(reader, 5) ?? string.Empty,
                    Cost = ReadDecimal(reader, 6),
                    ResidualValue = ReadDecimal(reader, 7),
                    OpeningAccumulated = ReadDecimal(reader, 8),
                    CalculatedAmount = ReadDecimal(reader, 9),
                    RevisedAmount = ReadDecimal(reader, 10),
                    ClosingAccumulated = ReadDecimal(reader, 11),
                    ClosingBookValue = ReadDecimal(reader, 12),
                    AdjustmentReason = ReadString(reader, 13),
                    SourceReference = ReadString(reader, 14)
                });
            }
        }
        return runs;
    }

    public async Task<AssetDepreciationRunRecord?> GetDepreciationRunAsync(string companyId, Guid runId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        AssetDepreciationRunRecord? run = null;
        await using (var command = CreateCommand(connection, null,
            "SELECT run_id, fiscal_year_id, basis, period_start, period_end, run_status, profile_id, source_run_id, settings_json, snapshot_json, journal_entry_id, journal_document_no, is_archived, reversal_entry_id, reversal_reason, reversed_at, reversed_by FROM asset_depreciation_runs WHERE company_id = @company AND run_id = @id"))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", runId.ToString("D"));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                run = new AssetDepreciationRunRecord
                {
                    RunId = Guid.Parse(ReadString(reader, 0)!),
                    FiscalYearId = ReadString(reader, 1),
                    Basis = ReadString(reader, 2) ?? "Accounting",
                    PeriodStart = ReadDate(reader, 3) ?? DateOnly.MinValue,
                    PeriodEnd = ReadDate(reader, 4) ?? DateOnly.MinValue,
                    Status = ReadString(reader, 5) ?? "Draft",
                    ProfileId = Guid.TryParse(ReadString(reader, 6), out var profileId) ? profileId : null,
                    SourceRunId = Guid.TryParse(ReadString(reader, 7), out var sourceId) ? sourceId : null,
                    SettingsJson = ReadString(reader, 8) ?? "{}",
                    SnapshotJson = ReadString(reader, 9) ?? "{}",
                    JournalEntryId = ReadString(reader, 10),
                    JournalDocumentNo = ReadString(reader, 11),
                    IsArchived = Convert.ToBoolean(reader.GetValue(12), CultureInfo.InvariantCulture),
                    ReversalEntryId = ReadString(reader, 13),
                    ReversalReason = ReadString(reader, 14),
                    ReversedAt = reader.IsDBNull(15) ? null : Convert.ToDateTime(reader.GetValue(15), CultureInfo.InvariantCulture),
                    ReversedBy = ReadString(reader, 16)
                };
            }
        }
        if (run is null)
            return null;

        await using (var lines = CreateCommand(connection, null,
            "SELECT run_line_id, asset_id, parent_asset_id, asset_code, asset_name, method, cost, residual_value, opening_accumulated, calculated_amount, revised_amount, closing_accumulated, closing_book_value, adjustment_reason, source_reference FROM asset_depreciation_run_lines WHERE run_id = @run ORDER BY asset_code"))
        {
            Add(lines, "@run", run.RunId.ToString("D"));
            await using var reader = await lines.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                run.Lines.Add(new AssetDepreciationRunLineRecord
                {
                    RunLineId = Guid.Parse(ReadString(reader, 0)!),
                    AssetId = Guid.Parse(ReadString(reader, 1)!),
                    ParentAssetId = Guid.TryParse(ReadString(reader, 2), out var parentId) ? parentId : null,
                    AssetCode = ReadString(reader, 3) ?? string.Empty,
                    AssetName = ReadString(reader, 4) ?? string.Empty,
                    Method = ReadString(reader, 5) ?? string.Empty,
                    Cost = ReadDecimal(reader, 6),
                    ResidualValue = ReadDecimal(reader, 7),
                    OpeningAccumulated = ReadDecimal(reader, 8),
                    CalculatedAmount = ReadDecimal(reader, 9),
                    RevisedAmount = ReadDecimal(reader, 10),
                    ClosingAccumulated = ReadDecimal(reader, 11),
                    ClosingBookValue = ReadDecimal(reader, 12),
                    AdjustmentReason = ReadString(reader, 13),
                    SourceReference = ReadString(reader, 14)
                });
            }
        }
        return run;
    }

    public async Task<IReadOnlyList<KeyValuePair<string, string>>> GetDepreciationPostingAccountsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        Guid companyGuid;
        await using (var company = CreateCommand(connection, null,
            "SELECT company_id FROM companies WHERE company_code = @code"))
        {
            Add(company, "@code", companyId.Trim());
            var value = await company.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out companyGuid))
                throw new InvalidOperationException("The active company could not be resolved for account selection.");
        }
        var deleted = _provider == "PostgreSQL" ? "FALSE" : "0";
        var active = _provider == "PostgreSQL" ? "TRUE" : "1";
        var postable = _provider == "PostgreSQL" ? "TRUE" : "1";
        var result = new List<KeyValuePair<string, string>>();
        await using var command = CreateCommand(connection, null,
            $"SELECT a.account_code, a.account_name FROM chart_of_accounts a WHERE a.company_id = @company AND a.is_deleted = {deleted} AND a.is_active = {active} AND a.is_postable = {postable} AND NOT EXISTS (SELECT 1 FROM chart_of_accounts child WHERE child.company_id = a.company_id AND child.parent_account_id = a.account_id AND child.is_deleted = {deleted}) ORDER BY a.account_code LIMIT 2000");
        Add(command, "@company", _provider == "PostgreSQL" ? companyGuid : companyGuid.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var code = ReadString(reader, 0) ?? string.Empty;
            var name = ReadString(reader, 1) ?? string.Empty;
            result.Add(new KeyValuePair<string, string>(code, $"{code} · {name}"));
        }
        return result;
    }

    public async Task<string> PostDepreciationRunAsync(string companyId, Guid runId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (runId == Guid.Empty)
            throw new ArgumentException("A depreciation run is required.", nameof(runId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string status;
            string settingsJson;
            DateOnly periodStart;
            DateOnly periodEnd;
            await using (var load = CreateCommand(connection, transaction,
                "SELECT run_status, settings_json, period_start, period_end FROM asset_depreciation_runs WHERE company_id = @company AND run_id = @id AND is_archived = " + (_provider == "PostgreSQL" ? "FALSE" : "0")))
            {
                Add(load, "@company", companyId.Trim());
                Add(load, "@id", runId.ToString("D"));
                await using var reader = await load.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("The depreciation run was not found or has already been archived.");
                status = ReadString(reader, 0) ?? string.Empty;
                settingsJson = ReadString(reader, 1) ?? "{}";
                periodStart = ReadDate(reader, 2) ?? DateOnly.MinValue;
                periodEnd = ReadDate(reader, 3) ?? DateOnly.MinValue;
            }
            if (status != "Approved")
                throw new InvalidOperationException("Only an approved depreciation run can be posted.");

            using var settings = JsonDocument.Parse(settingsJson);
            var settingsRoot = settings.RootElement;
            var root = settingsRoot.TryGetProperty("Book", out var savedBook) ? savedBook : settingsRoot;
            var assetCostAccount = root.TryGetProperty("AssetCostAccountCode", out var assetAccount) ? assetAccount.GetString() : null;
            var accumulatedAccount = root.TryGetProperty("AccumulatedDepreciationAccountCode", out var accumulated) ? accumulated.GetString() : null;
            var expenseAccount = root.TryGetProperty("DepreciationExpenseAccountCode", out var expense) ? expense.GetString() : null;
            if (string.IsNullOrWhiteSpace(assetCostAccount) || string.IsNullOrWhiteSpace(accumulatedAccount) || string.IsNullOrWhiteSpace(expenseAccount))
                throw new InvalidOperationException("Asset cost, accumulated depreciation, and depreciation expense accounts must be selected before posting.");
            var decimalPlaces = root.TryGetProperty("DecimalPlaces", out var precision) ? precision.GetInt32() : 2;
            var roundingValue = root.TryGetProperty("RoundingMode", out var rounding) ? rounding.GetInt32() : (int)MidpointRounding.AwayFromZero;
            if (decimalPlaces is < 0 or > 4 || !Enum.IsDefined(typeof(MidpointRounding), roundingValue))
                throw new InvalidOperationException("The saved rounding policy is invalid.");
            var roundingMode = (MidpointRounding)roundingValue;

            decimal amount = 0m;
            var postingLines = new List<GlLineRequest>();
            await using (var detail = CreateCommand(connection, transaction,
                "SELECT asset_code, asset_name, revised_amount, adjustment_reason FROM asset_depreciation_run_lines WHERE run_id = @run ORDER BY asset_code"))
            {
                Add(detail, "@run", runId.ToString("D"));
                await using var reader = await detail.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var assetCode = ReadString(reader, 0) ?? string.Empty;
                    var assetName = ReadString(reader, 1) ?? string.Empty;
                    var lineAmount = decimal.Round(ReadDecimal(reader, 2), decimalPlaces, roundingMode);
                    if (lineAmount <= 0m)
                        continue;
                    var reason = ReadString(reader, 3);
                    var note = string.IsNullOrWhiteSpace(reason)
                        ? $"{assetCode} - {assetName}"
                        : $"{assetCode} - {assetName} | {reason}";
                    if (note.Length > 240)
                        note = note[..240];
                    postingLines.Add(new GlLineRequest(expenseAccount!, lineAmount, 0m, Note: note));
                    postingLines.Add(new GlLineRequest(accumulatedAccount!, 0m, lineAmount, Note: note));
                    amount += lineAmount;
                }
            }
            amount = decimal.Round(amount, decimalPlaces, roundingMode);
            if (amount <= 0m || postingLines.Count == 0)
                throw new InvalidOperationException("The approved depreciation run has no positive amount to post.");

            Guid companyGuid;
            string currencyCode;
            await using (var company = CreateCommand(connection, transaction,
                "SELECT company_id, currency_code FROM companies WHERE company_code = @code"))
            {
                Add(company, "@code", companyId.Trim());
                await using var reader = await company.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ||
                    !Guid.TryParse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture), out companyGuid))
                    throw new InvalidOperationException("The active company could not be resolved for GL posting.");
                currencyCode = ReadString(reader, 1) ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(currencyCode))
                throw new InvalidOperationException("The company base currency is not configured.");

            var deletedFlag = _provider == "PostgreSQL" ? "FALSE" : "0";
            var activeFlag = _provider == "PostgreSQL" ? "TRUE" : "1";
            var postableFlag = _provider == "PostgreSQL" ? "TRUE" : "1";
            async Task ValidatePostingAccountAsync(string code, string expectedType)
            {
                await using var account = CreateCommand(connection, transaction,
                    $"SELECT account_type FROM chart_of_accounts WHERE company_id = @company AND account_code = @code AND is_deleted = {deletedFlag} AND is_active = {activeFlag} AND is_postable = {postableFlag}");
                Add(account, "@company", _provider == "PostgreSQL" ? companyGuid : companyGuid.ToString("D"));
                Add(account, "@code", code);
                var actualType = Convert.ToString(await account.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                if (!string.Equals(actualType, expectedType, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Account {code} must be an active postable {expectedType} account for depreciation posting.");
            }
            await ValidatePostingAccountAsync(assetCostAccount!, "ASSET").ConfigureAwait(false);
            await ValidatePostingAccountAsync(accumulatedAccount!, "ASSET").ConfigureAwait(false);
            await ValidatePostingAccountAsync(expenseAccount!, "EXPENSE").ConfigureAwait(false);

            var result = GlPosting.PostInTransaction(connection, transaction, _provider,
                new GlDocumentRequest(companyGuid, periodEnd,
                    $"Fixed asset depreciation {periodStart:yyyy-MM-dd} to {periodEnd:yyyy-MM-dd}",
                    "AST-DEP-RUN", runId.ToString("D"), runId.ToString("D"),
                    currencyCode, 1m,
                    postingLines), userId);

            await using var update = CreateCommand(connection, transaction,
                $"UPDATE asset_depreciation_runs SET run_status = 'Posted', journal_entry_id = @journal, journal_document_no = @document, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND run_id = @run AND run_status = 'Approved' AND is_archived = {(_provider == "PostgreSQL" ? "FALSE" : "0")}");
            Add(update, "@journal", result.JournalEntryId.ToString("D"));
            Add(update, "@document", result.DocumentNumber);
            Add(update, "@user", userId);
            Add(update, "@company", companyId.Trim());
            Add(update, "@run", runId.ToString("D"));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The depreciation run changed before its journal link could be saved.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result.DocumentNumber;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task ReverseDepreciationRunAsync(string companyId, Guid runId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (runId == Guid.Empty || string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A depreciation run and reversal reason are required.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? journalEntryId;
            string status;
            await using (var load = CreateCommand(connection, transaction,
                "SELECT journal_entry_id, run_status FROM asset_depreciation_runs WHERE company_id = @company AND run_id = @run"))
            {
                Add(load, "@company", companyId.Trim());
                Add(load, "@run", runId.ToString("D"));
                await using var reader = await load.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("The depreciation run was not found.");
                journalEntryId = ReadString(reader, 0);
                status = ReadString(reader, 1) ?? string.Empty;
            }
            if (status != "Posted" || !Guid.TryParse(journalEntryId, out var journalId))
                throw new InvalidOperationException("Only a posted depreciation run can be reversed from its source operation.");

            var reversalId = GlPosting.ReverseInTransaction(connection, transaction, _provider, journalId, userId, reason.Trim());
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE asset_depreciation_runs SET run_status = 'Reversed', is_archived = {(_provider == "PostgreSQL" ? "TRUE" : "1")}, archived_at = COALESCE(archived_at, {NowExpr}), reversal_entry_id = @reversal, reversal_reason = @reason, reversed_at = {NowExpr}, reversed_by = @user, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND run_id = @run AND run_status = 'Posted'");
            Add(update, "@reversal", reversalId.ToString("D"));
            Add(update, "@reason", reason.Trim());
            Add(update, "@user", userId);
            Add(update, "@company", companyId.Trim());
            Add(update, "@run", runId.ToString("D"));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The depreciation run changed before its reversal could be recorded.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private void BindProfile(DbCommand command, string companyId, AssetDepreciationProfile profile, string userId)
    {
        Add(command, "@id", profile.ProfileId.ToString("D"));
        Add(command, "@company", companyId.Trim());
        Add(command, "@name", profile.ProfileName.Trim());
        Add(command, "@basis", profile.Basis);
        Add(command, "@owner", (object?)NullIfBlank(profile.OwnerUserId) ?? DBNull.Value);
        Add(command, "@settings", profile.SettingsJson);
        Add(command, "@default", _provider == "PostgreSQL" ? profile.IsDefault : profile.IsDefault ? 1 : 0);
        Add(command, "@user", userId);
    }

    private void BindRun(DbCommand command, string companyId, AssetDepreciationRunRecord run, string userId)
    {
        Add(command, "@id", run.RunId.ToString("D"));
        Add(command, "@company", companyId.Trim());
        Add(command, "@year", (object?)NullIfBlank(run.FiscalYearId) ?? DBNull.Value);
        Add(command, "@basis", run.Basis);
        Add(command, "@start", _provider == "PostgreSQL" ? run.PeriodStart : run.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@end", _provider == "PostgreSQL" ? run.PeriodEnd : run.PeriodEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@profile", (object?)run.ProfileId?.ToString("D") ?? DBNull.Value);
        Add(command, "@source", (object?)run.SourceRunId?.ToString("D") ?? DBNull.Value);
        Add(command, "@settings", run.SettingsJson);
        Add(command, "@snapshot", run.SnapshotJson);
        Add(command, "@user", userId);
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
