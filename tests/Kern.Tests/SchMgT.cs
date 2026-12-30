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

    [Fact]
    public async Task LegacyPriceArchive_UpgradePreservesDeletedPrices()
    {
        // Man 2026-12-24 deleted the Usage/Customer-price unit
        // fields (199) and the Retail/Work/Export/Online/Minimum/
        // Approved (200) and Distributor/Supplier (203) price
        // types from the database. Applied migrations are
        // immutable, so 198z_item_legacy_price_archive sorts
        // before 199 and archives every non-empty deleted value
        // into legacy_price_archive first. This simulates a
        // not-yet-upgraded company database: full chain, then
        // the pre-199 columns/values are restored and the four
        // ledger rows removed, then the real migrator upgrades.
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-legacy-price-archive-{Guid.NewGuid():N}");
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
            var fresh = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(fresh.Success, fresh.Message);

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    DROP TABLE legacy_price_archive;
                    ALTER TABLE items ADD COLUMN unit1_usage TEXT NOT NULL DEFAULT '';
                    ALTER TABLE items ADD COLUMN unit2_usage TEXT NOT NULL DEFAULT '';
                    ALTER TABLE items ADD COLUMN unit3_usage TEXT NOT NULL DEFAULT '';
                    ALTER TABLE items ADD COLUMN unit4_usage TEXT NOT NULL DEFAULT '';
                    ALTER TABLE items ADD COLUMN unit5_usage TEXT NOT NULL DEFAULT '';
                    ALTER TABLE items ADD COLUMN price_retail NUMERIC NOT NULL DEFAULT 0;
                    ALTER TABLE items ADD COLUMN price_work NUMERIC NOT NULL DEFAULT 0;
                    ALTER TABLE items ADD COLUMN price_export NUMERIC NOT NULL DEFAULT 0;
                    ALTER TABLE items ADD COLUMN price_online NUMERIC NOT NULL DEFAULT 0;
                    ALTER TABLE items ADD COLUMN price_min NUMERIC NOT NULL DEFAULT 0;
                    ALTER TABLE items ADD COLUMN price_approved NUMERIC NOT NULL DEFAULT 0;
                    ALTER TABLE items ADD COLUMN price_distributor NUMERIC NOT NULL DEFAULT 0;
                    ALTER TABLE items ADD COLUMN price_supplier NUMERIC NOT NULL DEFAULT 0;
                    INSERT INTO items (item_id, company_id, code, name, unit1, unit2,
                        price_list, price_wholesale, price_special, price_cost,
                        price_retail, price_work, price_export, price_online,
                        price_min, price_approved, price_distributor, price_supplier,
                        unit1_usage, unit2_usage, units_json)
                    VALUES (42, 'CO1', 'MAT-42', 'Widget', 'PCS', 'BOX',
                        100, 80, 90, 50, 11, 12, 13, 14, 15, 16, 17, 18,
                        'Sale', 'Purchase',
                        '[{"UnitName":"PCS","Factor":1,"PriceSale":100,"Usage":"Sale","PriceCustomer":21,"PriceRetail":22,"PriceWork":23,"PriceExport":24,"PriceOnline":25,"PriceMin":26,"PriceApproved":27,"PriceDistributor":28,"PriceSupplier":29},{"UnitName":"BOX","Factor":12,"PriceSale":1100,"Usage":"Both","PriceCustomer":0,"PriceRetail":220}]');
                    INSERT INTO parties (id, company_id, kind, code, name_en, price_tier)
                    VALUES ('p1', 'CO1', 'C', 'CUST1', 'Customer', 'Retail'),
                           ('p2', 'CO1', 'S', 'SUP1', 'Supplier', 'Distributor'),
                           ('p3', 'CO1', 'C', 'CUST2', 'Customer 2', 'Wholesale');
                    INSERT INTO item_price_list (price_id, company_id, item_id,
                        price_level, price, currency, unit_name, valid_from)
                    VALUES (1, 'CO1', 42, 'RETAIL', 31, 'KWD', 'PCS', '2026-01-01'),
                           (2, 'CO1', 42, 'Distributor', 32, 'KWD', 'BOX', NULL),
                           (3, 'CO1', 42, 'SPECIAL', 95, 'KWD', 'PCS', NULL),
                           (4, 'CO1', 42, 'minimum', 0, 'KWD', 'PCS', NULL);
                    DELETE FROM schema_migrations WHERE migration_id IN (
                        '198z_item_legacy_price_archive.sql',
                        '199_drop_unit_usage_customer_price.sql',
                        '200_customer_price_history.sql',
                        '203_last_sale_purchase_prices.sql');
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var upgrade = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(upgrade.Success, upgrade.Message);
            Assert.Equal(4, upgrade.AppliedCount);

            await using var verify = new SqliteConnection(connectionString);
            await verify.OpenAsync();
            async Task<object?> ScalarAsync(string sql)
            {
                await using var query = verify.CreateCommand();
                query.CommandText = sql;
                return await query.ExecuteScalarAsync();
            }

            // Every deleted value survived: 8 item price
            // columns + 2 usage columns + 12 units_json values
            // (the zero PriceCustomer is "not set", excluded) +
            // 3 deleted price-list rows + 2 remapped party
            // tiers = 27 rows in total.
            Assert.Equal(27L, (long)(await ScalarAsync(
                "SELECT COUNT(*) FROM legacy_price_archive") ?? -1L));
            Assert.Equal(11m, Convert.ToDecimal(await ScalarAsync(
                "SELECT value FROM legacy_price_archive WHERE price_kind='Retail' AND detail='column=price_retail'")));
            Assert.Equal(28m, Convert.ToDecimal(await ScalarAsync(
                "SELECT value FROM legacy_price_archive WHERE price_kind='Distributor' AND detail='unit_index=0|key=PriceDistributor'")));
            Assert.Equal(220m, Convert.ToDecimal(await ScalarAsync(
                "SELECT value FROM legacy_price_archive WHERE price_kind='Retail' AND unit='BOX' AND source_table='items.units_json'")));
            Assert.Equal("Both", await ScalarAsync(
                "SELECT value_text FROM legacy_price_archive WHERE price_kind='Usage' AND unit='BOX'"));
            Assert.Equal("Retail", await ScalarAsync(
                "SELECT value_text FROM legacy_price_archive WHERE entity_kind='party' AND entity_code='CUST1'"));
            Assert.Equal(0m, Convert.ToDecimal(await ScalarAsync(
                "SELECT value FROM legacy_price_archive WHERE entity_kind='item_price_list' AND price_kind='minimum'")));

            // Live schema keeps only the surviving prices.
            Assert.Equal(0L, (long)(await ScalarAsync(
                "SELECT COUNT(*) FROM pragma_table_info('items') WHERE name IN " +
                "('price_retail','price_work','price_export','price_online','price_min'," +
                "'price_approved','price_distributor','price_supplier'," +
                "'unit1_usage','unit2_usage','unit3_usage','unit4_usage','unit5_usage')") ?? -1L));
            Assert.Equal(4L, (long)(await ScalarAsync(
                "SELECT COUNT(*) FROM pragma_table_info('items') WHERE name IN " +
                "('price_list','price_wholesale','price_special','price_cost')") ?? -1L));
            var unitsJson = Convert.ToString(await ScalarAsync(
                "SELECT units_json FROM items WHERE item_id=42")) ?? "";
            Assert.Contains("PriceSale", unitsJson);
            foreach (var deleted in new[]
                     {
                         "PriceCustomer", "PriceRetail", "PriceWork", "PriceExport",
                         "PriceOnline", "PriceMin", "PriceApproved",
                         "PriceDistributor", "PriceSupplier", "Usage"
                     })
                Assert.DoesNotContain(deleted, unitsJson);
            Assert.Equal("Sale", await ScalarAsync(
                "SELECT price_tier FROM parties WHERE code='CUST1'"));
            Assert.Equal("Wholesale", await ScalarAsync(
                "SELECT price_tier FROM parties WHERE code='CUST2'"));
            Assert.Equal(1L, (long)(await ScalarAsync(
                "SELECT COUNT(*) FROM item_price_list WHERE price_level='SPECIAL'") ?? -1L));
            Assert.Equal(1L, (long)(await ScalarAsync(
                "SELECT COUNT(*) FROM item_price_list") ?? -1L));

            // Idempotent: a second migrator run applies nothing
            // and the archive does not grow or duplicate.
            var again = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(again.Success, again.Message);
            Assert.Equal(0, again.AppliedCount);
            Assert.Equal(27L, (long)(await ScalarAsync(
                "SELECT COUNT(*) FROM legacy_price_archive") ?? -1L));
        }
        finally
        {
            if (Directory.Exists(databaseDirectory))
                Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task DesktopMigrator_ChecksumMismatchLateInChain_AppliesNothing()
    {
        // A tampered ledger checksum at the END of the chain must be
        // detected before any earlier pending migration runs: the
        // database is left exactly as found.
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-checksum-prevalidate-{Guid.NewGuid():N}");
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
            var fresh = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(fresh.Success, fresh.Message);

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                // 210 becomes pending again (its seed row removed);
                // 212 stays applied but with a foreign checksum.
                command.CommandText = """
                    DELETE FROM doc_type_definitions WHERE id = 'seed-vch-jv';
                    DELETE FROM schema_migrations
                    WHERE migration_id = '210_voucher_types_seed.sql';
                    UPDATE schema_migrations
                    SET checksum = '0000000000000000000000000000000000000000000000000000000000000000'
                    WHERE migration_id = '212_payment_types_seed.sql';
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var result = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.False(result.Success);
            Assert.Equal("212_payment_types_seed.sql", result.FailedMigrationId);
            Assert.Equal(0, result.AppliedCount);

            await using var verify = new SqliteConnection(connectionString);
            await verify.OpenAsync();
            await using var query = verify.CreateCommand();
            query.CommandText =
                "SELECT COUNT(*) FROM doc_type_definitions WHERE id = 'seed-vch-jv';";
            Assert.Equal(0L, (long)(await query.ExecuteScalarAsync() ?? -1L));
            query.CommandText =
                "SELECT COUNT(*) FROM schema_migrations " +
                "WHERE migration_id = '210_voucher_types_seed.sql';";
            Assert.Equal(0L, (long)(await query.ExecuteScalarAsync() ?? -1L));
        }
        finally
        {
            if (Directory.Exists(databaseDirectory))
                Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task DesktopMigrator_FailingMigration_RollsBackAndRetrySucceeds()
    {
        // Simulate a pre-211 company database, then sabotage the last
        // statement of 211 (its schedule table is renamed away). The
        // earlier ALTERs of the same migration must roll back with
        // it, the ledger must not record 211, and a retry after the
        // cause is removed must upgrade cleanly with data intact.
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-migration-rollback-{Guid.NewGuid():N}");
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
            var fresh = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(fresh.Success, fresh.Message);

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    DROP INDEX IF EXISTS ix_installment_schedule_due;
                    ALTER TABLE installments DROP COLUMN party_type;
                    ALTER TABLE installments DROP COLUMN party_name;
                    ALTER TABLE installments DROP COLUMN account_code;
                    ALTER TABLE installments DROP COLUMN currency_code;
                    ALTER TABLE installments DROP COLUMN frequency;
                    ALTER TABLE installments DROP COLUMN alert_days_before;
                    ALTER TABLE installment_schedule DROP COLUMN last_alert_date;
                    DELETE FROM schema_migrations
                    WHERE migration_id = '211_installments_party_alert.sql';
                    ALTER TABLE installment_schedule
                        RENAME TO installment_schedule_hidden;
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var failed = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.False(failed.Success);
            Assert.Equal("211_installments_party_alert.sql", failed.FailedMigrationId);
            Assert.Equal(0, failed.AppliedCount);

            await using (var verify = new SqliteConnection(connectionString))
            {
                await verify.OpenAsync();
                await using var query = verify.CreateCommand();
                // Rolled back: none of 211's columns leaked in.
                query.CommandText =
                    "SELECT COUNT(*) FROM pragma_table_info('installments') " +
                    "WHERE name IN ('party_type','party_name','account_code'," +
                    "'currency_code','frequency','alert_days_before');";
                Assert.Equal(0L, (long)(await query.ExecuteScalarAsync() ?? -1L));
                query.CommandText =
                    "SELECT COUNT(*) FROM schema_migrations " +
                    "WHERE migration_id = '211_installments_party_alert.sql';";
                Assert.Equal(0L, (long)(await query.ExecuteScalarAsync() ?? -1L));

                await using var repair = verify.CreateCommand();
                repair.CommandText =
                    "ALTER TABLE installment_schedule_hidden " +
                    "RENAME TO installment_schedule;";
                await repair.ExecuteNonQueryAsync();
            }

            var retry = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(retry.Success, retry.Message);
            Assert.Equal(1, retry.AppliedCount);

            await using var check = new SqliteConnection(connectionString);
            await check.OpenAsync();
            await using var columns = check.CreateCommand();
            columns.CommandText =
                "SELECT COUNT(*) FROM pragma_table_info('installments') " +
                "WHERE name IN ('party_type','party_name','account_code'," +
                "'currency_code','frequency','alert_days_before');";
            Assert.Equal(6L, (long)(await columns.ExecuteScalarAsync() ?? -1L));

            var again = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(again.Success, again.Message);
            Assert.Equal(0, again.AppliedCount);
        }
        finally
        {
            if (Directory.Exists(databaseDirectory))
                Directory.Delete(databaseDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task InstallmentSourceModes217_UpgradePreservesOldPlansAsIndependentLegacy()
    {
        // Pre-217 company with a live plan, partial schedule and a
        // posted legacy collection: migration 217 must keep every
        // amount/status, default the plan to Independent and the
        // collection to Legacy, and rerun as a no-op.
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-migration-217-{Guid.NewGuid():N}");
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
            var fresh = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(fresh.Success, fresh.Message);

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO installments
                        (id, company_id, party_code, doc_ref, total_amount, down_payment,
                         installment_count, start_date, status, created_by)
                    VALUES ('plan-old', 'TESTCO', '501', 'INV-OLD', 900, 100, 2,
                            '2026-02-01', 'Active', 'tester');
                    INSERT INTO installment_schedule
                        (id, company_id, installment_id, seq, due_date, amount,
                         paid_amount, paid_date, status, created_by)
                    VALUES ('row-old-1', 'TESTCO', 'plan-old', 1, '2026-02-01', 400,
                            400, '2026-02-01', 'Paid', 'tester'),
                           ('row-old-2', 'TESTCO', 'plan-old', 2, '2026-03-01', 400,
                            0, NULL, 'Due', 'tester');
                    INSERT INTO installment_collections
                        (id, company_id, installment_id, schedule_id, amount, paid_date,
                         cash_account_code, currency_code, exchange_rate, status, created_by)
                    VALUES ('col-old', 'TESTCO', 'plan-old', 'row-old-1', 400, '2026-02-01',
                            '131', 'KWD', 1, 'Posted', 'tester');

                    DROP INDEX IF EXISTS ux_installments_active_source;
                    DROP INDEX IF EXISTS ix_installments_source;
                    DROP INDEX IF EXISTS ix_installment_collections_allocation;
                    DROP INDEX IF EXISTS ix_installment_collections_source;
                    DROP INDEX IF EXISTS ix_voucher_party_links_source;
                    DROP INDEX IF EXISTS ix_payment_allocations_installment;
                    ALTER TABLE installments DROP COLUMN mode;
                    ALTER TABLE installments DROP COLUMN source_doc_table;
                    ALTER TABLE installments DROP COLUMN source_doc_kind;
                    ALTER TABLE installments DROP COLUMN source_doc_id;
                    ALTER TABLE installments DROP COLUMN source_doc_no;
                    ALTER TABLE installments DROP COLUMN source_party_id;
                    ALTER TABLE installments DROP COLUMN source_total_amount;
                    ALTER TABLE installments DROP COLUMN source_paid_at_creation;
                    ALTER TABLE installments DROP COLUMN source_due_date;
                    ALTER TABLE installments DROP COLUMN down_payment_covered;
                    ALTER TABLE installment_collections DROP COLUMN collection_kind;
                    ALTER TABLE installment_collections DROP COLUMN allocation_target;
                    ALTER TABLE installment_collections DROP COLUMN source_doc_table;
                    ALTER TABLE installment_collections DROP COLUMN source_doc_id;
                    ALTER TABLE installment_collections DROP COLUMN source_doc_no;
                    ALTER TABLE installment_collections DROP COLUMN payment_allocation_id;
                    ALTER TABLE installment_collections DROP COLUMN voucher_doc_kind;
                    ALTER TABLE installment_collections DROP COLUMN voucher_doc_no;
                    ALTER TABLE installment_collections DROP COLUMN released_amount;
                    ALTER TABLE voucher_party_links DROP COLUMN source_doc_table;
                    ALTER TABLE voucher_party_links DROP COLUMN source_doc_kind;
                    ALTER TABLE voucher_party_links DROP COLUMN source_doc_id;
                    ALTER TABLE voucher_party_links DROP COLUMN source_doc_no;
                    ALTER TABLE voucher_party_links DROP COLUMN installment_plan_id;
                    ALTER TABLE voucher_party_links DROP COLUMN installment_schedule_id;
                    ALTER TABLE payment_allocations DROP COLUMN installment_plan_id;
                    ALTER TABLE payment_allocations DROP COLUMN installment_schedule_id;
                    ALTER TABLE payment_allocations DROP COLUMN installment_collection_id;
                    DELETE FROM schema_migrations
                    WHERE migration_id = '217_installment_source_modes.sql';
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var upgrade = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(upgrade.Success, upgrade.Message);
            Assert.Equal(1, upgrade.AppliedCount);

            await using (var verify = new SqliteConnection(connectionString))
            {
                await verify.OpenAsync();
                await using var query = verify.CreateCommand();
                query.CommandText = """
                    SELECT i.mode, i.total_amount, i.down_payment, i.status,
                           i.down_payment_covered, s.paid_amount, s.status,
                           c.collection_kind, c.amount, c.released_amount, c.status
                    FROM installments i
                    JOIN installment_schedule s ON s.id = 'row-old-1'
                    JOIN installment_collections c ON c.id = 'col-old'
                    WHERE i.id = 'plan-old';
                    """;
                await using var reader = await query.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal("Independent", reader.GetString(0));
                Assert.Equal(900m, reader.GetDecimal(1));
                Assert.Equal(100m, reader.GetDecimal(2));
                Assert.Equal("Active", reader.GetString(3));
                Assert.Equal(1L, reader.GetInt64(4));
                Assert.Equal(400m, reader.GetDecimal(5));
                Assert.Equal("Paid", reader.GetString(6));
                Assert.Equal("Legacy", reader.GetString(7));
                Assert.Equal(400m, reader.GetDecimal(8));
                Assert.Equal(0m, reader.GetDecimal(9));
                Assert.Equal("Posted", reader.GetString(10));
            }

            var again = await SchemaMigrator.ApplyAllAsync("sqlite", connectionString);
            Assert.True(again.Success, again.Message);
            Assert.Equal(0, again.AppliedCount);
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
                "27237B5B34A6EA0D3A18482423329B401395707846DAA4BD008FF97593E5F6E8";
            Assert.True(core.MatchesHash(historicalHash));

            // Simulate a database that applied an earlier variant of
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
    public async Task ItemClassSchema_UsesOneLanguageNeutralName()
    {
        var databaseDirectory = Path.Combine(
            Path.GetTempPath(),
            $"shoutech-class-schema-{Guid.NewGuid():N}");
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
            command.CommandText = "PRAGMA table_info(item_classes);";
            await using var reader = await command.ExecuteReaderAsync();
            var columns = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadAsync())
                columns.Add(reader.GetString(1));

            Assert.Contains("name", columns);
            Assert.DoesNotContain("class_name_ar", columns);
            Assert.DoesNotContain("class_name_en", columns);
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
