// ========================================================================
// FILE: Services/Company.cs
// PROJECT: SHOUTECH ERP — Company registry & creation
// Merged: CoModels + CoLocalStore + CoRegSvc + CoCreateSvc
// Interfaces ICoRegSvc / ICoCreateSvc remain in IServices.cs
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System;
using Microsoft.Data.Sqlite;
using Npgsql;
using NpgsqlTypes;
using ShouTech.App.Common;
using ShouTech.App.Configuration;

using ShouTech.Domain;
namespace ShouTech.App.Services
{

    // ========== CoModels.cs ==========
public sealed class NewCoReq
    {
        public string CompanyNameAr { get; set; } = string.Empty;
        public string CompanyNameEn { get; set; } = string.Empty;
        public string TaxNumber { get; set; } = string.Empty;
        public string License { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Website { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Mobile { get; set; } = string.Empty;
        public string AddressLine1 { get; set; } = string.Empty;
        public string AddressLine2 { get; set; } = string.Empty;
        public string City { get; set; } = string.Empty;
        public string Country { get; set; } = string.Empty;
        public string TaxCountryCode { get; set; } = string.Empty;
        public bool EnableTaxSystem { get; set; }
        public string Notes { get; set; } = string.Empty;
        public DateTime FiscalYearStart { get; set; }
        public DateTime FiscalYearEnd { get; set; }
        public string CurrencyCode { get; set; } = "SYP";
        public int DecimalPlaces { get; set; } = 2;
        public string CalendarType { get; set; } = "Gregorian";
        public string NumberGrouping { get; set; } = "3-3-3";
        public string LanguageCode { get; set; } = "ar-SY";
        public string CoaTemplateCode { get; set; } = "SIMPLE";
        public string DefaultWarehouseName { get; set; } = "Main";
        public string AdminUsername { get; set; } = string.Empty;
        public string AdminPassword { get; set; } = string.Empty;
        public string AdminFullName { get; set; } = string.Empty;
        public string DatabaseProvider { get; set; } = "SQLite";
        public bool PostgreSqlProducerApproval { get; set; }
        // PostgreSQL connection fields chosen in the setup wizard (page 2).
        // PgPassword is transient input only: it is protected before it is
        // persisted on the company record and is never logged.
        public string PgHost { get; set; } = string.Empty;
        public int PgPort { get; set; } = 5432;
        public string PgDatabase { get; set; } = string.Empty;
        public string PgUsername { get; set; } = string.Empty;
        public string PgPassword { get; set; } = string.Empty;
        public string LicenseScope { get; set; } = "ThisDevice";
        public string LicenseNetworkName { get; set; } = string.Empty;
        public string LicenseNetworkHost { get; set; } = string.Empty;
        public string LicenseNetworkAddress { get; set; } = string.Empty;
        public int LicenseNetworkPort { get; set; } = 443;
        public string LicenseNetworkPassword { get; set; } = string.Empty;
        public string LicenseServerHost { get; set; } = string.Empty;
        public int LicenseServerPort { get; set; } = 443;
        public string LicenseServerUsername { get; set; } = string.Empty;
        public string LicenseServerPassword { get; set; } = string.Empty;
        // True when the wizard's bundled local PostgreSQL was chosen
        // instead of an external server.
        public bool PgBundled { get; set; }
        public string DbPath { get; set; } = string.Empty;
        public string AltDbPath { get; set; } = string.Empty;
        public string BackupPath { get; set; } = string.Empty;
        public string AltBackupPath { get; set; } = string.Empty;
        public bool AutoBackup { get; set; } = true;
        public string BackupSchedule { get; set; } = "Daily";
        public string BackupTime { get; set; } = "02:00";
    }

    public sealed class CoCreateResult
    {
        public bool Success { get; init; }
        public string Message { get; init; } = string.Empty;

        /// <summary>Catalog error code (AUTH-2xxx) when creation is refused.</summary>
        public string? ErrorCode { get; init; }
        public string CompanyCode { get; init; } = string.Empty;
        public string CompanyNameAr { get; init; } = string.Empty;
        public bool SavedToDatabase { get; init; }
        public bool SavedLocally { get; init; }
    }

    public sealed class StoredCoRec
    {
        public Guid CompanyId { get; set; } = Guid.NewGuid();
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string NameEn { get; set; } = string.Empty;
        public string TaxNumber { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Website { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Mobile { get; set; } = string.Empty;
        public string AddressLine1 { get; set; } = string.Empty;
        public string AddressLine2 { get; set; } = string.Empty;
        public string City { get; set; } = string.Empty;
        public string Country { get; set; } = string.Empty;
        public string TaxCountryCode { get; set; } = string.Empty;
        public bool TaxEnabled { get; set; }
        public string License { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
        public DateTime FiscalYearStart { get; set; }
        public DateTime FiscalYearEnd { get; set; }
        public string CurrencyCode { get; set; } = string.Empty;
        public int DecimalPlaces { get; set; } = 2;
        public string CalendarType { get; set; } = "Gregorian";
        public string NumberGrouping { get; set; } = "3-3-3";
        public string LanguageCode { get; set; } = "ar-SY";
        public string CoaTemplateCode { get; set; } = "SIMPLE";
        public string DefaultWarehouseName { get; set; } = string.Empty;
        public string AdminUsername { get; set; } = string.Empty;
        public string AdminPasswordHash { get; set; } = string.Empty;
        public string AdminPasswordSalt { get; set; } = string.Empty;
        // Phase 4: login lockout state for the local company administrator
        // (same limits as database users; enforced in CoLocalStore).
        public int AdminFailedLoginCount { get; set; }
        public DateTime? AdminLockedUntilUtc { get; set; }
        public string AdminFullName { get; set; } = string.Empty;
        public string DatabaseProvider { get; set; } = "SQLite";
        public string DbPath { get; set; } = string.Empty;
        public string AltDbPath { get; set; } = string.Empty;
        // PostgreSQL connection fields for PostgreSQL companies. DbPath
        // mirrors PgDatabase for these records so legacy registry views
        // keep naming the database; the password exists only as a
        // DPAPI-protected blob (PgPasswordProtected), never in plaintext.
        public string PgHost { get; set; } = string.Empty;
        public int PgPort { get; set; } = 5432;
        public string PgDatabase { get; set; } = string.Empty;
        public string PgUsername { get; set; } = string.Empty;
        public string PgPasswordProtected { get; set; } = string.Empty;
        public string LicenseScope { get; set; } = "ThisDevice";
        public string LicenseNetworkName { get; set; } = string.Empty;
        public string LicenseNetworkHost { get; set; } = string.Empty;
        public string LicenseNetworkAddress { get; set; } = string.Empty;
        public int LicenseNetworkPort { get; set; } = 443;
        public string LicenseNetworkPasswordProtected { get; set; } = string.Empty;
        public string LicenseServerHost { get; set; } = string.Empty;
        public int LicenseServerPort { get; set; } = 443;
        public string LicenseServerUsername { get; set; } = string.Empty;
        public string LicenseServerPasswordProtected { get; set; } = string.Empty;
        // True for companies on the bundled local PostgreSQL: opening
        // the company starts the bundled server first.
        public bool PgBundled { get; set; }
        public string BackupPath { get; set; } = string.Empty;
        public string AltBackupPath { get; set; } = string.Empty;
        public bool AutoBackup { get; set; } = true;
        public string BackupSchedule { get; set; } = "Daily";
        public string BackupTime { get; set; } = "02:00";
        public bool Enabled { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
		public DateTime? LastOpenedAt { get; set; }
    }

    public sealed class StoredCoFile
    {
        public List<StoredCoRec> Companies { get; set; } = new();
    }

    /// <summary>
    /// PostgreSQL connection handling for company records: connection-string
    /// building from the wizard's fields, DPAPI protection of the password
    /// (the same CurrentUser protection the backup keys use), connection
    /// testing, and target-database creation. The password is never logged
    /// and never persisted in plaintext.
    /// </summary>
    public static class PgConn
    {
        public static bool IsValidDatabaseName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 63)
                return false;
            foreach (var ch in name.Trim())
            {
                if (!(char.IsAsciiLetterOrDigit(ch) || ch == '_'))
                    return false;
            }
            return true;
        }

        public static bool HasSettings(string? host, int port, string? database, string? username)
            => !string.IsNullOrWhiteSpace(host)
               && port is >= 1 and <= 65535
               && IsValidDatabaseName(database)
               && !string.IsNullOrWhiteSpace(username);

        public static string BuildConnectionString(
            string host, int port, string database, string username, string? password)
        {
            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = (host ?? string.Empty).Trim(),
                Port = port,
                Database = (database ?? string.Empty).Trim(),
                Username = (username ?? string.Empty).Trim(),
                Timeout = 10
            };
            if (!string.IsNullOrEmpty(password))
                builder.Password = password;
            return builder.ConnectionString;
        }

        public static string? BuildRecordConnectionString(StoredCoRec record)
        {
            if (!HasSettings(record.PgHost, record.PgPort, record.PgDatabase, record.PgUsername))
                return null;
            return BuildConnectionString(
                record.PgHost, record.PgPort, record.PgDatabase,
                record.PgUsername, UnprotectPassword(record.PgPasswordProtected));
        }

        public static string ProtectPassword(string? password)
        {
            if (string.IsNullOrEmpty(password))
                return string.Empty;
            try
            {
                var plain = Encoding.UTF8.GetBytes(password);
                try
                {
                    var blob = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
                    return Convert.ToBase64String(blob);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
            {
                throw new AppError(ErrorCodes.PostgresCredentialFailed,
                    "The PostgreSQL password could not be protected for storage.", ex);
            }
        }

        public static string UnprotectPassword(string? protectedPassword)
        {
            if (string.IsNullOrWhiteSpace(protectedPassword))
                return string.Empty;
            try
            {
                var blob = Convert.FromBase64String(protectedPassword.Trim());
                var plain = ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser);
                try
                {
                    return Encoding.UTF8.GetString(plain);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException)
            {
                throw new AppError(ErrorCodes.PostgresCredentialFailed,
                    "The saved PostgreSQL password could not be read.", ex);
            }
        }

        /// <summary>
        /// Tests the server connection. Returns true when the target
        /// database itself answers; when only the maintenance database
        /// answers, <paramref name="databaseWillBeCreated"/> is true.
        /// Throws AppError DB-1001 when the server cannot be reached or
        /// the credentials fail. The password never appears in messages.
        /// </summary>
        public static async Task<bool> TestConnectionAsync(
            string host, int port, string database, string username, string? password)
        {
            var target = BuildConnectionString(host, port, database, username, password);
            try
            {
                await using var connection = new NpgsqlConnection(target);
                await connection.OpenAsync();
                await using var cmd = new NpgsqlCommand("SELECT 1", connection);
                await cmd.ExecuteScalarAsync();
                return false;
            }
            catch (PostgresException ex) when (ex.SqlState == "3D000")
            {
                // Database does not exist yet: the server and credentials
                // are proven by reaching the maintenance database.
                var maintenance = BuildConnectionString(host, port, "postgres", username, password);
                try
                {
                    await using var connection = new NpgsqlConnection(maintenance);
                    await connection.OpenAsync();
                    return true;
                }
                catch (PostgresException authEx) when (authEx.SqlState is "28P01" or "28000")
                {
                    throw new AppError(ErrorCodes.PostgresAuthFailed,
                        "PostgreSQL sign-in failed.", authEx);
                }
                catch (Exception mEx) when (mEx is NpgsqlException or TimeoutException)
                {
                    throw new AppError(ErrorCodes.DatabaseConnectionFailed,
                        "Could not connect to the PostgreSQL server.", mEx);
                }
            }
            catch (PostgresException ex) when (ex.SqlState is "28P01" or "28000")
            {
                throw new AppError(ErrorCodes.PostgresAuthFailed,
                    "PostgreSQL sign-in failed.", ex);
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                throw new AppError(ErrorCodes.DatabaseConnectionFailed,
                    "Could not connect to the PostgreSQL server.", ex);
            }
        }

        /// <summary>
        /// Creates the target database when it does not exist yet, through
        /// the maintenance database. The name is validated to plain
        /// identifier characters before it is quoted into DDL.
        /// </summary>
        public static async Task EnsureDatabaseAsync(string connectionString)
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            var database = builder.Database ?? string.Empty;
            if (!IsValidDatabaseName(database))
                throw new AppError(ErrorCodes.PostgresSettingsRequired,
                    "PostgreSQL settings are incomplete.");

            builder.Database = "postgres";
            try
            {
                await using var connection = new NpgsqlConnection(builder.ConnectionString);
                await connection.OpenAsync();
                await using (var check = new NpgsqlCommand(
                                 "SELECT 1 FROM pg_database WHERE datname = @name", connection))
                {
                    check.Parameters.AddWithValue("name", database);
                    if (await check.ExecuteScalarAsync() is not null)
                        return;
                }

                await using var create = new NpgsqlCommand(
                    $"CREATE DATABASE \"{database}\"", connection);
                await create.ExecuteNonQueryAsync();
            }
            catch (PostgresException ex) when (ex.SqlState is "28P01" or "28000")
            {
                throw new AppError(ErrorCodes.PostgresAuthFailed,
                    "PostgreSQL sign-in failed.", ex);
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                throw new AppError(ErrorCodes.DatabaseConnectionFailed,
                    "Could not connect to the PostgreSQL server.", ex);
            }
        }
    }

    /// <summary>
    /// Safe place for database files (owner rule 2026-12-02): company
    /// database files and the bundled PostgreSQL data directory live
    /// in the per-user application profile, which other ordinary
    /// Windows users cannot browse, and the folder ACL is hardened to
    /// the current user, SYSTEM, and Administrators only. Existing
    /// files keep their recorded locations — hardening never moves
    /// data, so company opening and backup/restore keep working.
    /// </summary>
    public static class SafeDir
    {
        public static bool IsUnderAppRoot(string? path)
            => IsUnder(path, AppPaths.Root);

        /// <summary>Under the Database folder (the safe place).</summary>
        public static bool IsProtectedPath(string? path)
            => IsUnder(path, AppPaths.Database);

        private static bool IsUnder(string? path, string rootPath)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            var root = Path.GetFullPath(rootPath);
            var full = Path.GetFullPath(path);
            return full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
        }

        public static void EnsureProtected(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "SafeDir.EnsureProtected");
                return;
            }
            if (!OperatingSystem.IsWindows())
                return;
            try
            {
                var info = new DirectoryInfo(directory);
                var security = info.GetAccessControl();
                security.SetAccessRuleProtection(
                    isProtected: true, preserveInheritance: false);
                foreach (System.Security.AccessControl.FileSystemAccessRule rule in
                         security.GetAccessRules(
                             includeExplicit: true, includeInherited: true,
                             typeof(System.Security.Principal.SecurityIdentifier)))
                    security.RemoveAccessRuleAll(rule);

                var inherit = System.Security.AccessControl.InheritanceFlags.ContainerInherit
                    | System.Security.AccessControl.InheritanceFlags.ObjectInherit;
                void Allow(System.Security.Principal.SecurityIdentifier sid) =>
                    security.AddAccessRule(
                        new System.Security.AccessControl.FileSystemAccessRule(
                            sid,
                            System.Security.AccessControl.FileSystemRights.FullControl,
                            inherit,
                            System.Security.AccessControl.PropagationFlags.None,
                            System.Security.AccessControl.AccessControlType.Allow));

                var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                if (user != null)
                    Allow(user);
                Allow(new System.Security.Principal.SecurityIdentifier(
                    System.Security.Principal.WellKnownSidType.LocalSystemSid, null));
                Allow(new System.Security.Principal.SecurityIdentifier(
                    System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null));
                info.SetAccessControl(security);
            }
            catch (Exception ex)
            {
                // The folder stays in the per-user profile even when the
                // ACL cannot be tightened; report, never fail silently.
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "SafeDir.EnsureProtected");
            }
        }
    }

    /// <summary>
    /// Consolidates the per-user ShouTech folder into exactly three
    /// folders (owner rule 2026-12-02): Settings (user preferences,
    /// machine information, user information, and other info/state
    /// files), Database (the safe place for company database
    /// files and bundled PostgreSQL data), and Backups. Existing
    /// installs keep working: every known legacy location is moved
    /// into its new home only when the target does not exist yet,
    /// copies are length-verified before the source is removed, and
    /// any failure leaves the legacy file in place and is reported —
    /// settings, databases, and backups are never orphaned. Logs are
    /// not touched: they stay in the app folder. Runs at startup
    /// before preferences or companies are read; idempotent.
    /// </summary>
    public static class LayoutMig
    {
        public sealed record Roots(
            string Root, string LocalShouTech,
            string RoamingShouTech, string ProgramDataShouTech);

        public static void Run()
        {
            var local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            var roaming = Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData);
            var programData = Environment.GetFolderPath(
                Environment.SpecialFolder.CommonApplicationData);
            Run(new Roots(
                AppPaths.Root,
                Path.Combine(local, "ShouTech"),
                Path.Combine(roaming, "ShouTech"),
                Path.Combine(programData, "ShouTech")));
        }

        public static void Run(Roots roots)
        {
            var settings = Path.Combine(roots.Root, "Settings");
            var database = Path.Combine(roots.Root, "Database");
            var backups = Path.Combine(roots.Root, "Backups");
            SafeDir.EnsureProtected(settings);
            SafeDir.EnsureProtected(database);
            try
            {
                Directory.CreateDirectory(backups);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "LayoutMig.Run");
            }

            // Prefs & settings: user preferences, machine
            // information, user information, and other info files.
            MoveFile(Path.Combine(roots.Root, "userprefs.json"), settings);
            MoveFile(Path.Combine(roots.Root, "serwin.json"), settings);
            MoveTree(Path.Combine(roots.Root, "Prefs"), settings);
            MoveTree(Path.Combine(roots.Root, "cfg"), settings);
            MoveTree(Path.Combine(roots.Root, "Security"), settings);
            MoveTree(Path.Combine(roots.Root, "sec"), settings);
            MoveFile(Path.Combine(roots.RoamingShouTech, "pos-settings.json"), settings);
            MoveFile(Path.Combine(roots.RoamingShouTech, "barcode-design.cfg"), settings);
            MoveFile(Path.Combine(roots.ProgramDataShouTech, "sec", "bkpkey.dat"), settings);
            MoveTree(Path.Combine(roots.LocalShouTech, "einvoice"),
                Path.Combine(settings, "einvoice"));

            // Database (the safe place).
            MoveFile(Path.Combine(roots.Root, "data", "companies.json"), database);
            MovePgData(Path.Combine(roots.Root, "data", "pgsql-data"),
                Path.Combine(database, "pgsql-data"));
            MoveTree(Path.Combine(roots.Root, "data"), database, "pgsql-data");
            MoveTree(Path.Combine(roots.Root, "sync"),
                Path.Combine(database, "sync"));
            MoveTree(Path.Combine(roots.LocalShouTech, "Attachments"),
                Path.Combine(database, "Attachments"));

            // An empty legacy Logs folder is removed so the root
            // holds only the three folders; log files themselves
            // stay in the app folder and are never moved here.
            RemoveEmptyTree(Path.Combine(roots.Root, "Logs"));
        }

        private static void MovePgData(string sourceDir, string targetDir)
        {
            // An initialized target cluster wins: never merge legacy
            // cluster files into it. The legacy cluster stays in
            // place and PgBundle keeps opening it if needed.
            if (File.Exists(Path.Combine(targetDir, "PG_VERSION")))
                return;
            if (!Directory.Exists(sourceDir))
                return;
            try
            {
                Directory.CreateDirectory(targetDir);
                // PG_VERSION moves last: until it lands, the target
                // is not an initialized cluster and PgBundle keeps
                // opening the legacy cluster, so an interrupted move
                // resumes instead of stranding a partial cluster.
                var files = Directory.EnumerateFiles(
                        sourceDir, "*", SearchOption.AllDirectories)
                    .OrderBy(f => Path.GetFileName(f) == "PG_VERSION" ? 1 : 0)
                    .ThenBy(f => f, StringComparer.Ordinal);
                foreach (var file in files)
                {
                    var relative = Path.GetRelativePath(sourceDir, file);
                    MoveFile(file, Path.GetDirectoryName(
                        Path.Combine(targetDir, relative)) ?? targetDir,
                        Path.GetFileName(file));
                }
                RemoveEmptyTree(sourceDir);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "LayoutMig.MovePgData");
            }
        }

        private static void MoveTree(
            string sourceDir, string targetDir, string? skipTopLevelDir = null)
        {
            if (!Directory.Exists(sourceDir))
                return;
            try
            {
                Directory.CreateDirectory(targetDir);
                foreach (var file in Directory.EnumerateFiles(
                             sourceDir, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(sourceDir, file);
                    if (skipTopLevelDir != null
                        && (relative.Equals(skipTopLevelDir, StringComparison.OrdinalIgnoreCase)
                            || relative.StartsWith(
                                skipTopLevelDir + Path.DirectorySeparatorChar,
                                StringComparison.OrdinalIgnoreCase)))
                        continue;
                    MoveFile(file, Path.GetDirectoryName(
                        Path.Combine(targetDir, relative)) ?? targetDir,
                        Path.GetFileName(file));
                }
                RemoveEmptyTree(sourceDir, skipTopLevelDir);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "LayoutMig.MoveTree");
            }
        }

        private static void MoveFile(string source, string targetDir)
            => MoveFile(source, targetDir, Path.GetFileName(source));

        private static void MoveFile(string source, string targetDir, string fileName)
        {
            string? temp = null;
            try
            {
                if (!File.Exists(source))
                    return;
                var target = Path.Combine(targetDir, fileName);
                if (File.Exists(target))
                    return; // New home already populated; never overwrite.
                Directory.CreateDirectory(targetDir);
                temp = target + ".layout-" + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(source, temp);
                if (new FileInfo(temp).Length != new FileInfo(source).Length)
                {
                    AppHost.Errors.Report(ErrorCodes.FileAccessFailed, null,
                        "LayoutMig.MoveFile");
                    return; // Keep the source; the copy is incomplete.
                }
                File.Move(temp, target);
                temp = null;
                File.Delete(source);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "LayoutMig.MoveFile");
            }
            finally
            {
                if (temp != null)
                {
                    try
                    {
                        if (File.Exists(temp))
                            File.Delete(temp);
                    }
                    catch (Exception ex)
                    {
                        AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                            "LayoutMig.MoveFile");
                    }
                }
            }
        }

        private static void RemoveEmptyTree(string dir, string? skipTopLevelDir = null)
        {
            if (!Directory.Exists(dir))
                return;
            try
            {
                var skipPath = skipTopLevelDir == null
                    ? null
                    : Path.GetFullPath(Path.Combine(dir, skipTopLevelDir));
                foreach (var sub in Directory.EnumerateDirectories(
                             dir, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
                {
                    var fullSub = Path.GetFullPath(sub);
                    if (skipPath != null
                        && (fullSub.Equals(skipPath, StringComparison.OrdinalIgnoreCase)
                            || fullSub.StartsWith(
                                skipPath + Path.DirectorySeparatorChar,
                                StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (!Directory.EnumerateFileSystemEntries(sub).Any())
                        Directory.Delete(sub);
                }
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "LayoutMig.RemoveEmptyTree");
            }
        }
    }

    /// <summary>
    /// The bundled local PostgreSQL shipped with ShouTech (pgsql folder
    /// beside the executable, staged by the installer). One cluster per
    /// installation under the app data folder; each bundled company is
    /// its own database in that cluster. The cluster password is set
    /// only by ShouTech employees during installation/activation
    /// (owner rule 2026-12-02: a customer-set database password is
    /// dangerous) — the customer never sets, sees, or changes it. It
    /// is stored only as a DPAPI-protected blob in the vendor store,
    /// reaches initdb through a short-lived password file that is
    /// deleted immediately, and is never logged.
    /// </summary>
    public static class PgBundle
    {
        public const int Port = 55432;
        public const string Host = "localhost";
        public const string Superuser = "postgres";

        public static string BinDirectory =>
            Path.Combine(AppContext.BaseDirectory, "pgsql", "bin");

        private static string LegacyDataDirectory =>
            Path.Combine(AppPaths.Root, "data", "pgsql-data");

        /// <summary>
        /// Bundled cluster data lives in the Database folder (the
        /// safe place). LayoutMig moves an existing legacy cluster
        /// there at startup; if that move could not complete, an
        /// initialized legacy cluster keeps opening from its old
        /// folder (ACL-hardened on start) — data is never orphaned.
        /// </summary>
        public static string DataDirectory =>
            File.Exists(Path.Combine(AppPaths.Database, "pgsql-data", "PG_VERSION"))
            || !File.Exists(Path.Combine(LegacyDataDirectory, "PG_VERSION"))
                ? Path.Combine(AppPaths.Database, "pgsql-data")
                : LegacyDataDirectory;

        /// <summary>DPAPI-protected vendor password blob (employees only).</summary>
        public static string VendorPasswordPath =>
            Path.Combine(AppPaths.Settings, "pgsql-vendor.pwd");

        public static bool IsAvailable =>
            File.Exists(Path.Combine(BinDirectory, "postgres.exe"))
            && File.Exists(Path.Combine(BinDirectory, "initdb.exe"))
            && File.Exists(Path.Combine(BinDirectory, "pg_ctl.exe"));

        public static bool IsInitialized =>
            File.Exists(Path.Combine(DataDirectory, "PG_VERSION"));

        public static bool HasVendorPassword => TryGetVendorPassword(out _);

        /// <summary>
        /// Reads the employee-set password from the vendor store.
        /// Returns false when no usable vendor password exists yet.
        /// </summary>
        public static bool TryGetVendorPassword(out string password)
        {
            password = string.Empty;
            try
            {
                var path = VendorPasswordPath;
                if (!File.Exists(path))
                {
                    // Legacy Security folder (pre-consolidation installs
                    // whose layout migration could not move the blob).
                    var legacy = Path.Combine(
                        AppPaths.Root, "Security", "pgsql-vendor.pwd");
                    if (!File.Exists(legacy))
                        return false;
                    path = legacy;
                }
                password = PgConn.UnprotectPassword(
                    File.ReadAllText(path));
                return !string.IsNullOrEmpty(password);
            }
            catch (AppError ex)
            {
                AppHost.Errors.Report(ex.Code, ex, "PgBundle.TryGetVendorPassword");
                password = string.Empty;
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppHost.Errors.Report(ErrorCodes.PostgresCredentialFailed, ex,
                    "PgBundle.TryGetVendorPassword");
                password = string.Empty;
                return false;
            }
        }

        /// <summary>
        /// Stores the employee-set password. Called only from the
        /// vendor activation step (installation/activation by ShouTech
        /// employees); no customer-facing window calls this.
        /// </summary>
        public static void SetVendorPassword(string password)
        {
            if (string.IsNullOrEmpty(password))
                throw new AppError(ErrorCodes.PostgresSettingsRequired,
                    "PostgreSQL settings are incomplete.");

            SafeDir.EnsureProtected(AppPaths.Settings);
            File.WriteAllText(VendorPasswordPath, PgConn.ProtectPassword(password));
        }

        /// <summary>
        /// Picks the password a bundled start may use: the vendor-set
        /// password wins; an already-initialized cluster may fall back
        /// to the password protected on an existing company record.
        /// First initialization without a vendor password is refused:
        /// employees must activate the bundled server first.
        /// </summary>
        public static string ResolveStartPassword(
            bool initialized, string? vendorPassword, string? recordPassword)
        {
            if (!string.IsNullOrEmpty(vendorPassword))
                return vendorPassword;
            if (initialized && !string.IsNullOrEmpty(recordPassword))
                return recordPassword;
            throw new AppError(ErrorCodes.PostgresVendorActivationRequired,
                "The bundled PostgreSQL must be activated by ShouTech employees first.");
        }

        public static async Task EnsureStartedAsync(string? recordPassword = null)
        {
            if (!IsAvailable)
                throw new AppError(ErrorCodes.PostgresBundleFailed,
                    "The bundled PostgreSQL could not be started.");

            TryGetVendorPassword(out var vendorPassword);
            var password = ResolveStartPassword(
                IsInitialized, vendorPassword, recordPassword);

            if (!IsInitialized)
                await InitializeAsync(password);
            else
                SafeDir.EnsureProtected(DataDirectory);

            if (await IsRunningAsync(password))
                return;

            var logPath = Path.Combine(DataDirectory, "server.log");
            var start = await RunToolAsync("pg_ctl.exe",
                $"-D \"{DataDirectory}\" -o \"-p {Port}\" -l \"{logPath}\" -w start");
            if (!start && !await IsRunningAsync(password))
                throw new AppError(ErrorCodes.PostgresBundleFailed,
                    "The bundled PostgreSQL could not be started.");
        }

        public static async Task StopAsync()
        {
            if (!IsAvailable || !IsInitialized)
                return;
            await RunToolAsync("pg_ctl.exe",
                $"-D \"{DataDirectory}\" -m fast -w stop");
        }

        private static async Task<bool> IsRunningAsync(string password)
        {
            try
            {
                var cs = PgConn.BuildConnectionString(Host, Port, "postgres", Superuser, password);
                await using var connection = new NpgsqlConnection(cs);
                await connection.OpenAsync();
                return true;
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                return false;
            }
        }

        private static async Task InitializeAsync(string password)
        {
            if (string.IsNullOrEmpty(password))
                throw new AppError(ErrorCodes.PostgresVendorActivationRequired,
                    "The bundled PostgreSQL must be activated by ShouTech employees first.");

            SafeDir.EnsureProtected(DataDirectory);
            var pwFile = Path.Combine(Path.GetTempPath(), $"shoutech-pg-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(pwFile, password);
                var ok = await RunToolAsync("initdb.exe",
                    $"-D \"{DataDirectory}\" -U {Superuser} --auth=scram-sha-256 --pwfile=\"{pwFile}\" -E UTF8");
                if (!ok || !IsInitialized)
                    throw new AppError(ErrorCodes.PostgresBundleFailed,
                        "The bundled PostgreSQL could not be started.");
            }
            finally
            {
                try { File.Delete(pwFile); }
                catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex, "PgBundle.Initialize"); }
            }
        }

        private static async Task<bool> RunToolAsync(string exe, string arguments)
        {
            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = Path.Combine(BinDirectory, exe),
                        Arguments = arguments,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                process.Start();
                await process.WaitForExitAsync();
                return process.ExitCode == 0;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.PostgresBundleFailed, ex, "PgBundle.RunTool");
                return false;
            }
        }
    }

    // ========== CoLocalStore.cs ==========
public static class CoLocalStore
    {
        private static readonly string StorePath = AppPaths.CompaniesIndex;

        // Pre-consolidation index location. LayoutMig moves it into
        // the Database folder at startup; if that move could not
        // complete, reads fall back to the legacy index so existing
        // companies are never orphaned, and the next save writes
        // the merged index to the new location.
        private static string ExistingStorePath =>
            File.Exists(StorePath)
                ? StorePath
                : Path.Combine(AppPaths.Root, "data", "companies.json");

        public static async Task<List<StoredCoRec>> LoadAsync()
		{
			var all = await LoadAllAsync();

			return all
				.Where(c => c.Enabled)
				.OrderByDescending(c => c.LastOpenedAt ?? DateTime.MinValue)
				.ThenBy(c => c.Code)
				.ToList();
		}

        /// <summary>
        /// All index entries including soft-disabled (removed from window / pending restore).
        /// </summary>
        public static async Task<List<StoredCoRec>> LoadAllAsync()
        {
            try
            {
                var storePath = ExistingStorePath;
                if (!File.Exists(storePath))
                    return new List<StoredCoRec>();

                var json = await File.ReadAllTextAsync(storePath);
                var file = JsonSerializer.Deserialize<StoredCoFile>(json, JsonDefs.AppSetngRead);
                return file?.Companies?.ToList() ?? new List<StoredCoRec>();
            }
            catch (Exception exL161)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL161, "Company.LoadAllAsync");
                return new List<StoredCoRec>();
            }
        }

        public static async Task<List<StoredCoRec>> LoadDisabledAsync()
        {
            var all = await LoadAllAsync();
            return all.Where(c => !c.Enabled).ToList();
        }

        public static async Task SaveCompanyAsync(StoredCoRec company)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);

            var file = new StoredCoFile();
            var existingPath = ExistingStorePath;
            if (File.Exists(existingPath))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(existingPath);
                    file = JsonSerializer.Deserialize<StoredCoFile>(json, JsonDefs.AppSetngRead) ?? new StoredCoFile();
                }
                catch (Exception exL185)
                {
                    AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL185, "Company.SaveCompanyAsync");
                    file = new StoredCoFile();
                }
            }

            var existing = file.Companies.FirstOrDefault(c =>
                string.Equals(c.Code, company.Code, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
                file.Companies.Remove(existing);

            file.Companies.Add(company);

            var temp = StorePath + ".tmp";
            var output = JsonSerializer.Serialize(file, JsonDefs.Indented);
            await File.WriteAllTextAsync(temp, output);
            File.Move(temp, StorePath, overwrite: true);
        }
		
		public static async Task MarkAsLastOpenedAsync(string companyCode)
		{
			if (string.IsNullOrWhiteSpace(companyCode))
				return;

			var all = await LoadAllAsync();

			var company = all.FirstOrDefault(c =>
				string.Equals(
					c.Code,
					companyCode,
					StringComparison.OrdinalIgnoreCase));

			if (company == null || !company.Enabled)
				return;

			company.LastOpenedAt = DateTime.UtcNow;

			await ReplaceIndexAsync(all);
		}

        public static async Task<StoredCoRec?> FindUserCompanyAsync(string companyCode, string username, string password)
        {
            // Phase 4: operate on the full index so lockout state can be
            // persisted for the matching record (LoadAsync filters/reorders).
            var companies = await LoadAllAsync();
            var company = companies.FirstOrDefault(c => c.Enabled &&
                string.Equals(c.Code, companyCode, StringComparison.OrdinalIgnoreCase));

            if (company == null)
                return null;

            if (!string.Equals(company.AdminUsername, username, StringComparison.OrdinalIgnoreCase))
                return null;

            return await VerifyLocalAdminAsync(companies, company, password)
                ? company
                : null;
        }

        public static async Task<StoredCoRec?> FindCompanyAdminByPasswordAsync(string companyCode, string password)
        {
            if (string.IsNullOrWhiteSpace(companyCode) || string.IsNullOrEmpty(password))
                return null;

            var companies = await LoadAllAsync();
            var company = companies.FirstOrDefault(c => c.Enabled &&
                string.Equals(c.Code, companyCode, StringComparison.OrdinalIgnoreCase));

            if (company == null)
                return null;

            return await VerifyLocalAdminAsync(companies, company, password)
                ? company
                : null;
        }

        /// <summary>
        /// Local administrator verification with lockout (Phase 4): a locked
        /// account is refused before the password is checked; failures are
        /// counted and lock the account at the configured threshold; success
        /// resets the counter. State is persisted to the local index on a
        /// best-effort basis — a persistence failure never changes the
        /// verification outcome for this attempt.
        /// </summary>
        private static async Task<bool> VerifyLocalAdminAsync(
            List<StoredCoRec> companies, StoredCoRec company, string password)
        {
            var state = new LoginLockout.State(company.AdminFailedLoginCount, company.AdminLockedUntilUtc);
            if (LoginLockout.IsLocked(state, DateTime.UtcNow))
                return false;

            if (PwdHash.Verify(password, company.AdminPasswordHash, company.AdminPasswordSalt))
            {
                if (state.FailedCount > 0 || state.LockedUntilUtc is not null)
                {
                    company.AdminFailedLoginCount = 0;
                    company.AdminLockedUntilUtc = null;
                    await PersistLocalAdminStateAsync(companies);
                }
                return true;
            }

            var (maxAttempts, lockoutMinutes) = LoginLockout.GetConfiguredLimits();
            var next = LoginLockout.RegisterFailure(state, DateTime.UtcNow, maxAttempts, lockoutMinutes);
            company.AdminFailedLoginCount = next.FailedCount;
            company.AdminLockedUntilUtc = next.LockedUntilUtc;
            await PersistLocalAdminStateAsync(companies);
            return false;
        }

        private static async Task PersistLocalAdminStateAsync(List<StoredCoRec> companies)
        {
            try { await ReplaceIndexAsync(companies); }
            catch (Exception exL299)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL299, "Company.PersistLocalAdminStateAsync");
            }
        }

        public static async Task<StoredCoRec?> FindPasswordOwnerAsync(string password)
        {
            if (string.IsNullOrEmpty(password))
                return null;

            var companies = await LoadAsync();
            foreach (var company in companies)
            {
                if (PwdHash.Verify(password, company.AdminPasswordHash, company.AdminPasswordSalt))
                    return company;
            }

            return null;
        }

        public static async Task<string> GenerateNextCodeAsync()
        {
            var companies = await LoadAllAsync();
            var max = 0;

            foreach (var code in companies.Select(c => c.Code))
            {
                if (int.TryParse(code, out var n) && n > max)
                    max = n;
            }

            return (max + 1).ToString("000", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Soft-remove from company window: keep the record with Enabled=false so Restore can find it.
        /// </summary>
        public static async Task RemoveFromIndexAsync(string companyCode)
        {
            if (string.IsNullOrWhiteSpace(companyCode))
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var file = new StoredCoFile();
            var existingPath = ExistingStorePath;
            if (File.Exists(existingPath))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(existingPath);
                    file = JsonSerializer.Deserialize<StoredCoFile>(json, JsonDefs.AppSetngRead) ?? new StoredCoFile();
                }
                catch (Exception exL348)
                {
                    AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL348, "Company.RemoveFromIndexAsync");
                    file = new StoredCoFile();
                }
            }

            var hit = false;
            foreach (var c in file.Companies)
            {
                if (string.Equals(c.Code, companyCode, StringComparison.OrdinalIgnoreCase))
                {
                    c.Enabled = false;
                    hit = true;
                }
            }

            // If never indexed, still write a tombstone so restore UI can list it after full-delete paths.
            if (!hit)
            {
                file.Companies.Add(new StoredCoRec
                {
                    Code = companyCode,
                    Name = companyCode,
                    NameEn = companyCode,
                    Enabled = false
                });
            }

            var temp = StorePath + ".tmp";
            var output = JsonSerializer.Serialize(file, JsonDefs.Indented);
            await File.WriteAllTextAsync(temp, output);
            File.Move(temp, StorePath, overwrite: true);
        }

        public static async Task RestoreInIndexAsync(string companyCode)
        {
            if (string.IsNullOrWhiteSpace(companyCode))
                return;

            var all = await LoadAllAsync();
            var rec = all.FirstOrDefault(c =>
                string.Equals(c.Code, companyCode, StringComparison.OrdinalIgnoreCase));
            if (rec == null)
                return;
            rec.Enabled = true;
            await SaveCompanyAsync(rec);
        }

        public static async Task ReplaceIndexAsync(IEnumerable<StoredCoRec> companies)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var file = new StoredCoFile
            {
                Companies = companies?.ToList() ?? new List<StoredCoRec>()
            };
            var temp = StorePath + ".tmp";
            var output = JsonSerializer.Serialize(file, JsonDefs.Indented);
            await File.WriteAllTextAsync(temp, output);
            File.Move(temp, StorePath, overwrite: true);
            await Task.CompletedTask;
        }

    }

    // ========== CoRegSvc.cs ==========
/// <summary>
    /// Company registry: database + local index (companies.json).
    /// </summary>
    public class CoRegSvc : ICoRegSvc
    {
        public async Task<List<CompanyInfo>> GetCompaniesAsync()
        {
            var merged = new Dictionary<string, CompanyInfo>(StringComparer.OrdinalIgnoreCase);

            foreach (var company in await LoadFromDatabaseAsync())
            {
                if (!string.IsNullOrWhiteSpace(company.Code))
                    merged[company.Code] = company;
            }

            foreach (var local in await CoLocalStore.LoadAsync())
            {
                if (string.IsNullOrWhiteSpace(local.Code) || merged.ContainsKey(local.Code))
                    continue;

                merged[local.Code] = new CompanyInfo
                {
                    Code = local.Code,
                    Name = local.Name,
                    NameEn = local.NameEn,
                    Database = string.IsNullOrWhiteSpace(local.DbPath) ? "LOCAL" : local.DbPath,
                    Enabled = local.Enabled,
                    IsDefault = false
                };
            }

            // Configuration defaults are not company registrations. Only return
            // companies discovered in the connected registry or local index.
            return merged.Values.OrderBy(c => c.Code).ToList();
        }

        public async Task<bool> HasCompaniesAsync()
        {
            var companies = await GetCompaniesAsync();
            return companies.Any(c => c?.Enabled == true);
        }

        /// <summary>
        /// Rebuild local index from database + keep local-only entries that are still enabled.
        /// Returns the number of indexed companies.
        /// </summary>
        public static async Task<int> RebuildCompanyIndexAsync()
        {
            var fromDb = await LoadFromDatabaseAsync();
            var localAll = await CoLocalStore.LoadAllAsync();
            var byCode = new Dictionary<string, StoredCoRec>(StringComparer.OrdinalIgnoreCase);

            // Keep disabled (soft-removed from window) entries so Restore still sees them.
            foreach (var c in localAll)
                byCode[c.Code] = c;

            foreach (var db in fromDb)
            {
                if (string.IsNullOrWhiteSpace(db.Code))
                    continue;

                if (byCode.TryGetValue(db.Code, out var existing))
                {
                    existing.Name = db.Name ?? existing.Name;
                    existing.NameEn = db.NameEn ?? existing.NameEn;
                    // Active in DB → must be enabled in index
                    existing.Enabled = true;
                }
                else
                {
                    byCode[db.Code] = new StoredCoRec
                    {
                        Code = db.Code,
                        Name = db.Name ?? db.Code,
                        NameEn = db.NameEn ?? db.Name ?? db.Code,
                        Enabled = true
                    };
                }
            }

            var list = byCode.Values.OrderBy(c => c.Code).ToList();
            await CoLocalStore.ReplaceIndexAsync(list);
            return list.Count;
        }

        /// <summary>
        /// Soft-delete in database (is_deleted) then remove from local index.
        /// </summary>
        public static async Task<bool> DeleteCompanyFullyAsync(string companyCode)
        {
            if (string.IsNullOrWhiteSpace(companyCode))
                return false;

            var deletedInDb = await TrySoftDeleteInDatabaseAsync(companyCode);
            await CoLocalStore.RemoveFromIndexAsync(companyCode);
            return deletedInDb;
        }

        private static async Task<bool> TrySoftDeleteInDatabaseAsync(string companyCode)
        {
            try
            {
                var connectionString = ResolveConnectionString();
                if (string.IsNullOrWhiteSpace(connectionString))
                    return false;

                var provider = DatabaseRuntime.GetProvider();
                if (DatabaseRuntime.IsSqlite(provider))
                {
                    SqliteSchemaBootstrapper.EnsureDatabase(connectionString);
                    await using var connection = new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
                    await connection.OpenAsync();
                    await using var cmd = new SqliteCommand(
                        "UPDATE companies SET is_deleted=1, is_active=0 WHERE company_code=@code",
                        connection);
                    cmd.Parameters.AddWithValue("@code", companyCode);
                    return await cmd.ExecuteNonQueryAsync() > 0;
                }

                if (DatabaseRuntime.IsPostgreSql(provider))
                {
                    await using var connection = new NpgsqlConnection(connectionString);
                    await connection.OpenAsync();
                    await using var cmd = new NpgsqlCommand("""
                        UPDATE public.companies
                        SET is_deleted = TRUE, is_active = FALSE
                        WHERE company_code = @code
                        """, connection);
                    cmd.Parameters.AddWithValue("code", companyCode);
                    return await cmd.ExecuteNonQueryAsync() > 0;
                }
            }
            catch (Exception exL545)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL545, "Company.TrySoftDeleteInDatabaseAsync");
                return false;
            }

            return false;
        }


        /// <summary>
        /// Soft-deleted companies still present in the database.
        /// </summary>
        public static async Task<List<CompanyInfo>> GetDeletedCompaniesAsync()
        {
            var merged = new Dictionary<string, CompanyInfo>(StringComparer.OrdinalIgnoreCase);

            // 1) Soft-deleted rows in database
            try
            {
                var connectionString = ResolveConnectionString();
                if (!string.IsNullOrWhiteSpace(connectionString))
                {
                    var provider = DatabaseRuntime.GetProvider();
                    if (DatabaseRuntime.IsSqlite(provider))
                    {
                        SqliteSchemaBootstrapper.EnsureDatabase(connectionString);
                        await using var connection = new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
                        await connection.OpenAsync();
                        await using var command = new SqliteCommand("""
                            SELECT company_code, company_name, company_name_en
                            FROM companies
                            WHERE is_deleted=1
                            ORDER BY company_name
                            """, connection);
                        await using var reader = await command.ExecuteReaderAsync();
                        while (await reader.ReadAsync())
                        {
                            var code = reader["company_code"]?.ToString() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(code)) continue;
                            merged[code] = new CompanyInfo
                            {
                                Code = code,
                                Name = reader["company_name"]?.ToString() ?? string.Empty,
                                NameEn = reader["company_name_en"]?.ToString() ?? string.Empty,
                                Enabled = false,
                                IsDefault = false
                            };
                        }
                    }
                    else if (DatabaseRuntime.IsPostgreSql(provider))
                    {
                        await using var connection = new NpgsqlConnection(connectionString);
                        await connection.OpenAsync();
                        await using var command = new NpgsqlCommand("""
                            SELECT company_code, company_name, company_name_en
                            FROM public.companies
                            WHERE COALESCE(is_deleted, FALSE) = TRUE
                            ORDER BY company_name;
                            """, connection);
                        await using var reader = await command.ExecuteReaderAsync();
                        while (await reader.ReadAsync())
                        {
                            var code = reader["company_code"]?.ToString() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(code)) continue;
                            merged[code] = new CompanyInfo
                            {
                                Code = code,
                                Name = reader["company_name"]?.ToString() ?? string.Empty,
                                NameEn = reader["company_name_en"]?.ToString() ?? string.Empty,
                                Enabled = false,
                                IsDefault = false
                            };
                        }
                    }
                }
            }
            catch (Exception exL623)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL623, "Company.GetDeletedCompaniesAsync");
                // continue with local disabled entries
            }

            // 2) Local index entries marked Enabled=false (delete from window)
            try
            {
                foreach (var local in await CoLocalStore.LoadDisabledAsync())
                {
                    if (string.IsNullOrWhiteSpace(local.Code) || merged.ContainsKey(local.Code))
                        continue;
                    merged[local.Code] = new CompanyInfo
                    {
                        Code = local.Code,
                        Name = local.Name,
                        NameEn = local.NameEn,
                        Enabled = false,
                        IsDefault = false
                    };
                }
            }
            catch (Exception exL645)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL645, "Company.GetDeletedCompaniesAsync");
            }

            return merged.Values
                .OrderBy(c => c.Name)
                .ToList();
        }

        /// <summary>
        /// Restore a soft-deleted company: clear delete flags and re-index.
        /// </summary>
        public static async Task<bool> RestoreCompanyAsync(string companyCode)
        {
            if (string.IsNullOrWhiteSpace(companyCode))
                return false;

            _ = await TryRestoreInDatabaseAsync(companyCode);
            await CoLocalStore.RestoreInIndexAsync(companyCode);
            // Rebuild merges active DB rows; preserves restored local entry.
            await RebuildCompanyIndexAsync();
            // If only local-disabled (never soft-deleted in DB), still success.
            return true;
        }

        private static async Task<bool> TryRestoreInDatabaseAsync(string companyCode)
        {
            try
            {
                var connectionString = ResolveConnectionString();
                if (string.IsNullOrWhiteSpace(connectionString))
                    return false;

                var provider = DatabaseRuntime.GetProvider();
                if (DatabaseRuntime.IsSqlite(provider))
                {
                    SqliteSchemaBootstrapper.EnsureDatabase(connectionString);
                    await using var connection = new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
                    await connection.OpenAsync();
                    await using var cmd = new SqliteCommand(
                        "UPDATE companies SET is_deleted=0, is_active=1 WHERE company_code=@code AND is_deleted=1",
                        connection);
                    cmd.Parameters.AddWithValue("@code", companyCode);
                    return await cmd.ExecuteNonQueryAsync() > 0;
                }

                if (DatabaseRuntime.IsPostgreSql(provider))
                {
                    await using var connection = new NpgsqlConnection(connectionString);
                    await connection.OpenAsync();
                    await using var cmd = new NpgsqlCommand("""
                        UPDATE public.companies
                        SET is_deleted = FALSE, is_active = TRUE
                        WHERE company_code = @code AND COALESCE(is_deleted, FALSE) = TRUE
                        """, connection);
                    cmd.Parameters.AddWithValue("code", companyCode);
                    return await cmd.ExecuteNonQueryAsync() > 0;
                }
            }
            catch (Exception exL704)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL704, "Company.TryRestoreInDatabaseAsync");
                return false;
            }

            return false;
        }


        /// <summary>
        /// Update company profile fields in database + local index (enterprise in-place edit).
        /// </summary>
        public static async Task<bool> UpdateCompanyProfileAsync(StoredCoRec profile)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.Code))
                return false;

            // Load the authoritative local company record before any write.
            // Changing the provider is a data migration and must go through
            // StDbConv; editing a profile must never redirect this company to
            // another engine or silently point it at the active company.
            var existingList = await CoLocalStore.LoadAllAsync();
            var existing = existingList.FirstOrDefault(c =>
                string.Equals(c.Code, profile.Code, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                string currentProvider;
                string requestedProvider;
                try
                {
                    currentProvider = SchemaMigrator.NormalizeProvider(existing.DatabaseProvider);
                    requestedProvider = SchemaMigrator.NormalizeProvider(profile.DatabaseProvider);
                }
                catch (Exception providerEx)
                {
                    AppHost.Logging.LogWarning(
                        "CoRegSvc",
                        $"Code=APP-3007; Operation=UpdateCompanyProfile; Detail=InvalidProvider; Error={providerEx.GetType().Name}");
                    return false;
                }

                if (!string.Equals(currentProvider, requestedProvider, StringComparison.OrdinalIgnoreCase))
                {
                    AppHost.Logging.LogWarning(
                        "CoRegSvc",
                        $"Code=APP-3008; Operation=UpdateCompanyProfile; Company={existing.Code}; Detail=ProviderChangeRequiresStDbConv");
                    return false;
                }
            }

            var dbOk = await TryUpdateInDatabaseAsync(profile);

            // Always persist metadata to local index for offline / registry views.
            if (existing != null)
            {
                existing.CompanyId = profile.CompanyId;
                existing.Name = profile.Name;
                existing.NameEn = profile.NameEn;
                existing.TaxNumber = profile.TaxNumber;
                existing.Website = profile.Website;
                existing.Email = profile.Email;
                existing.Phone = profile.Phone;
                existing.Mobile = profile.Mobile;
                existing.AddressLine1 = profile.AddressLine1;
                existing.AddressLine2 = profile.AddressLine2;
                existing.City = profile.City;
                existing.Country = profile.Country;
                existing.CurrencyCode = profile.CurrencyCode;
                existing.License = profile.License;
                existing.Notes = profile.Notes;
                existing.FiscalYearStart = profile.FiscalYearStart;
                existing.FiscalYearEnd = profile.FiscalYearEnd;
                existing.DecimalPlaces = profile.DecimalPlaces;
                existing.CalendarType = profile.CalendarType;
                existing.NumberGrouping = profile.NumberGrouping;
                existing.LanguageCode = profile.LanguageCode;
                existing.CoaTemplateCode = profile.CoaTemplateCode;
                existing.DefaultWarehouseName = profile.DefaultWarehouseName;
                existing.AdminUsername = profile.AdminUsername;
                existing.AdminFullName = profile.AdminFullName;
                existing.DatabaseProvider = profile.DatabaseProvider;
                existing.DbPath = profile.DbPath;
                existing.AltDbPath = profile.AltDbPath;
                existing.PgHost = profile.PgHost;
                existing.PgPort = profile.PgPort;
                existing.PgDatabase = profile.PgDatabase;
                existing.PgUsername = profile.PgUsername;
                existing.PgPasswordProtected = profile.PgPasswordProtected;
                existing.LicenseScope = profile.LicenseScope;
                existing.LicenseNetworkName = profile.LicenseNetworkName;
                existing.LicenseNetworkHost = profile.LicenseNetworkHost;
                existing.LicenseNetworkAddress = profile.LicenseNetworkAddress;
                existing.LicenseNetworkPort = profile.LicenseNetworkPort;
                existing.LicenseNetworkPasswordProtected = profile.LicenseNetworkPasswordProtected;
                existing.LicenseServerHost = profile.LicenseServerHost;
                existing.LicenseServerPort = profile.LicenseServerPort;
                existing.LicenseServerUsername = profile.LicenseServerUsername;
                existing.LicenseServerPasswordProtected = profile.LicenseServerPasswordProtected;
                existing.PgBundled = profile.PgBundled;
                existing.BackupPath = profile.BackupPath;
                existing.AltBackupPath = profile.AltBackupPath;
                existing.AutoBackup = profile.AutoBackup;
                existing.BackupSchedule = profile.BackupSchedule;
                existing.BackupTime = profile.BackupTime;
                await CoLocalStore.SaveCompanyAsync(existing);
            }
            else
            {
                profile.Enabled = true;
                await CoLocalStore.SaveCompanyAsync(profile);
            }

            return dbOk;
        }

        private static async Task<bool> TryUpdateInDatabaseAsync(StoredCoRec profile)
        {
            try
            {
                var provider = string.IsNullOrWhiteSpace(profile.DatabaseProvider)
                    ? SchemaMigrator.NormalizeProvider(DatabaseRuntime.GetProvider())
                    : SchemaMigrator.NormalizeProvider(profile.DatabaseProvider);
                var connectionString = provider switch
                {
                    "sqlite" when !string.IsNullOrWhiteSpace(profile.DbPath) =>
                        DatabaseRuntime.NormalizeSqliteConnectionString(profile.DbPath.Trim()),
                    "postgresql" when PgConn.BuildRecordConnectionString(profile) is { } pgCs =>
                        pgCs,
                    _ => string.Empty
                };
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    AppHost.Logging.LogWarning(
                        "CoRegSvc",
                        $"Database update skipped for company {profile.Code}: no connection string is configured for provider {provider}.");
                    return false;
                }

                if (provider == "sqlite")
                {
                    SqliteSchemaBootstrapper.EnsureDatabase(connectionString);
                    await using var connection = new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
                    await connection.OpenAsync();
                    await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
                    try
                    {
                        var saved = await UpdateCompanySqliteAsync(connection, transaction, profile);
                        if (saved)
                            await UpsertFiscalYearSqliteAsync(connection, transaction, profile);
                        await transaction.CommitAsync();
                        return saved;
                    }
                    catch
                    {
                        await transaction.RollbackAsync();
                        throw;
                    }
                }

                if (provider == "postgresql")
                {
                    await using var connection = new NpgsqlConnection(connectionString);
                    await connection.OpenAsync();
                    await using var transaction = await connection.BeginTransactionAsync();
                    try
                    {
                        var saved = await UpdateCompanyPostgreSqlAsync(connection, transaction, profile);
                        if (saved)
                            await UpsertFiscalYearPostgreSqlAsync(connection, transaction, profile);
                        await transaction.CommitAsync();
                        return saved;
                    }
                    catch
                    {
                        await transaction.RollbackAsync();
                        throw;
                    }
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "Company.TryUpdateInDatabaseAsync");
                return false;
            }

            return false;
        }

        // ------------------------------------------------------------------
        // Company profile writes (migration 051): every profile field maps to
        // its own companies column — License -> commercial_registration,
        // TaxNumber -> tax_number. The pre-051 edit path wrote Tax-first into
        // commercial_registration, disagreeing with the create path, and never
        // wrote the other profile columns or fiscal_years at all.
        // ------------------------------------------------------------------

        private static async Task<bool> UpdateCompanySqliteAsync(
            SqliteConnection connection, SqliteTransaction transaction, StoredCoRec profile)
        {
            await using var cmd = new SqliteCommand("""
                UPDATE companies SET
                    company_name = @nameAr,
                    company_name_en = @nameEn,
                    email = @email,
                    phone = @phone,
                    mobile = @mobile,
                    address_line1 = @address,
                    address_line2 = @address2,
                    city = @city,
                    country = @country,
                    commercial_registration = @license,
                    tax_number = @tax,
                    website = @website,
                    notes = @notes,
                    currency_code = @currency,
                    language_code = @language,
                    decimal_places = @decimals,
                    calendar_type = @calendar,
                    number_grouping = @grouping,
                    coa_template_code = @coa
                WHERE company_code = @code AND is_deleted = 0
                """, connection, transaction);
            BindCompanyProfileSqlite(cmd, profile);
            if (await cmd.ExecuteNonQueryAsync() > 0)
                return true;

            await using var insert = new SqliteCommand("""
                INSERT INTO companies
                    (company_id, company_code, company_name, company_name_en,
                     email, phone, mobile, address_line1, address_line2, city, country,
                     commercial_registration, tax_number, website, notes,
                     currency_code, language_code, decimal_places, calendar_type,
                     number_grouping, coa_template_code)
                VALUES
                    (@id, @code, @nameAr, @nameEn, @email, @phone, @mobile,
                     @address, @address2, @city, @country, @license, @tax, @website,
                     @notes, @currency, @language, @decimals, @calendar, @grouping, @coa)
                ON CONFLICT(company_code) DO NOTHING
                """, connection, transaction);
            insert.Parameters.AddWithValue("@id", profile.CompanyId.ToString());
            BindCompanyProfileSqlite(insert, profile);
            var inserted = await insert.ExecuteNonQueryAsync() > 0;
            if (!inserted)
                AppHost.Logging.LogWarning(
                    "CoRegSvc",
                    $"Database update found company {profile.Code}, but it is not active and could not be updated.");
            return inserted;
        }

        private static void BindCompanyProfileSqlite(SqliteCommand cmd, StoredCoRec profile)
        {
            cmd.Parameters.AddWithValue("@nameAr", profile.Name ?? "");
            cmd.Parameters.AddWithValue("@nameEn", profile.NameEn ?? profile.Name ?? "");
            cmd.Parameters.AddWithValue("@email", (object?)profile.Email ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@phone", (object?)profile.Phone ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@mobile", (object?)profile.Mobile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@address", (object?)profile.AddressLine1 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@address2", NullIfEmpty(profile.AddressLine2));
            cmd.Parameters.AddWithValue("@city", NullIfEmpty(profile.City));
            cmd.Parameters.AddWithValue("@country", NullIfEmpty(profile.Country));
            cmd.Parameters.AddWithValue("@license", NullIfEmpty(profile.License));
            cmd.Parameters.AddWithValue("@tax", NullIfEmpty(profile.TaxNumber));
            cmd.Parameters.AddWithValue("@website", NullIfEmpty(profile.Website));
            cmd.Parameters.AddWithValue("@notes", NullIfEmpty(profile.Notes));
            cmd.Parameters.AddWithValue("@currency", profile.CurrencyCode ?? string.Empty);
            cmd.Parameters.AddWithValue("@language", profile.LanguageCode ?? string.Empty);
            cmd.Parameters.AddWithValue("@decimals", profile.DecimalPlaces);
            cmd.Parameters.AddWithValue("@calendar", OrDefault(profile.CalendarType, "Gregorian"));
            cmd.Parameters.AddWithValue("@grouping", OrDefault(profile.NumberGrouping, "3-3-3"));
            cmd.Parameters.AddWithValue("@coa", OrDefault(profile.CoaTemplateCode, "SIMPLE"));
            cmd.Parameters.AddWithValue("@code", profile.Code);
        }

        private static async Task<bool> UpdateCompanyPostgreSqlAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction, StoredCoRec profile)
        {
            await using var cmd = new NpgsqlCommand("""
                UPDATE public.companies SET
                    company_name = @nameAr,
                    company_name_en = @nameEn,
                    email = @email,
                    phone = @phone,
                    mobile = @mobile,
                    address_line1 = @address,
                    address_line2 = @address2,
                    city = @city,
                    country = @country,
                    commercial_registration = @license,
                    tax_number = @tax,
                    website = @website,
                    notes = @notes,
                    currency_code = @currency,
                    language_code = @language,
                    decimal_places = @decimals,
                    calendar_type = @calendar,
                    number_grouping = @grouping,
                    coa_template_code = @coa
                WHERE company_code = @code AND COALESCE(is_deleted, FALSE) = FALSE
                """, connection, transaction);
            BindCompanyProfilePostgreSql(cmd, profile);
            if (await cmd.ExecuteNonQueryAsync() > 0)
                return true;

            await using var insert = new NpgsqlCommand("""
                INSERT INTO public.companies
                    (company_id, company_code, company_name, company_name_en,
                     email, phone, mobile, address_line1, address_line2, city, country,
                     commercial_registration, tax_number, website, notes,
                     currency_code, language_code, decimal_places, calendar_type,
                     number_grouping, coa_template_code)
                VALUES
                    (@id, @code, @nameAr, @nameEn, @email, @phone, @mobile,
                     @address, @address2, @city, @country, @license, @tax, @website,
                     @notes, @currency, @language, @decimals, @calendar, @grouping, @coa)
                ON CONFLICT(company_code) DO NOTHING
                """, connection, transaction);
            insert.Parameters.AddWithValue("id", profile.CompanyId);
            BindCompanyProfilePostgreSql(insert, profile);
            var inserted = await insert.ExecuteNonQueryAsync() > 0;
            if (!inserted)
                AppHost.Logging.LogWarning(
                    "CoRegSvc",
                    $"Database update found company {profile.Code}, but it is not active and could not be updated.");
            return inserted;
        }

        private static void BindCompanyProfilePostgreSql(NpgsqlCommand cmd, StoredCoRec profile)
        {
            cmd.Parameters.AddWithValue("nameAr", profile.Name ?? "");
            cmd.Parameters.AddWithValue("nameEn", profile.NameEn ?? profile.Name ?? "");
            cmd.Parameters.AddWithValue("email", (object?)profile.Email ?? DBNull.Value);
            cmd.Parameters.AddWithValue("phone", (object?)profile.Phone ?? DBNull.Value);
            cmd.Parameters.AddWithValue("mobile", (object?)profile.Mobile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("address", (object?)profile.AddressLine1 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("address2", NullIfEmpty(profile.AddressLine2));
            cmd.Parameters.AddWithValue("city", NullIfEmpty(profile.City));
            cmd.Parameters.AddWithValue("country", NullIfEmpty(profile.Country));
            cmd.Parameters.AddWithValue("license", NullIfEmpty(profile.License));
            cmd.Parameters.AddWithValue("tax", NullIfEmpty(profile.TaxNumber));
            cmd.Parameters.AddWithValue("website", NullIfEmpty(profile.Website));
            cmd.Parameters.AddWithValue("notes", NullIfEmpty(profile.Notes));
            cmd.Parameters.AddWithValue("currency", profile.CurrencyCode ?? string.Empty);
            cmd.Parameters.AddWithValue("language", profile.LanguageCode ?? string.Empty);
            cmd.Parameters.AddWithValue("decimals", profile.DecimalPlaces);
            cmd.Parameters.AddWithValue("calendar", OrDefault(profile.CalendarType, "Gregorian"));
            cmd.Parameters.AddWithValue("grouping", OrDefault(profile.NumberGrouping, "3-3-3"));
            cmd.Parameters.AddWithValue("coa", OrDefault(profile.CoaTemplateCode, "SIMPLE"));
            cmd.Parameters.AddWithValue("code", profile.Code);
        }

        // ------------------------------------------------------------------
        // fiscal_years mirror: fiscal dates edited in ComWin must reach the
        // database (pre-051 they only ever existed in companies.json). The
        // edited year becomes the current year; a missing row is inserted.
        // ------------------------------------------------------------------

        private static async Task UpsertFiscalYearSqliteAsync(
            SqliteConnection connection, SqliteTransaction transaction, StoredCoRec profile)
        {
            if (profile.FiscalYearStart == default || profile.FiscalYearEnd < profile.FiscalYearStart)
                return;

            var companyId = await ResolveCompanyIdSqliteAsync(connection, transaction, profile);
            var fiscalYear = profile.FiscalYearStart.Year;
            var start = profile.FiscalYearStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var end = profile.FiscalYearEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            await using (var update = new SqliteCommand("""
                UPDATE fiscal_years SET start_date = @start, end_date = @end, is_current = 1
                WHERE company_id = @companyId AND fiscal_year = @year
                """, connection, transaction))
            {
                update.Parameters.AddWithValue("@start", start);
                update.Parameters.AddWithValue("@end", end);
                update.Parameters.AddWithValue("@companyId", companyId);
                update.Parameters.AddWithValue("@year", fiscalYear);
                if (await update.ExecuteNonQueryAsync() == 0)
                {
                    await using var insert = new SqliteCommand("""
                        INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
                        VALUES (@companyId, @year, @dbName, @start, @end, 1, 0)
                        """, connection, transaction);
                    insert.Parameters.AddWithValue("@companyId", companyId);
                    insert.Parameters.AddWithValue("@year", fiscalYear);
                    insert.Parameters.AddWithValue("@dbName", FiscalDatabaseName(profile, fiscalYear));
                    insert.Parameters.AddWithValue("@start", start);
                    insert.Parameters.AddWithValue("@end", end);
                    await insert.ExecuteNonQueryAsync();
                }
            }

            await using var clearOthers = new SqliteCommand("""
                UPDATE fiscal_years SET is_current = 0
                WHERE company_id = @companyId AND fiscal_year <> @year AND is_current = 1
                """, connection, transaction);
            clearOthers.Parameters.AddWithValue("@companyId", companyId);
            clearOthers.Parameters.AddWithValue("@year", fiscalYear);
            await clearOthers.ExecuteNonQueryAsync();
        }

        private static async Task UpsertFiscalYearPostgreSqlAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction, StoredCoRec profile)
        {
            if (profile.FiscalYearStart == default || profile.FiscalYearEnd < profile.FiscalYearStart)
                return;

            var companyId = await ResolveCompanyIdPostgreSqlAsync(connection, transaction, profile);
            var fiscalYear = profile.FiscalYearStart.Year;

            await using (var update = new NpgsqlCommand("""
                UPDATE public.fiscal_years SET start_date = @start, end_date = @end, is_current = TRUE
                WHERE company_id = @companyId AND fiscal_year = @year
                """, connection, transaction))
            {
                update.Parameters.Add("@start", NpgsqlDbType.Date).Value = profile.FiscalYearStart.Date;
                update.Parameters.Add("@end", NpgsqlDbType.Date).Value = profile.FiscalYearEnd.Date;
                update.Parameters.Add("@companyId", NpgsqlDbType.Uuid).Value = companyId;
                update.Parameters.Add("@year", NpgsqlDbType.Integer).Value = fiscalYear;
                if (await update.ExecuteNonQueryAsync() == 0)
                {
                    await using var insert = new NpgsqlCommand("""
                        INSERT INTO public.fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
                        VALUES (@companyId, @year, @dbName, @start, @end, TRUE, FALSE)
                        """, connection, transaction);
                    insert.Parameters.Add("@companyId", NpgsqlDbType.Uuid).Value = companyId;
                    insert.Parameters.Add("@year", NpgsqlDbType.Integer).Value = fiscalYear;
                    insert.Parameters.Add("@dbName", NpgsqlDbType.Varchar).Value = FiscalDatabaseName(profile, fiscalYear);
                    insert.Parameters.Add("@start", NpgsqlDbType.Date).Value = profile.FiscalYearStart.Date;
                    insert.Parameters.Add("@end", NpgsqlDbType.Date).Value = profile.FiscalYearEnd.Date;
                    await insert.ExecuteNonQueryAsync();
                }
            }

            await using var clearOthers = new NpgsqlCommand("""
                UPDATE public.fiscal_years SET is_current = FALSE
                WHERE company_id = @companyId AND fiscal_year <> @year AND is_current = TRUE
                """, connection, transaction);
            clearOthers.Parameters.Add("@companyId", NpgsqlDbType.Uuid).Value = companyId;
            clearOthers.Parameters.Add("@year", NpgsqlDbType.Integer).Value = fiscalYear;
            await clearOthers.ExecuteNonQueryAsync();
        }

        private static async Task<string> ResolveCompanyIdSqliteAsync(
            SqliteConnection connection, SqliteTransaction transaction, StoredCoRec profile)
        {
            await using var cmd = new SqliteCommand(
                "SELECT company_id FROM companies WHERE company_code = @code", connection, transaction);
            cmd.Parameters.AddWithValue("@code", profile.Code);
            var value = await cmd.ExecuteScalarAsync();
            return value is string s && !string.IsNullOrWhiteSpace(s)
                ? s
                : profile.CompanyId.ToString();
        }

        private static async Task<Guid> ResolveCompanyIdPostgreSqlAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction, StoredCoRec profile)
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT company_id FROM public.companies WHERE company_code = @code", connection, transaction);
            cmd.Parameters.AddWithValue("code", profile.Code);
            var value = await cmd.ExecuteScalarAsync();
            return value is Guid g ? g : profile.CompanyId;
        }

        private static string FiscalDatabaseName(StoredCoRec profile, int fiscalYear)
            => !string.IsNullOrWhiteSpace(profile.PgDatabase)
                ? profile.PgDatabase.Trim()
                : string.IsNullOrWhiteSpace(profile.DbPath)
                    ? $"SHOUTECH_{profile.Code}_{fiscalYear}"
                    : Path.GetFileName(profile.DbPath.TrimEnd('\\', '/'));

        private static object NullIfEmpty(string? value)
            => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

        private static string OrDefault(string? value, string fallback)
            => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
private static string? ResolveConnectionString()
        {
            try
            {
                return DatabaseRuntime.GetConnectionString();
            }
            catch (Exception exL945)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL945, "Company.ResolveConnectionString");
                var connectionString = AppCfgSvc.Current?.ConnectionStrings?
                    .FirstOrDefault(kvp => kvp.Key.Equals("Default", StringComparison.OrdinalIgnoreCase)).Value?.ConnectionString;
                if (string.IsNullOrWhiteSpace(connectionString))
                    connectionString = AppCfgSvc.Current?.ConnectionStrings?.Values?.FirstOrDefault()?.ConnectionString;
                return DatabaseRuntime.PrepareConnectionString(connectionString, DatabaseRuntime.GetProvider());
            }
        }

        private static async Task<List<CompanyInfo>> LoadFromDatabaseAsync()
        {
            var result = new List<CompanyInfo>();
            try
            {
                var connectionString = ResolveConnectionString();
                if (string.IsNullOrWhiteSpace(connectionString))
                    return result;

                var provider = DatabaseRuntime.GetProvider();
                if (DatabaseRuntime.IsSqlite(provider))
                    return await LoadFromSqliteAsync(connectionString);

                if (DatabaseRuntime.IsPostgreSql(provider))
                    return await LoadFromPostgreSqlAsync(connectionString);
            }
            catch (Exception exL971)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL971, "Company.LoadFromDatabaseAsync");
                return result;
            }

            return result;
        }

        private static async Task<List<CompanyInfo>> LoadFromPostgreSqlAsync(string connectionString)
        {
            var result = new List<CompanyInfo>();
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand("""
                    SELECT company_code, company_name, company_name_en
                    FROM public.companies
                    WHERE COALESCE(is_deleted, FALSE) = FALSE AND COALESCE(is_active, TRUE) = TRUE
                    ORDER BY company_name;
                    """, connection);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var code = reader["company_code"]?.ToString() ?? string.Empty;
                    result.Add(new CompanyInfo
                    {
                        Code = code,
                        Name = reader["company_name"]?.ToString() ?? string.Empty,
                        NameEn = reader["company_name_en"]?.ToString() ?? string.Empty,
                        Database = connection.Database,
                        Enabled = true,
                        IsDefault = string.Equals(code, AppCfgSvc.Current?.MultiCompany?.DefaultCompanyCode, StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
            catch (Exception exL1008)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL1008, "Company.LoadFromPostgreSqlAsync");
            }
            return result;
        }

        private static async Task<List<CompanyInfo>> LoadFromSqliteAsync(string connectionString)
        {
            var result = new List<CompanyInfo>();
            try
            {
                SqliteSchemaBootstrapper.EnsureDatabase(connectionString);
                await using var connection = new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
                await connection.OpenAsync();
                await using var command = new SqliteCommand("""
                    SELECT company_code, company_name, company_name_en
                    FROM companies WHERE is_deleted=0 AND is_active=1
                    ORDER BY company_name
                    """, connection);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var code = reader["company_code"]?.ToString() ?? string.Empty;
                    result.Add(new CompanyInfo
                    {
                        Code = code,
                        Name = reader["company_name"]?.ToString() ?? string.Empty,
                        NameEn = reader["company_name_en"]?.ToString() ?? string.Empty,
                        Database = connection.DataSource,
                        Enabled = true,
                        IsDefault = string.Equals(code, AppCfgSvc.Current?.MultiCompany?.DefaultCompanyCode, StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
            catch (Exception exL1042)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL1042, "Company.LoadFromSqliteAsync");
            }
            return result;
        }
    }

    // ========== CoCreateSvc.cs ==========
public sealed class CoCreateSvc : ICoCreateSvc
    {
        public async Task<CoCreateResult> CreateAsync(NewCoReq request)
        {
            // Phase 4: the administrator password is a credential set-point —
            // enforce the configured enterprise password policy before hashing.
            var policyErrors = PwdPolicy.ValidateConfigured(request.AdminPassword, request.AdminUsername);
            if (policyErrors.Count > 0)
            {
                return new CoCreateResult
                {
                    Success = false,
                    Message = "Administrator password does not meet the password policy: " +
                              string.Join(" ", policyErrors),
                    ErrorCode = ErrorCodes.PasswordPolicyViolation,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            // Tax localization follows the company's selected country. The UI is
            // not trusted as the activation authority: enforce the same rule here
            // so every company-creation entry point activates the matching pack.
            var selectedPack = TaxCountryPackCatalog.FindByNameOrCode(request.TaxCountryCode);
            selectedPack ??= TaxCountryPackCatalog.FindByNameOrCode(request.Country);
            if (!string.IsNullOrWhiteSpace(request.Country) && selectedPack is null)
            {
                return new CoCreateResult
                {
                    Success = false,
                    Message = "The selected country has no supported tax localization pack. The company was not created.",
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            request.EnableTaxSystem = selectedPack is not null;
            request.TaxCountryCode = selectedPack?.CountryCode ?? string.Empty;

            var licenseScope = request.LicenseScope?.Trim().ToLowerInvariant() switch
            {
                "localnetwork" => "LocalNetwork",
                "server" => "Server",
                "thisdevice" or "" or null => "ThisDevice",
                _ => string.Empty
            };
            if (licenseScope.Length == 0)
                return new CoCreateResult
                {
                    Success = false,
                    Message = "The selected license scope is not supported.",
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };

            var licenseNetworkHost = string.Empty;
            var licenseNetworkAddress = string.Empty;
            var licenseNetworkPort = 443;
            if (licenseScope == "LocalNetwork")
            {
                if (string.IsNullOrWhiteSpace(request.LicenseNetworkName))
                    return new CoCreateResult
                    {
                        Success = false,
                        Message = "A ShouTech license service name is required for local-network licensing.",
                        CompanyCode = string.Empty,
                        SavedToDatabase = false,
                        SavedLocally = false
                    };

                if (!LicenseConnectionSettingsStore.TryNormalizeNetworkEndpoint(
                        request.LicenseNetworkHost,
                        request.LicenseNetworkAddress,
                        request.LicenseNetworkPort,
                        out licenseNetworkHost,
                        out licenseNetworkAddress))
                    return new CoCreateResult
                    {
                        Success = false,
                        Message = "A valid local license service DNS host, optional connection address, and port are required.",
                        CompanyCode = string.Empty,
                        SavedToDatabase = false,
                        SavedLocally = false
                    };

                licenseNetworkPort = request.LicenseNetworkPort;
            }

            if (licenseScope == "Server")
            {
                var host = request.LicenseServerHost?.Trim() ?? string.Empty;
                var hostType = Uri.CheckHostName(host);
                var validHost = hostType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;
                var validPort = request.LicenseServerPort is >= 1 and <= 65535;
                var credentialsPaired =
                    string.IsNullOrEmpty(request.LicenseServerUsername) == string.IsNullOrEmpty(request.LicenseServerPassword);
                if (!validHost || !validPort || !credentialsPaired)
                    return new CoCreateResult
                    {
                        Success = false,
                        Message = "A valid license server host and port are required. Authentication user and password must be supplied together.",
                        CompanyCode = string.Empty,
                        SavedToDatabase = false,
                        SavedLocally = false
                    };
            }

            var companyId = Guid.NewGuid();
            var code = await ResolveCompanyCodeAsync();
            var pwdHashResult = PwdHash.Create(request.AdminPassword);
            var hash = pwdHashResult.Hash;
            var salt = pwdHashResult.Salt;
            var fullName = string.IsNullOrWhiteSpace(request.AdminFullName)
                ? request.AdminUsername
                : request.AdminFullName;

            // Provider-specific schema: apply all dba/mig scripts before inserting company data.
            string provider;
            try
            {
                provider = SchemaMigrator.NormalizeProvider(request.DatabaseProvider);
            }
            catch (Exception providerEx) when (providerEx is ArgumentException or NotSupportedException)
            {
                return new CoCreateResult
                {
                    Success = false,
                    Message = "Select a supported database provider (SQLite or PostgreSQL).",
                    ErrorCode = ErrorCodes.UnsupportedDatabaseProvider,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            if (provider == "postgresql" && request.PgBundled)
            {
                // The bundled cluster always listens locally on its own
                // port. Its password is set only by ShouTech employees
                // during installation/activation: any password arriving
                // with the request is ignored, and creation is refused
                // until employees have activated the bundled server.
                request.PgHost = PgBundle.Host;
                request.PgPort = PgBundle.Port;
                request.PgUsername = PgBundle.Superuser;
                if (!PgBundle.TryGetVendorPassword(out var vendorPassword))
                {
                    return new CoCreateResult
                    {
                        Success = false,
                        Message = "The bundled PostgreSQL must be activated by ShouTech employees first.",
                        ErrorCode = ErrorCodes.PostgresVendorActivationRequired,
                        CompanyCode = string.Empty,
                        SavedToDatabase = false,
                        SavedLocally = false
                    };
                }
                request.PgPassword = vendorPassword;
            }

            // Resolve only the target explicitly selected in this wizard.
            // Never borrow the active company's connection or process-wide defaults.
            string migrateCs;
            try
            {
                migrateCs = ResolveCreateConnectionString(request, provider);
            }
            catch (AppError dbTargetError)
            {
                AppHost.Errors.Report(dbTargetError.Code, dbTargetError, "Company.CreateAsync.ResolveDatabaseTarget");
                return new CoCreateResult
                {
                    Success = false,
                    Message = dbTargetError.Message,
                    ErrorCode = dbTargetError.Code,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            if (provider == "sqlite")
            {
                // Ensure directory exists for the new company SQLite file.
                try
                {
                    var ds = DatabaseRuntime.GetSqliteDataSource(
                        DatabaseRuntime.NormalizeSqliteConnectionString(migrateCs));
                    if (!string.IsNullOrWhiteSpace(ds) && ds != ":memory:")
                    {
                        var dir = Path.GetDirectoryName(ds);
                        if (!string.IsNullOrWhiteSpace(dir))
                        {
                            // Managed database files live in the safe
                            // Database folder with a hardened ACL.
                            if (SafeDir.IsUnderAppRoot(dir))
                                SafeDir.EnsureProtected(dir);
                            else
                                Directory.CreateDirectory(dir);
                        }
                    }
                }
                catch (Exception exL1128)
                {
                    AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL1128, "Company.CreateAsync");
                }
            }

            if (provider == "postgresql")
            {
                try
                {
                    if (request.PgBundled)
                        await PgBundle.EnsureStartedAsync();
                    await PgConn.EnsureDatabaseAsync(migrateCs);
                }
                catch (AppError pgEx)
                {
                    AppHost.Errors.Report(pgEx.Code, pgEx, "Company.CreateAsync.EnsureDatabase");
                    return new CoCreateResult
                    {
                        Success = false,
                        Message = pgEx.Message,
                        ErrorCode = pgEx.Code,
                        CompanyCode = string.Empty,
                        SavedToDatabase = false,
                        SavedLocally = false
                    };
                }
            }

            var migration = await SchemaMigrator.ApplyAllAsync(provider, migrateCs);
            if (!migration.Success)
            {
                AppHost.Logging.LogError(
                    "CoCreateSvc",
                    $"Code=APP-3010; Operation=ApplySchemaMigrations; Provider={provider}; " +
                    $"FailedMigration={migration.FailedMigrationId}; Detail={migration.Message}",
                    new InvalidOperationException(migration.Message));

                return new CoCreateResult
                {
                    Success = false,
                    Message = migration.Message,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            AppHost.Logging.LogInfo(
                "CoCreateSvc",
                $"Code=APP-3011; Operation=ApplySchemaMigrations; Provider={provider}; {migration.Message}");

            string pgProtected;
            string licenseNetworkPasswordProtected;
            string licenseServerPasswordProtected;
            try
            {
                pgProtected = provider == "postgresql"
                    ? PgConn.ProtectPassword(request.PgPassword)
                    : string.Empty;
                licenseNetworkPasswordProtected = PgConn.ProtectPassword(request.LicenseNetworkPassword);
                licenseServerPasswordProtected = PgConn.ProtectPassword(request.LicenseServerPassword);
            }
            catch (AppError credEx)
            {
                AppHost.Errors.Report(credEx.Code, credEx, "Company.CreateAsync.ProtectPassword");
                return new CoCreateResult
                {
                    Success = false,
                    Message = credEx.Message,
                    ErrorCode = credEx.Code,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            var record = new StoredCoRec
            {
                CompanyId = companyId,
                Code = code,
                Name = request.CompanyNameAr.Trim(),
                NameEn = request.CompanyNameEn.Trim(),
                TaxNumber = request.TaxNumber.Trim(),
                TaxCountryCode = request.EnableTaxSystem
                    ? (request.TaxCountryCode ?? string.Empty).Trim().ToUpperInvariant()
                    : string.Empty,
                TaxEnabled = request.EnableTaxSystem,
                Website = request.Website.Trim(),
                Email = request.Email.Trim(),
                Phone = request.Phone.Trim(),
                Mobile = request.Mobile.Trim(),
                AddressLine1 = request.AddressLine1?.Trim() ?? string.Empty,
				AddressLine2 = request.AddressLine2?.Trim() ?? string.Empty,
				City = request.City?.Trim() ?? string.Empty,
				Country = request.Country?.Trim() ?? string.Empty,
                License = request.License.Trim(),
                Notes = request.Notes.Trim(),
                FiscalYearStart = request.FiscalYearStart.Date,
                FiscalYearEnd = request.FiscalYearEnd.Date,
                CurrencyCode = request.CurrencyCode,
                LanguageCode = request.LanguageCode,
                DecimalPlaces = request.DecimalPlaces,
                CalendarType = request.CalendarType,
                NumberGrouping = request.NumberGrouping,
                AdminUsername = request.AdminUsername.Trim(),
                AdminPasswordHash = hash,
                AdminPasswordSalt = salt,
                AdminFullName = fullName,
                // Persist the one provider selected for this company in canonical form.
                DatabaseProvider = provider == "postgresql" ? "PostgreSQL" : "SQLite",
                // PostgreSQL companies name their database in DbPath (the
                // registry's database label) and carry the full connection
                // fields beside it; the password is protected, never plain.
                DbPath = provider == "postgresql"
                    ? request.PgDatabase.Trim()
                    : request.DbPath.Trim(),
                PgHost = provider == "postgresql" ? request.PgHost.Trim() : string.Empty,
                PgPort = provider == "postgresql" ? request.PgPort : 5432,
                PgDatabase = provider == "postgresql" ? request.PgDatabase.Trim() : string.Empty,
                PgUsername = provider == "postgresql" ? request.PgUsername.Trim() : string.Empty,
                PgPasswordProtected = pgProtected,
                LicenseScope = licenseScope,
                LicenseNetworkName = licenseScope == "LocalNetwork" ? request.LicenseNetworkName?.Trim() ?? string.Empty : string.Empty,
                LicenseNetworkHost = licenseScope == "LocalNetwork" ? licenseNetworkHost : string.Empty,
                LicenseNetworkAddress = licenseScope == "LocalNetwork" ? licenseNetworkAddress : string.Empty,
                LicenseNetworkPort = licenseScope == "LocalNetwork" ? licenseNetworkPort : 443,
                LicenseNetworkPasswordProtected = licenseScope == "LocalNetwork" ? licenseNetworkPasswordProtected : string.Empty,
                LicenseServerHost = licenseScope == "Server" ? request.LicenseServerHost?.Trim() ?? string.Empty : string.Empty,
                LicenseServerPort = licenseScope == "Server" ? request.LicenseServerPort : 443,
                LicenseServerUsername = licenseScope == "Server" ? request.LicenseServerUsername?.Trim() ?? string.Empty : string.Empty,
                LicenseServerPasswordProtected = licenseScope == "Server" ? licenseServerPasswordProtected : string.Empty,
                PgBundled = provider == "postgresql" && request.PgBundled,
                BackupPath = request.BackupPath.Trim(),
                AltDbPath = provider == "sqlite" ? request.AltDbPath.Trim() : string.Empty,
                AltBackupPath = request.AltBackupPath.Trim(),
                AutoBackup = request.AutoBackup,
                BackupSchedule = request.BackupSchedule.Trim(),
                BackupTime = request.BackupTime.Trim(),
                CoaTemplateCode = string.IsNullOrWhiteSpace(request.CoaTemplateCode) ? "SIMPLE" : request.CoaTemplateCode.Trim(),
                DefaultWarehouseName = string.IsNullOrWhiteSpace(request.DefaultWarehouseName) ? "Main" : request.DefaultWarehouseName.Trim()
            };

            // The selected COA template is part of the company profile and must
            // be consumed by creation (pre-051 it was stored but never read —
            // a FAKE_SAVE effect). Resolve it before touching the database so
            // an unresolvable code fails the creation loudly (CO-3007) instead
            // of silently seeding no chart, or a different chart than chosen.
            var template = CoaTemplatesSvc.LoadByCode(record.CoaTemplateCode);
            if (template == null)
            {
                AppHost.Errors.Report(
                    ErrorCodes.CompanyCoaTemplateNotFound,
                    new InvalidOperationException(
                        $"COA template '{record.CoaTemplateCode}' could not be resolved to a loadable template."),
                    "Company.CreateAsync");
                return new CoCreateResult
                {
                    Success = false,
                    Message = $"Chart of accounts template '{record.CoaTemplateCode}' could not be found. The company was not created.",
                    ErrorCode = ErrorCodes.CompanyCoaTemplateNotFound,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            var savedToDb = await TrySaveToDatabaseAsync(record, request, template);

            // A local registry entry without its selected provider database is
            // not a company. Refuse registration instead of leaving a ghost
            // company that appears selectable but has no authoritative store.
            if (!savedToDb)
            {
                return new CoCreateResult
                {
                    Success = false,
                    Message = "The selected company database could not be initialized or saved. The company was not registered.",
                    ErrorCode = ErrorCodes.DatabaseConnectionFailed,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            var savedLocally = false;
            try
            {
                await CoLocalStore.SaveCompanyAsync(record);
                savedLocally = true;

                // Remember only the company code and provider in user preferences.
                // PostgreSQL endpoints and credentials remain in the protected
                // company registry; passwords are never copied into preferences.
                try
                {
                    var preferences = UsrPref.Load();
                    preferences.SetCompanyDatabasePreference(record.Code, record.DatabaseProvider);
                    preferences.Save();
                }
                catch (Exception preferenceEx)
                {
                    AppHost.Logging.LogWarning(
                        "CoCreateSvc",
                        $"Code=APP-3006; Operation=SaveCompanyDatabasePreference; Detail={preferenceEx.GetType().Name}");
                }
            }
            catch (Exception localEx)
            {
                AppHost.Logging.LogError(
                    "CoCreateSvc",
                    $"Code=APP-3004; Operation=SaveCompanyLocal; Window=StpWiz; Detail={localEx.Message}",
                    localEx);
            }

            // The default-warehouse seed below opens a SQLite file; a
            // PostgreSQL company's DbPath is a database name, not a file,
            // so it must never reach the SQLite seeder.
            if (savedLocally && provider == "sqlite" && !string.IsNullOrWhiteSpace(record.DbPath))
            {
                try { await SeedDefaultWarehouseAsync(record); }
                catch (Exception seedEx)
                {
                    // Warehouse seed failure does not roll back company registration.
                    AppHost.Logging.LogWarning(
                        "CoCreateSvc",
                        $"Code=APP-3005; Operation=SeedDefaultWarehouse; Detail={seedEx.Message}");
                }
            }

            // Success only when the company is actually registered for selection (local index and/or database).
            var success = savedLocally || savedToDb;
            string message;
            if (success && savedToDb && savedLocally)
                message = "Company created successfully and saved to the database.";
            else if (success && savedLocally && !savedToDb)
                message = "Company registered successfully (local company index). Database save was not available.";
            else if (success && savedToDb && !savedLocally)
                message = "Company saved to the database; local company index update failed.";
            else
                message = "Company was not created. Neither database nor local company index was updated.";

            if (!success)
            {
                AppHost.Logging.LogError(
                    "CoCreateSvc",
                    $"Code=APP-3002; Operation=CreateCompany; Window=StpWiz; SavedToDatabase={savedToDb}; SavedLocally={savedLocally}; Detail={message}",
                    new InvalidOperationException(message));
            }

            return new CoCreateResult
            {
                Success = success,
                CompanyCode = success ? code : string.Empty,
                CompanyNameAr = record.Name,
                SavedToDatabase = savedToDb,
                SavedLocally = savedLocally,
                Message = message
            };
        }

        private static async Task SeedDefaultWarehouseAsync(StoredCoRec record)
		{
			var dbPath = record.DbPath?.Trim();
			if (string.IsNullOrWhiteSpace(dbPath)) return;

			var name = string.IsNullOrWhiteSpace(record.DefaultWarehouseName)
				? "Main"
				: record.DefaultWarehouseName.Trim();

			var cs = DatabaseRuntime.NormalizeSqliteConnectionString(
				"Data Source=" + dbPath + ";Mode=ReadWriteCreate;Cache=Shared");

			SqliteSchemaBootstrapper.EnsureDatabase(cs);

			await using var connection = new SqliteConnection(cs);
			await connection.OpenAsync();

			// MatRepo owns the warehouses schema.
			MatRepo.EnsureWarehouseSchema(connection);

			var companyId = record.CompanyId.ToString();

			await using (var check = connection.CreateCommand())
			{
				check.CommandText =
					"SELECT COUNT(1) FROM warehouses WHERE company_id=$c AND is_deleted=0;";
				check.Parameters.AddWithValue("$c", companyId);

				var scalar = await check.ExecuteScalarAsync();
				var count = scalar is null || scalar == DBNull.Value
					? 0L
					: Convert.ToInt64(scalar, CultureInfo.InvariantCulture);

				if (count > 0) return;
			}

			await using (var ins = connection.CreateCommand())
			{
				ins.CommandText = @"
					INSERT INTO warehouses
					  (company_id, card_no, warehouse_code,
					   warehouse_name, warehouse_name_en,
					   is_default, is_active, is_deleted, created_at)
					VALUES
					  ($c, 0, 1, $nameAr, 'Main', 1, 1, 0, CURRENT_TIMESTAMP);";

				ins.Parameters.AddWithValue("$c", companyId);
				ins.Parameters.AddWithValue("$nameAr", name);

				await ins.ExecuteNonQueryAsync();
			}
		}

        private static Task<string> ResolveCompanyCodeAsync()
        {
            // Company codes belong to the installation's protected company
            // registry. Do not query the currently active company's database
            // while creating a different company with another provider.
            return CoLocalStore.GenerateNextCodeAsync();
        }

        private static async Task<string?> TryGenerateDbCodeAsync()
        {
            try
            {
                var connectionString = ResolveConnectionString();
                if (string.IsNullOrWhiteSpace(connectionString))
                    return null;

                var provider = DatabaseRuntime.GetProvider();
                if (DatabaseRuntime.IsSqlite(provider))
                    return await TryGenerateSqliteCodeAsync(connectionString);

                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync();

                const string sql = """
                    SELECT MAX(
                        CASE
                            WHEN company_code ~ '^[0-9]+$' THEN company_code::integer
                        END)
                    FROM public.companies
                    WHERE is_deleted = FALSE;
                    """;

                await using var command = new NpgsqlCommand(sql, connection);
                var value = await command.ExecuteScalarAsync();
                var max = value is int i ? i : value is decimal d ? (int)d : 0;
                return (max + 1).ToString("000", CultureInfo.InvariantCulture);
            }
            catch (Exception exL1351)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL1351, "Company.TryGenerateDbCodeAsync");
                return null;
            }
        }

        private static async Task<bool> TrySaveToDatabaseAsync(StoredCoRec record, NewCoReq request, CoaTemplateV5 template)
        {
            try
            {
                var provider = SchemaMigrator.NormalizeProvider(request.DatabaseProvider);
                var connectionString = ResolveCreateConnectionString(request, provider);
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    AppHost.Logging.LogWarning(
                        "CoCreateSvc",
                        $"Database save skipped for company {record.Code}: no connection string is configured for provider {provider}.");
                    return false;
                }

                if (provider == "sqlite")
                    return await TrySaveToSqliteAsync(record, connectionString, template);

                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync();
                await using var transaction = await connection.BeginTransactionAsync();

                try
                {
                    const string insertCompany = """
                        INSERT INTO public.companies
                        (
                            company_id, company_code, company_name, company_name_en,
                            email, phone, mobile, address_line1, address_line2, city, country,
                            commercial_registration, tax_number, website, notes,
                            currency_code, language_code, decimal_places, calendar_type,
                            number_grouping, coa_template_code, is_active, is_deleted
                        )
                        VALUES
                        (
                            @CompanyId, @Code, @Name, @NameEn,
                            @Email, @Phone, @Mobile, @Address, @Address2, @City, @Country,
                            @License, @TaxNumber, @Website, @Notes,
                            @Currency, @Language, @DecimalPlaces, @CalendarType,
                            @NumberGrouping, @CoaTemplateCode, TRUE, FALSE
                        );
                        """;

                    await using (var cmd = new NpgsqlCommand(insertCompany, connection, transaction))
                    {
                        cmd.Parameters.Add("@CompanyId", NpgsqlDbType.Uuid).Value = record.CompanyId;
                        cmd.Parameters.Add("@Code", NpgsqlDbType.Varchar).Value = record.Code;
                        cmd.Parameters.Add("@Name", NpgsqlDbType.Varchar).Value = record.Name;
                        cmd.Parameters.Add("@NameEn", NpgsqlDbType.Varchar).Value = record.NameEn;
                        cmd.Parameters.Add("@Email", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.Email);
                        cmd.Parameters.Add("@Phone", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.Phone);
                        cmd.Parameters.Add("@Mobile", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.Mobile);
                        cmd.Parameters.Add("@Address", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.AddressLine1);
                        cmd.Parameters.Add("@Address2", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.AddressLine2);
                        cmd.Parameters.Add("@City", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.City);
                        cmd.Parameters.Add("@Country", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.Country);
                        cmd.Parameters.Add("@License", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.License);
                        cmd.Parameters.Add("@TaxNumber", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.TaxNumber);
                        cmd.Parameters.Add("@Website", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.Website);
                        cmd.Parameters.Add("@Notes", NpgsqlDbType.Text).Value = NullIfEmpty(record.Notes);
                        cmd.Parameters.Add("@Currency", NpgsqlDbType.Char).Value = record.CurrencyCode;
                        cmd.Parameters.Add("@Language", NpgsqlDbType.Varchar).Value =
                            string.IsNullOrWhiteSpace(record.LanguageCode) ? "ar" : record.LanguageCode;
                        cmd.Parameters.Add("@DecimalPlaces", NpgsqlDbType.Integer).Value = record.DecimalPlaces;
                        cmd.Parameters.Add("@CalendarType", NpgsqlDbType.Varchar).Value =
                            string.IsNullOrWhiteSpace(record.CalendarType) ? "Gregorian" : record.CalendarType.Trim();
                        cmd.Parameters.Add("@NumberGrouping", NpgsqlDbType.Varchar).Value =
                            string.IsNullOrWhiteSpace(record.NumberGrouping) ? "3-3-3" : record.NumberGrouping.Trim();
                        cmd.Parameters.Add("@CoaTemplateCode", NpgsqlDbType.Varchar).Value =
                            string.IsNullOrWhiteSpace(record.CoaTemplateCode) ? "SIMPLE" : record.CoaTemplateCode.Trim();
                        await cmd.ExecuteNonQueryAsync();
                    }

                    await FinStmtRepo.SeedCompanyDefaultsAsync(
                        connection, transaction, record.CompanyId.ToString("D"), true);

                    if (record.TaxEnabled)
                    {
                        var taxScheme = TaxCountryPackCatalog.TryGet(record.TaxCountryCode, out var selectedPack)
                            ? selectedPack.Regime.ToString()
                            : string.Empty;
                        const string insertTaxSettings = """
                            INSERT INTO public.company_tax_settings
                                (company_code, country_code, tax_enabled, tax_scheme, registration_number)
                            VALUES (@Code, @CountryCode, TRUE, @TaxScheme, @TaxNumber);
                            """;
                        await using var taxCmd = new NpgsqlCommand(insertTaxSettings, connection, transaction);
                        taxCmd.Parameters.Add("@Code", NpgsqlDbType.Varchar).Value = record.Code;
                        taxCmd.Parameters.Add("@CountryCode", NpgsqlDbType.Char).Value = record.TaxCountryCode;
                        taxCmd.Parameters.Add("@TaxScheme", NpgsqlDbType.Varchar).Value = taxScheme;
                        taxCmd.Parameters.Add("@TaxNumber", NpgsqlDbType.Varchar).Value = record.TaxNumber ?? string.Empty;
                        await taxCmd.ExecuteNonQueryAsync();

                        foreach (var rule in TaxCountryPackCatalog.GetInitialRules(record.TaxCountryCode))
                        {
                            const string insertTaxRule = """
                                INSERT INTO public.company_tax_rules
                                    (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                                     rate, calculation_mode, is_compound, is_recoverable, output_account_code,
                                     input_account_code, effective_from, is_default, is_active, created_by,
                                     source_url, source_reference, verified_on, data_status)
                                VALUES
                                    (@Code, @CountryCode, @TaxCode, @TaxName, @TaxType, @Treatment,
                                     @Rate, 'Exclusive', FALSE, @Recoverable, @OutputAccount, @InputAccount,
                                     @EffectiveFrom, @IsDefault, TRUE, @CreatedBy,
                                     @SourceUrl, @SourceReference, @VerifiedOn, 'BASELINE_REVIEW_REQUIRED')
                                ON CONFLICT (company_code, tax_code, effective_from) DO NOTHING;
                                """;
                            await using var ruleCmd = new NpgsqlCommand(insertTaxRule, connection, transaction);
                            ruleCmd.Parameters.Add("@Code", NpgsqlDbType.Varchar).Value = record.Code;
                            ruleCmd.Parameters.Add("@CountryCode", NpgsqlDbType.Char).Value = record.TaxCountryCode;
                            ruleCmd.Parameters.Add("@TaxCode", NpgsqlDbType.Varchar).Value = rule.Code;
                            ruleCmd.Parameters.Add("@TaxName", NpgsqlDbType.Varchar).Value = rule.Name;
                            ruleCmd.Parameters.Add("@TaxType", NpgsqlDbType.Varchar).Value = rule.TaxType;
                            ruleCmd.Parameters.Add("@Treatment", NpgsqlDbType.Varchar).Value = rule.Treatment;
                            ruleCmd.Parameters.Add("@Rate", NpgsqlDbType.Numeric).Value = rule.Rate;
                            ruleCmd.Parameters.Add("@Recoverable", NpgsqlDbType.Boolean).Value = rule.IsRecoverable;
                            ruleCmd.Parameters.Add("@OutputAccount", NpgsqlDbType.Varchar).Value = rule.OutputAccountCode;
                            ruleCmd.Parameters.Add("@InputAccount", NpgsqlDbType.Varchar).Value = rule.InputAccountCode;
                            ruleCmd.Parameters.Add("@EffectiveFrom", NpgsqlDbType.Date).Value =
                                DateTime.ParseExact(rule.EffectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                            ruleCmd.Parameters.Add("@IsDefault", NpgsqlDbType.Boolean).Value = rule.IsDefault;
                            ruleCmd.Parameters.Add("@CreatedBy", NpgsqlDbType.Varchar).Value = record.AdminUsername;
                            ruleCmd.Parameters.Add("@SourceUrl", NpgsqlDbType.Text).Value = rule.SourceUrl;
                            ruleCmd.Parameters.Add("@SourceReference", NpgsqlDbType.Text).Value = rule.SourceReference;
                            ruleCmd.Parameters.Add("@VerifiedOn", NpgsqlDbType.Date).Value = DBNull.Value;
                            await ruleCmd.ExecuteNonQueryAsync();
                        }
                    }

                    var fiscalYear = record.FiscalYearStart.Year;
                    var dbName = string.IsNullOrWhiteSpace(record.DbPath)
                        ? $"SHOUTECH_{record.Code}_{fiscalYear}"
                        : Path.GetFileName(record.DbPath.TrimEnd('\\', '/'));

                    const string insertFiscal = """
                        INSERT INTO public.fiscal_years
                        (
                            company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed
                        )
                        VALUES
                        (
                            @CompanyId, @FiscalYear, @DbName, @StartDate, @EndDate, TRUE, FALSE
                        )
                        RETURNING fiscal_year_id;
                        """;

                    long fiscalYearId;
                    await using (var cmd = new NpgsqlCommand(insertFiscal, connection, transaction))
                    {
                        cmd.Parameters.Add("@CompanyId", NpgsqlDbType.Uuid).Value = record.CompanyId;
                        cmd.Parameters.Add("@FiscalYear", NpgsqlDbType.Integer).Value = fiscalYear;
                        cmd.Parameters.Add("@DbName", NpgsqlDbType.Varchar).Value = dbName;
                        cmd.Parameters.Add("@StartDate", NpgsqlDbType.Date).Value = record.FiscalYearStart;
                        cmd.Parameters.Add("@EndDate", NpgsqlDbType.Date).Value = record.FiscalYearEnd;
                        fiscalYearId = Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                    }

                    // The journal requires an OPEN fiscal period covering the
                    // entry date (JournalRepository + posting trigger); a
                    // fiscal year without periods made every fresh company
                    // unable to save a journal. Seed the monthly periods in
                    // the same transaction (Step 2 companion fix).
                    await SeedFiscalPeriodsPostgreSqlAsync(connection, transaction, record, fiscalYearId);

                    const string insertUser = """
                        INSERT INTO public.users
                        (
                            company_id, username, password_hash, password_salt,
                            full_name, full_name_en, email, must_change_password, is_active, is_deleted
                        )
                        VALUES
                        (
                            @CompanyId, @Username, @Hash, @Salt,
                            @FullName, @FullName, @Email, FALSE, TRUE, FALSE
                        );
                        """;

                    await using (var cmd = new NpgsqlCommand(insertUser, connection, transaction))
                    {
                        cmd.Parameters.Add("@CompanyId", NpgsqlDbType.Uuid).Value = record.CompanyId;
                        cmd.Parameters.Add("@Username", NpgsqlDbType.Varchar).Value = record.AdminUsername;
                        cmd.Parameters.Add("@Hash", NpgsqlDbType.Varchar).Value = record.AdminPasswordHash;
                        cmd.Parameters.Add("@Salt", NpgsqlDbType.Varchar).Value = record.AdminPasswordSalt;
                        cmd.Parameters.Add("@FullName", NpgsqlDbType.Varchar).Value = record.AdminFullName;
                        cmd.Parameters.Add("@Email", NpgsqlDbType.Varchar).Value = NullIfEmpty(record.Email);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    var roleSeed = """
                        INSERT INTO roles (company_id, role_code, role_name) VALUES
                            (@CompanyId, 'ROLE_ADMINISTRATOR', 'Administrator'),
                            (@CompanyId, 'ROLE_USER', 'User'),
                            (@CompanyId, 'ROLE_VIEWER', 'Viewer')
                        ON CONFLICT (company_id, role_code) DO NOTHING;
                        """;
                    await using (var cmd = new NpgsqlCommand(roleSeed, connection, transaction))
                    {
                        cmd.Parameters.Add("@CompanyId", NpgsqlDbType.Uuid).Value = record.CompanyId;
                        await cmd.ExecuteNonQueryAsync();
                    }

                    const string adminRole = "SELECT role_id FROM roles WHERE company_id=@CompanyId AND role_code='ROLE_ADMINISTRATOR' LIMIT 1";
                    long roleId;
                    await using (var cmd = new NpgsqlCommand(adminRole, connection, transaction))
                    {
                        cmd.Parameters.Add("@CompanyId", NpgsqlDbType.Uuid).Value = record.CompanyId;
                        roleId = Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                    }

                    const string attachAdmin = """
                        INSERT INTO user_roles (user_id, role_id)
                        SELECT u.user_id, @RoleId FROM users u
                        WHERE u.company_id=@CompanyId AND u.username=@Username
                        ON CONFLICT DO NOTHING;
                        """;
                    await using (var cmd = new NpgsqlCommand(attachAdmin, connection, transaction))
                    {
                        cmd.Parameters.Add("@CompanyId", NpgsqlDbType.Uuid).Value = record.CompanyId;
                        cmd.Parameters.Add("@Username", NpgsqlDbType.Varchar).Value = record.AdminUsername;
                        cmd.Parameters.Add("@RoleId", NpgsqlDbType.Bigint).Value = roleId;
                        await cmd.ExecuteNonQueryAsync();
                    }

                    const string grantAdministrator = """
                        INSERT INTO role_permissions (role_id, permission_id)
                        SELECT @RoleId, permission_id FROM permissions WHERE is_active = TRUE
                        ON CONFLICT DO NOTHING;
                        """;
                    await using (var cmd = new NpgsqlCommand(grantAdministrator, connection, transaction))
                    {
                        cmd.Parameters.Add("@RoleId", NpgsqlDbType.Bigint).Value = roleId;
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // Consume the selected COA template: seed the new company's
                    // chart of accounts inside the same transaction, into the
                    // ONE canonical store (chart_of_accounts, migration 059),
                    // keyed by the company Guid — the key the journal uses.
                    await SeedCoaAccountsPostgreSqlAsync(connection, transaction, record, template);
                    await SeedFinancialStatementDefaultsAsync(connection, transaction, record.CompanyId, isPostgreSql: true);

                    await transaction.CommitAsync();
                    return true;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            catch (Exception ex)
            {
                AppHost.Logging.LogWarning("CoCreateSvc", $"Database save failed: {ex.Message}");
                return false;
            }
        }

        private static async Task<string?> TryGenerateSqliteCodeAsync(string connectionString)
        {
            SqliteSchemaBootstrapper.EnsureDatabase(connectionString);
            await using var connection = new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
            await connection.OpenAsync();
            await using var command = new SqliteCommand(
                "SELECT COALESCE(MAX(CAST(company_code AS INTEGER)), 0) FROM companies WHERE is_deleted=0", connection);
            var max = Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            return (max + 1).ToString("000", CultureInfo.InvariantCulture);
        }

        private static async Task<bool> TrySaveToSqliteAsync(StoredCoRec record, string connectionString, CoaTemplateV5 template)
        {
            // Schema must already be applied by SchemaMigrator. EnsureDatabase only validates core objects.
            try
            {
                SqliteSchemaBootstrapper.EnsureDatabase(connectionString);
            }
            catch (Exception ex)
            {
                AppHost.Logging.LogWarning(
                    "CoCreateSvc",
                    $"Post-migration schema validation warning: {ex.Message}");
            }

            await using var connection = new SqliteConnection(
                DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
            await connection.OpenAsync();
            await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
            try
            {
                await ExecuteSqliteAsync(connection, transaction, """
                    INSERT INTO companies
                        (company_id, company_code, company_name, company_name_en, email, phone, mobile, address_line1,
                         address_line2, city, country, commercial_registration, tax_number, website, notes,
                         currency_code, language_code, decimal_places, calendar_type, number_grouping, coa_template_code)
                    VALUES (@id, @code, @name, @nameEn, @email, @phone, @mobile, @address,
                            @address2, @city, @country, @license, @tax, @website, @notes,
                            @currency, @lang, @decimals, @calendar, @grouping, @coa)
                    """, ("id", record.CompanyId.ToString()), ("code", record.Code), ("name", record.Name),
                    ("nameEn", record.NameEn), ("email", NullIfEmpty(record.Email)), ("phone", NullIfEmpty(record.Phone)),
                    ("mobile", NullIfEmpty(record.Mobile)), ("address", NullIfEmpty(record.AddressLine1)),
                    ("address2", NullIfEmpty(record.AddressLine2)), ("city", NullIfEmpty(record.City)),
                    ("country", NullIfEmpty(record.Country)), ("license", NullIfEmpty(record.License)),
                    ("tax", NullIfEmpty(record.TaxNumber)), ("website", NullIfEmpty(record.Website)),
                    ("notes", NullIfEmpty(record.Notes)), ("currency", record.CurrencyCode),
                    ("lang", string.IsNullOrWhiteSpace(record.LanguageCode) ? "ar" : record.LanguageCode),
                    ("decimals", record.DecimalPlaces),
                    ("calendar", string.IsNullOrWhiteSpace(record.CalendarType) ? "Gregorian" : record.CalendarType.Trim()),
                    ("grouping", string.IsNullOrWhiteSpace(record.NumberGrouping) ? "3-3-3" : record.NumberGrouping.Trim()),
                    ("coa", string.IsNullOrWhiteSpace(record.CoaTemplateCode) ? "SIMPLE" : record.CoaTemplateCode.Trim()));

                await FinStmtRepo.SeedCompanyDefaultsAsync(
                    connection, transaction, record.CompanyId.ToString("D"), false);

                if (record.TaxEnabled)
                {
                    var taxScheme = TaxCountryPackCatalog.TryGet(record.TaxCountryCode, out var selectedPack)
                        ? selectedPack.Regime.ToString()
                        : string.Empty;
                    await ExecuteSqliteAsync(connection, transaction, """
                        INSERT INTO company_tax_settings
                            (company_code, country_code, tax_enabled, tax_scheme, registration_number)
                        VALUES (@code, @countryCode, 1, @taxScheme, @taxNumber)
                        """, ("code", record.Code), ("countryCode", record.TaxCountryCode),
                        ("taxScheme", taxScheme), ("taxNumber", record.TaxNumber ?? string.Empty));

                    foreach (var rule in TaxCountryPackCatalog.GetInitialRules(record.TaxCountryCode))
                    {
                        await ExecuteSqliteAsync(connection, transaction, """
                            INSERT INTO company_tax_rules
                                (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                                 rate, calculation_mode, is_compound, is_recoverable, output_account_code,
                                 input_account_code, effective_from, is_default, is_active, created_by,
                                 source_url, source_reference, verified_on, data_status)
                            VALUES
                                (@company, @country, @taxCode, @taxName, @taxType, @treatment,
                                 @rate, 'Exclusive', 0, @recoverable, @outputAccount, @inputAccount,
                                 @effectiveFrom, @isDefault, 1, @createdBy,
                                 @sourceUrl, @sourceReference, @verifiedOn, 'BASELINE_REVIEW_REQUIRED')
                            ON CONFLICT(company_code, tax_code, effective_from) DO NOTHING
                            """,
                            ("company", record.Code),
                            ("country", record.TaxCountryCode),
                            ("taxCode", rule.Code),
                            ("taxName", rule.Name),
                            ("taxType", rule.TaxType),
                            ("treatment", rule.Treatment),
                            ("rate", rule.Rate),
                            ("recoverable", rule.IsRecoverable ? 1 : 0),
                            ("outputAccount", rule.OutputAccountCode),
                            ("inputAccount", rule.InputAccountCode),
                            ("effectiveFrom", rule.EffectiveFrom),
                            ("isDefault", rule.IsDefault ? 1 : 0),
                            ("createdBy", record.AdminUsername),
                            ("sourceUrl", rule.SourceUrl),
                            ("sourceReference", rule.SourceReference),
                            ("verifiedOn", DBNull.Value));
                    }
                }

                var fiscalYear = record.FiscalYearStart.Year;
                await ExecuteSqliteAsync(connection, transaction, """
                    INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date)
                    VALUES (@companyId, @year, @dbName, @start, @end)
                    """, ("companyId", record.CompanyId.ToString()), ("year", fiscalYear),
                    ("dbName", string.IsNullOrWhiteSpace(record.DbPath) ? $"SHOUTECH_{record.Code}_{fiscalYear}" : Path.GetFileName(record.DbPath.TrimEnd('\\', '/'))),
                    ("start", record.FiscalYearStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    ("end", record.FiscalYearEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                long fiscalYearId;
                await using (var idCommand = new SqliteCommand("SELECT last_insert_rowid()", connection, transaction))
                    fiscalYearId = Convert.ToInt64(await idCommand.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
                // The journal requires an OPEN fiscal period covering the
                // entry date; seed the monthly periods in the same
                // transaction (see the PostgreSQL path).
                await SeedFiscalPeriodsSqliteAsync(connection, transaction, record, fiscalYearId);
                var adminUserId = Guid.NewGuid().ToString();
                await ExecuteSqliteAsync(connection, transaction, """
                    INSERT INTO users
                        (user_id, company_id, username, password_hash, password_salt, full_name, full_name, full_name_en, email)
                    VALUES (@userId, @companyId, @username, @hash, @salt, @fullName, @fullName, @fullName, @email)
                    """, ("userId", adminUserId), ("companyId", record.CompanyId.ToString()),
                    ("username", record.AdminUsername), ("hash", record.AdminPasswordHash), ("salt", record.AdminPasswordSalt),
                    ("fullName", record.AdminFullName), ("email", NullIfEmpty(record.Email)));
                await ExecuteSqliteAsync(connection, transaction, """
                    INSERT OR IGNORE INTO roles (company_id, role_code, role_name) VALUES
                        (@companyId, 'ROLE_ADMINISTRATOR', 'Administrator'),
                        (@companyId, 'ROLE_USER', 'User'),
                        (@companyId, 'ROLE_VIEWER', 'Viewer')
                    """, ("companyId", record.CompanyId.ToString()));
                await ExecuteSqliteAsync(connection, transaction, """
                    INSERT OR IGNORE INTO user_roles (user_id, role_id)
                    SELECT @userId, role_id FROM roles
                    WHERE company_id=@companyId AND role_code='ROLE_ADMINISTRATOR'
                    """, ("userId", adminUserId), ("companyId", record.CompanyId.ToString()));
                await ExecuteSqliteAsync(connection, transaction, """
                    INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
                    SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
                    WHERE r.company_id=@companyId AND r.role_code='ROLE_ADMINISTRATOR' AND p.is_active=1
                    """, ("companyId", record.CompanyId.ToString()));
                // Consume the selected COA template inside the same transaction
                // (see the PostgreSQL path): the ONE canonical store is
                // chart_of_accounts (migration 059), keyed by company Guid.
                // Two passes so template order cannot break the parent FK.
                await EnsureCoaAccountRoleColumnSqliteAsync(connection, transaction);
                var seedRows = BuildCoaSeedRows(template);
                var seedIdByCode = seedRows.ToDictionary(
                    r => r.Code, _ => Guid.NewGuid().ToString(), StringComparer.OrdinalIgnoreCase);
                foreach (var row in seedRows)
                {
                    await ExecuteSqliteAsync(connection, transaction, """
                        INSERT INTO chart_of_accounts
                            (account_id, company_id, account_code, account_name, name, account_type, account_role, system_role,
                             parent_account_id, is_postable, is_active, is_deleted, is_default,
                             risk, cost_center_mode)
                        VALUES (@id, @company, @code, @nameEn, @nameAr, @type, @role, @systemRole,
                                NULL, @postable, 1, 0, @isDefault, 'Low', 'Unspecified')
                        ON CONFLICT(company_id, account_code) DO NOTHING
                        """, ("id", seedIdByCode[row.Code]), ("company", record.CompanyId.ToString()),
                        ("code", row.Code), ("nameAr", row.NameAr), ("nameEn", row.NameEn),
                        ("type", row.AccountType), ("role", row.AccountRole), ("systemRole", (object?)row.SystemRole ?? DBNull.Value),
                        ("postable", string.Equals(row.PostingMode, "Summary", StringComparison.OrdinalIgnoreCase) ? 0 : 1),
                        ("isDefault", row.IsDefault ? 1 : 0));
                }
                foreach (var row in seedRows)
                {
                    if (string.IsNullOrWhiteSpace(row.ParentCode)
                        || !seedIdByCode.TryGetValue(row.ParentCode, out var parentId))
                        continue;
                    await ExecuteSqliteAsync(connection, transaction, """
                        UPDATE chart_of_accounts SET parent_account_id = @parent WHERE account_id = @id
                        """, ("parent", parentId), ("id", seedIdByCode[row.Code]));
                }
                foreach (var row in seedRows)
                {
                    if (string.IsNullOrWhiteSpace(row.ClosingCode)
                        || !seedIdByCode.TryGetValue(row.ClosingCode, out var closingId))
                        continue;
                    await ExecuteSqliteAsync(connection, transaction, """
                        UPDATE chart_of_accounts SET closing_account_id = @closing WHERE account_id = @id
                        """, ("closing", closingId), ("id", seedIdByCode[row.Code]));
                }
                await SeedFinancialStatementDefaultsAsync(connection, transaction, record.CompanyId, isPostgreSql: false);
                await transaction.CommitAsync();
                return true;
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// Flattens a COA template into account seed rows. Parent codes are
        /// resolved through the template's id map; names fall back across
        /// languages so the NOT NULL name columns are always satisfied;
        /// posting_mode uses the canonical English tokens ('Postable' /
        /// 'Summary') the application reads. Duplicate account codes and IDs
        /// are rejected before any company data is written.
        /// </summary>
        internal static List<(string Code, string? ParentCode, string NameAr, string NameEn, string AccountType, string AccountRole, string? SystemRole, string PostingMode, string? ClosingCode, bool IsDefault)>
            BuildCoaSeedRows(CoaTemplateV5 template)
        {
            var codeById = new Dictionary<int, string>();
            foreach (var account in template.Accounts)
            {
                var code = (account.Code ?? string.Empty).Trim();
                if (code.Length == 0)
                    throw new InvalidOperationException("COA template contains an account with an empty code.");
                if (!codeById.TryAdd(account.Id, code))
                    throw new InvalidOperationException($"COA template contains duplicate account ID '{account.Id}'.");
            }

            var rows = new List<(string Code, string? ParentCode, string NameAr, string NameEn, string AccountType, string AccountRole, string? SystemRole, string PostingMode, string? ClosingCode, bool IsDefault)>();
            var defaultCodes = new[]
            {
                template.DefaultAccounts.Cash,
                template.DefaultAccounts.Customer,
                template.DefaultAccounts.Balance,
                template.DefaultAccounts.ProfitAndLoss,
                template.DefaultAccounts.Trading
            }.Where(value => !string.IsNullOrWhiteSpace(value))
             .Select(value => value!.Trim())
             .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var defaultBankCode = template.Accounts
                .Select(account => new
                {
                    Account = account,
                    NameEn = TemplateAccountName(account, "en")
                        ?? TemplateAccountName(account, "ar")
                        ?? account.Code
                })
                .Where(item => string.Equals(
                    (string.IsNullOrWhiteSpace(item.Account.AccountRole)
                        ? TemplateAccountRole(item.Account.CardType, item.NameEn, item.Account.Type)
                        : item.Account.AccountRole.Trim()),
                    "BANK", StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Account.Code.Trim())
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(defaultBankCode))
                defaultCodes.Add(defaultBankCode);

            var accountsById = template.Accounts.ToDictionary(account => account.Id);
            string? RoleFor(CoaAccount account)
            {
                if (!string.IsNullOrWhiteSpace(account.SystemRole))
                    return account.SystemRole.Trim();
                if (account.ParentId is not null)
                    return null;
                return account.Code.Trim() switch
                {
                    "1" => "SYSTEM_ROOT_ASSETS",
                    "2" => "SYSTEM_ROOT_LIABILITIES",
                    "3" => "SYSTEM_ROOT_NET_REVENUE",
                    "4" => "SYSTEM_ROOT_NET_PURCHASES",
                    "5" => "SYSTEM_ROOT_GENERAL_EXPENSES",
                    "6" => "SYSTEM_ROOT_CLOSING",
                    _ => null
                };
            }

            HashSet<string> AncestorRoles(CoaAccount account)
            {
                var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var visited = new HashSet<int>();
                var current = account;
                while (visited.Add(current.Id))
                {
                    var role = RoleFor(current);
                    if (!string.IsNullOrWhiteSpace(role))
                        roles.Add(role);
                    if (current.ParentId is null || !accountsById.TryGetValue(current.ParentId.Value, out current!))
                        break;
                }
                return roles;
            }

            string? ResolveClosingCode(CoaAccount account)
            {
                var role = RoleFor(account);
                if (string.Equals(role, "SYSTEM_CLOSING_TRADING", StringComparison.OrdinalIgnoreCase))
                    return "62";
                if (string.Equals(role, "SYSTEM_ROOT_CLOSING", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(role, "SYSTEM_CLOSING_PROFIT_AND_LOSS", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(role, "SYSTEM_CLOSING_BALANCE_SHEET", StringComparison.OrdinalIgnoreCase))
                    return null;

                var accountType = TemplateAccountType(account.Type);
                if (accountType is "ASSET" or "LIABILITY" or "EQUITY")
                    return "63";
                if (accountType == "REVENUE")
                    return "61";
                if (accountType == "EXPENSE")
                {
                    var roles = AncestorRoles(account);
                    if (roles.Contains("SYSTEM_ROOT_NET_PURCHASES")
                        || roles.Contains("SYSTEM_CLASS_COST_OF_SALES"))
                        return "61";
                    if (roles.Contains("SYSTEM_ROOT_GENERAL_EXPENSES"))
                        return "62";
                }
                return null;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var account in template.Accounts)
            {
                var code = (account.Code ?? string.Empty).Trim();
                if (code.Length == 0)
                    continue;
                if (!seen.Add(code))
                    throw new InvalidOperationException($"COA template contains duplicate account code '{code}'.");

                string? parentCode = null;
                if (account.ParentId.HasValue)
                {
                    if (!codeById.TryGetValue(account.ParentId.Value, out var mapped))
                        throw new InvalidOperationException(
                            $"COA account '{code}' refers to missing parent ID '{account.ParentId.Value}'.");
                    if (string.Equals(mapped, code, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"COA account '{code}' cannot be its own parent.");
                    parentCode = mapped;
                }

                var nameEn = TemplateAccountName(account, "en")
                             ?? TemplateAccountName(account, "ar") ?? code;
                var nameAr = TemplateAccountName(account, "ar")
                             ?? TemplateAccountName(account, "en") ?? code;

                var systemRole = account.SystemRole;
                if (string.IsNullOrWhiteSpace(systemRole) && account.ParentId is null)
                {
                    systemRole = code switch
                    {
                        "1" => "SYSTEM_ROOT_ASSETS",
                        "2" => "SYSTEM_ROOT_LIABILITIES",
                        "3" => "SYSTEM_ROOT_NET_REVENUE",
                        "4" => "SYSTEM_ROOT_NET_PURCHASES",
                        "5" => "SYSTEM_ROOT_GENERAL_EXPENSES",
                        "6" => "SYSTEM_ROOT_CLOSING",
                        _ => null
                    };
                }

                rows.Add((code, parentCode, nameAr, nameEn,
                    TemplateAccountType(account.Type),
                    string.IsNullOrWhiteSpace(account.AccountRole)
                        ? TemplateAccountRole(account.CardType, nameEn, account.Type)
                        : account.AccountRole.Trim(),
                    string.IsNullOrWhiteSpace(systemRole) ? null : systemRole.Trim(),
                    account.Posting ? "Postable" : "Summary",
                    ResolveClosingCode(account),
                    defaultCodes.Contains(code)));
            }

            return rows;
        }


        private sealed record CoaFinancialSeedAccount(
            string Id, string Code, string AccountName, string AccountType, string AccountRole,
            string SystemRole, string? ParentId, bool IsPostable);

        internal static async Task SeedFinancialStatementDefaultsAsync(
            DbConnection connection, DbTransaction transaction, Guid companyId, bool isPostgreSql)
        {
            var companyValue = isPostgreSql ? (object)companyId : companyId.ToString("D");
            object AccountValue(string id) => isPostgreSql ? Guid.Parse(id) : id;

            async Task ExecuteAsync(string sql, params (string Name, object? Value)[] values)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                foreach (var (name, value) in values)
                {
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = "@" + name;
                    parameter.Value = value ?? DBNull.Value;
                    command.Parameters.Add(parameter);
                }
                await command.ExecuteNonQueryAsync();
            }

            var statementLines = new (string Statement, string Code, string? Parent, string Label, string Standard, int Sort, string Normal, bool Total)[]
            {
                ("SFP", "ASSETS", null, "FinancialStatements.Assets", "IAS 1", 10, "DEBIT", true),
                ("SFP", "CURRENT_ASSETS", "ASSETS", "FinancialStatements.CurrentAssets", "IAS 1", 20, "DEBIT", false),
                ("SFP", "NONCURRENT_ASSETS", "ASSETS", "FinancialStatements.NonCurrentAssets", "IAS 1", 30, "DEBIT", false),
                ("SFP", "LIABILITIES", null, "FinancialStatements.Liabilities", "IAS 1", 40, "CREDIT", true),
                ("SFP", "CURRENT_LIABILITIES", "LIABILITIES", "FinancialStatements.CurrentLiabilities", "IAS 1", 50, "CREDIT", false),
                ("SFP", "NONCURRENT_LIABILITIES", "LIABILITIES", "FinancialStatements.NonCurrentLiabilities", "IAS 1", 60, "CREDIT", false),
                ("SFP", "EQUITY", null, "FinancialStatements.Equity", "IAS 1", 70, "CREDIT", true),
                ("PL", "REVENUE", null, "FinancialStatements.Revenue", "IFRS 15 / IFRS 18 (effective 2027)", 10, "CREDIT", false),
                ("PL", "COST_OF_SALES", null, "FinancialStatements.CostOfSales", "IAS 2 / IFRS 18 (effective 2027)", 20, "DEBIT", false),
                ("PL", "PURCHASES", null, "FinancialStatements.Purchases", "IAS 2 / IFRS 18 (effective 2027)", 35, "DEBIT", false),
                ("PL", "GROSS_PROFIT", null, "FinancialStatements.GrossProfit", "IFRS 18 (effective 2027)", 30, "MIXED", true),
                ("PL", "OPERATING", null, "FinancialStatements.OperatingCategory", "IFRS 18 (effective 2027)", 40, "MIXED", true),
                ("PL", "OPERATING_PROFIT", null, "FinancialStatements.OperatingProfit", "IFRS 18 (effective 2027)", 45, "MIXED", true),
                ("PL", "INVESTING", null, "FinancialStatements.InvestingCategory", "IFRS 18 (effective 2027)", 50, "MIXED", true),
                ("PL", "PROFIT_BEFORE_FINANCING_AND_TAX", null, "FinancialStatements.ProfitBeforeFinancingAndTax", "IFRS 18 (effective 2027)", 55, "MIXED", true),
                ("PL", "FINANCING", null, "FinancialStatements.FinancingCategory", "IFRS 18 (effective 2027)", 60, "MIXED", true),
                ("PL", "INCOME_TAX", null, "FinancialStatements.IncomeTax", "IAS 12 / IFRS 18 (effective 2027)", 80, "DEBIT", false),
                ("PL", "DISCONTINUED_OPERATIONS", null, "FinancialStatements.DiscontinuedOperations", "IFRS 5 / IFRS 18 (effective 2027)", 90, "MIXED", false),
                ("PL", "PROFIT", null, "FinancialStatements.ProfitForPeriod", "IAS 1 / IFRS 18 (effective 2027)", 100, "MIXED", true),
                ("CF", "OPERATING", null, "FinancialStatements.CashOperating", "IAS 7", 10, "MIXED", true),
                ("CF", "INVESTING", null, "FinancialStatements.CashInvesting", "IAS 7", 20, "MIXED", true),
                ("CF", "FINANCING", null, "FinancialStatements.CashFinancing", "IAS 7", 30, "MIXED", true),
                ("CF", "NET_CHANGE", null, "FinancialStatements.NetChangeInCash", "IAS 7", 40, "MIXED", true),
                ("CF", "OPENING_CASH", null, "FinancialStatements.OpeningCash", "IAS 7", 50, "DEBIT", false),
                ("CF", "CLOSING_CASH", null, "FinancialStatements.ClosingCash", "IAS 7", 60, "DEBIT", true),
                ("SOCE", "OPENING_EQUITY", null, "FinancialStatements.OpeningEquity", "IAS 1", 10, "CREDIT", false),
                ("SOCE", "PROFIT_LOSS", null, "FinancialStatements.ProfitLossForPeriod", "IAS 1", 20, "CREDIT", false),
                ("SOCE", "OTHER_COMPREHENSIVE_INCOME", null, "FinancialStatements.OtherComprehensiveIncome", "IAS 1", 30, "MIXED", false),
                ("SOCE", "OWNER_CONTRIBUTIONS", null, "FinancialStatements.OwnerContributions", "IAS 1", 40, "CREDIT", false),
                ("SOCE", "DISTRIBUTIONS", null, "FinancialStatements.Distributions", "IAS 1", 50, "DEBIT", false),
                ("SOCE", "OTHER_CHANGES", null, "FinancialStatements.OtherChangesInEquity", "IAS 1", 60, "MIXED", false),
                ("SOCE", "CLOSING_EQUITY", null, "FinancialStatements.ClosingEquity", "IAS 1", 70, "CREDIT", true)
            };

            foreach (var line in statementLines)
            {
                await ExecuteAsync("""
                    INSERT INTO financial_statement_lines
                        (company_id, statement_code, line_code, parent_line_code, label_key,
                         standard_reference, sort_order, normal_balance, is_total, is_system, is_active)
                    VALUES
                        (@companyId, @statement, @code, @parent, @label, @standard,
                         @sort, @normal, @total, TRUE, TRUE)
                    ON CONFLICT(company_id, statement_code, line_code) DO NOTHING
                    """,
                    ("companyId", companyValue), ("statement", line.Statement), ("code", line.Code),
                    ("parent", line.Parent), ("label", line.Label), ("standard", line.Standard),
                    ("sort", line.Sort), ("normal", line.Normal), ("total", line.Total));
            }

            var reports = new (string Code, string Key, string Title, string Standard, string Source)[]
            {
                ("9001", "Accounts.TrialBalance", "Accounts.TrialBalance", "General Ledger", "GL.TRIAL_BALANCE"),
                ("9002", "Accounts.StatementOfFinancialPosition", "Accounts.BalanceSheet", "IAS 1", "GL.STATEMENT_OF_FINANCIAL_POSITION"),
                ("9003", "Accounts.ProfitOrLoss", "Accounts.IncomeStatement", "IAS 1 / IFRS 18 (effective 2027)", "GL.PROFIT_OR_LOSS"),
                ("9004", "Accounts.CashFlow", "Accounts.CashFlowStatement", "IAS 7", "GL.CASH_FLOW"),
                ("9005", "Accounts.ChangesInEquity", "Accounts.ChangesInEquity", "IAS 1", "GL.CHANGES_IN_EQUITY"),
                ("9006", "Accounts.FiscalClosing", "Accounts.ClosingAccounts", "IAS 1 / Local requirements", "GL.FISCAL_CLOSING"),
                ("TB-CLASSIFIED", "Accounts.ClassifiedTrialBalance", "Accounts.ClassifiedTrialBalance", "IAS 1 / IFRS 18 / IAS 7", "GL.CLASSIFIED_TRIAL_BALANCE")
            };
            foreach (var report in reports)
            {
                await ExecuteAsync("""
                    INSERT INTO system_report_catalog
                        (company_id, report_code, report_key, title_key, standard_reference,
                         data_source_key, is_system, is_postable, is_active)
                    VALUES
                        (@companyId, @code, @key, @title, @standard, @source, TRUE, FALSE, TRUE)
                    ON CONFLICT(company_id, report_code) DO NOTHING
                    """,
                    ("companyId", companyValue), ("code", report.Code), ("key", report.Key),
                    ("title", report.Title), ("standard", report.Standard), ("source", report.Source));
            }

            var accounts = new List<CoaFinancialSeedAccount>();
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT CAST(account_id AS TEXT), account_code, COALESCE(account_name, ''),
                           COALESCE(account_type, ''), COALESCE(account_role, ''), COALESCE(system_role, ''),
                           CAST(parent_account_id AS TEXT), is_postable
                    FROM chart_of_accounts
                    WHERE company_id = @companyId AND is_deleted = FALSE
                    ORDER BY account_code
                    """;
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@companyId";
                parameter.Value = companyValue;
                command.Parameters.Add(parameter);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    accounts.Add(new CoaFinancialSeedAccount(
                        Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                        reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                        reader.IsDBNull(6) ? null : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture),
                        Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture)));
                }
            }

            var byId = accounts.ToDictionary(account => account.Id, StringComparer.OrdinalIgnoreCase);
            HashSet<string> AncestorRoles(CoaFinancialSeedAccount account)
            {
                var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var current = account;
                while (seen.Add(current.Id))
                {
                    if (!string.IsNullOrWhiteSpace(current.SystemRole))
                        result.Add(current.SystemRole);
                    if (string.IsNullOrWhiteSpace(current.ParentId) || !byId.TryGetValue(current.ParentId, out current!))
                        break;
                }
                return result;
            }

            async Task AddStatementMapAsync(CoaFinancialSeedAccount account, string statement, string line)
            {
                await ExecuteAsync("""
                    INSERT INTO financial_statement_account_map
                        (company_id, account_id, statement_code, line_code, sign_multiplier,
                         include_descendants, is_active)
                    VALUES (@companyId, @accountId, @statement, @line, 1, FALSE, TRUE)
                    ON CONFLICT(company_id, account_id, statement_code) DO NOTHING
                    """,
                    ("companyId", companyValue), ("accountId", AccountValue(account.Id)),
                    ("statement", statement), ("line", line));
            }

            static bool NameContainsAny(string name, params string[] terms)
                => terms.Any(term => name.Contains(term, StringComparison.OrdinalIgnoreCase));

            static string? DefaultProfitLossLine(CoaFinancialSeedAccount account, HashSet<string> roles)
            {
                if (account.AccountType == "REVENUE")
                {
                    if (NameContainsAny(account.AccountName, "interest income", "investment income",
                        "dividend income", "gain on disposal of investment"))
                        return "INVESTING";
                    if (NameContainsAny(account.AccountName, "finance income", "financing income"))
                        return "FINANCING";
                    if (NameContainsAny(account.AccountName, "other income", "gain on disposal of asset",
                        "gain on disposal of fixed asset"))
                        return "OPERATING";
                    return "REVENUE";
                }

                if (account.AccountType != "EXPENSE")
                    return null;

                if (roles.Contains("SYSTEM_CLASS_COST_OF_SALES"))
                    return "COST_OF_SALES";
                if (roles.Contains("SYSTEM_ROOT_NET_PURCHASES"))
                    return "PURCHASES";
                if (NameContainsAny(account.AccountName, "income tax"))
                    return "INCOME_TAX";
                if (NameContainsAny(account.AccountName, "zakat"))
                    return "OPERATING";
                if (NameContainsAny(account.AccountName, "finance cost", "financing cost",
                    "interest expense", "borrowing cost", "lease interest"))
                    return "FINANCING";
                if (NameContainsAny(account.AccountName, "loss on disposal of fixed asset",
                    "impairment loss on investment", "investment expense"))
                    return "INVESTING";
                return "OPERATING";
            }

            static string? DefaultCashFlowActivity(
                CoaFinancialSeedAccount account, HashSet<string> roles, string? profitLossLine)
            {
                var name = account.AccountName;
                if (account.AccountType == "ASSET" && NameContainsAny(name,
                    "short-term investment", "short term investment", "investment securities", "loan receivable"))
                    return "INVESTING";

                if (account.AccountType == "LIABILITY" && NameContainsAny(name,
                    "short-term loan", "short term loan", "current portion of long-term loan",
                    "current portion of long-term debt", "lease liability", "lease liabilities",
                    "lease obligation", "short-term borrowing", "short term borrowing", "current borrowings"))
                    return "FINANCING";

                if (NameContainsAny(name, "deferred tax", "employee benefit"))
                    return "OPERATING";

                return account.AccountType switch
                {
                    "ASSET" => roles.Contains("SYSTEM_CLASS_NONCURRENT_ASSETS") ? "INVESTING" : "OPERATING",
                    "LIABILITY" => roles.Contains("SYSTEM_CLASS_NONCURRENT_LIABILITIES") ? "FINANCING" : "OPERATING",
                    "EQUITY" => "FINANCING",
                    "REVENUE" or "EXPENSE" when profitLossLine == "INVESTING" => "INVESTING",
                    "REVENUE" or "EXPENSE" when profitLossLine == "FINANCING" => "FINANCING",
                    "REVENUE" or "EXPENSE" => "OPERATING",
                    _ => null
                };
            }

            foreach (var account in accounts)
            {
                var roles = AncestorRoles(account);
                if (account.IsPostable)
                {
                    string? balanceLine = account.AccountType switch
                    {
                        "ASSET" => roles.Contains("SYSTEM_CLASS_NONCURRENT_ASSETS") ? "NONCURRENT_ASSETS" : "CURRENT_ASSETS",
                        "LIABILITY" => roles.Contains("SYSTEM_CLASS_NONCURRENT_LIABILITIES") ? "NONCURRENT_LIABILITIES" : "CURRENT_LIABILITIES",
                        "EQUITY" => "EQUITY",
                        _ => null
                    };
                    if (balanceLine is not null)
                    {
                        await AddStatementMapAsync(account, "SFP", balanceLine);
                    }

                    var profitLossLine = DefaultProfitLossLine(account, roles);
                    if (profitLossLine is not null)
                        await AddStatementMapAsync(account, "PL", profitLossLine);

                    var isCashEquivalent = roles.Contains("SYSTEM_CLASS_CASH_EQUIVALENTS")
                        || account.AccountRole is "CASH" or "BANK" or "PAYMENT_PROVIDER";
                    if (!isCashEquivalent)
                    {
                        var activity = DefaultCashFlowActivity(account, roles, profitLossLine);
                        if (activity is not null)
                        {
                            await ExecuteAsync("""
                                INSERT INTO cash_flow_account_map
                                    (company_id, account_id, statement_code, activity_code, line_code,
                                     method_code, sign_multiplier, is_active)
                                VALUES (@companyId, @accountId, 'CF', @activity, @line, 'DIRECT', 1, TRUE)
                                ON CONFLICT(company_id, account_id) DO NOTHING
                                """,
                                ("companyId", companyValue), ("accountId", AccountValue(account.Id)),
                                ("activity", activity), ("line", activity));
                        }
                    }

                    var equityLine = account.AccountRole switch
                    {
                        "SHARE_CAPITAL" => "OWNER_CONTRIBUTIONS",
                        "OWNER_DISTRIBUTION" => "DISTRIBUTIONS",
                        "OWNER_CURRENT" or "RESERVES" or "RETAINED_EARNINGS" => "OTHER_CHANGES",
                        _ => "OTHER_CHANGES"
                    };
                    if (account.AccountType == "EQUITY")
                        await AddStatementMapAsync(account, "SOCE", equityLine);

                    string? closingRole = account.AccountRole switch
                    {
                        "RETAINED_EARNINGS" => "RETAINED_EARNINGS",
                        "OWNER_DISTRIBUTION" => "OWNER_DISTRIBUTION",
                        _ => account.AccountType switch
                        {
                            "REVENUE" => "REVENUE",
                            "EXPENSE" => "EXPENSE",
                            _ => null
                        }
                    };
                    if (closingRole is not null)
                    {
                        await ExecuteAsync("""
                            INSERT INTO closing_account_map(company_id, account_id, closing_role, is_active)
                            VALUES (@companyId, @accountId, @closingRole, TRUE)
                            ON CONFLICT(company_id, account_id) DO NOTHING
                            """,
                            ("companyId", companyValue), ("accountId", AccountValue(account.Id)),
                            ("closingRole", closingRole));
                    }
                }

                if (account.SystemRole == "SYSTEM_CLOSING_PROFIT_AND_LOSS")
                {
                    await ExecuteAsync("""
                        INSERT INTO closing_account_map(company_id, account_id, closing_role, is_active)
                        VALUES (@companyId, @accountId, 'INCOME_SUMMARY', TRUE)
                        ON CONFLICT(company_id, account_id) DO NOTHING
                        """,
                        ("companyId", companyValue), ("accountId", AccountValue(account.Id)));
                }
            }
        }

        private static string TemplateAccountType(string? templateType)
        {
            return (templateType ?? string.Empty).Trim() switch
            {
                "Asset" or "ContraAsset" => "ASSET",
                "Liability" => "LIABILITY",
                "Equity" => "EQUITY",
                "Revenue" => "REVENUE",
                "Expense" or "Purchase" or "CostOfSales" => "EXPENSE",
                _ => throw new InvalidOperationException(
                    $"COA template contains unsupported account type '{templateType}'.")
            };
        }

        private static string TemplateAccountRole(string? cardType, string? accountName, string? accountType)
        {
            var card = (cardType ?? string.Empty).Trim();
            if (string.Equals(card, "Equity", StringComparison.OrdinalIgnoreCase)
                || string.Equals(accountType, "Equity", StringComparison.OrdinalIgnoreCase))
            {
                var name = accountName ?? string.Empty;
                if (name.Contains("Share Capital", StringComparison.OrdinalIgnoreCase))
                    return "SHARE_CAPITAL";
                if (name.Contains("Retained Earnings", StringComparison.OrdinalIgnoreCase))
                    return "RETAINED_EARNINGS";
                if (name.Contains("Current Year Profit", StringComparison.OrdinalIgnoreCase))
                    return "CURRENT_YEAR_RESULT";
                if (name.Contains("Reserves", StringComparison.OrdinalIgnoreCase))
                    return "RESERVES";
                if (name.Contains("Dividends Payable", StringComparison.OrdinalIgnoreCase))
                    return "OWNER_DISTRIBUTION";
                if (name.Contains("Owner or Partners Current Account", StringComparison.OrdinalIgnoreCase))
                    return "OWNER_CURRENT";
                return "EQUITY";
            }

            return card switch
            {
                "Cash" => "CASH",
                "Bank" when (accountName ?? string.Empty).Contains("Payment Service Provider", StringComparison.OrdinalIgnoreCase)
                    => "PAYMENT_PROVIDER",
                "Bank" => "BANK",
                "Customer" => "CUSTOMER",
                "Supplier" => "SUPPLIER",
                "Inventory" => "INVENTORY",
                "Asset" => "ASSET",
                _ => string.Empty
            };
        }

        private static string? TemplateAccountName(CoaAccount account, string language)
        {
            foreach (var pair in account.Names)
            {
                if (string.Equals(pair.Key, language, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(pair.Value))
                    return pair.Value.Trim();
            }

            return null;
        }

        private static async Task EnsureCoaAccountRoleColumnSqliteAsync(
            SqliteConnection connection, SqliteTransaction transaction)
        {
            var hasColumn = false;
            await using (var check = new SqliteCommand("PRAGMA table_info(chart_of_accounts);", connection, transaction))
            await using (var reader = await check.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (string.Equals(reader.GetString(1), "account_role", StringComparison.OrdinalIgnoreCase))
                    {
                        hasColumn = true;
                        break;
                    }
                }
            }

            if (!hasColumn)
            {
                await using var alter = new SqliteCommand(
                    "ALTER TABLE chart_of_accounts ADD COLUMN account_role TEXT NOT NULL DEFAULT '';",
                    connection, transaction);
                await alter.ExecuteNonQueryAsync();
            }
            var hasSystemRole = false;
            await using (var check = new SqliteCommand("PRAGMA table_info(chart_of_accounts);", connection, transaction))
            await using (var reader = await check.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                    if (string.Equals(reader.GetString(1), "system_role", StringComparison.OrdinalIgnoreCase))
                    {
                        hasSystemRole = true;
                        break;
                    }
            }
            if (!hasSystemRole)
            {
                await using var alter = new SqliteCommand(
                    "ALTER TABLE chart_of_accounts ADD COLUMN system_role TEXT NULL;", connection, transaction);
                await alter.ExecuteNonQueryAsync();
            }
        }

        private static async Task EnsureCoaAccountRoleColumnPostgreSqlAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            await using var alter = new NpgsqlCommand(
                """
                ALTER TABLE public.chart_of_accounts ADD COLUMN IF NOT EXISTS account_role VARCHAR(40) NOT NULL DEFAULT '';
                ALTER TABLE public.chart_of_accounts ADD COLUMN IF NOT EXISTS system_role VARCHAR(80);
                """, connection, transaction);
            await alter.ExecuteNonQueryAsync();
        }

        private static async Task SeedCoaAccountsPostgreSqlAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction,
            StoredCoRec record, CoaTemplateV5 template)
        {
            // Canonical chart seeding (migration 059): chart_of_accounts is
            // the only chart store. Two passes — insert every account with a
            // fresh Guid and no parent, then resolve parent_account_id by
            // code — so template row order can never break the parent FK.
            await EnsureCoaAccountRoleColumnPostgreSqlAsync(connection, transaction);
            var rows = BuildCoaSeedRows(template);
            var idByCode = rows.ToDictionary(r => r.Code, _ => Guid.NewGuid(), StringComparer.OrdinalIgnoreCase);

            const string insertAccount = """
                INSERT INTO public.chart_of_accounts
                    (account_id, company_id, account_code, account_name, name, account_type, account_role, system_role,
                     parent_account_id, is_postable, is_active, is_deleted, is_default,
                     risk, cost_center_mode)
                VALUES (@Id, @Company, @Code, @NameEn, @NameAr, @Type, @Role, @SystemRole,
                        NULL, @Postable, TRUE, FALSE, @IsDefault, 'Low', 'Unspecified')
                ON CONFLICT (company_id, account_code) DO NOTHING;
                """;

            foreach (var row in rows)
            {
                await using var cmd = new NpgsqlCommand(insertAccount, connection, transaction);
                cmd.Parameters.Add("@Id", NpgsqlDbType.Uuid).Value = idByCode[row.Code];
                cmd.Parameters.Add("@Company", NpgsqlDbType.Uuid).Value = record.CompanyId;
                cmd.Parameters.Add("@Code", NpgsqlDbType.Varchar).Value = row.Code;
                cmd.Parameters.Add("@NameAr", NpgsqlDbType.Varchar).Value = row.NameAr;
                cmd.Parameters.Add("@NameEn", NpgsqlDbType.Varchar).Value = row.NameEn;
                cmd.Parameters.Add("@Type", NpgsqlDbType.Varchar).Value = row.AccountType;
                cmd.Parameters.Add("@Role", NpgsqlDbType.Varchar).Value = row.AccountRole;
                cmd.Parameters.Add("@SystemRole", NpgsqlDbType.Varchar).Value = (object?)row.SystemRole ?? DBNull.Value;
                cmd.Parameters.Add("@Postable", NpgsqlDbType.Boolean).Value =
                    !string.Equals(row.PostingMode, "Summary", StringComparison.OrdinalIgnoreCase);
                cmd.Parameters.Add("@IsDefault", NpgsqlDbType.Boolean).Value = row.IsDefault;
                await cmd.ExecuteNonQueryAsync();
            }

            const string linkParent = """
                UPDATE public.chart_of_accounts
                SET parent_account_id = @ParentId
                WHERE account_id = @Id;
                """;
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.ParentCode)
                    || !idByCode.TryGetValue(row.ParentCode, out var parentId))
                    continue;
                await using var cmd = new NpgsqlCommand(linkParent, connection, transaction);
                cmd.Parameters.Add("@ParentId", NpgsqlDbType.Uuid).Value = parentId;
                cmd.Parameters.Add("@Id", NpgsqlDbType.Uuid).Value = idByCode[row.Code];
                await cmd.ExecuteNonQueryAsync();
            }

            const string linkClosing = """
                UPDATE public.chart_of_accounts
                SET closing_account_id = @ClosingId
                WHERE account_id = @Id;
                """;
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.ClosingCode)
                    || !idByCode.TryGetValue(row.ClosingCode, out var closingId))
                    continue;
                await using var cmd = new NpgsqlCommand(linkClosing, connection, transaction);
                cmd.Parameters.Add("@ClosingId", NpgsqlDbType.Uuid).Value = closingId;
                cmd.Parameters.Add("@Id", NpgsqlDbType.Uuid).Value = idByCode[row.Code];
                await cmd.ExecuteNonQueryAsync();
            }
        }

        /// <summary>
        /// Monthly OPEN periods tiling the fiscal year's actual start..end
        /// (at most 13, the schema cap), mirroring migration 059's backfill
        /// and AccountingStructureRepository.CreateFiscalYearAsync.
        /// </summary>
        private static List<(int Number, DateTime Start, DateTime End)> BuildFiscalPeriods(StoredCoRec record)
        {
            var periods = new List<(int Number, DateTime Start, DateTime End)>();
            var start = record.FiscalYearStart.Date;
            var end = record.FiscalYearEnd.Date;
            for (var i = 0; i < 13; i++)
            {
                var periodStart = start.AddMonths(i);
                if (periodStart > end)
                    break;
                var periodEnd = periodStart.AddMonths(1).AddDays(-1);
                if (periodEnd > end)
                    periodEnd = end;
                periods.Add((i + 1, periodStart, periodEnd));
            }
            return periods;
        }

        private static async Task SeedFiscalPeriodsPostgreSqlAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction,
            StoredCoRec record, long fiscalYearId)
        {
            const string insertPeriod = """
                INSERT INTO public.fiscal_periods
                    (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
                VALUES (@Id, @Company, @YearId, @Number, @Name, @Start, @End, 'OPEN')
                ON CONFLICT DO NOTHING;
                """;
            foreach (var period in BuildFiscalPeriods(record))
            {
                await using var cmd = new NpgsqlCommand(insertPeriod, connection, transaction);
                cmd.Parameters.Add("@Id", NpgsqlDbType.Uuid).Value = Guid.NewGuid();
                cmd.Parameters.Add("@Company", NpgsqlDbType.Uuid).Value = record.CompanyId;
                cmd.Parameters.Add("@YearId", NpgsqlDbType.Bigint).Value = fiscalYearId;
                cmd.Parameters.Add("@Number", NpgsqlDbType.Integer).Value = period.Number;
                cmd.Parameters.Add("@Name", NpgsqlDbType.Varchar).Value =
                    period.Start.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                cmd.Parameters.Add("@Start", NpgsqlDbType.Date).Value = period.Start;
                cmd.Parameters.Add("@End", NpgsqlDbType.Date).Value = period.End;
                await cmd.ExecuteNonQueryAsync();
            }
        }

        private static async Task SeedFiscalPeriodsSqliteAsync(
            SqliteConnection connection, SqliteTransaction transaction,
            StoredCoRec record, long fiscalYearId)
        {
            foreach (var period in BuildFiscalPeriods(record))
            {
                await ExecuteSqliteAsync(connection, transaction, """
                    INSERT OR IGNORE INTO fiscal_periods
                        (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
                    VALUES (@id, @company, @yearId, @number, @name, @start, @end, 'OPEN')
                    """, ("id", Guid.NewGuid().ToString()), ("company", record.CompanyId.ToString()),
                    ("yearId", fiscalYearId), ("number", period.Number),
                    ("name", period.Start.ToString("yyyy-MM", CultureInfo.InvariantCulture)),
                    ("start", period.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    ("end", period.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            }
        }

        private static async Task ExecuteSqliteAsync(SqliteConnection connection, SqliteTransaction transaction,
            string sql, params (string Name, object Value)[] values)
        {
            await using var command = new SqliteCommand(sql, connection, transaction);
            foreach (var (name, value) in values)
                command.Parameters.AddWithValue("@" + name, value);
            await command.ExecuteNonQueryAsync();
        }

        private static object NullIfEmpty(string value)
            => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

        public static string ResolveCreateConnectionString(NewCoReq request, string provider)
        {
            ArgumentNullException.ThrowIfNull(request);
            var selected = SchemaMigrator.NormalizeProvider(provider);

            if (selected == "sqlite")
            {
                if (string.IsNullOrWhiteSpace(request.DbPath))
                    throw new AppError(ErrorCodes.CompanyDatabasePathMissing,
                        "A dedicated SQLite database path is required for this company.");

                try
                {
                    return DatabaseRuntime.PrepareConnectionString(request.DbPath.Trim(), "SQLite")
                        ?? throw new AppError(ErrorCodes.CompanyDatabasePathMissing,
                            "A dedicated SQLite database path is required for this company.");
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    throw new AppError(ErrorCodes.CompanyDatabasePathMissing,
                        "The selected SQLite target is not a valid SQLite database path.", ex);
                }
            }

            string connectionString;
            if (PgConn.HasSettings(request.PgHost, request.PgPort, request.PgDatabase, request.PgUsername))
            {
                connectionString = PgConn.BuildConnectionString(
                    request.PgHost, request.PgPort, request.PgDatabase,
                    request.PgUsername, request.PgPassword);
            }
            else if (!string.IsNullOrWhiteSpace(request.DbPath) &&
                     request.DbPath.Contains('=', StringComparison.Ordinal))
            {
                connectionString = request.DbPath.Trim();
            }
            else
            {
                throw new AppError(ErrorCodes.PostgresSettingsRequired,
                    "PostgreSQL host, database, and user settings are required for this company.");
            }

            try
            {
                return DatabaseRuntime.PrepareConnectionString(connectionString, "PostgreSQL")
                    ?? throw new AppError(ErrorCodes.PostgresSettingsRequired,
                        "PostgreSQL connection settings are required for this company.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                throw new AppError(ErrorCodes.PostgresSettingsRequired,
                    "The selected PostgreSQL company cannot use a SQLite or malformed connection.", ex);
            }
        }

        private static string? ResolveConnectionString()
        {
            try
            {
                return DatabaseRuntime.GetConnectionString();
            }
            catch (Exception exL1641)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL1641, "Company.ResolveConnectionString");
                return null;
            }
        }
    }

}
