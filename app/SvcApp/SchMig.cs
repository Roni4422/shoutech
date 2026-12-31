#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;

using ShouTech.Domain;
using ShouTech.Infrastructure;
namespace ShouTech.App.Services;

/// <summary>
/// Applies ordered SQL migrations from dba/mig/{sqlite|postgresql} to a company database.
/// Provider-specific: SQLite files are never executed against PostgreSQL and vice versa.
/// </summary>
public static class SchemaMigrator
{
    public sealed class MigrationResult
    {
        public bool Success { get; init; }
        public string Provider { get; init; } = "";
        public int AppliedCount { get; init; }
        public int SkippedCount { get; init; }
        public string Message { get; init; } = "";
        public string? FailedMigrationId { get; init; }
        /// <summary>Catalog code when the failure is a known
        /// AppError (e.g. CO-3014 locked company database), so the
        /// UI shows the localized numbered message, not raw text.</summary>
        public string? ErrorCode { get; init; }
    }

    public static string NormalizeProvider(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            throw new NotSupportedException("A database provider must be selected.");
        var p = provider.Trim().ToLowerInvariant();
        return p switch
        {
            "sqlite" or "sqlite3" => "sqlite",
            "pg" or "postgres" or "postgresql" or "npgsql" => "postgresql",
            _ => throw new NotSupportedException(
                $"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
        };
    }

    public static string? FindRepositoryRoot(string? startDirectory = null)
    {
        var dir = new DirectoryInfo(
            string.IsNullOrWhiteSpace(startDirectory)
                ? AppContext.BaseDirectory
                : startDirectory);

        // Prefer explicit layout next to the executable (published / bin output with linked migrations).
        var baseDir = AppContext.BaseDirectory;
        if (Directory.Exists(Path.Combine(baseDir, "dba", "mig"))
            || ProtPack.Contains("dba/mig/sqlite/sys.sql"))
            return baseDir;

        while (dir != null)
        {
            var mig = Path.Combine(dir.FullName, "dba", "mig");
            if (Directory.Exists(mig))
                return dir.FullName;
            dir = dir.Parent;
        }

        return null;
    }

    public static string ResolveMigrationDirectory(string provider)
    {
        var root = FindRepositoryRoot()
            ?? FindRepositoryRoot(Directory.GetCurrentDirectory())
            ?? throw new InvalidOperationException(
                "Repository root with dba/mig was not found. Deploy dba/mig next to the application or run from the repository.");

        var normalized = NormalizeProvider(provider);
        var path = Path.Combine(root, "dba", "mig", normalized);
        // Packed bundle: the folder itself need not exist.
        if (!Directory.Exists(path) && !ProtPack.Contains($"dba/mig/{normalized}/sys.sql"))
            throw new DirectoryNotFoundException($"Migration directory not found: {path}");
        return path;
    }

    public static async Task<MigrationResult> ApplyAllAsync(
        string provider,
        string connectionString,
        CancellationToken cancellationToken = default)
    {
        // Migrations/seed must run so an existing company can open
        // read-only under an expired license (slice E allowlist).
        using var system = WriteGate.SystemScope("schema migration");
        // A transient schema lock (Man 2026-12-31: login-open
        // showed raw "database schema is locked" after 1-2 minutes,
        // then login proceeded anyway) must never surface as a
        // false failure: clear pooled connections that may hold
        // the schema, retry silently a bounded number of times,
        // and only then report the numbered locked-company code.
        for (var attempt = 1; ; attempt++)
        {
            var result = await ApplyAllCoreAsync(provider, connectionString, cancellationToken)
                .ConfigureAwait(false);
            if (result.Success || !IsLockedResult(result))
                return result;
            if (attempt >= 6)
                return new MigrationResult
                {
                    Success = false,
                    Provider = result.Provider,
                    ErrorCode = ErrorCodes.CompanyDatabaseLocked,
                    Message = "Company database is locked by another connection or copy of ShouTech."
                };
            try { SqliteConnection.ClearAllPools(); }
            catch (Exception poolEx)
            {
                AppHost.Errors.Report(ErrorCodes.MigrationFailed, poolEx,
                    "SchMig.ApplyAllAsync.ClearPools");
            }
            await Task.Delay(250 * attempt, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsLockedResult(MigrationResult result)
        => result.Message.Contains("locked", StringComparison.OrdinalIgnoreCase)
           || result.Message.Contains("busy", StringComparison.OrdinalIgnoreCase);

    private static async Task<MigrationResult> ApplyAllCoreAsync(
        string provider,
        string connectionString,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeProvider(provider);
        if (string.IsNullOrWhiteSpace(connectionString))
            return new MigrationResult
            {
                Success = false,
                Provider = normalized,
                Message = "Connection string is required to apply schema migrations."
            };

        try
        {
            var directory = ResolveMigrationDirectory(normalized);
            var migrations = MigrationBundleReader.Load(directory);
            MigrationBundleReader.ValidateManifest(directory, normalized, migrations);

            // Keep desktop startup behavior aligned with SqlMigrator. Reject
            // case-insensitive path collisions before opening the company DB.
            var duplicateMigrationIds = migrations
                .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (duplicateMigrationIds.Length > 0)
            {
                return new MigrationResult
                {
                    Success = false,
                    Provider = normalized,
                    Message = "Duplicate migration IDs were discovered (IDs are case-insensitive): " +
                        string.Join(", ", duplicateMigrationIds)
                };
            }

            if (migrations.Count == 0)
            {
                return new MigrationResult
                {
                    Success = false,
                    Provider = normalized,
                    Message = $"No SQL migrations found in {directory}."
                };
            }

            // Database encryption (stage 5, owner 2026-12-30): a
            // managed company SQLite database (under the Database
            // folder, or SHOUTECH_DB_ENCRYPTION=on) is encrypted
            // before migrations touch it — existing plaintext files
            // migrate with a pre-migration backup and count
            // verification inside DbEnc; temp/test databases outside
            // the managed folder are left plaintext.
#if !SHOUTECH_DATABASE_ONLY
            if (normalized == "sqlite")
            {
                var ds = DatabaseRuntime.GetSqliteDataSource(connectionString);
                var managed = ds is not null && ds != ":memory:"
                    && (SafeDir.IsProtectedPath(ds)
                        || string.Equals(Environment.GetEnvironmentVariable(
                            "SHOUTECH_DB_ENCRYPTION"), "on",
                            StringComparison.OrdinalIgnoreCase));
                if (managed)
                {
                    var enc = DbEnc.EnsureEncrypted(ds!);
                    if (enc.Migrated)
                        AppHost.Logging.LogInfo("SchMig",
                            $"Company database encrypted ({enc.TableCount} tables, {enc.RowCount} rows); " +
                            $"pre-migration backup: {enc.PreMigrationBackup}");
                }
            }
#endif

            await using var connection = CreateConnection(normalized, connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            if (normalized == "sqlite")
            {
                // Bounded wait for a competing writer instead of
                // the multi-minute default stall Man saw.
                await using var pragma = connection.CreateCommand();
                pragma.CommandText = "PRAGMA busy_timeout = 5000;";
                await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await using var migrationLock = await MigrationLock.AcquireAsync(
                normalized, connectionString, connection, cancellationToken).ConfigureAwait(false);

            // Fast probe first (Man live 2026-12-31: minutes of
            // waiting opening a company): when the ledger already
            // records every shipped migration, opening must be a
            // read-only check. The old order ran the history-table
            // DDL (a schema WRITE) on every open before reading
            // the ledger, so each open fought every other
            // connection for the schema lock. Read the ledger
            // first; only a missing ledger or pending migrations
            // take the DDL path. Checksum validation below still
            // runs in full on the fast path — nothing is trusted
            // on count alone.
            Dictionary<string, string>? applied = null;
            try
            {
                applied = await ReadAppliedAsync(connection, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsMissingLedger(ex))
            {
                applied = null;
            }
            if (applied is null)
            {
                await EnsureHistoryTableAsync(connection, normalized, migrations, cancellationToken).ConfigureAwait(false);
                applied = await ReadAppliedAsync(connection, cancellationToken).ConfigureAwait(false);
            }
            var unknownApplied = MigrationBundleReader.UnknownAppliedIds(migrations, applied.Keys);
            if (unknownApplied.Count > 0)
            {
                return new MigrationResult
                {
                    Success = false,
                    Provider = normalized,
                    FailedMigrationId = unknownApplied[0],
                    Message =
                        "The company database records migrations this ShouTech build does not ship: " +
                        string.Join(", ", unknownApplied) +
                        ". It may come from a newer or different build. " +
                        "Refusing to open or downgrade it automatically."
                };
            }
            if (applied.Count == 0 &&
                await HasExistingApplicationSchemaAsync(connection, normalized, cancellationToken).ConfigureAwait(false))
            {
                return new MigrationResult
                {
                    Success = false,
                    Provider = normalized,
                    Message = "An existing application schema has no migration history. Refusing to reapply migrations automatically. Verify the schema and establish a baseline with the administrative SqlMigrator before starting the application."
                };
            }

            // Validate every applied checksum BEFORE applying anything
            // (or dropping audit triggers): a tampered/foreign ledger
            // entry late in the chain must not let earlier pending
            // migrations mutate the company database first.
            foreach (var migration in migrations)
            {
                if (applied.TryGetValue(migration.Id, out var appliedHash) &&
                    !migration.MatchesHash(appliedHash))
                {
                    return new MigrationResult
                    {
                        Success = false,
                        Provider = normalized,
                        FailedMigrationId = migration.Id,
                        Message =
                            $"Migration checksum mismatch: {migration.Id}. Applied migrations must be immutable; add a new migration instead. No migrations were applied."
                    };
                }
            }

            if (migrations.All(m => applied.ContainsKey(m.Id)))
            {
                return new MigrationResult
                {
                    Success = true,
                    Provider = normalized,
                    AppliedCount = 0,
                    SkippedCount = migrations.Count,
                    Message =
                        $"Schema already current for {normalized}. Skipped={migrations.Count}, Total={migrations.Count}."
                };
            }

            // Pending work exists: make sure the ledger table is
            // the canonical one before recording into it.
            await EnsureHistoryTableAsync(connection, normalized, migrations, cancellationToken).ConfigureAwait(false);

            var appliedCount = 0;
            var skippedCount = 0;

            // The recycle-bin audit triggers are app-generated and snapshot
            // every column of their table. A pending migration that drops a
            // column would be refused while such a trigger still references
            // it, so drop the generated triggers before applying anything;
            // RecycleBinSvc recreates them against the migrated schema.
            if (normalized == "sqlite" && migrations.Any(m => !applied.ContainsKey(m.Id)))
                await DropSqliteAuditTriggersAsync(connection, cancellationToken).ConfigureAwait(false);

            foreach (var migration in migrations)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (applied.TryGetValue(migration.Id, out var existingHash))
                {
                    if (!migration.MatchesHash(existingHash))
                    {
                        return new MigrationResult
                        {
                            Success = false,
                            Provider = normalized,
                            AppliedCount = appliedCount,
                            SkippedCount = skippedCount,
                            FailedMigrationId = migration.Id,
                            Message =
                                $"Migration checksum mismatch: {migration.Id}. Applied migrations must be immutable; add a new migration instead."
                        };
                    }

                    skippedCount++;
                    continue;
                }

                await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (normalized == "sqlite")
                        await ExecuteSqliteMigrationAsync(connection, migration.Sql, transaction, cancellationToken)
                            .ConfigureAwait(false);
                    else
                    {
                        await using var command = connection.CreateCommand();
                        command.Transaction = transaction;
                        command.CommandTimeout = 600;
                        command.CommandText = migration.Sql;
                        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await RecordMigrationAsync(connection, migration, transaction, cancellationToken)
                        .ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    appliedCount++;
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.MigrationFailed, ex, "SchMig.ApplyAllAsync");
                    try { await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false); } catch (Exception exL174) {
                        AppHost.Errors.Report(ErrorCodes.MigrationFailed, exL174, "SchMig.ApplyAllAsync"); /* ignore */ }
                    return new MigrationResult
                    {
                        Success = false,
                        Provider = normalized,
                        AppliedCount = appliedCount,
                        SkippedCount = skippedCount,
                        FailedMigrationId = migration.Id,
                        Message = $"Failed applying migration {migration.Id}: {ex.Message}"
                    };
                }
            }

            return new MigrationResult
            {
                Success = true,
                Provider = normalized,
                AppliedCount = appliedCount,
                SkippedCount = skippedCount,
                Message =
                    $"Schema migrations completed for {normalized}. Applied={appliedCount}, Skipped={skippedCount}, Total={migrations.Count}."
            };
        }
        catch (Exception ex)
        {
            var appError = ex as AppError;
            AppHost.Errors.Report(appError?.Code ?? ErrorCodes.MigrationFailed,
                ex, "SchMig.ApplyAllAsync");
            return new MigrationResult
            {
                Success = false,
                Provider = normalized,
                ErrorCode = appError?.Code,
                Message = appError?.Message ?? $"Schema migration failed: {ex.Message}"
            };
        }
    }

    private static DbConnection CreateConnection(string provider, string connectionString)
    {
        if (provider == "postgresql")
            return new GuardedPgConnection(connectionString);

        return new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
    }

    private static bool IsMissingLedger(Exception ex) =>
        ex.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("schema_migrations", StringComparison.OrdinalIgnoreCase)
            && (ex.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("undefined_table", StringComparison.OrdinalIgnoreCase));

    private static async Task EnsureHistoryTableAsync(
        DbConnection connection,
        string provider,
        IReadOnlyList<MigrationBundleReader.Migration> migrations,
        CancellationToken cancellationToken)
    {
        // The migration ledger is schema and must have one canonical owner:
        // the provider-specific bootstrap SQL under dba/mig. Keep this runner
        // aligned with the standalone SqlMigrator so desktop startup and
        // administrative migration runs cannot drift.
        // CREATE TABLE IF NOT EXISTS is still DDL and takes a
        // schema lock even when nothing is pending: on login-open
        // of a fully migrated company it produced the false
        // "database schema is locked" failure (Man 2026-12-31).
        // Only run it when the ledger is actually missing.
        if (provider == "sqlite")
        await using (var probe = connection.CreateCommand())
        {
            probe.CommandText =
                "SELECT COUNT(1) FROM sqlite_master WHERE type='table' AND name='schema_migrations'";
            try
            {
                var existing = Convert.ToInt64(
                    await probe.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    System.Globalization.CultureInfo.InvariantCulture);
                if (existing > 0)
                    return;
            }
            catch (Exception probeEx) when (probeEx is not OperationCanceledException)
            {
                AppHost.Errors.Report(ErrorCodes.MigrationFailed, probeEx,
                    "SchMig.EnsureHistoryTable.Probe");
            }
        }
        var history = MigrationBundleReader.FindHistory(migrations);
        await using var command = connection.CreateCommand();
        command.CommandText = history.Sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> HasExistingApplicationSchemaAsync(
        DbConnection connection,
        string provider,
        CancellationToken cancellationToken)
    {
        var sql = provider switch
        {
            "sqlite" => "SELECT 1 FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name <> 'schema_migrations' LIMIT 1",
            "postgresql" => "SELECT 1 FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_name <> 'schema_migrations' LIMIT 1",
            _ => throw new InvalidOperationException("Unsupported database provider.")
        };

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is not null && value != DBNull.Value;
    }

    private static async Task<Dictionary<string, string>> ReadAppliedAsync(
        DbConnection connection,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT migration_id, checksum FROM schema_migrations";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
            var checksum = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            if (id.Length == 0 || checksum.Length == 0)
                throw new InvalidDataException(
                    "Migration history contains an empty migration ID or checksum.");
            if (!result.TryAdd(id, checksum))
                throw new InvalidDataException(
                    $"Migration history contains duplicate ID '{id}'.");
        }
        return result;
    }

    private static async Task RecordMigrationAsync(
        DbConnection connection,
        MigrationBundleReader.Migration migration,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO schema_migrations (migration_id, checksum) VALUES (@id, @checksum)";
        var p1 = command.CreateParameter();
        p1.ParameterName = "@id";
        p1.Value = migration.Id;
        command.Parameters.Add(p1);
        var p2 = command.CreateParameter();
        p2.ParameterName = "@checksum";
        p2.Value = migration.Hash;
        command.Parameters.Add(p2);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExecuteSqliteMigrationAsync(
        DbConnection connection,
        string sql,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        var lines = sql.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var pending = new StringBuilder();

        async Task FlushPendingAsync()
        {
            var batch = pending.ToString();
            pending.Clear();
            if (string.IsNullOrWhiteSpace(batch))
                return;

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 600;
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            const string missingDirective = "-- @if-column-missing ";
            const string existsDirective = "-- @if-column-exists ";
            var runWhenMissing = line.StartsWith(missingDirective, StringComparison.OrdinalIgnoreCase);
            var runWhenExists = line.StartsWith(existsDirective, StringComparison.OrdinalIgnoreCase);
            if (!runWhenMissing && !runWhenExists)
            {
                pending.AppendLine(lines[i]);
                continue;
            }

            await FlushPendingAsync().ConfigureAwait(false);

            var target = line[(runWhenMissing ? missingDirective : existsDirective).Length..].Trim();
            var parts = target.Split('.', StringSplitOptions.TrimEntries);
            if (parts.Length != 2
                || !Regex.IsMatch(parts[0], "^[A-Za-z_][A-Za-z0-9_]*$")
                || !Regex.IsMatch(parts[1], "^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new InvalidOperationException(
                    $"Invalid SQLite conditional-column directive: {target}");

            var statement = new StringBuilder();
            var terminated = false;
            while (i + 1 < lines.Length &&
                   !lines[i + 1].TrimStart().StartsWith(missingDirective, StringComparison.OrdinalIgnoreCase) &&
                   !lines[i + 1].TrimStart().StartsWith(existsDirective, StringComparison.OrdinalIgnoreCase))
            {
                i++;
                statement.AppendLine(lines[i]);
                if (lines[i].Contains(';'))
                {
                    terminated = true;
                    break;
                }
            }

            if (!terminated)
                throw new InvalidOperationException(
                    $"Conditional SQLite migration statement for {target} is missing a semicolon.");

            var columnExists = await SqliteColumnExistsAsync(
                    connection, transaction, parts[0], parts[1], cancellationToken).ConfigureAwait(false);
            if (columnExists == runWhenExists)
            {
                await using var alter = connection.CreateCommand();
                alter.Transaction = transaction;
                alter.CommandTimeout = 600;
                alter.CommandText = statement.ToString();
                await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await FlushPendingAsync().ConfigureAwait(false);
    }

    private static async Task DropSqliteAuditTriggersAsync(
        DbConnection connection,
        CancellationToken cancellationToken)
    {
        var names = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT name FROM sqlite_master WHERE type = 'trigger' " +
                "AND (name LIKE 'trg_audit_soft_delete_%' OR name LIKE 'trg_audit_hard_delete_%')";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                names.Add(reader.GetString(0));
        }

        foreach (var name in names)
        {
            await using var drop = connection.CreateCommand();
            drop.CommandText = $"DROP TRIGGER IF EXISTS {SqlIdentifier.Quote(name)}";
            await drop.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<bool> SqliteColumnExistsAsync(
        DbConnection connection,
        DbTransaction transaction,
        string table,
        string column,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Phase 4: identifier validated + quoted via the shared SqlIdentifier helper.
        command.CommandText = $"PRAGMA table_info({SqlIdentifier.Quote(table)})";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var name = reader.GetString(1);
            if (string.Equals(name, column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
