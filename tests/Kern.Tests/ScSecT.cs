using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Shared-critical slice D: backup key custody (never silently replace
/// an unreadable key; password-protected recovery export/import) and
/// password-only sign-in safety (persisted global throttle, password
/// uniqueness). DPAPI is replaced by an XOR stand-in so the store logic
/// runs on any OS; the Windows DPAPI path itself needs a Windows run.
/// </summary>
public class ScSecurityTests
{
    private static byte[] Xor(byte[] data, byte key) =>
        data.Select(b => (byte)(b ^ key)).ToArray();

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(),
            "shoutech-scsec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ── D1: backup key ────────────────────────────────────────────

    [Fact]
    public void CorruptKey_IsRefusedLoudly_AndNeverReplaced()
    {
        var dir = TempDir();
        try
        {
            var keyPath = Path.Combine(dir, "bkpkey.dat");
            File.WriteAllText(keyPath, "not-base64!!!");
            var before = File.ReadAllText(keyPath);

            var ex = Assert.Throws<AppError>(() => BackupKeyStore.LoadOrCreate(
                keyPath, null, b => Xor(b, 0x5A), b => Xor(b, 0x5A)));

            Assert.Equal(ErrorCodes.BackupKeyUnreadable, ex.Code);
            // The corrupt file is preserved byte-for-byte for recovery.
            Assert.Equal(before, File.ReadAllText(keyPath));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void WrongProfileKey_IsRefused_NotRegenerated()
    {
        var dir = TempDir();
        try
        {
            var keyPath = Path.Combine(dir, "bkpkey.dat");
            var (password, created) = BackupKeyStore.LoadOrCreate(
                keyPath, null, b => Xor(b, 0x11), b => Xor(b, 0x11));
            Assert.True(created);
            Assert.False(string.IsNullOrWhiteSpace(password));

            // Same file under a different profile (unprotect fails /
            // yields garbage): must refuse, not mint a new key.
            Assert.Throws<AppError>(() => BackupKeyStore.LoadOrCreate(
                keyPath, null, b => Xor(b, 0x22),
                b => throw new System.Security.Cryptography.CryptographicException(
                    "wrong profile")));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void RecoveryKey_ExportImport_RoundTripsToNewProfile()
    {
        var dirA = TempDir();
        var dirB = TempDir();
        try
        {
            var keyA = Path.Combine(dirA, "bkpkey.dat");
            var (password, _) = BackupKeyStore.LoadOrCreate(
                keyA, null, b => Xor(b, 0x11), b => Xor(b, 0x11));
            var exportPath = Path.Combine(dirA, "recovery.stbk");
            BackupKeyStore.ExportRecoveryKey(password, exportPath, "recovery-pass-1");

            // Wrong recovery password: refused, nothing installed.
            var keyB = Path.Combine(dirB, "bkpkey.dat");
            var ex = Assert.Throws<AppError>(() => BackupKeyStore.ImportRecoveryKey(
                exportPath, "wrong-password", keyB, null,
                b => Xor(b, 0x22), b => Xor(b, 0x22), replaceDifferentKey: false));
            Assert.Equal(ErrorCodes.BackupRecoveryKeyInvalid, ex.Code);
            Assert.False(File.Exists(keyB));

            // Correct password on the "new machine" (different protect):
            // the same package password comes back, so old backups open.
            Assert.True(BackupKeyStore.ImportRecoveryKey(
                exportPath, "recovery-pass-1", keyB, null,
                b => Xor(b, 0x22), b => Xor(b, 0x22), replaceDifferentKey: false));
            var (restored, created) = BackupKeyStore.LoadOrCreate(
                keyB, null, b => Xor(b, 0x22), b => Xor(b, 0x22));
            Assert.False(created);
            Assert.Equal(password, restored);
            Assert.Equal(BackupKeyStore.Fingerprint(password),
                BackupKeyStore.Fingerprint(restored));
        }
        finally
        {
            Directory.Delete(dirA, recursive: true);
            Directory.Delete(dirB, recursive: true);
        }
    }

    [Fact]
    public void RecoveryImport_DifferentExistingKey_NeedsConfirm_AndPreserves()
    {
        var dir = TempDir();
        try
        {
            var keyPath = Path.Combine(dir, "bkpkey.dat");
            var (existing, _) = BackupKeyStore.LoadOrCreate(
                keyPath, null, b => Xor(b, 0x33), b => Xor(b, 0x33));

            var otherDir = TempDir();
            try
            {
                var (other, _) = BackupKeyStore.LoadOrCreate(
                    Path.Combine(otherDir, "bkpkey.dat"), null,
                    b => Xor(b, 0x44), b => Xor(b, 0x44));
                var exportPath = Path.Combine(otherDir, "recovery.stbk");
                BackupKeyStore.ExportRecoveryKey(other, exportPath, "recovery-pass-2");

                // Without confirm: nothing changes.
                Assert.False(BackupKeyStore.ImportRecoveryKey(
                    exportPath, "recovery-pass-2", keyPath, null,
                    b => Xor(b, 0x33), b => Xor(b, 0x33), replaceDifferentKey: false));
                var (still, _) = BackupKeyStore.LoadOrCreate(
                    keyPath, null, b => Xor(b, 0x33), b => Xor(b, 0x33));
                Assert.Equal(existing, still);

                // With confirm: replaced, old key file preserved as copy.
                Assert.True(BackupKeyStore.ImportRecoveryKey(
                    exportPath, "recovery-pass-2", keyPath, null,
                    b => Xor(b, 0x33), b => Xor(b, 0x33), replaceDifferentKey: true));
                var (now, _) = BackupKeyStore.LoadOrCreate(
                    keyPath, null, b => Xor(b, 0x33), b => Xor(b, 0x33));
                Assert.Equal(other, now);
                Assert.NotEmpty(Directory.GetFiles(dir, "bkpkey.dat.replaced-*"));
            }
            finally { Directory.Delete(otherDir, recursive: true); }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void RecoveryExport_ShortPassword_Refused()
    {
        var dir = TempDir();
        try
        {
            var (password, _) = BackupKeyStore.LoadOrCreate(
                Path.Combine(dir, "bkpkey.dat"), null,
                b => Xor(b, 0x55), b => Xor(b, 0x55));
            var ex = Assert.Throws<AppError>(() => BackupKeyStore.ExportRecoveryKey(
                password, Path.Combine(dir, "recovery.stbk"), "short"));
            Assert.Equal(ErrorCodes.BackupRecoveryKeyInvalid, ex.Code);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ── D2: passcode throttle + uniqueness ────────────────────────

    private static async Task<SqliteConnection> OpenThrottleDbAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var create = connection.CreateCommand();
        create.CommandText = """
            CREATE TABLE passcode_login_throttle (
                company_code TEXT PRIMARY KEY,
                failed_count INTEGER NOT NULL DEFAULT 0,
                locked_until TEXT,
                updated_at TEXT
            );
            CREATE TABLE companies (
                company_id TEXT PRIMARY KEY, company_code TEXT,
                is_active INTEGER NOT NULL DEFAULT 1,
                is_deleted INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE users (
                user_id TEXT PRIMARY KEY, company_id TEXT, username TEXT,
                password_hash TEXT, password_salt TEXT,
                is_active INTEGER NOT NULL DEFAULT 1,
                is_deleted INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO companies VALUES ('c1', 'ACME', 1, 0);
            """;
        await create.ExecuteNonQueryAsync();
        return connection;
    }

    [Fact]
    public async Task PasscodeThrottle_EngagesAtThreshold_AndResetsOnSuccess()
    {
        await using var db = await OpenThrottleDbAsync();
        var (maxAttempts, _) = LoginLockout.GetConfiguredLimits();
        var now = DateTime.UtcNow;

        LoginLockout.State state = LoginLockout.Clean;
        for (var i = 0; i < maxAttempts; i++)
            state = await PasscodeThrottle.RegisterFailureAsync(db, false, "ACME", now);

        Assert.True(LoginLockout.IsLocked(state, now));
        var loaded = await PasscodeThrottle.LoadAsync(db, false, "ACME");
        Assert.True(LoginLockout.IsLocked(loaded, now));
        Assert.Equal(maxAttempts, loaded.FailedCount);

        // Other companies are not throttled by ACME's failures.
        var other = await PasscodeThrottle.LoadAsync(db, false, "OTHER");
        Assert.False(LoginLockout.IsLocked(other, now));

        await PasscodeThrottle.ResetAsync(db, false, "ACME");
        var cleared = await PasscodeThrottle.LoadAsync(db, false, "ACME");
        Assert.Equal(0, cleared.FailedCount);
        Assert.False(LoginLockout.IsLocked(cleared, now));
    }

    [Fact]
    public async Task PasscodeThrottle_ExpiredLock_RestartsCount()
    {
        await using var db = await OpenThrottleDbAsync();
        var (maxAttempts, lockoutMinutes) = LoginLockout.GetConfiguredLimits();
        var start = DateTime.UtcNow;
        for (var i = 0; i < maxAttempts; i++)
            await PasscodeThrottle.RegisterFailureAsync(db, false, "ACME", start);

        var afterWait = start.AddMinutes(lockoutMinutes + 1);
        var state = await PasscodeThrottle.RegisterFailureAsync(
            db, false, "ACME", afterWait);
        Assert.Equal(1, state.FailedCount);
        Assert.False(LoginLockout.IsLocked(state, afterWait));
    }

    private static async Task InsertUserAsync(
        SqliteConnection db, string id, string username, string password)
    {
        var created = PwdHash.Create(password);
        await using var insert = db.CreateCommand();
        insert.CommandText =
            "INSERT INTO users VALUES (@id, 'c1', @user, @hash, @salt, 1, 0)";
        insert.Parameters.AddWithValue("@id", id);
        insert.Parameters.AddWithValue("@user", username);
        insert.Parameters.AddWithValue("@hash", created.Hash);
        insert.Parameters.AddWithValue("@salt", created.Salt);
        await insert.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task PasswordUniqueness_DuplicateRefused_SingleMatchAllowed()
    {
        await using var db = await OpenThrottleDbAsync();
        await InsertUserAsync(db, "u1", "alice", "1234");
        await InsertUserAsync(db, "u2", "bob", "9876");

        // A second user choosing alice's password is refused (AUTH-2007).
        var ex = await Assert.ThrowsAsync<AppError>(() =>
            PwdUniqueness.EnsureUniqueAsync(db, false, "ACME", "1234",
                excludeUserId: "u2"));
        Assert.Equal(ErrorCodes.PasswordNotUnique, ex.Code);

        // Alice keeping her own password (self excluded) is fine, and a
        // fresh password is fine: single-match passcode login stands.
        await PwdUniqueness.EnsureUniqueAsync(db, false, "ACME", "1234",
            excludeUserId: "u1");
        await PwdUniqueness.EnsureUniqueAsync(db, false, "ACME", "5555",
            excludeUserId: "u2");
        Assert.True(await PwdUniqueness.MatchesAnyAsync(
            db, false, "ACME", "9876", excludeUsername: "alice"));
        Assert.False(await PwdUniqueness.MatchesAnyAsync(
            db, false, "ACME", "9876", excludeUsername: "bob"));
    }
}
