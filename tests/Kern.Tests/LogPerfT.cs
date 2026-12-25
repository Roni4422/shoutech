using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Login-slowness regression (2026-12-10): permission re-seeding
/// and recycle-bin badge refresh must be read-only when the
/// database is already current, and must self-heal when it is not.
/// </summary>
public sealed class LoginPerformanceTests
{
    [Fact]
    public async Task EnsureDatabase_SecondPassWritesNothing_AndPreservesCustomGrants()
    {
        using var db = await MigratedDbAsync();
        Exec(db, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) " +
                 "VALUES ('C1','C1','Test Co','Test Co','SAR','en',1,0,'2026-01-01T00:00:00')");
        Exec(db, "INSERT INTO roles (company_id, role_code, role_name) VALUES " +
                 "('C1','ROLE_USER','User'),('C1','ROLE_VIEWER','Viewer'),('C1','ROLE_ADMINISTRATOR','Administrator')");

        SqliteSchemaBootstrapper.EnsureDatabase(db.ConnectionString);
        Assert.True(Scalar(db, "SELECT COUNT(*) FROM permissions") >= 400);
        Assert.Equal(0, Scalar(db,
            "SELECT COUNT(*) FROM role_permissions rp JOIN roles r ON r.role_id=rp.role_id " +
            "JOIN permissions p ON p.permission_id=rp.permission_id " +
            "WHERE r.role_code='ROLE_USER' AND p.permission_code IN " +
            "('SYS.PERMISSIONS.MANAGE','ACC.PERIOD.CLOSE','ACC.PERIOD.REOPEN')"));

        // Custom grant + protected grant + missing baseline + stale metadata.
        Exec(db, "INSERT INTO permissions (permission_code, permission_name, operation_code) " +
                 "VALUES ('CUSTOM.KEEP','Custom keep','MANAGE')");
        Exec(db, "INSERT INTO role_permissions (role_id, permission_id) " +
                 "SELECT r.role_id, p.permission_id FROM roles r, permissions p " +
                 "WHERE r.role_code IN ('ROLE_USER','ROLE_VIEWER') AND p.permission_code='CUSTOM.KEEP'");
        Exec(db, "INSERT OR IGNORE INTO role_permissions (role_id, permission_id) " +
                 "SELECT r.role_id, p.permission_id FROM roles r, permissions p " +
                 "WHERE r.role_code='ROLE_USER' AND p.permission_code='SYS.PERMISSIONS.MANAGE'");
        Exec(db, "DELETE FROM role_permissions WHERE role_id IN " +
                 "(SELECT role_id FROM roles WHERE role_code='ROLE_USER') AND permission_id IN " +
                 "(SELECT permission_id FROM permissions WHERE permission_code='ACC.JOURNAL.VIEW')");
        Exec(db, "UPDATE permissions SET permission_name='stale' WHERE permission_code='ACC.JOURNAL.VIEW'");

        SqliteSchemaBootstrapper.EnsureDatabase(db.ConnectionString);

        Assert.Equal(2, Scalar(db,
            "SELECT COUNT(*) FROM role_permissions rp JOIN permissions p ON p.permission_id=rp.permission_id " +
            "WHERE p.permission_code='CUSTOM.KEEP'"));
        Assert.Equal(0, Scalar(db,
            "SELECT COUNT(*) FROM role_permissions rp JOIN roles r ON r.role_id=rp.role_id " +
            "JOIN permissions p ON p.permission_id=rp.permission_id " +
            "WHERE r.role_code='ROLE_USER' AND p.permission_code='SYS.PERMISSIONS.MANAGE'"));
        Assert.Equal(1, Scalar(db,
            "SELECT COUNT(*) FROM role_permissions rp JOIN roles r ON r.role_id=rp.role_id " +
            "JOIN permissions p ON p.permission_id=rp.permission_id " +
            "WHERE r.role_code='ROLE_USER' AND p.permission_code='ACC.JOURNAL.VIEW'"));
        Assert.NotEqual("stale", Text(db,
            "SELECT permission_name FROM permissions WHERE permission_code='ACC.JOURNAL.VIEW'"));

        // Any write to the seeded tables now leaves evidence.
        Exec(db, "CREATE TABLE write_audit (n INTEGER NOT NULL); INSERT INTO write_audit VALUES (0)");
        foreach (var table in new[] { "permission_groups", "permissions", "role_permissions" })
        foreach (var verb in new[] { "INSERT", "UPDATE", "DELETE" })
            Exec(db, $"CREATE TRIGGER audit_{table}_{verb.ToLowerInvariant()} AFTER {verb} ON {table} " +
                     "BEGIN UPDATE write_audit SET n=n+1; END");

        var watch = Stopwatch.StartNew();
        SqliteSchemaBootstrapper.EnsureDatabase(db.ConnectionString);
        watch.Stop();

        Assert.Equal(0, Scalar(db, "SELECT n FROM write_audit"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5),
            $"Current-database EnsureDatabase took {watch.Elapsed}.");
    }

    [Fact]
    public void CompanySavePaths_NeverRunSchemaCheckOnUiThread()
    {
        // Man live 2026-12-25: editing company info froze the window
        // until the saved notice. The synchronous schema/permission
        // check must stay behind the off-thread wrapper on every
        // company save/load path, with visible progress in ComWin.
        var root = FindRepoRoot();
        foreach (var rel in new[] { "app/SvcApp/Company.cs", "app/SvcApp/Permissions.cs" })
        {
            var src = File.ReadAllText(Path.Combine(root, rel));
            Assert.DoesNotContain("SqliteSchemaBootstrapper.EnsureDatabase(", src);
            Assert.Contains("EnsureDatabaseAsync(", src);
        }
        var comWin = File.ReadAllText(Path.Combine(root, "app/Views/ComWin.xaml.cs"));
        Assert.Contains("editSaveProgress.Visibility = Visibility.Visible", comWin);
        Assert.Contains("_savingCompanyEdit", comWin);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public async Task RecycleBinCount_IsDirect_AndAuditTriggersAreNoOpWhenCurrent()
    {
        using var db = await MigratedDbAsync();
        PointAppAt(db.Path);
        Exec(db, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code, language_code, is_active, is_deleted, created_at) " +
                 "VALUES ('C1','C1','Test Co','Test Co','SAR','en',1,0,'2026-01-01T00:00:00')," +
                 "('C2','C2','Other Co','Other Co','SAR','en',1,0,'2026-01-01T00:00:00')");
        Exec(db, "INSERT INTO item_groups (company_id, card_no, group_code, group_name, is_deleted) VALUES " +
                 "('C1',1,'1','Deleted one',1),('C1',2,'2','Deleted two',1)," +
                 "('C1',3,'3','Alive',0),('C2',1,'1','Other company',1)");
        Exec(db, "INSERT INTO warehouses (company_id, card_no, warehouse_code, warehouse_name_ar, is_deleted) VALUES " +
                 "('C1',1,1,'Deleted warehouse',1)");
        Exec(db, "INSERT INTO parties (id, company_id, kind, code, name_en, is_deleted) VALUES " +
                 "('P1','C1','C','P1','Deleted party',1)");

        var watch = Stopwatch.StartNew();
        var count = await RecycleBinSvc.CountAsync("C1");
        watch.Stop();

        Assert.Equal(4, count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5),
            $"RecycleBinSvc.CountAsync took {watch.Elapsed}.");
        // Counting must not install audit triggers.
        Assert.Equal(0, Scalar(db,
            "SELECT COUNT(*) FROM sqlite_master WHERE type='trigger' AND name LIKE 'trg_audit_%'"));

        await RecycleBinSvc.InitializeAuditInfrastructureAsync();
        var installed = TriggerSnapshot(db);
        Assert.NotEmpty(installed);

        watch.Restart();
        await RecycleBinSvc.InitializeAuditInfrastructureAsync();
        watch.Stop();
        Assert.Equal(installed, TriggerSnapshot(db));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5),
            $"Current-trigger InitializeAuditInfrastructureAsync took {watch.Elapsed}.");

        // A dropped trigger self-heals, and soft delete is audited.
        var dropped = installed[0].Split('|')[0];
        Exec(db, $"DROP TRIGGER \"{dropped}\"");
        await RecycleBinSvc.InitializeAuditInfrastructureAsync();
        Assert.Contains(TriggerSnapshot(db), row => row.StartsWith(dropped + "|", StringComparison.Ordinal));

        var before = Scalar(db, "SELECT COUNT(*) FROM deletion_audit_log");
        Exec(db, "UPDATE item_groups SET is_deleted=1 WHERE company_id='C1' AND group_code='3'");
        Assert.True(Scalar(db, "SELECT COUNT(*) FROM deletion_audit_log") > before);
    }

    private static List<string> TriggerSnapshot(TestDb db)
    {
        var rows = new List<string>();
        using var connection = Open(db.Path);
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name, rowid, COALESCE(sql,'') FROM sqlite_master " +
            "WHERE type='trigger' AND name LIKE 'trg_audit_%' ORDER BY name";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add($"{reader.GetString(0)}|{reader.GetInt64(1)}|{reader.GetString(2)}");
        return rows;
    }

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string Path { get; init; }
        public string ConnectionString => new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true
        }.ToString();

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (Exception ex) { Console.WriteLine($"Temp cleanup failed: {ex.Message}"); }
        }
    }

    private static async Task<TestDb> MigratedDbAsync()
    {
        var root = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "login-perf-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = System.IO.Path.Combine(root, "login.db");
        Assert.True((await TstMig.ApplyAllAsync("SQLite", path)).Success);
        return new TestDb { Root = root, Path = path };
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

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true
        }.ToString());
        db.Open();
        return db;
    }

    private static void Exec(TestDb db, string sql)
    {
        using var connection = Open(db.Path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Scalar(TestDb db, string sql)
    {
        using var connection = Open(db.Path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Text(TestDb db, string sql)
    {
        using var connection = Open(db.Path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }
}
