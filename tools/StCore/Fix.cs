using System.Data.Common;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Infrastructure;

namespace ShouTech.Tools;

public sealed record FixProgress(int Done, int Total, string Label)
{
    public int Percent => Total <= 0 ? 100 : (int)Math.Round(100.0 * Done / Total);
}

public sealed record CompanyFixReport(
    string CompanyCode,
    string CompanyName,
    string Provider,
    string BackupPath,
    IReadOnlyList<string> Found,
    IReadOnlyList<string> Fixed,
    IReadOnlyList<string> Unresolved)
{
    public bool Ok => Unresolved.Count == 0;
}

/// <summary>
/// Standalone database repair (stage 15). Order is fixed and safe:
/// backup first, integrity, constraints/indexes, missing migrations
/// in their order with checksum validation, reindex, report. Nothing
/// is deleted and no destructive repair is silent: structural
/// corruption and foreign-key violations are reported, not erased.
/// Progress is counted from real companies, tables, steps and
/// pending migrations, never from a timer.
/// </summary>
public sealed class DbFixer
{
    private readonly string _installDir;
    private readonly string _backupRoot;

    public DbFixer(string installDir, string? backupRoot = null)
    {
        _installDir = installDir;
        _backupRoot = backupRoot ?? Path.Combine(ToolPaths.Backups, "repair");
    }

    public async Task<IReadOnlyList<CompanyFixReport>> RunAsync(
        IReadOnlyList<CompanyRef> companies,
        Action<FixProgress> progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(companies);
        ArgumentNullException.ThrowIfNull(progress);

        // Scan first so the total is real: per company 5 fixed steps
        // (backup, integrity, constraints, reindex, report) plus one
        // unit per table checked and per pending migration.
        var plans = new List<Plan>();
        foreach (var company in companies)
            plans.Add(await ScanAsync(company, ct).ConfigureAwait(false));
        var total = plans.Sum(p => 5 + p.Tables + p.Pending.Count);
        var done = 0;
        void Step(string label) => progress(new FixProgress(++done, total, label));
        progress(new FixProgress(0, total, ""));

        var reports = new List<CompanyFixReport>();
        foreach (var plan in plans)
            reports.Add(await RepairAsync(plan, Step, ct).ConfigureAwait(false));
        progress(new FixProgress(total, total, ""));
        return reports;
    }

    private sealed record Plan(
        CompanyRef Company,
        string ConnectionString,
        int Tables,
        IReadOnlyList<MigrationBundleReader.Migration> Pending,
        string ScanError);

    private string MigrationDir(string provider) =>
        Path.Combine(_installDir, "dba", "mig", provider);

    private async Task<Plan> ScanAsync(CompanyRef company, CancellationToken ct)
    {
        try
        {
            var cs = ConnectionString(company);
            var provider = company.IsPostgres ? "postgresql" : "sqlite";
            await using var connection = Open(provider, cs);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var tables = await CountTablesAsync(connection, provider, ct).ConfigureAwait(false);
            var pending = await PendingAsync(connection, provider, ct).ConfigureAwait(false);
            return new Plan(company, cs, tables, pending, "");
        }
        catch (Exception ex) when (ex is DbException or IOException or InvalidOperationException)
        {
            return new Plan(company, "", 0,
                Array.Empty<MigrationBundleReader.Migration>(), ex.Message);
        }
    }

    private async Task<CompanyFixReport> RepairAsync(
        Plan plan, Action<string> step, CancellationToken ct)
    {
        var company = plan.Company;
        var provider = company.IsPostgres ? "postgresql" : "sqlite";
        var found = new List<string>();
        var fixedList = new List<string>();
        var unresolved = new List<string>();
        var backupPath = "";

        if (plan.ScanError.Length > 0)
        {
            step(company.Name);
            step(company.Name);
            step(company.Name);
            step(company.Name);
            step(company.Name);
            unresolved.Add($"Could not open the database: {plan.ScanError}");
            return new CompanyFixReport(company.Code, company.Name, provider,
                backupPath, found, fixedList, unresolved);
        }

        // 1. Backup before any change. No backup, no repair.
        try
        {
            backupPath = await BackupAsync(company, plan.ConnectionString, ct)
                .ConfigureAwait(false);
            fixedList.Add($"Backup written: {backupPath}");
        }
        catch (Exception ex) when (ex is DbException or IOException or InvalidOperationException)
        {
            unresolved.Add($"Backup failed, repair stopped before any change: {ex.Message}");
        }
        step($"{company.Name}: backup");
        if (unresolved.Count > 0)
        {
            for (var i = 0; i < 4 + plan.Tables + plan.Pending.Count; i++)
                step(company.Name);
            return new CompanyFixReport(company.Code, company.Name, provider,
                backupPath, found, fixedList, unresolved);
        }

        await using var connection = Open(provider, plan.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        // 2. Integrity, table by table for real progress.
        var integrity = await IntegrityAsync(connection, provider, ct).ConfigureAwait(false);
        if (integrity.Count == 0)
            fixedList.Add("Integrity check passed.");
        else
        {
            found.AddRange(integrity);
            unresolved.AddRange(integrity.Select(i =>
                $"Integrity problem reported, not destructively repaired: {i}"));
        }
        for (var i = 0; i < plan.Tables; i++)
            step($"{company.Name}: tables");
        step($"{company.Name}: integrity");

        // 3. Constraints and indexes.
        var constraints = await ConstraintsAsync(connection, provider, ct).ConfigureAwait(false);
        if (constraints.Count == 0)
            fixedList.Add("Foreign keys and indexes are valid.");
        else
        {
            found.AddRange(constraints);
            unresolved.AddRange(constraints.Select(c =>
                $"Constraint/index problem reported, data kept: {c}"));
        }
        step($"{company.Name}: constraints");

        // Generated recycle-bin audit triggers snapshot every column;
        // a pending migration dropping a column would be refused
        // while one references it. The main program recreates them
        // against the migrated schema (same rule as SchemaMigrator).
        if (provider == "sqlite" && plan.Pending.Count > 0)
            await DropAuditTriggersAsync(connection, ct).ConfigureAwait(false);

        // 4. Missing migrations, in order, each in its own transaction.
        foreach (var migration in plan.Pending)
        {
            try
            {
                await ApplyMigrationAsync(connection, provider, migration, ct)
                    .ConfigureAwait(false);
                fixedList.Add($"Migration applied: {migration.Id}");
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                unresolved.Add($"Migration {migration.Id} failed and was rolled back: {ex.Message}");
                // Later migrations depend on this one; stop the chain.
                var remaining = plan.Pending.Count -
                    plan.Pending.ToList().IndexOf(migration) - 1;
                for (var i = 0; i < remaining; i++)
                    step(company.Name);
                break;
            }
            step($"{company.Name}: {migration.Id}");
        }
        if (plan.Pending.Count == 0)
            fixedList.Add("No missing migrations.");

        // 5. Reindex (SQLite whole file; PostgreSQL invalid only).
        try
        {
            var reindexed = await ReindexAsync(connection, provider, ct).ConfigureAwait(false);
            fixedList.Add(reindexed);
        }
        catch (Exception ex) when (ex is DbException)
        {
            unresolved.Add($"Reindex failed: {ex.Message}");
        }
        step($"{company.Name}: indexes");
        step($"{company.Name}: report");

        return new CompanyFixReport(company.Code, company.Name, provider,
            backupPath, found, fixedList, unresolved);
    }

    private static DbConnection Open(string provider, string connectionString) =>
        provider == "postgresql"
            ? new NpgsqlConnection(connectionString)
            : new SqliteConnection(connectionString);

    private static string ConnectionString(CompanyRef company)
    {
        if (!company.IsPostgres)
        {
            if (company.DbPath.Length == 0 || !File.Exists(company.DbPath))
                throw new IOException($"Database file not found: {company.DbPath}");
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = company.DbPath,
                ForeignKeys = true,
            };
            // Encrypted company databases (default since 2026-12-30)
            // open only with their DPAPI key container; without this
            // the repair tool could not open any new company.
            if (DbKeyPassword(company.DbPath) is { Length: > 0 } dbPassword)
                builder.Password = dbPassword;
            return builder.ConnectionString;
        }
        var password = ReadPgPassword(company.Code);
        return new NpgsqlConnectionStringBuilder
        {
            Host = company.PgHost.Length > 0 ? company.PgHost : "localhost",
            Port = company.PgPort,
            Database = company.PgDatabase,
            Username = company.PgUsername,
            Password = password,
            Timeout = 10,
        }.ConnectionString;
    }

    /// <summary>Key-container password matching DbEnc in the main
    /// program: SHA-256 of the lower-cased full path, first 32 hex
    /// chars, DPAPI CurrentUser on Windows (plain on dev hosts).</summary>
    internal static string? DbKeyPassword(string dbPath)
    {
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(
                Path.GetFullPath(dbPath).ToLowerInvariant())))
            .ToLowerInvariant()[..32];
        var path = Path.Combine(ToolPaths.Data, id + ".stc");
        if (!File.Exists(path))
            return null;
        var stored = File.ReadAllBytes(path);
        var plain = OperatingSystem.IsWindows()
            ? Dpapi.UnprotectBytes(stored) : stored;
        if (plain is null || plain.Length != 32)
            throw new InvalidOperationException(
                "The database encryption key cannot be read on this device; " +
                "repair stopped without touching the database.");
        return Convert.ToHexString(plain).ToLowerInvariant();
    }

    /// <summary>
    /// The PostgreSQL password exists only as a DPAPI blob in the
    /// registry; unprotect it in memory for the connection and never
    /// put it in a report, payload or log.
    /// </summary>
    private static string ReadPgPassword(string companyCode)
    {
        if (!File.Exists(ToolPaths.CompaniesIndex))
            return "";
        var raw = File.ReadAllBytes(ToolPaths.CompaniesIndex);
        string json;
        try
        {
            json = StCont.IsContainer(raw)
                ? System.Text.Encoding.UTF8.GetString(
                    StCont.Decrypt(raw, StCont.KindCompanyIndex))
                : System.Text.Encoding.UTF8.GetString(raw);
        }
        catch (StCont.StContException) { return ""; }
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Companies", out var companies))
            return "";
        foreach (var c in companies.EnumerateArray())
        {
            var code = c.TryGetProperty("Code", out var v) ? v.GetString() : null;
            if (!string.Equals(code, companyCode, StringComparison.OrdinalIgnoreCase))
                continue;
            var blob = c.TryGetProperty("PgPasswordProtected", out var p)
                ? p.GetString() ?? "" : "";
            return blob.Length == 0 ? "" : Dpapi.Unprotect(blob);
        }
        return "";
    }

    private async Task<string> BackupAsync(
        CompanyRef company, string connectionString, CancellationToken ct)
    {
        Directory.CreateDirectory(_backupRoot);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",
            System.Globalization.CultureInfo.InvariantCulture);
        if (!company.IsPostgres)
        {
            var target = Path.Combine(_backupRoot, $"{company.Code}-{stamp}.db");
            await using var source = new SqliteConnection(connectionString);
            await source.OpenAsync(ct).ConfigureAwait(false);
            var destBuilder = new SqliteConnectionStringBuilder { DataSource = target };
            var sourcePassword = new SqliteConnectionStringBuilder(connectionString).Password;
            if (sourcePassword.Length > 0)
                destBuilder.Password = sourcePassword;
            await using var dest = new SqliteConnection(destBuilder.ConnectionString);
            await dest.OpenAsync(ct).ConfigureAwait(false);
            // Online Backup API: consistent even with WAL content.
            source.BackupDatabase(dest);
            return target;
        }

        var pgDump = FindPgDump();
        if (pgDump is null)
            throw new InvalidOperationException(
                "pg_dump was not found beside the program or on PATH; " +
                "refusing to repair PostgreSQL without a backup.");
        var dump = Path.Combine(_backupRoot, $"{company.Code}-{stamp}.dump");
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var start = new ProcessStartInfo(pgDump)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-h");
        start.ArgumentList.Add(builder.Host ?? "localhost");
        start.ArgumentList.Add("-p");
        start.ArgumentList.Add(builder.Port.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add("-U");
        start.ArgumentList.Add(builder.Username ?? "");
        start.ArgumentList.Add("-Fc");
        start.ArgumentList.Add("-f");
        start.ArgumentList.Add(dump);
        start.ArgumentList.Add(builder.Database ?? "");
        if (builder.Password is { Length: > 0 } password)
            start.Environment["PGPASSWORD"] = password;
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("pg_dump could not start.");
        var error = await process.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        if (process.ExitCode != 0 || !File.Exists(dump))
            throw new InvalidOperationException($"pg_dump failed: {error.Trim()}");
        return dump;
    }

    private string? FindPgDump()
    {
        var exe = OperatingSystem.IsWindows() ? "pg_dump.exe" : "pg_dump";
        var candidates = new[]
        {
            Path.Combine(_installDir, "pgsql", "bin", exe),
            Path.Combine(_installDir, "pgsql", exe),
            Path.Combine(_installDir, exe),
        };
        return candidates.FirstOrDefault(File.Exists) ??
            (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(Path.PathSeparator)
                .Select(dir => Path.Combine(dir, exe))
                .FirstOrDefault(File.Exists);
    }

    private static async Task<int> CountTablesAsync(
        DbConnection connection, string provider, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = provider == "sqlite"
            ? "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'"
            : "SELECT COUNT(*) FROM information_schema.tables " +
              "WHERE table_schema NOT IN ('pg_catalog','information_schema')";
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<IReadOnlyList<MigrationBundleReader.Migration>> PendingAsync(
        DbConnection connection, string provider, CancellationToken ct)
    {
        var directory = MigrationDir(provider);
        var migrations = MigrationBundleReader.Load(directory);
        MigrationBundleReader.ValidateManifest(directory, provider, migrations);

        var applied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT migration_id, checksum FROM schema_migrations";
            try
            {
                await using var reader = await command.ExecuteReaderAsync(ct)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    applied[reader.GetString(0).Trim()] = reader.GetString(1).Trim();
            }
            catch (DbException)
            {
                // No history table yet: every migration is pending and
                // the history migration creates it first, in order.
            }
        }

        var unknown = MigrationBundleReader.UnknownAppliedIds(migrations, applied.Keys);
        if (unknown.Count > 0)
            throw new InvalidOperationException(
                "The database records migrations this build does not ship (" +
                string.Join(", ", unknown) +
                "); it may come from a newer build. Refusing to downgrade.");
        foreach (var migration in migrations)
            if (applied.TryGetValue(migration.Id, out var hash) &&
                !migration.MatchesHash(hash))
                throw new InvalidOperationException(
                    $"Migration checksum mismatch: {migration.Id}. No migrations were applied.");

        return migrations.Where(m => !applied.ContainsKey(m.Id)).ToArray();
    }

    private static async Task ApplyMigrationAsync(
        DbConnection connection, string provider,
        MigrationBundleReader.Migration migration, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct)
            .ConfigureAwait(false);
        try
        {
            if (provider == "sqlite")
                await ExecuteSqliteMigrationAsync(connection, migration.Sql, transaction, ct)
                    .ConfigureAwait(false);
            else
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandTimeout = 600;
                command.CommandText = migration.Sql;
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            await using (var record = connection.CreateCommand())
            {
                record.Transaction = transaction;
                record.CommandText =
                    "INSERT INTO schema_migrations (migration_id, checksum) VALUES (@id, @checksum)";
                var p1 = record.CreateParameter();
                p1.ParameterName = "@id";
                p1.Value = migration.Id;
                record.Parameters.Add(p1);
                var p2 = record.CreateParameter();
                p2.ParameterName = "@checksum";
                p2.Value = migration.Hash;
                record.Parameters.Add(p2);
                await record.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            try { await transaction.RollbackAsync(ct).ConfigureAwait(false); }
            catch (DbException) { /* original error is reported */ }
            throw;
        }
    }


    /// <summary>
    /// SQLite migrations carry conditional-column directives
    /// (-- @if-column-missing / @if-column-exists table.column) that
    /// guard the following statement; executing the raw SQL would
    /// fail on duplicate columns. Same semantics as SchemaMigrator.
    /// </summary>
    private static async Task ExecuteSqliteMigrationAsync(
        DbConnection connection, string sql, DbTransaction transaction,
        CancellationToken ct)
    {
        var lines = sql.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var pending = new System.Text.StringBuilder();

        async Task FlushAsync()
        {
            var batch = pending.ToString();
            pending.Clear();
            if (string.IsNullOrWhiteSpace(batch))
                return;
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 600;
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        const string missing = "-- @if-column-missing ";
        const string exists = "-- @if-column-exists ";
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            var runWhenMissing = line.StartsWith(missing, StringComparison.OrdinalIgnoreCase);
            var runWhenExists = line.StartsWith(exists, StringComparison.OrdinalIgnoreCase);
            if (!runWhenMissing && !runWhenExists)
            {
                pending.AppendLine(lines[i]);
                continue;
            }
            await FlushAsync().ConfigureAwait(false);
            var target = line[(runWhenMissing ? missing : exists).Length..].Trim();
            var parts = target.Split('.', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 ||
                !System.Text.RegularExpressions.Regex.IsMatch(parts[0], "^[A-Za-z_][A-Za-z0-9_]*$") ||
                !System.Text.RegularExpressions.Regex.IsMatch(parts[1], "^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new InvalidOperationException(
                    $"Invalid SQLite conditional-column directive: {target}");
            var statement = new System.Text.StringBuilder();
            var terminated = false;
            while (i + 1 < lines.Length &&
                   !lines[i + 1].TrimStart().StartsWith(missing, StringComparison.OrdinalIgnoreCase) &&
                   !lines[i + 1].TrimStart().StartsWith(exists, StringComparison.OrdinalIgnoreCase))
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
                connection, transaction, parts[0], parts[1], ct).ConfigureAwait(false);
            if (columnExists == runWhenExists)
            {
                await using var alter = connection.CreateCommand();
                alter.Transaction = transaction;
                alter.CommandTimeout = 600;
                alter.CommandText = statement.ToString();
                await alter.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
        await FlushAsync().ConfigureAwait(false);
    }

    private static async Task<bool> SqliteColumnExistsAsync(
        DbConnection connection, DbTransaction transaction,
        string table, string column, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA table_info(\"{table}\")";
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static async Task DropAuditTriggersAsync(
        DbConnection connection, CancellationToken ct)
    {
        var names = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT name FROM sqlite_master WHERE type = 'trigger' " +
                "AND (name LIKE 'trg_audit_soft_delete_%' OR name LIKE 'trg_audit_hard_delete_%')";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                names.Add(reader.GetString(0));
        }
        foreach (var name in names)
        {
            await using var drop = connection.CreateCommand();
            drop.CommandText =
                $"DROP TRIGGER IF EXISTS \"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
            await drop.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<List<string>> IntegrityAsync(
        DbConnection connection, string provider, CancellationToken ct)
    {
        var problems = new List<string>();
        if (provider == "sqlite")
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check";
            await using var reader = await command.ExecuteReaderAsync(ct)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var row = reader.GetString(0);
                if (!string.Equals(row, "ok", StringComparison.OrdinalIgnoreCase))
                    problems.Add(row);
            }
            return problems;
        }

        await using var pg = connection.CreateCommand();
        pg.CommandText =
            "SELECT COALESCE(checksum_failures,0) FROM pg_stat_database " +
            "WHERE datname = current_database()";
        var failures = Convert.ToInt64(
            await pg.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0,
            System.Globalization.CultureInfo.InvariantCulture);
        if (failures > 0)
            problems.Add($"PostgreSQL reports {failures} checksum failure(s).");
        return problems;
    }

    private static async Task<List<string>> ConstraintsAsync(
        DbConnection connection, string provider, CancellationToken ct)
    {
        var problems = new List<string>();
        if (provider == "sqlite")
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_key_check";
            await using var reader = await command.ExecuteReaderAsync(ct)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                problems.Add(
                    $"Foreign key violation in {reader.GetString(0)} " +
                    $"row {reader.GetValue(1)} referencing {reader.GetString(2)}.");
            return problems;
        }

        await using var pg = connection.CreateCommand();
        pg.CommandText =
            "SELECT indexrelid::regclass::text FROM pg_index WHERE NOT indisvalid";
        await using var pgReader = await pg.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await pgReader.ReadAsync(ct).ConfigureAwait(false))
            problems.Add($"Invalid index: {pgReader.GetString(0)}");
        return problems;
    }

    private static async Task<string> ReindexAsync(
        DbConnection connection, string provider, CancellationToken ct)
    {
        if (provider == "sqlite")
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "REINDEX";
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return "Indexes rebuilt (REINDEX).";
        }
        var invalid = new List<string>();
        await using (var list = connection.CreateCommand())
        {
            list.CommandText =
                "SELECT indexrelid::regclass::text FROM pg_index WHERE NOT indisvalid";
            await using var reader = await list.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                invalid.Add(reader.GetString(0));
        }
        foreach (var index in invalid)
        {
            await using var command = connection.CreateCommand();
            // Index names come from pg_index itself, quoted as identifiers.
            command.CommandText =
                $"REINDEX INDEX \"{index.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        return invalid.Count == 0
            ? "No invalid indexes to rebuild."
            : $"Rebuilt {invalid.Count} invalid index(es).";
    }
}

/// <summary>Windows DPAPI CurrentUser unprotect, matching the main program.</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, uint flags, ref DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    public static string Unprotect(string base64)
    {
        if (!OperatingSystem.IsWindows())
            return "";
        var plain = UnprotectBytes(Convert.FromBase64String(base64));
        return plain is null ? "" : System.Text.Encoding.UTF8.GetString(plain);
    }

    public static byte[]? UnprotectBytes(byte[] bytes)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var input = new DataBlob
        {
            Size = bytes.Length,
            Data = Marshal.AllocHGlobal(bytes.Length),
        };
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            var output = new DataBlob();
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, IntPtr.Zero, 0, ref output))
                return null;
            try
            {
                var plain = new byte[output.Size];
                Marshal.Copy(output.Data, plain, 0, output.Size);
                return plain;
            }
            finally
            {
                LocalFree(output.Data);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(input.Data);
        }
    }
}

/// <summary>Server/installation information for StSrv (stage 16).</summary>
public static class ServerInfo
{
    public static IReadOnlyList<(string Key, string Value)> Gather(string installDir)
    {
        var companies = CompanyList.Read();
        var config = ToolConfig.Read();
        var drive = new DriveInfo(Path.GetPathRoot(ToolPaths.Root) ?? installDir);
        return new[]
        {
            ("App version", ToolCat.OwnVersion.ToString(3)),
            ("Install folder", installDir),
            ("Data folder", ToolPaths.Root),
            ("Companies", companies.Count.ToString(
                System.Globalization.CultureInfo.InvariantCulture)),
            ("SQLite companies", companies.Count(c => !c.IsPostgres).ToString(
                System.Globalization.CultureInfo.InvariantCulture)),
            ("PostgreSQL companies", companies.Count(c => c.IsPostgres).ToString(
                System.Globalization.CultureInfo.InvariantCulture)),
            ("Bundled PostgreSQL present",
                Directory.Exists(Path.Combine(installDir, "pgsql")) ? "yes" : "no"),
            ("Support server configured", config.SupportConfigured ? "yes" : "not yet"),
            ("Activation server configured", config.ActivationConfigured ? "yes" : "not yet"),
            ("Update server configured", config.UpdateConfigured ? "yes" : "not yet"),
            ("Activated", ActivationStore.IsActivated(DateTime.UtcNow) ? "yes" : "no"),
            ("Demo mode (50)", DemoPolicy.IsDemoActive() ? "yes" : "no"),
            ("Free disk GB", (drive.AvailableFreeSpace / (1024.0 * 1024 * 1024))
                .ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)),
            ("Operating system", Environment.OSVersion.VersionString),
            ("Machine", Environment.MachineName),
        };
    }
}
