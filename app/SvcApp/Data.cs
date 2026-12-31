// ========================================================================
// FILE: Services/Data.cs
// PROJECT: SHOUTECH ERP — Data access helpers, logging, audit, SQLite bootstrap
// Merged: DataServ, DatabaseRuntime, AuditService, LogServ, SqliteSchemaBootstrapper
// VisuId.cs left separate (visual identity / themes)
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.Domain;
using ShouTech.Domain.Interfaces;

namespace ShouTech.App.Services
{

    // ========== DataServ.cs ==========
/// <summary>
/// Dashboard data service. Every figure is queried live from the active
/// company database (the connection string resolved by
/// <see cref="DatabaseRuntime"/> already targets the selected company).
/// Semantics:
///   customers         = customer rows in the canonical `parties` master
///                       (migration 061; soft-deleted rows excluded
///                       when an is_deleted column exists)
///   products          = rows in `products` (soft-deleted rows excluded
///                       the same way)
///   pending approvals = `journal_entries` still in Draft (status = 0)
///   recent documents  = newest rows unioned from `sales_documents`,
///                       `purchase_documents` and `journal_entries`
/// A missing table/column or an unavailable database yields 0 / an empty
/// list — never invented numbers and never an exception into the dashboard.
/// Table/column guards follow the patterns already used in RptQuery.cs and
/// Accounting.cs.
/// </summary>
public sealed class DataServ : IDataServ
    {
        public Task<int> GetTotalCustomersAsync()
            => Task.FromResult(CountRows("parties", excludeSoftDeleted: true, extraPredicate: "kind = 'C'"));

        public Task<int> GetTotalProductsAsync()
            => Task.FromResult(CountRows("products", excludeSoftDeleted: true));

        public Task<int> GetTotalPendingApprovalsAsync()
            => Task.FromResult(CountRows("journal_entries", extraPredicate: "status = 0"));

        public Task<List<RecentDocument>> GetRecentDocumentsAsync(int count)
        {
            var docs = new List<RecentDocument>();
            if (count <= 0)
                return Task.FromResult(docs);

            try
            {
                var connectionString = DatabaseRuntime.GetConnectionString();
                if (string.IsNullOrWhiteSpace(connectionString))
                    return Task.FromResult(docs);

                using var connection = Open(connectionString);
                CollectCommercialDocuments(connection, "sales_documents", "Sales", docs);
                CollectCommercialDocuments(connection, "purchase_documents", "Purchase", docs);
                CollectJournalDocuments(connection, docs);
            }
            catch (Exception ex)
            {
                // The dashboard must never crash on an unavailable database,
                // but the failure is reported with its catalog code.
                AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "Data.GetRecentDocumentsAsync");
                docs.Clear();
            }

            docs.Sort((left, right) => right.Date.CompareTo(left.Date));
            if (docs.Count > count)
                docs.RemoveRange(count, docs.Count - count);
            return Task.FromResult(docs);
        }

        private static int CountRows(string table, bool excludeSoftDeleted = false, string? extraPredicate = null)
        {
            try
            {
                var connectionString = DatabaseRuntime.GetConnectionString();
                if (string.IsNullOrWhiteSpace(connectionString))
                    return 0;

                using var connection = Open(connectionString);
                if (!TableExists(connection, table))
                    return 0;

                var predicates = new List<string>();
                if (!string.IsNullOrWhiteSpace(extraPredicate))
                    predicates.Add(extraPredicate);
                if (excludeSoftDeleted && ColumnExists(connection, table, "is_deleted"))
                    predicates.Add(NotDeletedPredicate(table));

                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT COUNT(*) FROM {table}" +
                    (predicates.Count > 0 ? " WHERE " + string.Join(" AND ", predicates) : string.Empty) + ";";
                return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "Data.CountRows");
                return 0;
            }
        }

        private static void CollectCommercialDocuments(
            DbConnection connection, string table, string kindLabel, List<RecentDocument> docs)
        {
            try
            {
                if (!TableExists(connection, table))
                    return;

                // sales_documents / purchase_documents store is_deleted as an
                // integer flag on both providers (see dba/mig 010/012).
                var deletedGuard = ColumnExists(connection, table, "is_deleted")
                    ? " WHERE is_deleted = 0"
                    : string.Empty;
                using var command = connection.CreateCommand();
                command.CommandText =
                    $"SELECT doc_no, doc_kind, doc_date, party_name, grand_total, status FROM {table}{deletedGuard} ORDER BY doc_date DESC LIMIT 50;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var docKind = TextValue(reader, 1);
                    docs.Add(new RecentDocument
                    {
                        DocumentNumber = TextValue(reader, 0),
                        DocumentType = string.IsNullOrWhiteSpace(docKind) ? kindLabel : docKind,
                        Date = DateValue(reader, 2),
                        CustomerName = TextValue(reader, 3),
                        TotalAmount = DecimalValue(reader, 4),
                        Status = TextValue(reader, 5)
                    });
                }
            }
            catch (Exception ex)
            {
                // Optional document source; skip it when unavailable.
                AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "Data.CollectCommercialDocuments");
            }
        }

        private static void CollectJournalDocuments(DbConnection connection, List<RecentDocument> docs)
        {
            try
            {
                if (!TableExists(connection, "journal_entries"))
                    return;

                var numberColumn = ColumnExists(connection, "journal_entries", "document_number")
                    ? "COALESCE(document_number, CAST(journal_entry_id AS TEXT))"
                    : "CAST(journal_entry_id AS TEXT)";
                var totalExpression = TableExists(connection, "journal_entry_lines")
                    ? "COALESCE((SELECT SUM(l.debit) FROM journal_entry_lines l WHERE l.journal_entry_id = journal_entries.journal_entry_id), 0)"
                    : "0";
                using var command = connection.CreateCommand();
                command.CommandText =
                    $"SELECT {numberColumn}, entry_date, status, {totalExpression} FROM journal_entries ORDER BY entry_date DESC LIMIT 50;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var status = reader.IsDBNull(2)
                        ? 0
                        : Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
                    docs.Add(new RecentDocument
                    {
                        DocumentNumber = TextValue(reader, 0),
                        DocumentType = "Journal",
                        Date = DateValue(reader, 1),
                        CustomerName = string.Empty,
                        TotalAmount = DecimalValue(reader, 3),
                        Status = status switch { 1 => "Posted", 2 => "Reversed", _ => "Draft" }
                    });
                }
            }
            catch (Exception ex)
            {
                // Optional document source; skip it when unavailable.
                AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "Data.CollectJournalDocuments");
            }
        }

        // parties / products store is_deleted as a boolean on PostgreSQL and
        // as an integer flag on SQLite; the commercial-document tables use an
        // integer flag on both providers and are handled separately above.
        private static string NotDeletedPredicate(string table)
            => DatabaseRuntime.IsPostgreSql() && table is "parties" or "products"
                ? "is_deleted = FALSE"
                : "is_deleted = 0";

        private static bool TableExists(DbConnection connection, string table)
        {
            using var command = connection.CreateCommand();
            command.CommandText = DatabaseRuntime.IsPostgreSql()
                ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = $table;"
                : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $table;";
            AddParameter(command, "$table", table);
            return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) == 1;
        }

        private static bool ColumnExists(DbConnection connection, string table, string column)
        {
            if (DatabaseRuntime.IsPostgreSql())
            {
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = $table AND column_name = $column;";
                AddParameter(command, "$table", table);
                AddParameter(command, "$column", column);
                return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) == 1;
            }

            // SQLite column guard via PRAGMA; `table` is always an internal
            // constant from this class, never user input.
            using var pragma = connection.CreateCommand();
            pragma.CommandText = $"PRAGMA table_info({table});";
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(TextValue(reader, 1), column, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void AddParameter(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        private static string TextValue(DbDataReader reader, int ordinal)
            => reader.IsDBNull(ordinal)
                ? string.Empty
                : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture) ?? string.Empty;

        private static decimal DecimalValue(DbDataReader reader, int ordinal)
            => reader.IsDBNull(ordinal)
                ? 0m
                : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

        private static DateTime DateValue(DbDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal))
                return DateTime.MinValue;
            var value = reader.GetValue(ordinal);
            if (value is DateTime dateTime)
                return dateTime;
            return DateTime.TryParse(
                Convert.ToString(value, CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed)
                ? parsed
                : DateTime.MinValue;
        }

        private static DbConnection Open(string connectionString)
        {
            DbConnection connection = DatabaseRuntime.IsPostgreSql()
                ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
                : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
            connection.Open();
            return connection;
        }
    }

    // ========== DatabaseRuntime.cs ==========
internal static class DatabaseRuntime
{
    private const string DefaultSqliteFileName = "shoutech_erp.sqlite3";

    public static string GetProvider()
    {
        var configured = AppCfgSvc.Current?.ConnectionStrings?
            .FirstOrDefault(item => item.Key.Equals("Default", StringComparison.OrdinalIgnoreCase))
            .Value?.Provider;
        var selected = string.IsNullOrWhiteSpace(configured)
            ? AppCfgSvc.Current?.Database?.DefaultProvider
            : configured;
        return CoerceSupportedProvider(selected);
    }

    public static string? GetConnectionString()
    {
        // A company has exactly one active database. Only the explicitly
        // selected Default connection is eligible; never fall back to an
        // arbitrary secondary provider entry.
        var connection = AppCfgSvc.Current?.ConnectionStrings?
            .FirstOrDefault(item => item.Key.Equals("Default", StringComparison.OrdinalIgnoreCase))
            .Value?.ConnectionString;
        if (string.IsNullOrWhiteSpace(connection))
            return null;

        return PrepareConnectionString(connection, GetProvider());
    }

    /// <summary>
    /// Central connection-string preparation (Phase 4): every central path that
    /// hands a connection string to a repository or connection (DatabaseRuntime
    /// consumers and AppHost.ResolveDatabaseConnection) goes through here so
    /// transport/integrity settings are applied exactly once:
    ///   SQLite     — normalized path + Foreign Keys pragma ON per connection.
    ///   PostgreSQL — SSL mode from SHOUTECH_PG_SSLMODE (default Prefer).
    /// </summary>
    public static string? PrepareConnectionString(string? connectionString)
        => PrepareConnectionString(connectionString, GetProvider());

    public static string? PrepareConnectionString(string? connectionString, string provider)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return null;

        var selectedProvider = DatabaseProviderNames.Normalize(provider);
        if (!DatabaseProviderNames.IsSupported(selectedProvider))
            throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.");

        var value = connectionString.Trim();
        var looksLikePostgres = value.Contains("Host=", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Server=", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Username=", StringComparison.OrdinalIgnoreCase);
        var looksLikeSqlite = value.Contains("Data Source=", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Filename=", StringComparison.OrdinalIgnoreCase);

        if (selectedProvider == DatabaseProviderNames.Sqlite && looksLikePostgres)
            throw new InvalidOperationException("The active company is configured for SQLite, but its connection string is PostgreSQL.");
        if (selectedProvider == DatabaseProviderNames.PostgreSql && looksLikeSqlite)
            throw new InvalidOperationException("The active company is configured for PostgreSQL, but its connection string is SQLite.");

        return selectedProvider == DatabaseProviderNames.Sqlite
            ? NormalizeSqliteConnectionString(value)
            : ApplyPostgresSslMode(value);
    }

    /// <summary>
    /// PostgreSQL transport security (Phase 4): SHOUTECH_PG_SSLMODE accepts
    /// Disable / Prefer / Require (case-insensitive). Default is Prefer, which
    /// encrypts when the server offers TLS without breaking local servers that
    /// do not. Production deployments should set Require (see
    /// docs/SECURITY_ENTERPRISE.md). Unknown values fall back to Prefer.
    /// The environment setting is authoritative and overrides any SSL Mode
    /// already present in the configured connection string.
    /// </summary>
    public static string ApplyPostgresSslMode(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.SslMode = GetPostgresSslMode();
        // Session timezone pinned to UTC centrally: timestamptz
        // text and now() defaults then match SQLite UTC text for
        // the same instant on any server/device zone.
        var options = builder.Options ?? string.Empty;
        if (!options.Contains("timezone", StringComparison.OrdinalIgnoreCase))
            builder.Options = (options + " -c timezone=UTC").Trim();
        return builder.ToString();
    }

    public static SslMode GetPostgresSslMode()
    {
        var raw = Environment.GetEnvironmentVariable("SHOUTECH_PG_SSLMODE");
        return raw?.Trim().ToLowerInvariant() switch
        {
            "disable" => SslMode.Disable,
            "require" => SslMode.Require,
            "prefer" => SslMode.Prefer,
            _ => SslMode.Prefer
        };
    }

    public static bool IsSqlite(string? provider = null) =>
        string.Equals(DatabaseProviderNames.Normalize(provider ?? GetProvider()), DatabaseProviderNames.Sqlite, StringComparison.OrdinalIgnoreCase);

    public static bool IsPostgreSql(string? provider = null) =>
        string.Equals(DatabaseProviderNames.Normalize(provider ?? GetProvider()), DatabaseProviderNames.PostgreSql, StringComparison.OrdinalIgnoreCase);

    public static bool LooksLikeConnectionString(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return false;

        // Valid SQLite connection strings may contain a single key/value pair
        // and therefore have no trailing semicolon.
        var separator = trimmed.IndexOf('=');
        if (separator <= 0)
            return false;

        var key = trimmed[..separator].Trim();
        return key.Equals("Data Source", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Filename", StringComparison.OrdinalIgnoreCase)
            || key.Equals("File Name", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Mode", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Cache", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Foreign Keys", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Pooling", StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeSqliteConnectionString(string sqlitePathOrConnectionString)
    {
        if (string.IsNullOrWhiteSpace(sqlitePathOrConnectionString))
            throw new ArgumentException("A SQLite path or connection string is required.", nameof(sqlitePathOrConnectionString));

        if (!LooksLikeConnectionString(sqlitePathOrConnectionString))
            return BuildSqliteConnectionStringFromPath(sqlitePathOrConnectionString.Trim());

        var builder = new SqliteConnectionStringBuilder(sqlitePathOrConnectionString.Trim());
        // Phase 4: enforce PRAGMA foreign_keys=ON on every connection opened
        // from a centrally prepared connection string (SQLite FK enforcement is
        // per-connection and off by default).
        builder.ForeignKeys = true;
        // Never inherit shared-cache from a stored FILE connection
        // string (see the private-cache note below). In-memory
        // databases are the one legitimate shared-cache use and
        // keep whatever the caller set.
        if (!string.Equals(builder.DataSource, ":memory:", StringComparison.Ordinal)
            && !builder.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            builder.Cache = SqliteCacheMode.Private;
            if (builder.DefaultTimeout > 10)
                builder.DefaultTimeout = 10;
        }
        if (string.Equals(builder.DataSource, ":memory:", StringComparison.Ordinal)
            || builder.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return builder.ToString();

        builder.DataSource = Path.GetFullPath(builder.DataSource);
        // Database encryption (stage 5): when a key exists for this
        // company database file, every centrally prepared connection
        // carries it. No key = plaintext/temp/test database, left
        // exactly as before; key creation is DbEnc's explicit job.
        if (string.IsNullOrEmpty(builder.Password))
        {
            var dbPassword = DbEnc.PasswordFor(builder.DataSource);
            if (dbPassword is not null)
                builder.Password = dbPassword;
        }
        if (builder.Mode == SqliteOpenMode.ReadOnly)
            return builder.ToString();

        builder.Mode = SqliteOpenMode.ReadWriteCreate;
        // Private cache (Man live 2026-12-31, waits of 3-4 minutes
        // and 'database schema is locked: main'): shared-cache mode
        // locks individual tables/schema between connections of
        // this same process, so the background index scan, audit
        // trigger ensure, migration probe and badge count blocked
        // each other with SQLITE_LOCKED, which the busy handler
        // cannot queue. SQLite calls shared cache obsolete; a file
        // database uses private cache + file locking, where a
        // contended writer waits on the busy timeout below instead
        // of failing or stacking 30 s waits. DefaultTimeout is the
        // busy-wait budget per command (Microsoft.Data.Sqlite
        // default 30 s): 10 s is ample for our short transactions
        // and bounds a genuinely locked database to one clear
        // error instead of minutes of stacked waits. Migration
        // commands set their own 600 s timeout explicitly.
        builder.Cache = SqliteCacheMode.Private;
        if (builder.DefaultTimeout > 10)
            builder.DefaultTimeout = 10;
        return builder.ToString();
    }

    public static string? GetSqliteDataSource(string? sqlitePathOrConnectionString)
    {
        if (string.IsNullOrWhiteSpace(sqlitePathOrConnectionString))
            return null;

        if (!LooksLikeConnectionString(sqlitePathOrConnectionString))
            return Path.GetFullPath(sqlitePathOrConnectionString.Trim());

        var builder = new SqliteConnectionStringBuilder(sqlitePathOrConnectionString.Trim());
        return string.Equals(builder.DataSource, ":memory:", StringComparison.Ordinal)
            || builder.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            ? builder.DataSource
            : Path.GetFullPath(builder.DataSource);
    }

    private static string BuildSqliteConnectionStringFromPath(string path)
    {
        var fullPath = Path.GetFullPath(Path.HasExtension(path)
            ? path
            : Path.Combine(path, DefaultSqliteFileName));
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            // Private cache + bounded busy wait: see
            // NormalizeSqliteConnectionString (shared-cache schema
            // locks caused the 3-4 minute startup waits).
            Cache = SqliteCacheMode.Private,
            DefaultTimeout = 10,
            ForeignKeys = true
        };
        var dbPassword = DbEnc.PasswordFor(fullPath);
        if (dbPassword is not null)
            builder.Password = dbPassword;
        return builder.ToString();
    }

    private static string CoerceSupportedProvider(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return DatabaseProviderNames.Sqlite;

        var normalized = DatabaseProviderNames.Normalize(provider);
        if (!DatabaseProviderNames.IsSupported(normalized))
            throw new NotSupportedException(
                $"Unsupported active company database provider '{provider}'. Select SQLite or PostgreSQL.");
        return normalized;
    }
}

    // ========== AuditService.cs ==========
/// <summary>
/// Central audit service for application lifecycle, startup files,
/// user operations, and security-related events.
///
/// All events are forwarded to ILogServ.
/// Operational events are written to log.log; errors are isolated in errors.log.
/// </summary>
public sealed class AuditService : IAuditService
{
private readonly ILogServ _logger;

    public AuditService(ILogServ logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Records application startup together with basic environment information.
    /// </summary>
    public Task LogSystemStartAsync()
    {
        var osUser = Environment.UserName;
        var machine = Environment.MachineName;

        var version =
            System.Reflection.Assembly
                .GetExecutingAssembly()
                .GetName()
                .Version?
                .ToString()
            ?? "unknown";

        _logger.LogLifecycle(
            "SystemStart",
            $"Application started | OS User: {osUser} | Machine: {machine} | Version: {version}");

        return Task.CompletedTask;
    }

    /// <summary>
    /// Records application shutdown.
    /// </summary>
    public Task LogSystemStopAsync()
    {
        _logger.LogLifecycle(
            "SystemStop",
            "Application shutdown");

        return Task.CompletedTask;
    }

    /// <summary>
    /// Records a file accessed during application startup.
    /// </summary>
    public Task LogStartupFileAsync(
        string filePath,
        string purpose,
        bool success = true,
        string? reason = null)
    {
        _logger.LogFileAccess(
            filePath,
            purpose,
            success,
            reason);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Records a normal operation performed by a logged-in user.
    /// Sensitive values must never be passed through this method.
    /// </summary>
    public Task LogUserActionAsync(
        string username,
        string action,
        string details = "")
    {
        var message = string.IsNullOrWhiteSpace(details)
            ? username
            : $"{username} | {details}";

        _logger.LogOperation(
            "User",
            action,
            message);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Records a security-related event such as denied permission,
    /// integrity-check failure, license tampering, or repeated failed logins.
    /// Passwords, tokens, keys, and other secrets must never be included.
    /// </summary>
    public Task LogSecurityViolationAsync(
        string eventType,
        string details,
        string? username = null)
    {
        _logger.LogSecurity(
            eventType,
            details,
            username);

        return Task.CompletedTask;
    }
}

    // ========== LogServ.cs ==========
/// <summary>
    /// Central application logger.
    ///
    /// log.log:
    ///     Operational events, lifecycle, authentication, and diagnostics.
    ///
    /// errors.log:
    ///     System and user error entries only; errors are not duplicated in log.log.
    ///
    /// Logging is synchronous and write-through.
    /// </summary>
    public sealed class LogServ : ILogServ
    {
        private readonly string _logDir;
        private readonly string _logPath;
        private readonly string _errorsLogPath;
        private readonly string _errorIndexPath;
        private readonly object _lock = new();

        internal const string LogDirectoryName = "log";
        internal const string OperationalLogFileName = "log.log";
        // Owner 2026-12-30: only the company database and log.log
        // keep understandable names in Data. The error log and
        // error index are opaque encrypted containers.
        internal const string ErrorsLogFileName = "e.stc";
        internal const string ErrorIndexFileName = "n.stc";
        internal const string LegacyErrorsLogFileName = "errors.log";
        internal const string LegacyErrorIndexFileName = "error-index.json";

        private const long MaxLogFileBytes = 5L * 1024 * 1024;
        private const double TrimFraction = 0.30;

        private static readonly UTF8Encoding Utf8NoBom =
            new(encoderShouldEmitUTF8Identifier: false);

        private static readonly JsonSerializerOptions ErrorIndexJsonOptions =
            new() { WriteIndented = true };

        public LogServ()
        {
            _logDir = ResolveLogDirectory();

            _logPath = Path.Combine(_logDir, OperationalLogFileName);
            _errorsLogPath = Path.Combine(_logDir, ErrorsLogFileName);
            _errorIndexPath = Path.Combine(_logDir, ErrorIndexFileName);

            Debug.WriteLine($"LOG DIRECTORY = {_logDir}");

            // error-index.json is the catalog index: regenerate it from the
            // four-language error catalogs on every startup so it always
            // contains every catalog code with its name and text. It is
            // never an empty placeholder; auto-registered error fingerprints
            // from earlier runs are preserved beside the catalog.
            WriteErrorCatalogIndex();

            WriteHeader();
        }

        public string LogDirectory => _logDir;

        public string LogFilePath => _logPath;

        public string ErrorsLogFilePath => _errorsLogPath;

        internal static string ResolveLogDirectory() =>
            ResolveLogDirectory(
                AppContext.BaseDirectory,
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData));

        internal static string ResolveLogDirectory(
            string appBaseDirectory,
            string localAppDataDirectory)
        {
            // Owner rule 2026-12-30: the program writes only to
            // ProgramData and AppData\Local. Logs sit in the
            // Local ShouTech Data root, never the app folder.
            _ = appBaseDirectory;
            var logDirectory = Path.Combine(
                localAppDataDirectory, "ShouTech", "Data");
            TryEnsureWritableDirectory(logDirectory);
            return logDirectory;
        }

        // The log folder lives inside the app folder the user sees. In a
        // development build the running binaries sit under
        // <app>\bin\<configuration>\<framework>, so walk up from the base
        // directory to the app folder (marked by App.xaml). The walk is
        // bounded and only follows build-output segments plus the project
        // folders between them and the app folder, so it can never wander
        // into a .NET SDK folder. A published install has no App.xaml
        // source file, so the base (install) directory itself is used.
        private const int MaxAppFolderWalkLevels = 8;

        internal static string ResolveAppFolder(string appBaseDirectory)
        {
            if (string.IsNullOrWhiteSpace(appBaseDirectory))
                return appBaseDirectory;

            var current = new DirectoryInfo(appBaseDirectory);
            for (var level = 0; level <= MaxAppFolderWalkLevels && current is not null; level++)
            {
                if (File.Exists(Path.Combine(current.FullName, "App.xaml")))
                    return current.FullName;

                if (!IsInsideAppTreeSegment(current.Name) && level > 0)
                    break;

                current = current.Parent;
            }

            return appBaseDirectory;
        }

        private static bool IsInsideAppTreeSegment(string directoryName)
        {
            if (string.IsNullOrWhiteSpace(directoryName))
                return false;

            return directoryName.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || directoryName.Equals("Debug", StringComparison.OrdinalIgnoreCase)
                || directoryName.Equals("Release", StringComparison.OrdinalIgnoreCase)
                || directoryName.Equals("publish", StringComparison.OrdinalIgnoreCase)
                || directoryName.Equals("tools", StringComparison.OrdinalIgnoreCase)
                || directoryName.StartsWith("net", StringComparison.OrdinalIgnoreCase)
                || directoryName.StartsWith("win-", StringComparison.OrdinalIgnoreCase)
                || directoryName.EndsWith("Harness", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryEnsureWritableDirectory(string directory)
        {
            string? probePath = null;
            try
            {
                Directory.CreateDirectory(directory);

                probePath = Path.Combine(
                    directory,
                    $".shoutech-write-probe-{Guid.NewGuid():N}.tmp");
                using var stream = new FileStream(
                    probePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None);
                stream.WriteByte(0);
                stream.Flush(flushToDisk: true);
                return true;
            }
            catch (Exception ex) when (
                ex is UnauthorizedAccessException or IOException or
                ArgumentException or NotSupportedException)
            {
                // Logging must never stop application startup; the caller
                // falls back to the per-user log directory.
                return false;
            }
            finally
            {
                TryDeleteProbeFile(probePath);
            }
        }

        private static void TryDeleteProbeFile(string? probePath)
        {
            if (string.IsNullOrWhiteSpace(probePath))
                return;

            try
            {
                File.Delete(probePath);
            }
            catch
            {
                // Logging must never stop application startup because a
                // best-effort write-probe cleanup failed.
            }
        }

        private void WriteHeader()
        {
            try
            {
                lock (_lock)
                {
                    if (!File.Exists(_logPath))
                    {
                        WritePhysical(
                            _logPath,
                            BuildHeader(
                                "Application Operational Log"));
                    }

                    if (!File.Exists(_errorsLogPath))
                        AppendErrorsEncrypted(
                            BuildHeader("Error Log (SYS-ERROR / USR-ERROR only)"));
                }
            }
            catch
            {
                // Logging must never stop application startup.
            }
        }

        private static string BuildHeader(string title)
        {
            return
                Environment.NewLine +
                new string('=', 78) +
                Environment.NewLine +
                $"ShouTech ERP - {title}" +
                Environment.NewLine +
                $"Started at: {AppClock.LocalNow:yyyy-MM-dd HH:mm:ss.fff}" +
                Environment.NewLine +
                $"Machine: {Environment.MachineName}" +
                Environment.NewLine +
                $"Process: {Process.GetCurrentProcess().ProcessName} ({Environment.ProcessId})" +
                Environment.NewLine +
                new string('=', 78) +
                Environment.NewLine;
        }

        private static (string Window, string File, string Method, int Line) ResolveErrorSource(Exception? exception)
        {
            try
            {
                var trace = exception == null
                    ? new StackTrace(2, true)
                    : new StackTrace(exception, true);
                var frames = trace.GetFrames() ?? Array.Empty<StackFrame>();

                foreach (var frame in frames)
                {
                    var method = frame.GetMethod();
                    var type = method?.DeclaringType;
                    var file = frame.GetFileName();
                    if (method == null)
                        continue;

                    var normalized = (file ?? string.Empty).Replace('\\', '/');
                    var fileName = string.IsNullOrWhiteSpace(normalized)
                        ? "Unknown"
                        : Path.GetFileName(normalized);
                    var appRootIndex = normalized.LastIndexOf("/app/", StringComparison.OrdinalIgnoreCase);
                    var sourcePath = appRootIndex >= 0
                        ? normalized[(appRootIndex + 1)..]
                        : fileName;
                    var window = normalized.Contains("/Views/", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetFileNameWithoutExtension(fileName)
                        : (type?.Name ?? "Unknown");
                    return (
                        string.IsNullOrWhiteSpace(window) ? "Unknown" : window,
                        sourcePath,
                        method.Name,
                        frame.GetFileLineNumber());
                }
            }
            catch
            {
                // Source resolution is best-effort and must never block logging.
            }

            return ("Unknown", "Unknown", "Unknown", 0);
        }

        private sealed class ErrorIndexDocument
        {
            public string GeneratedUtc { get; set; } = string.Empty;
            public Dictionary<string, ErrorCatalogSvc.CatalogIndexEntry> Catalog { get; set; } =
                new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, ErrorIndexEntry> AutoRegistered { get; set; } =
                new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class ErrorIndexEntry
        {
            public string Code { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public string Fingerprint { get; set; } = string.Empty;
            public string ExceptionType { get; set; } = string.Empty;
            public string SourceFile { get; set; } = string.Empty;
            public string Method { get; set; } = string.Empty;
            public string FirstSeenUtc { get; set; } = string.Empty;
            public string LastSeenUtc { get; set; } = string.Empty;
            public long Occurrences { get; set; }
        }

        // The static English catalog is checked first. Unclassified/new
        // failures are matched against this persistent English index;
        // only a genuinely new fingerprint receives a new AUTO code.
        private (string Code, string Name, string Suffix) ResolveOrRegisterError(
            string requestedCode,
            Exception? exception,
            (string Window, string File, string Method, int Line) source)
        {
            var isGenericUnclassified =
                string.Equals(requestedCode, ErrorCodes.Unknown, StringComparison.OrdinalIgnoreCase) &&
                exception != null && exception is not AppError;
            if (ErrorCatalogSvc.IsKnownCode(requestedCode) && !isGenericUnclassified)
                return (requestedCode, ErrorCatalogSvc.GetCatalogName(requestedCode), string.Empty);

            var exceptionType = exception?.GetType().FullName ?? "UnknownException";
            var fingerprintInput = string.Join("|",
                exceptionType,
                source.File ?? "Unknown",
                source.Method ?? "Unknown",
                exception?.Message ?? requestedCode ?? "UnknownError");
            var fingerprint = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintInput)));
            var now = AppClock.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            try
            {
                lock (_lock)
                {
                    var entries = LoadAutoRegisteredEntries();

                    if (entries.TryGetValue(fingerprint, out var existing))
                    {
                        existing.LastSeenUtc = now;
                        existing.Occurrences++;
                        SaveErrorIndex(entries);
                        return (existing.Code, existing.Name,
                            string.IsNullOrWhiteSpace(requestedCode) || requestedCode == ErrorCodes.Unknown
                                ? string.Empty
                                : $" | ReportedCode={requestedCode}");
                    }

                    var next = entries.Values
                        .Select(x => int.TryParse(x.Code.StartsWith("AUTO-", StringComparison.OrdinalIgnoreCase)
                            ? x.Code[5..] : string.Empty, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
                        .DefaultIfEmpty(0).Max() + 1;
                    var code = $"AUTO-{next:000000}";
                    var name = $"AutoRegisteredError{next:000000}";
                    entries[fingerprint] = new ErrorIndexEntry
                    {
                        Code = code,
                        Name = name,
                        Fingerprint = fingerprint,
                        ExceptionType = exceptionType,
                        SourceFile = source.File ?? "Unknown",
                        Method = source.Method ?? "Unknown",
                        FirstSeenUtc = now,
                        LastSeenUtc = now,
                        Occurrences = 1
                    };
                    SaveErrorIndex(entries);
                    var suffix = string.IsNullOrWhiteSpace(requestedCode) ||
                                 requestedCode == ErrorCodes.Unknown
                        ? string.Empty
                        : $" | ReportedCode={requestedCode}";
                    return (code, name, suffix);
                }
            }
            catch (Exception indexException)
            {
                // Index persistence is best-effort. Do not recurse into the
                // error reporter if the index itself cannot be read or written.
                Debug.WriteLine($"Error index failure: {indexException.GetType().Name}: {indexException.Message}");
                var fallback = ErrorCatalogSvc.IsKnownCode(ErrorCodes.Unknown)
                    ? ErrorCodes.Unknown
                    : "SYS-0001";
                return (fallback, ErrorCatalogSvc.GetCatalogName(fallback),
                    $" | ErrorIndexFailure={indexException.GetType().Name}");
            }
        }

        private void WriteErrorCatalogIndex()
        {
            try
            {
                lock (_lock)
                    SaveErrorIndex(LoadAutoRegisteredEntries());
            }
            catch (Exception indexInitException)
            {
                Debug.WriteLine($"Error index initialization failed: {indexInitException.GetType().Name}: {indexInitException.Message}");
            }
        }

        // Reads the auto-registered fingerprint entries from error-index.json.
        // Accepts the current document shape (Catalog + AutoRegistered) and
        // the legacy flat fingerprint dictionary; a damaged file is preserved
        // for diagnostics and rebuilt clean.
        private Dictionary<string, ErrorIndexEntry> LoadAutoRegisteredEntries()
        {
            var entries = new Dictionary<string, ErrorIndexEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var json = SecSt.Read(_errorIndexPath,
                    Path.Combine(_logDir, LegacyErrorIndexFileName));
                if (string.IsNullOrWhiteSpace(json))
                    return entries;
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("AutoRegistered", out var autoRegistered))
                {
                    var loaded = autoRegistered.Deserialize<Dictionary<string, ErrorIndexEntry>>(ErrorIndexJsonOptions);
                    if (loaded != null)
                        entries = new Dictionary<string, ErrorIndexEntry>(loaded, StringComparer.OrdinalIgnoreCase);
                    return entries;
                }

                var legacy = JsonSerializer.Deserialize<Dictionary<string, ErrorIndexEntry>>(json, ErrorIndexJsonOptions);
                if (legacy != null)
                    entries = new Dictionary<string, ErrorIndexEntry>(legacy, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception corruptIndex) when (
                corruptIndex is JsonException or InvalidDataException
                    or System.Security.Cryptography.CryptographicException)
            {
                // Opaque container unreadable: drop it; the catalog
                // index regenerates on save, no readable-name
                // quarantine file is left in Data.
                try { File.Delete(_errorIndexPath); }
                catch (IOException deleteFailure)
                {
                    Debug.WriteLine(
                        $"Corrupt error index could not be deleted: {deleteFailure.Message}");
                }
                Debug.WriteLine($"Corrupt error index dropped: {corruptIndex.Message}");
            }
            return entries;
        }

        private void SaveErrorIndex(Dictionary<string, ErrorIndexEntry> entries)
        {
            var document = new ErrorIndexDocument
            {
                GeneratedUtc = AppClock.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                Catalog = new Dictionary<string, ErrorCatalogSvc.CatalogIndexEntry>(
                    ErrorCatalogSvc.BuildCatalogIndex(), StringComparer.OrdinalIgnoreCase),
                AutoRegistered = entries
            };
            var json = JsonSerializer.Serialize(document, ErrorIndexJsonOptions);
            SecSt.Write(_errorIndexPath, json,
                Path.Combine(_logDir, LegacyErrorIndexFileName));
        }

        // ================================================================
        // General logging
        // ================================================================

        public void LogInfo(
            string logClass,
            string message)
        {
            Write(
                "INFO",
                logClass,
                message);
        }

        public void LogWarning(
            string logClass,
            string message)
        {
            Write(
                "WARN",
                logClass,
                message);
        }

        public void LogError(
            string logClass,
            string message,
            Exception? ex = null)
        {
            // Structural log/catalog compatibility (docs/ERROR_CATALOG.md):
            // every error line carries a catalog code in a fixed position.
            // The code comes from the exception itself (AppError), else
            // from classification, else SYS-0001 — never from callers
            // pasting codes into message text.
            var code = (ex as AppError)?.Code ?? ErrorCatalogSvc.ClassifyException(ex);
            LogError(logClass, code, message, ex);
        }

        public void LogError(
            string logClass,
            string code,
            string message,
            Exception? ex = null)
        {
            var source = ResolveErrorSource(ex);
            var (stampedCode, name, reportedSuffix) =
                ResolveOrRegisterError(code, ex, source);

            var errorId = Guid.NewGuid().ToString("N").ToUpperInvariant();
            var detail =
                $"[ErrorId={errorId}] [Code={stampedCode}] [Name={name}] " +
                $"[Window={source.Window}] [SourceFile={source.File}] " +
                $"[Method={source.Method}] [Line={source.Line}] {message}{reportedSuffix}";

            if (ex != null)
            {
                detail += $" | Exception={ex.GetType().FullName}: {ex.Message}" +
                          $"{Environment.NewLine}StackTrace: {ex.StackTrace}";

                var inner = ex.InnerException;
                var depth = 1;
                while (inner != null && depth <= 8)
                {
                    detail += $"{Environment.NewLine}InnerException[{depth}]={inner.GetType().FullName}: {inner.Message}";
                    inner = inner.InnerException;
                    depth++;
                }
            }

            Write(
                "ERROR",
                logClass,
                detail);
        }

        public void LogDebug(
            string logClass,
            string message)
        {
            Write(
                "DEBUG",
                logClass,
                message);
        }

        // ================================================================
        // Lifecycle
        // ================================================================

        public void LogLifecycle(
            string eventName,
            string message = "")
        {
            Write(
                "LIFE",
                "Lifecycle",
                string.IsNullOrWhiteSpace(message)
                    ? eventName
                    : $"{eventName} | {message}");
        }

        // ================================================================
        // Operations
        // ================================================================

        public void LogOperation(
            string logClass,
            string action,
            string message = "")
        {
            Write(
                "OP",
                logClass,
                string.IsNullOrWhiteSpace(message)
                    ? action
                    : $"{action} | {message}");
        }

        // ================================================================
        // Authentication
        // ================================================================

        public void LogAuthAttempt(
            string username,
            bool success,
            string? reason = null)
        {
            var details = success
                ? $"Login success for user: {username}"
                : $"Login failed for user: {username} - reason: {reason ?? "unknown"}";

            Write(
                "AUTH",
                "Authentication",
                details);
        }

        // ================================================================
        // File access
        // ================================================================

        public void LogFileAccess(
            string filePath,
            string purpose,
            bool success = true,
            string? reason = null)
        {
            var status = success
                ? "OK"
                : "FAIL";

            var details = success
                ? $"Loaded [{purpose}] => {filePath}"
                : $"Failed to load [{purpose}] => {filePath} - reason: {reason ?? "unknown"}";

            Write(
                success ? "INFO" : "WARN",
                "Startup.Files",
                $"[{status}] {details}");
        }

        // ================================================================
        // Security
        // ================================================================

        public void LogSecurity(
            string eventType,
            string message,
            string? username = null)
        {
            var actor = string.IsNullOrWhiteSpace(username)
                ? "unknown"
                : username;

            var details =
                $"[{eventType}] user={actor} | {message}";

            Write(
                "SECURITY",
                "Security",
                details);
        }

        // ================================================================
        // Application errors
        // ================================================================

        public void LogAppError(
			string code,
			Exception? ex = null,
			string? context = null)
		{
			var normalizedCode =
				string.IsNullOrWhiteSpace(code)
					? "SYS-ERROR"
					: code.Trim();

			var isUserError =
				normalizedCode.StartsWith("USR-", StringComparison.OrdinalIgnoreCase) ||
				normalizedCode.StartsWith("USR_", StringComparison.OrdinalIgnoreCase) ||
				normalizedCode.StartsWith("USER-", StringComparison.OrdinalIgnoreCase) ||
				normalizedCode.StartsWith("USER_", StringComparison.OrdinalIgnoreCase);

			var level =
				isUserError
					? "USR-ERROR"
					: "SYS-ERROR";

			var detail =
				$"[{normalizedCode}]";

			if (!string.IsNullOrWhiteSpace(context))
			{
				detail += $" | {context}";
			}

			if (ex != null)
			{
				detail +=
					$" | Exception={ex.GetType().FullName}: {ex.Message}" +
					$"{Environment.NewLine}StackTrace: {ex.StackTrace}";
			}

			Write(
				level,
				"AppError",
				detail);
		}

        // ================================================================
        // Central writer
        // ================================================================

        private void Write(
            string level,
            string logClass,
            string message)
        {
            try
            {
                var cleanMessage =
                    message ?? string.Empty;

                var company =
                    string.IsNullOrWhiteSpace(
                        AppState.CurrentCompanyCode)
                        ? "-"
                        : AppState.CurrentCompanyCode;

                var user =
                    AppState.CurrentUser?.Username;

                if (string.IsNullOrWhiteSpace(user))
                {
                    user = "-";
                }

                var line =
                    $"[{AppClock.LocalNow:yyyy-MM-dd HH:mm:ss.fff}] " +
                    $"[{level}] " +
                    $"[{logClass}] " +
                    $"[Company={company}] " +
                    $"[User={user}] " +
                    $"{cleanMessage}" +
                    Environment.NewLine;

                lock (_lock)
                {
                    // Error records go to errors.log and are mirrored to log.log so
                    // data-exchange failures remain visible in the main operational log.
                    if (level == "SYS-ERROR" || level == "USR-ERROR" || level == "ERROR")
                    {
                        var errorLevel = level == "USR-ERROR" ? "USR-ERROR" : "SYS-ERROR";
                        var errorLine = level == "ERROR"
                            ? line.Replace("[ERROR]", $"[{errorLevel}]", StringComparison.Ordinal)
                            : line;
                        AppendErrorsEncrypted(errorLine);
                        WritePhysical(_logPath, errorLine);
                    }
                    else
                    {
                        WritePhysical(_logPath, line);
                    }
                }
            }
            catch
            {
                // Logging must never crash the application.
            }
        }

        // ================================================================
        // Physical writer
        // ================================================================

        /// <summary>Error log as an opaque encrypted container
        /// (e.stc): read-decrypt, append, trim, re-encrypt. The
        /// same lines are mirrored readable in log.log, the one
        /// understandable log name the owner allows.</summary>
        private void AppendErrorsEncrypted(string content)
        {
            var existing = SecSt.Read(_errorsLogPath,
                Path.Combine(_logDir, LegacyErrorsLogFileName)) ?? string.Empty;
            var combined = existing + content;
            const int maxChars = 4 * 1024 * 1024;
            if (combined.Length > maxChars)
                combined = combined[^maxChars..];
            SecSt.Write(_errorsLogPath, combined,
                Path.Combine(_logDir, LegacyErrorsLogFileName));
        }

        private static void WritePhysical(
            string path,
            string content)
        {
            Directory.CreateDirectory(
                Path.GetDirectoryName(path)!);

            TrimIfTooLarge(path);

            using var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite,
                bufferSize: 4096,
                options: FileOptions.WriteThrough);

            using var writer =
                new StreamWriter(
                    stream,
                    Utf8NoBom);

            writer.Write(content);
            writer.Flush();

            stream.Flush(
                flushToDisk: true);
        }

        // ================================================================
        // Log rotation
        // ================================================================

        private static void TrimIfTooLarge(
            string path)
        {
            try
            {
                var info = new FileInfo(path);

                if (!info.Exists ||
                    info.Length < MaxLogFileBytes)
                {
                    return;
                }

                var lines =
                    File.ReadAllLines(
                        path,
                        Utf8NoBom);

                if (lines.Length < 100)
                {
                    return;
                }

                var dropCount =
                    Math.Max(
                        1,
                        (int)(lines.Length * TrimFraction));

                var kept =
                    lines.Skip(dropCount);

                var marker =
                    $"[{AppClock.LocalNow:yyyy-MM-dd HH:mm:ss.fff}] " +
                    "[SYSTEM] " +
                    "[LogRotation] " +
                    "[Company=-] " +
                    "[User=-] " +
                    $"--- Removed oldest {dropCount} lines because the log exceeded " +
                    $"{MaxLogFileBytes / (1024 * 1024)} MB " +
                    $"(previous size: {info.Length / 1024} KB) ---" +
                    Environment.NewLine;

                File.WriteAllLines(
                    path,
                    new[] { marker }.Concat(kept),
                    Utf8NoBom);
            }
            catch
            {
                // Rotation must never crash logging.
            }
        }
    }

    // ========== SqliteSchemaBootstrapper.cs ==========
internal static class SqliteSchemaBootstrapper
{
    // Schema/permission validation is synchronous SQLite work (hundreds of
    // seed checks on first pass). Callers on the UI thread must use this
    // wrapper so a company save/open never freezes the window.
    private static readonly object EnsureGate = new();

    public static Task EnsureDatabaseAsync(string connectionString)
        => Task.Run(() => EnsureDatabase(connectionString));

    public static void EnsureDatabase(string connectionString)
    {
        // Concurrent schema/permission seeding from company open,
        // edit-save and badge paths collided as "database schema
        // is locked" (Man log 2026-12-25). Serialize in-process.
        lock (EnsureGate)
            EnsureDatabaseCore(connectionString);
    }

    private static void EnsureDatabaseCore(string connectionString)
    {
        // Startup schema/seed provisioning: must run so an
        // existing company can open read-only (slice E allowlist).
        using var system = WriteGate.SystemScope("startup schema bootstrap");
        var normalized = DatabaseRuntime.NormalizeSqliteConnectionString(connectionString);
        var dataSource = DatabaseRuntime.GetSqliteDataSource(normalized);
        if (!string.IsNullOrWhiteSpace(dataSource)
            && !string.Equals(dataSource, ":memory:", StringComparison.Ordinal)
            && !dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var directory = Path.GetDirectoryName(dataSource);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
        }

        using var connection = new SqliteConnection(normalized);
        connection.Open();

        // Schema is provisioned exclusively by DBA migrations. This method only verifies
        // the baseline required by runtime data access; it never creates or drops tables.
        using (var schemaCheck = connection.CreateCommand())
        {
            schemaCheck.CommandText = """
                SELECT COUNT(*)
                FROM sqlite_master
                WHERE type = 'table'
                  AND name IN ('companies', 'users', 'fiscal_years', 'roles', 'permissions', 'user_roles', 'role_permissions', 'units_of_measure', 'item_classes', 'brands', 'products', 'journal_entries', 'journal_entry_lines', 'journal_audit_events', 'stock_balances', 'stock_movements')
                """;
            if (Convert.ToInt32(schemaCheck.ExecuteScalar() ?? 0, System.Globalization.CultureInfo.InvariantCulture) != 16)
                throw new InvalidOperationException(
                    "Core database schema is incomplete. Apply the SQLite migrations under dba/mig before opening the company database.");
        }

        // Enterprise permission schema (groups, user_permissions, expanded fields)
        EnsureEnterprisePermissionSchema(connection);
		// Warehouse schema is owned by MatRepo.Ensuring it here guarantees the
        // table exists before any dependent table (stock_balances,
        // stock_movements) is referenced at insert time.
        MatRepo.EnsureWarehouseSchema(connection);
    }

    // ═══════════════════════════════════════════════════════════════════
    // Enterprise Permission Schema Extension
    // ═══════════════════════════════════════════════════════════════════
    private sealed record PermissionSeed(
        string Code, string Name, string Group, string Feature,
        string Operation, int Order, bool Sensitive);

    private static void EnsureEnterprisePermissionSchema(SqliteConnection connection)
    {
        using (var schemaCheck = connection.CreateCommand())
        {
            schemaCheck.CommandText = """
                SELECT COUNT(*)
                FROM sqlite_master
                WHERE type = 'table'
                  AND name IN ('permission_groups', 'user_permissions')
                """;
            if (Convert.ToInt32(schemaCheck.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 2)
                throw new InvalidOperationException(
                    "Permission schema is incomplete. Apply the SQLite migrations under dba/mig.");
        }

        var groups = new (string Code, string Ar, string En, int Order)[]
        {
            ("SYSTEM", "System", "System", 1),
            ("COMPANY", "Companies", "Companies", 2),
            ("INVENTORY", "Inventory", "Inventory", 3),
            ("ACCOUNTING", "Accounting", "Accounting", 4),
            ("VOUCHERS", "Vouchers", "Vouchers", 5),
            ("SALES", "Sales", "Sales", 6),
            ("PURCHASING", "Purchasing", "Purchasing", 7),
            ("POS", "Point of Sale", "Point of Sale", 8),
            ("CUSTOMERS", "Customers", "Customers", 9),
            ("REPRESENTATIVES", "Representatives", "Representatives", 10),
            ("MANUFACTURING", "Manufacturing", "Manufacturing", 11),
            ("BANKING", "Banking", "Banking", 12),
            ("DELIVERY", "Delivery", "Delivery", 13),
            ("REPORTING", "Reports", "Reports", 14),
            ("DATA", "Data", "Data", 15),
            ("BACKUP", "Backup", "Backup", 16),
            ("AUDIT", "Audit", "Audit", 17),
            ("LICENSING", "Licensing", "Licensing", 18),
            ("UPDATES", "Updates", "Updates", 19),
            ("AI", "AI", "AI", 20),
            ("HELP", "Help", "Help", 21),
            ("HR", "Human Resources", "Human Resources", 22),
            ("QUALITY", "Quality", "Quality", 23),
            ("ASSETS", "Fixed Assets", "Fixed Assets", 24),
            ("PROJECTS", "Projects", "Projects", 25),
            ("DOCUMENTS", "Documents", "Documents", 26)
        };

        var protectedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            PermCat.Company.Create, PermCat.Company.Update, PermCat.Company.Delete,
            PermCat.System.UsersView, PermCat.System.UsersCreate, PermCat.System.UsersUpdate,
            PermCat.System.UsersDisable, PermCat.System.UsersDelete,
            PermCat.System.RolesView, PermCat.System.RolesCreate, PermCat.System.RolesUpdate, PermCat.System.RolesDelete,
            PermCat.System.PermissionsView, PermCat.System.PermissionsManage, PermCat.System.PermissionTemplatesManage,
            PermCat.System.Admin, PermCat.System.FiscalRollForward,
            PermCat.System.PeriodClose, PermCat.System.PeriodReopen,
            // Legacy spellings of the same protected capabilities.
            "COMPANY_CREATE", "COMPANY_EDIT", "COMPANY_DELETE",
            "USER_VIEW", "USER_CREATE", "USER_EDIT", "USER_DELETE",
            "ROLE_VIEW", "ROLE_EDIT", "PERMISSION_VIEW", "SYS.ADMIN"
        };

        var groupByPrefix = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SYS"] = "SYSTEM", ["ORG"] = "COMPANY", ["INV"] = "INVENTORY", ["ACC"] = "ACCOUNTING",
            ["VCH"] = "VOUCHERS", ["SALES"] = "SALES", ["PURCH"] = "PURCHASING", ["POS"] = "POS",
            ["CRM"] = "CUSTOMERS", ["REP"] = "REPRESENTATIVES", ["MFG"] = "MANUFACTURING",
            ["BANK"] = "BANKING", ["DELIVERY"] = "DELIVERY", ["REPORT"] = "REPORTING", ["DATA"] = "DATA",
            ["BACKUP"] = "BACKUP", ["AUDIT"] = "AUDIT", ["LIC"] = "LICENSING", ["UPDATE"] = "UPDATES",
            ["AI"] = "AI", ["HELP"] = "HELP",
            ["HR"] = "HR", ["QUALITY"] = "QUALITY", ["AST"] = "ASSETS", ["PRJ"] = "PROJECTS",
            ["DOC"] = "DOCUMENTS"
        };

        var desired = new List<PermissionSeed>();
        var order = 0;
        foreach (var code in PermCat.All)
        {
            var parts = code.Split('.', StringSplitOptions.RemoveEmptyEntries);
            var prefix = parts.ElementAtOrDefault(0) ?? "SYS";
            var feature = parts.ElementAtOrDefault(1) ?? prefix;
            var operation = parts.ElementAtOrDefault(2)
                ?? (feature is "ADMIN" or "MAINTENANCE" ? "MANAGE" : "VIEW");
            var group = groupByPrefix.TryGetValue(prefix, out var gc) ? gc : "SYSTEM";
            var name = $"{feature.Replace('_', ' ')} - {operation.Replace('_', ' ')}";
            var sensitive = protectedCodes.Contains(code)
                || operation is "DELETE" or "REVERSE" or "POST" or "MANAGE" or "RESTORE" or "REOPEN" or "OVERRIDE"
                or "FIELDS" or "ACCOUNT";
            desired.Add(new PermissionSeed(
                code, name, group, feature, operation, ++order, sensitive));
        }

        // Login calls this on every sign-in. When the catalog and the
        // baseline role grants already match, return without a single
        // write: re-seeding hundreds of rows in autocommit was the
        // login-slowness regression (one fsync per row).
        if (PermissionSeedIsCurrent(connection, groups, desired, protectedCodes))
            return;

        using var transaction = connection.BeginTransaction();
        foreach (var g in groups)
            Execute(connection, transaction,
                """
                INSERT INTO permission_groups(group_code,name_ar,name_en,display_order)
                VALUES($c,$a,$e,$o)
                ON CONFLICT(group_code) DO UPDATE SET
                    name_ar = excluded.name_ar,
                    name_en = excluded.name_en,
                    display_order = excluded.display_order;
                """,
                ("$c", g.Code), ("$a", g.Ar), ("$e", g.En), ("$o", g.Order));

        foreach (var seed in desired)
            Execute(connection, transaction, """
                INSERT INTO permissions(
                    permission_code, permission_name, group_code, feature_code, operation_code,
                    name_ar, name_en, description, display_order, is_sensitive)
                VALUES($c, $n, $g, $f, $o, $ar, $en, $d, $ord, $sens)
                ON CONFLICT(permission_code) DO UPDATE SET
                    permission_name = excluded.permission_name,
                    group_code = excluded.group_code,
                    feature_code = excluded.feature_code,
                    operation_code = excluded.operation_code,
                    name_ar = excluded.name_ar,
                    name_en = excluded.name_en,
                    description = excluded.description,
                    display_order = excluded.display_order,
                    is_sensitive = excluded.is_sensitive,
                    is_active = 1;
                """,
                ("$c", seed.Code), ("$n", seed.Name), ("$g", seed.Group),
                ("$f", seed.Feature), ("$o", seed.Operation),
                ("$ar", seed.Name), ("$en", seed.Name),
                ("$d", "Enterprise application permission"),
                ("$ord", seed.Order), ("$sens", seed.Sensitive ? 1 : 0));

        var protectedList = protectedCodes.OrderBy(c => c, StringComparer.Ordinal).ToArray();
        var protectedSql = string.Join(", ", protectedList.Select(c => "'" + c.Replace("'", "''") + "'"));
        var catalogSql = string.Join(", ",
            desired.Select(s => "'" + s.Code.Replace("'", "''") + "'"));

        // Baseline grants are enforced with targeted deletes only:
        // custom grants an administrator added to these roles survive,
        // while protected grants never reach ROLE_USER and non-view
        // catalog grants never reach ROLE_VIEWER.
        Execute(connection, transaction, $"""
            DELETE FROM role_permissions
            WHERE role_id IN (SELECT role_id FROM roles WHERE role_code='ROLE_USER')
              AND permission_id IN (
                  SELECT permission_id FROM permissions
                  WHERE permission_code IN ({protectedSql}));

            INSERT OR IGNORE INTO role_permissions(role_id, permission_id)
            SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
            WHERE r.role_code='ROLE_USER' AND p.is_active=1
              AND p.permission_code IN ({catalogSql})
              AND p.permission_code NOT IN ({protectedSql});

            DELETE FROM role_permissions
            WHERE role_id IN (SELECT role_id FROM roles WHERE role_code='ROLE_VIEWER')
              AND permission_id IN (
                  SELECT permission_id FROM permissions
                  WHERE permission_code IN ({catalogSql})
                    AND NOT (operation_code='VIEW'
                             OR permission_code IN ('REPORT.VIEW','AUDIT.VIEW')));

            INSERT OR IGNORE INTO role_permissions(role_id, permission_id)
            SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
            WHERE r.role_code='ROLE_VIEWER' AND p.is_active=1
              AND p.permission_code IN ({catalogSql})
              AND (p.operation_code='VIEW'
                   OR p.permission_code IN ('REPORT.VIEW','AUDIT.VIEW'));

            INSERT OR IGNORE INTO role_permissions(role_id, permission_id)
            SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
            WHERE r.role_code='ROLE_ADMINISTRATOR' AND p.is_active=1
              AND p.permission_code IN ({catalogSql});
            """);

        transaction.Commit();
    }

    private static bool PermissionSeedIsCurrent(
        SqliteConnection connection,
        (string Code, string Ar, string En, int Order)[] groups,
        List<PermissionSeed> desired,
        HashSet<string> protectedCodes)
    {
        var existingGroups = new Dictionary<string, (string Ar, string En, long Order)>(
            StringComparer.OrdinalIgnoreCase);
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT group_code, name_ar, name_en, display_order FROM permission_groups";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                existingGroups[reader.GetString(0)] = (
                    reader.IsDBNull(1) ? "" : reader.GetString(1),
                    reader.IsDBNull(2) ? "" : reader.GetString(2),
                    reader.IsDBNull(3) ? -1 : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture));
        }
        foreach (var g in groups)
            if (!existingGroups.TryGetValue(g.Code, out var found)
                || found.Ar != g.Ar || found.En != g.En || found.Order != g.Order)
                return false;

        var existing = new Dictionary<string, PermissionSeed>(StringComparer.OrdinalIgnoreCase);
        var active = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT permission_code, permission_name, group_code, feature_code,
                       operation_code, name_ar, name_en, description,
                       display_order, is_sensitive, is_active
                FROM permissions
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                string Text(int i) => reader.IsDBNull(i) ? "" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
                var code = Text(0);
                if (Text(5) != Text(1) || Text(6) != Text(1)
                    || Text(7) != "Enterprise application permission")
                    continue;
                existing[code] = new PermissionSeed(
                    code, Text(1), Text(2), Text(3), Text(4),
                    reader.IsDBNull(8) ? -1 : Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
                    !reader.IsDBNull(9) && Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture) != 0);
                active[code] = !reader.IsDBNull(10)
                    && Convert.ToInt32(reader.GetValue(10), CultureInfo.InvariantCulture) != 0;
            }
        }
        foreach (var seed in desired)
            if (!existing.TryGetValue(seed.Code, out var found)
                || found != seed
                || !active.TryGetValue(seed.Code, out var isActive) || !isActive)
                return false;

        var roles = new List<(string Id, string Code)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT role_id, role_code FROM roles " +
                "WHERE role_code IN ('ROLE_USER','ROLE_VIEWER','ROLE_ADMINISTRATOR')";
            using var reader = command.ExecuteReader();
            while (reader.Read())
                roles.Add((
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "",
                    reader.GetString(1)));
        }
        if (roles.Count == 0)
            return true;

        var grants = roles.ToDictionary(
            r => r.Id, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT rp.role_id, p.permission_code
                FROM role_permissions rp
                JOIN permissions p ON p.permission_id = rp.permission_id
                WHERE rp.role_id IN (
                    SELECT role_id FROM roles
                    WHERE role_code IN ('ROLE_USER','ROLE_VIEWER','ROLE_ADMINISTRATOR'))
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var roleId = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
                if (grants.TryGetValue(roleId, out var set))
                    set.Add(reader.GetString(1));
            }
        }

        var catalog = new HashSet<string>(
            desired.Select(s => s.Code), StringComparer.OrdinalIgnoreCase);
        foreach (var (roleId, roleCode) in roles)
        {
            var granted = grants[roleId];
            foreach (var seed in desired)
            {
                var viewerBaseline = seed.Operation == "VIEW"
                    || seed.Code is "REPORT.VIEW" or "AUDIT.VIEW";
                var required = roleCode switch
                {
                    "ROLE_USER" => !protectedCodes.Contains(seed.Code),
                    "ROLE_VIEWER" => viewerBaseline,
                    _ => true
                };
                if (required && !granted.Contains(seed.Code))
                    return false;
                if (!required && granted.Contains(seed.Code))
                    return false;
            }
            if (roleCode == "ROLE_USER"
                && granted.Any(code => protectedCodes.Contains(code)))
                return false;
            if (roleCode == "ROLE_VIEWER"
                && granted.Any(code => catalog.Contains(code)
                    && !(desired.First(s => s.Code.Equals(code, StringComparison.OrdinalIgnoreCase)).Operation == "VIEW"
                         || code is "REPORT.VIEW" or "AUDIT.VIEW")))
                return false;
        }
        return true;
    }

    // ═══════════════════════════════════════════════════════════════════
    // Helper: add column if not exists (migration-safe)
    // ═══════════════════════════════════════════════════════════════════
    private static void Execute(
        SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object Value)[] values)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}

}
