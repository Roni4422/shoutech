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
        Assert.Equal(16, files.Count);

        foreach (var file in files)
        {
            var template = CoaTemplateLoader.Load(file);
            var roots = template.Accounts.Where(x => x.ParentId is null)
                .OrderBy(x => int.Parse(x.Code, CultureInfo.InvariantCulture))
                .ToList();

            Assert.Equal(new[] { "1", "2", "3", "4", "5", "6" }, roots.Select(x => x.Code));
            Assert.All(roots, root => Assert.False(root.Posting));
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
            Assert.All(template.Accounts.Where(x => !string.IsNullOrWhiteSpace(x.SystemRole)),
                account => Assert.False(account.Posting));

            var currentAssets = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_CURRENT_ASSETS");
            var noncurrentAssets = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_NONCURRENT_ASSETS");
            var fixedAssets = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_FIXED_ASSETS");
            var inventoryGroup = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_INVENTORY");
            var cashEquivalents = template.Accounts.Single(x => x.SystemRole == "SYSTEM_CLASS_CASH_EQUIVALENTS");
            Assert.Equal(noncurrentAssets.Id, fixedAssets.ParentId);
            Assert.Equal(currentAssets.Id, inventoryGroup.ParentId);
            Assert.Equal(currentAssets.Id, cashEquivalents.ParentId);
            if (!string.Equals(template.TemplateCode, "EMPTY", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Contains(template.Accounts, x => x.ParentId == fixedAssets.Id && x.Posting);
                Assert.Contains(template.Accounts, x => x.ParentId == inventoryGroup.Id && x.Posting);
            }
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
        Assert.Equal("SYSTEM_CLASS_NONCURRENT_LIABILITIES", protectedRoles["23"]);
        Assert.Equal("SYSTEM_CLASS_EQUITY", protectedRoles["29"]);
        Assert.Equal("SYSTEM_CLASS_COST_OF_SALES", protectedRoles["51"]);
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

        Seed("13", null, "Cash & Cash Equivalents", "Summary");
        Seed("131", "13", "Cash", "Postable", reconcile: true);
        Seed("132", "13", "Banks", "Postable");
        Seed("4", null, "Revenue", "Summary");
        Seed("41", "4", "Sales", "Postable");
        Seed("5", null, "Expenses", "Summary");
        Seed("52", "5", "Rent", "Postable");

        return new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
    }

    private static void Seed(string code, string? parent, string name, string postingMode, bool reconcile = false)
    {
        AccRepo.Save(null, new AccRepo.AccRec(
            string.Empty, code, parent, name, name, postingMode, "Active", "Low", "Unspecified",
            reconcile, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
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
