using System;
using System.IO;
using System.Threading.Tasks;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Slice E regression: expired/unlicensed read-only is enforced
/// centrally at the ADO.NET layer (WriteGate + guarded
/// connection/command), not only where a service remembered
/// EnsureCanWrite. Master-data save, posting-shaped writes and
/// delete are refused with the catalog code; reads, export/backup
/// of existing data and allowlisted system bookkeeping stay open;
/// licensed mode is unaffected. The hook registered here mirrors
/// AppHost's Entitlements wiring; it is restored to allow-all in
/// Dispose so later tests keep the headless default.
/// </summary>
public sealed class WriteGateTests : IDisposable
{
    private readonly string _dbPath;
    private readonly string _cs;
    private readonly MasterCardService _cards;

    public WriteGateTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"shoutech-wrtgate-{Guid.NewGuid():N}.sqlite3");
        _cs = $"Data Source={_dbPath}";
        using (WriteGate.SystemScope("test schema setup"))
        using (var connection = new GuardedSqliteConnection(_cs))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE cost_centers (
                    id TEXT, company_id TEXT, code TEXT, name_en TEXT, name_ar TEXT,
                    parent_id TEXT, is_group INTEGER, level INTEGER, is_active INTEGER,
                    notes TEXT, created_by TEXT, updated_by TEXT, updated_at TEXT,
                    is_deleted INTEGER DEFAULT 0, deleted_by TEXT, deleted_at TEXT);
                CREATE TABLE journal_entries (
                    journal_entry_id TEXT, company_id TEXT, status INTEGER);
                CREATE TABLE journal_entry_lines (
                    journal_entry_id TEXT, cost_center TEXT, debit REAL, credit REAL,
                    base_debit REAL, base_credit REAL);
                CREATE TABLE items (id INTEGER, company_id TEXT, name TEXT);
                CREATE TABLE parties (id INTEGER, company_id TEXT, kind TEXT, name TEXT);
                CREATE TABLE pos_sessions (id INTEGER, company_id TEXT, status TEXT);
                CREATE TABLE security_audit_log (id INTEGER, event_type TEXT, details TEXT);
                CREATE TABLE users (user_id TEXT, failed_login_count INTEGER, locked_until TEXT, password_hash TEXT);
                INSERT INTO users VALUES ('u1', 2, NULL, 'hash');
                """;
            command.ExecuteNonQuery();
        }
        _cards = new MasterCardService(new MasterCardRepository("SQLite", _cs));
    }

    public void Dispose()
    {
        // Restore the headless default (no license context).
        WriteGate.Register(_ => { }, () => true);
        try { File.Delete(_dbPath); }
        catch (IOException) { /* temp file; OS cleanup owns leftovers */ }
    }

    private static void ReadOnly()
        => WriteGate.Register(
            module => throw new AppError(
                module is null ? ErrorCodes.LicenseReadOnly : ErrorCodes.ModuleNotLicensed,
                "Read-only."),
            () => false);

    private static void Licensed()
        => WriteGate.Register(_ => { }, () => true);

    private CostCenter NewCenter(string code)
        => new() { Code = code, NameEn = "Center " + code };

    [Fact]
    public async Task ReadOnly_BlocksMasterDataSavePostingAndDelete()
    {
        Licensed();
        var saved = await _cards.SaveCostCenterAsync("C001", NewCenter("CC1"), "tester");
        Assert.NotEqual(Guid.Empty, saved);

        ReadOnly();

        // Master-data save through the real service/repository.
        var save = await Assert.ThrowsAsync<AppError>(
            () => _cards.SaveCostCenterAsync("C001", NewCenter("CC2"), "tester"));
        Assert.Equal(ErrorCodes.LicenseReadOnly, save.Code);

        // Item/customer-shaped writes through the guarded layer.
        using var connection = new GuardedSqliteConnection(_cs);
        connection.Open();
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO items (id, company_id, name) VALUES (1, 'C001', 'Widget')";
            Assert.Equal(ErrorCodes.LicenseReadOnly,
                Assert.Throws<AppError>(() => insert.ExecuteNonQuery()).Code);
        }
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO parties (id, company_id, kind, name) VALUES (1, 'C001', 'C', 'Customer')";
            Assert.Throws<AppError>(() => insert.ExecuteNonQuery());
        }

        // Posting-shaped write (journal insert) and module write.
        using (var post = connection.CreateCommand())
        {
            post.CommandText =
                "INSERT INTO journal_entries (journal_entry_id, company_id, status) VALUES ('j1', 'C001', 1)";
            Assert.Equal(ErrorCodes.LicenseReadOnly,
                Assert.Throws<AppError>(() => post.ExecuteNonQuery()).Code);
        }
        using (var pos = connection.CreateCommand())
        {
            pos.CommandText = "INSERT INTO pos_sessions (id, company_id, status) VALUES (1, 'C001', 'Open')";
            Assert.Equal(ErrorCodes.ModuleNotLicensed,
                Assert.Throws<AppError>(() => pos.ExecuteNonQuery()).Code);
        }

        // Delete through the real service (soft-delete UPDATE).
        var delete = await Assert.ThrowsAsync<AppError>(
            () => _cards.DeleteCostCenterAsync("C001", saved, "tester"));
        Assert.Equal(ErrorCodes.LicenseReadOnly, delete.Code);

        // Nothing was written.
        var centers = await _cards.GetCostCentersAsync("C001");
        Assert.Single(centers);
    }

    [Fact]
    public async Task ReadOnly_AllowsReadExportBackupAndSystemBookkeeping()
    {
        Licensed();
        await _cards.SaveCostCenterAsync("C001", NewCenter("CC1"), "tester");

        ReadOnly();
        WriteGate.EnsureCanExportExistingData();

        // Read/export path: existing data stays readable.
        var centers = await _cards.GetCostCentersAsync("C001");
        Assert.Single(centers);

        using var connection = new GuardedSqliteConnection(_cs);
        connection.Open();
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT COUNT(*) FROM cost_centers";
            Assert.Equal(1L, Convert.ToInt64(read.ExecuteScalar()));
        }

        // Backup/export audit bookkeeping and login counter reset
        // are allowlisted system writes.
        using (var audit = connection.CreateCommand())
        {
            audit.CommandText =
                "INSERT INTO security_audit_log (id, event_type, details) VALUES (1, 'BACKUP_CREATED', 'existing data')";
            Assert.Equal(1, audit.ExecuteNonQuery());
        }
        using (var login = connection.CreateCommand())
        {
            login.CommandText =
                "UPDATE users SET failed_login_count = 0, locked_until = NULL WHERE user_id = 'u1'";
            Assert.Equal(1, login.ExecuteNonQuery());
        }

        // But a credential edit is a business write: refused.
        using (var password = connection.CreateCommand())
        {
            password.CommandText = "UPDATE users SET password_hash = 'new' WHERE user_id = 'u1'";
            Assert.Throws<AppError>(() => password.ExecuteNonQuery());
        }
    }

    [Fact]
    public async Task Licensed_WritesUnaffected_AndSystemScopeBypasses()
    {
        Licensed();
        var id = await _cards.SaveCostCenterAsync("C001", NewCenter("CC9"), "tester");
        await _cards.DeleteCostCenterAsync("C001", id, "tester");
        Assert.Empty(await _cards.GetCostCentersAsync("C001"));

        // Startup/migration/seed scope writes even in read-only.
        ReadOnly();
        using (WriteGate.SystemScope("test migration"))
        using (var connection = new GuardedSqliteConnection(_cs))
        {
            connection.Open();
            using var ddl = connection.CreateCommand();
            ddl.CommandText = "CREATE TABLE migrated_probe (id INTEGER)";
            ddl.ExecuteNonQuery();
        }
    }

    [Fact]
    public void Classifier_ReadsAndLiteralsPass_WritesRefused()
    {
        ReadOnly();
        // Reads, pragmas, and write verbs inside literals pass.
        WriteGate.EnsureSql("SELECT 'DELETE FROM items' AS note FROM items");
        WriteGate.EnsureSql("PRAGMA integrity_check");
        WriteGate.EnsureSql("WITH x AS (SELECT 1) SELECT * FROM x");
        // Multi-statement batch with a write is refused.
        Assert.Throws<AppError>(
            () => WriteGate.EnsureSql("SELECT 1; UPDATE items SET name = 'x'"));
        // Data-modifying CTE is refused.
        Assert.Throws<AppError>(
            () => WriteGate.EnsureSql(
                "WITH x AS (DELETE FROM items RETURNING id) SELECT * FROM x"));
        // DDL outside migration scope is refused.
        Assert.Throws<AppError>(() => WriteGate.EnsureSql("DROP TABLE items"));
    }
}
