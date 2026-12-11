using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// COA account-type cluster: template seeding must carry the template's
/// own type (2101/2104 equity, 301/302 revenue, 401/402 + 505/508
/// expense, 1190 contra-asset) instead of deriving it from the code's
/// first digit; save/renumber must preserve the stored type; a new child
/// inherits its parent's type; migration 175 repairs already-seeded
/// companies narrowly (wrong derived type + template name only) and
/// seeds Retained Earnings 2104 where the equity group exists without
/// it. Opening-balance equity is the canonical 2104, not the
/// non-template "32".
/// </summary>
public sealed class CoaAccountTypeTests
{
    [Theory]
    [InlineData("Asset", "ASSET")]
    [InlineData("ContraAsset", "ASSET")]
    [InlineData("Liability", "LIABILITY")]
    [InlineData("Equity", "EQUITY")]
    [InlineData("Revenue", "REVENUE")]
    [InlineData("Expense", "EXPENSE")]
    [InlineData("Purchase", "EXPENSE")]
    [InlineData("CostOfSales", "EXPENSE")]
    [InlineData("EQUITY", "EQUITY")]
    [InlineData(" contra_asset ", "ASSET")]
    [InlineData("Group", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeAccountType_MapsTemplateTokens(string? raw, string? expected)
        => Assert.Equal(expected, AccRepo.NormalizeAccountType(raw));

    [Fact]
    public void OpeningBalanceEquity_IsCanonicalRetainedEarnings()
    {
        Assert.Equal("2104", GlAccounts.OpeningBalanceEquity);
        Assert.Equal("2104", GlAccounts.RetainedEarnings);
    }

    [Fact]
    public async Task CompanySeeding_CarriesTemplateAccountTypes()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(), $"shoutech-coa-seed-{Guid.NewGuid():N}.db");
        try
        {
            var migration = await SchemaMigrator.ApplyAllAsync(
                "sqlite", $"Data Source={databasePath};");
            Assert.True(migration.Success, migration.Message);

            var record = new StoredCoRec
            {
                CompanyId = Guid.NewGuid(),
                Code = "COA-TYPE",
                Name = "COA Type Co",
                NameEn = "COA Type Co",
                CurrencyCode = "SAR",
                LanguageCode = "en",
                FiscalYearStart = new DateTime(2026, 1, 1),
                FiscalYearEnd = new DateTime(2026, 12, 31),
                AdminUsername = "admin",
                AdminPasswordHash = "test-hash",
                AdminPasswordSalt = "test-salt",
                AdminFullName = "Test Admin"
            };
            var request = new NewCoReq { DatabaseProvider = "SQLite", DbPath = databasePath };
            var template = CoaTemplatesSvc.LoadDefault();
            Assert.NotNull(template);
            var saveMethod = typeof(CoCreateSvc).GetMethod(
                "TrySaveToDatabaseAsync", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(saveMethod);
            var saveTask = (Task<bool>)saveMethod!.Invoke(
                null, new object[] { record, request, template! })!;
            Assert.True(await saveTask);

            await using var connection = new SqliteConnection($"Data Source={databasePath};");
            await connection.OpenAsync();
            async Task<string?> TypeOf(string code)
            {
                await using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT account_type FROM chart_of_accounts WHERE account_code = $code;";
                command.Parameters.AddWithValue("$code", code);
                return Convert.ToString(
                    await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            }

            Assert.Equal("EQUITY", await TypeOf("2101"));
            Assert.Equal("EQUITY", await TypeOf("2104"));
            Assert.Equal("REVENUE", await TypeOf("301"));
            Assert.Equal("REVENUE", await TypeOf("302"));
            Assert.Equal("EXPENSE", await TypeOf("401"));
            Assert.Equal("EXPENSE", await TypeOf("402"));
            Assert.Equal("EXPENSE", await TypeOf("505"));
            Assert.Equal("EXPENSE", await TypeOf("508"));
            Assert.Equal("ASSET", await TypeOf("1190"));
            Assert.Equal("ASSET", await TypeOf("131"));
            Assert.Equal("LIABILITY", await TypeOf("2201"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task EmptyTemplateSeeding_GainsRetainedEarnings2104()
    {
        // The empty template carries the equity group (21) but no 2104,
        // and migration 175 has already run before a new company is
        // seeded, so seeding itself must add Retained Earnings or party
        // opening balances could never post for such a company.
        var databasePath = Path.Combine(
            Path.GetTempPath(), $"shoutech-coa-empty-{Guid.NewGuid():N}.db");
        try
        {
            var migration = await SchemaMigrator.ApplyAllAsync(
                "sqlite", $"Data Source={databasePath};");
            Assert.True(migration.Success, migration.Message);

            var record = new StoredCoRec
            {
                CompanyId = Guid.NewGuid(),
                Code = "COA-EMPTY",
                Name = "COA Empty Co",
                NameEn = "COA Empty Co",
                CurrencyCode = "SAR",
                LanguageCode = "en",
                FiscalYearStart = new DateTime(2026, 1, 1),
                FiscalYearEnd = new DateTime(2026, 12, 31),
                AdminUsername = "admin",
                AdminPasswordHash = "test-hash",
                AdminPasswordSalt = "test-salt",
                AdminFullName = "Test Admin"
            };
            var request = new NewCoReq { DatabaseProvider = "SQLite", DbPath = databasePath };
            var template = CoaTemplatesSvc.LoadByFileName("empty.shc");
            Assert.NotNull(template);
            Assert.DoesNotContain(template!.Accounts, a => a.Code == "2104");
            var saveMethod = typeof(CoCreateSvc).GetMethod(
                "TrySaveToDatabaseAsync", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(saveMethod);
            var saveTask = (Task<bool>)saveMethod!.Invoke(
                null, new object[] { record, request, template })!;
            Assert.True(await saveTask);

            await using var connection = new SqliteConnection($"Data Source={databasePath};");
            await connection.OpenAsync();
            async Task<string?> TypeOf(string code)
            {
                await using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT account_type FROM chart_of_accounts WHERE account_code = $code;";
                command.Parameters.AddWithValue("$code", code);
                return Convert.ToString(
                    await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            }

            Assert.Equal("EQUITY", await TypeOf("2104"));
            Assert.Equal("EXPENSE", await TypeOf("3"));
            Assert.Equal("REVENUE", await TypeOf("4"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task SaveAndRenumber_PreserveStoredType_ChildInheritsParentType()
    {
        using var db = await SeededAsync();
        try
        {
            // Equity parent whose code root (2) would derive LIABILITY.
            var parentId = AccRepo.Save(null, Rec("21", null, "Equity", "Summary", "EQUITY"), false);
            var parent = AccRepo.FindById(parentId)!;
            Assert.Equal("EQUITY", parent.AccountType);

            // New child with no type specified inherits the parent's type,
            // even though code 2104's first digit derives LIABILITY.
            var childId = AccRepo.Save(null, Rec("2104", "21", "Retained Earnings", "Postable", null), false);
            var child = AccRepo.FindById(childId)!;
            Assert.Equal("EQUITY", child.AccountType);

            // A plain save that carries no type preserves the stored type.
            AccRepo.Save(child, child with { NameEn = "Retained Earnings (renamed)", AccountType = null }, false);
            child = AccRepo.FindById(childId)!;
            Assert.Equal("EQUITY", child.AccountType);

            // Renumbering rewrites codes only; types survive. Parent
            // 21 -> 51 (digit derives REVENUE) carries the child to 5104,
            // then the child renumbers back to 2104 (digit derives
            // LIABILITY) — EQUITY throughout.
            parent = AccRepo.FindById(parentId)!;
            AccRepo.Save(parent, parent with { Code = "51", AccountType = null }, renumberDescendants: true);
            parent = AccRepo.FindById(parentId)!;
            child = AccRepo.FindById(childId)!;
            Assert.Equal("51", parent.Code);
            Assert.Equal("EQUITY", parent.AccountType);
            Assert.Equal("5104", child.Code);
            Assert.Equal("EQUITY", child.AccountType);

            AccRepo.Save(child, child with { Code = "2104", ParentCode = "51", AccountType = null }, false);
            child = AccRepo.FindById(childId)!;
            Assert.Equal("2104", child.Code);
            Assert.Equal("EQUITY", child.AccountType);

            // An explicitly chosen (validated) type wins over the stored one.
            AccRepo.Save(child, child with { AccountType = "Revenue" }, false);
            Assert.Equal("REVENUE", AccRepo.FindById(childId)!.AccountType);
        }
        finally
        {
            AppState.ClearCompany();
        }
    }

    [Fact]
    public async Task Migration175_RepairsMistypedTemplateRows_AndSeeds2104()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(), $"shoutech-coa-175-{Guid.NewGuid():N}.db");
        try
        {
            var migration = await SchemaMigrator.ApplyAllAsync(
                "sqlite", $"Data Source={databasePath};");
            Assert.True(migration.Success, migration.Message);

            var companyA = Guid.NewGuid();
            var companyB = Guid.NewGuid();
            await using var connection = new SqliteConnection($"Data Source={databasePath};");
            await connection.OpenAsync();
            void Exec(string sql)
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
            string Account(Guid company, string code, string nameEn, string nameAr, string type, int postable) =>
                $"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, name_ar, account_type, is_postable, is_active, is_deleted) " +
                $"VALUES ('{Guid.NewGuid():D}', '{company:D}', '{code}', '{nameEn}', '{nameAr}', '{type}', {postable}, 1, 0);";

            Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{companyA:D}', 'M175A', 'A', 'A', 'SAR');");
            Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{companyB:D}', 'M175B', 'B', 'B', 'SAR');");
            // Company A: rows as the old first-digit seeding wrote them.
            Exec(Account(companyA, "21", "Equity", "حقوق الملكية", "LIABILITY", 0));
            Exec(Account(companyA, "2104", "Retained Earnings", "الأرباح المحتجزة", "LIABILITY", 1));
            Exec(Account(companyA, "301", "Goods Sales", "مبيعات البضاعة", "EQUITY", 1));
            Exec(Account(companyA, "505", "Depreciation and Amortization", "الإهلاك والاستهلاك", "REVENUE", 1));
            Exec(Account(companyA, "3", "Revenue", "الإيرادات", "EQUITY", 0));
            Exec(Account(companyA, "4", "Net Sales", "صافي المبيعات", "EXPENSE", 0));
            Exec(Account(companyA, "1190", "Accumulated Depreciation and Amortization", "مجمع الإهلاك والاستهلاك", "ASSET", 1));
            // Company B: a user-created 301 with the derived type but a
            // non-template name must NOT be flipped; the empty-template
            // shape (equity group 21, no 2104) must gain 2104.
            Exec(Account(companyB, "21", "Equity", "حقوق الملكية", "LIABILITY", 0));
            Exec(Account(companyB, "301", "My Custom Account", "حسابي", "EQUITY", 1));
            // Empty-template shape: code 3 is Net Purchases (expense),
            // distinguished from the full templates' Revenue by name.
            Exec(Account(companyB, "3", "Net Purchases", "صافي المشتريات", "EQUITY", 0));

            var repair = MigrationBundleReader
                .Load(SchemaMigrator.ResolveMigrationDirectory("sqlite"))
                .Single(m => m.Id == "175_coa_account_type_repair.sql");
            // Run twice: the repair must be idempotent.
            Exec(repair.Sql);
            Exec(repair.Sql);

            string? TypeOf(Guid company, string code)
            {
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT account_type FROM chart_of_accounts WHERE company_id = $company AND account_code = $code;";
                command.Parameters.AddWithValue("$company", company.ToString("D"));
                command.Parameters.AddWithValue("$code", code);
                var value = command.ExecuteScalar();
                return value is null or DBNull
                    ? null
                    : Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            Assert.Equal("EQUITY", TypeOf(companyA, "21"));
            Assert.Equal("EQUITY", TypeOf(companyA, "2104"));
            Assert.Equal("REVENUE", TypeOf(companyA, "301"));
            Assert.Equal("EXPENSE", TypeOf(companyA, "505"));
            Assert.Equal("ASSET", TypeOf(companyA, "1190"));
            Assert.Equal("REVENUE", TypeOf(companyA, "3"));
            Assert.Equal("REVENUE", TypeOf(companyA, "4"));
            Assert.Equal("EQUITY", TypeOf(companyB, "301"));
            Assert.Equal("EXPENSE", TypeOf(companyB, "3"));
            Assert.Equal("EQUITY", TypeOf(companyB, "2104"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath))
                File.Delete(databasePath);
        }
    }

    private static AccRepo.AccRec Rec(
        string code, string? parent, string name, string postingMode, string? accountType) =>
        new(string.Empty, code, parent, name, name, postingMode, "Active", "Low", "Unspecified",
            false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m,
            AccountType: accountType);

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public void Dispose()
        {
            AppState.ClearCompany();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "coa-type-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "coa.db");
        Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", dbPath)).Success);
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = dbPath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
        AppState.SetCompany("COAT1", "COA Type Co", "COA Type Co");
        using var connection = new SqliteConnection($"Data Source={dbPath};");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) " +
            $"VALUES ('{Guid.NewGuid():D}', 'COAT1', 'COA Type Co', 'COA Type Co', 'SAR');";
        cmd.ExecuteNonQuery();
        return new TestDb { Root = root, DbPath = dbPath };
    }
}
