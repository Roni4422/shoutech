using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;

namespace ShouTech.App.Services;

public static class GroupPromotionRepo
{
    public sealed record PromotionRec(
        string Id, long GroupId, string Title, string OfferType, decimal DiscountPct,
        decimal MinQty, string? GiftMaterialCode, decimal GiftQty, string? CustomerCode,
        string? ValidFrom, string? ValidTo, int Priority, bool IsActive,
        string Channel = "ALL", string QtyMode = "LINE", string Concurrency = "BEST");

    public static List<PromotionRec> Load(long groupId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(groupId);
        var company = RequireCompany();
        using var connection = Open();
        using var command = connection.CreateCommand();
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "COALESCE(is_deleted, 0) = 0";
        command.CommandText = $"""
            SELECT id, group_id, title, offer_type, discount_pct, min_qty,
                   gift_material_code, gift_qty, customer_code, valid_from, valid_to,
                   priority, is_active, channel, qty_mode, concurrency
            FROM group_promotion_rules
            WHERE company_id = @company AND group_id = @group
              AND {notDeleted}
            ORDER BY priority, title;
            """;
        Add(command, "@company", company);
        Add(command, "@group", groupId);
        using var reader = command.ExecuteReader();
        var rows = new List<PromotionRec>();
        while (reader.Read())
        {
            rows.Add(new PromotionRec(
                Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "",
                Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "DISCOUNT",
                Dec(reader, 4), Dec(reader, 5),
                reader.IsDBNull(6) ? null : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture),
                Dec(reader, 7),
                reader.IsDBNull(8) ? null : Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture),
                reader.IsDBNull(9) ? null : Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture),
                reader.IsDBNull(10) ? null : Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture),
                Convert.ToInt32(reader.GetValue(11), CultureInfo.InvariantCulture),
                Convert.ToBoolean(reader.GetValue(12), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(13), CultureInfo.InvariantCulture) ?? "ALL",
                Convert.ToString(reader.GetValue(14), CultureInfo.InvariantCulture) ?? "LINE",
                Convert.ToString(reader.GetValue(15), CultureInfo.InvariantCulture) ?? "BEST"));
        }
        return rows;
    }

    public static void Save(PromotionRec rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!AppHost.Permissions.Require(PermCat.Sales.PromotionManage, "SALES"))
            throw new UnauthorizedAccessException("Sales promotion management permission is required.");
        var company = RequireCompany();
        if (rule.GroupId <= 0 || string.IsNullOrWhiteSpace(rule.Title))
            throw new InvalidOperationException("A saved group promotion requires a group and a title.");
        if (rule.Title.Trim().Length > 160)
            throw new InvalidOperationException("Promotion titles cannot exceed 160 characters.");
        if (rule.Priority is < 1 or > 9999)
            throw new InvalidOperationException("Promotion priority must be between 1 and 9999.");
        if (rule.Channel is not ("ALL" or "INVOICE" or "POS")
            || rule.QtyMode is not ("LINE" or "GROUP")
            || rule.Concurrency is not ("BEST" or "EXCLUSIVE"))
            throw new InvalidOperationException("Unsupported group promotion policy value.");
        if (rule.OfferType is not ("DISCOUNT" or "GIFT"))
            throw new InvalidOperationException("Unsupported group promotion type.");
        if (rule.MinQty < 0 || rule.DiscountPct is < 0 or > 100 || rule.GiftQty < 0)
            throw new InvalidOperationException("Promotion values are outside their allowed range.");
        if (rule.ValidFrom is not null && rule.ValidTo is not null &&
            string.CompareOrdinal(rule.ValidFrom, rule.ValidTo) > 0)
            throw new InvalidOperationException("The promotion end date must not precede its start date.");
        if (rule.OfferType == "DISCOUNT" && (rule.DiscountPct <= 0 || rule.GiftQty != 0))
            throw new InvalidOperationException("A discount promotion requires a percentage and no gift quantity.");
        if (rule.OfferType == "GIFT" &&
            (string.IsNullOrWhiteSpace(rule.GiftMaterialCode) || rule.GiftQty <= 0 || rule.DiscountPct != 0))
            throw new InvalidOperationException("A gift promotion requires a gift material and a positive gift quantity.");

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            using (var groupCheck = connection.CreateCommand())
            {
                groupCheck.Transaction = transaction;
                var groupNotDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "COALESCE(is_deleted, 0) = 0";
                groupCheck.CommandText = $"""
                    SELECT status FROM material_groups
                    WHERE company_id = @company AND group_id = @group
                      AND {groupNotDeleted};
                    """;
                Add(groupCheck, "@company", company);
                Add(groupCheck, "@group", rule.GroupId);
                var groupStatus = Convert.ToString(groupCheck.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(groupStatus))
                    throw new InvalidOperationException("The selected material group is unavailable.");
                if (rule.IsActive && !string.Equals(groupStatus, "Active", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Promotions can only be enabled for an active material group.");
            }

            if (rule.OfferType == "GIFT")
            {
                using var giftCheck = connection.CreateCommand();
                giftCheck.Transaction = transaction;
                var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = FALSE" : "COALESCE(is_deleted, 0) = 0";
                giftCheck.CommandText = $"""
                    SELECT COUNT(*) FROM materials
                    WHERE company_id = @company AND code = @code AND {notDeleted};
                    """;
                Add(giftCheck, "@company", company);
                Add(giftCheck, "@code", rule.GiftMaterialCode!.Trim());
                if (Convert.ToInt32(giftCheck.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("The gift material does not exist in the active company.");
            }

            using var exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = """
                SELECT COUNT(*) FROM group_promotion_rules
                WHERE company_id = @company AND id = @id AND group_id = @group;
                """;
            Add(exists, "@company", company);
            Add(exists, "@id", rule.Id);
            Add(exists, "@group", rule.GroupId);
            var isUpdate = Convert.ToInt32(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = isUpdate
                ? """
                  UPDATE group_promotion_rules SET title=@title, offer_type=@type,
                    discount_pct=@discount, min_qty=@minQty, gift_material_code=@giftCode,
                    gift_qty=@giftQty, customer_code=@customer, valid_from=@fromDate,
                    valid_to=@toDate, priority=@priority, is_active=@active,
                    channel=@channel, qty_mode=@qtyMode, concurrency=@concurrency,
                    updated_by=@actor, updated_at=@stamp
                  WHERE company_id=@company AND id=@id AND group_id=@group;
                  """
                : """
                  INSERT INTO group_promotion_rules
                    (id, company_id, group_id, title, offer_type, discount_pct, min_qty,
                     gift_material_code, gift_qty, customer_code, valid_from, valid_to,
                     priority, is_active, channel, qty_mode, concurrency,
                     is_deleted, created_by, created_at)
                  VALUES
                    (@id, @company, @group, @title, @type, @discount, @minQty,
                     @giftCode, @giftQty, @customer, @fromDate, @toDate,
                     @priority, @active, @channel, @qtyMode, @concurrency,
                     @deleted, @actor, @stamp);
                  """;
            Add(command, "@id", rule.Id);
            Add(command, "@company", company);
            Add(command, "@group", rule.GroupId);
            Add(command, "@title", rule.Title.Trim());
            Add(command, "@type", rule.OfferType);
            Add(command, "@discount", rule.DiscountPct);
            Add(command, "@minQty", rule.MinQty);
            Add(command, "@giftCode", (object?)rule.GiftMaterialCode?.Trim() ?? DBNull.Value);
            Add(command, "@giftQty", rule.GiftQty);
            Add(command, "@customer", (object?)rule.CustomerCode?.Trim() ?? DBNull.Value);
            Add(command, "@fromDate", (object?)rule.ValidFrom ?? DBNull.Value);
            Add(command, "@toDate", (object?)rule.ValidTo ?? DBNull.Value);
            Add(command, "@priority", rule.Priority);
            Add(command, "@active", DatabaseRuntime.IsPostgreSql() ? rule.IsActive : (rule.IsActive ? 1 : 0));
            Add(command, "@channel", rule.Channel);
            Add(command, "@qtyMode", rule.QtyMode);
            Add(command, "@concurrency", rule.Concurrency);
            if (!isUpdate) Add(command, "@deleted", DatabaseRuntime.IsPostgreSql() ? false : 0);
            Add(command, "@actor", AppState.CurrentUser?.Username ?? string.Empty);
            Add(command, "@stamp", DatabaseRuntime.IsPostgreSql()
                ? DateTimeOffset.UtcNow
                : DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        catch
        {
            try { transaction.Rollback(); } catch (Exception rollbackError)
            {
                AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, rollbackError, "GroupPromotionRepo.Save.Rollback");
            }
            throw;
        }
    }

    public static void Archive(string id, long groupId)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("A promotion identifier is required.", nameof(id));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(groupId);
        if (!AppHost.Permissions.Require(PermCat.Sales.PromotionManage, "SALES"))
            throw new UnauthorizedAccessException("Sales promotion management permission is required.");

        var company = RequireCompany();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE group_promotion_rules
            SET is_active = @inactive, is_deleted = @deleted,
                updated_by = @actor, updated_at = @stamp
            WHERE company_id = @company AND group_id = @group
              AND id = @id AND is_deleted = @notDeleted;
            """;
        Add(command, "@inactive", DatabaseRuntime.IsPostgreSql() ? false : 0);
        Add(command, "@deleted", DatabaseRuntime.IsPostgreSql() ? true : 1);
        Add(command, "@actor", AppState.CurrentUser?.Username ?? string.Empty);
        Add(command, "@stamp", DatabaseRuntime.IsPostgreSql()
            ? DateTimeOffset.UtcNow
            : DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        Add(command, "@company", company);
        Add(command, "@group", groupId);
        Add(command, "@id", id.Trim());
        Add(command, "@notDeleted", DatabaseRuntime.IsPostgreSql() ? false : 0);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("The promotion is no longer available to archive.");
    }

    private static decimal Dec(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static string RequireCompany()
    {
        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new InvalidOperationException("Select a company before managing group promotions.");
        return company;
    }

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("The active company database is not configured.");
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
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
