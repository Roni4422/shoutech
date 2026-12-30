#nullable enable

using System;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Company file options (migration 144 company_options): the
/// Al-Ameen file-manager settings governed from OptWin's company
/// section (docs/ALAMEEN_OPTIONS_STUDY.md). One row per company;
/// no row means <see cref="CompanyOptions.Defaults"/>. Consumers:
/// GlPosting ops-lock choke, InvoiceWin per-line requirements and
/// unit-change price behavior, Inventory duplicate-name rule,
/// BatchSerial expiry strategy default, DocSearchWin grouping.
/// Sync ADO over DatabaseRuntime (the PrintSetSvc pattern).
/// </summary>
public static class CoOptSvc
{
    private static CompanyOptions? _cached;
    private static string? _cachedCompany;

    public static CompanyOptions Load()
    {
        var company = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(company))
            return CompanyOptions.Defaults;
        if (_cached is not null && _cachedCompany == company)
            return BindCurrency(_cached);
        try
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT ops_lock_date, ops_lock_grace_days, ops_lock_enforce_manager,
                       require_warehouse_per_line, require_expiry_per_line,
                       require_class_per_line, require_cost_center_per_line,
                       allow_duplicate_item_name, expiry_fifo, group_invoices_by_type,
                       restore_price_on_unit_change, scale_price_by_factor_on_unit_change,
                       scrap_policy_mode, scrap_normal_allowance_pct,
                       scrap_expense_account_code, scrap_warehouse_code,
                       default_warehouse_name, default_currency_code,
                       default_payment_kind, default_due_days,
                       default_sales_rep_name, default_cost_center, pos_sync_url,
                       doc_retention_days, doc_archive_after_days
                FROM company_options WHERE company_id = @company;
                """;
            Add(command, "@company", company);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                _cached = CompanyOptions.Defaults;
                _cachedCompany = company;
                return BindCurrency(_cached);
            }
            _cached = new CompanyOptions(
                DateOrNull(reader.GetValue(0)),
                Int(reader.GetValue(1)),
                Truthy(reader.GetValue(2)),
                Truthy(reader.GetValue(3)),
                Truthy(reader.GetValue(4)),
                Truthy(reader.GetValue(5)),
                Truthy(reader.GetValue(6)),
                Truthy(reader.GetValue(7)),
                Truthy(reader.GetValue(8)),
                Truthy(reader.GetValue(9)),
                Truthy(reader.GetValue(10)),
                Truthy(reader.GetValue(11)),
                TextOr(reader.GetValue(12), "Absorb"),
                Decimal(reader.GetValue(13)),
                TextOrNull(reader.GetValue(14)),
                TextOrNull(reader.GetValue(15)),
                TextOrNull(reader.GetValue(16)),
                TextOrNull(reader.GetValue(17)),
                TextOrNull(reader.GetValue(18)),
                Int(reader.GetValue(19)),
                TextOrNull(reader.GetValue(20)),
                TextOrNull(reader.GetValue(21)),
                TextOrNull(reader.GetValue(22)),
                Math.Max(0, Int(reader.GetValue(23))),
                Math.Max(0, Int(reader.GetValue(24))));
            _cachedCompany = company;
            return BindCurrency(_cached);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, ex, "CoOptSvc.Load");
            return BindCurrency(CompanyOptions.Defaults);
        }
    }

    public static void Save(CompanyOptions rec, string actor)
    {
        var company = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(company))
            throw new InvalidOperationException("No company is open.");
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO company_options
                (company_id, ops_lock_date, ops_lock_grace_days, ops_lock_enforce_manager,
                 require_warehouse_per_line, require_expiry_per_line,
                 require_class_per_line, require_cost_center_per_line,
                 allow_duplicate_item_name, expiry_fifo, group_invoices_by_type,
                 restore_price_on_unit_change, scale_price_by_factor_on_unit_change,
                 scrap_policy_mode, scrap_normal_allowance_pct,
                 scrap_expense_account_code, scrap_warehouse_code,
                 default_warehouse_name, default_currency_code,
                 default_payment_kind, default_due_days,
                 default_sales_rep_name, default_cost_center, pos_sync_url,
                 doc_retention_days, doc_archive_after_days,
                 updated_by, updated_at)
            VALUES
                (@company, @lock, @grace, @enforce, @reqwh, @reqexp, @reqcat, @reqcc,
                 @dupname, @fifo, @group, @restore, @scale,
                 @scrapMode, @scrapPct, @scrapAccount, @scrapWarehouse,
                 @defWarehouse, @defCurrency, @defPayment, @defDueDays,
                 @defSalesRep, @defCostCenter, @posSyncUrl, @retentionDays, @archiveAfterDays, @actor, CURRENT_TIMESTAMP)
            ON CONFLICT(company_id) DO UPDATE SET
                ops_lock_date = excluded.ops_lock_date,
                ops_lock_grace_days = excluded.ops_lock_grace_days,
                ops_lock_enforce_manager = excluded.ops_lock_enforce_manager,
                require_warehouse_per_line = excluded.require_warehouse_per_line,
                require_expiry_per_line = excluded.require_expiry_per_line,
                require_class_per_line = excluded.require_class_per_line,
                require_cost_center_per_line = excluded.require_cost_center_per_line,
                allow_duplicate_item_name = excluded.allow_duplicate_item_name,
                expiry_fifo = excluded.expiry_fifo,
                group_invoices_by_type = excluded.group_invoices_by_type,
                restore_price_on_unit_change = excluded.restore_price_on_unit_change,
                scale_price_by_factor_on_unit_change = excluded.scale_price_by_factor_on_unit_change,
                scrap_policy_mode = excluded.scrap_policy_mode,
                scrap_normal_allowance_pct = excluded.scrap_normal_allowance_pct,
                scrap_expense_account_code = excluded.scrap_expense_account_code,
                scrap_warehouse_code = excluded.scrap_warehouse_code,
                default_warehouse_name = excluded.default_warehouse_name,
                default_currency_code = excluded.default_currency_code,
                default_payment_kind = excluded.default_payment_kind,
                default_due_days = excluded.default_due_days,
                default_sales_rep_name = excluded.default_sales_rep_name,
                default_cost_center = excluded.default_cost_center,
                pos_sync_url = excluded.pos_sync_url,
                doc_retention_days = excluded.doc_retention_days,
                doc_archive_after_days = excluded.doc_archive_after_days,
                updated_by = excluded.updated_by,
                updated_at = CURRENT_TIMESTAMP;
            """;
        Add(command, "@company", company);
        Add(command, "@lock", rec.OpsLockDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@grace", Math.Clamp(rec.OpsLockGraceDays, 0, 3650));
        AddBool(command, "@enforce", rec.OpsLockEnforceManager);
        AddBool(command, "@reqwh", rec.RequireWarehousePerLine);
        AddBool(command, "@reqexp", rec.RequireExpiryPerLine);
        AddBool(command, "@reqcat", rec.RequireClassPerLine);
        AddBool(command, "@reqcc", rec.RequireCostCenterPerLine);
        AddBool(command, "@dupname", rec.AllowDuplicateItemName);
        AddBool(command, "@fifo", rec.ExpiryFifo);
        AddBool(command, "@group", rec.GroupInvoicesByType);
        AddBool(command, "@restore", rec.RestorePriceOnUnitChange);
        AddBool(command, "@scale", rec.ScalePriceByFactorOnUnitChange);
        Add(command, "@scrapMode", NormalizeScrapMode(rec.ScrapPolicyMode));
        Add(command, "@scrapPct", Math.Clamp(rec.ScrapNormalAllowancePct, 0m, 100m));
        Add(command, "@scrapAccount", NullIfBlank(rec.ScrapExpenseAccountCode));
        Add(command, "@scrapWarehouse", NullIfBlank(rec.ScrapWarehouseCode));
        Add(command, "@defWarehouse", NullIfBlank(rec.DefaultWarehouseName));
        // 2.11: the option mirrors the company currency; a typed
        // value here can never become a competing default.
        Add(command, "@defCurrency", NullIfBlank(CoCcy.Code()));
        Add(command, "@defPayment", NormalizePaymentKind(rec.DefaultPaymentKind));
        Add(command, "@defDueDays", Math.Clamp(rec.DefaultDueDays, 0, 3650));
        Add(command, "@defSalesRep", NullIfBlank(rec.DefaultSalesRepName));
        Add(command, "@defCostCenter", NullIfBlank(rec.DefaultCostCenter));
        Add(command, "@posSyncUrl", NormalizePosSyncUrl(rec.PosSyncUrl));
        Add(command, "@retentionDays", Math.Clamp(rec.DocRetentionDays, 0, 36500));
        Add(command, "@archiveAfterDays", Math.Clamp(rec.DocArchiveAfterDays, 0, 36500));
        Add(command, "@actor", actor);
        command.ExecuteNonQuery();
        _cached = BindCurrency(rec);
        _cachedCompany = company;
    }

    /// <summary>DefaultCurrencyCode is bound to the open company's
    /// currency (Man 2026-12-30, 2.11): whatever an old row stored,
    /// consumers only ever see companies.currency_code.</summary>
    private static CompanyOptions BindCurrency(CompanyOptions options)
    {
        var code = CoCcy.Code();
        return code.Length == 0 || options.DefaultCurrencyCode == code
            ? options
            : options with { DefaultCurrencyCode = code };
    }

    private static DbConnection OpenConnection()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString ?? string.Empty));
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

    private static void AddBool(DbCommand command, string name, bool value) =>
        Add(command, name, DatabaseRuntime.IsPostgreSql() ? value : value ? 1 : 0);

    private static string NormalizeScrapMode(string? mode) => mode?.Trim() switch
    {
        "Expense" => "Expense",
        "Warehouse" => "Warehouse",
        "AllowanceExpense" => "AllowanceExpense",
        "AllowanceWarehouse" => "AllowanceWarehouse",
        _ => "Absorb"
    };

    private static string? NormalizePaymentKind(string? kind) => kind?.Trim() switch
    {
        "Cash" => "Cash",
        "Credit" => "Credit",
        "Checks" => "Checks",
        _ => null
    };

    private static string? NormalizePosSyncUrl(string? value)
    {
        var url = NullIfBlank(value);
        if (url is null) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException(
                "POS sync endpoint must be an absolute HTTPS URL.");
        return uri.ToString();
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string TextOr(object? value, string fallback) =>
        value is null or DBNull || string.IsNullOrWhiteSpace(Convert.ToString(value, CultureInfo.InvariantCulture))
            ? fallback : Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim();

    private static string? TextOrNull(object? value) =>
        value is null or DBNull ? null : NullIfBlank(Convert.ToString(value, CultureInfo.InvariantCulture));

    private static decimal Decimal(object? value) =>
        value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static bool Truthy(object? value) => value switch
    {
        null or DBNull => false,
        bool b => b,
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0
    };

    private static int Int(object? value) =>
        value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private static DateOnly? DateOrNull(object? value)
    {
        if (value is null or DBNull) return null;
        if (value is DateOnly d) return d;
        if (value is DateTime dt) return DateOnly.FromDateTime(dt);
        return DateOnly.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
    }
}
