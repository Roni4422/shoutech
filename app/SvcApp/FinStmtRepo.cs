using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace ShouTech.App.Services;

public sealed record FinancialStatementAccountChoice(
    string AccountId,
    string AccountCode,
    string AccountName,
    string AccountType,
    string SystemRole,
    bool IsPostable);

public sealed record FinancialStatementLine(
    string StatementCode,
    string LineCode,
    string? ParentLineCode,
    string LabelKey,
    string StandardReference,
    int SortOrder,
    string NormalBalance,
    bool IsTotal,
    bool IsSystem,
    bool IsActive);

public sealed record FinancialStatementAccountMapping(
    string AccountId,
    string AccountCode,
    string AccountName,
    string StatementCode,
    string LineCode,
    decimal SignMultiplier,
    bool IncludeDescendants,
    bool IsActive);

public sealed record CashFlowAccountMapping(
    string AccountId,
    string AccountCode,
    string AccountName,
    string ActivityCode,
    string LineCode,
    string MethodCode,
    decimal SignMultiplier,
    bool IsActive);

public sealed record ClosingAccountMapping(
    string AccountId,
    string AccountCode,
    string AccountName,
    string ClosingRole,
    bool IsActive);

public sealed record SystemReportCatalogEntry(
    string ReportCode,
    string ReportKey,
    string TitleKey,
    string StandardReference,
    string DataSourceKey,
    bool IsSystem,
    bool IsPostable,
    bool IsActive);

public static class FinStmtRepo
{
    private sealed record LineSeed(
        string StatementCode, string LineCode, string? ParentLineCode,
        string LabelKey, string StandardReference, int SortOrder,
        string NormalBalance, bool IsTotal);

    private sealed record ReportSeed(
        string ReportCode, string ReportKey, string TitleKey,
        string StandardReference, string DataSourceKey);

    private sealed class FinancialStatementAccountChoiceRow
    {
        public string AccountId { get; set; } = string.Empty;
        public string AccountCode { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string AccountType { get; set; } = string.Empty;
        public string SystemRole { get; set; } = string.Empty;
        public object? IsPostable { get; set; }
    }

    private sealed class SystemReportCatalogEntryRow
    {
        public string ReportCode { get; set; } = string.Empty;
        public string ReportKey { get; set; } = string.Empty;
        public string TitleKey { get; set; } = string.Empty;
        public string StandardReference { get; set; } = string.Empty;
        public string DataSourceKey { get; set; } = string.Empty;
        public object? IsSystem { get; set; }
        public object? IsPostable { get; set; }
        public object? IsActive { get; set; }
    }

    private sealed class FinancialStatementLineRow
    {
        public string StatementCode { get; set; } = string.Empty;
        public string LineCode { get; set; } = string.Empty;
        public string? ParentLineCode { get; set; }
        public string LabelKey { get; set; } = string.Empty;
        public string StandardReference { get; set; } = string.Empty;
        public int SortOrder { get; set; }
        public string NormalBalance { get; set; } = string.Empty;
        public object? IsTotal { get; set; }
        public object? IsSystem { get; set; }
        public object? IsActive { get; set; }
    }

    private sealed class FinancialStatementAccountMappingRow
    {
        public string AccountId { get; set; } = string.Empty;
        public string AccountCode { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string StatementCode { get; set; } = string.Empty;
        public string LineCode { get; set; } = string.Empty;
        public decimal SignMultiplier { get; set; }
        public object? IncludeDescendants { get; set; }
        public object? IsActive { get; set; }
    }

    private sealed class CashFlowAccountMappingRow
    {
        public string AccountId { get; set; } = string.Empty;
        public string AccountCode { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string ActivityCode { get; set; } = string.Empty;
        public string LineCode { get; set; } = string.Empty;
        public string MethodCode { get; set; } = string.Empty;
        public decimal SignMultiplier { get; set; }
        public object? IsActive { get; set; }
    }

    private sealed class ClosingAccountMappingRow
    {
        public string AccountId { get; set; } = string.Empty;
        public string AccountCode { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string ClosingRole { get; set; } = string.Empty;
        public object? IsActive { get; set; }
    }

    private static bool ReadBoolean(object? value)
        => value is not null and not DBNull && Convert.ToBoolean(value, CultureInfo.InvariantCulture);

    private static readonly LineSeed[] DefaultLines =
    [
        new("SFP", "ASSETS", null, "FinancialStatements.Assets", "IAS 1", 10, "DEBIT", true),
        new("SFP", "CURRENT_ASSETS", "ASSETS", "FinancialStatements.CurrentAssets", "IAS 1", 20, "DEBIT", false),
        new("SFP", "NONCURRENT_ASSETS", "ASSETS", "FinancialStatements.NonCurrentAssets", "IAS 1", 30, "DEBIT", false),
        new("SFP", "LIABILITIES", null, "FinancialStatements.Liabilities", "IAS 1", 40, "CREDIT", true),
        new("SFP", "CURRENT_LIABILITIES", "LIABILITIES", "FinancialStatements.CurrentLiabilities", "IAS 1", 50, "CREDIT", false),
        new("SFP", "NONCURRENT_LIABILITIES", "LIABILITIES", "FinancialStatements.NonCurrentLiabilities", "IAS 1", 60, "CREDIT", false),
        new("SFP", "EQUITY", null, "FinancialStatements.Equity", "IAS 1", 70, "CREDIT", true),
        new("PL", "REVENUE", null, "FinancialStatements.Revenue", "IFRS 18", 10, "CREDIT", false),
        new("PL", "COST_OF_SALES", null, "FinancialStatements.CostOfSales", "IAS 1 / IFRS 18", 20, "DEBIT", false),
        new("PL", "PURCHASES", null, "FinancialStatements.Purchases", "IAS 2 / IFRS 18", 25, "DEBIT", false),
        new("PL", "GROSS_PROFIT", null, "FinancialStatements.GrossProfit", "IFRS 18", 30, "MIXED", true),
        new("PL", "OPERATING", null, "FinancialStatements.OperatingCategory", "IFRS 18", 40, "MIXED", true),
        new("PL", "INVESTING", null, "FinancialStatements.InvestingCategory", "IFRS 18", 50, "MIXED", true),
        new("PL", "FINANCING", null, "FinancialStatements.FinancingCategory", "IFRS 18", 60, "MIXED", true),
        new("PL", "INCOME_TAX", null, "FinancialStatements.IncomeTax", "IAS 12 / IFRS 18", 70, "DEBIT", false),
        new("PL", "DISCONTINUED_OPERATIONS", null, "FinancialStatements.DiscontinuedOperations", "IFRS 18", 80, "MIXED", false),
        new("PL", "PROFIT", null, "FinancialStatements.ProfitForPeriod", "IAS 1 / IFRS 18", 90, "MIXED", true),
        new("CF", "OPERATING", null, "FinancialStatements.CashOperating", "IAS 7", 10, "MIXED", true),
        new("CF", "INVESTING", null, "FinancialStatements.CashInvesting", "IAS 7", 20, "MIXED", true),
        new("CF", "FINANCING", null, "FinancialStatements.CashFinancing", "IAS 7", 30, "MIXED", true),
        new("CF", "NET_CHANGE", null, "FinancialStatements.NetChangeInCash", "IAS 7", 40, "MIXED", true),
        new("CF", "OPENING_CASH", null, "FinancialStatements.OpeningCash", "IAS 7", 50, "DEBIT", false),
        new("CF", "CLOSING_CASH", null, "FinancialStatements.ClosingCash", "IAS 7", 60, "DEBIT", true),
        new("SOCE", "OPENING_EQUITY", null, "FinancialStatements.OpeningEquity", "IAS 1", 10, "CREDIT", false),
        new("SOCE", "PROFIT_LOSS", null, "FinancialStatements.ProfitLossForPeriod", "IAS 1", 20, "CREDIT", false),
        new("SOCE", "OTHER_COMPREHENSIVE_INCOME", null, "FinancialStatements.OtherComprehensiveIncome", "IAS 1", 30, "MIXED", false),
        new("SOCE", "OWNER_CONTRIBUTIONS", null, "FinancialStatements.OwnerContributions", "IAS 1", 40, "CREDIT", false),
        new("SOCE", "DISTRIBUTIONS", null, "FinancialStatements.Distributions", "IAS 1", 50, "DEBIT", false),
        new("SOCE", "OTHER_CHANGES", null, "FinancialStatements.OtherChangesInEquity", "IAS 1", 60, "MIXED", false),
        new("SOCE", "CLOSING_EQUITY", null, "FinancialStatements.ClosingEquity", "IAS 1", 70, "CREDIT", true)
    ];

    private static readonly ReportSeed[] DefaultReports =
    [
        new("9001", "Accounts.TrialBalance", "Accounts.TrialBalance", "General Ledger", "GL.TRIAL_BALANCE"),
        new("9002", "Accounts.StatementOfFinancialPosition", "Accounts.BalanceSheet", "IAS 1", "GL.STATEMENT_OF_FINANCIAL_POSITION"),
        new("9003", "Accounts.ProfitOrLoss", "Accounts.IncomeStatement", "IAS 1 / IFRS 18", "GL.PROFIT_OR_LOSS"),
        new("9004", "Accounts.CashFlow", "Accounts.CashFlowStatement", "IAS 7", "GL.CASH_FLOW"),
        new("9005", "Accounts.ChangesInEquity", "Accounts.ChangesInEquity", "IAS 1", "GL.CHANGES_IN_EQUITY"),
        new("9006", "Accounts.FiscalClosing", "Accounts.ClosingAccounts", "IAS 1 / Local requirements", "GL.FISCAL_CLOSING"),
        new("9007", "Accounts.ProfitOrLossSummary", "Accounts.IncomeStatement", "IFRS 18", "GL.PROFIT_OR_LOSS_SUMMARY")
    ];

    private static bool IsPg => DatabaseRuntime.IsPostgreSql();

    internal static async Task SeedCompanyDefaultsAsync(
        DbConnection db, DbTransaction? transaction, string companyId,
        bool isPostgres, CancellationToken ct = default)
    {
        object companyKey = isPostgres ? Guid.Parse(companyId) : companyId;
        var lineSql = isPostgres
            ? """
              INSERT INTO financial_statement_lines
                  (company_id, statement_code, line_code, parent_line_code, label_key,
                   standard_reference, sort_order, normal_balance, is_total, is_system, is_active)
              VALUES
                  (@CompanyId, @StatementCode, @LineCode, @ParentLineCode, @LabelKey,
                   @StandardReference, @SortOrder, @NormalBalance, @IsTotal, TRUE, TRUE)
              ON CONFLICT(company_id, statement_code, line_code) DO NOTHING
              """
            : """
              INSERT OR IGNORE INTO financial_statement_lines
                  (company_id, statement_code, line_code, parent_line_code, label_key,
                   standard_reference, sort_order, normal_balance, is_total, is_system, is_active)
              VALUES
                  (@CompanyId, @StatementCode, @LineCode, @ParentLineCode, @LabelKey,
                   @StandardReference, @SortOrder, @NormalBalance, @IsTotal, 1, 1)
              """;

        foreach (var line in DefaultLines)
            await db.ExecuteAsync(new CommandDefinition(lineSql, new
            {
                CompanyId = companyKey,
                line.StatementCode,
                line.LineCode,
                line.ParentLineCode,
                line.LabelKey,
                line.StandardReference,
                line.SortOrder,
                line.NormalBalance,
                line.IsTotal
            }, transaction: transaction, cancellationToken: ct));

        // IAS 16.68 prohibits classifying disposal gains as revenue. IFRS 18.B60
        // places ordinary PPE disposal gains/losses in the operating category,
        // after gross profit. Seed exact account-role mappings for existing and
        // newly created companies without overwriting a deliberate user mapping.
        var disposalMappingSql = isPostgres
            ? """
              INSERT INTO financial_statement_account_map
                  (company_id, account_id, statement_code, line_code, sign_multiplier, include_descendants, is_active)
              SELECT company_id, account_id, 'PL', 'OPERATING', 1, FALSE, TRUE
              FROM chart_of_accounts
              WHERE company_id = @CompanyId
                AND account_role IN ('ASSET_DISPOSAL_GAIN', 'ASSET_DISPOSAL_LOSS')
                AND is_postable = TRUE AND is_active = TRUE AND is_deleted = FALSE
              ON CONFLICT(company_id, account_id, statement_code) DO NOTHING
              """
            : """
              INSERT OR IGNORE INTO financial_statement_account_map
                  (company_id, account_id, statement_code, line_code, sign_multiplier, include_descendants, is_active)
              SELECT company_id, account_id, 'PL', 'OPERATING', 1, 0, 1
              FROM chart_of_accounts
              WHERE company_id = @CompanyId
                AND account_role IN ('ASSET_DISPOSAL_GAIN', 'ASSET_DISPOSAL_LOSS')
                AND is_postable = 1 AND is_active = 1 AND is_deleted = 0
              """;
        await db.ExecuteAsync(new CommandDefinition(disposalMappingSql,
            new { CompanyId = companyKey }, transaction: transaction, cancellationToken: ct));

        // Other operating income is not sales revenue. Interest income is kept in the investing
        // category for the ordinary non-financial entity default; entity-specific IFRS 18
        // presentation can override this mapping without changing the ledger account role.
        var incomeRoleMappingSql = isPostgres
            ? """
              INSERT INTO financial_statement_account_map
                  (company_id, account_id, statement_code, line_code, sign_multiplier, include_descendants, is_active)
              SELECT company_id, account_id, 'PL',
                     CASE account_role
                         WHEN 'INTEREST_INCOME' THEN 'INVESTING'
                         ELSE 'OPERATING'
                     END, 1, FALSE, TRUE
              FROM chart_of_accounts
              WHERE company_id = @CompanyId
                AND account_role IN ('OTHER_INCOME', 'INTEREST_INCOME')
                AND is_postable = TRUE AND is_active = TRUE AND is_deleted = FALSE
              ON CONFLICT(company_id, account_id, statement_code) DO NOTHING
              """
            : """
              INSERT OR IGNORE INTO financial_statement_account_map
                  (company_id, account_id, statement_code, line_code, sign_multiplier, include_descendants, is_active)
              SELECT company_id, account_id, 'PL',
                     CASE account_role
                         WHEN 'INTEREST_INCOME' THEN 'INVESTING'
                         ELSE 'OPERATING'
                     END, 1, 0, 1
              FROM chart_of_accounts
              WHERE company_id = @CompanyId
                AND account_role IN ('OTHER_INCOME', 'INTEREST_INCOME')
                AND is_postable = 1 AND is_active = 1 AND is_deleted = 0
              """;
        await db.ExecuteAsync(new CommandDefinition(incomeRoleMappingSql,
            new { CompanyId = companyKey }, transaction: transaction, cancellationToken: ct));

        // IAS 7.16: cash proceeds from disposing of PPE are investing flows.
        // The cash-flow engine classifies the non-cash counterpart legs of a
        // cash journal, so all postable descendants of the fixed-assets system
        // class plus explicit disposal gain/loss roles receive the investing map.
        // INSERT-IGNORE semantics deliberately preserve a user's explicit map.
        var disposalCashFlowSql = isPostgres
            ? """
              WITH RECURSIVE fixed_asset_accounts(company_id, account_id) AS (
                  SELECT company_id, account_id
                  FROM chart_of_accounts
                  WHERE company_id = @CompanyId AND system_role = 'SYSTEM_CLASS_FIXED_ASSETS'
                    AND is_deleted = FALSE
                  UNION ALL
                  SELECT child.company_id, child.account_id
                  FROM chart_of_accounts child
                  INNER JOIN fixed_asset_accounts parent
                    ON parent.company_id = child.company_id
                   AND parent.account_id = child.parent_account_id
                  WHERE child.is_deleted = FALSE
              )
              INSERT INTO cash_flow_account_map
                  (company_id, account_id, statement_code, activity_code, line_code, method_code, sign_multiplier, is_active)
              SELECT a.company_id, a.account_id, 'CF', 'INVESTING', 'INVESTING', 'DIRECT', 1, TRUE
              FROM chart_of_accounts a
              WHERE a.company_id = @CompanyId AND a.is_postable = TRUE
                AND a.is_active = TRUE AND a.is_deleted = FALSE
                AND (a.account_id IN (SELECT account_id FROM fixed_asset_accounts)
                     OR a.account_role IN ('ASSET_DISPOSAL_GAIN', 'ASSET_DISPOSAL_LOSS'))
              ON CONFLICT(company_id, account_id) DO NOTHING
              """
            : """
              WITH RECURSIVE fixed_asset_accounts(company_id, account_id) AS (
                  SELECT company_id, account_id
                  FROM chart_of_accounts
                  WHERE company_id = @CompanyId AND system_role = 'SYSTEM_CLASS_FIXED_ASSETS'
                    AND is_deleted = 0
                  UNION ALL
                  SELECT child.company_id, child.account_id
                  FROM chart_of_accounts child
                  INNER JOIN fixed_asset_accounts parent
                    ON parent.company_id = child.company_id
                   AND parent.account_id = child.parent_account_id
                  WHERE child.is_deleted = 0
              )
              INSERT OR IGNORE INTO cash_flow_account_map
                  (company_id, account_id, statement_code, activity_code, line_code, method_code, sign_multiplier, is_active)
              SELECT a.company_id, a.account_id, 'CF', 'INVESTING', 'INVESTING', 'DIRECT', 1, 1
              FROM chart_of_accounts a
              WHERE a.company_id = @CompanyId AND a.is_postable = 1
                AND a.is_active = 1 AND a.is_deleted = 0
                AND (a.account_id IN (SELECT account_id FROM fixed_asset_accounts)
                     OR a.account_role IN ('ASSET_DISPOSAL_GAIN', 'ASSET_DISPOSAL_LOSS'))
              """;
        await db.ExecuteAsync(new CommandDefinition(disposalCashFlowSql,
            new { CompanyId = companyKey }, transaction: transaction, cancellationToken: ct));

        var reportSql = isPostgres
            ? """
              INSERT INTO system_report_catalog
                  (company_id, report_code, report_key, title_key, standard_reference,
                   data_source_key, is_system, is_postable, is_active)
              VALUES
                  (@CompanyId, @ReportCode, @ReportKey, @TitleKey, @StandardReference,
                   @DataSourceKey, TRUE, FALSE, TRUE)
              ON CONFLICT(company_id, report_code) DO NOTHING
              """
            : """
              INSERT OR IGNORE INTO system_report_catalog
                  (company_id, report_code, report_key, title_key, standard_reference,
                   data_source_key, is_system, is_postable, is_active)
              VALUES
                  (@CompanyId, @ReportCode, @ReportKey, @TitleKey, @StandardReference,
                   @DataSourceKey, 1, 0, 1)
              """;

        foreach (var report in DefaultReports)
            await db.ExecuteAsync(new CommandDefinition(reportSql, new
            {
                CompanyId = companyKey,
                report.ReportCode,
                report.ReportKey,
                report.TitleKey,
                report.StandardReference,
                report.DataSourceKey
            }, transaction: transaction, cancellationToken: ct));
    }

    public static async Task EnsureCompanyDefaultsAsync(CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await SeedCompanyDefaultsAsync(db, null, companyId, IsPg, ct);
    }

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("Database connection is not configured.");
        return IsPg
            ? new NpgsqlConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
    }

    private static object DbId(string value)
        => IsPg ? Guid.Parse(value) : value;

    private static async Task<string> CompanyIdAsync(DbConnection db, CancellationToken ct)
    {
        var companyCode = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new InvalidOperationException("No company is selected.");

        var id = await db.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @companyCode",
            new { companyCode }, cancellationToken: ct));
        if (!Guid.TryParse(id, out _))
            throw new InvalidOperationException("The selected company record is missing or invalid.");
        return id;
    }

    private static async Task EnsureAccountAsync(
        DbConnection db, string companyId, string accountId, CancellationToken ct)
    {
        var exists = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM chart_of_accounts
            WHERE company_id = @companyId AND account_id = @accountId
              AND is_deleted = @notDeleted
            """, new { companyId = DbId(companyId), accountId = DbId(accountId), notDeleted = false },
            cancellationToken: ct));
        if (exists != 1)
            throw new InvalidOperationException("The selected account does not belong to the current company or is deleted.");
    }

    private static async Task EnsureLineAsync(
        DbConnection db, string companyId, string statementCode, string lineCode, CancellationToken ct)
    {
        var exists = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM financial_statement_lines
            WHERE company_id = @companyId AND statement_code = @statementCode
              AND line_code = @lineCode AND is_active = @active
            """, new { companyId = DbId(companyId), statementCode, lineCode, active = true },
            cancellationToken: ct));
        if (exists != 1)
            throw new InvalidOperationException("The selected financial statement line is not available.");
    }

    public static async Task<IReadOnlyList<FinancialStatementAccountChoice>> ListAccountsAsync(
        CancellationToken ct = default)
    {
        AccRepo.EnsureSchema();
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        var rows = await db.QueryAsync<FinancialStatementAccountChoiceRow>(new CommandDefinition("""
            SELECT CAST(account_id AS TEXT) AS AccountId, account_code AS AccountCode,
                   account_name AS AccountName, account_type AS AccountType,
                   COALESCE(system_role, '') AS SystemRole, is_postable AS IsPostable
            FROM chart_of_accounts
            WHERE company_id = @companyId AND is_deleted = @notDeleted
            ORDER BY account_code
            """, new { companyId = DbId(companyId), notDeleted = false }, cancellationToken: ct));
        return rows.Select(row => new FinancialStatementAccountChoice(
            row.AccountId, row.AccountCode, row.AccountName, row.AccountType,
            row.SystemRole, ReadBoolean(row.IsPostable))).ToList();
    }

    

    public static async Task<IReadOnlyList<SystemReportCatalogEntry>> ListCatalogAsync(
        CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await SeedCompanyDefaultsAsync(db, null, companyId, IsPg, ct);
        var rows = await db.QueryAsync<SystemReportCatalogEntryRow>(new CommandDefinition("""
            SELECT report_code AS ReportCode, report_key AS ReportKey, title_key AS TitleKey,
                   standard_reference AS StandardReference, data_source_key AS DataSourceKey,
                   is_system AS IsSystem, is_postable AS IsPostable, is_active AS IsActive
            FROM system_report_catalog
            WHERE company_id = @companyId AND is_active = @active
            ORDER BY report_code
            """, new { companyId = DbId(companyId), active = true }, cancellationToken: ct));
        return rows.Select(row => new SystemReportCatalogEntry(
            row.ReportCode, row.ReportKey, row.TitleKey, row.StandardReference, row.DataSourceKey,
            ReadBoolean(row.IsSystem), ReadBoolean(row.IsPostable), ReadBoolean(row.IsActive))).ToList();
    }

    

    public static async Task<IReadOnlyList<FinancialStatementLine>> ListLinesAsync(
        string statementCode, CancellationToken ct = default)
    {
        statementCode = NormalizeStatement(statementCode);
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await SeedCompanyDefaultsAsync(db, null, companyId, IsPg, ct);
        var rows = await db.QueryAsync<FinancialStatementLineRow>(new CommandDefinition("""
            SELECT statement_code AS StatementCode, line_code AS LineCode,
                   parent_line_code AS ParentLineCode, label_key AS LabelKey,
                   standard_reference AS StandardReference, sort_order AS SortOrder,
                   normal_balance AS NormalBalance, is_total AS IsTotal,
                   is_system AS IsSystem, is_active AS IsActive
            FROM financial_statement_lines
            WHERE company_id = @companyId AND statement_code = @statementCode AND is_active = @active
            ORDER BY sort_order, line_code
            """, new { companyId = DbId(companyId), statementCode, active = true },
            cancellationToken: ct));
        return rows.Select(row => new FinancialStatementLine(
            row.StatementCode, row.LineCode, row.ParentLineCode, row.LabelKey,
            row.StandardReference, row.SortOrder, row.NormalBalance,
            ReadBoolean(row.IsTotal), ReadBoolean(row.IsSystem), ReadBoolean(row.IsActive))).ToList();
    }

    

    public static async Task<IReadOnlyList<FinancialStatementAccountMapping>> ListAccountMappingsAsync(
        string statementCode, CancellationToken ct = default)
    {
        statementCode = NormalizeStatement(statementCode);
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        var rows = await db.QueryAsync<FinancialStatementAccountMappingRow>(new CommandDefinition("""
            SELECT m.account_id::text AS AccountId, a.account_code AS AccountCode,
                   a.account_name AS AccountName, m.statement_code AS StatementCode,
                   m.line_code AS LineCode, m.sign_multiplier AS SignMultiplier,
                   m.include_descendants AS IncludeDescendants, m.is_active AS IsActive
            FROM financial_statement_account_map m
            INNER JOIN chart_of_accounts a ON a.account_id = m.account_id AND a.company_id = m.company_id
            WHERE m.company_id = @companyId AND m.statement_code = @statementCode
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY a.account_code
            """.Replace("m.account_id::text", IsPg ? "m.account_id::text" : "CAST(m.account_id AS TEXT)", StringComparison.Ordinal),
            new { companyId = DbId(companyId), statementCode }, cancellationToken: ct));
        return rows.Select(row => new FinancialStatementAccountMapping(
            row.AccountId, row.AccountCode, row.AccountName, row.StatementCode, row.LineCode,
            row.SignMultiplier, ReadBoolean(row.IncludeDescendants), ReadBoolean(row.IsActive))).ToList();
    }

    

    public static async Task<FinancialStatementAccountMapping?> GetEffectiveAccountMappingAsync(
        string accountId, string statementCode, CancellationToken ct = default)
    {
        statementCode = NormalizeStatement(statementCode);
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await EnsureAccountAsync(db, companyId, accountId, ct);
        var row = await db.QueryFirstOrDefaultAsync<FinancialStatementAccountMappingRow>(new CommandDefinition("""
            WITH RECURSIVE ancestors(account_id, parent_account_id, distance) AS (
                SELECT account_id, parent_account_id, 0
                FROM chart_of_accounts
                WHERE company_id = @companyId AND account_id = @accountId
                  AND is_deleted = @notDeleted
                UNION ALL
                SELECT parent.account_id, parent.parent_account_id, child.distance + 1
                FROM chart_of_accounts parent
                INNER JOIN ancestors child ON parent.account_id = child.parent_account_id
                WHERE parent.company_id = @companyId AND parent.is_deleted = @notDeleted
            )
            SELECT mapping.account_id::text AS AccountId,
                   account.account_code AS AccountCode,
                   account.account_name AS AccountName,
                   mapping.statement_code AS StatementCode,
                   mapping.line_code AS LineCode,
                   mapping.sign_multiplier AS SignMultiplier,
                   mapping.include_descendants AS IncludeDescendants,
                   mapping.is_active AS IsActive
            FROM ancestors
            INNER JOIN financial_statement_account_map mapping
              ON mapping.company_id = @companyId
             AND mapping.account_id = ancestors.account_id
             AND mapping.statement_code = @statementCode
             AND mapping.is_active = @active
             AND (ancestors.distance = 0 OR mapping.include_descendants = @active)
            INNER JOIN chart_of_accounts account
              ON account.account_id = mapping.account_id
             AND account.company_id = @companyId
            ORDER BY ancestors.distance
            LIMIT 1
            """.Replace("mapping.account_id::text",
                IsPg ? "mapping.account_id::text" : "CAST(mapping.account_id AS TEXT)",
                StringComparison.Ordinal),
            new
            {
                companyId = DbId(companyId),
                accountId = DbId(accountId),
                statementCode,
                notDeleted = false,
                active = true
            }, cancellationToken: ct));
        return row is null ? null : new FinancialStatementAccountMapping(
            row.AccountId, row.AccountCode, row.AccountName, row.StatementCode, row.LineCode,
            row.SignMultiplier, ReadBoolean(row.IncludeDescendants), ReadBoolean(row.IsActive));
    }

    public static async Task SaveAccountMappingAsync(
        string accountId, string statementCode, string lineCode,
        decimal signMultiplier = 1m, bool includeDescendants = true,
        CancellationToken ct = default)
    {
        statementCode = NormalizeStatement(statementCode);
        if (signMultiplier is not (1m or -1m))
            throw new ArgumentOutOfRangeException(nameof(signMultiplier), "The mapping sign must be 1 or -1.");

        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await SeedCompanyDefaultsAsync(db, null, companyId, IsPg, ct);
        await EnsureAccountAsync(db, companyId, accountId, ct);
        await EnsureLineAsync(db, companyId, statementCode, lineCode, ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO financial_statement_account_map
                (company_id, account_id, statement_code, line_code, sign_multiplier, include_descendants, is_active)
            VALUES (@companyId, @accountId, @statementCode, @lineCode, @signMultiplier, @includeDescendants, @active)
            ON CONFLICT(company_id, account_id, statement_code) DO UPDATE SET
                line_code = excluded.line_code,
                sign_multiplier = excluded.sign_multiplier,
                include_descendants = excluded.include_descendants,
                is_active = excluded.is_active
            """, new
        {
            companyId = DbId(companyId), accountId = DbId(accountId), statementCode, lineCode,
            signMultiplier, includeDescendants, active = true
        }, cancellationToken: ct));
    }

    public static async Task RemoveAccountMappingAsync(
        string accountId, string statementCode, CancellationToken ct = default)
    {
        statementCode = NormalizeStatement(statementCode);
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM financial_statement_account_map
            WHERE company_id = @companyId AND account_id = @accountId AND statement_code = @statementCode
            """, new { companyId = DbId(companyId), accountId = DbId(accountId), statementCode },
            cancellationToken: ct));
    }

    public static async Task<IReadOnlyList<CashFlowAccountMapping>> ListCashFlowMappingsAsync(
        CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        var sql = """
            SELECT CAST(m.account_id AS TEXT) AS AccountId, a.account_code AS AccountCode,
                   a.account_name AS AccountName, m.activity_code AS ActivityCode,
                   m.line_code AS LineCode, m.method_code AS MethodCode,
                   m.sign_multiplier AS SignMultiplier, m.is_active AS IsActive
            FROM cash_flow_account_map m
            INNER JOIN chart_of_accounts a ON a.account_id = m.account_id AND a.company_id = m.company_id
            WHERE m.company_id = @companyId
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY m.activity_code, a.account_code
            """;
        var rows = await db.QueryAsync<CashFlowAccountMappingRow>(new CommandDefinition(
            sql, new { companyId = DbId(companyId) }, cancellationToken: ct));
        return rows.Select(row => new CashFlowAccountMapping(
            row.AccountId, row.AccountCode, row.AccountName, row.ActivityCode, row.LineCode,
            row.MethodCode, row.SignMultiplier, ReadBoolean(row.IsActive))).ToList();
    }

    

    public static async Task SaveCashFlowMappingAsync(
        string accountId, string activityCode, string lineCode,
        string methodCode = "INDIRECT", decimal signMultiplier = 1m,
        CancellationToken ct = default)
    {
        activityCode = NormalizeChoice(activityCode, "OPERATING", "INVESTING", "FINANCING");
        methodCode = NormalizeChoice(methodCode, "DIRECT", "INDIRECT");
        if (signMultiplier is not (1m or -1m))
            throw new ArgumentOutOfRangeException(nameof(signMultiplier), "The mapping sign must be 1 or -1.");

        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await SeedCompanyDefaultsAsync(db, null, companyId, IsPg, ct);
        await EnsureAccountAsync(db, companyId, accountId, ct);
        await EnsureLineAsync(db, companyId, "CF", lineCode, ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO cash_flow_account_map
                (company_id, account_id, statement_code, activity_code, line_code, method_code, sign_multiplier, is_active)
            VALUES (@companyId, @accountId, 'CF', @activityCode, @lineCode, @methodCode, @signMultiplier, @active)
            ON CONFLICT(company_id, account_id) DO UPDATE SET
                activity_code = excluded.activity_code, line_code = excluded.line_code,
                method_code = excluded.method_code, sign_multiplier = excluded.sign_multiplier,
                is_active = excluded.is_active
            """, new
        {
            companyId = DbId(companyId), accountId = DbId(accountId), activityCode, lineCode,
            methodCode, signMultiplier, active = true
        }, cancellationToken: ct));
    }

    public static async Task RemoveCashFlowMappingAsync(
        string accountId, CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM cash_flow_account_map WHERE company_id = @companyId AND account_id = @accountId
            """, new { companyId = DbId(companyId), accountId = DbId(accountId) }, cancellationToken: ct));
    }

    public static async Task<IReadOnlyList<ClosingAccountMapping>> ListClosingMappingsAsync(
        CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        var rows = await db.QueryAsync<ClosingAccountMappingRow>(new CommandDefinition("""
            SELECT CAST(m.account_id AS TEXT) AS AccountId, a.account_code AS AccountCode,
                   a.account_name AS AccountName, m.closing_role AS ClosingRole, m.is_active AS IsActive
            FROM closing_account_map m
            INNER JOIN chart_of_accounts a ON a.account_id = m.account_id AND a.company_id = m.company_id
            WHERE m.company_id = @companyId
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY a.account_code
            """, new { companyId = DbId(companyId) }, cancellationToken: ct));
        return rows.Select(row => new ClosingAccountMapping(
            row.AccountId, row.AccountCode, row.AccountName, row.ClosingRole,
            ReadBoolean(row.IsActive))).ToList();
    }

    

    public static async Task SaveClosingMappingAsync(
        string accountId, string closingRole, CancellationToken ct = default)
    {
        closingRole = NormalizeChoice(closingRole, "REVENUE", "EXPENSE", "INCOME_SUMMARY",
            "RETAINED_EARNINGS", "OWNER_DISTRIBUTION");
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await EnsureAccountAsync(db, companyId, accountId, ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO closing_account_map(company_id, account_id, closing_role, is_active)
            VALUES (@companyId, @accountId, @closingRole, @active)
            ON CONFLICT(company_id, account_id) DO UPDATE SET
                closing_role = excluded.closing_role, is_active = excluded.is_active
            """, new
        {
            companyId = DbId(companyId), accountId = DbId(accountId), closingRole, active = true
        }, cancellationToken: ct));
    }

    public static async Task RemoveClosingMappingAsync(
        string accountId, CancellationToken ct = default)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        var companyId = await CompanyIdAsync(db, ct);
        await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM closing_account_map WHERE company_id = @companyId AND account_id = @accountId
            """, new { companyId = DbId(companyId), accountId = DbId(accountId) }, cancellationToken: ct));
    }

    private static string NormalizeStatement(string value)
        => NormalizeChoice(value, "SFP", "PL", "CF", "SOCE");

    private static string NormalizeChoice(string value, params string[] allowed)
    {
        var normalized = value?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!allowed.Contains(normalized, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(value), "The selected financial classification is not supported.");
        return normalized;
    }
}
