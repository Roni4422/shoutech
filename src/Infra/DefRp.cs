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
        if (!InstallmentModes.All.Contains(plan.Mode, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select a supported installment operation mode.");
        if (string.Equals(plan.Mode, InstallmentModes.Independent, StringComparison.OrdinalIgnoreCase)
            && (plan.SourceDocId is not null || !string.IsNullOrWhiteSpace(plan.SourceDocTable)))
            throw new InvalidOperationException("Independent installment plans cannot carry an invoice source link.");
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

            if (string.IsNullOrWhiteSpace(plan.PartyCode))
                throw new InvalidOperationException("A customer is required for an installment plan.");
            if (plan.TotalAmount <= 0m || plan.DownPayment < 0m || plan.DownPayment >= plan.TotalAmount)
                throw new InvalidOperationException("Installment total and down payment are outside the permitted range.");
            if (plan.DownPayment > 0m)
                throw new InvalidOperationException(
                    "A down payment cannot reduce the installment balance by manual entry. Post the customer receipt first and create the plan for the verified outstanding balance.");
            if (plan.InstallmentCount <= 0 || schedule.Count != plan.InstallmentCount)
                throw new InvalidOperationException("The installment schedule count must match the plan.");
            if (schedule.Any(row => row.Amount <= 0m || row.Seq <= 0)
                || schedule.Select(row => row.Seq).Distinct().Count() != schedule.Count
                || schedule.Sum(row => row.Amount) != plan.TotalAmount - plan.DownPayment)
                throw new InvalidOperationException("The installment schedule must be positive, uniquely sequenced, and equal the financed balance.");

            if (string.Equals(plan.Mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase))
            {
                await using var customer = CreateCommand(connection, transaction,
                    $"SELECT COUNT(*) FROM parties WHERE company_id = @company AND kind = 'C' AND code = @party AND is_active = {ActiveValue(true)} AND {NotDeleted}");
                Add(customer, "@company", companyId.Trim());
                Add(customer, "@party", plan.PartyCode.Trim());
                var customerCount = Convert.ToInt64(
                    await customer.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                if (customerCount != 1)
                    throw new InvalidOperationException("The selected customer does not exist, is inactive, or belongs to another company.");
            }

            if (string.Equals(plan.Mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(plan.SourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
                    || plan.SourceDocId is not long sourceDocId || sourceDocId <= 0)
                    throw new InvalidOperationException(
                        "An invoice-linked installment plan must reference a posted sales invoice or POS sale.");

                string companyGuid;
                await using (var company = CreateCommand(connection, transaction,
                    "SELECT company_id FROM companies WHERE company_code = @company OR CAST(company_id AS TEXT) = @company LIMIT 1"))
                {
                    Add(company, "@company", companyId.Trim());
                    companyGuid = Convert.ToString(
                        await company.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                        CultureInfo.InvariantCulture) ?? string.Empty;
                }
                if (!Guid.TryParse(companyGuid, out _))
                    throw new InvalidOperationException("The installment company could not be resolved to its stable company identity.");

                string sourceDocNo;
                string sourceDocKind;
                long sourcePartyId;
                decimal sourceTotal;
                decimal sourcePaid;
                string sourceCurrency;
                await using (var source = CreateCommand(connection, transaction,
                    $@"SELECT doc_no, doc_kind, party_id, grand_total, paid_amount, currency_code
                    FROM sales_documents
                    WHERE CAST(company_id AS TEXT) IN (@company, @companyGuid)
                      AND doc_id = @doc
                      AND doc_kind IN ('SAL', 'POS')
                      AND status = 'Posted'
                      AND {NotDeleted}" + (_provider == "PostgreSQL" ? " FOR UPDATE" : "")))
                {
                    Add(source, "@company", companyId.Trim());
                    Add(source, "@companyGuid", companyGuid);
                    Add(source, "@doc", sourceDocId);
                    await using var reader = await source.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        throw new InvalidOperationException("The installment source must be a posted sales invoice or POS sale in the active company.");
                    sourceDocNo = ReadString(reader, 0) ?? string.Empty;
                    sourceDocKind = ReadString(reader, 1) ?? string.Empty;
                    sourcePartyId = reader.IsDBNull(2) ? 0 : Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture);
                    sourceTotal = ReadDecimal(reader, 3);
                    sourcePaid = ReadDecimal(reader, 4);
                    sourceCurrency = ReadString(reader, 5)?.Trim().ToUpperInvariant() ?? string.Empty;
                }

                var sourceLedgerId = PartyLedger.ResolveLedgerId(
                    connection, transaction, _provider, companyId.Trim(), "C", plan.PartyCode.Trim());
                if (sourcePartyId <= 0 || sourceLedgerId is null || sourceLedgerId.Value != sourcePartyId)
                    throw new InvalidOperationException("The source invoice customer does not match the installment customer.");
                if (!string.Equals(sourceCurrency, currencyCode, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The installment currency must match the source invoice currency.");

                var sourceOpenAmount = sourceTotal - sourcePaid;
                if (sourceOpenAmount <= 0.005m
                    || Math.Abs(plan.TotalAmount - sourceOpenAmount) > 0.005m)
                    throw new InvalidOperationException(
                        $"The installment amount must equal the source invoice's verified open balance ({sourceOpenAmount:0.####}).");

                if (!string.IsNullOrWhiteSpace(plan.SourceDocKind)
                    && !string.Equals(plan.SourceDocKind, sourceDocKind, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The selected source document kind changed. Reload the invoice and retry.");

                await using (var duplicate = CreateCommand(connection, transaction,
                    $"""
                    SELECT COUNT(*) FROM installments
                    WHERE company_id = @company
                      AND status <> 'Cancelled' AND {NotDeleted}
                      AND source_doc_table = 'SALES' AND source_doc_id = @doc
                    """))
                {
                    Add(duplicate, "@company", companyId.Trim());
                    Add(duplicate, "@doc", sourceDocId);
                    if (Convert.ToInt64(await duplicate.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0)
                        throw new InvalidOperationException("This invoice already has an installment plan. Open the existing plan instead of creating another.");
                }

                plan.SourceDocTable = "SALES";
                plan.SourceDocKind = sourceDocKind;
                plan.SourceDocNo = sourceDocNo;
                plan.DocRef = sourceDocNo;
            }
            else
            {
                plan.SourceDocTable = null;
                plan.SourceDocId = null;
                plan.SourceDocKind = null;
                plan.SourceDocNo = null;
            }

            await using (var insert = CreateCommand(connection, transaction,
                "INSERT INTO installments (id, company_id, party_code, doc_ref, total_amount, down_payment, installment_count, start_date, status, notes, currency_code, source_doc_table, source_doc_id, source_doc_kind, source_doc_no, mode, created_by) VALUES (@id, @company, @party, @ref, @total, @down, @count, @start, @status, @notes, @currency, @sourceTable, @sourceId, @sourceKind, @sourceNo, @mode, @actor)"))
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
                Add(insert, "@sourceTable", (object?)plan.SourceDocTable ?? DBNull.Value);
                Add(insert, "@sourceId", (object?)plan.SourceDocId ?? DBNull.Value);
                Add(insert, "@sourceKind", (object?)plan.SourceDocKind ?? DBNull.Value);
                Add(insert, "@sourceNo", (object?)plan.SourceDocNo ?? DBNull.Value);
                Add(insert, "@mode", plan.Mode);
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
                      COALESCE((SELECT SUM(paid_amount) FROM installment_schedule s WHERE s.installment_id = i.id), 0) AS paid_total,
                      i.source_doc_table, i.source_doc_id, i.source_doc_kind, i.source_doc_no, i.mode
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
                PaidTotal = ReadDecimal(reader, 10),
                SourceDocTable = ReadString(reader, 11),
                SourceDocId = reader.IsDBNull(12) ? null : ReadLong(reader, 12),
                SourceDocKind = ReadString(reader, 13),
                SourceDocNo = ReadString(reader, 14),
                Mode = ReadString(reader, 15) ?? InstallmentModes.LegacyUnlinked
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
            $@"WITH schedule_base AS (
                  SELECT s.id, s.installment_id, s.seq, s.due_date, s.amount,
                         s.paid_amount, s.paid_date, s.status, s.company_id,
                         c.company_id AS company_guid
                  FROM installment_schedule s
                  INNER JOIN companies c ON c.company_code = s.company_id
                  WHERE s.company_id = @company AND s.installment_id = @plan
              ),
              receipt_options AS (
                  SELECT b.id AS schedule_id, e.source_doc_no, e.posted_at,
                         e.journal_entry_id, e.entry_date, v.amount,
                         COALESCE((
                             SELECT SUM(rv.amount)
                             FROM journal_entries r
                             INNER JOIN voucher_party_links rv ON rv.journal_entry_id = r.journal_entry_id
                             WHERE r.company_id = e.company_id
                               AND r.reference_number = ('INS-RETURN:' || b.id || ':' || e.source_doc_no)
                               AND r.source_doc_type = 'PAY' AND r.status = 1
                               AND rv.company_id = b.company_id
                               AND rv.party_kind = 'C' AND rv.doc_kind = 'PAY'
                               AND rv.party_id = v.party_id
                               AND rv.currency_code = v.currency_code
                               AND EXISTS (
                                   SELECT 1 FROM installment_allocation_refunds ar
                                   WHERE ar.company_id = b.company_id
                                     AND ar.schedule_id = b.id
                                     AND ar.refund_journal_id = r.journal_entry_id
                                     AND ar.reversal_journal_id IS NULL
                               )
                         ), 0) AS refunded_amount
                  FROM schedule_base b
                  INNER JOIN journal_entries e
                      ON CAST(e.company_id AS TEXT) = CAST(b.company_guid AS TEXT)
                     AND e.reference_number = ('INS:' || b.id)
                     AND e.source_doc_type = 'RCV' AND e.status = 1
                     AND e.reversal_of_entry_id IS NULL
                  INNER JOIN voucher_party_links v
                      ON v.journal_entry_id = e.journal_entry_id
                     AND v.company_id = b.company_id
                     AND v.party_kind = 'C' AND v.doc_kind = 'RCV'
              ),
              ranked_receipts AS (
                  SELECT *,
                         ROW_NUMBER() OVER (
                             PARTITION BY schedule_id
                             ORDER BY posted_at DESC, journal_entry_id DESC
                         ) AS receipt_rank
                  FROM receipt_options
              ),
              ranked_refundable AS (
                  SELECT *,
                         ROW_NUMBER() OVER (
                             PARTITION BY schedule_id
                             ORDER BY posted_at DESC, journal_entry_id DESC
                         ) AS refundable_rank
                  FROM receipt_options
                  WHERE amount > refunded_amount + 0.005
              ),
              refund_options AS (
                  SELECT b.id AS schedule_id, r.source_doc_no AS refund_voucher_no,
                         rv.amount AS refund_voucher_amount, r.posted_at, r.journal_entry_id
                  FROM schedule_base b
                  INNER JOIN journal_entries r
                      ON CAST(r.company_id AS TEXT) = CAST(b.company_guid AS TEXT)
                     AND r.reference_number LIKE ('INS-RETURN:' || b.id || ':%')
                     AND r.source_doc_type = 'PAY' AND r.status = 1
                     AND r.reversal_of_entry_id IS NULL
                  INNER JOIN voucher_party_links rv
                      ON rv.journal_entry_id = r.journal_entry_id
                     AND rv.company_id = b.company_id
                     AND rv.party_kind = 'C' AND rv.doc_kind = 'PAY'
                  INNER JOIN installment_allocation_refunds ar
                      ON ar.company_id = b.company_id
                     AND ar.schedule_id = b.id
                     AND ar.refund_journal_id = r.journal_entry_id
                     AND ar.reversal_journal_id IS NULL
              ),
              ranked_refunds AS (
                  SELECT *,
                         ROW_NUMBER() OVER (
                             PARTITION BY schedule_id
                             ORDER BY posted_at DESC, journal_entry_id DESC
                         ) AS refund_rank
                  FROM refund_options
              )
              SELECT b.id, b.installment_id, b.seq, b.due_date, b.amount,
                     b.paid_amount, b.paid_date, b.status,
                     lr.source_doc_no AS receipt_no,
                     lr.amount AS receipt_amount,
                     lr.refunded_amount AS refunded_receipt_amount,
                     rf.source_doc_no AS refundable_receipt_no,
                     rf.amount AS refundable_receipt_amount,
                     rf.refunded_amount AS refunded_refundable_receipt_amount,
                     (SELECT mp.reference_no FROM installment_manual_payments mp
                      WHERE mp.company_id = b.company_id AND mp.schedule_id = b.id
                        AND {NotDeleted.Replace("is_deleted", "mp.is_deleted")}
                      ORDER BY mp.paid_date DESC, mp.created_at DESC LIMIT 1) AS manual_payment_reference,
                     rr.refund_voucher_no, rr.refund_voucher_amount
              FROM schedule_base b
              LEFT JOIN ranked_receipts lr
                  ON lr.schedule_id = b.id AND lr.receipt_rank = 1
              LEFT JOIN ranked_refundable rf
                  ON rf.schedule_id = b.id AND rf.refundable_rank = 1
              LEFT JOIN ranked_refunds rr
                  ON rr.schedule_id = b.id AND rr.refund_rank = 1
              ORDER BY b.seq");
        Add(command, "@company", companyId.Trim());
        Add(command, "@plan", installmentId);
        var result = new List<InstallmentScheduleRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadScheduleRow(reader));
        return result;
    }

    public async Task<IReadOnlyList<UpcomingInstallmentRow>> ListUpcomingInstallmentsAsync(
        string companyId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (from > to)
            throw new ArgumentException("The start date must not be after the end date.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $@"SELECT s.id, s.installment_id, i.party_code, i.doc_ref, s.seq,
                      s.due_date, s.amount, s.paid_amount
               FROM installment_schedule s
               INNER JOIN installments i
                   ON i.id = s.installment_id AND i.company_id = s.company_id
               WHERE s.company_id = @company
                 AND i.status = @active
                 AND {NotDeleted.Replace("is_deleted", "i.is_deleted")}
                 AND s.due_date >= @from AND s.due_date <= @to
                 AND s.status <> @paid
                 AND (s.amount - s.paid_amount) > 0.005
               ORDER BY s.due_date, i.party_code, s.seq
               LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@active", InstallmentStatuses.Active);
        Add(command, "@from", FormatDate(from));
        Add(command, "@to", FormatDate(to));
        Add(command, "@paid", ScheduleStatuses.Paid);

        var result = new List<UpcomingInstallmentRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new UpcomingInstallmentRow
            {
                ScheduleId = ReadString(reader, 0) ?? string.Empty,
                InstallmentId = ReadString(reader, 1) ?? string.Empty,
                PartyCode = ReadString(reader, 2) ?? string.Empty,
                DocRef = ReadString(reader, 3),
                Seq = (int)ReadLong(reader, 4),
                DueDate = ReadDate(reader, 5) ?? DateOnly.MinValue,
                Amount = ReadDecimal(reader, 6),
                PaidAmount = ReadDecimal(reader, 7)
            });
        }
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

            await using (var voucherHistory = CreateCommand(connection, transaction,
                """
                SELECT COUNT(*)
                FROM installment_schedule s
                WHERE s.company_id = @company AND s.installment_id = @id
                  AND EXISTS (
                      SELECT 1
                      FROM journal_entries j
                      JOIN companies c
                        ON CAST(c.company_id AS TEXT) = CAST(j.company_id AS TEXT)
                      WHERE c.company_code = @company
                        AND (j.reference_number = 'INS:' || s.id
                          OR j.reference_number LIKE 'INS-RETURN:' || s.id || ':%')
                  )
                """))
            {
                Add(voucherHistory, "@company", companyId.Trim());
                Add(voucherHistory, "@id", installmentId.Trim());
                var historyCount = Convert.ToInt64(
                    await voucherHistory.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                if (historyCount > 0)
                    throw new InvalidOperationException(
                        "An installment plan with posted receipt or refund voucher history cannot be deleted.");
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

    public async Task<InstallmentScheduleRow> RecordManualInstallmentPaymentAsync(
        string companyId, string scheduleId, decimal amount, DateOnly paidDate,
        string? referenceNo, string? notes, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(scheduleId))
            throw new ArgumentException("Installment schedule row is required.", nameof(scheduleId));
        if (string.IsNullOrWhiteSpace(actor))
            throw new ArgumentException("An actor is required.", nameof(actor));
        if (amount <= 0m)
            throw new InvalidOperationException("A manual installment payment must be greater than zero.");
        if (paidDate > DateOnly.FromDateTime(DateTime.Today))
            throw new InvalidOperationException("A manual installment payment date cannot be in the future.");
        if (referenceNo?.Length > 160)
            throw new InvalidOperationException("The manual payment reference cannot exceed 160 characters.");
        if (notes?.Length > 2000)
            throw new InvalidOperationException("Manual payment notes cannot exceed 2000 characters.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        string installmentId;
        try
        {
            decimal scheduledAmount;
            decimal paidAmount;
            string mode;
            await using (var select = CreateCommand(connection, transaction,
                $@"SELECT s.installment_id, s.amount, s.paid_amount, i.mode
                   FROM installment_schedule s
                   INNER JOIN installments i
                       ON i.id = s.installment_id AND i.company_id = s.company_id
                   WHERE s.company_id = @company
                     AND s.id = @schedule
                     AND i.is_deleted = {ActiveValue(false)}
                     AND i.status = @active" +
                   (_provider == "PostgreSQL" ? " FOR UPDATE OF s, i" : "")))
            {
                Add(select, "@company", companyId.Trim());
                Add(select, "@schedule", scheduleId.Trim());
                Add(select, "@active", InstallmentStatuses.Active);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("The installment schedule row was not found in the active company.");
                installmentId = ReadString(reader, 0) ?? string.Empty;
                scheduledAmount = ReadDecimal(reader, 1);
                paidAmount = ReadDecimal(reader, 2);
                mode = ReadString(reader, 3) ?? InstallmentModes.LegacyUnlinked;
            }

            if (!string.Equals(mode, InstallmentModes.Independent, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Manual payments are available only for independent installment plans.");
            var remaining = scheduledAmount - paidAmount;
            if (remaining <= 0.005m)
                throw new InvalidOperationException("This installment is already fully paid.");
            if (amount > remaining + 0.005m)
                throw new InvalidOperationException($"The payment exceeds this installment's remaining balance ({remaining:0.####}).");

            var appliedAmount = amount >= remaining - 0.005m ? remaining : amount;
            var newPaidAmount = paidAmount + appliedAmount;
            var newStatus = newPaidAmount >= scheduledAmount - 0.005m
                ? ScheduleStatuses.Paid
                : ScheduleStatuses.Partial;
            if (newStatus == ScheduleStatuses.Paid)
                newPaidAmount = scheduledAmount;

            await using (var insert = CreateCommand(connection, transaction,
                @"INSERT INTO installment_manual_payments
                  (id, company_id, installment_id, schedule_id, amount, paid_date, reference_no, notes, created_by)
                  VALUES (@id, @company, @plan, @schedule, @amount, @paidDate, @reference, @notes, @actor)"))
            {
                Add(insert, "@id", Guid.NewGuid().ToString("D"));
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@plan", installmentId);
                Add(insert, "@schedule", scheduleId.Trim());
                Add(insert, "@amount", appliedAmount);
                Add(insert, "@paidDate", FormatDate(paidDate));
                Add(insert, "@reference", (object?)NullIfBlank(referenceNo) ?? DBNull.Value);
                Add(insert, "@notes", (object?)NullIfBlank(notes) ?? DBNull.Value);
                Add(insert, "@actor", actor.Trim());
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var updateSchedule = CreateCommand(connection, transaction,
                @"UPDATE installment_schedule
                  SET paid_amount = @paidAmount, paid_date = @paidDate, status = @status
                  WHERE company_id = @company AND installment_id = @plan AND id = @schedule"))
            {
                Add(updateSchedule, "@paidAmount", newPaidAmount);
                Add(updateSchedule, "@paidDate", FormatDate(paidDate));
                Add(updateSchedule, "@status", newStatus);
                Add(updateSchedule, "@company", companyId.Trim());
                Add(updateSchedule, "@plan", installmentId);
                Add(updateSchedule, "@schedule", scheduleId.Trim());
                if (await updateSchedule.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The installment schedule changed while recording the payment. Retry the operation.");
            }

            await using (var updatePlan = CreateCommand(connection, transaction,
                $@"UPDATE installments
                   SET status = CASE
                       WHEN NOT EXISTS (
                           SELECT 1 FROM installment_schedule s
                           WHERE s.company_id = installments.company_id
                             AND s.installment_id = installments.id
                             AND s.paid_amount < s.amount - 0.005
                       ) THEN @completed ELSE @active END,
                       updated_by = @actor, updated_at = {NowExpr}
                   WHERE company_id = @company AND id = @plan AND is_deleted = {ActiveValue(false)}"))
            {
                Add(updatePlan, "@completed", InstallmentStatuses.Completed);
                Add(updatePlan, "@active", InstallmentStatuses.Active);
                Add(updatePlan, "@actor", actor.Trim());
                Add(updatePlan, "@company", companyId.Trim());
                Add(updatePlan, "@plan", installmentId);
                if (await updatePlan.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The installment plan changed while recording the payment. Retry the operation.");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        var updatedRows = await ListScheduleAsync(companyId, installmentId, cancellationToken).ConfigureAwait(false);
        return updatedRows.First(row => string.Equals(row.Id, scheduleId, StringComparison.Ordinal));
    }

    public async Task<IReadOnlyList<InstallmentManualPayment>> ListManualInstallmentPaymentsAsync(
        string companyId, string installmentId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(installmentId))
            throw new ArgumentException("Installment plan is required.", nameof(installmentId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $@"SELECT id, installment_id, schedule_id, amount, paid_date, reference_no, notes
              FROM installment_manual_payments
              WHERE company_id = @company AND installment_id = @plan AND {NotDeleted}
              ORDER BY paid_date, created_at, id");
        Add(command, "@company", companyId.Trim());
        Add(command, "@plan", installmentId.Trim());
        var result = new List<InstallmentManualPayment>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new InstallmentManualPayment
            {
                Id = ReadString(reader, 0) ?? string.Empty,
                InstallmentId = ReadString(reader, 1) ?? string.Empty,
                ScheduleId = ReadString(reader, 2) ?? string.Empty,
                Amount = ReadDecimal(reader, 3),
                PaidDate = ReadDate(reader, 4) ?? DateOnly.MinValue,
                ReferenceNo = ReadString(reader, 5),
                Notes = ReadString(reader, 6)
            });
        }
        return result;
    }

    // ----------------------------------------------------------------- loyalty

    public async Task<IReadOnlyList<LoyaltyAccount>> ListLoyaltyAccountsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, party_code, points_balance FROM loyalty_accounts WHERE company_id = @company AND {NotDeleted} ORDER BY party_code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<LoyaltyAccount>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new LoyaltyAccount
            {
                Id = ReadString(reader, 0) ?? string.Empty,
                PartyCode = ReadString(reader, 1) ?? string.Empty,
                PointsBalance = ReadDecimal(reader, 2)
            });
        }
        return result;
    }

    public async Task<IReadOnlyList<LoyaltyEntry>> ListLoyaltyEntriesAsync(string companyId, string accountId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            "SELECT id, account_id, entry_date, points, doc_ref, notes FROM loyalty_entries WHERE company_id = @company AND account_id = @account ORDER BY entry_date, created_at");
        Add(command, "@company", companyId.Trim());
        Add(command, "@account", accountId);
        var result = new List<LoyaltyEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new LoyaltyEntry
            {
                Id = ReadString(reader, 0) ?? string.Empty,
                AccountId = ReadString(reader, 1) ?? string.Empty,
                EntryDate = ReadDate(reader, 2) ?? DateOnly.MinValue,
                Points = ReadDecimal(reader, 3),
                DocRef = ReadString(reader, 4),
                Notes = ReadString(reader, 5)
            });
        }
        return result;
    }

    public async Task<decimal> AdjustLoyaltyAsync(string companyId, string partyCode, decimal pointsDelta, string? docRef, string? notes, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(partyCode))
            throw new InvalidOperationException("Party code is required for a loyalty adjustment.");
        if (pointsDelta == 0)
            throw new InvalidOperationException("Points adjustment cannot be zero.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string accountId;
            decimal balance;
            await using (var load = CreateCommand(connection, transaction,
                $"SELECT id, points_balance FROM loyalty_accounts WHERE company_id = @company AND party_code = @party AND {NotDeleted}"))
            {
                Add(load, "@company", companyId.Trim());
                Add(load, "@party", partyCode.Trim());
                await using var reader = await load.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    accountId = ReadString(reader, 0) ?? string.Empty;
                    balance = ReadDecimal(reader, 1);
                }
                else
                {
                    if (pointsDelta < 0)
                        throw new InvalidOperationException($"No loyalty account exists for party '{partyCode.Trim()}'; points cannot be redeemed.");
                    accountId = Guid.NewGuid().ToString();
                    balance = 0m;
                    await using var insertAccount = CreateCommand(connection, transaction,
                        "INSERT INTO loyalty_accounts (id, company_id, party_code, points_balance, created_by) VALUES (@id, @company, @party, 0, @actor)");
                    Add(insertAccount, "@id", accountId);
                    Add(insertAccount, "@company", companyId.Trim());
                    Add(insertAccount, "@party", partyCode.Trim());
                    Add(insertAccount, "@actor", actor);
                    await insertAccount.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            var newBalance = balance + pointsDelta;
            if (newBalance < 0)
                throw new InvalidOperationException($"Insufficient loyalty points for party '{partyCode.Trim()}': balance {balance}, requested {Math.Abs(pointsDelta)}.");

            await using (var update = CreateCommand(connection, transaction,
                $"UPDATE loyalty_accounts SET points_balance = @balance, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id"))
            {
                Add(update, "@balance", newBalance);
                Add(update, "@actor", actor);
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", accountId);
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var entry = CreateCommand(connection, transaction,
                "INSERT INTO loyalty_entries (id, company_id, account_id, entry_date, points, doc_ref, notes, created_by) VALUES (@id, @company, @account, @date, @points, @ref, @notes, @actor)"))
            {
                Add(entry, "@id", Guid.NewGuid().ToString());
                Add(entry, "@company", companyId.Trim());
                Add(entry, "@account", accountId);
                Add(entry, "@date", FormatDate(DateOnly.FromDateTime(DateTime.Now)));
                Add(entry, "@points", pointsDelta);
                Add(entry, "@ref", (object?)NullIfBlank(docRef) ?? DBNull.Value);
                Add(entry, "@notes", (object?)NullIfBlank(notes) ?? DBNull.Value);
                Add(entry, "@actor", actor);
                await entry.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return newBalance;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ---------------------------------------------------------------- delivery

    public async Task<IReadOnlyList<DeliveryRequest>> ListDeliveryRequestsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, doc_no, request_date, party_code, address, area_code, driver_code, status, amount, notes, sales_doc_id, sales_doc_kind, vehicle_no, delivered_at, received_by, signature_image FROM delivery_requests WHERE company_id = @company AND {NotDeleted} ORDER BY doc_no DESC LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<DeliveryRequest>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadDeliveryRequest(reader));
        return result;
    }

    public async Task<string> SaveDeliveryRequestAsync(string companyId, DeliveryRequest request, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(request);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Vehicle (W4): default from the assigned driver's card when
            // the desk did not enter one explicitly.
            if (string.IsNullOrWhiteSpace(request.VehicleNo) && !string.IsNullOrWhiteSpace(request.DriverCode))
            {
                await using var vehicle = CreateCommand(connection, transaction,
                    $"SELECT vehicle_no FROM drivers WHERE company_id = @company AND code = @driver AND {NotDeleted}");
                Add(vehicle, "@company", companyId.Trim());
                Add(vehicle, "@driver", request.DriverCode.Trim());
                var value = await vehicle.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is not null and not DBNull)
                    request.VehicleNo = Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            var isNew = string.IsNullOrWhiteSpace(request.Id);
            if (isNew)
            {
                request.Id = Guid.NewGuid().ToString();
                if (request.DocNo <= 0)
                {
                    await using var next = CreateCommand(connection, transaction,
                        $"SELECT COALESCE(MAX(doc_no), 0) + 1 FROM delivery_requests WHERE company_id = @company AND {NotDeleted}");
                    Add(next, "@company", companyId.Trim());
                    request.DocNo = (int)Convert.ToInt64(await next.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                }
                else
                {
                    await using var dup = CreateCommand(connection, transaction,
                        $"SELECT COUNT(*) FROM delivery_requests WHERE company_id = @company AND doc_no = @doc AND {NotDeleted}");
                    Add(dup, "@company", companyId.Trim());
                    Add(dup, "@doc", (long)request.DocNo);
                    if (Convert.ToInt64(await dup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                        throw new InvalidOperationException($"Delivery request number {request.DocNo} already exists for this company.");
                }
                await using var insert = CreateCommand(connection, transaction,
                    @"INSERT INTO delivery_requests (id, company_id, doc_no, request_date, party_code, address, area_code, driver_code, status, amount, notes, sales_doc_id, sales_doc_kind, vehicle_no, delivered_at, received_by, signature_image, created_by)
                      VALUES (@id, @company, @doc, @date, @party, @address, @area, @driver, @status, @amount, @notes, @salesDoc, @salesKind, @vehicle, @deliveredAt, @receivedBy, @signature, @actor)");
                BindDelivery(insert, companyId, request, actor);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $@"UPDATE delivery_requests SET request_date = @date, party_code = @party, address = @address, area_code = @area, driver_code = @driver, amount = @amount, notes = @notes, sales_doc_id = @salesDoc, sales_doc_kind = @salesKind, vehicle_no = @vehicle, delivered_at = @deliveredAt, received_by = @receivedBy, signature_image = @signature, updated_by = @actor, updated_at = {NowExpr}
                       WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindDelivery(update, companyId, request, actor);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Delivery request could not be updated (missing or deleted).");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return request.Id;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task SetDeliveryStatusAsync(string companyId, string requestId, string newStatus, string? driverCode, string actor, CancellationToken cancellationToken = default, string? receivedBy = null, byte[]? signatureImage = null)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string current;
            await using (var load = CreateCommand(connection, transaction,
                $"SELECT status FROM delivery_requests WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(load, "@company", companyId.Trim());
                Add(load, "@id", requestId);
                var value = await load.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is null or DBNull)
                    throw new InvalidOperationException("Delivery request was not found for this company.");
                current = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            }
            if (!DeliveryStatuses.CanTransition(current, newStatus))
                throw new InvalidOperationException($"Delivery request cannot move from '{current}' to '{newStatus}'.");
            if (newStatus == DeliveryStatuses.Assigned && string.IsNullOrWhiteSpace(driverCode))
                throw new InvalidOperationException("A driver is required to assign a delivery request.");

            // Proof of delivery (W4): the Delivered transition stamps
            // delivered_at automatically and stores the receiver name /
            // signature when the caller captured them (the desk's POD
            // flow requires the name — DefinitionService.DeliverWithProof).
            // Assigning a driver defaults the vehicle from the driver's
            // card when the request has none yet.
            var podSet = newStatus == DeliveryStatuses.Delivered
                ? ", delivered_at = @deliveredAt, received_by = COALESCE(@receivedBy, received_by), signature_image = COALESCE(@signature, signature_image)"
                : string.Empty;
            var vehicleSet = newStatus == DeliveryStatuses.Assigned
                ? $", vehicle_no = COALESCE(NULLIF(vehicle_no, ''), (SELECT vehicle_no FROM drivers WHERE company_id = @company AND code = @driver AND {NotDeleted}))"
                : string.Empty;
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE delivery_requests SET status = @status, driver_code = COALESCE(@driver, driver_code){podSet}{vehicleSet}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(update, "@status", newStatus);
            Add(update, "@driver", (object?)NullIfBlank(driverCode) ?? DBNull.Value);
            if (newStatus == DeliveryStatuses.Delivered)
            {
                Add(update, "@deliveredAt", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                Add(update, "@receivedBy", (object?)NullIfBlank(receivedBy) ?? DBNull.Value);
                Add(update, "@signature", (object?)signatureImage ?? DBNull.Value);
            }
            Add(update, "@actor", actor);
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", requestId);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Delivery request could not be updated.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task SoftDeleteDeliveryRequestAsync(string companyId, string requestId, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"UPDATE delivery_requests SET is_deleted = {DeletedValue}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", requestId);
        Add(command, "@actor", actor);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Delivery request was not found or is already deleted.");
    }

    public async Task<IReadOnlyList<DriverSettlement>> ListDriverSettlementsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT id, driver_code, settle_date, collected_amount, fees_amount, net_amount, status FROM driver_settlements WHERE company_id = @company AND {NotDeleted} ORDER BY settle_date DESC, driver_code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        var result = new List<DriverSettlement>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new DriverSettlement
            {
                Id = ReadString(reader, 0) ?? string.Empty,
                DriverCode = ReadString(reader, 1) ?? string.Empty,
                SettleDate = ReadDate(reader, 2) ?? DateOnly.MinValue,
                CollectedAmount = ReadDecimal(reader, 3),
                FeesAmount = ReadDecimal(reader, 4),
                NetAmount = ReadDecimal(reader, 5),
                Status = ReadString(reader, 6) ?? "Open"
            });
        }
        return result;
    }

    public async Task<string> CloseDriverCashAsync(string companyId, string driverCode, DateOnly settleDate, decimal collectedAmount, decimal feesAmount, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var id = Guid.NewGuid().ToString();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            @"INSERT INTO driver_settlements (id, company_id, driver_code, settle_date, collected_amount, fees_amount, net_amount, status, created_by)
              VALUES (@id, @company, @driver, @date, @collected, @fees, @net, 'Closed', @actor)");
        Add(command, "@id", id);
        Add(command, "@company", companyId.Trim());
        Add(command, "@driver", driverCode.Trim());
        Add(command, "@date", FormatDate(settleDate));
        Add(command, "@collected", collectedAmount);
        Add(command, "@fees", feesAmount);
        Add(command, "@net", collectedAmount - feesAmount);
        Add(command, "@actor", actor);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    // ------------------------------------------------------------------ helpers

    private void BindDelivery(DbCommand command, string companyId, DeliveryRequest request, string actor)
    {
        Add(command, "@id", request.Id);
        Add(command, "@company", companyId.Trim());
        Add(command, "@doc", (long)request.DocNo);
        Add(command, "@date", FormatDate(request.RequestDate));
        Add(command, "@party", (object?)NullIfBlank(request.PartyCode) ?? DBNull.Value);
        Add(command, "@address", (object?)NullIfBlank(request.Address) ?? DBNull.Value);
        Add(command, "@area", (object?)NullIfBlank(request.AreaCode) ?? DBNull.Value);
        Add(command, "@driver", (object?)NullIfBlank(request.DriverCode) ?? DBNull.Value);
        Add(command, "@status", request.Status);
        Add(command, "@amount", request.Amount);
        Add(command, "@notes", (object?)NullIfBlank(request.Notes) ?? DBNull.Value);
        Add(command, "@salesDoc", (object?)request.SalesDocId ?? DBNull.Value);
        Add(command, "@salesKind", (object?)NullIfBlank(request.SalesDocKind) ?? DBNull.Value);
        Add(command, "@vehicle", (object?)NullIfBlank(request.VehicleNo) ?? DBNull.Value);
        Add(command, "@deliveredAt", (object?)NullIfBlank(request.DeliveredAt) ?? DBNull.Value);
        Add(command, "@receivedBy", (object?)NullIfBlank(request.ReceivedBy) ?? DBNull.Value);
        Add(command, "@signature", (object?)request.SignatureImage ?? DBNull.Value);
        Add(command, "@actor", actor);
    }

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
        ReceiptNo = reader.FieldCount >= 9 ? ReadString(reader, 8) : null,
        ReceiptAmount = reader.FieldCount >= 10 ? ReadDecimal(reader, 9) : 0m,
        RefundedReceiptAmount = reader.FieldCount >= 11 ? ReadDecimal(reader, 10) : 0m,
        RefundableReceiptNo = reader.FieldCount >= 12 ? ReadString(reader, 11) : null,
        RefundableReceiptVoucherAmount = reader.FieldCount >= 13 ? ReadDecimal(reader, 12) : 0m,
        RefundedRefundableReceiptAmount = reader.FieldCount >= 14 ? ReadDecimal(reader, 13) : 0m,
        ManualPaymentReference = reader.FieldCount >= 15 ? ReadString(reader, 14) : null,
        RefundVoucherNo = reader.FieldCount >= 16 ? ReadString(reader, 15) : null,
        RefundVoucherAmount = reader.FieldCount >= 17 ? ReadDecimal(reader, 16) : 0m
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
