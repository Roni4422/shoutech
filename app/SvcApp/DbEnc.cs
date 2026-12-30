// ========================================================================
// FILE: Services/DbEnc.cs
// PROJECT: SHOUTECH ERP — database-at-rest encryption (stage 5,
// owner decision 2026-12-30: implement, not research only)
//
// SQLite company databases are encrypted page-by-page by the proven
// SQLite3 Multiple Ciphers engine (MIT; ChaCha20-Poly1305 scheme),
// never by hand-written page encryption. Each company database gets
// a random 32-byte key. The key is stored DPAPI-protected
// (CurrentUser) on Windows; a recovery copy of the key is wrapped
// with the vendor company public key when one is configured, so the
// developer can recover a database whose device key is lost — the
// same envelope pattern as the vendor daily backup. Existing
// plaintext databases migrate safely: a pre-migration backup copy is
// taken first, table counts are verified after encryption, and any
// failure leaves the plaintext database untouched.
//
// Two backup kinds must never be confused (owner 2026-12-30):
//   * LOCAL backup — portable: the same program version opens it on
//     any device; it is NOT bound to a device or DPAPI. After a
//     restore on a new device a NEW database key is generated for
//     that device (RotateKeyAfterRestore).
//   * VENDOR daily backup — sealed to the vendor public key; only
//     the developer private key opens it (see VndBkp.cs).
//
// PostgreSQL has no internal page encryption in this design and no
// modified build is used: protection is BitLocker/full-disk
// encryption + strict folder permissions + installer warning. This
// file only reports that status; it never claims otherwise.
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ShouTech.App.Configuration;
using ShouTech.Domain;

namespace ShouTech.App.Services
{
    /// <summary>SQLite database encryption key custody and safe
    /// migration of existing plaintext company databases.</summary>
    internal static class DbEnc
    {
        public const string CipherScheme = "chacha20";

        private static readonly object Sync = new();
        private static readonly JsonSerializerOptions WrapJson =
            new() { WriteIndented = true };

        /// <summary>Test seam: overrides the key-store folder.
        /// Null in production: key containers are files in the
        /// Data root (owner layout 2026-12-30, no kys folder).</summary>
        internal static string? KeyDirOverride { get; set; }

        private static string KeyDir => KeyDirOverride ?? AppPaths.Data;

        /// <summary>Moves the key container with its database when
        /// the company folder/file is renamed: the key file name
        /// is a hash of the database path, so a rename without
        /// this would orphan the encrypted database.</summary>
        internal static void RelocateKey(string oldDbPath, string newDbPath)
        {
            lock (Sync)
            {
                foreach (var suffix in new[] { "", ".wrp" })
                {
                    var oldKey = KeyPathFor(oldDbPath) + suffix;
                    var newKey = KeyPathFor(newDbPath) + suffix;
                    if (!File.Exists(oldKey) || File.Exists(newKey)) continue;
                    Directory.CreateDirectory(KeyDir);
                    File.Move(oldKey, newKey);
                }
            }
        }

        private static string KeyPathFor(string dbPath)
        {
            var id = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(Path.GetFullPath(dbPath).ToLowerInvariant())))
                .ToLowerInvariant()[..32];
            return Path.Combine(KeyDir, id + ".stc");
        }

        private static string WrapPathFor(string dbPath) =>
            KeyPathFor(dbPath) + ".wrp";

        /// <summary>True when the file starts with the plaintext
        /// SQLite header. An encrypted database does not.</summary>
        public static bool IsPlaintextDatabase(string dbPath)
        {
            if (!File.Exists(dbPath) || new FileInfo(dbPath).Length < 16)
                return false;
            Span<byte> head = stackalloc byte[16];
            // Shared read: pooled SQLite connections hold the live
            // file; a default-share open fails "being used by
            // another process" on the program's own handle
            // (Man live 2026-12-30, company creation).
            using var fs = new FileStream(dbPath, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return fs.Read(head) == 16
                && Encoding.ASCII.GetString(head).StartsWith("SQLite format 3", StringComparison.Ordinal);
        }

        /// <summary>The stored key for this database as a connection
        /// password (hex), or null when no key exists yet. Never
        /// creates a key — creation is EnsureKey's explicit job, so
        /// read paths and temp/test databases stay untouched.</summary>
        public static string? PasswordFor(string dbPath)
        {
            lock (Sync)
            {
                var key = LoadKey(dbPath);
                return key is null ? null : Convert.ToHexString(key).ToLowerInvariant();
            }
        }

        private static byte[]? LoadKey(string dbPath)
        {
            var path = KeyPathFor(dbPath);
            if (!File.Exists(path))
            {
                // Legacy kys/<id>.stc and dbkeys/<id>.key move once.
                var legacy = new[]
                {
                    Path.Combine(AppPaths.Data, "kys", Path.GetFileName(path)),
                    Path.Combine(AppPaths.Data, "dbkeys",
                        Path.GetFileNameWithoutExtension(path) + ".key"),
                }.FirstOrDefault(File.Exists);
                if (legacy is null)
                    return null;
                Directory.CreateDirectory(KeyDir);
                File.Move(legacy, path);
            }
            var stored = File.ReadAllBytes(path);
            var plain = Unprotect(stored)
                ?? throw new InvalidOperationException(
                    "The database encryption key for this company cannot be read on this device. " +
                    "It was not replaced: replacing it would orphan the encrypted database. " +
                    "Restore the local backup on this device (a new key is generated), " +
                    "or ask the developer to recover the key from the wrapped recovery copy.");
            if (plain.Length != 32)
                throw new InvalidOperationException(
                    "The stored database encryption key is corrupt (wrong length). It was left untouched.");
            return plain;
        }

        /// <summary>Returns the key for this database, generating and
        /// DPAPI-protecting a fresh random one when none exists, and
        /// writing the vendor-wrapped recovery copy when a vendor
        /// public key is configured.</summary>
        public static byte[] EnsureKey(string dbPath)
        {
            lock (Sync)
            {
                var existing = LoadKey(dbPath);
                if (existing is not null)
                    return existing;
                var key = RandomNumberGenerator.GetBytes(32);
                StoreKey(dbPath, key);
                return key;
            }
        }

        private static void StoreKey(string dbPath, byte[] key)
        {
            Directory.CreateDirectory(KeyDir);
            var path = KeyPathFor(dbPath);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, Protect(key));
            File.Move(tmp, path, overwrite: true);
            WriteRecoveryWrap(dbPath, key);
        }

        /// <summary>Recovery copy: the database key wrapped with the
        /// vendor company public key (RSA-OAEP-SHA256). Without a
        /// configured vendor key nothing is written and recovery via
        /// the developer is unavailable — declared, never faked.</summary>
        private static void WriteRecoveryWrap(string dbPath, byte[] key)
        {
            var pem = VndBkp.GetConfiguredPublicKeyPem();
            if (string.IsNullOrWhiteSpace(pem))
                return;
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            if (rsa.KeySize < 2048)
                throw new InvalidOperationException(
                    "The configured vendor public key is smaller than 2048 bits; refusing to wrap a database key with it.");
            var wrapped = rsa.Encrypt(key, RSAEncryptionPadding.OaepSHA256);
            var doc = new Dictionary<string, string>
            {
                ["format"] = "ShouTechDbKeyRecovery",
                ["cipher"] = CipherScheme,
                ["databaseFile"] = Path.GetFileName(dbPath),
                ["wrappedKey"] = Convert.ToBase64String(wrapped),
                ["vendorKeyFingerprint"] = Convert.ToHexString(
                    SHA256.HashData(rsa.ExportSubjectPublicKeyInfo())).ToLowerInvariant(),
            };
            SecSt.Write(WrapPathFor(dbPath),
                JsonSerializer.Serialize(doc, WrapJson),
                WrapPathFor(dbPath) + ".json");
        }

        public sealed record MigrateResult(
            bool Migrated, string? PreMigrationBackup, int TableCount, long RowCount, string Message);

        /// <summary>
        /// Makes this SQLite database encrypted, safely:
        ///   * missing/empty file — key created; the first connection
        ///     (with the password from NormalizeSqliteConnectionString)
        ///     creates it encrypted.
        ///   * already encrypted — key must exist; nothing changes.
        ///   * plaintext with data — pre-migration backup copy first,
        ///     counts recorded, engine rekey, counts + integrity
        ///     verified through the key; on any failure the plaintext
        ///     backup is restored and the error surfaces.
        /// </summary>
        public static MigrateResult EnsureEncrypted(string dbPath)
        {
            var full = Path.GetFullPath(dbPath);
            lock (Sync)
            {
                if (!File.Exists(full) || new FileInfo(full).Length == 0)
                {
                    EnsureKey(full);
                    return new MigrateResult(false, null, 0, 0,
                        "New database will be created encrypted.");
                }
                if (!IsPlaintextDatabase(full))
                {
                    if (LoadKey(full) is null)
                        throw new InvalidOperationException(
                            "This company database is encrypted but its key is missing on this device. " +
                            "Restore the local backup here (a new key is generated for this device), " +
                            "or ask the developer to recover the key from the wrapped recovery copy.");
                    return new MigrateResult(false, null, 0, 0, "Already encrypted.");
                }

                (int Tables, long Rows) before;
                try { before = CountTables(full, password: null); }
                catch (Exception ex) when (IsLocked(ex)) { throw Locked(ex); }
                var stamp = AppClock.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                var preBackup = full + ".pre-enc-" + stamp + ".bak";
                CopyDbFile(full, preBackup);
                var key = EnsureKey(full);
                var password = Convert.ToHexString(key).ToLowerInvariant();
                try
                {
                    Rekey(full, null, password);
                    SqliteConnection.ClearAllPools();
                    if (IsPlaintextDatabase(full))
                        throw new InvalidOperationException(
                            "Encryption did not take effect; the file still has a plaintext header.");
                    var after = CountTables(full, password);
                    if (after != before)
                        throw new InvalidOperationException(
                            $"Row/table counts changed during encryption ({before} -> {after}).");
                    return new MigrateResult(true, preBackup, after.Tables, after.Rows,
                        "Plaintext database encrypted; pre-migration backup kept beside it.");
                }
                catch
                {
                    // Roll back to the verified plaintext copy; the key
                    // stays stored so a retry reuses it.
                    SqliteConnection.ClearAllPools();
                    RestoreCopy(preBackup, full);
                    throw;
                }
            }
        }

        /// <summary>After a local-backup restore on this device the
        /// database must not keep any key relationship with the
        /// source device: a brand-new random key is generated here
        /// and the database is rekeyed to it (plaintext restored
        /// databases are encrypted in the same step). Returns the
        /// pre-rotation backup path, or null for a new/empty file.</summary>
        public static string? RotateKeyAfterRestore(string dbPath)
        {
            var full = Path.GetFullPath(dbPath);
            lock (Sync)
            {
                if (!File.Exists(full) || new FileInfo(full).Length == 0)
                {
                    StoreKey(full, RandomNumberGenerator.GetBytes(32));
                    return null;
                }
                var oldPassword = IsPlaintextDatabase(full) ? null : PasswordFor(full);
                var before = CountTables(full, oldPassword);
                var stamp = AppClock.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                var preBackup = full + ".pre-restore-key-" + stamp + ".bak";
                CopyDbFile(full, preBackup);
                var newKey = RandomNumberGenerator.GetBytes(32);
                var newPassword = Convert.ToHexString(newKey).ToLowerInvariant();
                try
                {
                    Rekey(full, oldPassword, newPassword);
                    SqliteConnection.ClearAllPools();
                    if (CountTables(full, newPassword) != before)
                        throw new InvalidOperationException(
                            "Row/table counts changed while generating the new device key.");
                    StoreKey(full, newKey);
                    return preBackup;
                }
                catch
                {
                    SqliteConnection.ClearAllPools();
                    RestoreCopy(preBackup, full);
                    throw;
                }
            }
        }

        // Rekey needs the file exclusively. A pooled connection
        // from company creation (or a closing second copy) can
        // hold it briefly: release pools and retry, then say
        // plainly that another copy must be closed.
        private static void Rekey(string full, string? oldPassword, string newPassword)
        {
            for (var attempt = 1; ; attempt++)
            {
                SqliteConnection.ClearAllPools();
                try
                {
                    var cs = oldPassword is null
                        ? $"Data Source={full};Pooling=False"
                        : $"Data Source={full};Pooling=False;Password={oldPassword}";
                    using var c = new SqliteConnection(cs);
                    c.Open();
                    Exec(c, $"PRAGMA cipher='{CipherScheme}'");
                    Exec(c, $"PRAGMA rekey='{newPassword}'");
                    return;
                }
                catch (Exception ex) when (attempt < 15 &&
                    (ex is IOException || ex.Message.Contains("locked") ||
                     ex.Message.Contains("being used")))
                { System.Threading.Thread.Sleep(300); }
                catch (Exception ex) when (ex is IOException ||
                    ex.Message.Contains("locked") || ex.Message.Contains("being used"))
                {
                    throw new AppError(ErrorCodes.CompanyDatabaseLocked,
                        "This company database is open in another copy of ShouTech. " +
                        "Close every other copy of the program, then select the company again.", ex);
                }
            }
        }

        internal static bool IsLocked(Exception ex) =>
            ex is IOException
            || ex.Message.Contains("locked", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("being used", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("busy", StringComparison.OrdinalIgnoreCase);

        internal static AppError Locked(Exception ex) => new(
            ErrorCodes.CompanyDatabaseLocked,
            "This company database is open in another copy of ShouTech. " +
            "Close every other copy of the program, then select the company again.", ex);

        private static void RestoreCopy(string source, string target)
        {
            SqliteConnection.ClearAllPools();
            using var input = new FileStream(source, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(target, FileMode.Create,
                FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            input.CopyTo(output);
        }

        // A just-created company still has pooled connections
        // holding the file; copying it then fails with "being
        // used by another process" although the holder is this
        // program itself. Release pools and retry briefly so a
        // closing handle cannot block company creation/login.
        private static void CopyDbFile(string source, string target)
        {
            for (var attempt = 1; ; attempt++)
            {
                SqliteConnection.ClearAllPools();
                try
                {
                    // Share read/write/delete so a handle held by
                    // this program (or a second copy still open)
                    // cannot block the pre-encryption backup copy.
                    using var input = new FileStream(source, FileMode.Open,
                        FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var output = new FileStream(target, FileMode.CreateNew,
                        FileAccess.Write, FileShare.None);
                    input.CopyTo(output);
                    return;
                }
                catch (IOException) when (attempt < 10)
                { System.Threading.Thread.Sleep(200); }
                catch (IOException ex) { throw Locked(ex); }
            }
        }

        private static (int Tables, long Rows) CountTables(string dbPath, string? password)
        {
            var cs = password is null
                ? $"Data Source={dbPath};Pooling=False;Mode=ReadOnly"
                : $"Data Source={dbPath};Pooling=False;Mode=ReadOnly;Password={password}";
            using var c = new SqliteConnection(cs);
            c.Open();
            using (var check = c.CreateCommand())
            {
                check.CommandText = "PRAGMA integrity_check";
                var verdict = check.ExecuteScalar()?.ToString();
                if (!string.Equals(verdict, "ok", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Database integrity check failed: {verdict}");
            }
            var tables = new List<string>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    tables.Add(reader.GetString(0));
            }
            long rows = 0;
            foreach (var table in tables)
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"SELECT COUNT(*) FROM \"{table.Replace("\"", "\"\"")}\"";
                rows += Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }
            return (tables.Count, rows);
        }

        private static void Exec(SqliteConnection c, string sql)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        // DPAPI wrappers split exactly like InstallationKeyStore:
        // a method merely referencing ProtectedData cannot JIT on a
        // host without the Windows assembly, so the branching
        // wrappers reference no ProtectedData types. Plain storage
        // is for non-Windows dev/test hosts only.
        private static byte[] Protect(byte[] plain)
            => OperatingSystem.IsWindows() ? ProtectWindows(plain) : plain;

        private static byte[] ProtectWindows(byte[] plain)
            => System.Security.Cryptography.ProtectedData.Protect(
                plain, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);

        private static byte[]? Unprotect(byte[] stored)
        {
            try
            {
                return OperatingSystem.IsWindows() ? UnprotectWindows(stored) : stored;
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
            {
                return null;
            }
        }

        private static byte[] UnprotectWindows(byte[] stored)
            => System.Security.Cryptography.ProtectedData.Unprotect(
                stored, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
    }

    /// <summary>PostgreSQL at-rest protection status. PostgreSQL is
    /// NOT internally encrypted by ShouTech and no modified build is
    /// used. Not every device has BitLocker: full BitLocker needs
    /// Windows Pro/Enterprise/Education, while Device Encryption
    /// (same engine, automatic, OS+fixed drives) exists on Home on
    /// qualifying hardware only. The installer/program detect the
    /// actual state. Owner 2026-12-30: the user is never asked to
    /// upgrade Windows or accept an unencrypted database; the
    /// developer protects the databases on every supported device.
    /// Until an in-program PostgreSQL encryption layer is proven,
    /// a local PostgreSQL company is simply not created without
    /// detected disk encryption; encrypted SQLite is the default.</summary>
    internal static class PgDiskProtection
    {
        public enum Status { Protected, NotProtected, Unknown }

        public static Status Check(string dataDirectory)
        {
            if (!OperatingSystem.IsWindows())
                return Status.Unknown;
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(dataDirectory));
                if (string.IsNullOrEmpty(root))
                    return Status.Unknown;
                var psi = new ProcessStartInfo("manage-bde",
                    $"-status {root.TrimEnd('\\')}")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(psi);
                if (process is null)
                    return Status.Unknown;
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(10_000);
                if (output.Contains("Protection On", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("Fully Encrypted", StringComparison.OrdinalIgnoreCase))
                    return Status.Protected;
                if (output.Contains("Protection Off", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("Fully Decrypted", StringComparison.OrdinalIgnoreCase))
                    return Status.NotProtected;
                return Status.Unknown;
            }
            catch (Exception ex)
            {
                AppHost.Logging?.LogError("PgDiskProtection",
                    "BitLocker status check failed", ex);
                return Status.Unknown;
            }
        }

        public const string Guidance =
            "PostgreSQL data is not encrypted inside the database engine, and " +
            "not every device has BitLocker or Device Encryption. An " +
            "unencrypted PostgreSQL company is never created; use encrypted " +
            "SQLite (the default) until ShouTech's in-program PostgreSQL " +
            "encryption layer is proven on this device.";
    }
}
