#nullable enable

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Npgsql;

using ShouTech.Domain;
namespace ShouTech.App.Services;

public sealed class MaterialClassRecord
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ParentId { get; set; }
    public string? ParentCode { get; set; }
    public int Level { get; set; } = 1;
    public bool IsActive { get; set; } = true;
}

public static class MaterialClassRepo
{
    public static List<MaterialClassRecord> LoadAll()
    {
        var companyCode = RequireCompanyCode();
        using var connection = OpenConnection();
        var companyId = ResolveCompanyId(connection, companyCode);

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                class.class_id,
                class.class_code,
                class.name,
                class.parent_class_id,
                parent.class_code AS parent_code,
                class.class_level,
                class.is_active
            FROM material_classes class
            LEFT JOIN material_classes parent
                ON parent.class_id = class.parent_class_id
               AND parent.company_id = class.company_id
               AND parent.is_deleted = 0
            WHERE class.company_id = @companyId
              AND class.is_deleted = 0
            ORDER BY class.class_level, class.class_code;
            """;
        Add(command, "@companyId", companyId);

        var records = new List<MaterialClassRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            records.Add(new MaterialClassRecord
            {
                Id = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                Code = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                Name = reader.IsDBNull(2) ? string.Empty : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                ParentId = reader.IsDBNull(3) ? null : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture),
                ParentCode = reader.IsDBNull(4) ? null : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture),
                Level = reader.IsDBNull(5) ? 1 : Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
                IsActive = !reader.IsDBNull(6) && Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture) != 0
            });
        }

        return records;
    }

    public static MaterialClassRecord Save(MaterialClassRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var code = record.Code.Trim();
        var name = record.Name.Trim();
        var parentId = string.IsNullOrWhiteSpace(record.ParentId) ? null : record.ParentId.Trim();
        var existingId = string.IsNullOrWhiteSpace(record.Id) ? null : record.Id.Trim();

        if (code.Length == 0)
            throw new ArgumentException("A class code is required.", nameof(record));
        if (code.Length > 64)
            throw new ArgumentException("The class code cannot exceed 64 characters.", nameof(record));
        if (name.Length == 0)
            throw new ArgumentException("A class name is required.", nameof(record));

        var companyCode = RequireCompanyCode();
        using var connection = OpenConnection();
        var companyId = ResolveCompanyId(connection, companyCode);
        using var transaction = connection.BeginTransaction();

        try
        {
            var id = existingId ?? Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            if (string.Equals(parentId, id, StringComparison.Ordinal))
                throw new InvalidOperationException("A class cannot be its own parent.");

            var level = 1;
            if (parentId is not null)
            {
                level = GetParentLevel(connection, transaction, companyId, parentId) + 1;
                EnsureNoParentCycle(connection, transaction, companyId, id, parentId);
            }

            using (var duplicateCheck = connection.CreateCommand())
            {
                duplicateCheck.Transaction = transaction;
                duplicateCheck.CommandText = """
                    SELECT COUNT(*)
                    FROM material_classes
                    WHERE company_id = @companyId
                      AND LOWER(class_code) = LOWER(@code)
                      AND is_deleted = 0
                      AND (@classId IS NULL OR class_id <> @classId);
                    """;
                Add(duplicateCheck, "@companyId", companyId);
                Add(duplicateCheck, "@code", code);
                Add(duplicateCheck, "@classId", existingId);
                if (Convert.ToInt32(duplicateCheck.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException("The class code is already used in this company.");
            }

            if (existingId is null)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO material_classes
                        (class_id, company_id, parent_class_id, class_code,
                         name, class_level, is_active,
                         is_deleted, created_at, created_by)
                    VALUES
                        (@classId, @companyId, @parentId, @code,
                         @name, @level, @isActive,
                         0, CURRENT_TIMESTAMP, @userId);
                    """;
                Add(insert, "@classId", id);
                Add(insert, "@companyId", companyId);
                Add(insert, "@parentId", parentId);
                Add(insert, "@code", code);
                Add(insert, "@name", name);
                Add(insert, "@level", level);
                Add(insert, "@isActive", record.IsActive ? 1 : 0);
                Add(insert, "@userId", AppState.CurrentUser?.Username ?? string.Empty);
                insert.ExecuteNonQuery();
            }
            else
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE material_classes
                    SET parent_class_id = @parentId,
                        class_code = @code,
                        name = @name,
                        class_level = @level,
                        is_active = @isActive,
                        modified_at = CURRENT_TIMESTAMP,
                        modified_by = @userId
                    WHERE class_id = @classId
                      AND company_id = @companyId
                      AND is_deleted = 0;
                    """;
                Add(update, "@parentId", parentId);
                Add(update, "@code", code);
                Add(update, "@name", name);
                Add(update, "@level", level);
                Add(update, "@isActive", record.IsActive ? 1 : 0);
                Add(update, "@userId", AppState.CurrentUser?.Username ?? string.Empty);
                Add(update, "@classId", id);
                Add(update, "@companyId", companyId);

                if (update.ExecuteNonQuery() != 1)
                    throw new KeyNotFoundException("The selected product class no longer exists.");

                RecalculateDescendantLevels(connection, transaction, companyId, id, level);
            }

            transaction.Commit();
            return new MaterialClassRecord
            {
                Id = id,
                Code = code,
                Name = name,
                ParentId = parentId,
                Level = level,
                IsActive = record.IsActive
            };
        }
        catch
        {
            try { transaction.Rollback(); } catch (Exception exL201) {
                AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL201, "MaterialClassRepo.Save"); }
            throw;
        }
    }

    public static void SoftDelete(string classId)
    {
        if (string.IsNullOrWhiteSpace(classId))
            throw new ArgumentException("A class must be selected.", nameof(classId));

        var companyCode = RequireCompanyCode();
        using var connection = OpenConnection();
        var companyId = ResolveCompanyId(connection, companyCode);
        using var transaction = connection.BeginTransaction();

        try
        {
            string code;
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    SELECT class_code
                    FROM material_classes
                    WHERE class_id = @classId
                      AND company_id = @companyId
                      AND is_deleted = 0;
                    """;
                Add(cmd, "@classId", classId);
                Add(cmd, "@companyId", companyId);
                code = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)
                    ?? throw new KeyNotFoundException("The selected product class no longer exists.");
            }

            using (var childCheck = connection.CreateCommand())
            {
                childCheck.Transaction = transaction;
                childCheck.CommandText = """
                    SELECT COUNT(*)
                    FROM material_classes
                    WHERE company_id = @companyId
                      AND parent_class_id = @classId
                      AND is_deleted = 0;
                    """;
                Add(childCheck, "@companyId", companyId);
                Add(childCheck, "@classId", classId);
                if (Convert.ToInt32(childCheck.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException("Move or delete the child classes before deleting this class.");
            }

            var activeMaterialPredicate = DatabaseRuntime.IsPostgreSql()
                ? "is_deleted = FALSE"
                : "COALESCE(is_deleted, 0) = 0";
            using (var materialCheck = connection.CreateCommand())
            {
                materialCheck.Transaction = transaction;
                materialCheck.CommandText = $"""
                    SELECT COUNT(*)
                    FROM materials
                    WHERE company_id = @companyCode
                      AND (class_code = @classId OR class_code = @classCode)
                      AND {activeMaterialPredicate};
                    """;
                Add(materialCheck, "@companyCode", companyCode);
                Add(materialCheck, "@classId", classId);
                Add(materialCheck, "@classCode", code);
                if (Convert.ToInt32(materialCheck.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException("Reassign the materials using this class before deleting it.");
            }

            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    UPDATE material_classes
                    SET is_deleted = 1,
                        is_active = 0,
                        deleted_at = CURRENT_TIMESTAMP,
                        deleted_by = @userId
                    WHERE class_id = @classId
                      AND company_id = @companyId
                      AND is_deleted = 0;
                    """;
                Add(delete, "@userId", AppState.CurrentUser?.Username ?? string.Empty);
                Add(delete, "@classId", classId);
                Add(delete, "@companyId", companyId);
                if (delete.ExecuteNonQuery() != 1)
                    throw new KeyNotFoundException("The selected product class no longer exists.");
            }

            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (Exception exL295) {
                AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL295, "MaterialClassRepo.SoftDelete"); }
            throw;
        }
    }

    private static int GetParentLevel(DbConnection connection, DbTransaction transaction, object companyId, string parentId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT class_level
            FROM material_classes
            WHERE class_id = @parentId
              AND company_id = @companyId
              AND is_deleted = 0;
            """;
        Add(command, "@parentId", parentId);
        Add(command, "@companyId", companyId);
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
            throw new InvalidOperationException("Select an active parent class from this company.");
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static void EnsureNoParentCycle(
        DbConnection connection,
        DbTransaction transaction,
        object companyId,
        string classId,
        string parentId)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = parentId;

        while (!string.IsNullOrWhiteSpace(cursor))
        {
            if (string.Equals(cursor, classId, StringComparison.Ordinal))
                throw new InvalidOperationException("A class cannot be moved below one of its own descendants.");
            if (!visited.Add(cursor))
                throw new InvalidOperationException("The existing class hierarchy contains a cycle.");

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT parent_class_id
                FROM material_classes
                WHERE class_id = @classId
                  AND company_id = @companyId
                  AND is_deleted = 0;
                """;
            Add(command, "@classId", cursor);
            Add(command, "@companyId", companyId);
            var value = command.ExecuteScalar();
            cursor = value is null or DBNull
                ? null
                : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }

    private static void RecalculateDescendantLevels(
        DbConnection connection,
        DbTransaction transaction,
        object companyId,
        string classId,
        int classLevel)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH RECURSIVE descendants(class_id, class_level) AS
            (
                SELECT class_id, @classLevel + 1
                FROM material_classes
                WHERE company_id = @companyId
                  AND parent_class_id = @classId
                  AND is_deleted = 0
                UNION ALL
                SELECT child.class_id, parent.class_level + 1
                FROM material_classes child
                INNER JOIN descendants parent
                    ON child.parent_class_id = parent.class_id
                WHERE child.company_id = @companyId
                  AND child.is_deleted = 0
            )
            UPDATE material_classes
            SET class_level = (
                SELECT descendants.class_level
                FROM descendants
                WHERE descendants.class_id = material_classes.class_id
            )
            WHERE company_id = @companyId
              AND class_id IN (SELECT class_id FROM descendants);
            """;
        Add(command, "@classLevel", classLevel);
        Add(command, "@companyId", companyId);
        Add(command, "@classId", classId);
        command.ExecuteNonQuery();
    }

    private static object ResolveCompanyId(DbConnection connection, string companyCode)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT company_id
            FROM companies
            WHERE company_code = @companyCode
            LIMIT 1;
            """;
        Add(command, "@companyCode", companyCode);
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
            throw new InvalidOperationException("The selected company could not be resolved in the company registry.");

        if (DatabaseRuntime.IsPostgreSql())
        {
            if (value is Guid id)
                return id;
            if (Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out id))
                return id;
            throw new InvalidOperationException("The selected company has an invalid database identity.");
        }

        return Convert.ToString(value, CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException("The selected company has an invalid database identity.");
    }

    private static string RequireCompanyCode()
    {
        var companyCode = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new InvalidOperationException("Select a company before managing product classes.");
        return companyCode;
    }

    private static DbConnection OpenConnection()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("The active company database connection is not configured.");

        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(connectionString)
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
