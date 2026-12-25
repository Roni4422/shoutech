#nullable enable

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using Microsoft.Data.Sqlite;
using Npgsql;

using ShouTech.Domain;
namespace ShouTech.App.Services;

public static class MatGroupRepo
{
    public sealed record MatGroupRec(long Id, string Code, string Name, string NameEn, string? ParentCode, string Status);

    public sealed record MatGroupMember(long GroupId, long ItemId);

    /// <summary>One items group as the groups window edits it:
    /// only the columns that window shows, never the class-card
    /// payload (specs/image) the full group record carries.</summary>
    public sealed record WindowGroup(
        long Id, string Code, string Name, string NameEn,
        string? ParentCode, string? Warehouse, string Notes, string Status);

    /// <summary>One item as the groups window lists it. The
    /// window needs id/code/name/status only; loading every item
    /// through the full 160-column item mapper made opening the
    /// window fail on any unrelated item column (owner defect
    /// 2026-12-25: error window instead of Items Groups).</summary>
    public sealed record ItemChoice(long Id, string Code, string Name, string Status);

    /// <summary>Items groups for MatGroupWin, schema-adaptive:
    /// a company database that has not applied a later column
    /// migration yet (kind/warehouse/notes/status) still opens
    /// the window with defaults instead of an error dialog —
    /// the same retained-database drift that produced
    /// 'no such column: company_name_ar' in the owner log.</summary>
    public static List<WindowGroup> LoadWindowGroups()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        string Col(string name, string fallback) =>
            ColumnExists(connection, "item_groups", name) ? name : fallback;
        var kindFilter = ColumnExists(connection, "item_groups", "kind")
            ? "AND kind = 'itemsGroup'" : string.Empty;
        // CAST form (as LoadItemChoices): correct whether the
        // flag column is INTEGER (SQLite / item_groups on PG)
        // or BOOLEAN, so no provider literal can mismatch.
        var deletedFilter = ColumnExists(connection, "item_groups", "is_deleted")
            ? "AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))"
            : string.Empty;
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT group_id, group_code, group_name,
                   {Col("group_name_en", "''")},
                   {Col("parent_code", "NULL")},
                   {Col("warehouse", "NULL")},
                   {Col("notes", "''")},
                   {Col("status", "'Active'")}
            FROM item_groups
            WHERE company_id = @company
              {kindFilter}
              {deletedFilter}
            ORDER BY group_code;
            """;
        Add(command, "@company", company);
        var result = new List<WindowGroup>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new WindowGroup(
                SafeLong(reader.GetValue(0)),
                Text(reader, 1), Text(reader, 2), Text(reader, 3),
                reader.IsDBNull(4) ? null : reader.GetValue(4)?.ToString(),
                reader.IsDBNull(5) ? null : reader.GetValue(5)?.ToString(),
                Text(reader, 6),
                reader.IsDBNull(7) ? "Active" : Text(reader, 7)));
        }
        return result;
    }

    /// <summary>Items for MatGroupWin's membership table:
    /// id/code/name/status only, name column adaptive
    /// (name, or name_ar on a pre-rename database).</summary>
    public static List<ItemChoice> LoadItemChoices()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        var nameColumn = ColumnExists(connection, "items", "name") ? "name"
            : ColumnExists(connection, "items", "name_ar") ? "name_ar" : "code";
        var statusColumn = ColumnExists(connection, "items", "status")
            ? "status" : "'Active'";
        var deletedFilter = ColumnExists(connection, "items", "is_deleted")
            ? "AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))"
            : string.Empty;
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT item_id, code, {nameColumn}, {statusColumn}
            FROM items
            WHERE company_id = @company
              {deletedFilter}
            ORDER BY code;
            """;
        Add(command, "@company", company);
        var result = new List<ItemChoice>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(new ItemChoice(
                SafeLong(reader.GetValue(0)),
                Text(reader, 1), Text(reader, 2), Text(reader, 3)));
        return result;
    }

    private static string Text(DbDataReader reader, int index) =>
        reader.IsDBNull(index) ? string.Empty
            : reader.GetValue(index)?.ToString() ?? string.Empty;

    private static long SafeLong(object? value) =>
        value is null or DBNull ? 0L
        : long.TryParse(Convert.ToString(value,
              System.Globalization.CultureInfo.InvariantCulture),
              System.Globalization.NumberStyles.Integer,
              System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? parsed : 0L;

    private static bool TableExists(DbConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = @name"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name";
        Add(command, "@name", table);
        return SafeLong(command.ExecuteScalar()) > 0;
    }

    private static bool ColumnExists(DbConnection connection, string table, string column)
    {
        if (!TableExists(connection, table))
            return false;
        using var command = connection.CreateCommand();
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = @table AND column_name = @column"
            : "SELECT COUNT(*) FROM pragma_table_info(@table) WHERE name = @column";
        Add(command, "@table", table);
        Add(command, "@column", column);
        return SafeLong(command.ExecuteScalar()) > 0;
    }

    /// <summary>Membership reads never block a window opening:
    /// a database missing item_group_items (migration 018 not
    /// applied yet) reads as no memberships, catalog-logged,
    /// instead of an error dialog over a window that never
    /// opened. Writes still fail loudly in SaveMembers.</summary>
    private static bool MembershipTableReady(DbConnection connection, string operation)
    {
        if (TableExists(connection, "item_group_items"))
            return true;
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed,
            new InvalidOperationException(
                "item_group_items table is missing; apply the provider migrations under dba/mig."),
            operation);
        return false;
    }

    /// <summary>
    /// All items groups of the current company. This is the
    /// method MatDirWin's group loading always expected — it did
    /// not exist, so the directory's Groups mode silently rendered
    /// nothing (the call went through reflection and found no
    /// method). The item directory tree consumes it directly.
    /// </summary>
    public static List<MatGroupRec> LoadAll()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        var kindFilter = ColumnExists(connection, "item_groups", "kind")
            ? "AND kind = 'itemsGroup'" : string.Empty;
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT group_id, group_code, group_name, group_name_en, parent_code, status
            FROM item_groups
            WHERE company_id = @company
              {kindFilter}
              AND COALESCE(is_deleted, 0) = 0
            ORDER BY group_code;
            """;
        Add(command, "@company", company);

        var result = new List<MatGroupRec>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new MatGroupRec(
                Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture),
                reader.GetValue(1)?.ToString() ?? "",
                reader.GetValue(2)?.ToString() ?? "",
                reader.GetValue(3)?.ToString() ?? "",
                reader.IsDBNull(4) ? null : reader.GetValue(4)?.ToString(),
                reader.GetValue(5)?.ToString() ?? "Active"));
        }
        return result;
    }

    /// <summary>Every (group, item) membership pair of the
    /// current company — the tree's child linkage.</summary>
    public static List<MatGroupMember> LoadMembership()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        if (!MembershipTableReady(connection, "MatGroupRepo.LoadMembership"))
            return new List<MatGroupMember>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT group_id, item_id
            FROM item_group_items
            WHERE company_id = @company
            ORDER BY group_id, item_id;
            """;
        Add(command, "@company", company);

        var result = new List<MatGroupMember>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new MatGroupMember(
                Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture)));
        }
        return result;
    }

    /// <summary>Member item ids keyed by items-group CODE
    /// (kind='itemsGroup' only, never classes). Report group
    /// filters must match membership as well as the item's
    /// single group_code: a item assigned in the items-groups
    /// window lives in item_group_items and may carry a
    /// different (or no) group_code, so filtering on group_code
    /// alone silently hid it from its own group.</summary>
    public static Dictionary<string, HashSet<long>> LoadMemberIdsByCode()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        if (!MembershipTableReady(connection, "MatGroupRepo.LoadMemberIdsByCode"))
            return new Dictionary<string, HashSet<long>>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT g.group_code, gi.item_id
            FROM item_group_items gi
            INNER JOIN item_groups g
              ON g.company_id = gi.company_id AND g.group_id = gi.group_id
             AND g.kind = 'itemsGroup' AND COALESCE(g.is_deleted, 0) = 0
            WHERE gi.company_id = @company
            ORDER BY g.group_code, gi.item_id;
            """;
        Add(command, "@company", company);

        var result = new Dictionary<string, HashSet<long>>(StringComparer.OrdinalIgnoreCase);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var code = reader.GetValue(0)?.ToString() ?? "";
            if (!result.TryGetValue(code, out var ids))
                result[code] = ids = new HashSet<long>();
            ids.Add(Convert.ToInt64(reader.GetValue(1),
                System.Globalization.CultureInfo.InvariantCulture));
        }
        return result;
    }

    public static HashSet<long> LoadMemberIds(long groupId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(groupId);

        var company = RequireCompany();
        using var connection = OpenConnection();
        if (!MembershipTableReady(connection, "MatGroupRepo.LoadMemberIds"))
            return new HashSet<long>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT item_id
            FROM item_group_items
            WHERE company_id = @company
              AND group_id = @groupId
            ORDER BY item_id;
            """;
        Add(command, "@company", company);
        Add(command, "@groupId", groupId);

        var result = new HashSet<long>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));

        return result;
    }

    public static void SaveMembers(long groupId, IEnumerable<long> itemIds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(groupId);

        ArgumentNullException.ThrowIfNull(itemIds);

        var company = RequireCompany();
        var ids = itemIds.Where(id => id > 0).Distinct().OrderBy(id => id).ToArray();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        try
        {
            using (var groupCheck = connection.CreateCommand())
            {
                groupCheck.Transaction = transaction;
                groupCheck.CommandText = """
                    SELECT COUNT(*)
                    FROM item_groups
                    WHERE company_id = @company
                      AND group_id = @groupId
                      AND COALESCE(is_deleted, 0) = 0;
                    """;
                Add(groupCheck, "@company", company);
                Add(groupCheck, "@groupId", groupId);
                if (Convert.ToInt32(groupCheck.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("The selected items group is no longer available.");
            }

            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM item_group_items
                    WHERE company_id = @company
                      AND group_id = @groupId;
                    """;
                Add(delete, "@company", company);
                Add(delete, "@groupId", groupId);
                delete.ExecuteNonQuery();
            }

            foreach (var itemId in ids)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                var activeItemPredicate = DatabaseRuntime.IsPostgreSql()
                    ? "is_deleted = FALSE"
                    : "COALESCE(is_deleted, 0) = 0";
                insert.CommandText = $"""
                    INSERT INTO item_group_items
                        (company_id, group_id, item_id, created_at, created_by)
                    SELECT @company, @groupId, item_id, @createdAt, @createdBy
                    FROM items
                    WHERE company_id = @company
                      AND item_id = @itemId
                      AND {activeItemPredicate};
                    """;
                Add(insert, "@company", company);
                Add(insert, "@groupId", groupId);
                Add(insert, "@itemId", itemId);
                Add(insert, "@createdAt", DatabaseRuntime.IsPostgreSql()
                    ? AppClock.UtcNowOffset
                    : AppClock.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                Add(insert, "@createdBy", AppState.CurrentUser?.Username ?? string.Empty);

                if (insert.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException($"Item {itemId} is not available in the selected company.");
            }

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (Exception exL114) {
                AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL114, "MatGroupRepo.SaveMembers"); }
            throw;
        }
    }

    /// <summary>
    /// Central itemsGroup default-warehouse policy, invoked by invoice
    /// line entry (purchase and sales) instead of each window reading
    /// group tables itself. The item's primary group
    /// (items.group_code, kept in sync by MatCard) wins; otherwise
    /// the lowest-coded active group the item belongs to that
    /// defines a warehouse. Only a warehouse that still exists and is
    /// not deleted is returned; null means "keep the document
    /// warehouse". Inactive groups never supply defaults.
    /// </summary>
    public static string? DefaultWarehouseCodeFor(long itemId)
    {
        if (itemId <= 0)
            return null;
        try
        {
            var company = RequireCompany();
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT g.warehouse
                FROM item_group_items gi
                INNER JOIN item_groups g
                    ON g.company_id = gi.company_id
                   AND g.group_id = gi.group_id
                   AND g.kind = 'itemsGroup'
                   AND COALESCE(g.is_deleted, 0) = 0
                   AND g.status = 'Active'
                INNER JOIN items m
                    ON m.company_id = gi.company_id
                   AND m.item_id = gi.item_id
                WHERE gi.company_id = @company
                  AND gi.item_id = @itemId
                  AND g.warehouse IS NOT NULL
                  AND TRIM(g.warehouse) <> ''
                  AND EXISTS (
                      SELECT 1 FROM warehouses w
                      WHERE w.company_id = gi.company_id
                        AND COALESCE(w.is_deleted, 0) = 0
                        AND (CAST(w.warehouse_code AS TEXT) = TRIM(g.warehouse)
                             OR w.warehouse_name_ar = TRIM(g.warehouse)
                             OR w.warehouse_name_en = TRIM(g.warehouse)))
                ORDER BY CASE WHEN g.group_code = m.group_code THEN 0 ELSE 1 END,
                         g.group_code
                LIMIT 1;
                """;
            Add(command, "@company", company);
            Add(command, "@itemId", itemId);
            var value = command.ExecuteScalar()?.ToString()?.Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex,
                "MatGroupRepo.DefaultWarehouseCodeFor");
            return null;
        }
    }

    private static string RequireCompany()
    {
        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new InvalidOperationException("Select a company before managing items groups.");
        return company;
    }

    private static DbConnection OpenConnection()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("The active company database connection is not configured.");

        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
