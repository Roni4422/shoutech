using System.Data.Common;
using System.Text;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Infrastructure;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        SQLitePCL.Batteries_V2.Init(); // SQLite3 Multiple Ciphers engine (stage 5)
        var options = ParseArgs(args);
        var provider = NormalizeProvider(options.Provider
            ?? Environment.GetEnvironmentVariable("SHOUTECH_DB_PROVIDER")
            ?? "sqlite");
        var connectionString = options.ConnectionString
            ?? Environment.GetEnvironmentVariable("SHOUTECH_CONNECTION_STRING")
            ?? Environment.GetEnvironmentVariable("SHOUTECH_DB_CONNECTION");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("Connection string is required. Use --connection or SHOUTECH_CONNECTION_STRING.");
            return 2;
        }

        var repoRoot = FindRepositoryRoot(AppContext.BaseDirectory);
        if (repoRoot is null)
        {
            Console.Error.WriteLine("Repository root not found (expected dba/mig). Run this tool from the repository build output.");
            return 2;
        }

        var migrationDirectory = ResolveMigrationDirectory(repoRoot, provider);
        if (!Directory.Exists(migrationDirectory))
        {
            Console.Error.WriteLine($"No migration directory exists for provider '{provider}': {migrationDirectory}");
            return 2;
        }

        var migrations = MigrationBundleReader.Load(migrationDirectory);
        MigrationBundleReader.ValidateManifest(migrationDirectory, provider, migrations);

        // Migration IDs are original filenames embedded in bundles. Reject case-insensitive collisions
        // before opening the database so Windows and Linux discover the same set.
        var duplicateMigrationIds = migrations
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (duplicateMigrationIds.Length > 0)
        {
            Console.Error.WriteLine(
                "Duplicate migration IDs were discovered (IDs are case-insensitive): " +
                string.Join(", ", duplicateMigrationIds));
            return 2;
        }

        if (migrations.Count == 0)
        {
            Console.WriteLine($"No SQL migrations found in {migrationDirectory}.");
            return 0;
        }

        Console.WriteLine($"Provider: {provider}");
        Console.WriteLine($"Migration directory: {migrationDirectory}");
        Console.WriteLine($"Discovered migrations: {migrations.Count}");
        if (options.DryRun)
        {
            foreach (var migration in migrations)
                Console.WriteLine(migration.Id);
            return 0;
        }

        try
        {
            await using var connection = CreateConnection(provider, connectionString);
            await connection.OpenAsync();
            await using var migrationLock = await MigrationLock.AcquireAsync(
                provider, connectionString, connection);
            await EnsureHistoryTableAsync(connection, migrations);

            var applied = await ReadAppliedAsync(connection);
            var unknownApplied = MigrationBundleReader.UnknownAppliedIds(migrations, applied.Keys);
            if (unknownApplied.Count > 0)
            {
                Console.Error.WriteLine(
                    "Unknown applied migrations this build does not ship: " +
                    string.Join(", ", unknownApplied) +
                    ". Refusing to migrate or downgrade this database automatically.");
                return 3;
            }
            var hasExistingSchema = await HasExistingApplicationSchemaAsync(connection, provider);
            if (options.BaselineExisting && applied.Count == 0)
            {
                if (!hasExistingSchema)
                {
                    Console.Error.WriteLine("Baseline refused: no existing application tables were detected. Run migrations normally on an empty database.");
                    return 2;
                }
                Console.WriteLine("Baseline mode: recording current migration files without executing them. Verify the existing schema before using this option.");
                foreach (var migration in migrations)
                    await RecordMigrationAsync(connection, migration, provider, transaction: null);
                Console.WriteLine("Baseline complete.");
                return 0;
            }
            if (applied.Count == 0 && hasExistingSchema)
            {
                Console.Error.WriteLine("An existing application schema has no migration history. To prevent unsafe reapplication, verify the schema and run with --baseline-existing, or migrate a disposable copy first.");
                return 4;
            }

            // Validate every applied checksum before applying anything:
            // a mismatch late in the chain must not let earlier pending
            // migrations mutate the database first.
            foreach (var migration in migrations)
            {
                if (applied.TryGetValue(migration.Id, out var appliedHash) &&
                    !migration.MatchesHash(appliedHash))
                {
                    Console.Error.WriteLine($"Migration checksum mismatch: {migration.Id}. Applied migrations must be immutable; add a new migration instead. No migrations were applied.");
                    return 3;
                }
            }

            // Upgrade-rehearsal support: stop after a named migration so
            // an old-schema database can be built and then upgraded by a
            // normal full run. Never a downgrade: migrations already
            // applied beyond the stop point are left untouched.
            var stopAfter = options.UpTo;
            if (stopAfter is not null &&
                !migrations.Any(m => string.Equals(m.Id, stopAfter, StringComparison.OrdinalIgnoreCase)))
            {
                Console.Error.WriteLine($"--up-to migration not found in the {provider} bundle: {stopAfter}");
                return 2;
            }

            // Keep aligned with SchemaMigrator: the app-generated recycle-bin
            // audit triggers snapshot every column, so drop them before
            // applying pending migrations that may drop columns. The app
            // recreates them against the migrated schema.
            if (provider == "sqlite" && migrations.Any(m => !applied.ContainsKey(m.Id)))
                await DropSqliteAuditTriggersAsync(connection);

            foreach (var migration in migrations)
            {
                if (stopAfter is not null &&
                    string.Compare(migration.Id, stopAfter, StringComparison.OrdinalIgnoreCase) > 0)
                {
                    Console.WriteLine($"STOP after {stopAfter} (--up-to rehearsal; {migration.Id} and later not applied).");
                    break;
                }
                if (applied.TryGetValue(migration.Id, out var existingHash))
                {
                    if (!migration.MatchesHash(existingHash))
                    {
                        Console.Error.WriteLine($"Migration checksum mismatch: {migration.Id}. Applied migrations must be immutable; add a new migration instead.");
                        return 3;
                    }
                    Console.WriteLine($"SKIP {migration.Id}");
                    continue;
                }

                Console.WriteLine($"APPLY {migration.Id}");
                await using var transaction = await connection.BeginTransactionAsync();
                try
                {
                    await using (var command = connection.CreateCommand())
                    {
                        command.Transaction = transaction;
                        command.CommandTimeout = 600;
                        if (provider == "sqlite")
                        {
                            await ExecuteSqliteMigrationAsync(connection, migration.Sql, transaction);
                        }
                        else
                        {
                            command.CommandText = migration.Sql;
                            await command.ExecuteNonQueryAsync();
                        }
                    }
                    await RecordMigrationAsync(connection, migration, provider, transaction);
                    await transaction.CommitAsync();
                    Console.WriteLine($"OK   {migration.Id}");
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }

            Console.WriteLine("Migration run completed successfully.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Migration failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static async Task ExecuteSqliteMigrationAsync(
        DbConnection connection, string sql, DbTransaction transaction)
    {
        // Execute preceding DDL before evaluating a conditional ADD COLUMN directive.
        // Otherwise a fresh database appears to lack columns declared earlier in the
        // same CREATE TABLE statement, causing the following ALTER TABLE to duplicate them.
        var lines = sql.Replace("\r\n", "\n").Split('\n');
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
            await command.ExecuteNonQueryAsync();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            const string missingDirective = "-- @if-column-missing ";
            const string existsDirective = "-- @if-column-exists ";
            var runWhenMissing = trimmed.StartsWith(missingDirective, StringComparison.OrdinalIgnoreCase);
            var runWhenExists = trimmed.StartsWith(existsDirective, StringComparison.OrdinalIgnoreCase);
            if (!runWhenMissing && !runWhenExists)
            {
                pending.AppendLine(lines[i]);
                continue;
            }

            await FlushPendingAsync();

            var target = trimmed[(runWhenMissing ? missingDirective : existsDirective).Length..].Trim();
            var parts = target.Split('.', StringSplitOptions.TrimEntries);
            if (parts.Length != 2
                || !System.Text.RegularExpressions.Regex.IsMatch(parts[0], "^[A-Za-z_][A-Za-z0-9_]*$")
                || !System.Text.RegularExpressions.Regex.IsMatch(parts[1], "^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new InvalidOperationException($"Invalid SQLite conditional-column directive: {target}");

            var statement = new StringBuilder();
            var terminated = false;
            while (i + 1 < lines.Length
                && !lines[i + 1].TrimStart().StartsWith(missingDirective, StringComparison.OrdinalIgnoreCase)
                && !lines[i + 1].TrimStart().StartsWith(existsDirective, StringComparison.OrdinalIgnoreCase))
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
                throw new InvalidOperationException($"Conditional SQLite migration statement for {target} is missing a semicolon.");

            await using var check = connection.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{parts[0]}') WHERE name = '{parts[1]}';";
            var exists = Convert.ToInt32(
                await check.ExecuteScalarAsync(),
                System.Globalization.CultureInfo.InvariantCulture) > 0;

            if (exists == runWhenExists)
            {
                await using var alter = connection.CreateCommand();
                alter.Transaction = transaction;
                alter.CommandTimeout = 600;
                alter.CommandText = statement.ToString();
                await alter.ExecuteNonQueryAsync();
            }
        }

        await FlushPendingAsync();
    }

    private static DbConnection CreateConnection(string provider, string connectionString) => provider switch
    {
        "sqlite" => new SqliteConnection(connectionString),
        "postgresql" => new NpgsqlConnection(ApplyPostgresSslMode(connectionString)),
        _ => throw new InvalidOperationException($"Unsupported provider '{provider}'.")
    };

    // Phase 4: PostgreSQL transport security, mirroring DatabaseRuntime in the
    // app (this tool is standalone and cannot reference it). SHOUTECH_PG_SSLMODE
    // accepts Disable / Prefer / Require; default Prefer; unknown values fall
    // back to Prefer. The environment setting overrides the connection string.
    private static string ApplyPostgresSslMode(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.SslMode = Environment.GetEnvironmentVariable("SHOUTECH_PG_SSLMODE")?.Trim().ToLowerInvariant() switch
        {
            "disable" => SslMode.Disable,
            "require" => SslMode.Require,
            _ => SslMode.Prefer
        };
        return builder.ToString();
    }

    private static async Task DropSqliteAuditTriggersAsync(DbConnection connection)
    {
        var names = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT name FROM sqlite_master WHERE type = 'trigger' " +
                "AND (name LIKE 'trg_audit_soft_delete_%' OR name LIKE 'trg_audit_hard_delete_%')";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                names.Add(reader.GetString(0));
        }

        foreach (var name in names)
        {
            await using var drop = connection.CreateCommand();
            drop.CommandText = $"DROP TRIGGER IF EXISTS \"{name.Replace("\"", "\"\"")}\"";
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task EnsureHistoryTableAsync(DbConnection connection, IReadOnlyList<MigrationBundleReader.Migration> migrations)
    {
        // The history table is schema too: its canonical definition lives in DBA migrations.
        // Bootstrap it before reading the applied-migration ledger, then let 000_history.sql
        // be recorded normally by the standard migration loop.
        var history = MigrationBundleReader.FindHistory(migrations);
        await using var command = connection.CreateCommand();
        command.CommandText = history.Sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<bool> HasExistingApplicationSchemaAsync(DbConnection connection, string provider)
    {
        var sql = provider switch
        {
            "sqlite" => "SELECT 1 FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name <> 'schema_migrations' LIMIT 1",
            "postgresql" => "SELECT 1 FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_name <> 'schema_migrations' LIMIT 1",
            _ => throw new InvalidOperationException("Unsupported provider.")
        };
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is not null && value != DBNull.Value;
    }

    private static async Task<Dictionary<string, string>> ReadAppliedAsync(DbConnection connection)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT migration_id, checksum FROM schema_migrations";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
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

    private static async Task RecordMigrationAsync(DbConnection connection, MigrationBundleReader.Migration migration, string provider, DbTransaction? transaction)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO schema_migrations (migration_id, checksum) VALUES (@id, @checksum)";
        AddParameter(command, "@id", migration.Id);
        AddParameter(command, "@checksum", migration.Hash);
        await command.ExecuteNonQueryAsync();
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string ResolveMigrationDirectory(string root, string provider)
    {
        var migrationRoot = Path.Combine(root, "dba", "mig");
        return provider switch
        {
            "sqlite" => Path.Combine(migrationRoot, "sqlite"),
            "postgresql" => Path.Combine(migrationRoot, "postgresql"),
            _ => Path.Combine(migrationRoot, provider)
        };
    }

    private static string? FindRepositoryRoot(string start)
    {
        var directory = new DirectoryInfo(start);
        for (var depth = 0; depth < 12 && directory is not null; depth++, directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, "dba", "mig")))
                return directory.FullName;
        return null;
    }

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "sqlite",
        "postgres" or "postgresql" or "npgsql" => "postgresql",
        _ => throw new ArgumentException($"Unsupported provider '{provider}'. Use sqlite or postgresql.")
    };

    private sealed record Arguments(string? Provider, string? ConnectionString, bool DryRun, bool BaselineExisting, string? UpTo);

    private static Arguments ParseArgs(string[] args)
    {
        string? provider = null;
        string? connection = null;
        string? upTo = null;
        var dryRun = false;
        var baseline = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--provider" when i + 1 < args.Length: provider = args[++i]; break;
                case "--connection" when i + 1 < args.Length: connection = args[++i]; break;
                case "--up-to" when i + 1 < args.Length: upTo = args[++i]; break;
                case "--dry-run": dryRun = true; break;
                case "--baseline-existing": baseline = true; break;
                case "--help":
                    Console.WriteLine("SqlMigrator --provider sqlite|postgresql --connection <connection-string> [--dry-run] [--baseline-existing] [--up-to <migration-id>]");
                    Environment.Exit(0);
                    break;
                default: throw new ArgumentException($"Unknown or incomplete argument: {args[i]}");
            }
        }
        if (baseline && upTo is not null)
            throw new ArgumentException("--baseline-existing cannot be combined with --up-to.");
        return new Arguments(provider, connection, dryRun, baseline, upTo);
    }
}
