using System;
using System.IO;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Database-at-rest encryption (stage 5, owner 2026-12-30):
/// SQLite3 Multiple Ciphers page encryption with a random
/// per-company key, safe migration of an existing plaintext
/// database (pre-migration backup + count verification), wrong/no
/// key refusal, and a new key after a local-backup restore.
/// Also pins the local-vs-vendor backup distinction: the local
/// backup is portable under the same program version with no
/// device/DPAPI key; the vendor daily backup is sealed to the
/// vendor public key only.
/// </summary>
public sealed class DbEncT : IDisposable
{
    private readonly string _dir;
    private readonly string? _oldKeyDir;

    public DbEncT()
    {
        _dir = Path.Combine(Path.GetTempPath(),
            "shoutech-dbenc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _oldKeyDir = DbEnc.KeyDirOverride;
        DbEnc.KeyDirOverride = Path.Combine(_dir, "keys");
    }

    public void Dispose()
    {
        DbEnc.KeyDirOverride = _oldKeyDir;
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* temp cleanup best effort */ }
    }

    private string CreatePlainDb(string name = "company.db", int rows = 5)
    {
        var path = Path.Combine(_dir, name);
        using var c = new SqliteConnection($"Data Source={path};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "CREATE TABLE items(id INTEGER PRIMARY KEY, name TEXT);";
        cmd.ExecuteNonQuery();
        for (var i = 1; i <= rows; i++)
        {
            using var ins = c.CreateCommand();
            ins.CommandText = $"INSERT INTO items VALUES({i}, 'item-{i}')";
            ins.ExecuteNonQuery();
        }
        return path;
    }

    private static long Count(string path, string? password)
    {
        var cs = password is null
            ? $"Data Source={path};Pooling=False;Mode=ReadOnly"
            : $"Data Source={path};Pooling=False;Mode=ReadOnly;Password={password}";
        using var c = new SqliteConnection(cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM items";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void ExistingPlaintextDatabaseMigratesWithPreBackupAndCounts()
    {
        var db = CreatePlainDb(rows: 7);
        Assert.True(DbEnc.IsPlaintextDatabase(db));

        var result = DbEnc.EnsureEncrypted(db);

        Assert.True(result.Migrated);
        Assert.NotNull(result.PreMigrationBackup);
        Assert.True(File.Exists(result.PreMigrationBackup));
        Assert.True(DbEnc.IsPlaintextDatabase(result.PreMigrationBackup!));
        Assert.Equal(1, result.TableCount);
        Assert.Equal(7, result.RowCount);
        Assert.False(DbEnc.IsPlaintextDatabase(db));

        var password = DbEnc.PasswordFor(db);
        Assert.NotNull(password);
        Assert.Equal(7, Count(db, password));

        // Second call: already encrypted, no re-migration.
        var again = DbEnc.EnsureEncrypted(db);
        Assert.False(again.Migrated);
    }

    [Fact]
    public void NoKeyAndWrongKeyAreRefused()
    {
        var db = CreatePlainDb();
        DbEnc.EnsureEncrypted(db);
        Assert.ThrowsAny<Exception>(() => Count(db, null));
        Assert.ThrowsAny<Exception>(() => Count(db,
            "0000000000000000000000000000000000000000000000000000000000000000"));
    }

    [Fact]
    public void NewDatabaseKeyIsRandomPerDatabase()
    {
        var a = Path.Combine(_dir, "a.db");
        var b = Path.Combine(_dir, "b.db");
        DbEnc.EnsureEncrypted(a);
        DbEnc.EnsureEncrypted(b);
        Assert.NotNull(DbEnc.PasswordFor(a));
        Assert.NotEqual(DbEnc.PasswordFor(a), DbEnc.PasswordFor(b));
    }

    [Fact]
    public void RestoreRotatesToANewDeviceKey()
    {
        var db = CreatePlainDb(rows: 3);
        DbEnc.EnsureEncrypted(db);
        var oldPassword = DbEnc.PasswordFor(db);

        var pre = DbEnc.RotateKeyAfterRestore(db);

        Assert.NotNull(pre);
        Assert.True(File.Exists(pre));
        var newPassword = DbEnc.PasswordFor(db);
        Assert.NotNull(newPassword);
        Assert.NotEqual(oldPassword, newPassword);
        Assert.Equal(3, Count(db, newPassword));
        // The source device's key no longer opens this database.
        Assert.ThrowsAny<Exception>(() => Count(db, oldPassword));
    }

    [Fact]
    public void NewCompanyDatabaseIsEncryptedFromFirstConnection()
    {
        // Owner 2026-12-30: no plaintext phase and no rekey at
        // selection. Key exists before the file; the first
        // centrally-normalized connection creates it encrypted.
        var db = Path.Combine(_dir, "fresh.db");
        var first = DbEnc.EnsureEncrypted(db);
        Assert.False(first.Migrated);
        Assert.Null(first.PreMigrationBackup);
        Assert.NotNull(DbEnc.PasswordFor(db));

        var cs = DatabaseRuntime.NormalizeSqliteConnectionString(db);
        using (var c = new SqliteConnection(cs))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE items(id INTEGER PRIMARY KEY, name TEXT);" +
                "INSERT INTO items VALUES(1, 'x');";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        Assert.False(DbEnc.IsPlaintextDatabase(db));
        Assert.Empty(Directory.GetFiles(_dir, "*.pre-enc-*.bak"));
        // Selection-time call is a no-op: already encrypted.
        Assert.False(DbEnc.EnsureEncrypted(db).Migrated);
        Assert.Equal(1, Count(db, DbEnc.PasswordFor(db)));
    }

    [Fact]
    public void LockedDatabaseErrorIsNumberedCatalogCode()
    {
        var locked = DbEnc.Locked(new IOException(
            "The process cannot access the file because it is being used by another process."));
        Assert.Equal(ErrorCodes.CompanyDatabaseLocked, locked.Code);
        Assert.Equal("CO-3014", locked.Code);
        Assert.True(DbEnc.IsLocked(new IOException("database is locked")));
        Assert.False(DbEnc.IsLocked(new InvalidOperationException("other")));
    }

    [Fact]
    public void LocalBackupIsPortableSameVersionOnly()
    {
        // Portable password is program-derived: identical without
        // any device key file, unlike the legacy DPAPI key.
        Assert.Equal(LocalBackupKey.PortablePassword(),
            LocalBackupKey.PortablePassword());
        Assert.Equal(64, LocalBackupKey.PortablePassword().Length);

        var same = new SteiManifest
        {
            BackupKind = LocalBackupKey.Kind,
            ApplicationVersion = LocalBackupKey.CurrentProgramVersion,
        };
        Assert.True(LocalBackupKey.IsPortable(same));
        LocalBackupKey.RequireSameProgramVersion(same); // no throw
        Assert.Equal(LocalBackupKey.PortablePassword(),
            LocalBackupKey.PasswordFor(same));

        var different = new SteiManifest
        {
            BackupKind = LocalBackupKey.Kind,
            ApplicationVersion = "0.0.0.0",
        };
        Assert.Throws<InvalidDataException>(
            () => LocalBackupKey.RequireSameProgramVersion(different));

        // Legacy package: not portable, device key path.
        Assert.False(LocalBackupKey.IsPortable(new SteiManifest()));
    }

    [Fact]
    public void CompanyCreationFailureIsNumberedLocalizedAndRetryCleansPartial()
    {
        // Man live 2026-12-30 22:45: creation after a failed
        // attempt showed generic APP-3003 unexpected error.
        Assert.Equal("CO-3015", ErrorCodes.CompanyCreationFailed);
        var root = FindRepoRoot();
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(
                Path.Combine(root, "app", "Resources", "Errors", lang + ".json")));
            var entry = doc.RootElement.GetProperty("CO-3015");
            Assert.Contains("{0}", entry.GetProperty("message").GetString());
            Assert.False(string.IsNullOrWhiteSpace(
                entry.GetProperty("hint").GetString()));
        }
        var company = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "Company.cs"));
        Assert.Contains("PrepareManagedTarget(request, code)", company);
        Assert.Contains("CleanupPartialManagedDb(managedTarget)", company);
        Assert.Contains("ErrorCodes.CompanyCreationFailed", company);
        var wizard = File.ReadAllText(
            Path.Combine(root, "app", "Views", "StpWiz.xaml.cs"));
        Assert.DoesNotContain("APP-3003", wizard);
        Assert.DoesNotContain("UnexpectedCreateError", wizard);
        Assert.Contains("AppHost.Errors.Resolve(errorCode, ex.Message)", wizard);

        // Live log cause: pooled connection held mo3tamad.db and
        // IsPlaintextDatabase's default-share open threw.
        var dbEnc = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "DbEnc.cs"));
        Assert.Contains("FileShare.ReadWrite | FileShare.Delete", dbEnc);
        Assert.DoesNotContain("File.OpenRead(dbPath)", dbEnc);

        // Only company DB + log.log readable names in Data.
        var data = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "Data.cs"));
        Assert.Contains("\"e.stc\"", data);
        Assert.Contains("\"n.stc\"", data);
        Assert.Contains("\"log.log\"", data);
        var prefDb = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "PrefDb.cs"));
        Assert.Contains("\"sys.stc\"", prefDb);
        var entitlements = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "Entitlements.cs"));
        Assert.Contains("\"seen2.stc\"", entitlements);

        // Preferences save before/without license; UiScale walks
        // non-visual logical children safely.
        var writeGate = File.ReadAllText(
            Path.Combine(root, "src", "Dom", "WriteGate.cs"));
        Assert.Contains("\"user_preferences\"", writeGate);
        var uiScale = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "UiScaleSvc.cs"));
        Assert.Contains("WpfTree.VisualChildren(node)", uiScale);
        Assert.Contains("WpfTree.VisualChildren(root)", uiScale);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
               && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("Repository root not found.");
    }
}
