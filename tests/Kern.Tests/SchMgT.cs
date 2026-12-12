using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using Xunit;
using System.Linq;
using ShouTech.Application.Services;
using ShouTech.Infrastructure;

namespace Kern.Tests;

public sealed class SchemaMigratorTests
{
    [Theory]
    [InlineData("sqlite", "sqlite")]
    [InlineData("SQLite3", "sqlite")]
    [InlineData("postgres", "postgresql")]
    [InlineData("PostgreSQL", "postgresql")]
    public void NormalizeProvider_AcceptsOnlySupportedAliases(string input, string expected)
        => Assert.Equal(expected, SchemaMigrator.NormalizeProvider(input));

    [Theory]
    [InlineData("mysql")]
    [InlineData("sqlserver")]
    [InlineData("")]
    public void NormalizeProvider_RejectsUnknownOrEmptyProvider(string input)
        => Assert.Throws<NotSupportedException>(() => SchemaMigrator.NormalizeProvider(input));

    [Fact]
    public async Task DesktopMigrator_UsesDbaHistoryAndIsIdempotent()
    {
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-schema-migrator-{Guid.NewGuid():N}");
        Directory.CreateDirectory(databaseDirectory);
        var databasePath = Path.Combine(databaseDirectory, "company.db");
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        try
        {
            var first = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(first.Success, first.Message);
            Assert.True(first.AppliedCount > 0);
            Assert.True(File.Exists(databasePath));

            var second = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(second.Success, second.Message);
            Assert.Equal(0, second.AppliedCount);
            Assert.True(second.SkippedCount > 0);
        }
        finally
        {
            if (Directory.Exists(databaseDirectory))
                Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task CompanyOpenMigration_UpgradesExistingDatabaseMissingLaterTables()
    {
        // Man's 2026-12-02 run: an existing company database missing the
        // permission-template and tax-program tables (migrations 133-135)
        // reached login and windows, which then failed with
        // "no such table". Company opening must run the full migration
        // chain against that database first.
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-company-open-upgrade-{Guid.NewGuid():N}");
        Directory.CreateDirectory(databaseDirectory);
        var databasePath = Path.Combine(databaseDirectory, "company001.db");
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        try
        {
            var fresh = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(fresh.Success, fresh.Message);

            // Roll the database back to a behind-schema state: drop the
            // tables migrations 133-135 created and remove their history.
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    DROP TABLE user_permission_templates;
                    DROP TABLE permission_template_grants;
                    DROP TABLE permission_templates;
                    DROP TABLE tax_programs;
                    DELETE FROM schema_migrations
                    WHERE migration_id IN (
                        '133_permission_templates.sql',
                        '134_multi_tax_programs.sql',
                        '135_invoice_tax_program.sql');
                    """;
                await command.ExecuteNonQueryAsync();
            }
            Assert.False(await TableExistsAsync(connectionString, "user_permission_templates"));
            Assert.False(await TableExistsAsync(connectionString, "tax_programs"));

            // The exact entry point company opening uses.
            var bootstrapper = typeof(LogServ).Assembly.GetType("ShouTech.App.SchemaBootstrapper");
            Assert.NotNull(bootstrapper);
            bootstrapper!.GetMethod("Reset", Type.EmptyTypes)!.Invoke(null, null);
            bootstrapper.GetMethod("EnsureSchema", new[] { typeof(string), typeof(string) })!
                .Invoke(null, new object[] { "sqlite", connectionString });

            Assert.True(await TableExistsAsync(connectionString, "user_permission_templates"));
            Assert.True(await TableExistsAsync(connectionString, "permission_templates"));
            Assert.True(await TableExistsAsync(connectionString, "tax_programs"));

            // The queries that failed in Man's log now succeed.
            await using var verify = new SqliteConnection(connectionString);
            await verify.OpenAsync();
            await using var query = verify.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM user_permission_templates;";
            Assert.Equal(0L, (long)(await query.ExecuteScalarAsync() ?? -1L));
            query.CommandText = "SELECT COUNT(*) FROM tax_programs;";
            Assert.True((long)(await query.ExecuteScalarAsync() ?? -1L) >= 0L);
        }
        finally
        {
            if (Directory.Exists(databaseDirectory))
                Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    private static async Task<bool> TableExistsAsync(string connectionString, string table)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name;";
        command.Parameters.AddWithValue("$name", table);
        return (long)(await command.ExecuteScalarAsync() ?? 0L) == 1L;
    }

    [Fact]
    public async Task DesktopMigrator_RefusesToReplayMigrationsOnExistingSchemaWithoutHistory()
    {
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-schema-migrator-legacy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(databaseDirectory);
        var databasePath = Path.Combine(databaseDirectory, "legacy.db");
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        try
        {
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE legacy_company_data (id INTEGER PRIMARY KEY, value TEXT NOT NULL);";
                await command.ExecuteNonQueryAsync();
            }

            var result = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);

            Assert.False(result.Success);
            Assert.Contains("no migration history", result.Message, StringComparison.OrdinalIgnoreCase);

            await using var verify = new SqliteConnection(connectionString);
            await verify.OpenAsync();
            await using var check = verify.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM schema_migrations;";
            Assert.Equal(0L, (long)(await check.ExecuteScalarAsync() ?? -1L));
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='legacy_company_data';";
            Assert.Equal(1L, (long)(await check.ExecuteScalarAsync() ?? -1L));
        }
        finally
        {
            if (Directory.Exists(databaseDirectory))
                Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public void MigrationBundleReader_PreservesLegacyIdsAndRejectsChangedSegments()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"shoutech-migration-bundle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "sys.sql");
        const string sql = "CREATE TABLE bundle_probe (id INTEGER PRIMARY KEY);\n";
        const string windowsHash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        const string linuxHash = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
        const string rawHash = "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
        var segmentHash = MigrationBundleReader.ComputeHash(sql);

        try
        {
            File.WriteAllText(path,
                $"-- @shoutech-migration 001_probe.sql {windowsHash} {linuxHash} {rawHash} {segmentHash}\n{sql}");

            var migration = Assert.Single(MigrationBundleReader.Load(directory));
            Assert.Equal("001_probe.sql", migration.Id);
            Assert.Equal(windowsHash, migration.Hash);
            Assert.True(migration.MatchesHash(linuxHash));
            Assert.True(migration.MatchesHash(rawHash));
            Assert.Equal(sql, migration.Sql);

            File.WriteAllText(path,
                $"-- @shoutech-migration 001_probe.sql {windowsHash} {linuxHash} {rawHash} {segmentHash}\n{sql}-- tampered");
            Assert.Throws<InvalidDataException>(() => MigrationBundleReader.Load(directory));

            const string historicalHash = "DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD";
            File.WriteAllText(path,
                $"-- @shoutech-migration 001_probe.sql {windowsHash} {linuxHash} {rawHash} {historicalHash} {segmentHash}\n{sql}");
            var extended = Assert.Single(MigrationBundleReader.Load(directory));
            Assert.Equal(windowsHash, extended.Hash);
            Assert.True(extended.MatchesHash(historicalHash));
            Assert.Contains(historicalHash, extended.HistoricalHashes);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DesktopMigrator_AcceptsHistoricalChecksumFromEarlierVariant()
    {
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-schema-migrator-history-{Guid.NewGuid():N}");
        Directory.CreateDirectory(databaseDirectory);
        var databasePath = Path.Combine(databaseDirectory, "company.db");
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        try
        {
            var first = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(first.Success, first.Message);

            var migrations = MigrationBundleReader.Load(
                SchemaMigrator.ResolveMigrationDirectory("sqlite"));
            var core = migrations.Single(m => m.Id == "001_sqlite_core.sql");
            const string historicalHash =
                "55D3189D0EE5D65E918AF0E9807E1C246761981E25243A6B1CC90F60BB5C2659";
            Assert.True(core.MatchesHash(historicalHash));

            // Simulate a database that applied the pre-2026-11-25 variant of
            // migration 001: its ledger carries that variant's checksum.
            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE schema_migrations SET checksum = $hash WHERE migration_id = '001_sqlite_core.sql';";
                command.Parameters.AddWithValue("$hash", historicalHash);
                Assert.Equal(1, await command.ExecuteNonQueryAsync());
            }

            var second = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(second.Success, second.Message);
            Assert.Equal(0, second.AppliedCount);
        }
        finally
        {
            if (Directory.Exists(databaseDirectory))
                Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ProductCategorySchema_UsesOneLanguageNeutralName()
    {
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-category-schema-{Guid.NewGuid():N}");
        Directory.CreateDirectory(databaseDirectory);
        var databasePath = Path.Combine(databaseDirectory, "company.db");
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        try
        {
            var result = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(result.Success, result.Message);

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA table_info(cls_cat);";
            await using var reader = await command.ExecuteReaderAsync();
            var columns = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadAsync())
                columns.Add(reader.GetString(1));

            Assert.Contains("cls_cat_id", columns);
            Assert.Contains("parent_cls_cat_id", columns);
            Assert.Contains("name", columns);
            Assert.DoesNotContain("category_name_ar", columns);
            Assert.DoesNotContain("category_name_en", columns);
            await reader.DisposeAsync();

            command.CommandText = """
                SELECT COUNT(*)
                FROM sqlite_master
                WHERE type = 'table'
                  AND name IN (
                    'cls',
                    'itm_grp',
                    'itm_grp_cls',
                    'itm_grp_promo_rule',
                    'cls_cat',
                    'cls_stock_balances',
                    'cls_stock_movements');
                """;
            Assert.Equal(7L, (long)(await command.ExecuteScalarAsync() ?? 0L));

            command.CommandText = "PRAGMA table_info(cls);";
            await using var materialReader = await command.ExecuteReaderAsync();
            var materialColumns = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await materialReader.ReadAsync())
                materialColumns.Add(materialReader.GetString(1));
            Assert.Contains("cls_id", materialColumns);
            Assert.Contains("itm_grp_code", materialColumns);

            await materialReader.DisposeAsync();
            command.CommandText = "PRAGMA table_info(itm_grp);";
            await using var groupReader = await command.ExecuteReaderAsync();
            var groupColumns = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await groupReader.ReadAsync())
                groupColumns.Add(groupReader.GetString(1));
            Assert.Contains("itm_grp_id", groupColumns);
            Assert.Contains("itm_grp_code", groupColumns);

            await groupReader.DisposeAsync();
            command.CommandText = "PRAGMA table_info(itm_grp_cls);";
            await using var membershipReader = await command.ExecuteReaderAsync();
            var membershipColumns = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await membershipReader.ReadAsync())
                membershipColumns.Add(membershipReader.GetString(1));
            Assert.Contains("itm_grp_id", membershipColumns);
            Assert.Contains("cls_id", membershipColumns);
            await reader.DisposeAsync();

            command.CommandText = """
                SELECT COUNT(*)
                FROM sqlite_master
                WHERE type = 'table'
                  AND name IN (
                    'materials',
                    'material_groups',
                    'material_group_items',
                    'group_promotion_rules',
                    'product_categories',
                    'material_stock_balances',
                    'material_stock_movements');
                """;
            Assert.Equal(7L, (long)(await command.ExecuteScalarAsync() ?? 0L));

            command.CommandText = "PRAGMA table_info(materials);";
            await using var materialReader = await command.ExecuteReaderAsync();
            var materialColumns = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await materialReader.ReadAsync())
                materialColumns.Add(materialReader.GetString(1));
            Assert.Contains("material_id", materialColumns);
            Assert.Contains("group_code", materialColumns);

            await materialReader.DisposeAsync();
            command.CommandText = "PRAGMA table_info(material_groups);";
            await using var groupReader = await command.ExecuteReaderAsync();
            var groupColumns = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await groupReader.ReadAsync())
                groupColumns.Add(groupReader.GetString(1));
            Assert.Contains("group_id", groupColumns);
            Assert.Contains("group_code", groupColumns);
            Assert.Contains("parent_code", groupColumns);
        }
        finally
        {
            if (Directory.Exists(databaseDirectory))
                Directory.Delete(databaseDirectory, recursive: true);
        }
    }

}

// ---- merged from tests/Kern.Tests/ErpPlanTests.cs ----
public class ErpPlanTests
{
    [Fact]
    public void ErpPlan_ShouldPrioritizeCoreModulesFirst()
    {
        var plan = new ErpPlan();

        var feats = plan.Pri();

        Assert.Equal("ACC", feats.First().Code);
        Assert.Contains(feats, x => x.Code == "DASH");
        Assert.Contains(feats, x => x.Code == "AI");
    }

    [Fact]
    public void ErpPlan_ShouldExposeFastWorkflowChecklist()
    {
        var plan = new ErpPlan();

        var workflow = plan.FastFlow();

        Assert.Contains(workflow, x => x.Contains("invoice", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(workflow, x => x.Contains("stock", System.StringComparison.OrdinalIgnoreCase));
    }
}

// ---- merged from tests/Kern.Tests/BudgetServicePermissionTests.cs ----
public sealed class BudgetServicePermissionTests
{
    private static BudgetService DeniedService()
        => new(new BudgetRepository("SQLite", "Data Source=:memory:"), _ => false);

    [Fact]
    public async Task ReadRequiresBudgetViewPermission()
    {
        var service = DeniedService();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetAllAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetVarianceAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetFiscalYearsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task DeleteRequiresBudgetEditPermission()
    {
        var service = DeniedService();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.DeleteAsync(Guid.NewGuid(), Guid.NewGuid(), "user"));
    }

    [Fact]
    public async Task StatusChangeRequiresBudgetActivationPermission()
    {
        var service = DeniedService();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.SetStatusAsync(Guid.NewGuid(), Guid.NewGuid(), "Active", "user"));
    }
}
