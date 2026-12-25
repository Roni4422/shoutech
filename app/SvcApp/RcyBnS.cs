using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;

using ShouTech.Domain;
using ShouTech.Infrastructure;
namespace ShouTech.App.Services;

/// <summary>
/// Soft-deleted master-data row exposed by the company recycle bin.
/// Table and column names are always resolved from a static whitelist — never from user input.
/// </summary>
public sealed class RecycleBinItem
{
    public required string TableName { get; init; }
    public required string DatasetKey { get; init; }
    public required string PrimaryKeyColumn { get; init; }
    public required string PrimaryKeyValue { get; init; }
    public required string DisplayLabel { get; init; }
    public string? DeletedAt { get; init; }
    public string? DeletedBy { get; init; }
    public required string CompanyCode { get; init; }

    /// <summary>Lifecycle state of the binned row ("Posted" / "Draft" for
    /// documents and journals; the row's own status text for cards).</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Document kind code (SAL, PUR, …) for commercial
    /// documents; routes restore/purge through DocBinSvc.</summary>
    public string DocKindCode { get; init; } = string.Empty;
}

/// <summary>Outcome of a restore or purge operation for a single bin item.</summary>
public sealed class RecycleBinMutationResult
{
    public required RecycleBinItem Item { get; init; }
    public bool Succeeded { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Company-scoped recycle bin for soft-deleted master data (<c>is_deleted = 1</c>).
/// Supports list, restore, and permanent purge. Identifiers are restricted to a fixed catalog.
/// </summary>
public static class RecycleBinSvc
{
    private const string LogClass = "RecycleBin";
    private const int MaxRowsPerTable = 500;

    // Audit-trigger installation scans every table/column and compares
    // every trigger definition. Once per database per process is
    // enough: in-process schema change goes through SchemaMigrator,
    // which drops the generated triggers before applying a migration
    // and whose company-open path re-runs this initializer -- the
    // cache key therefore also carries the applied-migration count
    // probe result via InvalidateAuditCache below.
    private static readonly System.Collections.Generic.HashSet<string>
        AuditInitializedFor = new(StringComparer.Ordinal);
    private static readonly System.Collections.Generic.Dictionary<string, int>
        AuditTriggerCountFor = new(StringComparer.Ordinal);
    private static readonly System.Threading.SemaphoreSlim AuditGate = new(1, 1);

    /// <summary>Forget cached audit initialization (call after a
    /// migration changed the schema of the current database).</summary>
    public static void InvalidateAuditCache()
    {
        lock (AuditInitializedFor)
        {
            AuditInitializedFor.Clear();
            AuditTriggerCountFor.Clear();
        }
    }

    /// <summary>Issues from the most recent ListAsync: tables whose
    /// listing failed and tables truncated at the per-table cap. The
    /// bin window surfaces these instead of silently hiding rows.</summary>
    public static IReadOnlyList<string> LastListIssues { get; private set; } = Array.Empty<string>();

    private sealed record BinTableDefinition(
        string TableName,
        string DatasetKey,
        string[] LabelColumnCandidates,
        string[] PrimaryKeyCandidates,
        bool CompanyIdIsCode = false,
        bool DraftOnly = false);

    /// <summary>Reviewed catalog. Master-data tables restore/purge through
    /// the generic flag path below; commercial documents and journal
    /// entries are listed here too but their restore/purge ROUTES to
    /// DocBinSvc, which owns their posting semantics (SOFT_DELETE_STUDY).
    /// Posted accounting/inventory LEDGER rows (journal clones, party
    /// rows, stock movements) are never listed: they are the audit trail.</summary>
    private static readonly BinTableDefinition[] Catalog =
    [
        new("sales_documents", "Sales invoices",
            ["doc_no", "party_name", "doc_id"],
            ["doc_id"], CompanyIdIsCode: true),
        new("purchase_documents", "Purchase invoices",
            ["doc_no", "party_name", "doc_id"],
            ["doc_id"], CompanyIdIsCode: true),
        new("journal_entries", "Journal entries",
            ["document_number", "description", "journal_entry_id"],
            ["journal_entry_id"]),
        new("cheques", "Cheques",
            ["cheque_no", "party_name", "id"],
            ["id"]),
        new("products", "Products",
            ["product_name", "name", "code", "barcode"],
            ["product_id", "id"]),
        new("items", "Products",
            ["name", "code", "barcode"],
            ["item_id", "id"], CompanyIdIsCode: true),
        new("item_groups", "Items groups",
            ["group_name", "group_name_en", "group_code", "card_no"],
            ["group_id"], CompanyIdIsCode: true),
        new("parties", "Parties",
            ["name_ar", "name_en", "name", "code"],
            ["id"], CompanyIdIsCode: true),
        new("chart_of_accounts", "Accounts",
            ["account_name_ar", "account_name", "name_ar", "name", "code", "account_code"],
            ["account_id", "id"]),
        new("branches", "Branches",
            ["branch_name_ar", "branch_name", "name", "code"],
            ["branch_id", "id"], CompanyIdIsCode: true),
        new("warehouses", "Warehouses",
            ["warehouse_name_ar", "name", "code"],
            ["warehouse_id", "id"], CompanyIdIsCode: true),
        new("brands", "Brands",
            ["brand_name_ar", "name", "code"],
            ["brand_id", "id"], CompanyIdIsCode: true),
        new("item_classes", "ProductClasses",
            ["name", "code"],
            ["class_id", "id"], CompanyIdIsCode: true),
        new("units_of_measure", "Units",
            ["unit_name_ar", "name", "uom_code", "code"],
            ["uom_id", "id"], CompanyIdIsCode: true),
        new("employees", "Employees",
            ["employee_name_ar", "name", "code"],
            ["employee_id", "id"], CompanyIdIsCode: true),
    ];

    public static async Task<IReadOnlyList<RecycleBinItem>> ListAsync(
        string companyCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            return Array.Empty<RecycleBinItem>();

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await EnsureDeletionAuditTableAsync(connection, cancellationToken).ConfigureAwait(false);

        var existingTables = await GetTableNamesAsync(connection, cancellationToken).ConfigureAwait(false);
        var companyId = await FindCompanyIdAsync(connection, companyCode, cancellationToken).ConfigureAwait(false);
        var results = new List<RecycleBinItem>();

        var definitions = Catalog
            .Where(definition => existingTables.Contains(definition.TableName))
            .ToDictionary(definition => definition.TableName, StringComparer.OrdinalIgnoreCase);

        // Deliberately do not auto-discover tables: posted accounting and inventory transactions
        // must never become purgeable merely because a schema adds an is_deleted flag.
        // Add new master-data tables to the reviewed catalog above only after checking their relationships.

        var issues = new List<string>();
        foreach (var definition in definitions.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var page = await ListTableAsync(
                    connection, definition, companyCode, companyId, cancellationToken).ConfigureAwait(false);
                results.AddRange(page);
                if (page.Count >= MaxRowsPerTable)
                    issues.Add($"Table '{definition.TableName}' has more deleted rows than shown (first {MaxRowsPerTable}).");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogWarning($"List skipped for table '{definition.TableName}': {ex.Message}");
                issues.Add($"Table '{definition.TableName}' could not be listed: {ex.Message}");
            }
        }
        LastListIssues = issues;

        return results
            .OrderByDescending(item => item.DeletedAt ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(item => item.DatasetKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.DisplayLabel, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Installs persistent delete-audit infrastructure for the currently configured database.
    /// Safe to call repeatedly during startup.
    /// </summary>
    public static async Task InitializeAuditInfrastructureAsync(
        CancellationToken cancellationToken = default)
    {
        var key = DatabaseRuntime.GetConnectionString() ?? string.Empty;
        await AuditGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            // Fast path only while the installed trigger count still
            // matches what the last full pass left behind: a dropped
            // (or added) audit trigger changes the count and forces
            // the diff-only ensure below to self-heal, instead of
            // the old blind cache hiding the loss for the process.
            var installed = await CountAuditTriggersAsync(connection, cancellationToken)
                .ConfigureAwait(false);
            lock (AuditInitializedFor)
            {
                if (installed > 0
                    && AuditTriggerCountFor.TryGetValue(key, out var known)
                    && known == installed)
                    return;
            }

            await EnsureDeletionAuditTableAsync(connection, cancellationToken).ConfigureAwait(false);
            var after = await CountAuditTriggersAsync(connection, cancellationToken)
                .ConfigureAwait(false);
            lock (AuditInitializedFor)
            {
                AuditInitializedFor.Add(key);
                AuditTriggerCountFor[key] = after;
            }
        }
        finally
        {
            AuditGate.Release();
        }
    }

    /// <summary>
    /// Badge count for the main-window bin. Direct COUNT queries
    /// only: it must never materialize the bin list or reinstall
    /// delete-audit triggers, because the shell refreshes it on
    /// open and on every activation (login-slowness regression).
    /// Semantics match ListAsync: reviewed catalog only, existing
    /// tables only, always company-scoped (fail closed), soft
    /// deletes only, draft-only where the catalog says so. The
    /// count is exact, not capped per table.
    /// </summary>
    public static async Task<int> CountAsync(
        string companyCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            return 0;

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await CountOnceAsync(companyCode, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex)
                when (attempt < 2 && ex.SqliteErrorCode == 6)
            {
                // Schema locked by a concurrent migration/seed:
                // badge refresh is cosmetic, retry briefly instead
                // of logging a shell error (Man log 2026-12-25).
                await Task.Delay(750 * (attempt + 1), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private static async Task<int> CountOnceAsync(
        string companyCode,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var columnsByTable = await GetColumnsByTableAsync(
            connection, Catalog.Select(d => d.TableName), cancellationToken)
            .ConfigureAwait(false);
        var companyId = await FindCompanyIdAsync(connection, companyCode, cancellationToken)
            .ConfigureAwait(false);

        var segments = new List<string>();
        foreach (var definition in Catalog)
        {
            if (!columnsByTable.TryGetValue(definition.TableName, out var columns))
                continue;
            var names = columns.Select(c => c.Name).ToList();
            var softDeleteColumn = FindColumn(names, "is_deleted");
            var companyColumn = FindColumn(names, "company_id") ?? FindColumn(names, "companyid");
            var primaryKeyColumn = definition.PrimaryKeyCandidates
                .Select(candidate => FindColumn(names, candidate))
                .FirstOrDefault(column => column is not null);
            if (softDeleteColumn is null || companyColumn is null || primaryKeyColumn is null)
                continue;

            var companyParameter = definition.CompanyIdIsCode ? "@companyCode" : "@companyId";
            if (!definition.CompanyIdIsCode && companyId is null)
                continue;

            var softDeleteIsBoolean = columns.Any(c =>
                c.Name.Equals(softDeleteColumn, StringComparison.OrdinalIgnoreCase)
                && c.Type.Equals("boolean", StringComparison.OrdinalIgnoreCase));
            var predicates = new List<string>
            {
                $"{Quote(softDeleteColumn)} = {(softDeleteIsBoolean ? "TRUE" : "1")}",
                $"{Quote(companyColumn)} = {companyParameter}"
            };
            if (definition.DraftOnly)
            {
                var statusColumn = FindColumn(names, "status");
                if (statusColumn is null)
                    continue;
                predicates.Add($"{Quote(statusColumn)} = @draftStatus");
            }

            segments.Add(
                $"SELECT COUNT(*) AS c FROM {Quote(definition.TableName)} " +
                $"WHERE {string.Join(" AND ", predicates)}");
        }

        if (segments.Count == 0)
            return 0;

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COALESCE(SUM(c), 0) FROM (" +
            string.Join(" UNION ALL ", segments) + ") counts";
        if (command.CommandText.Contains("@companyCode", StringComparison.Ordinal))
            AddParameter(command, "@companyCode", companyCode);
        if (command.CommandText.Contains("@companyId", StringComparison.Ordinal))
            AddParameter(command, "@companyId", companyId ?? DBNull.Value);
        if (command.CommandText.Contains("@draftStatus", StringComparison.Ordinal))
            AddParameter(command, "@draftStatus", "Draft");
        var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(scalar ?? 0, CultureInfo.InvariantCulture);
    }

    private sealed record ColumnMeta(string Name, string Type);

    /// <summary>One metadata query for many tables (never one
    /// PRAGMA / information_schema round-trip per table).</summary>
    private static async Task<Dictionary<string, List<ColumnMeta>>> GetColumnsByTableAsync(
        DbConnection connection,
        IEnumerable<string>? onlyTables,
        CancellationToken cancellationToken)
    {
        var filter = onlyTables?
            .Where(SqlIdentifier.IsSafe)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var result = new Dictionary<string, List<ColumnMeta>>(StringComparer.OrdinalIgnoreCase);

        await using var command = connection.CreateCommand();
        if (connection is GuardedPgConnection)
        {
            command.CommandText =
                "SELECT table_name, column_name, data_type " +
                "FROM information_schema.columns WHERE table_schema = 'public'" +
                (filter is { Length: > 0 }
                    ? " AND table_name IN (" + string.Join(", ", filter.Select(t => "'" + t + "'")) + ")"
                    : string.Empty) +
                " ORDER BY table_name, ordinal_position";
        }
        else
        {
            command.CommandText =
                "SELECT m.name, p.name, COALESCE(p.type, '') " +
                "FROM sqlite_master m JOIN pragma_table_info(m.name) p " +
                "WHERE m.type = 'table'" +
                (filter is { Length: > 0 }
                    ? " AND m.name IN (" + string.Join(", ", filter.Select(t => "'" + t + "'")) + ")"
                    : string.Empty) +
                " ORDER BY m.name, p.cid";
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var table = reader.GetString(0);
            if (!result.TryGetValue(table, out var list))
                result[table] = list = new List<ColumnMeta>();
            list.Add(new ColumnMeta(
                reader.GetString(1),
                reader.IsDBNull(2) ? string.Empty : reader.GetString(2)));
        }
        return result;
    }


    /// <summary>Legal hold (migration 186): a held subject (cheques
    /// today; any registry subject the catalog gains) can neither be
    /// restored nor purged from the bin, and purge also honors the
    /// retention floor. Runs inside the bin transaction.</summary>
    private static async Task GuardLegalHoldAsync(
        DbConnection connection, DbTransaction transaction, RecycleBinItem item,
        bool purge, CancellationToken cancellationToken)
    {
        if (!DocArchive.IsSubject(item.TableName))
            return;
        var provider = connection is GuardedPgConnection ? "PostgreSQL" : "SQLite";
        if (!purge)
        {
            DocArchive.GuardMutation(connection, transaction, provider,
                item.CompanyCode, item.TableName, item.PrimaryKeyValue);
            return;
        }
        var policy = await DocArchive.LoadPolicyAsync(connection, transaction,
            provider, item.CompanyCode, cancellationToken).ConfigureAwait(false);
        await DocArchive.GuardPurgeAsync(connection, transaction, provider,
            item.CompanyCode, new[] { item.CompanyCode }, item.TableName,
            item.PrimaryKeyValue, policy, DateOnly.FromDateTime(DateTime.UtcNow),
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<RecycleBinMutationResult> RestoreAsync(
        RecycleBinItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ValidateCatalogItem(item);
        if (IsRoutedTable(item.TableName))
            return RouteMutation(item, purge: false);

        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await EnsureDeletionAuditTableAsync(connection, cancellationToken).ConfigureAwait(false);

            var columns = await GetColumnNamesAsync(connection, item.TableName, cancellationToken)
                .ConfigureAwait(false);
            var softDeleteColumn = FindColumn(columns, "is_deleted");
            if (softDeleteColumn is null)
                return Failed(item, "This table does not support soft-delete restore.");

            var deletedAtColumn = FindColumn(columns, "deleted_at");
            var deletedByColumn = FindColumn(columns, "deleted_by");
            var softDeleteIsBoolean = await IsBooleanColumnAsync(connection, item.TableName, softDeleteColumn, cancellationToken).ConfigureAwait(false);
            var companyColumn = FindColumn(columns, "company_id") ?? FindColumn(columns, "companyid");
            var definition = Catalog.FirstOrDefault(entry => entry.TableName.Equals(item.TableName, StringComparison.OrdinalIgnoreCase))
                ?? new BinTableDefinition(item.TableName, HumanizeTableName(item.TableName), [], [item.PrimaryKeyColumn],
                    CompanyIdIsCode: item.TableName.Equals("sales_documents", StringComparison.OrdinalIgnoreCase)
                        || item.TableName.Equals("purchase_documents", StringComparison.OrdinalIgnoreCase),
                    DraftOnly: item.TableName.Equals("sales_documents", StringComparison.OrdinalIgnoreCase)
                        || item.TableName.Equals("purchase_documents", StringComparison.OrdinalIgnoreCase));
            var statusColumn = definition.DraftOnly ? FindColumn(columns, "status") : null;
            if (definition.DraftOnly && statusColumn is null)
                return Failed(item, "Draft status is unavailable; this document cannot be restored from the bin.");
            var companyValue = definition.CompanyIdIsCode
                ? item.CompanyCode
                : await FindCompanyIdAsync(connection, item.CompanyCode, cancellationToken).ConfigureAwait(false);
            if (companyColumn is null || companyValue is null)
                return Failed(item, "Company scope could not be verified; restore was blocked.");
            var primaryKeyColumn = ResolveExistingColumn(columns, item.PrimaryKeyColumn);

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await GuardLegalHoldAsync(connection, transaction, item, purge: false, cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var falseLiteral = softDeleteIsBoolean ? "FALSE" : "0";
            var trueLiteral = softDeleteIsBoolean ? "TRUE" : "1";

            var assignments = new List<string> { $"{Quote(softDeleteColumn)} = {falseLiteral}" };
            if (deletedAtColumn is not null)
                assignments.Add($"{Quote(deletedAtColumn)} = NULL");
            if (deletedByColumn is not null)
                assignments.Add($"{Quote(deletedByColumn)} = NULL");
            // The immutable deletion_audit_log keeps the actor and timestamp history.
            // Do not force reactivation: preserve the record's pre-deletion active state.

            var predicates = new List<string>
            {
                $"{Quote(primaryKeyColumn)} = @primaryKey",
                $"{Quote(softDeleteColumn)} = {trueLiteral}"
            };
            if (companyColumn is not null && companyValue is not null)
            {
                predicates.Add($"{Quote(companyColumn)} = @companyValue");
                AddParameter(command, "@companyValue", companyValue);
            }
            if (definition.DraftOnly)
            {
                predicates.Add($"{Quote(statusColumn!)} = @draftStatus");
                AddParameter(command, "@draftStatus", "Draft");
            }
            command.CommandText =
                $"UPDATE {Quote(item.TableName)} SET {string.Join(", ", assignments)} " +
                $"WHERE {string.Join(" AND ", predicates)}";

            AddParameter(command, "@primaryKey", CoercePrimaryKey(item.PrimaryKeyValue));

            var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected <= 0)
                return Failed(item, "No matching soft-deleted row was found.");

            await WriteAuditEventAsync(connection, transaction, item, "RESTORE",
                AppState.CurrentUser?.Username ?? Environment.UserName,
                "Restore from recycle bin", cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            LogOperation("Restore",
                $"table={item.TableName} pk={item.PrimaryKeyValue} label={item.DisplayLabel} company={item.CompanyCode}");

            return new RecycleBinMutationResult { Item = item, Succeeded = true };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogError($"Restore failed | table={item.TableName} | pk={item.PrimaryKeyValue} | {ex.Message}", ex);
            return Failed(item, FriendlyFailure(ex, restore: true));
        }
    }

    public static async Task<IReadOnlyList<RecycleBinMutationResult>> RestoreManyAsync(
        IEnumerable<RecycleBinItem> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var results = new List<RecycleBinMutationResult>();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await RestoreAsync(item, cancellationToken).ConfigureAwait(false));
        }
        return results;
    }

    public static async Task<RecycleBinMutationResult> PurgeAsync(
        RecycleBinItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ValidateCatalogItem(item);
        if (IsRoutedTable(item.TableName))
            return RouteMutation(item, purge: true);

        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await EnsureDeletionAuditTableAsync(connection, cancellationToken).ConfigureAwait(false);

            var columns = await GetColumnNamesAsync(connection, item.TableName, cancellationToken)
                .ConfigureAwait(false);
            if (FindColumn(columns, "is_deleted") is not { } softDeleteColumn)
                return Failed(item, "Permanent deletion is allowed only for a soft-deleted row in the recycle bin.");
            var companyColumn = FindColumn(columns, "company_id") ?? FindColumn(columns, "companyid");
            var softDeleteIsBoolean = await IsBooleanColumnAsync(connection, item.TableName, softDeleteColumn, cancellationToken).ConfigureAwait(false);
            var definition = Catalog.FirstOrDefault(entry => entry.TableName.Equals(item.TableName, StringComparison.OrdinalIgnoreCase))
                ?? new BinTableDefinition(item.TableName, HumanizeTableName(item.TableName), [], [item.PrimaryKeyColumn],
                    CompanyIdIsCode: item.TableName.Equals("sales_documents", StringComparison.OrdinalIgnoreCase)
                        || item.TableName.Equals("purchase_documents", StringComparison.OrdinalIgnoreCase),
                    DraftOnly: item.TableName.Equals("sales_documents", StringComparison.OrdinalIgnoreCase)
                        || item.TableName.Equals("purchase_documents", StringComparison.OrdinalIgnoreCase));
            var statusColumn = definition.DraftOnly ? FindColumn(columns, "status") : null;
            if (definition.DraftOnly && statusColumn is null)
                return Failed(item, "Draft status is unavailable; permanent deletion was blocked.");
            var companyValue = definition.CompanyIdIsCode
                ? item.CompanyCode
                : await FindCompanyIdAsync(connection, item.CompanyCode, cancellationToken).ConfigureAwait(false);
            if (companyColumn is null || companyValue is null)
                return Failed(item, "Company scope could not be verified; permanent deletion was blocked.");
            var primaryKeyColumn = ResolveExistingColumn(columns, item.PrimaryKeyColumn);

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await GuardLegalHoldAsync(connection, transaction, item, purge: true, cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            var predicates = new List<string>
            {
                $"{Quote(primaryKeyColumn)} = @primaryKey",
                $"{Quote(softDeleteColumn)} = {(softDeleteIsBoolean ? "TRUE" : "1")}",
                $"{Quote(companyColumn)} = @companyValue"
            };
            AddParameter(command, "@companyValue", companyValue);
            if (definition.DraftOnly)
            {
                predicates.Add($"{Quote(statusColumn!)} = @draftStatus");
                AddParameter(command, "@draftStatus", "Draft");
            }
            command.CommandText =
                $"DELETE FROM {Quote(item.TableName)} WHERE {string.Join(" AND ", predicates)}";

            AddParameter(command, "@primaryKey", CoercePrimaryKey(item.PrimaryKeyValue));

            var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected <= 0)
                return Failed(item, "No matching bin row was found to purge.");

            if (DocArchive.IsSubject(item.TableName))
                await DocArchive.RemoveStateAsync(connection, transaction,
                    connection is GuardedPgConnection ? "PostgreSQL" : "SQLite",
                    item.CompanyCode, item.TableName, item.PrimaryKeyValue,
                    cancellationToken).ConfigureAwait(false);
            await WriteAuditEventAsync(connection, transaction, item, "PERMANENT_DELETE",
                AppState.CurrentUser?.Username ?? Environment.UserName,
                "Permanent deletion from recycle bin", cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            LogOperation("Purge",
                $"table={item.TableName} pk={item.PrimaryKeyValue} label={item.DisplayLabel} company={item.CompanyCode}");

            return new RecycleBinMutationResult { Item = item, Succeeded = true };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogError($"Purge failed | table={item.TableName} | pk={item.PrimaryKeyValue} | {ex.Message}", ex);
            return Failed(item, FriendlyFailure(ex, restore: false));
        }
    }

    private static async Task<IReadOnlyList<RecycleBinItem>> ListTableAsync(
        DbConnection connection,
        BinTableDefinition definition,
        string companyCode,
        object? companyId,
        CancellationToken cancellationToken)
    {
        var columns = await GetColumnNamesAsync(connection, definition.TableName, cancellationToken)
            .ConfigureAwait(false);

        var softDeleteColumn = FindColumn(columns, "is_deleted");
        if (softDeleteColumn is null)
            return Array.Empty<RecycleBinItem>();

        // Fail closed: a recycle-bin query must always be scoped to one company.
        var companyColumn = FindColumn(columns, "company_id") ?? FindColumn(columns, "companyid");
        if (companyColumn is null)
            return Array.Empty<RecycleBinItem>();
        var companyValue = definition.CompanyIdIsCode ? companyCode : companyId;
        if (companyValue is null)
            return Array.Empty<RecycleBinItem>();

        var primaryKeyColumn = definition.PrimaryKeyCandidates
            .Select(candidate => FindColumn(columns, candidate))
            .FirstOrDefault(column => column is not null);
        if (primaryKeyColumn is null)
            return Array.Empty<RecycleBinItem>();

        var labelColumn = definition.LabelColumnCandidates
            .Select(candidate => FindColumn(columns, candidate))
            .FirstOrDefault(column => column is not null) ?? primaryKeyColumn;

        var deletedAtColumn = FindColumn(columns, "deleted_at");
        var deletedByColumn = FindColumn(columns, "deleted_by");
        var softDeleteIsBoolean = await IsBooleanColumnAsync(connection, definition.TableName, softDeleteColumn, cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        var selectList = new List<string> { Quote(primaryKeyColumn), Quote(labelColumn) };
        if (deletedAtColumn is not null)
            selectList.Add(Quote(deletedAtColumn));
        if (deletedByColumn is not null)
            selectList.Add(Quote(deletedByColumn));
        // Documents/journals carry their kind + lifecycle state so the
        // bin can show them and route their restore/purge (DocBinSvc).
        var docKindColumn = FindColumn(columns, "doc_kind");
        var statusTextColumn = FindColumn(columns, "status");
        if (docKindColumn is not null)
            selectList.Add(Quote(docKindColumn));
        if (statusTextColumn is not null)
            selectList.Add(Quote(statusTextColumn));

        var predicates = new List<string>
        {
            $"{Quote(softDeleteColumn)} = {(softDeleteIsBoolean ? "TRUE" : "1")}"
        };
        predicates.Add($"{Quote(companyColumn)} = @companyId");
        AddParameter(command, "@companyId", companyValue);
        if (definition.DraftOnly)
        {
            var statusColumn = FindColumn(columns, "status");
            if (statusColumn is null)
                return Array.Empty<RecycleBinItem>();
            predicates.Add($"{Quote(statusColumn)} = @draftStatus");
            AddParameter(command, "@draftStatus", "Draft");
        }

        command.CommandText =
            $"SELECT {string.Join(", ", selectList)} " +
            $"FROM {Quote(definition.TableName)} " +
            $"WHERE {string.Join(" AND ", predicates)} " +
            $"ORDER BY 1 DESC " +
            $"LIMIT {MaxRowsPerTable}";

        var items = new List<RecycleBinItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var primaryKeyValue = ReadString(reader, 0) ?? string.Empty;
            var label = ReadString(reader, 1);
            if (string.IsNullOrWhiteSpace(label))
                label = primaryKeyValue;

            var ordinal = 2;
            string? deletedAt = null;
            string? deletedBy = null;
            if (deletedAtColumn is not null)
            {
                deletedAt = ReadString(reader, ordinal);
                ordinal++;
            }
            if (deletedByColumn is not null)
            {
                deletedBy = ReadString(reader, ordinal);
                ordinal++;
            }
            var docKindCode = string.Empty;
            var status = string.Empty;
            if (docKindColumn is not null)
            {
                docKindCode = ReadString(reader, ordinal) ?? string.Empty;
                ordinal++;
            }
            if (statusTextColumn is not null)
            {
                var rawStatus = ReadString(reader, ordinal);
                status = rawStatus switch
                {
                    "1" => "Posted",
                    "0" => "Draft",
                    _ => rawStatus ?? string.Empty
                };
                ordinal++;
            }

            items.Add(new RecycleBinItem
            {
                TableName = definition.TableName,
                DatasetKey = definition.DatasetKey,
                PrimaryKeyColumn = primaryKeyColumn,
                PrimaryKeyValue = primaryKeyValue,
                DisplayLabel = label!,
                DeletedAt = deletedAt,
                DeletedBy = deletedBy,
                CompanyCode = companyCode,
                Status = status,
                DocKindCode = docKindCode
            });
        }

        return items;
    }

    /// <summary>Durable audit hook for application delete handlers.</summary>
    public static async Task RecordDeletionAsync(
        string companyCode, string tableName, string recordKey, string actor,
        string method, string? reason, string? recordSnapshot = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyCode) || !SqlIdentifier.IsSafe(tableName))
            throw new ArgumentException("A company and valid table name are required.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await EnsureDeletionAuditTableAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO deletion_audit_log " +
            "(event_id, company_code, table_name, record_key, action_type, actor, occurred_at, method, reason, record_snapshot) " +
            "VALUES (@eventId, @company, @table, @recordKey, 'DELETE', @actor, @occurredAt, @method, @reason, @snapshot)";
        AddParameter(command, "@eventId", Guid.NewGuid().ToString("D"));
        AddParameter(command, "@company", companyCode);
        AddParameter(command, "@table", tableName);
        AddParameter(command, "@recordKey", recordKey);
        AddParameter(command, "@actor", string.IsNullOrWhiteSpace(actor) ? "unknown" : actor);
        AddParameter(command, "@occurredAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        AddParameter(command, "@method", string.IsNullOrWhiteSpace(method) ? "SOFT_DELETE" : method);
        AddParameter(command, "@reason", (object?)reason ?? DBNull.Value);
        AddParameter(command, "@snapshot", (object?)recordSnapshot ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> CountAuditTriggersAsync(
        DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = connection is GuardedPgConnection
            ? "SELECT COUNT(*) FROM pg_trigger WHERE tgname LIKE 'trg_audit_%' AND NOT tgisinternal;"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name LIKE 'trg_audit_%';";
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    private static async Task EnsureDeletionAuditTableAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = connection is GuardedPgConnection
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'deletion_audit_log';"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'deletion_audit_log';";
        var exists = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture) == 1;
        if (!exists)
            throw new InvalidOperationException(
                "Deletion-audit schema is missing. Apply the provider migrations under dba/mig.");

        // Trigger installation remains a separate compatibility step; table definitions are
        // owned by DBA migrations, not by this service.
        try
        {
            if (connection is SqliteConnection)
                await EnsureSqliteDeletionTriggersAsync(connection, cancellationToken).ConfigureAwait(false);
            else if (connection is GuardedPgConnection)
                await EnsurePostgresDeletionTriggersAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogWarning($"Database delete-audit trigger installation was incomplete: {ex.Message}");
        }
    }

    private sealed record ExpectedTrigger(string Name, string Table, string CreateSql);

    private static string NormalizeDdl(string? sql)
        => Regex.Replace(sql ?? string.Empty, @"\s+", " ").Trim().TrimEnd(';').Trim();

    /// <summary>
    /// Applies only missing/changed audit triggers, drops stale
    /// owned triggers, and does nothing at all when the installed
    /// set already matches. Startup/login must not pay hundreds
    /// of DROP/CREATE writes on every run. Needed DDL runs in one
    /// transaction with a savepoint per trigger, so one bad table
    /// cannot roll back the rest.
    /// </summary>
    private static async Task ApplyTriggerChangesAsync(
        DbConnection connection,
        Dictionary<string, ExpectedTrigger> expected,
        Dictionary<string, (string Table, string Definition)> existing,
        Func<ExpectedTrigger, string, bool> definitionMatches,
        Func<string, string, string> dropSql,
        string? preludeSql,
        CancellationToken cancellationToken)
    {
        var stale = existing
            .Where(entry => !expected.ContainsKey(entry.Key))
            .ToList();
        var changed = expected.Values
            .Where(trigger => !existing.TryGetValue(trigger.Name, out var found)
                || !found.Table.Equals(trigger.Table, StringComparison.OrdinalIgnoreCase)
                || !definitionMatches(trigger, found.Definition))
            .ToList();

        if (stale.Count == 0 && changed.Count == 0 && preludeSql is null)
            return;

        await using var transaction = await connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (preludeSql is not null)
                await ExecuteAuditDdlAsync(connection, transaction, preludeSql, cancellationToken)
                    .ConfigureAwait(false);

            foreach (var (name, (table, _)) in stale)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ExecuteWithSavepointAsync(
                    connection, transaction, dropSql(name, table), name, cancellationToken)
                    .ConfigureAwait(false);
            }

            foreach (var trigger in changed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sql = existing.TryGetValue(trigger.Name, out var installed)
                    ? dropSql(trigger.Name, installed.Table) + ";\n" + trigger.CreateSql
                    : trigger.CreateSql;
                await ExecuteWithSavepointAsync(
                    connection, transaction, sql, trigger.Name, cancellationToken)
                    .ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            try { await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception rollbackEx) when (rollbackEx is not OperationCanceledException)
            {
                LogWarning($"Audit trigger transaction rollback failed: {rollbackEx.Message}");
            }
            throw;
        }
    }

    private static async Task ExecuteWithSavepointAsync(
        DbConnection connection, DbTransaction transaction, string sql,
        string triggerName, CancellationToken cancellationToken)
    {
        await ExecuteAuditDdlAsync(connection, transaction, "SAVEPOINT shoutech_audit_ddl", cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await ExecuteAuditDdlAsync(connection, transaction, sql, cancellationToken)
                .ConfigureAwait(false);
            await ExecuteAuditDdlAsync(connection, transaction, "RELEASE shoutech_audit_ddl", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogWarning($"Audit trigger '{triggerName}' skipped: {ex.Message}");
            await ExecuteAuditDdlAsync(
                connection, transaction, "ROLLBACK TO shoutech_audit_ddl", cancellationToken)
                .ConfigureAwait(false);
            await ExecuteAuditDdlAsync(connection, transaction, "RELEASE shoutech_audit_ddl", cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task EnsurePostgresDeletionTriggersAsync(
        DbConnection connection, CancellationToken cancellationToken)
    {
        var columnsByTable = await GetColumnsByTableAsync(connection, null, cancellationToken)
            .ConfigureAwait(false);

        var expected = new Dictionary<string, ExpectedTrigger>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, columns) in columnsByTable)
        {
            if (table.Equals("deletion_audit_log", StringComparison.OrdinalIgnoreCase)
                || !SqlIdentifier.IsSafe(table))
                continue;
            var names = columns.Select(c => c.Name).ToList();
            var companyColumn = FindColumn(names, "company_id") ?? FindColumn(names, "companyid");
            var primaryKey = InferPrimaryKey(table, names);
            if (companyColumn is null || primaryKey is null)
                continue;

            var safeSuffix = table.Length > 36 ? table[..36] : table;
            if (FindColumn(names, "is_deleted") is { } softDeleteColumn)
            {
                var triggerName = "trg_audit_sd_" + safeSuffix;
                var booleanFlag = columns.Any(c =>
                    c.Name.Equals(softDeleteColumn, StringComparison.OrdinalIgnoreCase)
                    && c.Type.Equals("boolean", StringComparison.OrdinalIgnoreCase));
                var deletedCondition = booleanFlag
                    ? $"NEW.{Quote(softDeleteColumn)} IS TRUE"
                    : $"COALESCE(NEW.{Quote(softDeleteColumn)}, 0) <> 0";
                expected[triggerName] = new ExpectedTrigger(triggerName, table, $"""
                    CREATE TRIGGER {Quote(triggerName)}
                    AFTER UPDATE OF {Quote(softDeleteColumn)} ON public.{Quote(table)}
                    FOR EACH ROW
                    WHEN (OLD.{Quote(softDeleteColumn)} IS DISTINCT FROM NEW.{Quote(softDeleteColumn)}
                          AND {deletedCondition})
                    EXECUTE FUNCTION public.shoutech_audit_delete_row('{primaryKey}', '{companyColumn}')
                    """);
            }

            var hardDeleteName = "trg_audit_hd_" + safeSuffix;
            expected[hardDeleteName] = new ExpectedTrigger(hardDeleteName, table, $"""
                CREATE TRIGGER {Quote(hardDeleteName)}
                AFTER DELETE ON public.{Quote(table)}
                FOR EACH ROW
                EXECUTE FUNCTION public.shoutech_audit_delete_row('{primaryKey}', '{companyColumn}')
                """);
        }

        var existing = new Dictionary<string, (string Table, string Definition)>(
            StringComparer.OrdinalIgnoreCase);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT t.tgname, c.relname, pg_get_triggerdef(t.oid)
                FROM pg_trigger t
                JOIN pg_class c ON c.oid = t.tgrelid
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'public' AND NOT t.tgisinternal
                  AND (t.tgname LIKE 'trg_audit_sd_%' OR t.tgname LIKE 'trg_audit_hd_%')
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                existing[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2));
        }

        string? functionDefinition = null;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT pg_get_functiondef(p.oid)
                FROM pg_proc p
                JOIN pg_namespace n ON n.oid = p.pronamespace
                WHERE n.nspname = 'public' AND p.proname = 'shoutech_audit_delete_row'
                LIMIT 1
                """;
            functionDefinition = await command.ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false) as string;
        }
        var functionCurrent = functionDefinition is not null
            && functionDefinition.Contains("SOFT_DELETE_TRIGGER", StringComparison.Ordinal)
            && functionDefinition.Contains("HARD_DELETE_TRIGGER", StringComparison.Ordinal)
            && functionDefinition.Contains("deletion_audit_log", StringComparison.Ordinal);

        await ApplyTriggerChangesAsync(
            connection, expected, existing,
            definitionMatches: (trigger, definition) =>
            {
                var normalized = NormalizeDdl(definition).Replace("\"", string.Empty);
                var expectedNormalized = NormalizeDdl(trigger.CreateSql).Replace("\"", string.Empty);
                // pg_get_triggerdef renders the same trigger with
                // its own spacing/quoting; the load-bearing parts
                // are event, table and function arguments.
                return normalized.Contains(trigger.Name, StringComparison.OrdinalIgnoreCase)
                    && normalized.Contains(trigger.Table, StringComparison.OrdinalIgnoreCase)
                    && (trigger.Name.StartsWith("trg_audit_sd_", StringComparison.OrdinalIgnoreCase)
                        ? normalized.Contains("AFTER UPDATE", StringComparison.OrdinalIgnoreCase)
                        : normalized.Contains("AFTER DELETE", StringComparison.OrdinalIgnoreCase))
                    && normalized.Contains("shoutech_audit_delete_row", StringComparison.OrdinalIgnoreCase)
                    && expectedNormalized.Split('\'')
                        .Where((_, index) => index % 2 == 1)
                        .All(argument => normalized.Contains(
                            "'" + argument + "'", StringComparison.Ordinal));
            },
            dropSql: (name, table) =>
                $"DROP TRIGGER IF EXISTS {Quote(name)} ON public.{Quote(table)}",
            preludeSql: functionCurrent ? null : PostgresAuditFunctionSql,
            cancellationToken).ConfigureAwait(false);
    }

    private const string PostgresAuditFunctionSql = """
        CREATE OR REPLACE FUNCTION public.shoutech_audit_delete_row()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $audit$
        DECLARE
            row_data jsonb;
            company_value text;
            key_value text;
            actor_value text;
            action_value text;
            method_value text;
        BEGIN
            IF TG_OP = 'UPDATE' THEN
                row_data := to_jsonb(NEW);
                action_value := 'DELETE';
                method_value := 'SOFT_DELETE_TRIGGER';
                actor_value := COALESCE(row_data ->> 'deleted_by', 'database-trigger');
                INSERT INTO public.deletion_audit_log
                    (event_id, company_code, table_name, record_key, action_type, actor,
                     occurred_at, method, reason, record_snapshot)
                VALUES
                    (md5(random()::text || clock_timestamp()::text || txid_current()::text),
                     COALESCE(row_data ->> TG_ARGV[1], ''), TG_TABLE_NAME,
                     COALESCE(row_data ->> TG_ARGV[0], ''), action_value, actor_value,
                     clock_timestamp()::text, method_value,
                     'Captured by database trigger; caller did not provide a reason',
                     row_data::text);
                RETURN NEW;
            ELSE
                row_data := to_jsonb(OLD);
                INSERT INTO public.deletion_audit_log
                    (event_id, company_code, table_name, record_key, action_type, actor,
                     occurred_at, method, reason, record_snapshot)
                VALUES
                    (md5(random()::text || clock_timestamp()::text || txid_current()::text),
                     COALESCE(row_data ->> TG_ARGV[1], ''), TG_TABLE_NAME,
                     COALESCE(row_data ->> TG_ARGV[0], ''), 'DELETE', 'database-trigger',
                     clock_timestamp()::text, 'HARD_DELETE_TRIGGER',
                     'Captured by database trigger; caller did not provide a reason',
                     row_data::text);
                RETURN OLD;
            END IF;
        END;
        $audit$;
        """;

    private static async Task EnsureSqliteDeletionTriggersAsync(
        DbConnection connection, CancellationToken cancellationToken)
    {
        var columnsByTable = await GetColumnsByTableAsync(connection, null, cancellationToken)
            .ConfigureAwait(false);

        var expected = new Dictionary<string, ExpectedTrigger>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, columns) in columnsByTable)
        {
            if (table.Equals("deletion_audit_log", StringComparison.OrdinalIgnoreCase)
                || table.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)
                || !SqlIdentifier.IsSafe(table))
                continue;

            var names = columns.Select(c => c.Name).ToList();
            var companyColumn = FindColumn(names, "company_id") ?? FindColumn(names, "companyid");
            var primaryKey = InferPrimaryKey(table, names);
            if (companyColumn is null || primaryKey is null)
                continue;

            var deletedByColumn = FindColumn(names, "deleted_by");
            var snapshotNew = BuildSqliteSnapshot(names, "NEW");
            var snapshotOld = BuildSqliteSnapshot(names, "OLD");
            var companyNew = $"CAST(NEW.{Quote(companyColumn)} AS TEXT)";
            var companyOld = $"CAST(OLD.{Quote(companyColumn)} AS TEXT)";
            var keyNew = $"CAST(NEW.{Quote(primaryKey)} AS TEXT)";
            var keyOld = $"CAST(OLD.{Quote(primaryKey)} AS TEXT)";
            var actorNew = deletedByColumn is null
                ? "'database-trigger'"
                : $"COALESCE(CAST(NEW.{Quote(deletedByColumn)} AS TEXT), 'database-trigger')";
            var tableLiteral = table.Replace("'", "''", StringComparison.Ordinal);

            if (FindColumn(names, "is_deleted") is { } softDeleteColumn)
            {
                var triggerName = "trg_audit_soft_delete_" + table;
                expected[triggerName] = new ExpectedTrigger(triggerName, table, $"""
                    CREATE TRIGGER {Quote(triggerName)}
                    AFTER UPDATE OF {Quote(softDeleteColumn)} ON {Quote(table)}
                    WHEN COALESCE(OLD.{Quote(softDeleteColumn)}, 0) = 0
                         AND COALESCE(NEW.{Quote(softDeleteColumn)}, 0) <> 0
                    BEGIN
                        INSERT INTO deletion_audit_log
                            (event_id, company_code, table_name, record_key, action_type, actor,
                             occurred_at, method, reason, record_snapshot)
                        VALUES
                            (lower(hex(randomblob(16))), {companyNew}, '{tableLiteral}', {keyNew},
                             'DELETE', {actorNew}, strftime('%Y-%m-%dT%H:%M:%fZ','now'),
                             'SOFT_DELETE_TRIGGER',
                             'Captured by database trigger; caller did not provide a reason',
                             {snapshotNew});
                    END
                    """);
            }

            var hardDeleteName = "trg_audit_hard_delete_" + table;
            expected[hardDeleteName] = new ExpectedTrigger(hardDeleteName, table, $"""
                CREATE TRIGGER {Quote(hardDeleteName)}
                AFTER DELETE ON {Quote(table)}
                BEGIN
                    INSERT INTO deletion_audit_log
                        (event_id, company_code, table_name, record_key, action_type, actor,
                         occurred_at, method, reason, record_snapshot)
                    VALUES
                        (lower(hex(randomblob(16))), {companyOld}, '{tableLiteral}', {keyOld},
                         'DELETE', 'database-trigger', strftime('%Y-%m-%dT%H:%M:%fZ','now'),
                         'HARD_DELETE_TRIGGER',
                         'Captured by database trigger; caller did not provide a reason',
                         {snapshotOld});
                END
                """);
        }

        var existing = new Dictionary<string, (string Table, string Definition)>(
            StringComparer.OrdinalIgnoreCase);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT name, tbl_name, COALESCE(sql, '')
                FROM sqlite_master
                WHERE type = 'trigger'
                  AND (name LIKE 'trg_audit_soft_delete_%'
                       OR name LIKE 'trg_audit_hard_delete_%')
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                existing[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2));
        }

        await ApplyTriggerChangesAsync(
            connection, expected, existing,
            definitionMatches: (trigger, definition) =>
                string.Equals(
                    NormalizeDdl(definition),
                    NormalizeDdl(trigger.CreateSql),
                    StringComparison.OrdinalIgnoreCase),
            dropSql: (name, _) => $"DROP TRIGGER IF EXISTS {Quote(name)}",
            preludeSql: null,
            cancellationToken).ConfigureAwait(false);
    }

    private static string BuildSqliteSnapshot(IReadOnlyList<string> columns, string rowAlias)
    {
        // Keep each json_object call below SQLite's function-argument limit even for
        // wide inventory/item tables, then merge chunks into one JSON snapshot.
        var objects = columns.Chunk(20).Select(chunk =>
        {
            var pairs = chunk.SelectMany(column => new[]
            {
                "'" + column.Replace("'", "''", StringComparison.Ordinal) + "'",
                $"{rowAlias}.{Quote(column)}"
            });
            return "json_object(" + string.Join(", ", pairs) + ")";
        }).ToList();

        return objects.Aggregate((left, right) => $"json_patch({left}, {right})");
    }

    private static async Task ExecuteAuditDdlAsync(
        DbConnection connection, DbTransaction transaction, string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAuditEventAsync(
        DbConnection connection, DbTransaction transaction, RecycleBinItem item, string action, string actor,
        string details, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO deletion_audit_log " +
            "(event_id, company_code, table_name, record_key, action_type, actor, occurred_at, method, reason, record_snapshot) " +
            "VALUES (@eventId, @company, @table, @recordKey, @action, @actor, @occurredAt, @method, @reason, @snapshot)";
        AddParameter(command, "@eventId", Guid.NewGuid().ToString("D"));
        AddParameter(command, "@company", item.CompanyCode);
        AddParameter(command, "@table", item.TableName);
        AddParameter(command, "@recordKey", item.PrimaryKeyValue);
        AddParameter(command, "@action", action);
        AddParameter(command, "@actor", string.IsNullOrWhiteSpace(actor) ? "unknown" : actor);
        AddParameter(command, "@occurredAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        AddParameter(command, "@method", action);
        AddParameter(command, "@reason", details);
        AddParameter(command, "@snapshot", JsonSerializer.Serialize(new
        {
            item.DatasetKey, item.DisplayLabel, item.DeletedAt, item.DeletedBy
        }));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

   
    // ------------------------------------------------------------------
    // Documents + journals route to DocBinSvc (posting semantics).
    // ------------------------------------------------------------------
    private static bool IsRoutedTable(string tableName)
        => tableName.Equals("sales_documents", StringComparison.OrdinalIgnoreCase)
           || tableName.Equals("purchase_documents", StringComparison.OrdinalIgnoreCase)
           || tableName.Equals("journal_entries", StringComparison.OrdinalIgnoreCase);

    private static RecycleBinMutationResult RouteMutation(RecycleBinItem item, bool purge)
    {
        var actor = AppState.CurrentUser?.Username ?? Environment.UserName;
        try
        {
            if (item.TableName.Equals("journal_entries", StringComparison.OrdinalIgnoreCase))
            {
                var entryId = Guid.Parse(item.PrimaryKeyValue);
                if (purge) DocBinSvc.PurgeJournal(entryId, actor);
                else DocBinSvc.RestoreJournal(entryId, actor);
            }
            else
            {
                var docId = long.Parse(item.PrimaryKeyValue, CultureInfo.InvariantCulture);
                var isSalesSide = item.TableName.Equals("sales_documents", StringComparison.OrdinalIgnoreCase);
                if (ParseKindCode(item.DocKindCode) is { } kind)
                {
                    if (purge) DocBinSvc.PurgeDocument(docId, kind, actor);
                    else DocBinSvc.RestoreDocument(docId, kind, actor);
                }
                else if (!string.IsNullOrWhiteSpace(item.DocKindCode))
                {
                    // Chain kinds (SO/PO/RFQ/SQ/DLV/RCV/RCR) share the
                    // tables and effect stores under their own codes.
                    if (purge) DocBinSvc.PurgeChainDocument(isSalesSide, docId, item.DocKindCode, actor);
                    else DocBinSvc.RestoreChainDocument(isSalesSide, docId, item.DocKindCode, actor);
                }
                else
                {
                    throw new AppError(ErrorCodes.BinItemNotFound,
                        "The binned document's kind is unknown.");
                }
            }
            LogOperation(purge ? "Purge" : "Restore",
                $"table={item.TableName} pk={item.PrimaryKeyValue} label={item.DisplayLabel} company={item.CompanyCode} (DocBinSvc)");
            return new RecycleBinMutationResult { Item = item, Succeeded = true };
        }
        catch (AppError ex)
        {
            AppHost.Errors.Report(ex.Code, ex, "RecycleBinSvc.RouteMutation");
            var info = AppHost.Errors.Resolve(ex.Code, ex.Args.ToArray());
            return Failed(item, $"{info.Message} (Error {info.Code})");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogError($"Routed {(purge ? "purge" : "restore")} failed | table={item.TableName} | pk={item.PrimaryKeyValue} | {ex.Message}", ex);
            return Failed(item, ex.Message);
        }
    }

    private static InvDocKind? ParseKindCode(string? code) => code?.Trim().ToUpperInvariant() switch
    {
        "SAL" => InvDocKind.SalesInvoice,
        "SRT" => InvDocKind.SalesReturn,
        "POS" => InvDocKind.PosSale,
        "PUR" => InvDocKind.PurchaseInvoice,
        "PRT" => InvDocKind.PurchaseReturn,
        "ENT" => InvDocKind.StockIn,
        "EXT" => InvDocKind.StockOut,
        "TRN" => InvDocKind.StockTransfer,
        "OPN" => InvDocKind.OpeningStock,
        "CNT" => InvDocKind.InventoryCount,
        "QUO" => InvDocKind.Quotation,
        _ => null
    };

    /// <summary>Maps raw constraint failures on the card path to the
    /// cataloged bin errors (restore unique conflict / purge still
    /// referenced) instead of leaking database text to the user.</summary>
    private static string FriendlyFailure(Exception ex, bool restore)
    {
        var message = ex.Message ?? string.Empty;
        if (restore && (message.Contains("UNIQUE constraint", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("violates unique", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)))
        {
            var info = AppHost.Errors.Resolve(ErrorCodes.BinRestoreConflict);
            return $"{info.Message} (Error {info.Code})";
        }
        if (!restore && (message.Contains("FOREIGN KEY constraint", StringComparison.OrdinalIgnoreCase)
                         || message.Contains("violates foreign key", StringComparison.OrdinalIgnoreCase)))
        {
            var info = AppHost.Errors.Resolve(ErrorCodes.BinPurgeStillReferenced);
            return $"{info.Message} (Error {info.Code})";
        }
        return message;
    }

    private static void ValidateCatalogItem(RecycleBinItem item)
		{
			if (!SqlIdentifier.IsSafe(item.TableName) || !SqlIdentifier.IsSafe(item.PrimaryKeyColumn))
				throw new InvalidOperationException("Invalid identifier in recycle bin item.");

			var definition = Catalog.FirstOrDefault(entry =>
				entry.TableName.Equals(item.TableName, StringComparison.OrdinalIgnoreCase));
			if (definition is null)
				throw new InvalidOperationException("This table is not approved for recycle-bin operations.");

			if (!definition.PrimaryKeyCandidates.Any(candidate =>
					candidate.Equals(item.PrimaryKeyColumn, StringComparison.OrdinalIgnoreCase)))
				throw new InvalidOperationException("The selected primary key is not approved for this recycle-bin table.");
		}

		private static string? InferPrimaryKey(string tableName, IReadOnlyList<string> columns)
		{
			var singular = tableName.EndsWith("ies", StringComparison.OrdinalIgnoreCase)
				? tableName[..^3] + "y"
				: tableName.EndsWith("s", StringComparison.OrdinalIgnoreCase) ? tableName[..^1] : tableName;
			foreach (var candidate in new[] { singular + "_id", tableName.TrimEnd('_') + "_id", "id", "doc_id", "voucher_id" })
			{
				var found = FindColumn(columns, candidate);
				if (found is not null)
					return found;
			}
			return columns.FirstOrDefault(column => column.EndsWith("_id", StringComparison.OrdinalIgnoreCase));
		}

		private static string HumanizeTableName(string tableName)
			=> CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Regex.Replace(tableName, "_+", " ").Trim());

		private static string ResolveExistingColumn(IReadOnlyList<string> columns, string requested)
		{
			var match = FindColumn(columns, requested);
			if (match is null)
				throw new InvalidOperationException($"Column '{requested}' was not found.");
			return match;
		}

		private static string? FindColumn(IReadOnlyList<string> columns, string name)
			=> columns.FirstOrDefault(column => column.Equals(name, StringComparison.OrdinalIgnoreCase));

		private static RecycleBinMutationResult Failed(RecycleBinItem item, string message)
			=> new() { Item = item, Succeeded = false, ErrorMessage = message };

		private static object CoercePrimaryKey(string value)
		{
			if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var int64))
				return int64;
			if (Guid.TryParse(value, out var guid))
				return guid.ToString("D", CultureInfo.InvariantCulture);
			return value;
		}

		private static string? ReadString(DbDataReader reader, int ordinal)
		{
			if (reader.IsDBNull(ordinal))
				return null;
			return Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
		}

		private static void AddParameter(DbCommand command, string name, object value)
		{
			var parameter = command.CreateParameter();
			parameter.ParameterName = name;
			parameter.Value = value ?? DBNull.Value;
			command.Parameters.Add(parameter);
		}

		// ==== Fix required to resolve CS8604 ====
		// Was: private static string Quote(string identifier)
		// Became: private static string Quote(string? identifier) with an explicit null check.
		// Phase 4: quoting/validation centralized in the shared SqlIdentifier helper.
		private static string Quote(string? identifier)
			=> SqlIdentifier.Quote(identifier);

		private static DbConnection CreateConnection()
		{
			var connectionString = DatabaseRuntime.GetConnectionString()
				?? throw new InvalidOperationException("Database connection is not configured.");
			if (DatabaseRuntime.IsPostgreSql())
				return new GuardedPgConnection(connectionString);
			return new SqliteConnection(connectionString);
		}

		private static async Task<HashSet<string>> GetTableNamesAsync(
			DbConnection connection,
			CancellationToken cancellationToken)
		{
			var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			await using var command = connection.CreateCommand();
			command.CommandText = DatabaseRuntime.IsPostgreSql()
				? "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'"
				: "SELECT name FROM sqlite_master WHERE type = 'table'";

			await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
				names.Add(reader.GetString(0));
			return names;
		}

		private static async Task<bool> IsBooleanColumnAsync(
			DbConnection connection, string tableName, string columnName, CancellationToken cancellationToken)
		{
			if (!SqlIdentifier.IsSafe(tableName) || !SqlIdentifier.IsSafe(columnName))
				throw new ArgumentException("Unsafe schema identifier.");

			await using var command = connection.CreateCommand();
			if (DatabaseRuntime.IsPostgreSql())
			{
				command.CommandText = """
					SELECT data_type = 'boolean'
					FROM information_schema.columns
					WHERE table_schema = 'public' AND table_name = @tableName AND column_name = @columnName
					LIMIT 1;
					""";
				AddParameter(command, "@tableName", tableName);
				AddParameter(command, "@columnName", columnName);
				var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
				return result is bool isBoolean && isBoolean;
			}

			command.CommandText = $"PRAGMA table_info({Quote(tableName)})";
			await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				if (!string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
					continue;
				var declaredType = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
				return declaredType.Contains("BOOL", StringComparison.OrdinalIgnoreCase);
			}
			return false;
		}

		private static async Task<IReadOnlyList<string>> GetColumnNamesAsync(
			DbConnection connection,
			string tableName,
			CancellationToken cancellationToken)
		{
			if (!SqlIdentifier.IsSafe(tableName))
				throw new ArgumentException($"Unsafe table name: '{tableName}'.", nameof(tableName));

			var columns = new List<string>();
			await using var command = connection.CreateCommand();
			if (DatabaseRuntime.IsPostgreSql())
			{
				command.CommandText =
					"SELECT column_name FROM information_schema.columns " +
					"WHERE table_schema = 'public' AND table_name = @tableName";
				AddParameter(command, "@tableName", tableName);
			}
			else
			{
				command.CommandText = $"PRAGMA table_info({Quote(tableName)})";
			}

			await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				columns.Add(DatabaseRuntime.IsPostgreSql()
					? reader.GetString(0)
					: reader.GetString(1));
			}

			return columns;
		}

		private static async Task<object?> FindCompanyIdAsync(
			DbConnection connection,
			string companyCode,
			CancellationToken cancellationToken)
		{
			// Canonical companies schema on both providers is
			// company_id/company_code. The former fallback probe
			// (id/code) referenced columns that do not exist and
			// swallowed its failure; a real lookup failure must
			// surface to the caller's error reporting instead.
			await using var command = connection.CreateCommand();
			command.CommandText =
				"SELECT company_id FROM companies WHERE company_code = @code LIMIT 1";
			AddParameter(command, "@code", companyCode);
			var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
			return scalar is null or DBNull ? null : scalar;
		}

		private static void LogOperation(string action, string message)
		{
			try { AppServiceHost.Logging.LogOperation(LogClass, action, message); }
			catch (Exception exL941)
			{
				AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL941, "RecycleBinSvc.LogOperation");
			}
		}

		private static void LogWarning(string message)
		{
			try { AppServiceHost.Logging.LogWarning(LogClass, message); }
			catch (Exception exL947)
			{
				AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL947, "RecycleBinSvc.LogWarning");
			}
		}

		private static void LogError(string message, Exception exception)
		{
			try { AppServiceHost.Logging.LogError(LogClass, message, exception); }
			catch (Exception exL953)
			{
				AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL953, "RecycleBinSvc.LogError");
			}
		}
}