// ========================================================================
// FILE: Services/Company.cs
// PROJECT: SHOUTECH ERP — Company registry & creation
// Merged: CoModels + CoLocalStore + CoRegSvc + CoCreateSvc
// Interfaces ICoRegSvc / ICoCreateSvc remain in IServices.cs
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Data;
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
        /// <summary>Explicit IANA company zone; empty derives
        /// from tax country / country at creation.</summary>
        public string TimeZone { get; set; } = string.Empty;
        public bool EnableTaxSystem { get; set; }
        public string Notes { get; set; } = string.Empty;
        public DateTime FiscalYearStart { get; set; }
        public DateTime FiscalYearEnd { get; set; }
        public string CurrencyCode { get; set; } = string.Empty; // chosen at creation; no assumed currency (2.11)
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
        /// <summary>Company IANA time zone (business dates and
        /// display); instants are always stored UTC.</summary>
        public string TimeZone { get; set; } = string.Empty;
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
        // True for companies on the bundled local PostgreSQL: opening
        // the company starts the bundled server first.
        public bool PgBundled { get; set; }
        public string BackupPath { get; set; } = string.Empty;
        public string AltBackupPath { get; set; } = string.Empty;
        public bool AutoBackup { get; set; } = true;
        public string BackupSchedule { get; set; } = "Daily";
        public string BackupTime { get; set; } = "02:00";
        public bool Enabled { get; set; } = true;
        public DateTime CreatedAt { get; set; } = AppClock.UtcNow;
		public DateTime? LastOpenedAt { get; set; }
    }

    public sealed class StoredCoFile
    {
        public List<StoredCoRec> Companies { get; set; } = new();
    }

    /// <summary>Company time-zone resolution: explicit zone first,
    /// then tax country, then country name/code. Empty when none
    /// resolves — the device zone is the documented fallback,
    /// never a hardcoded foreign zone.</summary>
    public static class CoZone
    {
        public static string Resolve(StoredCoRec record) =>
            Resolve(record.TimeZone, record.TaxCountryCode, record.Country);

        public static string Resolve(params string?[] candidates)
        {
            foreach (var candidate in candidates)
            {
                var zone = AppClock.ResolveZone(candidate);
                if (zone is not null)
                    return zone.Id;
            }
            return string.Empty;
        }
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
                await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(target));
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
                    await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(maintenance));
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

            // Owner 2026-12-30: never create an unencrypted local
            // PostgreSQL company, never ask the user to upgrade
            // Windows or accept one. Local bundled server only;
            // a remote server's disk is its operator's proven duty
            // and is not claimed encrypted here.
            var host = builder.Host ?? string.Empty;
            if (host is "localhost" or "127.0.0.1" or "::1"
                && PgDiskProtection.Check(PgBundle.DataDirectory)
                    != PgDiskProtection.Status.Protected)
                throw new AppError(ErrorCodes.PostgresEncryptionRequired,
                    "PostgreSQL cannot be created on this device without " +
                    "proven encryption at rest.");

            builder.Database = "postgres";
            try
            {
                await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(builder.ConnectionString));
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
    /// Consolidates the per-user ShouTech folder into exactly two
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
            // Owner layout 2026-12-30 20:57: ShouTech holds ONLY
            // Data and Backups. Data holds one folder per company
            // named by the company name with <CompanyName>.db
            // inside, plus opaque encrypted container files in the
            // Data root. Everything from the old ERP/{Settings,
            // Database,Backups} tree and older scattered folders
            // moves here without data loss; emptied legacy folders
            // are deleted. Idempotent; a file whose target already
            // exists is never overwritten (legacy copy stays and
            // is reported by its presence, never silently lost).
            var data = Path.Combine(roots.Root, "Data");
            var backups = Path.Combine(roots.Root, "Backups");
            SafeDir.EnsureProtected(data);
            try { Directory.CreateDirectory(backups); }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex, "LayoutMig.Run");
            }
            var erp = Path.Combine(roots.Root, "ERP");

            // Backups keep their tree under the one Backups folder.
            MoveTree(Path.Combine(erp, "Backups"), backups);
            MoveTree(Path.Combine(roots.Root, "Backup"), backups);

            // Designs: legacy visible folders first land in Data,
            // then DesignFolderSvc folds them into dsg.stc and
            // deletes the folders.
            MoveTree(Path.Combine(erp, "Settings", "Designs"),
                Path.Combine(data, "Designs"));
            MoveTree(Path.Combine(erp, "Settings", "dsg"),
                Path.Combine(data, "dsg"));
            DesignFolderSvc.MigrateLegacy(data);

            // Settings/containers flatten into the Data root.
            foreach (var dir in new[]
            {
                Path.Combine(erp, "Settings"),
                Path.Combine(roots.Root, "Settings"),
                Path.Combine(roots.Root, "cfg"),
                Path.Combine(roots.Root, "Security"),
                Path.Combine(roots.Root, "sec"),
                Path.Combine(roots.Root, "Prefs"),
                Path.Combine(erp, "cfg"),
                Path.Combine(erp, "Security"),
            })
                FlattenSettings(dir, data);
            MoveFile(Path.Combine(roots.Root, "userprefs.json"), data);
            MoveFile(Path.Combine(roots.Root, "serwin.json"), data);
            MoveFile(Path.Combine(roots.RoamingShouTech, "pos-settings.json"), data);
            MoveFile(Path.Combine(roots.RoamingShouTech, "barcode-design.cfg"), data);
            MoveFile(Path.Combine(roots.ProgramDataShouTech, "sec", "bkpkey.dat"), data);
            FlattenSettings(Path.Combine(roots.LocalShouTech, "einvoice"), data, "eiv-");

            // Database folder: index/system/containers to Data
            // root; company databases, PostgreSQL and attachments
            // are placed per company below.
            foreach (var dir in new[]
            {
                Path.Combine(erp, "Database"),
                Path.Combine(roots.Root, "Database"),
                Path.Combine(roots.Root, "data"),
            })
                FlattenDatabase(dir, data);
            // Sync queue is one container file in Data root; the
            // retired snapshots tree (raw local files) is deleted,
            // never carried into the new layout.
            foreach (var syncDir in new[]
            {
                Path.Combine(erp, "Database", "sync"),
                Path.Combine(roots.Root, "sync"),
                Path.Combine(data, "sync"),
            })
            {
                MoveFile(Path.Combine(syncDir, "que.stc"), data);
                MoveFile(Path.Combine(syncDir, "queue.json"), data);
                DeleteTree(Path.Combine(syncDir, "snapshots"));
                RemoveEmptyTree(syncDir);
            }

            var companies = ReadIndexForLayout(data, erp);
            PlaceCompanies(roots, data, erp, companies);
            PlacePostgres(roots, data, erp, companies);
            PlaceAttachments(roots, data, erp, companies);
            PlaceUnindexedDatabases(data);
            if (companies.Count > 0)
            {
                try
                {
                    var indexPath = Path.Combine(data, "coms.stci");
                    var tmp = indexPath + ".tmp";
                    File.WriteAllBytes(tmp, CoLocalStore.EncryptIndex(
                        new StoredCoFile { Companies = companies }));
                    File.Move(tmp, indexPath, overwrite: true);
                    foreach (var legacy in new[]
                    {
                        Path.Combine(data, "companies.stci"),
                        Path.Combine(data, "companies.json"),
                    })
                        if (File.Exists(legacy)) File.Delete(legacy);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                        "LayoutMig.WriteIndex");
                }
            }

            RemoveEmptyTree(Path.Combine(roots.Root, "Logs"));
            RemoveEmptyTree(erp);
        }

        private static List<StoredCoRec> ReadIndexForLayout(string data, string erp)
        {
            foreach (var candidate in new[]
            {
                Path.Combine(data, "coms.stci"),
                Path.Combine(erp, "Database", "coms.stci"),
                Path.Combine(data, "companies.stci"),
                Path.Combine(data, "companies.json"),
                Path.Combine(erp, "Database", "companies.json"),
            })
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    return CoLocalStore.ReadIndexFile(candidate)
                        .Companies?.ToList() ?? new List<StoredCoRec>();
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                        "LayoutMig.ReadIndex");
                    return new List<StoredCoRec>();
                }
            }
            return new List<StoredCoRec>();
        }

        private static void PlaceCompanies(
            Roots roots, string data, string erp, List<StoredCoRec> companies)
        {
            var taken = new List<string>();
            foreach (var company in companies)
            {
                var folderName = AppPaths.CompanyFolderName(company.Name, company.Code);
                var dir = AppPaths.CompanyDir(company.Name, company.Code, taken, data);
                taken.Add(Path.GetFileName(dir));
                _ = folderName;
                if (string.Equals(company.DatabaseProvider, "PostgreSQL",
                        StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrWhiteSpace(company.PgDatabase))
                {
                    // PostgreSQL company: its folder still exists
                    // by company name (attachments/cluster home);
                    // DbPath remains the database name.
                    Directory.CreateDirectory(dir);
                    continue;
                }
                var target = Path.Combine(dir, Path.GetFileName(dir) + ".db");
                var source = ResolveExistingDb(company.DbPath, data, erp);
                if (source != null
                    && !string.Equals(Path.GetFullPath(source),
                        Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    if (MoveCompanyDb(source, target))
                    {
                        DbEnc.RelocateKey(source, target);
                        company.DbPath = target;
                    }
                }
                else if (source != null)
                    company.DbPath = target;
                var alt = ResolveExistingDb(company.AltDbPath, data, erp);
                if (alt != null
                    && !string.Equals(Path.GetFullPath(alt),
                        Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                {
                    var altTarget = Path.Combine(dir,
                        Path.GetFileName(dir) + "-alt.db");
                    if (MoveCompanyDb(alt, altTarget))
                    {
                        DbEnc.RelocateKey(alt, altTarget);
                        company.AltDbPath = altTarget;
                    }
                }
            }
        }

        private static string? ResolveExistingDb(string? path, string data, string erp)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var trimmed = path.Trim();
            if (File.Exists(trimmed)) return trimmed;
            var name = Path.GetFileName(trimmed);
            foreach (var candidate in new[]
            {
                Path.Combine(data, name),
                Path.Combine(erp, "Database", name),
                Path.Combine(Path.GetDirectoryName(data) ?? data, "Database", name),
            })
                if (File.Exists(candidate)) return candidate;
            return null;
        }

        internal static bool MoveCompanyDb(string source, string target)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target)) return false;
                SqliteConnection.ClearAllPools();
                File.Move(source, target);
                foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                    if (File.Exists(source + suffix))
                        File.Move(source + suffix, target + suffix, overwrite: true);
                if (File.Exists(source + ".migration.lock"))
                    File.Delete(source + ".migration.lock");
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "LayoutMig.MoveCompanyDb");
                return false;
            }
        }

        private static void PlacePostgres(
            Roots roots, string data, string erp, List<StoredCoRec> companies)
        {
            // Bundled cluster lives inside its company folder:
            // Data\<CompanyName>\pgsql. With several bundled
            // companies the first owns the shared cluster folder.
            var owner = companies.FirstOrDefault(c => c.PgBundled)
                ?? companies.FirstOrDefault(c =>
                    !string.IsNullOrWhiteSpace(c.PgDatabase));
            var target = owner != null
                ? Path.Combine(
                    AppPaths.ExistingCompanyDir(owner.Name, owner.Code, data), "pgsql")
                : Path.Combine(data, "pgsql-data");
            foreach (var source in new[]
            {
                Path.Combine(erp, "Database", "pgsql-data"),
                Path.Combine(Path.GetDirectoryName(data) ?? data, "Database", "pgsql-data"),
                Path.Combine(roots.Root, "data", "pgsql-data"),
                Path.Combine(data, "pgsql-data"),
            })
            {
                if (string.Equals(Path.GetFullPath(source),
                        Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    continue;
                MovePgData(source, target);
            }
        }

        private static void PlaceAttachments(
            Roots roots, string data, string erp, List<StoredCoRec> companies)
        {
            foreach (var root in new[]
            {
                Path.Combine(erp, "Database", "Attachments"),
                Path.Combine(roots.Root, "Database", "Attachments"),
                Path.Combine(roots.LocalShouTech, "Attachments"),
                Path.Combine(data, "Attachments"),
                Path.Combine(erp, "Settings", "ExternalFiles"),
                Path.Combine(data, "ExternalFiles"),
            })
            {
                if (!Directory.Exists(root)) continue;
                var isExternal = Path.GetFileName(root)
                    .Equals("ExternalFiles", StringComparison.OrdinalIgnoreCase);
                foreach (var file in Directory.EnumerateFiles(
                             root, "*", SearchOption.AllDirectories).ToList())
                {
                    if (isExternal)
                    {
                        MoveFile(file, data, "ext-" + Path.GetFileName(file));
                        continue;
                    }
                    var relative = Path.GetRelativePath(root, file);
                    var parts = relative.Split(
                        Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var owner = parts.Length > 1
                        && Guid.TryParse(parts[0], out var guid)
                        ? companies.FirstOrDefault(c => c.CompanyId == guid)
                        : null;
                    if (owner != null)
                        MoveFile(file, Path.Combine(
                            AppPaths.ExistingCompanyDir(owner.Name, owner.Code, data),
                            "att"), Path.GetFileName(file));
                    // Unmatched attachments stay where they are:
                    // user data is never deleted or guessed into
                    // another company (named residual).
                }
                RemoveEmptyTree(root);
            }
        }

        private static void PlaceUnindexedDatabases(string data)
        {
            if (!Directory.Exists(data)) return;
            foreach (var file in Directory.EnumerateFiles(data, "*.db").ToList())
            {
                var name = Path.GetFileName(file);
                if (name.Equals("system.db", StringComparison.OrdinalIgnoreCase))
                    continue;
                var stem = Path.GetFileNameWithoutExtension(file);
                var target = Path.Combine(data, stem, name);
                if (MoveCompanyDb(file, target))
                    DbEnc.RelocateKey(file, target);
            }
        }

        private static void FlattenSettings(string dir, string data, string prefix = "")
        {
            if (!Directory.Exists(dir)) return;
            if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(data),
                    StringComparison.OrdinalIgnoreCase))
                return;
            foreach (var file in Directory.EnumerateFiles(dir).ToList())
                MoveFile(file, data, prefix + Path.GetFileName(file));
            foreach (var sub in Directory.EnumerateDirectories(dir).ToList())
            {
                var name = Path.GetFileName(sub);
                var subPrefix = name.ToLowerInvariant() switch
                {
                    "kys" or "dbkeys" => string.Empty,
                    "msc" or "msg-secrets" => "msc-",
                    "eiv" or "einvoice" => "eiv-",
                    "externalfiles" => "ext-",
                    _ => name + "-",
                };
                foreach (var file in Directory.EnumerateFiles(
                             sub, "*", SearchOption.AllDirectories).ToList())
                    MoveFile(file, data, subPrefix + Path.GetFileName(file));
                RemoveEmptyTree(sub);
            }
            RemoveEmptyTree(dir);
        }

        private static void FlattenDatabase(string dir, string data)
        {
            if (!Directory.Exists(dir)) return;
            if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(data),
                    StringComparison.OrdinalIgnoreCase))
                return;
            foreach (var file in Directory.EnumerateFiles(dir).ToList())
            {
                var name = Path.GetFileName(file);
                // Company .db files are placed per company below;
                // they first land in Data root so ResolveExistingDb
                // finds them even when the index path is stale.
                MoveFile(file, data, name);
            }
            foreach (var sub in Directory.EnumerateDirectories(dir).ToList())
            {
                var name = Path.GetFileName(sub);
                if (name.Equals("pgsql-data", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Attachments", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("sync", StringComparison.OrdinalIgnoreCase))
                    continue; // placed by their own steps
                foreach (var file in Directory.EnumerateFiles(
                             sub, "*", SearchOption.AllDirectories).ToList())
                    MoveFile(file, data, name + "-" + Path.GetFileName(file));
                RemoveEmptyTree(sub);
            }
            RemoveEmptyTree(dir);
        }

        private static void DeleteTree(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "LayoutMig.DeleteTree");
            }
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
            Path.Combine(AppPaths.Root, "ERP", "Database", "pgsql-data");

        /// <summary>Bundled cluster lives inside its company
        /// folder: Data/CompanyName/pgsql (owner layout
        /// 2026-12-30). LayoutMig moves a legacy cluster there;
        /// an initialized legacy cluster that could not move
        /// keeps opening from its old folder, never orphaned.</summary>
        public static string DataDirectory
        {
            get
            {
                try
                {
                    if (File.Exists(AppPaths.CompaniesIndex))
                    {
                        var companies = CoLocalStore
                            .ReadIndexFile(AppPaths.CompaniesIndex).Companies;
                        var owner = companies.FirstOrDefault(c => c.PgBundled)
                            ?? companies.FirstOrDefault(c =>
                                !string.IsNullOrWhiteSpace(c.PgDatabase));
                        if (owner != null)
                            return Path.Combine(
                                AppPaths.ExistingCompanyDir(owner.Name, owner.Code),
                                "pgsql");
                    }
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                        "PgBundle.DataDirectory");
                }
                if (File.Exists(Path.Combine(LegacyDataDirectory, "PG_VERSION"))
                    && !File.Exists(Path.Combine(
                        AppPaths.Data, "pgsql-data", "PG_VERSION")))
                    return LegacyDataDirectory;
                return Path.Combine(AppPaths.Data, "pgsql-data");
            }
        }

        /// <summary>DPAPI-protected vendor password blob (employees only).</summary>
        public static string VendorPasswordPath =>
            Path.Combine(AppPaths.Settings, "pgp.stc");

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
                    var legacy = File.Exists(Path.Combine(
                            AppPaths.Settings, "pgsql-vendor.pwd"))
                        ? Path.Combine(AppPaths.Settings, "pgsql-vendor.pwd")
                        : Path.Combine(AppPaths.Root, "Security", "pgsql-vendor.pwd");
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
            SecSt.DeleteLegacy(Path.Combine(AppPaths.Settings, "pgsql-vendor.pwd"));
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
                await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(cs));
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
            var pwFile = Path.Combine(AppPaths.Data, $"pg-{Guid.NewGuid():N}.tmp");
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
                : LegacyStorePath;

        // Pre-encryption plaintext index locations. Read once,
        // then rewritten encrypted and deleted: the company
        // index (names, paths, admin hashes) must not sit on
        // disk readable by anyone (owner 2026-12-30).
        private static string LegacyStorePath => new[]
            {
                Path.Combine(AppPaths.Data, "companies.stci"),
                Path.Combine(AppPaths.Root, "ERP", "Database", "coms.stci"),
                Path.Combine(AppPaths.Data, "companies.json"),
                Path.Combine(AppPaths.Root, "ERP", "Database", "companies.json"),
                Path.Combine(AppPaths.Root, "data", "companies.json"),
            }.FirstOrDefault(File.Exists)
            ?? Path.Combine(AppPaths.Root, "data", "companies.json");

        public static StoredCoFile ReadIndexFile(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var json = bytes.Length >= 4
                && BitConverter.ToUInt32(bytes, 0) == XptCry.Magic
                ? XptCry.Decrypt(bytes, XptCry.KindCompanyIndex)
                : bytes;
            return JsonSerializer.Deserialize<StoredCoFile>(json, JsonDefs.AppSetngRead)
                ?? new StoredCoFile();
        }

        public static byte[] EncryptIndex(StoredCoFile file)
            => XptCry.Encrypt(
                JsonSerializer.SerializeToUtf8Bytes(file, JsonDefs.Indented),
                XptCry.KindCompanyIndex);

        private static void WriteIndex(StoredCoFile file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var temp = StorePath + ".tmp";
            File.WriteAllBytes(temp, EncryptIndex(file));
            File.Move(temp, StorePath, overwrite: true);
            foreach (var legacy in new[]
            {
                Path.Combine(AppPaths.Data, "companies.stci"),
                Path.Combine(AppPaths.Data, "companies.json"),
                Path.Combine(AppPaths.Root, "data", "companies.json")
            })
                if (File.Exists(legacy)) File.Delete(legacy);
        }

        /// <summary>Data/&lt;CompanyName&gt; folder for a company id,
        /// resolved from the encrypted index; null when unknown.</summary>
        public static string? CompanyFolderFor(Guid companyId)
        {
            try
            {
                if (!File.Exists(AppPaths.CompaniesIndex)) return null;
                var record = ReadIndexFile(AppPaths.CompaniesIndex)
                    .Companies.FirstOrDefault(c => c.CompanyId == companyId);
                return record is null ? null
                    : AppPaths.ExistingCompanyDir(record.Name, record.Code);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "Company.CompanyFolderFor");
                return null;
            }
        }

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

                var file = ReadIndexFile(storePath);
                if (!string.Equals(storePath, StorePath, StringComparison.OrdinalIgnoreCase))
                    WriteIndex(file);
                return file.Companies?.ToList() ?? new List<StoredCoRec>();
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
                    file = ReadIndexFile(existingPath);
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

            WriteIndex(file);
            await Task.CompletedTask;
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

			company.LastOpenedAt = AppClock.UtcNow;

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
            if (LoginLockout.IsLocked(state, AppClock.UtcNow))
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
            var next = LoginLockout.RegisterFailure(state, AppClock.UtcNow, maxAttempts, lockoutMinutes);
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
            WriteGate.EnsureWrite();
            if (string.IsNullOrWhiteSpace(companyCode))
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var file = new StoredCoFile();
            var existingPath = ExistingStorePath;
            if (File.Exists(existingPath))
            {
                try
                {
                    file = ReadIndexFile(existingPath);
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

            WriteIndex(file);
            await Task.CompletedTask;
        }


        /// <summary>
        /// Complete company deletion (owner 2026-12-17): removes the
        /// company-list entry entirely (no tombstone), its
        /// company-scoped preference files, its backups folder and
        /// its attachments folder from the app data root. The
        /// database file itself is retained for safety against
        /// mistaken deletion. Other companies and shared settings
        /// are never touched. Returns the paths that could not be
        /// deleted (empty on full success); failures are reported,
        /// never silent.
        /// </summary>
        public static async Task<List<string>> DeleteCompletelyAsync(
            string companyCode, string? rootOverride = null)
        {
            WriteGate.EnsureWrite();
            var failures = new List<string>();
            if (string.IsNullOrWhiteSpace(companyCode))
                return failures;
            var root = rootOverride ?? AppPaths.Root;
            var code = companyCode.Trim();

            var all = await LoadAllAsync();
            var rec = all.FirstOrDefault(c =>
                string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase));
            var remaining = all.Where(c =>
                !string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)).ToList();
            try { await ReplaceIndexAsync(remaining); }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex,
                    "Company.DeleteCompletelyAsync.Index");
                failures.Add(AppPaths.CompaniesIndex);
            }

            void DeleteTree(string path)
            {
                try
                {
                    if (Directory.Exists(path))
                        Directory.Delete(path, recursive: true);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                        "Company.DeleteCompletelyAsync");
                    failures.Add(path);
                }
            }

            // Company-scoped window/user preferences: {code}_{user}.prefs.json
            try
            {
                var settings = Path.Combine(root, "Settings");
                if (Directory.Exists(settings))
                {
                    foreach (var file in Directory.EnumerateFiles(
                        settings, code + "_*.prefs.json"))
                    {
                        try { File.Delete(file); }
                        catch (Exception ex)
                        {
                            AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                                "Company.DeleteCompletelyAsync.Prefs");
                            failures.Add(file);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "Company.DeleteCompletelyAsync.Prefs");
                failures.Add(Path.Combine(root, "Settings"));
            }

            DeleteTree(Path.Combine(root, "Backups", code));
            if (rec is not null && rec.CompanyId != Guid.Empty)
                DeleteTree(Path.Combine(root, "Database", "Attachments",
                    rec.CompanyId.ToString("N")));
            return failures;
        }

        public static async Task RestoreInIndexAsync(string companyCode)
        {
            WriteGate.EnsureWrite();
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
            WriteIndex(file);
            await Task.CompletedTask;
        }

    }

    // ========== CoRegSvc.cs ==========
/// <summary>
    /// Company registry: database + encrypted local index (coms.stci).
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
            // Index first (Man live 2026-12-31: minutes of waiting
            // at startup and on every main-window activation): the
            // encrypted local index is the registry of companies on
            // this device, so an enabled entry answers the question
            // without opening any company database. Only an empty
            // index falls through to the database merge, which is
            // the recovery path for a lost index.
            var local = await CoLocalStore.LoadAsync();
            if (local.Any(c => c.Enabled))
                return true;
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

            var knownPaths = new HashSet<string>(
                byCode.Values
                    .Select(c => c.DbPath)
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Select(path => Path.GetFullPath(path!)),
                StringComparer.OrdinalIgnoreCase);
            foreach (var retained in await ScanRetainedDatabasesAsync(knownPaths))
            {
                if (byCode.TryGetValue(retained.Code, out var existing))
                {
                    if (!existing.Enabled)
                    {
                        existing.Enabled = true;
                        existing.Name = retained.Name;
                        existing.NameEn = retained.NameEn;
                        if (string.IsNullOrWhiteSpace(existing.DbPath))
                            existing.DbPath = retained.DbPath;
                        if (string.IsNullOrWhiteSpace(existing.AdminUsername))
                            existing.AdminUsername = retained.AdminUsername;
                    }
                }
                else
                {
                    byCode[retained.Code] = retained;
                }
            }

            var list = byCode.Values.OrderBy(c => c.Code).ToList();
            await CoLocalStore.ReplaceIndexAsync(list);
            return list.Count;
        }


        /// <summary>
        /// Silent safety recovery (owner 2026-12-17): complete
        /// deletion keeps the database file; pressing فهرسة
        /// (RebuildCompanyIndexAsync) rescans retained database
        /// files under the app data Database folder and
        /// re-registers their companies (name/code/admin intact
        /// from the database, soft-delete cleared) so they return
        /// to the company-selection list openable.
        /// </summary>
        private static async Task<List<StoredCoRec>> ScanRetainedDatabasesAsync(
            HashSet<string>? knownPaths = null)
        {
            var found = new List<StoredCoRec>();
            try
            {
                if (!Directory.Exists(AppPaths.Data))
                    return found;
                foreach (var file in Directory.EnumerateFiles(
                    AppPaths.Data, "*.db", SearchOption.AllDirectories)
                    .Where(f => !Path.GetFileName(f).Equals(
                        "system.db", StringComparison.OrdinalIgnoreCase))
                    // Already-registered company databases are not
                    // "retained": opening and writing revive flags
                    // into them on every index rebuild raced the
                    // company-open migration/login for the schema
                    // lock (Man live 2026-12-31). Only unknown files
                    // are probed.
                    .Where(f => knownPaths is null
                        || !knownPaths.Contains(Path.GetFullPath(f))))
                {
                    try
                    {
                        var cs = new SqliteConnectionStringBuilder
                        {
                            DataSource = file,
                            Mode = SqliteOpenMode.ReadWrite,
                            // A locked/foreign file must not stall
                            // indexing for the 30 s default per file.
                            DefaultTimeout = 5,
                            Cache = SqliteCacheMode.Private
                        }.ToString();
                        // Normalize carries the encryption key:
                        // retained company files are encrypted.
                        await using var connection = new SqliteConnection(
                            DatabaseRuntime.NormalizeSqliteConnectionString(cs));
                        await connection.OpenAsync().ConfigureAwait(false);
                        // Retained files may predate the current
                        // companies columns (Man log 2026-12-25:
                        // CO-3006 no such column company_name_ar).
                        // Adapt to the columns actually present and
                        // skip foreign/ancient files quietly.
                        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        await using (var pragma = new SqliteCommand(
                            "PRAGMA table_info(companies)", connection))
                        await using (var pr = await pragma.ExecuteReaderAsync().ConfigureAwait(false))
                            while (await pr.ReadAsync().ConfigureAwait(false))
                                cols.Add(pr["name"]?.ToString() ?? string.Empty);
                        string? Pick(params string[] names) =>
                            names.FirstOrDefault(n => cols.Contains(n));
                        var codeCol = Pick("company_code", "code");
                        if (codeCol is null)
                        {
                            AppHost.Logging.LogWarning("CoRegSvc",
                                $"Retained database skipped (no companies code column): {Path.GetFileName(file)}");
                            continue;
                        }
                        var nameCol = Pick("company_name_ar", "name_ar", "company_name", "name");
                        var nameEnCol = Pick("company_name_en", "name_en", "company_name", "name");
                        string Expr(string? col) => col is null ? "''" : $"\"{col}\"";
                        await using var cmd = new SqliteCommand($"""
                            SELECT "{codeCol}" AS code, {Expr(nameCol)} AS name, {Expr(nameEnCol)} AS name_en
                            FROM companies ORDER BY "{codeCol}"
                            """, connection);
                        var rows = new List<(string Code, string Name, string NameEn)>();
                        await using (var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync().ConfigureAwait(false))
                                rows.Add((
                                    reader["code"]?.ToString() ?? string.Empty,
                                    reader["name"]?.ToString() ?? string.Empty,
                                    reader["name_en"]?.ToString() ?? string.Empty));
                        }
                        foreach (var row in rows)
                        {
                            if (string.IsNullOrWhiteSpace(row.Code))
                                continue;
                            string admin = string.Empty;
                            try
                            {
                                await using var userCmd = new SqliteCommand("""
                                    SELECT username FROM users
                                    WHERE COALESCE(is_deleted,0)=0 AND COALESCE(is_active,1)=1
                                    ORDER BY CASE WHEN LOWER(username)='admin' THEN 0 ELSE 1 END, username
                                    LIMIT 1
                                    """, connection);
                                admin = (await userCmd.ExecuteScalarAsync())?.ToString() ?? string.Empty;
                            }
                            catch (Exception exUser)
                            {
                                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exUser,
                                    "Company.ScanRetainedDatabasesAsync.Users");
                            }
                            var reviveSets = new List<string>();
                            if (cols.Contains("is_deleted")) reviveSets.Add("is_deleted=0");
                            if (cols.Contains("is_active")) reviveSets.Add("is_active=1");
                            if (reviveSets.Count > 0)
                            {
                                await using var revive = new SqliteCommand(
                                    $"UPDATE companies SET {string.Join(",", reviveSets)} WHERE \"{codeCol}\"=@code",
                                    connection);
                                revive.Parameters.AddWithValue("@code", row.Code);
                                await revive.ExecuteNonQueryAsync().ConfigureAwait(false);
                            }
                            found.Add(new StoredCoRec
                            {
                                Code = row.Code,
                                Name = row.Name,
                                NameEn = row.NameEn,
                                Enabled = true,
                                DbPath = file,
                                DatabaseProvider = "SQLite",
                                AdminUsername = admin
                            });
                        }
                    }
                    catch (Exception exFile)
                    {
                        AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exFile,
                            "Company.ScanRetainedDatabasesAsync");
                    }
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex,
                    "Company.ScanRetainedDatabasesAsync");
            }
            return found;
        }

        /// <summary>
        /// Soft-delete in database (is_deleted) then remove from local index.
        /// </summary>
        public static async Task<bool> DeleteCompanyFullyAsync(string companyCode)
        {
            WriteGate.EnsureWrite();
            if (string.IsNullOrWhiteSpace(companyCode))
                return false;

            var deletedInDb = await TrySoftDeleteInDatabaseAsync(companyCode);
            var failures = await CoLocalStore.DeleteCompletelyAsync(companyCode);
            return deletedInDb && failures.Count == 0;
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
                    await SqliteSchemaBootstrapper.EnsureDatabaseAsync(connectionString);
                    await using var connection = new SqliteConnection(connectionString);
                    await connection.OpenAsync();
                    await using var cmd = new SqliteCommand(
                        "UPDATE companies SET is_deleted=1, is_active=0 WHERE company_code=@code",
                        connection);
                    cmd.Parameters.AddWithValue("@code", companyCode);
                    return await cmd.ExecuteNonQueryAsync() > 0;
                }

                if (DatabaseRuntime.IsPostgreSql(provider))
                {
                    await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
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
                        await SqliteSchemaBootstrapper.EnsureDatabaseAsync(connectionString);
                        await using var connection = new SqliteConnection(connectionString);
                        await connection.OpenAsync();
                        await using var command = new SqliteCommand("""
                            SELECT company_code, company_name_ar, company_name_en
                            FROM companies
                            WHERE is_deleted=1
                            ORDER BY company_name_ar
                            """, connection);
                        await using var reader = await command.ExecuteReaderAsync();
                        while (await reader.ReadAsync())
                        {
                            var code = reader["company_code"]?.ToString() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(code)) continue;
                            merged[code] = new CompanyInfo
                            {
                                Code = code,
                                Name = reader["company_name_ar"]?.ToString() ?? string.Empty,
                                NameEn = reader["company_name_en"]?.ToString() ?? string.Empty,
                                Enabled = false,
                                IsDefault = false
                            };
                        }
                    }
                    else if (DatabaseRuntime.IsPostgreSql(provider))
                    {
                        await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
                        await connection.OpenAsync();
                        await using var command = new NpgsqlCommand("""
                            SELECT company_code, company_name_ar, company_name_en
                            FROM public.companies
                            WHERE COALESCE(is_deleted, FALSE) = TRUE
                            ORDER BY company_name_ar;
                            """, connection);
                        await using var reader = await command.ExecuteReaderAsync();
                        while (await reader.ReadAsync())
                        {
                            var code = reader["company_code"]?.ToString() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(code)) continue;
                            merged[code] = new CompanyInfo
                            {
                                Code = code,
                                Name = reader["company_name_ar"]?.ToString() ?? string.Empty,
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
            WriteGate.EnsureWrite();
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
                    await SqliteSchemaBootstrapper.EnsureDatabaseAsync(connectionString);
                    await using var connection = new SqliteConnection(connectionString);
                    await connection.OpenAsync();
                    await using var cmd = new SqliteCommand(
                        "UPDATE companies SET is_deleted=0, is_active=1 WHERE company_code=@code AND is_deleted=1",
                        connection);
                    cmd.Parameters.AddWithValue("@code", companyCode);
                    return await cmd.ExecuteNonQueryAsync() > 0;
                }

                if (DatabaseRuntime.IsPostgreSql(provider))
                {
                    await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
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
            WriteGate.EnsureWrite();
            if (profile == null || string.IsNullOrWhiteSpace(profile.Code))
                return false;

            // Load the authoritative local company record before any write.
            // Changing the provider is a data migration and must go through
            // StDbConv; editing a profile must never redirect this company to
            // another engine or silently point it at the active company.
            var existingList = await CoLocalStore.LoadAllAsync().ConfigureAwait(false);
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

            // Owner layout: folder and data file carry the company
            // name, so a rename moves both (key container follows).
            if (existing != null
                && !string.Equals(existing.Name, profile.Name,
                    StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(existing.DbPath)
                && File.Exists(existing.DbPath)
                && SafeDir.IsUnderAppRoot(existing.DbPath))
            {
                var taken = existingList
                    .Where(c => !string.Equals(c.Code, profile.Code,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(c => AppPaths.CompanyFolderName(c.Name, c.Code));
                var target = AppPaths.CompanyDbPath(
                    profile.Name, profile.Code, taken);
                if (!string.Equals(Path.GetFullPath(existing.DbPath),
                        Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)
                    && LayoutMig.MoveCompanyDb(existing.DbPath, target))
                {
                    DbEnc.RelocateKey(existing.DbPath, target);
                    profile.DbPath = target;
                    var oldDir = Path.GetDirectoryName(existing.DbPath);
                    if (oldDir != null
                        && Directory.Exists(oldDir)
                        && !Directory.EnumerateFileSystemEntries(oldDir).Any())
                        Directory.Delete(oldDir);
                }
            }

            AppHost.Logging.LogInfo("CoRegSvc",
                $"CompanyEditSave stage=database-start company={profile.Code}");
            var dbOk = await TryUpdateInDatabaseAsync(profile).ConfigureAwait(false);
            AppHost.Logging.LogInfo("CoRegSvc",
                $"CompanyEditSave stage=database-done company={profile.Code} dbOk={dbOk}");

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
                existing.PgBundled = profile.PgBundled;
                existing.BackupPath = profile.BackupPath;
                existing.AltBackupPath = profile.AltBackupPath;
                existing.AutoBackup = profile.AutoBackup;
                existing.BackupSchedule = profile.BackupSchedule;
                existing.BackupTime = profile.BackupTime;
                await CoLocalStore.SaveCompanyAsync(existing).ConfigureAwait(false);
            }
            else
            {
                profile.Enabled = true;
                await CoLocalStore.SaveCompanyAsync(profile).ConfigureAwait(false);
            }

            AppHost.Logging.LogInfo("CoRegSvc",
                $"CompanyEditSave stage=local-index-done company={profile.Code}");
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
                    await SqliteSchemaBootstrapper.EnsureDatabaseAsync(connectionString).ConfigureAwait(false);
                    await using var connection = new SqliteConnection(connectionString);
                    await connection.OpenAsync().ConfigureAwait(false);
                    await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync().ConfigureAwait(false);
                    try
                    {
                        var saved = await UpdateCompanySqliteAsync(connection, transaction, profile).ConfigureAwait(false);
                        if (saved)
                            await UpsertFiscalYearSqliteAsync(connection, transaction, profile).ConfigureAwait(false);
                        await transaction.CommitAsync().ConfigureAwait(false);
                        return saved;
                    }
                    catch
                    {
                        await transaction.RollbackAsync().ConfigureAwait(false);
                        throw;
                    }
                }

                if (provider == "postgresql")
                {
                    await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
                    await connection.OpenAsync().ConfigureAwait(false);
                    await using var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);
                    try
                    {
                        var saved = await UpdateCompanyPostgreSqlAsync(connection, transaction, profile).ConfigureAwait(false);
                        if (saved)
                            await UpsertFiscalYearPostgreSqlAsync(connection, transaction, profile).ConfigureAwait(false);
                        await transaction.CommitAsync().ConfigureAwait(false);
                        return saved;
                    }
                    catch
                    {
                        await transaction.RollbackAsync().ConfigureAwait(false);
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
                    company_name_ar = @nameAr,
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
                    coa_template_code = @coa,
                    time_zone = @tz
                WHERE company_code = @code AND is_deleted = 0
                """, connection, transaction);
            BindCompanyProfileSqlite(cmd, profile);
            if (await cmd.ExecuteNonQueryAsync() > 0)
                return true;

            await using var insert = new SqliteCommand("""
                INSERT INTO companies
                    (company_id, company_code, company_name_ar, company_name_en,
                     email, phone, mobile, address_line1, address_line2, city, country,
                     commercial_registration, tax_number, website, notes,
                     currency_code, language_code, decimal_places, calendar_type,
                     number_grouping, coa_template_code, time_zone)
                VALUES
                    (@id, @code, @nameAr, @nameEn, @email, @phone, @mobile,
                     @address, @address2, @city, @country, @license, @tax, @website,
                     @notes, @currency, @language, @decimals, @calendar, @grouping, @coa, @tz)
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
            cmd.Parameters.AddWithValue("@tz", CoZone.Resolve(profile));
            cmd.Parameters.AddWithValue("@code", profile.Code);
        }

        private static async Task<bool> UpdateCompanyPostgreSqlAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction, StoredCoRec profile)
        {
            await using var cmd = new NpgsqlCommand("""
                UPDATE public.companies SET
                    company_name_ar = @nameAr,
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
                    coa_template_code = @coa,
                    time_zone = @tz
                WHERE company_code = @code AND COALESCE(is_deleted, FALSE) = FALSE
                """, connection, transaction);
            BindCompanyProfilePostgreSql(cmd, profile);
            if (await cmd.ExecuteNonQueryAsync() > 0)
                return true;

            await using var insert = new NpgsqlCommand("""
                INSERT INTO public.companies
                    (company_id, company_code, company_name_ar, company_name_en,
                     email, phone, mobile, address_line1, address_line2, city, country,
                     commercial_registration, tax_number, website, notes,
                     currency_code, language_code, decimal_places, calendar_type,
                     number_grouping, coa_template_code, time_zone)
                VALUES
                    (@id, @code, @nameAr, @nameEn, @email, @phone, @mobile,
                     @address, @address2, @city, @country, @license, @tax, @website,
                     @notes, @currency, @language, @decimals, @calendar, @grouping, @coa, @tz)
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
            cmd.Parameters.AddWithValue("tz", CoZone.Resolve(profile));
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
                return connectionString;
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
                await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand("""
                    SELECT company_code, company_name_ar, company_name_en
                    FROM public.companies
                    WHERE COALESCE(is_deleted, FALSE) = FALSE AND COALESCE(is_active, TRUE) = TRUE
                    ORDER BY company_name_ar;
                    """, connection);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var code = reader["company_code"]?.ToString() ?? string.Empty;
                    result.Add(new CompanyInfo
                    {
                        Code = code,
                        Name = reader["company_name_ar"]?.ToString() ?? string.Empty,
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
                // Read path: schema is ensured at company open.
                // Re-ensuring here raced migrations/seeding and
                // surfaced "database schema is locked" (2026-12-25).
                await using var connection = new SqliteConnection(connectionString);
                await connection.OpenAsync();
                await using var command = new SqliteCommand("""
                    SELECT company_code, company_name_ar, company_name_en
                    FROM companies WHERE is_deleted=0 AND is_active=1
                    ORDER BY company_name_ar
                    """, connection);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var code = reader["company_code"]?.ToString() ?? string.Empty;
                    result.Add(new CompanyInfo
                    {
                        Code = code,
                        Name = reader["company_name_ar"]?.ToString() ?? string.Empty,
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
        /// <summary>Owner layout: a managed SQLite company lives
        /// at Data/&lt;CompanyName&gt;/&lt;CompanyName&gt;.db. An
        /// explicit path outside the app root (tests, deliberate
        /// custom location) is honored as given.</summary>
        private static string ManagedDbPath(NewCoReq request, string code)
        {
            var requested = (request.DbPath ?? string.Empty).Trim();
            var managed = requested.Length == 0
                || SafeDir.IsUnderAppRoot(requested)
                || System.Text.RegularExpressions.Regex.IsMatch(
                    Path.GetFileName(requested), @"^ShouTech\d+\.db$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!managed) return requested;
            var taken = new List<string>();
            try
            {
                if (File.Exists(AppPaths.CompaniesIndex))
                    taken = CoLocalStore.ReadIndexFile(AppPaths.CompaniesIndex)
                        .Companies.Select(c =>
                            AppPaths.CompanyFolderName(c.Name, c.Code)).ToList();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "Company.ManagedDbPath");
            }
            return AppPaths.CompanyDbPath(request.CompanyNameAr, code, taken);
        }


        private static HashSet<string> RegisteredDbPaths()
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(AppPaths.CompaniesIndex))
                    foreach (var c in CoLocalStore.ReadIndexFile(AppPaths.CompaniesIndex).Companies)
                        if (!string.IsNullOrWhiteSpace(c.DbPath))
                            paths.Add(Path.GetFullPath(c.DbPath.Trim()));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "Company.RegisteredDbPaths");
            }
            return paths;
        }

        /// <summary>Removes a partial, never-registered managed
        /// company database (failed creation attempt) so retrying
        /// the same creation starts clean instead of colliding
        /// with its own leftover. A registered company's file is
        /// never touched. The encryption key stays: a retry at
        /// the same path reuses it.</summary>
        internal static void CleanupPartialManagedDb(string? dbPath)
        {
            if (string.IsNullOrWhiteSpace(dbPath)) return;
            var full = Path.GetFullPath(dbPath.Trim());
            if (!SafeDir.IsUnderAppRoot(full)) return;
            if (RegisteredDbPaths().Contains(full)) return;
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal", ".migration.lock" })
            {
                try { if (File.Exists(full + suffix)) File.Delete(full + suffix); }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                        "Company.CleanupPartialManagedDb");
                }
            }
            try
            {
                var dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)
                    && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, ex,
                    "Company.CleanupPartialManagedDb");
            }
        }

        /// <summary>Retry-after-failure: an earlier failed attempt
        /// (e.g. migration manifest refusal) can leave an
        /// unregistered folder/file at the managed target. When it
        /// holds no company, or the very company being created
        /// again (same code and name), it is a partial leftover and
        /// is removed. A different unregistered company found
        /// there is preserved: creation takes the suffixed folder.</summary>
        private static string PrepareManagedTarget(NewCoReq request, string code)
        {
            var target = ManagedDbPath(request, code);
            if (!File.Exists(target) || RegisteredDbPaths().Contains(Path.GetFullPath(target)))
                return target;
            string? existingCode = null, existingName = null;
            var readable = false;
            try
            {
                var cs = DatabaseRuntime.NormalizeSqliteConnectionString(target);
                using var connection = new SqliteConnection(cs);
                connection.Open();
                using var check = connection.CreateCommand();
                check.CommandText =
                    "SELECT COUNT(1) FROM sqlite_master WHERE type='table' AND name='companies'";
                if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                {
                    using var read = connection.CreateCommand();
                    read.CommandText =
                        "SELECT company_code, company_name_ar FROM companies LIMIT 1";
                    using var reader = read.ExecuteReader();
                    if (reader.Read())
                    {
                        existingCode = reader.IsDBNull(0) ? null : reader.GetString(0);
                        existingName = reader.IsDBNull(1) ? null : reader.GetString(1);
                    }
                }
                readable = true;
            }
            catch (Exception ex)
            {
                AppHost.Logging.LogWarning("CoCreateSvc",
                    $"Code=APP-3016; Operation=InspectLeftoverCompanyDb; Detail={ex.Message}");
            }
            var sameCompany = existingCode is not null
                && string.Equals(existingCode.Trim(), code, StringComparison.OrdinalIgnoreCase)
                && string.Equals((existingName ?? string.Empty).Trim(),
                    request.CompanyNameAr.Trim(), StringComparison.OrdinalIgnoreCase);
            if (!readable || existingCode is null || sameCompany)
            {
                AppHost.Logging.LogWarning("CoCreateSvc",
                    "Code=APP-3017; Operation=RemovePartialCompanyDb; " +
                    $"Detail=unregistered leftover at managed target removed before retry");
                CleanupPartialManagedDb(target);
                return target;
            }
            var taken = new List<string> { AppPaths.CompanyFolderName(request.CompanyNameAr, code) };
            return AppPaths.CompanyDbPath(request.CompanyNameAr, code, taken);
        }

        public async Task<CoCreateResult> CreateAsync(
            NewCoReq request, IProgress<string>? progress = null)
        {
            var stageWatch = System.Diagnostics.Stopwatch.StartNew();
            void Stage(string stage)
            {
                AppHost.Logging.LogInfo(
                    "CoCreateSvc",
                    $"CreateCompany stage={stage} elapsedMs={stageWatch.ElapsedMilliseconds}");
                progress?.Report(stage);
            }
            Stage("prepare");
            WriteGate.EnsureWrite();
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

            // Encrypted from the first moment (owner 2026-12-30):
            // pin the managed Data/<Company>/<Company>.db path
            // before ANY connection is opened, so migrations, the
            // registry record and seeding all touch one file and
            // its key exists before the file is created. Selection
            // later needs no rekey step.
            string? managedTarget = null;
            if (provider == "sqlite")
            {
                request.DbPath = PrepareManagedTarget(request, code);
                managedTarget = request.DbPath;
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
                        // Key first: the very first connection
                        // (NormalizeSqliteConnectionString carries
                        // the password) creates the file encrypted;
                        // no plaintext phase, no rekey at selection.
                        DbEnc.EnsureEncrypted(ds);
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
                    var code3015 = (exL1128 as AppError)?.Code
                        ?? ErrorCodes.CompanyCreationFailed;
                    AppHost.Errors.Report(code3015, exL1128, "Company.CreateAsync");
                    CleanupPartialManagedDb(managedTarget);
                    return new CoCreateResult
                    {
                        Success = false,
                        Message = exL1128.Message,
                        ErrorCode = code3015,
                        CompanyCode = string.Empty,
                        SavedToDatabase = false,
                        SavedLocally = false
                    };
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

            Stage("database");
            var migration = await SchemaMigrator.ApplyAllAsync(provider, migrateCs);
            if (!migration.Success)
            {
                AppHost.Logging.LogError(
                    "CoCreateSvc",
                    $"Code=APP-3010; Operation=ApplySchemaMigrations; Provider={provider}; " +
                    $"FailedMigration={migration.FailedMigrationId}; Detail={migration.Message}",
                    new InvalidOperationException(migration.Message));

                CleanupPartialManagedDb(managedTarget);
                return new CoCreateResult
                {
                    Success = false,
                    Message = migration.Message,
                    ErrorCode = migration.ErrorCode ?? ErrorCodes.CompanyCreationFailed,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            AppHost.Logging.LogInfo(
                "CoCreateSvc",
                $"Code=APP-3011; Operation=ApplySchemaMigrations; Provider={provider}; {migration.Message}");

            // Proof at creation, not at selection: a managed SQLite
            // company must already be encrypted here. A plaintext
            // header means some path bypassed the key — fail loudly
            // instead of registering a company that rekeys (and can
            // lock-fail) when first selected.
            if (provider == "sqlite")
            {
                var createdDs = DatabaseRuntime.GetSqliteDataSource(
                    DatabaseRuntime.NormalizeSqliteConnectionString(migrateCs));
                if (!string.IsNullOrWhiteSpace(createdDs) && createdDs != ":memory:"
                    && SafeDir.IsUnderAppRoot(createdDs)
                    && DbEnc.IsPlaintextDatabase(createdDs))
                {
                    AppHost.Logging.LogError("CoCreateSvc",
                        "Code=APP-3014; Operation=VerifyEncryptedAtCreation; " +
                        "Detail=new company database still has a plaintext header",
                        new InvalidOperationException(
                            "New company database was created unencrypted."));
                    CleanupPartialManagedDb(managedTarget);
                    return new CoCreateResult
                    {
                        Success = false,
                        Message = "The new company database could not be created encrypted. The company was not registered.",
                        ErrorCode = ErrorCodes.CompanyOpenFailed,
                        CompanyCode = string.Empty,
                        SavedToDatabase = false,
                        SavedLocally = false
                    };
                }
            }

            string pgProtected;
            try
            {
                pgProtected = provider == "postgresql"
                    ? PgConn.ProtectPassword(request.PgPassword)
                    : string.Empty;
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
                TimeZone = CoZone.Resolve(request.TimeZone,
                    request.TaxCountryCode, request.Country),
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
                    : ManagedDbPath(request, code),
                PgHost = provider == "postgresql" ? request.PgHost.Trim() : string.Empty,
                PgPort = provider == "postgresql" ? request.PgPort : 5432,
                PgDatabase = provider == "postgresql" ? request.PgDatabase.Trim() : string.Empty,
                PgUsername = provider == "postgresql" ? request.PgUsername.Trim() : string.Empty,
                PgPasswordProtected = pgProtected,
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
                CleanupPartialManagedDb(managedTarget);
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

            bool savedToDb;
            try
            {
                Stage("seed");
                savedToDb = await TrySaveToDatabaseAsync(record, request, template);
            }
            catch (Exception saveEx)
            {
                // Seeding failure must surface its real cause under
                // a numbered localized code (CO-3015), never escape
                // as a generic unexpected error; the partial
                // unregistered database is removed for a clean retry.
                var saveCode = (saveEx as AppError)?.Code
                    ?? ErrorCodes.CompanyCreationFailed;
                AppHost.Errors.Report(saveCode, saveEx, "Company.CreateAsync.SaveToDatabase");
                CleanupPartialManagedDb(managedTarget);
                return new CoCreateResult
                {
                    Success = false,
                    Message = saveEx.Message,
                    ErrorCode = saveCode,
                    CompanyCode = string.Empty,
                    SavedToDatabase = false,
                    SavedLocally = false
                };
            }

            // A local registry entry without its selected provider database is
            // not a company. Refuse registration instead of leaving a ghost
            // company that appears selectable but has no authoritative store.
            if (!savedToDb)
            {
                CleanupPartialManagedDb(managedTarget);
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
                Stage("register");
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

			// Central normalization carries the encryption key;
			// a raw string here opened the encrypted file without
			// its password (and could create a plaintext file).
			var cs = DatabaseRuntime.NormalizeSqliteConnectionString(dbPath);

			await SqliteSchemaBootstrapper.EnsureDatabaseAsync(cs);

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
					   warehouse_name_ar, warehouse_name_en,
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

                await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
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

                await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
                await connection.OpenAsync();
                await using var transaction = await connection.BeginTransactionAsync();

                try
                {
                    const string insertCompany = """
                        INSERT INTO public.companies
                        (
                            company_id, company_code, company_name_ar, company_name_en,
                            email, phone, mobile, address_line1, address_line2, city, country,
                            commercial_registration, tax_number, website, notes,
                            currency_code, language_code, decimal_places, calendar_type,
                            number_grouping, coa_template_code, time_zone, is_active, is_deleted
                        )
                        VALUES
                        (
                            @CompanyId, @Code, @Name, @NameEn,
                            @Email, @Phone, @Mobile, @Address, @Address2, @City, @Country,
                            @License, @TaxNumber, @Website, @Notes,
                            @Currency, @Language, @DecimalPlaces, @CalendarType,
                            @NumberGrouping, @CoaTemplateCode, @TimeZone, TRUE, FALSE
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
                        cmd.Parameters.Add("@TimeZone", NpgsqlDbType.Varchar).Value = CoZone.Resolve(record);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    // Chosen currency defined complete from birth:
                    // symbol/fraction at rate 1 (Man 2026-12-30, 2.11).
                    if (!string.IsNullOrWhiteSpace(record.CurrencyCode))
                        ShouTech.Infrastructure.CoCur.EnsureDefinition(
                            connection, transaction, "PostgreSQL", record.Code,
                            record.CurrencyCode, "system",
                            DateOnly.FromDateTime(record.FiscalYearStart == default
                                ? AppClock.Today : record.FiscalYearStart));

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
                            full_name_ar, full_name_en, email, must_change_password, is_active, is_deleted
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
            await SqliteSchemaBootstrapper.EnsureDatabaseAsync(connectionString);
            await using var connection = new SqliteConnection(
                DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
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
                await SqliteSchemaBootstrapper.EnsureDatabaseAsync(connectionString);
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
                        (company_id, company_code, company_name_ar, company_name_en, email, phone, mobile, address_line1,
                         address_line2, city, country, commercial_registration, tax_number, website, notes,
                         currency_code, language_code, decimal_places, calendar_type, number_grouping, coa_template_code, time_zone)
                    VALUES (@id, @code, @name, @nameEn, @email, @phone, @mobile, @address,
                            @address2, @city, @country, @license, @tax, @website, @notes,
                            @currency, @lang, @decimals, @calendar, @grouping, @coa, @tz)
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
                    ("coa", string.IsNullOrWhiteSpace(record.CoaTemplateCode) ? "SIMPLE" : record.CoaTemplateCode.Trim()),
                    ("tz", CoZone.Resolve(record)));

                if (!string.IsNullOrWhiteSpace(record.CurrencyCode))
                    ShouTech.Infrastructure.CoCur.EnsureDefinition(
                        connection, transaction, "SQLite", record.Code,
                        record.CurrencyCode, "system",
                        DateOnly.FromDateTime(record.FiscalYearStart == default
                            ? AppClock.Today : record.FiscalYearStart));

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
                        (user_id, company_id, username, password_hash, password_salt, full_name, full_name_ar, full_name_en, email)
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
                var seedRows = BuildCoaSeedRows(template);
                var seedIdByCode = seedRows.ToDictionary(
                    r => r.Code, _ => Guid.NewGuid().ToString(), StringComparer.OrdinalIgnoreCase);
                foreach (var row in seedRows)
                {
                    await ExecuteSqliteAsync(connection, transaction, """
                        INSERT INTO chart_of_accounts
                            (account_id, company_id, account_code, account_name, name_ar, account_type,
                             parent_account_id, is_postable, is_active, is_deleted,
                             risk, cost_center_mode, account_role, system_role)
                        VALUES (@id, @company, @code, @nameEn, @nameAr, @type,
                                NULL, @postable, 1, 0, 'Low', 'Unspecified',
                                @role, @systemRole)
                        ON CONFLICT(company_id, account_code) DO NOTHING
                        """, ("id", seedIdByCode[row.Code]), ("company", record.CompanyId.ToString()),
                        ("code", row.Code), ("nameAr", row.NameAr), ("nameEn", row.NameEn),
                        ("type", row.AccountType),
                        ("postable", string.Equals(row.PostingMode, "Summary", StringComparison.OrdinalIgnoreCase) ? 0 : 1),
                        ("role", (object?)row.Role ?? DBNull.Value),
                        ("systemRole", (object?)row.SystemRole ?? DBNull.Value));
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
        /// 'Summary') the application reads, and account_type is the
        /// template's own type normalized to the canonical vocabulary.
        /// Duplicate template codes are seeded once.
        /// </summary>
        private static List<(string Code, string? ParentCode, string NameAr, string NameEn, string PostingMode, string AccountType, string? Role, string? SystemRole)>
            BuildCoaSeedRows(CoaTemplateV5 template)
        {
            var codeById = new Dictionary<int, string>();
            foreach (var account in template.Accounts)
            {
                var code = (account.Code ?? string.Empty).Trim();
                if (code.Length > 0)
                    codeById[account.Id] = code;
            }

            // The template's own type is authoritative (2101/2104 equity,
            // 301/302 revenue, 401/402 + 501-523 expense, 1190 contra
            // asset): normalize it to the canonical vocabulary and carry
            // it through seeding. Deriving the type from the code's first
            // digit mistyped all of those. A template row with a missing
            // or unknown type inherits its parent's template type; the
            // code-root derivation is the last resort only.
            var typeByCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var account in template.Accounts)
            {
                var code = (account.Code ?? string.Empty).Trim();
                var type = AccRepo.NormalizeAccountType(account.Type);
                if (code.Length > 0 && type is not null && !typeByCode.ContainsKey(code))
                    typeByCode[code] = type;
            }

            // Parent map first, so ancestry (system_role) resolves
            // whatever order the template lists accounts in.
            var parentByCode = new Dictionary<string, string?>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var account in template.Accounts)
            {
                var code = (account.Code ?? string.Empty).Trim();
                if (code.Length == 0 || parentByCode.ContainsKey(code))
                    continue;
                parentByCode[code] = account.ParentId.HasValue
                    && codeById.TryGetValue(account.ParentId.Value, out var up)
                    && !string.Equals(up, code, StringComparison.OrdinalIgnoreCase)
                    ? up : null;
            }

            var rows = new List<(string Code, string? ParentCode, string NameAr, string NameEn, string PostingMode, string AccountType, string? Role, string? SystemRole)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var account in template.Accounts)
            {
                var code = (account.Code ?? string.Empty).Trim();
                if (code.Length == 0 || !seen.Add(code))
                    continue;

                string? parentCode = null;
                if (account.ParentId.HasValue &&
                    codeById.TryGetValue(account.ParentId.Value, out var mapped) &&
                    !string.Equals(mapped, code, StringComparison.OrdinalIgnoreCase))
                    parentCode = mapped;

                var nameEn = TemplateAccountName(account, "en")
                             ?? TemplateAccountName(account, "ar") ?? code;
                var nameAr = TemplateAccountName(account, "ar")
                             ?? TemplateAccountName(account, "en") ?? code;

                var accountType = AccRepo.NormalizeAccountType(account.Type)
                    ?? (parentCode is not null && typeByCode.TryGetValue(parentCode, out var parentType)
                        ? parentType
                        : AccRepo.AccountTypeForCode(code));
                var ancestry = new List<string> { code };
                var cursor = parentCode;
                var guard = 0;
                while (cursor is not null && guard++ < 32)
                {
                    ancestry.Add(cursor);
                    cursor = parentByCode.TryGetValue(cursor, out var up)
                        ? up : null;
                }
                rows.Add((code, parentCode, nameAr, nameEn,
                    account.Posting ? "Postable" : "Summary", accountType,
                    AccRepo.CanonicalAccountRole(code, accountType),
                    AccRepo.CanonicalSystemRole(ancestry)));
            }

            // Retained Earnings (2104) is the opening-balance equity
            // counterpart and must exist in every seeded chart. Templates
            // that carry the equity group (21) without 2104 — the empty
            // template — gain it here, because migration 175 (which seeds
            // it into pre-existing companies) has already run by the time
            // a new company is seeded.
            if (seen.Contains("21") && !seen.Contains("2104"))
                rows.Add(("2104", "21",
                    AppHost.Localization.GetString(
                        "CoaWin.AccountNames.2104", "ar", "Retained Earnings"),
                    "Retained Earnings",
                    "Postable", "EQUITY", "RETAINED_EARNINGS", null));

            return rows;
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

        private static async Task SeedCoaAccountsPostgreSqlAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction,
            StoredCoRec record, CoaTemplateV5 template)
        {
            // Canonical chart seeding (migration 059): chart_of_accounts is
            // the only chart store. Two passes — insert every account with a
            // fresh Guid and no parent, then resolve parent_account_id by
            // code — so template row order can never break the parent FK.
            var rows = BuildCoaSeedRows(template);
            var idByCode = rows.ToDictionary(r => r.Code, _ => Guid.NewGuid(), StringComparer.OrdinalIgnoreCase);

            const string insertAccount = """
                INSERT INTO public.chart_of_accounts
                    (account_id, company_id, account_code, account_name, name_ar, account_type,
                     parent_account_id, is_postable, is_active, is_deleted,
                     risk, cost_center_mode, account_role, system_role)
                VALUES (@Id, @Company, @Code, @NameEn, @NameAr, @Type,
                        NULL, @Postable, TRUE, FALSE, 'Low', 'Unspecified',
                        @Role, @SystemRole)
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
                cmd.Parameters.Add("@Postable", NpgsqlDbType.Boolean).Value =
                    !string.Equals(row.PostingMode, "Summary", StringComparison.OrdinalIgnoreCase);
                cmd.Parameters.Add("@Role", NpgsqlDbType.Varchar).Value =
                    (object?)row.Role ?? DBNull.Value;
                cmd.Parameters.Add("@SystemRole", NpgsqlDbType.Varchar).Value =
                    (object?)row.SystemRole ?? DBNull.Value;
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
