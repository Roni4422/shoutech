using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Domain;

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
        // Voucher types carry their movement count so the window can
        // show why a type may not be deleted (Man 2026-12-25: a type
        // is deletable only while it has no movements). A company
        // override shadows the built-in global row of the same code;
        // the window shows each type once.
        if (string.Equals(set.Key, DefSets.VoucherTypes, StringComparison.OrdinalIgnoreCase))
        {
            var companyCodes = new HashSet<string>(
                result.Where(r => r.CompanyId.Length > 0)
                      .Select(r => (r.Values.TryGetValue("code", out var v) ? v as string : null) ?? string.Empty),
                StringComparer.OrdinalIgnoreCase);
            result.RemoveAll(r => r.CompanyId.Length == 0
                && companyCodes.Contains((r.Values.TryGetValue("code", out var v) ? v as string : null) ?? string.Empty));
            foreach (var row in result)
            {
                var code = row.Values.TryGetValue("code", out var raw) ? raw as string : null;
                row.Values["movements"] = string.IsNullOrWhiteSpace(code)
                    ? 0L
                    : await CountVoucherMovementsAsync(connection, null, companyId, code, cancellationToken).ConfigureAwait(false);
            }
        }
        return result;
    }

    /// <summary>
    /// Movements of one voucher type in one company: journal entries
    /// whose document number carries the type's series prefix
    /// (JV-1, RCV-1) or whose source document type is the code
    /// (AST-DEP). Journal rows address the company by its Guid while
    /// definitions use the company code, so both spellings match.
    /// </summary>
    private async Task<long> CountVoucherMovementsAsync(
        DbConnection connection, DbTransaction? transaction, string companyId, string code,
        CancellationToken cancellationToken)
    {
        if (!PartyLedger.TableExists(connection, transaction, _provider, "journal_entries"))
            return 0;
        var guid = await ResolveCompanyGuidTextAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
        var prefix = code.Trim().ToUpperInvariant()
            .Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "-%";
        await using var command = CreateCommand(connection, transaction,
            @"SELECT COUNT(*) FROM journal_entries
                WHERE CAST(company_id AS TEXT) IN (@company, @guid)
                  AND (document_number LIKE @prefix ESCAPE '\'
                       OR source_doc_no LIKE @prefix ESCAPE '\'
                       OR UPPER(COALESCE(source_doc_type, '')) = @code
                       OR UPPER(COALESCE(source_doc_type, '')) LIKE @prefix ESCAPE '\')");
        Add(command, "@company", companyId.Trim());
        Add(command, "@guid", guid);
        Add(command, "@prefix", prefix);
        Add(command, "@code", code.Trim().ToUpperInvariant());
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <summary>Lookup columns (IsLookup) must reference a real row:
    /// item_id must exist in the company's items, and a payment
    /// method's deposit / commission accounts must be postable chart
    /// accounts of the company (its settlement bank must be a defined
    /// bank). Free-typed codes that match nothing are refused instead
    /// of stored — they would post nowhere.</summary>
    private async Task CheckLookupsAsync(DefSet set, DbConnection connection, DbTransaction transaction, string companyId, string? excludeId, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        foreach (var column in set.Columns.Where(c => c.IsLookup))
        {
            if (!values.TryGetValue(column.Name, out var raw) || raw is null)
                continue;
            if (string.Equals(column.Name, "item_id", StringComparison.OrdinalIgnoreCase))
            {
                await using var check = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM items WHERE company_id = @company AND item_id = @id");
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", Convert.ToInt64(raw, CultureInfo.InvariantCulture));
                if (Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                    throw new InvalidOperationException($"Item '{raw}' was not found for this company.");
            }
            else if (string.Equals(set.Key, DefSets.PaymentMethods, StringComparison.OrdinalIgnoreCase)
                     && raw is string code && code.Trim().Length > 0)
            {
                if (column.Name is "gl_account_code" or "commission_account_code")
                {
                    // chart_of_accounts.company_id is the company Guid,
                    // while definitions are addressed by company code.
                    var companyGuid = await ResolveCompanyGuidTextAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
                    var postable = IsPg ? "is_postable = TRUE AND is_active = TRUE" : "is_postable = 1 AND is_active = 1";
                    await using var check = CreateCommand(connection, transaction,
                        $"SELECT COUNT(*) FROM chart_of_accounts WHERE CAST(company_id AS TEXT) = @companyGuid AND account_code = @code AND {postable} AND {NotDeleted}");
                    Add(check, "@companyGuid", companyGuid);
                    Add(check, "@code", code.Trim());
                    if (Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                        throw new InvalidOperationException(
                            $"Account '{code.Trim()}' was not found as an active postable chart account for this company.");
                }
                else if (string.Equals(column.Name, "settlement_bank_code", StringComparison.OrdinalIgnoreCase))
                {
                    var bankActive = IsPg ? "is_active = TRUE" : "is_active = 1";
                    await using var check = CreateCommand(connection, transaction,
                        $"SELECT COUNT(*) FROM banks WHERE company_id = @company AND code = @code AND {bankActive} AND {NotDeleted}");
                    Add(check, "@company", companyId.Trim());
                    Add(check, "@code", code.Trim());
                    if (Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                        throw new InvalidOperationException(
                            $"Settlement bank '{code.Trim()}' was not found for this company.");
                }
            }
        }
        if (string.Equals(set.Key, DefSets.PaymentMethods, StringComparison.OrdinalIgnoreCase))
            await CheckPaymentMethodShortcutAsync(connection, transaction, companyId, excludeId, values, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> ResolveCompanyGuidTextAsync(
        DbConnection connection, DbTransaction? transaction, string companyId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @company LIMIT 1");
        Add(command, "@company", companyId.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull
            ? companyId.Trim()
            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? companyId.Trim();
    }

    /// <summary>A payment-method shortcut (optional) is unique across
    /// the company's EFFECTIVE set: its own rows plus the shared
    /// global seeds, where a company row shadows the seed of the same
    /// code (so an override may keep its seed's shortcut, but no two
    /// different methods may claim one key at the till).</summary>
    private async Task CheckPaymentMethodShortcutAsync(
        DbConnection connection, DbTransaction transaction, string companyId, string? excludeId,
        IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        var shortcut = values.TryGetValue("shortcut", out var raw) ? raw as string : null;
        if (string.IsNullOrWhiteSpace(shortcut))
            return;
        var code = values.TryGetValue("code", out var codeRaw) ? codeRaw as string ?? string.Empty : string.Empty;
        // The row being saved never clashes with itself (renaming its
        // code while keeping its shortcut), and a global seed shadowed
        // by a company override is not part of the effective set, so
        // its shortcut is free again.
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT code FROM payment_methods pm
            WHERE (pm.company_id = @company OR pm.company_id = '') AND pm.{NotDeleted}
              AND pm.shortcut IS NOT NULL AND UPPER(pm.shortcut) = @shortcut
              AND UPPER(pm.code) <> @code
              AND (@excludeId IS NULL OR CAST(pm.id AS TEXT) <> @excludeId)
              AND NOT (pm.company_id = '' AND EXISTS (
                    SELECT 1 FROM payment_methods o
                    WHERE o.company_id = @company AND o.{NotDeleted}
                      AND UPPER(o.code) = UPPER(pm.code)))
            """);
        Add(command, "@company", companyId.Trim());
        Add(command, "@shortcut", shortcut.Trim().ToUpperInvariant());
        Add(command, "@code", code.Trim().ToUpperInvariant());
        Add(command, "@excludeId", string.IsNullOrWhiteSpace(excludeId) ? DBNull.Value : excludeId.Trim());
        var clash = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (clash is not null and not DBNull)
            throw new InvalidOperationException(
                $"Shortcut '{shortcut.Trim()}' is already used by payment method '{clash}'.");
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

            // A voucher type with movements keeps its code: renaming
            // the series would orphan every voucher already posted
            // under it. Name/account edits stay allowed.
            if (isUpdate
                && string.Equals(set.Key, DefSets.VoucherTypes, StringComparison.OrdinalIgnoreCase)
                && values.TryGetValue("code", out var newCodeRaw) && newCodeRaw is string newCode)
            {
                await using var oldCodeCmd = CreateCommand(connection, transaction,
                    $"SELECT code FROM {table} WHERE {idCol} = @id");
                BindId(oldCodeCmd, "@id", set, effectiveId!);
                var oldCode = await oldCodeCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
                if (!string.IsNullOrWhiteSpace(oldCode)
                    && !string.Equals(oldCode.Trim(), newCode.Trim(), StringComparison.OrdinalIgnoreCase)
                    && await CountVoucherMovementsAsync(connection, transaction, companyId, oldCode, cancellationToken).ConfigureAwait(false) > 0)
                    throw new InvalidOperationException(
                        $"Voucher type '{oldCode}' has movements and its code cannot be changed.");
            }
            await CheckUniqueAsync(set, connection, transaction, companyId, effectiveId, values, cancellationToken).ConfigureAwait(false);
            await CheckLookupsAsync(set, connection, transaction, companyId, effectiveId, values, cancellationToken).ConfigureAwait(false);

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
                && values.TryGetValue("item_code", out var itemRaw))
            {
                SalesPriceHistory.Record(connection, transaction, _provider, companyId,
                    "CustomerPrice", $"{partyRaw}/{itemRaw}", "price",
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
        // Man 2026-12-25: a voucher type may be deleted only while
        // it has no movements; built-in core types never delete.
        if (string.Equals(set.Key, DefSets.VoucherTypes, StringComparison.OrdinalIgnoreCase))
        {
            await using var codeCmd = CreateCommand(connection, null,
                $"SELECT code FROM {table} WHERE company_id = @company AND {Ident(set, set.IdColumn)} = @id");
            Add(codeCmd, "@company", companyId.Trim());
            BindId(codeCmd, "@id", set, id);
            var code = await codeCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            if (!string.IsNullOrWhiteSpace(code))
            {
                if (DefSets.IsBuiltInVoucherType(code))
                    throw new InvalidOperationException(
                        $"Voucher type '{code}' is a built-in type of the program and cannot be deleted.");
                var movements = await CountVoucherMovementsAsync(connection, null, companyId, code, cancellationToken).ConfigureAwait(false);
                if (movements > 0)
                    throw new InvalidOperationException(
                        $"Voucher type '{code}' has {movements} movement(s) and cannot be deleted.");
            }
        }
        string sql;
        if (set.HasSoftDelete)
        {
            var audit = set.HasAuditColumns ? $", updated_by = @actor, updated_at = {NowExpr}" : string.Empty;
            sql = $"UPDATE {table} SET is_deleted = {DeletedValue}{audit} WHERE company_id = @company AND {Ident(set, set.IdColumn)} = @id AND {NotDeleted}";
        }
        else
        {
            // Legacy sets without an is_deleted column (targets, device routes,
            // item attributes) are physically deleted — the only honest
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

    private bool HasInstallmentMode(DbConnection connection, DbTransaction? transaction)
        => PartyLedger.TableExists(connection, transaction, _provider, "installments")
           && PartyLedger.ColumnExists(connection, transaction, _provider, "installments", "mode");

    /// <summary>Authoritative source-invoice query (migration 217):
    /// stable document identity, party, currency, live remaining
    /// amount (purchase withholding deducted) and the active advanced
    /// plan already bound to it. Company scope accepts the company
    /// code or its GUID, as document rows carry either key.</summary>
    private async Task<InstallmentSourceDocument?> LoadInstallmentSourceAsync(
        DbConnection connection, DbTransaction? transaction, string companyId,
        string docTable, long docId, bool lockRow, CancellationToken cancellationToken)
    {
        var table = docTable == "SALES" ? "sales_documents" : "purchase_documents";
        if (!PartyLedger.TableExists(connection, transaction, _provider, table))
            return null;
        var hasWithholding = docTable == "PURCHASE"
            && PartyLedger.ColumnExists(connection, transaction, _provider, table, "withholding_amount");
        var hasDue = PartyLedger.ColumnExists(connection, transaction, _provider, table, "due_date");
        var guid = await ResolveCompanyGuidTextAsync(connection, transaction, companyId, cancellationToken)
            .ConfigureAwait(false);
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT d.doc_kind, d.doc_no, d.doc_date, {(hasDue ? "d.due_date" : "NULL")},
                   d.status, d.party_id, d.party_name, d.currency_code,
                   d.grand_total, d.paid_amount,
                   {(hasWithholding ? "COALESCE(d.withholding_amount, 0)" : "0")},
                   p.code, COALESCE(NULLIF(p.name_en, ''), p.name_ar)
            FROM {table} d
            LEFT JOIN parties p
              ON p.company_id = @company AND p.ledger_id = d.party_id
            WHERE CAST(d.company_id AS TEXT) IN (@company, @guid)
              AND d.doc_id = @doc AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
            """ + (lockRow && IsPg ? " FOR UPDATE OF d" : ""));
        Add(command, "@company", companyId.Trim());
        Add(command, "@guid", guid);
        Add(command, "@doc", docId);
        InstallmentSourceDocument? source = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            var grand = ReadDecimal(reader, 8);
            var paid = ReadDecimal(reader, 9);
            var withholding = ReadDecimal(reader, 10);
            var partyName = NullIfBlank(ReadString(reader, 12))
                ?? NullIfBlank(ReadString(reader, 6)) ?? string.Empty;
            source = new InstallmentSourceDocument(
                docTable, docId,
                ReadString(reader, 0) ?? string.Empty,
                ReadString(reader, 1) ?? string.Empty,
                ReadDate(reader, 2) ?? DateOnly.MinValue,
                ReadDate(reader, 3),
                ReadString(reader, 4) ?? string.Empty,
                reader.IsDBNull(5) ? null : Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture),
                ReadString(reader, 11) ?? string.Empty,
                partyName,
                docTable == "SALES" ? InstallmentPartyTypes.Customer : InstallmentPartyTypes.Supplier,
                ReadString(reader, 7) ?? string.Empty,
                grand, paid,
                Math.Max(0m, grand - withholding - paid),
                null);
        }
        if (HasInstallmentMode(connection, transaction))
        {
            await using var plan = CreateCommand(connection, transaction,
                "SELECT id FROM installments WHERE company_id = @company AND mode = 'Advanced' "
                + $"AND status = 'Active' AND {NotDeleted} AND source_doc_table = @table AND source_doc_id = @doc LIMIT 1");
            Add(plan, "@company", companyId.Trim());
            Add(plan, "@table", docTable);
            Add(plan, "@doc", docId);
            var active = await plan.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (active is not null and not DBNull)
                source = source with
                {
                    ActivePlanId = Convert.ToString(active, CultureInfo.InvariantCulture)
                };
        }
        return source;
    }

    public async Task<InstallmentSourceDocument?> GetInstallmentSourceAsync(
        string companyId, string docTable, long docId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await LoadInstallmentSourceAsync(connection, null, companyId,
            docTable, docId, lockRow: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Atomic advanced-plan validation inside the creation /
    /// edit transaction (Man 2026-12-30): posted settleable invoice,
    /// party and currency from the invoice itself, one active plan,
    /// schedule never beyond the live remaining amount. A manual down
    /// payment already paid must already be inside paid_amount; an
    /// uncovered down payment plus the schedule must fit the
    /// remaining amount, so no money is counted twice. Zero down
    /// payment install­ments the whole remaining amount.</summary>
    private async Task ValidateAdvancedSourceAsync(
        DbConnection connection, DbTransaction transaction, string companyId,
        InstallmentPlan plan, string? excludePlanId, CancellationToken cancellationToken)
    {
        if (!HasInstallmentMode(connection, transaction))
            throw new InvalidOperationException(
                "Installment source schema is missing. Apply database migrations first.");
        var source = await LoadInstallmentSourceAsync(connection, transaction, companyId,
                plan.SourceDocTable!, plan.SourceDocId!.Value, lockRow: true, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "The source invoice was not found in this company.");
        var settleable = plan.SourceDocTable == "SALES"
            ? source.DocKind is "SAL" or "POS"
            : source.DocKind == "PUR";
        if (!settleable)
            throw new InvalidOperationException(
                $"Document {source.DocKind} {source.DocNo} cannot carry an installment plan.");
        if (!string.Equals(source.Status, "Posted", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Invoice {source.DocNo} is '{source.Status}'; only a posted invoice can be installmented.");
        if (source.RemainingAmount <= 0)
            throw new InvalidOperationException(
                $"Invoice {source.DocNo} is fully paid; there is nothing to installment.");
        if (source.ActivePlanId is not null
            && !string.Equals(source.ActivePlanId, excludePlanId, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Invoice {source.DocNo} already has an active installment plan.");
        if (!string.IsNullOrWhiteSpace(plan.PartyCode)
            && !string.Equals(plan.PartyCode.Trim(), source.PartyCode, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The installment party does not match the source invoice party.");
        if (!string.IsNullOrWhiteSpace(plan.CurrencyCode)
            && !string.Equals(plan.CurrencyCode.Trim(), source.CurrencyCode, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The installment currency does not match the source invoice currency.");
        var scheduleTotal = plan.TotalAmount - plan.DownPayment;
        if (scheduleTotal > source.RemainingAmount)
            throw new InvalidOperationException(
                $"Installment schedule {scheduleTotal} exceeds the invoice remaining amount {source.RemainingAmount}.");
        if (plan.DownPayment > 0 && plan.DownPaymentCovered)
        {
            if (plan.DownPayment > source.PaidAmount)
                throw new InvalidOperationException(
                    "The down payment is marked already paid but exceeds the amount paid on the invoice.");
            if (plan.TotalAmount > source.GrandTotal)
                throw new InvalidOperationException(
                    "The installment total exceeds the source invoice total.");
        }
        else if (plan.TotalAmount > source.RemainingAmount)
        {
            throw new InvalidOperationException(
                $"Installment total {plan.TotalAmount} exceeds the invoice remaining amount {source.RemainingAmount}.");
        }
        // Snapshot the authoritative identity onto the plan; doc_ref
        // stays display text only.
        plan.PartyCode = source.PartyCode;
        plan.PartyName = source.PartyName;
        plan.PartyType = source.PartyType;
        plan.CurrencyCode = source.CurrencyCode;
        plan.SourceDocKind = source.DocKind;
        plan.SourceDocNo = source.DocNo;
        plan.SourcePartyId = source.PartyId;
        plan.SourceTotalAmount = source.GrandTotal;
        plan.SourcePaidAtCreation = source.PaidAmount;
        plan.SourceDueDate = source.DueDate;
        plan.DocRef = source.DocNo;
    }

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
            var hasMode = HasInstallmentMode(connection, transaction);
            if (plan.IsAdvanced)
                await ValidateAdvancedSourceAsync(connection, transaction, companyId, plan, null, cancellationToken)
                    .ConfigureAwait(false);
            else
            {
                plan.Mode = InstallmentModes.Independent;
                plan.SourceDocTable = null; plan.SourceDocKind = null; plan.SourceDocId = null;
                plan.SourceDocNo = null; plan.SourcePartyId = null;
                plan.SourceTotalAmount = null; plan.SourcePaidAtCreation = null; plan.SourceDueDate = null;
                plan.DownPaymentCovered = true;
            }
            await using (var insert = CreateCommand(connection, transaction,
                hasMode
                    ? "INSERT INTO installments (id, company_id, party_code, party_type, party_name, account_code, currency_code, frequency, alert_days_before, doc_ref, total_amount, down_payment, installment_count, start_date, status, notes, created_by, mode, source_doc_table, source_doc_kind, source_doc_id, source_doc_no, source_party_id, source_total_amount, source_paid_at_creation, source_due_date, down_payment_covered) VALUES (@id, @company, @party, @ptype, @pname, @account, @currency, @frequency, @alertDays, @ref, @total, @down, @count, @start, @status, @notes, @actor, @mode, @srcTable, @srcKind, @srcId, @srcNo, @srcParty, @srcTotal, @srcPaid, @srcDue, @downCovered)"
                    : "INSERT INTO installments (id, company_id, party_code, party_type, party_name, account_code, currency_code, frequency, alert_days_before, doc_ref, total_amount, down_payment, installment_count, start_date, status, notes, created_by) VALUES (@id, @company, @party, @ptype, @pname, @account, @currency, @frequency, @alertDays, @ref, @total, @down, @count, @start, @status, @notes, @actor)"))
            {
                Add(insert, "@id", plan.Id);
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@party", plan.PartyCode.Trim());
                Add(insert, "@ptype", string.IsNullOrWhiteSpace(plan.PartyType) ? InstallmentPartyTypes.Customer : plan.PartyType.Trim());
                Add(insert, "@pname", (object?)NullIfBlank(plan.PartyName) ?? DBNull.Value);
                Add(insert, "@account", (object?)NullIfBlank(plan.AccountCode) ?? DBNull.Value);
                Add(insert, "@currency", (object?)NullIfBlank(plan.CurrencyCode) ?? DBNull.Value);
                Add(insert, "@frequency", string.IsNullOrWhiteSpace(plan.Frequency) ? InstallmentFrequencies.Monthly : plan.Frequency.Trim());
                Add(insert, "@alertDays", (long)Math.Clamp(plan.AlertDaysBefore, 0, 365));
                Add(insert, "@ref", (object?)NullIfBlank(plan.DocRef) ?? DBNull.Value);
                Add(insert, "@total", plan.TotalAmount);
                Add(insert, "@down", plan.DownPayment);
                Add(insert, "@count", (long)plan.InstallmentCount);
                Add(insert, "@start", FormatDate(plan.StartDate));
                Add(insert, "@status", plan.Status);
                Add(insert, "@notes", (object?)NullIfBlank(plan.Notes) ?? DBNull.Value);
                Add(insert, "@actor", actor);
                if (hasMode)
                {
                    Add(insert, "@mode", plan.Mode);
                    Add(insert, "@srcTable", (object?)plan.SourceDocTable ?? DBNull.Value);
                    Add(insert, "@srcKind", (object?)plan.SourceDocKind ?? DBNull.Value);
                    Add(insert, "@srcId", (object?)plan.SourceDocId ?? DBNull.Value);
                    Add(insert, "@srcNo", (object?)plan.SourceDocNo ?? DBNull.Value);
                    Add(insert, "@srcParty", (object?)plan.SourcePartyId ?? DBNull.Value);
                    Add(insert, "@srcTotal", (object?)plan.SourceTotalAmount ?? DBNull.Value);
                    Add(insert, "@srcPaid", (object?)plan.SourcePaidAtCreation ?? DBNull.Value);
                    Add(insert, "@srcDue", plan.SourceDueDate is { } due ? FormatDate(due) : DBNull.Value);
                    Add(insert, "@downCovered", BoolParam(plan.DownPaymentCovered));
                }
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
            filters.Add("(i.party_code = @party OR i.party_name LIKE @partyLike OR i.party_code LIKE @partyLike)");
        if (!string.IsNullOrWhiteSpace(status))
            filters.Add("i.status = @status");
        var hasMode = HasInstallmentMode(connection, null);
        var modeColumns = hasMode
            ? @", i.mode, i.source_doc_table, i.source_doc_kind, i.source_doc_id, i.source_doc_no,
                 i.source_party_id, i.source_total_amount, i.source_paid_at_creation, i.source_due_date,
                 i.down_payment_covered,
                 COALESCE((SELECT SUM(c.amount - c.released_amount) FROM installment_collections c
                           WHERE c.company_id = i.company_id AND c.installment_id = i.id
                             AND c.allocation_target = 'DownPayment' AND c.status = 'Posted'), 0)"
            : string.Empty;
        await using var command = CreateCommand(connection, null,
            $@"SELECT i.id, i.party_code, i.doc_ref, i.total_amount, i.down_payment, i.installment_count, i.start_date, i.status, i.notes,
                      i.party_type, i.party_name, i.account_code, i.currency_code, i.frequency, i.alert_days_before,
                      COALESCE((SELECT SUM(paid_amount) FROM installment_schedule s WHERE s.installment_id = i.id), 0) AS paid_total
                      {modeColumns}
               FROM installments i
               WHERE {string.Join(" AND ", filters)}
               ORDER BY i.start_date, i.party_code LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(partyCode))
        {
            Add(command, "@party", partyCode.Trim());
            Add(command, "@partyLike", "%" + partyCode.Trim() + "%");
        }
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
                PartyType = ReadString(reader, 9) ?? InstallmentPartyTypes.Customer,
                PartyName = ReadString(reader, 10),
                AccountCode = ReadString(reader, 11),
                CurrencyCode = ReadString(reader, 12),
                Frequency = ReadString(reader, 13) ?? InstallmentFrequencies.Monthly,
                AlertDaysBefore = (int)ReadLong(reader, 14),
                PaidTotal = ReadDecimal(reader, 15),
                Mode = hasMode ? ReadString(reader, 16) ?? InstallmentModes.Independent : InstallmentModes.Independent,
                SourceDocTable = hasMode ? ReadString(reader, 17) : null,
                SourceDocKind = hasMode ? ReadString(reader, 18) : null,
                SourceDocId = hasMode && !reader.IsDBNull(19)
                    ? Convert.ToInt64(reader.GetValue(19), CultureInfo.InvariantCulture) : null,
                SourceDocNo = hasMode ? ReadString(reader, 20) : null,
                SourcePartyId = hasMode && !reader.IsDBNull(21)
                    ? Convert.ToInt64(reader.GetValue(21), CultureInfo.InvariantCulture) : null,
                SourceTotalAmount = hasMode && !reader.IsDBNull(22) ? ReadDecimal(reader, 22) : null,
                SourcePaidAtCreation = hasMode && !reader.IsDBNull(23) ? ReadDecimal(reader, 23) : null,
                SourceDueDate = hasMode ? ReadDate(reader, 24) : null,
                DownPaymentCovered = !hasMode || ReadBool(reader, 25),
                DownPaymentCoveredAmount = hasMode ? ReadDecimal(reader, 26) : 0m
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
            "SELECT id, installment_id, seq, due_date, amount, paid_amount, paid_date, status FROM installment_schedule WHERE company_id = @company AND installment_id = @plan ORDER BY seq");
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
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A plan with collections carries voucher/ledger money or
            // tracking history; deleting it would orphan them. Reverse
            // the collections / origin vouchers first.
            await using (var paid = CreateCommand(connection, transaction,
                HasInstallmentMode(connection, transaction)
                    ? "SELECT COALESCE((SELECT SUM(amount - released_amount) FROM installment_collections WHERE company_id = @company AND installment_id = @id AND status = 'Posted'), 0)"
                    : "SELECT COALESCE(SUM(paid_amount), 0) FROM installment_schedule WHERE company_id = @company AND installment_id = @id"))
            {
                Add(paid, "@company", companyId.Trim());
                Add(paid, "@id", installmentId);
                var paidTotal = Convert.ToDecimal(
                    await paid.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                if (paidTotal > 0)
                    throw new InvalidOperationException(
                        "This installment plan has collections and cannot be deleted. Reverse the collections first.");
            }
            await using var command = CreateCommand(connection, transaction,
                $"UPDATE installments SET is_deleted = {DeletedValue}, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", installmentId);
            Add(command, "@actor", actor);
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

    /// <summary>Edits a plan that has no collections yet: header and
    /// schedule are replaced in one transaction. Once money has
    /// posted against the plan its amounts/party/currency are frozen
    /// accounting history — reverse the collections first, exactly
    /// as for delete.</summary>
    public async Task UpdateInstallmentAsync(string companyId, InstallmentPlan plan, IReadOnlyList<InstallmentScheduleRow> schedule, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(schedule);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var paid = CreateCommand(connection, transaction,
                HasInstallmentMode(connection, transaction)
                    ? "SELECT COALESCE((SELECT SUM(amount - released_amount) FROM installment_collections WHERE company_id = @company AND installment_id = @id AND status = 'Posted'), 0)"
                    : "SELECT COALESCE(SUM(paid_amount), 0) FROM installment_schedule WHERE company_id = @company AND installment_id = @id"))
            {
                Add(paid, "@company", companyId.Trim());
                Add(paid, "@id", plan.Id);
                var paidTotal = Convert.ToDecimal(
                    await paid.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                if (paidTotal > 0)
                    throw new InvalidOperationException(
                        "This installment plan has collections and cannot be edited. Reverse the collections first.");
            }
            var hasMode = HasInstallmentMode(connection, transaction);
            if (hasMode)
            {
                string? storedMode = null, storedTable = null;
                long? storedDoc = null;
                await using (var stored = CreateCommand(connection, transaction,
                    $"SELECT mode, source_doc_table, source_doc_id FROM installments WHERE company_id = @company AND id = @id AND {NotDeleted}"
                    + (IsPg ? " FOR UPDATE" : "")))
                {
                    Add(stored, "@company", companyId.Trim());
                    Add(stored, "@id", plan.Id);
                    await using var storedReader = await stored.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    if (!await storedReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        throw new InvalidOperationException("Installment plan was not found or is already deleted.");
                    storedMode = ReadString(storedReader, 0);
                    storedTable = ReadString(storedReader, 1);
                    storedDoc = storedReader.IsDBNull(2) ? null
                        : Convert.ToInt64(storedReader.GetValue(2), CultureInfo.InvariantCulture);
                }
                if (!string.Equals(storedMode ?? InstallmentModes.Independent, plan.Mode, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(storedTable, plan.SourceDocTable, StringComparison.OrdinalIgnoreCase)
                    || storedDoc != plan.SourceDocId)
                    throw new InvalidOperationException(
                        "An installment plan's mode and source invoice cannot be changed; delete the uncollected plan and create a new one.");
                if (plan.IsAdvanced)
                    await ValidateAdvancedSourceAsync(connection, transaction, companyId, plan, plan.Id, cancellationToken)
                        .ConfigureAwait(false);
                else
                    plan.DownPaymentCovered = true;
            }
            await using (var update = CreateCommand(connection, transaction,
                $@"UPDATE installments SET party_code = @party, party_type = @ptype, party_name = @pname,
                          account_code = @account, currency_code = @currency, frequency = @frequency,
                          alert_days_before = @alertDays, doc_ref = @ref, total_amount = @total,
                          down_payment = @down, installment_count = @count, start_date = @start,
                          status = @status, notes = @notes, updated_by = @actor, updated_at = {NowExpr}{(hasMode ? ", down_payment_covered = @downCovered" : "")}
                   WHERE company_id = @company AND id = @id AND {NotDeleted}"))
            {
                Add(update, "@party", plan.PartyCode.Trim());
                Add(update, "@ptype", string.IsNullOrWhiteSpace(plan.PartyType) ? InstallmentPartyTypes.Customer : plan.PartyType.Trim());
                Add(update, "@pname", (object?)NullIfBlank(plan.PartyName) ?? DBNull.Value);
                Add(update, "@account", (object?)NullIfBlank(plan.AccountCode) ?? DBNull.Value);
                Add(update, "@currency", (object?)NullIfBlank(plan.CurrencyCode) ?? DBNull.Value);
                Add(update, "@frequency", string.IsNullOrWhiteSpace(plan.Frequency) ? InstallmentFrequencies.Monthly : plan.Frequency.Trim());
                Add(update, "@alertDays", (long)Math.Clamp(plan.AlertDaysBefore, 0, 365));
                Add(update, "@ref", (object?)NullIfBlank(plan.DocRef) ?? DBNull.Value);
                Add(update, "@total", plan.TotalAmount);
                Add(update, "@down", plan.DownPayment);
                Add(update, "@count", (long)plan.InstallmentCount);
                Add(update, "@start", FormatDate(plan.StartDate));
                Add(update, "@status", plan.Status);
                Add(update, "@notes", (object?)NullIfBlank(plan.Notes) ?? DBNull.Value);
                Add(update, "@actor", actor);
                if (hasMode)
                    Add(update, "@downCovered", BoolParam(plan.DownPaymentCovered));
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", plan.Id);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Installment plan was not found or is already deleted.");
            }
            await using (var deleteRows = CreateCommand(connection, transaction,
                "DELETE FROM installment_schedule WHERE company_id = @company AND installment_id = @id"))
            {
                Add(deleteRows, "@company", companyId.Trim());
                Add(deleteRows, "@id", plan.Id);
                await deleteRows.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Closed-period guard for installment state changes
    /// (2026-12-31): a tracking mark or its reversal dated inside a
    /// closed fiscal period would rewrite as-of schedule reports
    /// for a locked period, so it refuses like a posting. Where no
    /// fiscal schema/period covers the date the guard stays silent
    /// (EnsureOpenPeriodForDate contract).</summary>
    private async Task EnsureInstallmentPeriodOpenAsync(
        DbConnection connection, DbTransaction transaction,
        string companyId, DateOnly date, CancellationToken cancellationToken)
    {
        if (!PartyLedger.TableExists(connection, transaction, _provider, "companies")
            || !PartyLedger.TableExists(connection, transaction, _provider, "fiscal_periods"))
            return;
        var companyGuid = await ResolveCompanyGuidAsync(
            connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
        GlPosting.EnsureOpenPeriodForDate(
            connection, transaction, _provider, companyGuid, date);
    }

    /// <summary>
    /// Marks one INDEPENDENT schedule row as tracked-paid in ONE
    /// transaction (Man 2026-12-30): a Tracking collection row and the
    /// schedule/plan state only — no GL journal, no party ledger, no
    /// invoice allocation, and no claim of accounting settlement.
    /// Advanced plans are refused here; they settle only through a
    /// receipt/payment voucher whose posting reflects atomically.
    /// The cashAccountCode argument is retained for interface
    /// compatibility and ignored: tracking moves no money.
    /// </summary>
    public async Task<InstallmentCollectionResult> CollectInstallmentAsync(string companyId, string scheduleId, decimal amount, DateOnly paidDate, string cashAccountCode, string actor, string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (amount <= 0)
            throw new InvalidOperationException("Collection amount must be positive.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!PartyLedger.TableExists(connection, transaction, _provider, "installment_collections"))
                throw new InvalidOperationException(
                    "Installment collections schema is missing. Apply database migrations first.");
            var hasMode = HasInstallmentMode(connection, transaction);
            var hasKind = PartyLedger.ColumnExists(connection, transaction, _provider,
                "installment_collections", "collection_kind");
            var idemKey = NullIfBlank(idempotencyKey);
            var hasIdemColumn = PartyLedger.ColumnExists(connection, transaction, _provider,
                "installment_collections", "idempotency_key");
            if (idemKey is not null && hasIdemColumn)
            {
                string? existingId = null, existingSchedule = null;
                decimal existingAmount = 0m;
                await using (var dup = CreateCommand(connection, transaction,
                    @"SELECT id, schedule_id, amount FROM installment_collections
                      WHERE company_id = @company AND idempotency_key = @key AND status = 'Posted'"))
                {
                    Add(dup, "@company", companyId.Trim());
                    Add(dup, "@key", idemKey);
                    await using var dupReader = await dup.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    if (await dupReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        existingId = ReadString(dupReader, 0);
                        existingSchedule = ReadString(dupReader, 1);
                        existingAmount = ReadDecimal(dupReader, 2);
                    }
                }
                if (existingId is not null)
                {
                    if (!string.Equals(existingSchedule, scheduleId, StringComparison.Ordinal)
                        || existingAmount != amount)
                        throw new InvalidOperationException(
                            "This idempotency key was already used for a different installment collection.");
                    InstallmentScheduleRow existingRow;
                    await using (var loadRow = CreateCommand(connection, transaction,
                        "SELECT id, installment_id, seq, due_date, amount, paid_amount, paid_date, status FROM installment_schedule WHERE company_id = @company AND id = @id"))
                    {
                        Add(loadRow, "@company", companyId.Trim());
                        Add(loadRow, "@id", scheduleId);
                        await using var rowReader = await loadRow.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                        if (!await rowReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                            throw new InvalidOperationException("Installment schedule row was not found for this company.");
                        existingRow = ReadScheduleRow(rowReader);
                    }
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new InstallmentCollectionResult(existingRow, existingId, Guid.Empty, string.Empty, null, 0m);
                }
            }

            InstallmentScheduleRow row;
            string installmentId, planStatus, mode;
            string? planCurrency;
            await using (var load = CreateCommand(connection, transaction,
                $@"SELECT s.id, s.installment_id, s.seq, s.due_date, s.amount, s.paid_amount, s.paid_date, s.status,
                          i.status, i.currency_code{(hasMode ? ", i.mode" : ", 'Independent'")}
                   FROM installment_schedule s
                   JOIN installments i ON i.id = s.installment_id
                   WHERE s.company_id = @company AND s.id = @id AND i.company_id = @company AND i.{NotDeleted}"
                   + (IsPg ? " FOR UPDATE OF s, i" : "")))
            {
                Add(load, "@company", companyId.Trim());
                Add(load, "@id", scheduleId);
                await using var reader = await load.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Installment schedule row was not found for this company.");
                row = ReadScheduleRow(reader);
                planStatus = ReadString(reader, 8) ?? InstallmentStatuses.Active;
                planCurrency = ReadString(reader, 9);
                mode = ReadString(reader, 10) ?? InstallmentModes.Independent;
                installmentId = row.InstallmentId;
            }
            if (InstallmentModes.IsAdvanced(mode))
                throw new InvalidOperationException(
                    "This installment is linked to a source invoice and settles only through a receipt/payment voucher; open the voucher from the installment instead of marking it here.");
            if (!string.Equals(planStatus, InstallmentStatuses.Active, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Installment plan is '{planStatus}' and cannot be collected.");
            await EnsureInstallmentPeriodOpenAsync(
                connection, transaction, companyId, paidDate, cancellationToken).ConfigureAwait(false);
            if (row.Status == ScheduleStatuses.Paid)
                throw new InvalidOperationException("This installment is already fully paid.");
            var newPaid = row.PaidAmount + amount;
            if (newPaid > row.Amount)
                throw new InvalidOperationException($"Collection {amount} exceeds the remaining {row.Remaining} on this installment.");
            var newStatus = newPaid >= row.Amount ? ScheduleStatuses.Paid : ScheduleStatuses.Partial;
            var currency = NullIfBlank(planCurrency)
                ?? FxRates.ResolveBaseCurrencyByCode(connection, transaction, _provider, companyId)
                ?? string.Empty;

            var collectionId = Guid.NewGuid();
            await using (var insert = CreateCommand(connection, transaction,
                hasKind
                    ? @"INSERT INTO installment_collections
                        (id, company_id, installment_id, schedule_id, amount, paid_date,
                         cash_account_code, currency_code, exchange_rate, party_ledger_id,
                         journal_entry_id, status, created_by, idempotency_key,
                         collection_kind, allocation_target, released_amount)
                      VALUES (@id, @company, @plan, @schedule, @amount, @date,
                              '', @currency, 1, NULL, NULL, 'Posted', @actor, @idem,
                              'Tracking', 'Schedule', 0)"
                    : hasIdemColumn
                        ? @"INSERT INTO installment_collections
                        (id, company_id, installment_id, schedule_id, amount, paid_date,
                         cash_account_code, currency_code, exchange_rate, party_ledger_id,
                         journal_entry_id, status, created_by, idempotency_key)
                      VALUES (@id, @company, @plan, @schedule, @amount, @date,
                              '', @currency, 1, NULL, NULL, 'Posted', @actor, @idem)"
                        : @"INSERT INTO installment_collections
                        (id, company_id, installment_id, schedule_id, amount, paid_date,
                         cash_account_code, currency_code, exchange_rate, party_ledger_id,
                         journal_entry_id, status, created_by)
                      VALUES (@id, @company, @plan, @schedule, @amount, @date,
                              '', @currency, 1, NULL, NULL, 'Posted', @actor)"))
            {
                Add(insert, "@id", collectionId.ToString("D"));
                Add(insert, "@company", companyId.Trim());
                Add(insert, "@plan", installmentId);
                Add(insert, "@schedule", scheduleId);
                Add(insert, "@amount", amount);
                Add(insert, "@date", FormatDate(paidDate));
                Add(insert, "@currency", currency);
                Add(insert, "@actor", actor);
                if (hasKind || hasIdemColumn)
                    Add(insert, "@idem", (object?)idemKey ?? DBNull.Value);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var update = CreateCommand(connection, transaction,
                $"UPDATE installment_schedule SET paid_amount = @paid, paid_date = @date, status = @status, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND paid_amount = @oldPaid AND status = @oldStatus"))
            {
                Add(update, "@paid", newPaid);
                Add(update, "@date", FormatDate(paidDate));
                Add(update, "@status", newStatus);
                Add(update, "@actor", actor);
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", scheduleId);
                Add(update, "@oldPaid", row.PaidAmount);
                Add(update, "@oldStatus", row.Status);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Installment schedule row changed concurrently; refresh and retry.");
            }
            if (hasMode)
                PartyLedger.RecomputeInstallmentPlanStatus(connection, transaction, _provider,
                    companyId.Trim(), installmentId, actor);
            else
            {
                await using var remaining = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM installment_schedule WHERE company_id = @company AND installment_id = @plan AND status <> 'Paid'");
                Add(remaining, "@company", companyId.Trim());
                Add(remaining, "@plan", installmentId);
                if (Convert.ToInt64(await remaining.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                {
                    await using var close = CreateCommand(connection, transaction,
                        $"UPDATE installments SET status = 'Completed', updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @plan");
                    Add(close, "@actor", actor);
                    Add(close, "@company", companyId.Trim());
                    Add(close, "@plan", installmentId);
                    await close.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            row.PaidAmount = newPaid;
            row.PaidDate = paidDate;
            row.Status = newStatus;
            return new InstallmentCollectionResult(
                row, collectionId.ToString("D"), Guid.Empty, string.Empty, null, 0m);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<InstallmentCollection>> ListInstallmentCollectionsAsync(string companyId, string installmentId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var result = new List<InstallmentCollection>();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!PartyLedger.TableExists(connection, null, _provider, "installment_collections"))
            return result;
        var hasIdem = PartyLedger.ColumnExists(connection, null, _provider, "installment_collections", "idempotency_key");
        var hasKind = PartyLedger.ColumnExists(connection, null, _provider, "installment_collections", "collection_kind");
        var kindColumns = hasKind
            ? ", collection_kind, allocation_target, source_doc_table, source_doc_id, source_doc_no, payment_allocation_id, voucher_doc_kind, voucher_doc_no, released_amount"
            : string.Empty;
        await using var command = CreateCommand(connection, null,
            $@"SELECT id, installment_id, schedule_id, amount, paid_date, cash_account_code,
                     currency_code, exchange_rate, party_ledger_id, journal_entry_id, status{(hasIdem ? ", idempotency_key" : ", NULL")}{kindColumns}
              FROM installment_collections
              WHERE company_id = @company AND installment_id = @plan
              ORDER BY paid_date DESC, created_at DESC");
        Add(command, "@company", companyId.Trim());
        Add(command, "@plan", installmentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new InstallmentCollection
            {
                Id = ReadString(reader, 0) ?? string.Empty,
                InstallmentId = ReadString(reader, 1) ?? string.Empty,
                ScheduleId = ReadString(reader, 2) ?? string.Empty,
                Amount = ReadDecimal(reader, 3),
                PaidDate = ReadDate(reader, 4) ?? DateOnly.MinValue,
                CashAccountCode = ReadString(reader, 5) ?? string.Empty,
                CurrencyCode = ReadString(reader, 6) ?? string.Empty,
                ExchangeRate = ReadDecimal(reader, 7),
                PartyLedgerId = reader.IsDBNull(8) ? null : Convert.ToInt64(reader.GetValue(8), CultureInfo.InvariantCulture),
                JournalEntryId = Guid.TryParse(ReadString(reader, 9), out var journalId) ? journalId : null,
                Status = ReadString(reader, 10) ?? "Posted",
                IdempotencyKey = ReadString(reader, 11),
                CollectionKind = hasKind ? ReadString(reader, 12) ?? InstallmentCollectionKinds.Legacy : InstallmentCollectionKinds.Legacy,
                AllocationTarget = hasKind ? ReadString(reader, 13) ?? "Schedule" : "Schedule",
                SourceDocTable = hasKind ? ReadString(reader, 14) : null,
                SourceDocId = hasKind && !reader.IsDBNull(15)
                    ? Convert.ToInt64(reader.GetValue(15), CultureInfo.InvariantCulture) : null,
                SourceDocNo = hasKind ? ReadString(reader, 16) : null,
                PaymentAllocationId = hasKind ? ReadString(reader, 17) : null,
                VoucherDocKind = hasKind ? ReadString(reader, 18) : null,
                VoucherDocNo = hasKind ? ReadString(reader, 19) : null,
                ReleasedAmount = hasKind ? ReadDecimal(reader, 20) : 0m
            });
        }
        return result;
    }

    /// <summary>
    /// Reverses one posted collection in ONE transaction: the GL
    /// journal is reversed as a linked compensating entry (which
    /// mirrors the INS party-ledger credit and releases its
    /// allocations, reopening the invoices), the schedule row's
    /// paid_amount/status are restored, a completed plan reopens, and
    /// the collection row is marked Reversed with the reason.
    /// </summary>
    public async Task ReverseInstallmentCollectionAsync(string companyId, string collectionId, DateOnly reversalDate, string reason, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("A reason is required to reverse an installment collection.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!PartyLedger.TableExists(connection, transaction, _provider, "installment_collections"))
                throw new InvalidOperationException(
                    "Installment collections schema is missing. Apply database migrations first.");
            var hasKind = PartyLedger.ColumnExists(connection, transaction, _provider,
                "installment_collections", "collection_kind");
            string installmentId, scheduleId, status, collectionKind;
            decimal amount;
            DateOnly paidDate;
            Guid journalEntryId;
            await using (var load = CreateCommand(connection, transaction,
                $@"SELECT installment_id, schedule_id, amount, paid_date, journal_entry_id, status{(hasKind ? ", collection_kind" : ", 'Legacy'")}
                  FROM installment_collections
                  WHERE company_id = @company AND id = @id"
                  + (IsPg ? " FOR UPDATE" : "")))
            {
                Add(load, "@company", companyId.Trim());
                Add(load, "@id", collectionId.Trim());
                await using var reader = await load.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Installment collection was not found for this company.");
                installmentId = ReadString(reader, 0) ?? string.Empty;
                scheduleId = ReadString(reader, 1) ?? string.Empty;
                amount = ReadDecimal(reader, 2);
                paidDate = ReadDate(reader, 3) ?? DateOnly.MinValue;
                journalEntryId = Guid.TryParse(ReadString(reader, 4), out var parsed) ? parsed : Guid.Empty;
                status = ReadString(reader, 5) ?? "Posted";
                collectionKind = ReadString(reader, 6) ?? InstallmentCollectionKinds.Legacy;
            }
            // Advanced/external reflections belong to their origin
            // voucher: reversing here would desync the voucher money.
            if (collectionKind is InstallmentCollectionKinds.AdvancedVoucher
                or InstallmentCollectionKinds.ExternalVoucher)
                throw new InvalidOperationException(
                    "This installment was settled by a receipt/payment voucher; reverse that voucher from its own window and the installment will reopen automatically.");
            // A Legacy row with no journal entry posted no money
            // (a tracking mark recorded before the kind column, or
            // on a schema where it defaulted): reversing it only
            // restores the schedule, with no compensating entry.
            if (!string.Equals(status, "Posted", StringComparison.Ordinal))
                throw new InvalidOperationException($"Installment collection is '{status}' and cannot be reversed.");
            if (reversalDate < paidDate)
                throw new InvalidOperationException("The reversal date cannot precede the collection date.");

            if (collectionKind != InstallmentCollectionKinds.Legacy || journalEntryId == Guid.Empty)
                await EnsureInstallmentPeriodOpenAsync(
                    connection, transaction, companyId, reversalDate, cancellationToken).ConfigureAwait(false);
            if (collectionKind == InstallmentCollectionKinds.Legacy && journalEntryId != Guid.Empty)
            {
                var companyGuid = await ResolveCompanyGuidAsync(connection, transaction, companyId, cancellationToken).ConfigureAwait(false);
                GlPosting.EnsureOpenPeriodForDate(connection, transaction, _provider, companyGuid, reversalDate);
                GlPosting.ReverseInTransaction(connection, transaction, _provider,
                    journalEntryId, actor,
                    $"Installment collection reversed. Reason: {reason.Trim()}",
                    reversalDate, allowSettlementReversal: true);
            }

            // Restore the schedule row from the remaining posted
            // collections (exact, even with partial collects).
            decimal scheduleAmount, remainingPaid;
            DateOnly? lastPaidDate;
            // released_amount arrives with migration 217 alongside
            // collection_kind; older schemas sum the plain amount.
            var released = hasKind ? "c.released_amount" : "0";
            await using (var schedule = CreateCommand(connection, transaction,
                $@"SELECT s.amount,
                         COALESCE((SELECT SUM(c.amount - {released}) FROM installment_collections c
                                   WHERE c.company_id = @company AND c.schedule_id = s.id
                                     AND c.status = 'Posted' AND c.id <> @collection), 0),
                         (SELECT MAX(c.paid_date) FROM installment_collections c
                          WHERE c.company_id = @company AND c.schedule_id = s.id
                            AND c.status = 'Posted' AND c.amount > {released} AND c.id <> @collection)
                  FROM installment_schedule s
                  WHERE s.company_id = @company AND s.id = @schedule"))
            {
                Add(schedule, "@company", companyId.Trim());
                Add(schedule, "@collection", collectionId.Trim());
                Add(schedule, "@schedule", scheduleId);
                await using var reader = await schedule.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Installment schedule row was not found for this company.");
                scheduleAmount = ReadDecimal(reader, 0);
                remainingPaid = ReadDecimal(reader, 1);
                lastPaidDate = ReadDate(reader, 2);
            }
            var restoredStatus = remainingPaid >= scheduleAmount ? ScheduleStatuses.Paid
                : remainingPaid > 0 ? ScheduleStatuses.Partial
                : ScheduleStatuses.Due;
            await using (var update = CreateCommand(connection, transaction,
                $"UPDATE installment_schedule SET paid_amount = @paid, paid_date = @date, status = @status, updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @id"))
            {
                Add(update, "@paid", remainingPaid);
                Add(update, "@date", lastPaidDate is { } last ? FormatDate(last) : DBNull.Value);
                Add(update, "@status", restoredStatus);
                Add(update, "@actor", actor);
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", scheduleId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Installment schedule row could not be restored.");
            }

            // Reopen a completed plan; never resurrect a cancelled one.
            await using (var reopen = CreateCommand(connection, transaction,
                $"UPDATE installments SET status = 'Active', updated_by = @actor, updated_at = {NowExpr} WHERE company_id = @company AND id = @plan AND status = 'Completed'"))
            {
                Add(reopen, "@actor", actor);
                Add(reopen, "@company", companyId.Trim());
                Add(reopen, "@plan", installmentId);
                await reopen.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // Free the idempotency key (issue 37): the reversed
            // collection no longer stands, so collecting again under
            // the same caller key must post anew, never replay the
            // reversed row or hit the unique index.
            var clearKey = (PartyLedger.ColumnExists(connection, transaction, _provider,
                "installment_collections", "idempotency_key")
                ? ", idempotency_key = NULL" : string.Empty)
                + (hasKind ? ", released_amount = amount" : string.Empty);
            await using (var mark = CreateCommand(connection, transaction,
                $"UPDATE installment_collections SET status = 'Reversed', reversed_by = @actor, reversed_at = {NowExpr}, reversal_reason = @reason{clearKey} WHERE company_id = @company AND id = @id AND status = 'Posted'"))
            {
                Add(mark, "@actor", actor);
                Add(mark, "@reason", reason.Trim());
                Add(mark, "@company", companyId.Trim());
                Add(mark, "@id", collectionId.Trim());
                if (await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Installment collection changed concurrently; refresh and retry.");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }


    /// <summary>Due alerts (Man 2026-12-25): active-plan rows still
    /// owing money whose alert day (due date minus the user-entered
    /// lead) has arrived, excluding rows already alerted today, so
    /// the popup/day-info never repeats within the same day.
    /// Overdue rows keep alerting on later days until paid.</summary>
    public async Task<IReadOnlyList<InstallmentDueAlert>> ListInstallmentDueAlertsAsync(string companyId, DateOnly today, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var result = new List<InstallmentDueAlert>();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!PartyLedger.TableExists(connection, null, _provider, "installments")
            || !PartyLedger.ColumnExists(connection, null, _provider, "installments", "alert_days_before"))
            return result;
        var hasMode = HasInstallmentMode(connection, null);
        await using var command = CreateCommand(connection, null,
            $@"SELECT i.id, s.id, i.party_type, i.party_code, i.party_name, s.seq,
                      s.due_date, s.amount - s.paid_amount, i.currency_code, i.alert_days_before{(hasMode ? ", i.mode, i.source_doc_no" : ", 'Independent', NULL")}
               FROM installment_schedule s
               JOIN installments i ON i.id = s.installment_id
               WHERE s.company_id = @company AND i.company_id = @company
                 AND {NotDeleted.Replace("is_deleted", "i.is_deleted")}
                 AND i.status = 'Active' AND s.status <> 'Paid'
                 AND s.amount > s.paid_amount
                 AND (s.last_alert_date IS NULL OR s.last_alert_date < @today)
               ORDER BY s.due_date, i.party_code, s.seq
               LIMIT {ListLimit}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@today", FormatDate(today));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var due = ReadDate(reader, 6) ?? DateOnly.MinValue;
            var lead = (int)ReadLong(reader, 9);
            if (due.AddDays(-lead) > today)
                continue;
            var partyCode = ReadString(reader, 3) ?? string.Empty;
            result.Add(new InstallmentDueAlert(
                ReadString(reader, 0) ?? string.Empty,
                ReadString(reader, 1) ?? string.Empty,
                ReadString(reader, 2) ?? InstallmentPartyTypes.Customer,
                partyCode,
                NullIfBlank(ReadString(reader, 4)) ?? partyCode,
                (int)ReadLong(reader, 5),
                due,
                ReadDecimal(reader, 7),
                ReadString(reader, 8),
                lead,
                due < today,
                ReadString(reader, 10) ?? InstallmentModes.Independent,
                ReadString(reader, 11)));
        }
        return result;
    }

    public async Task MarkInstallmentAlertsShownAsync(string companyId, IReadOnlyList<string> scheduleIds, DateOnly today, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (scheduleIds.Count == 0)
            return;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!PartyLedger.ColumnExists(connection, null, _provider, "installment_schedule", "last_alert_date"))
            return;
        foreach (var id in scheduleIds.Distinct(StringComparer.Ordinal))
        {
            await using var command = CreateCommand(connection, null,
                "UPDATE installment_schedule SET last_alert_date = @today WHERE company_id = @company AND id = @id");
            Add(command, "@today", FormatDate(today));
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", id);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Account-name search for the plan header: multi-part
    /// text in any order (Arabic-Indic digits converted) against
    /// customers, suppliers, employees or chart accounts by type.</summary>
    public async Task<IReadOnlyList<InstallmentPartyMatch>> SearchInstallmentPartiesAsync(string companyId, string partyType, string text, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var result = new List<InstallmentPartyMatch>();
        var tokens = NormalizeSearchText(text)
            .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Take(6).ToList();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        string sql;
        if (string.Equals(partyType, InstallmentPartyTypes.Employee, StringComparison.OrdinalIgnoreCase))
        {
            if (!PartyLedger.TableExists(connection, null, _provider, "hr_employees"))
                return result;
            sql = $@"SELECT employee_code,
                            TRIM(COALESCE(name_ar, '') || ' ' || first_name || ' ' || COALESCE(last_name, '')),
                            NULL
                     FROM hr_employees
                     WHERE company_id = @company AND {NotDeleted}
                     ORDER BY employee_code LIMIT 200";
        }
        else if (string.Equals(partyType, InstallmentPartyTypes.Account, StringComparison.OrdinalIgnoreCase))
        {
            if (!PartyLedger.TableExists(connection, null, _provider, "chart_of_accounts"))
                return result;
            sql = $@"SELECT account_code, account_name, account_code
                     FROM chart_of_accounts
                     WHERE company_id = @company AND is_postable = {(IsPg ? "true" : "1")}
                       AND is_active = {(IsPg ? "true" : "1")} AND {NotDeleted}
                     ORDER BY account_code LIMIT 500";
        }
        else
        {
            if (!PartyLedger.TableExists(connection, null, _provider, "parties"))
                return result;
            var kind = string.Equals(partyType, InstallmentPartyTypes.Supplier, StringComparison.OrdinalIgnoreCase) ? "S" : "C";
            sql = $@"SELECT code, COALESCE(NULLIF(name_ar, ''), name_en), gl_account_code
                     FROM parties
                     WHERE company_id = @company AND kind = '{kind}' AND {NotDeleted}
                     ORDER BY code LIMIT 500";
        }

        await using var command = CreateCommand(connection, null, sql);
        Add(command, "@company", companyId.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var code = ReadString(reader, 0) ?? string.Empty;
            var name = (ReadString(reader, 1) ?? string.Empty).Trim();
            var haystack = NormalizeSearchText(code + " " + name);
            if (tokens.Count > 0 && !tokens.All(t => haystack.Contains(t, StringComparison.OrdinalIgnoreCase)))
                continue;
            result.Add(new InstallmentPartyMatch(
                string.IsNullOrWhiteSpace(partyType) ? InstallmentPartyTypes.Customer : partyType,
                code, string.IsNullOrWhiteSpace(name) ? code : name,
                ReadString(reader, 2)));
            if (result.Count >= 50)
                break;
        }
        return result;
    }

    private static string NormalizeSearchText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        var chars = text.Trim().Select(c => c switch
        {
            >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
            >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
            _ => c
        });
        return new string(chars.ToArray());
    }

    private async Task<Guid> ResolveCompanyGuidAsync(DbConnection connection, DbTransaction transaction, string companyCode, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT company_id FROM companies WHERE company_code = @code");
        Add(command, "@code", companyCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull
            || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var companyGuid)
            || companyGuid == Guid.Empty)
            throw new InvalidOperationException(
                $"Company '{companyCode.Trim()}' could not be resolved to a database company ID.");
        return companyGuid;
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
                Add(entry, "@date", FormatDate(DateOnly.FromDateTime(AppClock.LocalNow)));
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
                Add(update, "@deliveredAt", AppClock.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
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
        Status = ReadString(reader, 7) ?? ScheduleStatuses.Due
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
