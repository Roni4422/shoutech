using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral Definition persistence (SQLite + PostgreSQL): parameterized
/// SQL only, company scoping on every statement, single-transaction writes.
///
/// Identifier safety (Phase 4 SqlIdentifier pattern): table/column names are
/// interpolated ONLY from the static <see cref="DefSets"/> descriptors, and
/// every interpolated identifier is additionally validated against the
/// descriptor allow-list plus a strict shape regex before it reaches SQL.
/// The app-layer SqlIdentifier helper lives in the WPF project and is not
/// visible to this project, so the same allow-list approach is implemented
/// here. Values are always bound parameters.
/// </summary>
public sealed class DefinitionRepository : IDefinitionRepository
{
    private const int ListLimit = 1000;
    private static readonly Regex SafePattern = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    private readonly string _provider;
    private readonly string _connectionString;

    public DefinitionRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    internal string Provider => _provider;
    internal string ConnectionString => _connectionString;

    private bool IsPg => _provider == "PostgreSQL";
    private string NotDeleted => IsPg ? "is_deleted = false" : "is_deleted = 0";
    private string DeletedValue => IsPg ? "true" : "1";
    private string ActiveValue(bool active) => IsPg ? (active ? "true" : "false") : (active ? "1" : "0");
    private string NowExpr => IsPg ? "now()" : "datetime('now')";

    private async Task<string> ResolveCompanyScopeAsync(
        DefSet set, DbConnection connection, string companyId, CancellationToken cancellationToken)
    {
        var requested = companyId.Trim();
        if (!string.Equals(set.Key, DefSets.UnitsOfMeasure, StringComparison.Ordinal))
            return requested;

        // The legacy units_of_measure table references companies.company_id,
        // while the rest of the application addresses companies by company_code.
        await using var command = CreateCommand(connection, null,
            "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @company LIMIT 1");
        Add(command, "@company", requested);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull
            ? requested
            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? requested;
    }

    // ------------------------------------------------------------ generic sets

    public async Task<IReadOnlyList<DefRow>> ListAsync(DefSet set, string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(set);
        var table = Ident(set, set.Table);
        var idCol = Ident(set, set.IdColumn);
        var select = new List<string> { $"{idCol} AS __id", "company_id AS __company" };
        foreach (var col in set.Columns)
            select.Add($"{Ident(set, col.Name)} AS c_{col.Name}");
        if (set.HasActive)
            select.Add("is_active AS __active");

        var where = new List<string>();
        where.Add(set.IncludeGlobalRows ? "(company_id = @company OR company_id = '')" : "company_id = @company");
        foreach (var fixedCol in set.FixedValues.Keys)
            where.Add($"{Ident(set, fixedCol)} = @fixed_{fixedCol}");
        if (set.HasSoftDelete)
            where.Add(NotDeleted);

        var sql = $"SELECT {string.Join(", ", select)} FROM {table} WHERE {string.Join(" AND ", where)} ORDER BY {Ident(set, set.OrderByColumn)} LIMIT {ListLimit}";
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var companyScope = await ResolveCompanyScopeAsync(set, connection, companyId, cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyScope);
        foreach (var (k, v) in set.FixedValues)
            Add(command, $"@fixed_{k}", v);
        var result = new List<DefRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new DefRow
            {
                Id = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                CompanyId = ReadString(reader, 1) ?? string.Empty
            };
            var ordinal = 2;
            foreach (var col in set.Columns)
                row.Values[col.Name] = ReadColumnValue(reader, ordinal++, col);
            if (set.HasActive)
                row.IsActive = ReadBool(reader, ordinal);
            result.Add(row);
        }
        return result;
    }

    /// <summary>Material lookup columns must reference a real material
    /// in the current company. Free-typed ids that match nothing are refused.</summary>
    private async Task CheckLookupsAsync(DefSet set, DbConnection connection, DbTransaction transaction, string companyId, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        foreach (var column in set.Columns.Where(c => c.IsLookup))
        {
            if (!values.TryGetValue(column.Name, out var raw) || raw is null)
                continue;
            if (string.Equals(column.Name, "material_id", StringComparison.OrdinalIgnoreCase))
            {
                await using var check = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM cls WHERE company_id = @company AND material_id = @id");
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", Convert.ToInt64(raw, CultureInfo.InvariantCulture));
                if (Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                    throw new InvalidOperationException($"Material '{raw}' was not found for this company.");
            }
        }
    }

    public async Task<string> SaveAsync(DefSet set, string companyId, string? id, IReadOnlyDictionary<string, object?> values, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(values);
        var table = Ident(set, set.Table);
        var idCol = Ident(set, set.IdColumn);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        companyId = await ResolveCompanyScopeAsync(set, connection, companyId, cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Resolve insert vs update. A row owned by another company (a
            // shared global seed row) is never overwritten: saving it creates
            // a company-specific override with a new id.
            var isUpdate = false;
            var effectiveId = id;
            if (!string.IsNullOrWhiteSpace(id))
            {
                await using var owner = CreateCommand(connection, transaction,
                    $"SELECT company_id FROM {table} WHERE {idCol} = @id");
                BindId(owner, "@id", set, id);
                var ownerValue = await owner.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (ownerValue is not null && ownerValue is not DBNull)
                {
                    if (string.Equals(Convert.ToString(ownerValue, CultureInfo.InvariantCulture), companyId.Trim(), StringComparison.Ordinal))
                        isUpdate = true;
                    else
                        effectiveId = null; // global seed -> insert an override
                }
            }

            await CheckUniqueAsync(set, connection, transaction, companyId, effectiveId, values, cancellationToken).ConfigureAwait(false);
            await CheckLookupsAsync(set, connection, transaction, companyId, values, cancellationToken).ConfigureAwait(false);

            // W7a price-change history: a customer_prices save records
            // old -> new in spr_price_history inside this transaction.
            decimal? oldCustomerPrice = null;
            var isCustomerPrices = string.Equals(set.Table, "customer_prices", StringComparison.OrdinalIgnoreCase);
            if (isCustomerPrices && isUpdate)
            {
                await using var oldCmd = CreateCommand(connection, transaction,
                    "SELECT price FROM customer_prices WHERE id = @id");
                BindId(oldCmd, "@id", set, effectiveId!);
                var oldValue = await oldCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                oldCustomerPrice = oldValue is null or DBNull
                    ? null
                    : Convert.ToDecimal(oldValue, CultureInfo.InvariantCulture);
            }

            string resultId;
            if (!isUpdate)
            {
                resultId = await InsertRowAsync(set, connection, transaction, companyId, effectiveId, values, actor, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await UpdateRowAsync(set, connection, transaction, companyId, effectiveId!, values, actor, cancellationToken).ConfigureAwait(false);
                resultId = effectiveId!;
            }

            if (isCustomerPrices
                && values.TryGetValue("price", out var newPriceRaw) && newPriceRaw is not null
                && values.TryGetValue("party_code", out var partyRaw)
                && values.TryGetValue("material_code", out var materialRaw))
            {
                SalesPriceHistory.Record(connection, transaction, _provider, companyId,
                    "CustomerPrice", $"{partyRaw}/{materialRaw}", "price",
                    oldCustomerPrice, Convert.ToDecimal(newPriceRaw, CultureInfo.InvariantCulture), actor);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return resultId;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task CheckUniqueAsync(DefSet set, DbConnection connection, DbTransaction transaction, string companyId, string? excludeId, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        // FixedValues are a scope filter (e.g. owner_kind/scope), never a
        // uniqueness key by themselves: treating them as keys made every
        // set with fixed values but no UniqueKeys accept exactly one row
        // per company. Uniqueness is UniqueKeys within the fixed scope;
        // a set with no UniqueKeys has no uniqueness constraint.
        if (set.UniqueKeys.Count == 0)
            return;
        var keys = new List<(string Column, object? Value)>();
        foreach (var (k, v) in set.FixedValues)
            keys.Add((k, v));
        foreach (var key in set.UniqueKeys)
        {
            var column = set.Columns.FirstOrDefault(c => string.Equals(c.Name, key, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Definition set '{set.Key}' unique key '{key}' is not a declared column.");
            keys.Add((key, values.TryGetValue(key, out var v) ? v : null));
        }
        if (keys.Count == 0)
            return;
        var table = Ident(set, set.Table);
        var conditions = new List<string> { "company_id = @company" };
        if (set.HasSoftDelete)
            conditions.Add(NotDeleted);
        if (!string.IsNullOrWhiteSpace(excludeId))
            conditions.Add($"{Ident(set, set.IdColumn)} <> @excludeId");
        await using var command = CreateCommand(connection, transaction,
            $"SELECT COUNT(*) FROM {table} WHERE {string.Join(" AND ", conditions)}");
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(excludeId))
            BindId(command, "@excludeId", set, excludeId);
        var p = 0;
        foreach (var (columnName, value) in keys)
        {
            var param = $"@uq{p++}";
            var colIdent = Ident(set, columnName);
            // Append the equality condition by rebuilding the command text once.
            command.CommandText += value is null
                ? $" AND {colIdent} IS NULL"
                : $" AND {colIdent} = {param}";
            if (value is not null)
            {
                var defCol = set.Columns.FirstOrDefault(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
                if (defCol is not null)
                    BindColumnValue(command, param, defCol, value);
                else
                    Add(command, param, value);
            }
        }
        var count = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        if (count > 0)
            throw new InvalidOperationException($"A row with the same {string.Join(" + ", keys.Select(k => k.Column))} already exists in set '{set.Key}' for this company.");
    }

    private async Task<string> InsertRowAsync(DefSet set, DbConnection connection, DbTransaction transaction, string companyId, string? requestedId, IReadOnlyDictionary<string, object?> values, string actor, CancellationToken cancellationToken)
    {
        var table = Ident(set, set.Table);
        var columns = new List<string>();
        var parameters = new List<string>();
        var newId = set.IdIsText ? (string.IsNullOrWhiteSpace(requestedId) ? Guid.NewGuid().ToString() : requestedId!) : null;

        void AddColumn(string columnName, string paramName)
        {
            columns.Add(Ident(set, columnName));
            parameters.Add(paramName);
        }

        if (set.IdIsText)
            AddColumn(set.IdColumn, "@id");
        AddColumn("company_id", "@company");
        foreach (var fixedCol in set.FixedValues.Keys)
            AddColumn(fixedCol, $"@fixed_{fixedCol}");
        foreach (var col in set.Columns)
            AddColumn(col.Name, $"@v_{col.Name}");
        if (set.HasActive)
            AddColumn("is_active", "@active");
        if (set.HasSoftDelete)
            AddColumn("is_deleted", "@deleted");
        if (set.HasAuditColumns)
            AddColumn("created_by", "@actor");

        var sql = $"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", parameters)})";
        if (!set.IdIsText && IsPg)
            sql += $" RETURNING {Ident(set, set.IdColumn)}";
        await using var command = CreateCommand(connection, transaction, sql);
        if (set.IdIsText)
            Add(command, "@id", newId!);
        Add(command, "@company", companyId.Trim());
        foreach (var (k, v) in set.FixedValues)
            Add(command, $"@fixed_{k}", v);
        foreach (var col in set.Columns)
            BindColumnValue(command, $"@v_{col.Name}", col, values.TryGetValue(col.Name, out var v) ? v : null);
        if (set.HasActive)
            Add(command, "@active", BoolParam(values.TryGetValue("is_active", out var a) ? ToBool(a, true) : true));
        if (set.HasSoftDelete)
            Add(command, "@deleted", BoolParam(false));
        if (set.HasAuditColumns)
            Add(command, "@actor", actor);

        if (!set.IdIsText && IsPg)
        {
            var generated = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return Convert.ToString(generated, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (set.IdIsText)
            return newId!;
        await using var lastId = CreateCommand(connection, transaction, "SELECT last_insert_rowid()");
        var sqliteId = await lastId.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToString(sqliteId, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private async Task UpdateRowAsync(DefSet set, DbConnection connection, DbTransaction transaction, string companyId, string id, IReadOnlyDictionary<string, object?> values, string actor, CancellationToken cancellationToken)
    {
        var table = Ident(set, set.Table);
        var sets = new List<string>();
        foreach (var col in set.Columns)
            sets.Add($"{Ident(set, col.Name)} = @v_{col.Name}");
        if (set.HasActive && values.ContainsKey("is_active"))
            sets.Add("is_active = @active");
        if (set.HasAuditColumns)
        {
            sets.Add("updated_by = @actor");
            sets.Add($"updated_at = {NowExpr}");
        }
        var where = $"company_id = @company AND {Ident(set, set.IdColumn)} = @id" + (set.HasSoftDelete ? $" AND {NotDeleted}" : string.Empty);
        await using var command = CreateCommand(connection, transaction,
            $"UPDATE {table} SET {string.Join(", ", sets)} WHERE {where}");
        Add(command, "@company", companyId.Trim());
        BindId(command, "@id", set, id);
        foreach (var col in set.Columns)
            BindColumnValue(command, $"@v_{col.Name}", col, values.TryGetValue(col.Name, out var v) ? v : null);
        if (set.HasActive && values.ContainsKey("is_active"))
            Add(command, "@active", BoolParam(ToBool(values["is_active"], true)));
        if (set.HasAuditColumns)
            Add(command, "@actor", actor);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException($"Row '{id}' in set '{set.Key}' could not be updated (missing or deleted).");
    }

    public async Task SoftDeleteAsync(DefSet set, string companyId, string id, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(set);
        var table = Ident(set, set.Table);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        companyId = await ResolveCompanyScopeAsync(set, connection, companyId, cancellationToken).ConfigureAwait(false);
        string sql;
        if (set.HasSoftDelete)
        {
            var audit = set.HasAuditColumns ? $", updated_by = @actor, updated_at = {NowExpr}" : string.Empty;
            sql = $"UPDATE {table} SET is_deleted = {DeletedValue}{audit} WHERE company_id = @company AND {Ident(set, set.IdColumn)} = @id AND {NotDeleted}";
        }
        else
        {
            // Legacy sets without an is_deleted column (targets, device routes,
            // material attributes) are physically deleted — the only honest
            // delete those schemas support.
            sql = $"DELETE FROM {table} WHERE company_id = @company AND {Ident(set, set.IdColumn)} = @id";
        }
        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        BindId(command, "@id", set, id);
        if (set.HasSoftDelete && set.HasAuditColumns)
            Add(command, "@actor", actor);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException($"Row '{id}' in set '{set.Key}' was not found or is already deleted.");
    }

    public async Task SetActiveAsync(DefSet set, string companyId, string id, bool isActive, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(set);
        if (!set.HasActive)
            throw new NotSupportedException($"Definition set '{set.Key}' has no active flag.");
        var table = Ident(set, set.Table);
        var audit = set.HasAuditColumns ? $", updated_by = @actor, updated_at = {NowExpr}" : string.Empty;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        companyId = await ResolveCompanyScopeAsync(set, connection, companyId, cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"UPDATE {table} SET is_active = {ActiveValue(isActive)}{audit} WHERE company_id = @company AND {Ident(set, set.IdColumn)} = @id" + (set.HasSoftDelete ? $" AND {NotDeleted}" : string.Empty));
        Add(command, "@company", companyId.Trim());
        BindId(command, "@id", set, id);
        if (set.HasAuditColumns)
            Add(command, "@actor", actor);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException($"Row '{id}' in set '{set.Key}' was not found.");
    }

    // ------------------------------------------------------------ installments

    public async Task<string> CreateInstallmentAsync(string companyId, InstallmentPlan plan, IReadOnlyList<InstallmentScheduleRow> schedule, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(schedule);
        if (string.IsNullOrWhiteSpace(plan.Id))
            plan.Id = Guid.NewGuid().ToString();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var currencyCode = string.IsNullOrWhiteSpace(plan.CurrencyCode)
                ? FxRates.ResolveBaseCurrencyByCode(connection, transaction, _provider, companyId)
                : plan.CurrencyCode.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(currencyCode) || currencyCode.Length != 3)
                throw new InvalidOperationException("A valid company or plan currency is required before creating an installment plan.");
            plan.CurrencyCode = currencyCode;
            await using (var insert = CreateCommand(connection, transaction,
                "INSERT INTO installments (id, company_id, party_code, doc_ref, total_amount, down_payment, installment_count, start_date, status, notes, currency_code, created_by) VALUES (@id, @company, @party, @ref, @total, @down, @count, @start, @status, @notes, @currency, @actor)"))
            {
                Add(insert, "@id", plan.Id);
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@party", plan.PartyCode.Trim());
                Add(insert, "@ref", (object?)NullIfBlank(plan.DocRef) ?? DBNull.Value);
                Add(insert, "@total", plan.TotalAmount);
                Add(insert, "@down", plan.DownPayment);
                Add(insert, "@count", (long)plan.InstallmentCount);
                Add(insert, "@start", FormatDate(plan.StartDate));
                Add(insert, "@status", plan.Status);
                Add(insert, "@notes", (object?)NullIfBlank(plan.Notes) ?? DBNull.Value);
                Add(insert, "@currency", currencyCode);
                Add(insert, "@actor", actor);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            foreach (var row in schedule)
            {
                if (string.IsNullOrWhiteSpace(row.Id))
                    row.Id = Guid.NewGuid().ToString();
                row.InstallmentId = plan.Id;
                await using var insertRow = CreateCommand(connection, transaction,
                    "INSERT INTO installment_schedule (id, company_id, installment_id, seq, due_date, amount, paid_amount, status, created_by) VALUES (@id, @company, @plan, @seq, @due, @amount, 0, @status, @actor)");
                Add(insertRow, "@id", row.Id);
                Add(insertRow, "@company", companyId.Trim());
                Add(insertRow, "@plan", plan.Id);
                Add(insertRow, "@seq", (long)row.Seq);
                Add(insertRow, "@due", FormatDate(row.DueDate));
                Add(insertRow, "@amount", row.Amount);
                Add(insertRow, "@status", row.Status);
                Add(insertRow, "@actor", actor);
                await insertRow.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return plan.Id;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<InstallmentPlan>> ListInstallmentsAsync(string companyId, string? partyCode, string? status, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var filters = new List<string> { "i.company_id = @company", NotDeleted.Replace("is_deleted", "i.is_deleted") };
        if (!string.IsNullOrWhiteSpace(partyCode))
            filters.Add("i.party_code = @party");
        if (!string.IsNullOrWhiteSpace(status))
            filters.Add("i.status = @status");
        await using var command = CreateCommand(connection, null,
            $@"SELECT i.id, i.party_code, i.doc_ref, i.total_amount, i.down_payment, i.installment_count, i.start_date, i.status, i.notes, i.currency_code,
                      COALESCE((SELECT SUM(paid_amount) FROM installment_schedule s WHERE s.installment_id = i.id), 0) AS paid_total
               FROM installments i
               WHERE {string.Join(" AND ", filters)}
               ORDER BY i.start_date, i.party_code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(partyCode))
            Add(command, "@party", partyCode.Trim());
        if (!string.IsNullOrWhiteSpace(status))
            Add(command, "@status", status.Trim());
        var result = new List<InstallmentPlan>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new InstallmentPlan
            {
                Id = ReadString(reader, 0) ?? string.Empty,
                PartyCode = ReadString(reader, 1) ?? string.Empty,
                DocRef = ReadString(reader, 2),
                TotalAmount = ReadDecimal(reader, 3),
                DownPayment = ReadDecimal(reader, 4),
                InstallmentCount = (int)ReadLong(reader, 5),
                StartDate = ReadDate(reader, 6) ?? DateOnly.MinValue,
                Status = ReadString(reader, 7) ?? InstallmentStatuses.Active,
                Notes = ReadString(reader, 8),
                CurrencyCode = ReadString(reader, 9) ?? string.Empty,
                PaidTotal = ReadDecimal(reader, 10)
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<InstallmentScheduleRow>> ListScheduleAsync(string companyId, string installmentId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            @"SELECT s.id, s.installment_id, s.seq, s.due_date, s.amount, s.paid_amount, s.paid_date, s.status,
                      (SELECT e.source_doc_no
                       FROM journal_entries e
                       WHERE CAST(e.company_id AS TEXT) = CAST(c.company_id AS TEXT)
                         AND e.reference_number = ('INS:' || s.id)
                         AND e.source_doc_type = 'RCV'
                         AND e.status = 1
                       ORDER BY e.posted_at DESC, e.journal_entry_id DESC
                       LIMIT 1) AS receipt_no
               FROM installment_schedule s
               INNER JOIN companies c ON c.company_code = s.company_id
               WHERE s.company_id = @company AND s.installment_id = @plan
               ORDER BY s.seq");
        Add(command, "@company", companyId.Trim());
        Add(command, "@plan", installmentId);
        var result = new List<InstallmentScheduleRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadScheduleRow(reader));
        return result;
    }

    public async Task SoftDeleteInstallmentAsync(string companyId, string installmentId, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(installmentId))
            throw new ArgumentException("Installment plan is required.", nameof(installmentId));
        if (string.IsNullOrWhiteSpace(actor))
            throw new ArgumentException("Actor is required.", nameof(actor));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A plan with any recorded payment is accounting history, not a
            // disposable setup row. It must be reversed through the linked
            // accounting document before it can be removed from active lists.
            await using (var paid = CreateCommand(connection, transaction,
                "SELECT COUNT(*) FROM installment_schedule WHERE company_id = @company AND installment_id = @id AND paid_amount > 0"))
            {
                Add(paid, "@company", companyId.Trim());
                Add(paid, "@id", installmentId.Trim());
                var paidRows = Convert.ToInt64(
                    await paid.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                if (paidRows > 0)
                    throw new InvalidOperationException(
                        "An installment plan with recorded payments cannot be deleted. Reverse its linked accounting documents first.");
            }

            await using var command = CreateCommand(connection, transaction,
                $"UPDATE installments SET is_deleted = {DeletedValue}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", installmentId.Trim());
            Add(command, "@actor", actor.Trim());
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Installment plan was not found or is already deleted.");

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }
    /// <summary>
    /// Direct schedule mutation is disabled. Only the posted customer receipt
    /// transaction may update installment paid amounts and status.
    /// </summary>
    public Task<InstallmentScheduleRow> CollectInstallmentAsync(
        string companyId, string scheduleId, decimal amount, DateOnly paidDate,
        string actor, CancellationToken cancellationToken = default)
        => Task.FromException<InstallmentScheduleRow>(
            new NotSupportedException("Installment collections must be completed through a customer receipt voucher."));

    private static InstallmentScheduleRow ReadScheduleRow(DbDataReader reader) => new()
    {
        Id = ReadString(reader, 0) ?? string.Empty,
        InstallmentId = ReadString(reader, 1) ?? string.Empty,
        Seq = (int)ReadLong(reader, 2),
        DueDate = ReadDate(reader, 3) ?? DateOnly.MinValue,
        Amount = ReadDecimal(reader, 4),
        PaidAmount = ReadDecimal(reader, 5),
        PaidDate = ReadDate(reader, 6),
        Status = ReadString(reader, 7) ?? ScheduleStatuses.Due,
        ReceiptNo = reader.FieldCount == 9 ? ReadString(reader, 8) : null
    };

    private static DeliveryRequest ReadDeliveryRequest(DbDataReader reader) => new()
    {
        Id = ReadString(reader, 0) ?? string.Empty,
        DocNo = (int)ReadLong(reader, 1),
        RequestDate = ReadDate(reader, 2) ?? DateOnly.MinValue,
        PartyCode = ReadString(reader, 3),
        Address = ReadString(reader, 4),
        AreaCode = ReadString(reader, 5),
        DriverCode = ReadString(reader, 6),
        Status = ReadString(reader, 7) ?? DeliveryStatuses.Pending,
        Amount = ReadDecimal(reader, 8),
        Notes = ReadString(reader, 9),
        SalesDocId = reader.IsDBNull(10) ? null : ReadLong(reader, 10),
        SalesDocKind = ReadString(reader, 11),
        VehicleNo = ReadString(reader, 12),
        DeliveredAt = ReadString(reader, 13),
        ReceivedBy = ReadString(reader, 14),
        SignatureImage = reader.IsDBNull(15) ? null : (byte[])reader.GetValue(15)
    };

    /// <summary>
    /// Allow-list identifier check: the identifier must be declared by the
    /// set descriptor (table, id column, editable/fixed columns, audit and
    /// flag columns) and match the strict identifier shape. Anything else
    /// throws before SQL is built.
    /// </summary>
    private static string Ident(DefSet set, string identifier)
    {
        if (identifier is null || !SafePattern.IsMatch(identifier))
            throw new ArgumentException($"Unsafe SQL identifier '{identifier}'.");
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            set.Table, set.IdColumn, set.OrderByColumn,
            "company_id", "is_active", "is_deleted", "created_by", "created_at", "updated_by", "updated_at"
        };
        foreach (var col in set.Columns)
            allowed.Add(col.Name);
        foreach (var key in set.FixedValues.Keys)
            allowed.Add(key);
        foreach (var key in set.UniqueKeys)
            allowed.Add(key);
        if (!allowed.Contains(identifier))
            throw new ArgumentException($"SQL identifier '{identifier}' is not in the allow-list of definition set '{set.Key}'.");
        return identifier;
    }

    private void BindId(DbCommand command, string name, DefSet set, string id)
    {
        if (set.IdIsText)
            Add(command, name, id);
        else if (long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
            Add(command, name, numeric);
        else
            throw new InvalidOperationException($"Id '{id}' is not valid for set '{set.Key}'.");
    }

    private void BindColumnValue(DbCommand command, string name, DefColumn column, object? value)
    {
        if (value is null)
        {
            // Bool columns are NOT NULL switches: bind false. Columns flagged
            // HasDefault are NOT NULL with a schema default: bind the type zero.
            object nullValue = column.Type switch
            {
                DefColumnType.Bool => BoolParam(false),
                DefColumnType.Number when column.HasDefault => 0m,
                DefColumnType.Integer when column.HasDefault => 0L,
                DefColumnType.Text when column.HasDefault => string.Empty,
                _ => DBNull.Value
            };
            Add(command, name, nullValue);
            return;
        }
        switch (column.Type)
        {
            case DefColumnType.Text:
                Add(command, name, Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim());
                break;
            case DefColumnType.Number:
                Add(command, name, Convert.ToDecimal(value, CultureInfo.InvariantCulture));
                break;
            case DefColumnType.Integer:
                Add(command, name, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case DefColumnType.Bool:
                Add(command, name, BoolParam(ToBool(value, false)));
                break;
            case DefColumnType.Date:
                Add(command, name, NormalizeDate(value));
                break;
            default:
                Add(command, name, value);
                break;
        }
    }

    private object BoolParam(bool value) => IsPg ? value : (value ? 1L : 0L);

    private static bool ToBool(object? value, bool fallback) => value switch
    {
        null => fallback,
        bool b => b,
        long l => l != 0,
        int i => i != 0,
        string s when bool.TryParse(s, out var parsed) => parsed,
        string s => s == "1",
        _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture)
    };

    private static string NormalizeDate(object value) => value switch
    {
        DateOnly d => FormatDate(d),
        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        string s when s.Length >= 10 => s[..10],
        string s => s,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
    };

    private static object? ReadColumnValue(DbDataReader reader, int ordinal, DefColumn column)
    {
        if (reader.IsDBNull(ordinal))
            return null;
        return column.Type switch
        {
            DefColumnType.Number => ReadDecimal(reader, ordinal),
            DefColumnType.Integer => ReadLong(reader, ordinal),
            DefColumnType.Bool => ReadBool(reader, ordinal),
            DefColumnType.Date => ReadDate(reader, ordinal)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => ReadString(reader, ordinal)
        };
    }

    /// <summary>True when a live canonical party owns this ledger id in the
    /// company (the legacy installment-plan fallback: plans created before
    /// unification stored the numeric ledger id in party_code).</summary>
    private async Task<bool> PartyExistsByLedgerIdAsync(DbConnection connection, DbTransaction transaction, string companyId, long ledgerId, CancellationToken cancellationToken)
    {
        if (!PartyLedger.TableExists(connection, transaction, _provider, "parties"))
            return true; // Hand-built fixtures without the parties table keep the historical numeric behavior.
        await using var command = CreateCommand(connection, transaction,
            $"SELECT COUNT(*) FROM parties WHERE company_id = @company AND ledger_id = @party AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@party", ledgerId);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0;
    }

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string FormatDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private DbConnection CreateConnection() => IsPg
        ? new NpgsqlConnection(_connectionString)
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

    private static string? ReadString(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static long ReadLong(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0L : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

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
            long l => l != 0,
            int i => i != 0,
            string s => s == "1" || bool.TryParse(s, out var parsed) && parsed,
            _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture)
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
