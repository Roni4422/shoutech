using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Fix Phase Step 2 — chart-of-accounts unification regression coverage
/// (sweep journal-coa.md J-1/C-1, C-2, C-3, R-1, R-2, R-3). Pins:
///   * the chart the UI maintains (AccRepo over chart_of_accounts) is the
///     chart the journal resolves against — a journal draft using a
///     CoaWin-visible code saves AND posts on a fresh company;
///   * Trial Balance / Balance Sheet / P&L / Account Statement compute
///     from POSTED journal_entry_lines (never stored balances), with the
///     Trial Balance honoring its date range;
///   * AccRec balances are computed live from posted lines (C-2);
///   * the lifecycle guard refuses delete/disable for an account with
///     posted movements and allows it for an unused account (C-3);
///   * migration 059 leaves exactly one chart store (legacy accounts
///     table gone, extension columns present) and the migrator is
///     idempotent on a double run.
/// All facts run the REAL services against real migrated SQLite
/// databases. Execution requires Windows (net8.0-windows testhost); the
/// same scenarios — plus the pre-unification fixture upgrade — are
/// verified headlessly by ~/workspace/research/fix-step2/coa_harness.py
/// (27/27 PASS; see docs/FIX_PHASE_STEP1.md).
/// </summary>
public class CoaUnificationTests
{
    [Theory]
    [InlineData("1", "ASSET")]
    [InlineData("2", "LIABILITY")]
    [InlineData("3", "REVENUE")]
    [InlineData("4", "EXPENSE")]
    [InlineData("5", "EXPENSE")]
    [InlineData("6", "EXPENSE")]
    public void SixRootFallbackTypes_AreConsistent(string code, string expectedType)
        => Assert.Equal(expectedType, AccRepo.AccountTypeForCode(code));

    [Fact]
    public void ShippedCoaTemplates_KeepSixProtectedNonPostableRoots()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Resources", "COA");
        var files = Directory.EnumerateFiles(folder, "*.shc").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(14, files.Count);

        foreach (var file in files)
        {
            var template = CoaTemplateLoader.Load(file);
            var roots = template.Accounts.Where(x => x.ParentId is null)
                .OrderBy(x => int.Parse(x.Code, CultureInfo.InvariantCulture))
                .ToList();

            Assert.Equal(new[] { "1", "2", "3", "4", "5", "6" }, roots.Select(x => x.Code));
            Assert.All(roots, root => Assert.False(root.Posting));
            var parentIds = template.Accounts.Where(account => account.ParentId.HasValue)
                .Select(account => account.ParentId!.Value)
                .ToHashSet();
            Assert.All(template.Accounts.Where(account => parentIds.Contains(account.Id)),
                parent => Assert.False(parent.Posting));
            var expectedRootRoles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["1"] = "SYSTEM_ROOT_ASSETS",
                ["2"] = "SYSTEM_ROOT_LIABILITIES",
                ["3"] = "SYSTEM_ROOT_NET_REVENUE",
                ["4"] = "SYSTEM_ROOT_NET_PURCHASES",
                ["5"] = "SYSTEM_ROOT_GENERAL_EXPENSES",
                ["6"] = "SYSTEM_ROOT_CLOSING"
            };
            foreach (var root in roots)
                Assert.Equal(expectedRootRoles[root.Code], root.SystemRole);
            var systemRoles = template.Accounts.Select(x => x.SystemRole).Where(x => x is not null).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("SYSTEM_CLASS_CURRENT_ASSETS", systemRoles);
            Assert.Contains("SYSTEM_CLASS_NONCURRENT_ASSETS", systemRoles);
            Assert.Contains("SYSTEM_CLASS_FIXED_ASSETS", systemRoles);
            Assert.Contains("SYSTEM_CLASS_INVENTORY", systemRoles);
            Assert.Contains("SYSTEM_CLASS_CASH_EQUIVALENTS", systemRoles);
            Assert.Contains("SYSTEM_CLASS_CURRENT_LIABILITIES", systemRoles);
            Assert.Contains("SYSTEM_CLOSING_BALANCE_SHEET", systemRoles);
            Assert.All(template.Accounts.Where(x => !string.IsNullOrWhiteSpace(x.SystemRole)),
                account => Assert.False(account.Posting));

            var currentAssets = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_CURRENT_ASSETS");
            var noncurrentAssets = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_NONCURRENT_ASSETS");
            var fixedAssets = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_FIXED_ASSETS");
            var inventoryGroup = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_INVENTORY");
            var cashEquivalents = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_CASH_EQUIVALENTS");
            var closingRoot = template.Accounts.Single(x => x.SystemRole == "SYSTEM_ROOT_CLOSING");
            var balanceSheetFinal = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLOSING_BALANCE_SHEET");
            Assert.Equal(noncurrentAssets.Id, fixedAssets.ParentId);
            Assert.Equal(currentAssets.Id, inventoryGroup.ParentId);
            Assert.Equal(currentAssets.Id, cashEquivalents.ParentId);
            Assert.Equal(closingRoot.Id, balanceSheetFinal.ParentId);
            Assert.Contains(template.Accounts, x => x.ParentId == fixedAssets.Id && x.Posting);
            Assert.Contains(template.Accounts, x => x.ParentId == inventoryGroup.Id && x.Posting);
            Assert.Contains("SYSTEM_CLASS_NONCURRENT_LIABILITIES", systemRoles);
            Assert.Contains("SYSTEM_CLASS_EQUITY", systemRoles);
            Assert.Contains("SYSTEM_CLASS_COST_OF_SALES", systemRoles);
            Assert.Contains("SYSTEM_CLASS_INVENTORY", systemRoles);

            var byId = template.Accounts.ToDictionary(x => x.Id);
            Assert.All(template.Accounts.Where(x => x.ParentId.HasValue),
                account => Assert.Contains(account.ParentId!.Value, byId.Keys));

            Assert.Contains(template.Accounts, account =>
                account.Code == "29" && account.Type == "Equity" &&
                account.ParentId.HasValue &&
                byId[account.ParentId.Value].Code == "2" && !account.Posting);
        }

        var simple = CoaTemplateLoader.Load(Path.Combine(folder, "simple.shc"));
        Assert.Equal("Actifs", simple.Accounts.Single(x => x.Code == "1").Names["fr"]);
        var protectedRoles = simple.Accounts
            .Where(account => !string.IsNullOrWhiteSpace(account.SystemRole))
            .ToDictionary(account => account.Code, account => account.SystemRole, StringComparer.Ordinal);
        Assert.Equal("SYSTEM_ROOT_ASSETS", protectedRoles["1"]);
        Assert.Equal("SYSTEM_ROOT_LIABILITIES", protectedRoles["2"]);
        Assert.Equal("SYSTEM_CLASS_NONCURRENT_ASSETS", protectedRoles["11"]);
        Assert.Equal("SYSTEM_CLASS_FIXED_ASSETS", protectedRoles["110"]);
        Assert.Equal("SYSTEM_CLASS_CURRENT_ASSETS", protectedRoles["12"]);
        Assert.Equal("SYSTEM_CLASS_INVENTORY", protectedRoles["120"]);
        Assert.Equal("SYSTEM_CLASS_CASH_EQUIVALENTS", protectedRoles["13"]);
        Assert.Equal("SYSTEM_CLASS_CURRENT_LIABILITIES", protectedRoles["22"]);
        Assert.Equal("SYSTEM_CLOSING_BALANCE_SHEET", protectedRoles["63"]);
        Assert.Equal("SYSTEM_CLASS_NONCURRENT_LIABILITIES", protectedRoles["23"]);
        Assert.Equal("SYSTEM_CLASS_EQUITY", protectedRoles["29"]);
        Assert.Equal("SYSTEM_CLASS_COST_OF_SALES", protectedRoles["51"]);
    }

    [Fact]
    public void OperationalAccountRoles_AreUniqueAndCoverStandardPostingCycles()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Resources", "COA");
        var files = Directory.EnumerateFiles(folder, "*.shc").ToList();
        var requiredRoles = new[]
        {
            "SALES_REVENUE", "SALES_RETURNS", "SALES_DISCOUNTS", "OTHER_INCOME",
            "COGS", "PURCHASES", "PURCHASE_RETURNS", "PURCHASE_DISCOUNTS",
            "PURCHASE_PRICE_VARIANCE", "FOREIGN_EXCHANGE_LOSSES", "DEPRECIATION_EXPENSE",
            "SUPPLIER_ADVANCES"
        };

        foreach (var file in files)
        {
            var template = CoaTemplateLoader.Load(file);
            var duplicateRoles = template.Accounts
                .Where(account => !string.IsNullOrWhiteSpace(account.AccountRole))
                .GroupBy(account => account.AccountRole, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key);
            Assert.Empty(duplicateRoles);

            foreach (var role in requiredRoles)
            {
                var matches = template.Accounts.Where(x =>
                    string.Equals(x.AccountRole, role, StringComparison.OrdinalIgnoreCase)).ToList();
                Assert.Single(matches);
                Assert.True(matches[0].Posting);
            }
        }

        foreach (var file in files.Where(path =>
            Path.GetFileName(path).Equals("industrial.shc", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(path).Equals("job-orders.shc", StringComparison.OrdinalIgnoreCase)))
        {
            var template = CoaTemplateLoader.Load(file);
            foreach (var role in new[] { "WORK_IN_PROGRESS", "FINISHED_GOODS", "APPLIED_MANUFACTURING_OVERHEAD", "MANUFACTURING_VARIANCE" })
            {
                var account = Assert.Single(template.Accounts, x =>
                    string.Equals(x.AccountRole, role, StringComparison.OrdinalIgnoreCase));
                Assert.True(account.Posting);
            }
        }
    }

    [Fact]
    public void CommercialAndIndustrialTemplates_CoverKeyIfrsAccountClasses()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Resources", "COA");
        var fullTemplates = Directory.EnumerateFiles(folder, "*.shc")
            .Where(path => !Path.GetFileName(path).Equals("simple.shc", StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(path).Equals("profit-centers.shc", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal(12, fullTemplates.Count);
        foreach (var file in fullTemplates)
        {
            var template = CoaTemplateLoader.Load(file);
            var rows = CoCreateSvc.BuildCoaSeedRows(template);
            var byCode = rows.ToDictionary(row => row.Code, StringComparer.OrdinalIgnoreCase);

            Assert.Contains("1109", byCode.Keys);
            Assert.Contains("1290", byCode.Keys);
            Assert.Contains("2212", byCode.Keys);
            Assert.Contains("2304", byCode.Keys);
            Assert.Contains("2305", byCode.Keys);
            Assert.True(byCode["1109"].NameEn.Contains("Deferred Tax Assets", StringComparison.OrdinalIgnoreCase));
            Assert.True(byCode["1290"].NameEn.Contains("Expected Credit Losses", StringComparison.OrdinalIgnoreCase));
            Assert.True(byCode["2212"].NameEn.Contains("Contract Liabilities", StringComparison.OrdinalIgnoreCase));
            Assert.True(byCode["2304"].NameEn.Contains("Deferred Tax Liabilities", StringComparison.OrdinalIgnoreCase));
            Assert.True(byCode["2305"].NameEn.Contains("Employee Benefit", StringComparison.OrdinalIgnoreCase));

            var contractAsset = byCode.Values.Single(row => row.NameEn.Contains("Contract Assets", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("ASSET", contractAsset.AccountType);

            var deferredTaxExpense = byCode.Values.Single(row =>
                row.NameEn.Contains("Deferred Income Tax Expense", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("EXPENSE", deferredTaxExpense.AccountType);
        }

        foreach (var file in fullTemplates.Where(path =>
            Path.GetFileName(path).Equals("industrial.shc", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(path).Equals("job-orders.shc", StringComparison.OrdinalIgnoreCase)))
        {
            var rows = CoCreateSvc.BuildCoaSeedRows(CoaTemplateLoader.Load(file))
                .ToDictionary(row => row.Code, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("1210", rows.Keys);
            Assert.Contains("1211", rows.Keys);
            Assert.Contains("1212", rows.Keys);
            Assert.True(rows["1210"].NameEn.Contains("Raw Materials", StringComparison.OrdinalIgnoreCase));
            Assert.True(rows["1211"].NameEn.Contains("Work in Progress", StringComparison.OrdinalIgnoreCase));
            Assert.True(rows["1212"].NameEn.Contains("Finished Goods", StringComparison.OrdinalIgnoreCase));
        }

        var simple = CoCreateSvc.BuildCoaSeedRows(CoaTemplateLoader.Load(Path.Combine(folder, "simple.shc")));
        Assert.DoesNotContain(simple, row => row.Code == "1109" || row.Code == "1290" || row.Code == "2304" || row.Code == "2305");
    }

    [Fact]
    public void CoaSeedRows_PreserveDefaultFlagsAndEquityRoles()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Resources", "COA");
        var template = CoaTemplateLoader.Load(Path.Combine(folder, "simple.shc"));
        var rows = CoCreateSvc.BuildCoaSeedRows(template);

        Assert.True(rows.Single(x => x.Code == "131").IsDefault);
        Assert.True(rows.Single(x => x.Code == "132").IsDefault);
        Assert.True(rows.Single(x => x.Code == "1201").IsDefault);
        Assert.True(rows.Single(x => x.Code == "2903").IsDefault);
        Assert.True(rows.Single(x => x.Code == "5101").IsDefault);
        Assert.Equal("CASH", rows.Single(x => x.Code == "131").AccountRole);
        Assert.Equal("SALES_REVENUE", rows.Single(x => x.Code == "3101").AccountRole);
        Assert.Equal("SALES_RETURNS", rows.Single(x => x.Code == "3102").AccountRole);
        Assert.Equal("SALES_DISCOUNTS", rows.Single(x => x.Code == "3105").AccountRole);
        Assert.Equal("OTHER_INCOME", rows.Single(x => x.Code == "3106").AccountRole);
        Assert.Equal("COGS", rows.Single(x => x.Code == "5101").AccountRole);
        Assert.Equal("PURCHASES", rows.Single(x => x.Code == "4102").AccountRole);
        Assert.Equal("PURCHASE_RETURNS", rows.Single(x => x.Code == "4103").AccountRole);
        Assert.Equal("PURCHASE_DISCOUNTS", rows.Single(x => x.Code == "4105").AccountRole);
        Assert.Equal("PURCHASE_PRICE_VARIANCE", rows.Single(x => x.Code == "4104").AccountRole);
        Assert.Equal("FOREIGN_EXCHANGE_LOSSES", rows.Single(x => x.Code == "5209").AccountRole);
        Assert.Equal("DEPRECIATION_EXPENSE", rows.Single(x => x.Code == "5204").AccountRole);
        Assert.Equal("SUPPLIER_ADVANCES", rows.Single(x => x.Code == "1216").AccountRole);
        Assert.Equal("SHARE_CAPITAL", rows.Single(x => x.Code == "2901").AccountRole);
        Assert.Equal("OWNER_CURRENT", rows.Single(x => x.Code == "2902").AccountRole);
        Assert.Equal("RETAINED_EARNINGS", rows.Single(x => x.Code == "2903").AccountRole);
        Assert.Equal("63", rows.Single(x => x.Code == "131").ClosingCode);
        Assert.Equal("63", rows.Single(x => x.Code == "1101").ClosingCode);
        Assert.Equal("63", rows.Single(x => x.Code == "2903").ClosingCode);
        Assert.Equal("61", rows.Single(x => x.Code == "3101").ClosingCode);
        Assert.Equal("61", rows.Single(x => x.Code == "4102").ClosingCode);
        Assert.Equal("61", rows.Single(x => x.Code == "5101").ClosingCode);
        Assert.Equal("62", rows.Single(x => x.Code == "5201").ClosingCode);
        Assert.Equal("62", rows.Single(x => x.Code == "61").ClosingCode);
        Assert.Equal("63", rows.Single(x => x.Code == "1").ClosingCode);
        Assert.Equal("63", rows.Single(x => x.Code == "2").ClosingCode);
        Assert.Equal("61", rows.Single(x => x.Code == "3").ClosingCode);
        Assert.Equal("61", rows.Single(x => x.Code == "4").ClosingCode);
        Assert.Equal("62", rows.Single(x => x.Code == "5").ClosingCode);
        Assert.Equal("63", rows.Single(x => x.Code == "12").ClosingCode);
        Assert.Equal("63", rows.Single(x => x.Code == "29").ClosingCode);
        Assert.Equal("61", rows.Single(x => x.Code == "51").ClosingCode);
        Assert.Equal("62", rows.Single(x => x.Code == "52").ClosingCode);
        Assert.All(rows.Where(x => x.PostingMode == "Postable"),
            row => Assert.False(string.IsNullOrWhiteSpace(row.ClosingCode)));
    }

    [Fact]
    public async Task PostingAccounts_InheritFinalAccountAndRejectPostingParents()
    {
        using var db = await SeededCompanyAsync();
        Seed("6", null, "Closing Accounts", "Summary", systemRole: "SYSTEM_ROOT_CLOSING");
        Seed("63", "6", "Statement of Financial Position", "Summary", systemRole: "SYSTEM_CLOSING_BALANCE_SHEET");

        var cashGroup = AccRepo.FindByCode("13") ?? throw new InvalidOperationException("Cash group was not seeded.");
        AccRepo.Save(cashGroup, cashGroup with { ClosingCode = "63" }, false);

        Seed("133", "13", "Cashbox 3", "Postable");
        Assert.Equal("63", AccRepo.FindByCode("133")?.ClosingCode);

        Assert.Throws<InvalidOperationException>(() =>
            Seed("1311", "131", "Invalid child account", "Postable"));
        Assert.Throws<InvalidOperationException>(() =>
            Seed("64", "6", "Invalid closing-root child", "Postable"));
    }

    [Fact]
    public async Task CompanyFinancialDefaults_SeedReportLinesAndAccountMappings()
    {
        using var db = await SeededCompanyAsync();
        using var connection = new SqliteConnection(db.ConnectionString);
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction();

        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT account_code, CAST(account_id AS TEXT) FROM chart_of_accounts WHERE company_id = $company;";
            read.Parameters.AddWithValue("$company", db.CompanyId.ToString("D"));
            using var reader = read.ExecuteReader();
            while (reader.Read())
                ids[reader.GetString(0)] = reader.GetString(1);
        }

        void UpdateAccount(string code, string? systemRole = null, string? parentCode = null, string? accountRole = null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE chart_of_accounts
                SET system_role = COALESCE($systemRole, system_role),
                    parent_account_id = CASE WHEN $setParent = 1 THEN $parentId ELSE parent_account_id END,
                    account_role = COALESCE($accountRole, account_role)
                WHERE company_id = $company AND account_code = $code;
                """;
            command.Parameters.AddWithValue("$systemRole", (object?)systemRole ?? DBNull.Value);
            command.Parameters.AddWithValue("$setParent", parentCode is null ? 0 : 1);
            command.Parameters.AddWithValue("$parentId", parentCode is null ? DBNull.Value : ids[parentCode]);
            command.Parameters.AddWithValue("$accountRole", (object?)accountRole ?? DBNull.Value);
            command.Parameters.AddWithValue("$company", db.CompanyId.ToString("D"));
            command.Parameters.AddWithValue("$code", code);
            command.ExecuteNonQuery();
        }

        void AddAccount(string code, string name, string type, string? parentCode,
            bool postable, string? accountRole = null, string? systemRole = null)
        {
            var id = Guid.NewGuid().ToString("D");
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO chart_of_accounts
                    (account_id, company_id, account_code, account_name, name_ar, account_type,
                     account_role, system_role, parent_account_id, is_postable, is_active,
                     is_deleted, is_default, risk, cost_center_mode)
                VALUES
                    ($id, $company, $code, $name, $name, $type, $role, $systemRole,
                     $parent, $postable, 1, 0, 0, 'Low', 'Unspecified');
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$company", db.CompanyId.ToString("D"));
            command.Parameters.AddWithValue("$code", code);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$type", type);
            command.Parameters.AddWithValue("$role", accountRole ?? string.Empty);
            command.Parameters.AddWithValue("$systemRole", (object?)systemRole ?? DBNull.Value);
            command.Parameters.AddWithValue("$parent", parentCode is null ? DBNull.Value : ids[parentCode]);
            command.Parameters.AddWithValue("$postable", postable ? 1 : 0);
            command.ExecuteNonQuery();
            ids[code] = id;
        }

        AddAccount("1", "Assets", "ASSET", null, false, systemRole: "SYSTEM_ROOT_ASSETS");
        AddAccount("11", "Non-current Assets", "ASSET", "1", false, systemRole: "SYSTEM_CLASS_NONCURRENT_ASSETS");
        AddAccount("110", "Fixed Assets", "ASSET", "11", false, systemRole: "SYSTEM_CLASS_FIXED_ASSETS");
        AddAccount("1101", "Equipment", "ASSET", "110", true);
        AddAccount("12", "Current Assets", "ASSET", "1", false, systemRole: "SYSTEM_CLASS_CURRENT_ASSETS");
        AddAccount("120", "Inventories", "ASSET", "12", false, systemRole: "SYSTEM_CLASS_INVENTORY");
        AddAccount("1203", "Inventory", "ASSET", "120", true);
        UpdateAccount("13", "SYSTEM_CLASS_CASH_EQUIVALENTS", "12");
        UpdateAccount("131", accountRole: "CASH");
        UpdateAccount("132", accountRole: "BANK");

        AddAccount("2", "Liabilities", "LIABILITY", null, false, systemRole: "SYSTEM_ROOT_LIABILITIES");
        AddAccount("22", "Current Liabilities", "LIABILITY", "2", false, systemRole: "SYSTEM_CLASS_CURRENT_LIABILITIES");
        AddAccount("2201", "Trade Payables", "LIABILITY", "22", true);
        AddAccount("29", "Equity", "EQUITY", "2", false, systemRole: "SYSTEM_CLASS_EQUITY");
        AddAccount("2901", "Share Capital", "EQUITY", "29", true, "SHARE_CAPITAL");
        AddAccount("2903", "Retained Earnings", "EQUITY", "29", true, "RETAINED_EARNINGS");

        AddAccount("3", "Net Revenue", "REVENUE", null, false, systemRole: "SYSTEM_ROOT_NET_REVENUE");
        AddAccount("3101", "Sales", "REVENUE", "3", true);
        UpdateAccount("4", "SYSTEM_ROOT_NET_PURCHASES");
        UpdateAccount("5", "SYSTEM_ROOT_GENERAL_EXPENSES");
        AddAccount("5215", "Finance Costs and Interest", "EXPENSE", "5", true);
        AddAccount("5216", "Income Tax Expense", "EXPENSE", "5", true);
        AddAccount("5218", "Zakat Expense", "EXPENSE", "5", true);
        AddAccount("51", "Cost of Sales", "EXPENSE", "5", false, systemRole: "SYSTEM_CLASS_COST_OF_SALES");
        AddAccount("1208", "Short-term Investments", "ASSET", "12", true);
        AddAccount("2207", "Short-term Loans", "LIABILITY", "22", true);
        AddAccount("2213", "Current Lease Liabilities", "LIABILITY", "22", true);
        AddAccount("3106", "Other Income", "REVENUE", "3", true);
        AddAccount("3107", "Gain on Disposal of Assets", "REVENUE", "3", true);
        AddAccount("1109", "Deferred Tax Assets", "ASSET", "11", true);
        AddAccount("23", "Non-current Liabilities", "LIABILITY", "2", false, systemRole: "SYSTEM_CLASS_NONCURRENT_LIABILITIES");
        AddAccount("2304", "Deferred Tax Liabilities", "LIABILITY", "23", true);
        AddAccount("2305", "Employee Benefit Obligations", "LIABILITY", "23", true);
        AddAccount("5101", "Cost of Goods Sold", "EXPENSE", "51", true);
        AddAccount("6", "Closing Accounts", "EXPENSE", null, false, systemRole: "SYSTEM_ROOT_CLOSING");
        AddAccount("61", "Trading Account", "EXPENSE", "6", false, systemRole: "SYSTEM_CLOSING_TRADING");
        AddAccount("62", "Profit and Loss Account", "EXPENSE", "6", false, systemRole: "SYSTEM_CLOSING_PROFIT_AND_LOSS");

        await CoCreateSvc.SeedFinancialStatementDefaultsAsync(
            connection, transaction, db.CompanyId, isPostgreSql: false);
        transaction.Commit();

        Assert.Equal(32L, ScalarLong(connection, "SELECT COUNT(*) FROM financial_statement_lines;"));
        Assert.Equal(7L, ScalarLong(connection, "SELECT COUNT(*) FROM system_report_catalog;"));
        Assert.True(ScalarLong(connection, "SELECT COUNT(*) FROM financial_statement_account_map;") >= 10);
        Assert.True(ScalarLong(connection, "SELECT COUNT(*) FROM cash_flow_account_map;") >= 8);
        Assert.True(ScalarLong(connection, "SELECT COUNT(*) FROM closing_account_map;") >= 6);

        string ScalarText(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
        }

        Assert.Equal("CURRENT_ASSETS", ScalarText($"SELECT m.line_code FROM financial_statement_account_map m WHERE m.account_id = '{ids["131"]}' AND m.statement_code = 'SFP';"));
        Assert.Equal("OTHER_CHANGES", ScalarText($"SELECT m.line_code FROM financial_statement_account_map m WHERE m.account_id = '{ids["2903"]}' AND m.statement_code = 'SOCE';"));
        Assert.True(RptRun.IsSource("GL.CLASSIFIED_TRIAL_BALANCE"));
        Assert.Equal(0L, ScalarLong(connection, $"SELECT COUNT(*) FROM cash_flow_account_map WHERE account_id = '{ids["131"]}';"));
        Assert.Equal("INVESTING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = '{ids["1101"]}';"));
        Assert.Equal("OPERATING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = '{ids["1203"]}';"));
        Assert.Equal("DIRECT", ScalarText($"SELECT method_code FROM cash_flow_account_map WHERE account_id = '{ids["3101"]}';"));
        Assert.Equal("PURCHASES", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = '{ids["41"]}' AND statement_code = 'PL';"));
        Assert.Equal("COST_OF_SALES", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = '{ids["5101"]}' AND statement_code = 'PL';"));
        Assert.Equal("OPERATING", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = '{ids["52"]}' AND statement_code = 'PL';"));
        Assert.Equal("FINANCING", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = (SELECT account_id FROM chart_of_accounts WHERE company_id = '{db.CompanyId:D}' AND account_code = '5215') AND statement_code = 'PL';"));
        Assert.Equal("INCOME_TAX", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = (SELECT account_id FROM chart_of_accounts WHERE company_id = '{db.CompanyId:D}' AND account_code = '5216') AND statement_code = 'PL';"));
        Assert.Equal("FINANCING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = (SELECT account_id FROM chart_of_accounts WHERE company_id = '{db.CompanyId:D}' AND account_code = '5215');"));
        Assert.Equal("OPERATING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = (SELECT account_id FROM chart_of_accounts WHERE company_id = '{db.CompanyId:D}' AND account_code = '5216');"));
        Assert.Equal("OPERATING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = (SELECT account_id FROM chart_of_accounts WHERE company_id = '{db.CompanyId:D}' AND account_code = '1109');"));
        Assert.Equal("OPERATING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = (SELECT account_id FROM chart_of_accounts WHERE company_id = '{db.CompanyId:D}' AND account_code = '2304');"));
        Assert.Equal("OPERATING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = (SELECT account_id FROM chart_of_accounts WHERE company_id = '{db.CompanyId:D}' AND account_code = '2305');"));
        Assert.Equal("INVESTING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = '{ids["1208"]}';"));
        Assert.Equal("FINANCING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = '{ids["2207"]}';"));
        Assert.Equal("FINANCING", ScalarText($"SELECT activity_code FROM cash_flow_account_map WHERE account_id = '{ids["2213"]}';"));
        Assert.Equal("OPERATING", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = '{ids["3106"]}' AND statement_code = 'PL';"));
        Assert.Equal("OPERATING", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = '{ids["3107"]}' AND statement_code = 'PL';"));
        Assert.Equal("OPERATING", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = '{ids["5218"]}' AND statement_code = 'PL';"));
        Assert.Equal("OWNER_CONTRIBUTIONS", ScalarText($"SELECT line_code FROM financial_statement_account_map WHERE account_id = '{ids["2901"]}' AND statement_code = 'SOCE';"));
        Assert.Equal("RETAINED_EARNINGS", ScalarText($"SELECT closing_role FROM closing_account_map WHERE account_id = '{ids["2903"]}';"));
        Assert.Equal("INCOME_SUMMARY", ScalarText($"SELECT closing_role FROM closing_account_map WHERE account_id = '{ids["62"]}';"));
    }


    [Fact]
    public async Task FinancialReports_ReflectAccountStatementAndClosingMappings()
    {
        using var db = await SeededCompanyAsync();
        await PostTwoEntriesAsync(db);

        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO financial_statement_account_map
                    (company_id, account_id, statement_code, line_code, sign_multiplier, include_descendants, is_active)
                SELECT company_id, account_id, 'SFP', 'CURRENT_ASSETS', 1, 0, 1
                FROM chart_of_accounts WHERE company_id = $company AND account_code = '131';
                INSERT INTO financial_statement_account_map
                    (company_id, account_id, statement_code, line_code, sign_multiplier, include_descendants, is_active)
                SELECT company_id, account_id, 'PL', 'COST_OF_SALES', 1, 0, 1
                FROM chart_of_accounts WHERE company_id = $company AND account_code = '41';
                INSERT INTO financial_statement_account_map
                    (company_id, account_id, statement_code, line_code, sign_multiplier, include_descendants, is_active)
                SELECT company_id, account_id, 'PL', 'OPERATING', 1, 0, 1
                FROM chart_of_accounts WHERE company_id = $company AND account_code = '52';
                INSERT INTO closing_account_map(company_id, account_id, closing_role, is_active)
                SELECT company_id, account_id, 'EXPENSE', 1
                FROM chart_of_accounts WHERE company_id = $company AND account_code = '41';
                INSERT INTO closing_account_map(company_id, account_id, closing_role, is_active)
                SELECT company_id, account_id, 'EXPENSE', 1
                FROM chart_of_accounts WHERE company_id = $company AND account_code = '52';
                INSERT INTO cash_flow_account_map
                    (company_id, account_id, statement_code, activity_code, line_code, method_code, sign_multiplier, is_active)
                SELECT company_id, account_id, 'CF', 'OPERATING', 'OPERATING', 'DIRECT', 1, 1
                FROM chart_of_accounts WHERE company_id = $company AND account_code IN ('41', '52');
                """;
            command.Parameters.AddWithValue("$company", db.CompanyId.ToString("D"));
            await command.ExecuteNonQueryAsync();
        }

        var income = await RptQuery.IncomeStatementAsync(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), CancellationToken.None);
        Assert.Equal("COST_OF_SALES", Convert.ToString(income.Single(row => (string)row["Code"]! == "41")["LineCode"], CultureInfo.InvariantCulture));
        Assert.Equal("OPERATING", Convert.ToString(income.Single(row => (string)row["Code"]! == "52")["LineCode"], CultureInfo.InvariantCulture));

        var balance = await RptQuery.BalanceSheetAsync(new DateTime(2026, 12, 31), CancellationToken.None);
        Assert.Equal("CURRENT_ASSETS", Convert.ToString(balance.Single(row => (string)row["Code"]! == "131")["LineCode"], CultureInfo.InvariantCulture));

        var closing = await RptQuery.ClosingAccountsAsync(CancellationToken.None);
        Assert.Equal("EXPENSE", Convert.ToString(closing.Single(row => (string)row["AccountCode"]! == "41")["ClosingRole"], CultureInfo.InvariantCulture));

        var classified = await RptQuery.ClassifiedTrialBalanceAsync(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), CancellationToken.None);
        Assert.Equal("CURRENT_ASSETS", Convert.ToString(classified.Single(row => (string)row["Code"]! == "131")["SfpLine"], CultureInfo.InvariantCulture));
        Assert.Equal("COST_OF_SALES", Convert.ToString(classified.Single(row => (string)row["Code"]! == "41")["ProfitLossLine"], CultureInfo.InvariantCulture));
        Assert.Equal("OPERATING", Convert.ToString(classified.Single(row => (string)row["Code"]! == "41")["CashFlowActivity"], CultureInfo.InvariantCulture));
        Assert.False(Convert.ToBoolean(classified.Single(row => (string)row["Code"]! == "131")["HasUnmappedClassification"], CultureInfo.InvariantCulture));
        Assert.False(Convert.ToBoolean(classified.Single(row => (string)row["Code"]! == "41")["HasUnmappedClassification"], CultureInfo.InvariantCulture));
        Assert.False(Convert.ToBoolean(classified.Single(row => (string)row["Code"]! == "52")["HasUnmappedClassification"], CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("GL.TRIAL_BALANCE")]
    [InlineData("GL.STATEMENT_OF_FINANCIAL_POSITION")]
    [InlineData("GL.PROFIT_OR_LOSS")]
    [InlineData("GL.CASH_FLOW")]
    [InlineData("GL.CHANGES_IN_EQUITY")]
    [InlineData("GL.FISCAL_CLOSING")]
    public void FinancialReportCatalogSources_AreRegistered(string sourceKey)
    {
        Assert.True(RptRun.IsSource(sourceKey));
    }

    private const string Actor = "coa-test";
    private const string CompanyCode = "CT1";

    [Fact]
    public async Task FreshCompany_UiChart_JournalSavesAndPosts()
    {
        using var db = await SeededCompanyAsync();
        var journalStore = new ShouTech.Infrastructure.JournalRepository("SQLite", db.ConnectionString);
        var journal = new JournalService(journalStore);

        var companyId = await journalStore.ResolveCompanyIdAsync(CompanyCode);
        Assert.Equal(db.CompanyId, companyId);

        // The exact pre-fix failure: code 131 is visible in CoaWin (seeded
        // through AccRepo below) but ResolveAccountIdAsync threw
        // "Account code '131' is missing..." because it read the other table.
        var cashId = await journalStore.ResolveAccountIdAsync(companyId, "131");
        var salesId = await journalStore.ResolveAccountIdAsync(companyId, "41");

        var entryId = await journal.CreateDraftAsync(
            companyId, new DateOnly(2026, 3, 10), "Unification sale", Actor,
            new[]
            {
                new JournalLineRequest(cashId, 1000m, 0m),
                new JournalLineRequest(salesId, 0m, 1000m)
            },
            documentNumber: "JV-CT-1");
        await journal.PostAsync(entryId, Actor);

        var loaded = await journal.FindByDocumentNumberAsync(companyId, "JV-CT-1");
        Assert.NotNull(loaded);
        Assert.Equal(JournalEntryStatus.Posted, loaded!.Status);
        Assert.Equal("131", loaded.Lines[0].AccountCode);
        Assert.Equal(1000m, loaded.Lines[0].Debit);
    }

    [Fact]
    public async Task Reports_ComputeFromPostedLines()
    {
        using var db = await SeededCompanyAsync();
        await PostTwoEntriesAsync(db);

        var tb = await RptQuery.TrialBalanceAsync(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), CancellationToken.None);
        var cash = tb.Single(r => (string)r["Code"]! == "131");
        Assert.Equal(1000m, Dec(cash["Debit"]));
        Assert.Equal(250m, Dec(cash["Credit"]));
        Assert.Equal(750m, Dec(cash["Balance"]));
        Assert.Equal(tb.Sum(r => Dec(r["Debit"])), tb.Sum(r => Dec(r["Credit"])));

        // The pre-fix Trial Balance ignored its dates; a June-only window
        // must now be all zeros.
        var june = await RptQuery.TrialBalanceAsync(new DateTime(2026, 6, 1), new DateTime(2026, 6, 30), CancellationToken.None);
        Assert.All(june, r => Assert.Equal(0m, Dec(r["Debit"])));

        var bs = await RptQuery.BalanceSheetAsync(new DateTime(2026, 12, 31), CancellationToken.None);
        Assert.Equal(750m, Dec(bs.Single(r => (string)r["Code"]! == "131")["Amount"]));

        var pl = await RptQuery.IncomeStatementAsync(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), CancellationToken.None);
        Assert.Equal(1000m, Dec(pl.Single(r => (string)r["Code"]! == "41")["Amount"]));
        Assert.Equal(250m, Dec(pl.Single(r => (string)r["Code"]! == "52")["Amount"]));

        var stmt = await RptQuery.AccountStatementAsync("131", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), CancellationToken.None);
        Assert.Equal(2, stmt.Count);
        Assert.Equal(new[] { "JRN-1", "JRN-2" }, stmt.Select(r => (string)r["DocNo"]!).ToArray());
    }

    [Fact]
    public async Task ReversedPair_NetsToZero_InFinanceReportsAndChartBalances()
    {
        // Stage 3: reversal marks the original Reversed (status 2) and
        // posts a compensating entry (status 1). Finance aggregates
        // must count BOTH; status-1-only queries showed the reversal
        // leg alone (negative revenue, understated cash).
        using var db = await SeededCompanyAsync();
        var store = new ShouTech.Infrastructure.JournalRepository("SQLite", db.ConnectionString);
        var journal = new JournalService(store);
        var cash = await store.ResolveAccountIdAsync(db.CompanyId, "131");
        var sales = await store.ResolveAccountIdAsync(db.CompanyId, "41");
        var entry = await journal.CreateDraftAsync(
            db.CompanyId, new DateOnly(2026, 3, 10), "Sale to reverse", Actor,
            new[] { new JournalLineRequest(cash, 400m, 0m), new JournalLineRequest(sales, 0m, 400m) },
            documentNumber: "JV-CT-REV");
        await journal.PostAsync(entry, Actor);
        await journal.ReverseAsync(entry, Actor);

        var pl = await RptQuery.IncomeStatementAsync(
            new DateTime(2026, 3, 1), new DateTime(2026, 3, 31), CancellationToken.None);
        Assert.Empty(pl);

        var stmt = await RptQuery.AccountStatementAsync(
            "131", new DateTime(2026, 3, 1), new DateTime(2026, 3, 31), CancellationToken.None);
        Assert.Equal(2, stmt.Count);
        Assert.Equal(0m, stmt.Sum(r => Dec(r["Debit"]) - Dec(r["Credit"])));

        var cashPos = await RptQuery.CashPositionAsync(new DateTime(2026, 3, 31), CancellationToken.None);
        Assert.Equal(0m, Dec(cashPos.Single()["Balance"]));

        var chartCash = AccRepo.LoadAll().Single(x => x.Code == "131");
        Assert.Equal(400m, chartCash.Debit);
        Assert.Equal(400m, chartCash.Credit);
        Assert.Equal(0m, chartCash.Balance);
    }

    [Fact]
    public async Task AccRecBalances_AreComputedFromPostedLines_NotStored()
    {
        using var db = await SeededCompanyAsync();
        await PostTwoEntriesAsync(db);

        var cash = AccRepo.LoadAll().Single(x => x.Code == "131");
        Assert.Equal(1000m, cash.Debit);
        Assert.Equal(250m, cash.Credit);
        Assert.Equal(750m, cash.Balance);

        var banks = AccRepo.LoadAll().Single(x => x.Code == "132");
        Assert.Equal(0m, banks.Balance);
    }

    [Fact]
    public async Task LifecycleGuard_BlocksPostedAccount_AllowsUnusedAccount()
    {
        using var db = await SeededCompanyAsync();
        await PostTwoEntriesAsync(db);

        var cash = AccRepo.LoadAll().Single(x => x.Code == "131");
        var guard = AccRepo.CheckLifecycle(cash);
        Assert.False(guard.CanDelete);
        Assert.False(guard.CanDisable);
        Assert.Throws<InvalidOperationException>(() => AccRepo.Delete(cash));

        var banks = AccRepo.LoadAll().Single(x => x.Code == "132");
        var free = AccRepo.CheckLifecycle(banks);
        Assert.True(free.CanDelete, string.Join(";", free.Reasons));
        AccRepo.Delete(banks);
        Assert.DoesNotContain(AccRepo.LoadAll(), x => x.Code == "132");
    }

    [Fact]
    public async Task AccRepo_RoundTrip_PreservesTypeParentAndFlags()
    {
        using var db = await SeededCompanyAsync();

        var rows = AccRepo.LoadAll();
        var group = rows.Single(x => x.Code == "13");
        Assert.Equal("Summary", group.PostingMode);
        var cash = rows.Single(x => x.Code == "131");
        Assert.Equal("13", cash.ParentCode);
        Assert.True(cash.Reconcile);

        // Renumbering the group renumbers descendants' codes while the
        // Guid parent link keeps them attached (no orphaned children).
        var renamed = group with { Code = "18" };
        AccRepo.Save(group, renamed, renumberDescendants: true);
        var after = AccRepo.LoadAll();
        Assert.Contains(after, x => x.Code == "18");
        Assert.Equal("18", after.Single(x => x.Code == "181").ParentCode);
        Assert.Equal("18", after.Single(x => x.Code == "182").ParentCode);
    }

    [Fact]
    public async Task SettlementAccounts_ResolveByRole_NotFixedAccountNumbers()
    {
        using var db = await SeededCompanyAsync();

        var rows = AccRepo.LoadAll();
        var cash = rows.Single(x => x.Code == "131");
        var bank = rows.Single(x => x.Code == "132");

        AccRepo.Save(cash, cash with
        {
            Code = "139",
            AccountRole = "CASH",
            IsDefault = true
        }, renumberDescendants: false);

        AccRepo.Save(bank, bank with
        {
            Code = "138",
            AccountRole = "BANK"
        }, renumberDescendants: false);

        var loadedCash = AccRepo.LoadAll().Single(x => x.Code == "139");
        var loadedBank = AccRepo.LoadAll().Single(x => x.Code == "138");
        Assert.Equal("CASH", loadedCash.AccountRole);
        Assert.Equal("BANK", loadedBank.AccountRole);
        Assert.StartsWith("139", AccRepo.ResolveCashAccount());
        Assert.StartsWith("138", AccRepo.ResolveBankAccount());
    }

    [Fact]
    public async Task Migration_LeavesOneChartStore_AndDoubleRunIsIdempotent()
    {
        var root = Path.Combine(Path.GetTempPath(), "coa-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "coa.db");
        try
        {
            Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", dbPath)).Success);
            Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", dbPath)).Success);

            using var connection = new SqliteConnection($"Data Source={dbPath};");
            connection.Open();
            Assert.Equal(0L, ScalarLong(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='accounts'"));
            Assert.Equal(1L, ScalarLong(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='chart_of_accounts'"));
            var columns = new List<string>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info(chart_of_accounts);";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) columns.Add(reader.GetString(1));
            }
            Assert.Contains("name_ar", columns);
            Assert.Contains("tax_rate", columns);
            Assert.DoesNotContain("balance", columns);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    // ------------------------------------------------------------ seeding

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public required Guid CompanyId { get; init; }
        public string ConnectionString => $"Data Source={DbPath};";

        public void Dispose()
        {
            AppState.ClearCompany();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    /// <summary>
    /// A fresh company the way the app creates one: migrated database,
    /// companies row, fiscal year WITH monthly periods
    /// (AccountingStructureRepository — the same engine Company creation's
    /// period seeding mirrors), and the chart seeded through AccRepo, the
    /// exact writer CoaWin/AccCard/company creation use after Step 2.
    /// </summary>
    private static async Task<TestDb> SeededCompanyAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "coa-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "coa.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";

        Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", dbPath)).Success);
        PointAppAt(dbPath);
        AppState.SetCompany(CompanyCode, "Unification Test Co", "Unification Test Co");

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ($id, $code, 'Unification Test Co', 'Unification Test Co');";
            cmd.Parameters.AddWithValue("$id", companyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", CompanyCode);
            cmd.ExecuteNonQuery();
        }

        var structure = new ShouTech.Infrastructure.AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);

        Seed("13", null, "Cash & Cash Equivalents", "Summary", systemRole: "SYSTEM_CLASS_CASH_EQUIVALENTS");
        Seed("131", "13", "Cash", "Postable", reconcile: true, accountRole: "CASH");
        Seed("132", "13", "Banks", "Postable", accountRole: "BANK");
        Seed("4", null, "Revenue", "Summary");
        Seed("41", "4", "Sales", "Postable");
        Seed("5", null, "Expenses", "Summary");
        Seed("52", "5", "Rent", "Postable");

        return new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
    }

    private static void Seed(
        string code, string? parent, string name, string postingMode, bool reconcile = false,
        string? closingCode = null, string? systemRole = null, string? accountRole = null)
    {
        AccRepo.Save(null, new AccRepo.AccRec(
            string.Empty, code, parent, name, name, postingMode, "Active", "Low", "Unspecified",
            reconcile, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m,
            ClosingCode: closingCode, SystemRole: systemRole, AccountRole: accountRole),
            renumberDescendants: false);
    }

    private static async Task PostTwoEntriesAsync(TestDb db)
    {
        var store = new ShouTech.Infrastructure.JournalRepository("SQLite", db.ConnectionString);
        var journal = new JournalService(store);
        var cash = await store.ResolveAccountIdAsync(db.CompanyId, "131");
        var sales = await store.ResolveAccountIdAsync(db.CompanyId, "41");
        var rent = await store.ResolveAccountIdAsync(db.CompanyId, "52");

        var sale = await journal.CreateDraftAsync(
            db.CompanyId, new DateOnly(2026, 3, 10), "Sale", Actor,
            new[] { new JournalLineRequest(cash, 1000m, 0m), new JournalLineRequest(sales, 0m, 1000m) },
            documentNumber: "JV-CT-1");
        await journal.PostAsync(sale, Actor);

        var rentEntry = await journal.CreateDraftAsync(
            db.CompanyId, new DateOnly(2026, 3, 11), "Rent", Actor,
            new[] { new JournalLineRequest(rent, 250m, 0m), new JournalLineRequest(cash, 0m, 250m) },
            documentNumber: "JV-CT-2");
        await journal.PostAsync(rentEntry, Actor);
    }

    private static void PointAppAt(string sqlitePath)
    {
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = sqlitePath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
    }

    private static decimal Dec(object? value)
        => value is null ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static long ScalarLong(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
