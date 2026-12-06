using System.Data;
using System.Data.Common;

namespace ShouTech.Infrastructure;

/// <summary>
/// Read-only readiness checks for a future SQLite/PostgreSQL company conversion.
/// This service never copies rows, changes provider settings, or mutates either database.
/// </summary>
public static class DbConv
{
    private static readonly HashSet<string> Supported =
        new(StringComparer.OrdinalIgnoreCase) { "sqlite", "postgresql" };

    public static async Task<DbConvReport> InspectAsync(
        DbConnection source, string sourceProvider,
        DbConnection target, string targetProvider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var sourceKind = Normalize(sourceProvider);
        var targetKind = Normalize(targetProvider);
        if (sourceKind == targetKind)
            throw new ArgumentException("Source and target providers must be different.");
        if (ReferenceEquals(source, target))
            throw new ArgumentException("Source and target connections must be different.");

        await OpenIfNeededAsync(source, cancellationToken);
        await OpenIfNeededAsync(target, cancellationToken);

        var blockers = new List<string>();
        var warnings = new List<string>();
        var sourceLedger = await ReadLedgerAsync(source, sourceKind, cancellationToken);
        var targetLedger = await ReadLedgerAsync(target, targetKind, cancellationToken);
        var sourceIssues = ValidateLedger(sourceKind, sourceLedger);
        var targetIssues = ValidateLedger(targetKind, targetLedger);
        if (sourceIssues.Count > 0)
            blockers.Add("Source migration ledger is not current: " + string.Join("; ", sourceIssues));
        if (targetIssues.Count > 0)
            blockers.Add("Target migration ledger is not current: " + string.Join("; ", targetIssues));
        if (sourceIssues.Count == 0 && targetIssues.Count == 0)
            warnings.Add("Each migration ledger matches its own provider bundle. Provider migration IDs and checksums are not compared across dialects.");

        var sourceHealth = await CheckIntegrityAsync(source, sourceKind, cancellationToken);
        var targetHealth = await CheckIntegrityAsync(target, targetKind, cancellationToken);
        if (!sourceHealth.Healthy) blockers.Add("Source integrity check failed: " + sourceHealth.Detail);
        if (!targetHealth.Healthy) blockers.Add("Target integrity check failed: " + targetHealth.Detail);

        var sourceTables = await ReadTableNamesAsync(source, sourceKind, cancellationToken);
        var targetTables = await ReadTableNamesAsync(target, targetKind, cancellationToken);
        if (sourceTables.Count == 0) blockers.Add("Source database contains no application tables.");
        if (targetTables.Count == 0) blockers.Add("Target database contains no application tables.");

        warnings.Add("Read-only preflight only: it does not copy data, compare business balances, or authorize cutover.");

        return new DbConvReport(sourceKind, targetKind, sourceLedger.Count, targetLedger.Count,
            sourceTables.Count, targetTables.Count, sourceHealth.Detail, targetHealth.Detail,
            sourceIssues, targetIssues, blockers, warnings);
    }

    public static string Normalize(string provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            throw new ArgumentException("A database provider is required.", nameof(provider));
        var value = provider.Trim().ToLowerInvariant() switch
        {
            "sqlite" or "sqlite3" => "sqlite",
            "pg" or "postgres" or "postgresql" or "npgsql" => "postgresql",
            _ => provider.Trim().ToLowerInvariant()
        };
        if (!Supported.Contains(value))
            throw new NotSupportedException($"Unsupported database provider '{provider}'.");
        return value;
    }

    private static async Task OpenIfNeededAsync(DbConnection connection, CancellationToken ct)
    {
        if (connection.State == ConnectionState.Broken) await connection.CloseAsync();
        if (connection.State == ConnectionState.Closed) await connection.OpenAsync(ct);
        if (connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Database connection is not open.");
    }

    private static List<string> ValidateLedger(string provider, IReadOnlyDictionary<string, string> applied)
    {
        var issues = new List<string>();
        var expected = MigrationBundleReader.Load(ResolveMigrationDirectory(provider));
        var expectedById = expected.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var migration in expected)
        {
            if (!applied.TryGetValue(migration.Id, out var checksum))
                issues.Add($"Missing {migration.Id}");
            else if (!migration.MatchesHash(checksum))
                issues.Add($"Checksum mismatch for {migration.Id}");
        }

        foreach (var id in applied.Keys.Where(id => !expectedById.ContainsKey(id))
                     .OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
            issues.Add($"Unknown applied migration {id}");

        return issues;
    }

    private static string ResolveMigrationDirectory(string provider)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            for (var depth = 0; depth < 14 && directory is not null; depth++, directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "dba", "mig", provider);
                if (Directory.Exists(candidate)) return candidate;
            }
        }
        throw new DirectoryNotFoundException($"Provider migration bundle was not found for '{provider}'. Deploy dba/mig next to the application.");
    }

    private static async Task<Dictionary<string, string>> ReadLedgerAsync(DbConnection connection, string provider, CancellationToken ct)
    {
        if (!await TableExistsAsync(connection, provider, "schema_migrations", ct))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT migration_id, checksum FROM schema_migrations ORDER BY migration_id;";
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.IsDBNull(0) ? string.Empty : reader.GetString(0).Trim();
            var checksum = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            if (id.Length == 0 || checksum.Length == 0)
                throw new InvalidDataException("Migration history contains an empty migration ID or checksum.");
            if (!result.TryAdd(id, checksum))
                throw new InvalidDataException($"Migration history contains duplicate ID '{id}'.");
        }
        return result;
    }

    private static async Task<(bool Healthy, string Detail)> CheckIntegrityAsync(DbConnection connection, string provider, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        if (provider == "sqlite")
        {
            command.CommandText = "PRAGMA integrity_check;";
            var integrity = Convert.ToString(await command.ExecuteScalarAsync(ct)) ?? "No integrity result.";
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase)) return (false, integrity);
            command.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await command.ExecuteReaderAsync(ct);
            var violations = 0;
            while (await reader.ReadAsync(ct)) violations++;
            return violations == 0 ? (true, "SQLite integrity_check=ok; foreign_key_check=0")
                : (false, $"SQLite foreign_key_check found {violations} violation(s).");
        }
        command.CommandText = "SELECT COUNT(*) FROM pg_constraint WHERE contype = 'f' AND NOT convalidated;";
        var unvalidated = Convert.ToInt64(await command.ExecuteScalarAsync(ct) ?? 0L);
        return unvalidated == 0 ? (true, "PostgreSQL foreign-key constraints are validated")
            : (false, $"PostgreSQL has {unvalidated} unvalidated foreign-key constraint(s).");
    }

    private static async Task<List<string>> ReadTableNamesAsync(DbConnection connection, string provider, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = provider == "sqlite"
            ? "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name <> 'schema_migrations' ORDER BY name;"
            : "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_type='BASE TABLE' AND table_schema NOT IN ('pg_catalog','information_schema') AND table_name <> 'schema_migrations' ORDER BY table_schema, table_name;";
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0));
        return result;
    }

    private static async Task<bool> TableExistsAsync(DbConnection connection, string provider, string table, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = provider == "sqlite"
            ? "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@name;"
            : "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = ANY(current_schemas(false)) AND table_name=@name;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@name";
        parameter.Value = table;
        command.Parameters.Add(parameter);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct) ?? 0) == 1;
    }
}

/// <summary>Immutable result of a non-mutating conversion readiness check.</summary>
public sealed record DbConvReport(
    string SourceProvider, string TargetProvider,
    int SourceMigrationCount, int TargetMigrationCount,
    int SourceTableCount, int TargetTableCount,
    string SourceIntegrity, string TargetIntegrity,
    IReadOnlyList<string> SourceMigrationIssues,
    IReadOnlyList<string> TargetMigrationIssues,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Warnings)
{
    public bool PreflightPassed => Blockers.Count == 0;
}
