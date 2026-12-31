// Database health and readiness checks.
// Merged 2026-12-25 (architecture/file-budget stage): DbChk.cs, DbHlth.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using System.Data;
using System.Data.Common;
using ShouTech.Domain;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain.Interfaces;

// ========== DbChk.cs ==========
namespace ShouTech.Infrastructure
{
/// <summary>
/// SQLite/PostgreSQL company conversion: a read-only structural
/// preflight (<see cref="InspectAsync"/>) and, only after it passes,
/// an atomic SQLite-to-PostgreSQL row copy
/// (<see cref="CopySqliteToPostgresAsync"/>). Provider settings are
/// never changed here; cutover stays an operator decision.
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

        var schemaIssues = new List<string>();
        var conversionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sourceSet = new HashSet<string>(sourceTables, StringComparer.OrdinalIgnoreCase);
        var targetSet = new HashSet<string>(targetTables, StringComparer.OrdinalIgnoreCase);
        foreach (var table in sourceSet.Except(targetSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
            schemaIssues.Add($"Target is missing table '{table}'.");
        foreach (var table in targetSet.Except(sourceSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
            schemaIssues.Add($"Target has extra table '{table}'.");

        foreach (var table in sourceSet.Intersect(targetSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
        {
            var sourceColumns = await ReadColumnsAsync(source, sourceKind, table, cancellationToken);
            var targetColumns = await ReadColumnsAsync(target, targetKind, table, cancellationToken);
            var sourceNames = new HashSet<string>(sourceColumns.Keys, StringComparer.OrdinalIgnoreCase);
            var targetNames = new HashSet<string>(targetColumns.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var column in sourceNames.Except(targetNames, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
                schemaIssues.Add($"Target table '{table}' is missing column '{column}'.");
            foreach (var column in targetNames.Except(sourceNames, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
                schemaIssues.Add($"Target table '{table}' has extra column '{column}'.");
            foreach (var column in sourceNames.Intersect(targetNames, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
            {
                var left = sourceColumns[column];
                var right = targetColumns[column];
                if (!string.Equals(left.TypeFamily, right.TypeFamily, StringComparison.OrdinalIgnoreCase))
                {
                    if (IsSupportedTypeConversion(left.TypeFamily, right.TypeFamily))
                    {
                        var pair = left.TypeFamily + " -> " + right.TypeFamily;
                        conversionCounts[pair] = conversionCounts.GetValueOrDefault(pair) + 1;
                    }
                    else
                    {
                        schemaIssues.Add($"Column '{table}.{column}' has incompatible types ({left.TypeFamily} vs {right.TypeFamily}).");
                    }
                }
                if (left.Nullable != right.Nullable)
                    schemaIssues.Add($"Column '{table}.{column}' has different nullability.");
                if (left.PrimaryKey != right.PrimaryKey)
                    schemaIssues.Add($"Column '{table}.{column}' has different primary-key membership.");
            }
        }

        foreach (var issue in schemaIssues) blockers.Add("Schema mismatch: " + issue);
        foreach (var pair in conversionCounts.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            warnings.Add($"Explicit value conversion required for {pair.Value} column(s): {pair.Key}. The copy stage validates every non-null source value and aborts atomically on invalid or lossy data.");
        warnings.Add("This is a structural preflight only. A passed result does not validate row values or authorize data copy, provider switch, or cutover.");
        warnings.Add("Schema comparison covers tables, columns, normalized type families, nullability, primary-key membership, and structural index/trigger/check/default parity below; sequences are reset by the copy stage.");
        warnings.AddRange(await StructuralParityWarningsAsync(
            source, sourceKind, target, targetKind, cancellationToken));
        warnings.Add("Read-only preflight only: it does not copy data, compare business balances, or authorize cutover.");

        return new DbConvReport(sourceKind, targetKind, sourceLedger.Count, targetLedger.Count,
            sourceTables.Count, targetTables.Count, sourceHealth.Detail, targetHealth.Detail,
            sourceIssues, targetIssues, schemaIssues, blockers, warnings);
    }

    public static bool IsSupportedTypeConversion(string sourceTypeFamily, string targetTypeFamily)
    {
        var source = sourceTypeFamily?.Trim().ToLowerInvariant() ?? string.Empty;
        var target = targetTypeFamily?.Trim().ToLowerInvariant() ?? string.Empty;
        return (source, target) is
            ("integer", "boolean") or
            ("text", "uuid") or
            ("text", "temporal") or
            ("text", "integer") or
            ("text", "json") or
            ("real", "numeric");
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

    /// <summary>
    /// Copies a whole SQLite company database into an already-migrated
    /// PostgreSQL database (issue 38 conversion stage). The structural
    /// preflight must pass first; the copy then runs in ONE PostgreSQL
    /// transaction: target business tables are emptied (the target's
    /// own migration ledger is kept), every source row is inserted
    /// with explicit per-column value conversion, row counts, foreign
    /// keys and journal control totals are verified, and sequences
    /// are reset. Any invalid or lossy value aborts the transaction,
    /// leaving the target exactly as it was. The source is only read.
    /// Requires a PostgreSQL role allowed to set
    /// session_replication_role (the bundled vendor role and CI
    /// superuser qualify); otherwise it fails closed before deleting.
    /// </summary>
    public static async Task<DbConvCopyReport> CopySqliteToPostgresAsync(
        DbConnection source, DbConnection target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (ReferenceEquals(source, target))
            throw new ArgumentException("Source and target connections must be different.");

        var preflight = await InspectAsync(
            source, "sqlite", target, "postgresql", cancellationToken);
        if (!preflight.PreflightPassed)
            throw new InvalidOperationException(
                "Conversion copy refused: structural preflight failed: " +
                string.Join("; ", preflight.Blockers));

        var tables = await ReadTableNamesAsync(source, "sqlite", cancellationToken);
        var targetColumns = await ReadPostgresColumnsAsync(target, cancellationToken);
        var warnings = new List<string>();
        long totalRows = 0;
        var emptyToNull = 0;

        await using var transaction =
            await target.BeginTransactionAsync(cancellationToken);
        try
        {
            await ExecuteTargetAsync(target, transaction,
                "SET LOCAL session_replication_role = replica", cancellationToken);

            foreach (var table in tables)
                await ExecuteTargetAsync(target, transaction,
                    $"DELETE FROM {Quote(table)}", cancellationToken);

            foreach (var table in tables)
            {
                var columns = targetColumns[table]
                    .Where(c => !c.Generated)
                    .ToArray();
                var columnList = string.Join(", ", columns.Select(c => Quote(c.Name)));
                var placeholders = string.Join(", ",
                    columns.Select((_, i) => "@p" + i.ToString(
                        System.Globalization.CultureInfo.InvariantCulture)));

                long sourceRows = 0;
                await using var read = source.CreateCommand();
                read.CommandText = $"SELECT {columnList} FROM {Quote(table)}";
                await using var reader =
                    await read.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    await using var insert = target.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText =
                        $"INSERT INTO {Quote(table)} ({columnList}) VALUES ({placeholders})";
                    for (var i = 0; i < columns.Length; i++)
                    {
                        var raw = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        var converted = ConvertValue(
                            raw, columns[i].DataType, columns[i].UdtName,
                            table, columns[i].Name, out var emptied);
                        if (emptied) emptyToNull++;
                        var parameter = insert.CreateParameter();
                        parameter.ParameterName = "@p" + i.ToString(
                            System.Globalization.CultureInfo.InvariantCulture);
                        parameter.Value = converted ?? DBNull.Value;
                        insert.Parameters.Add(parameter);
                    }
                    await insert.ExecuteNonQueryAsync(cancellationToken);
                    sourceRows++;
                }

                var targetRows = await ScalarLongAsync(target, transaction,
                    $"SELECT COUNT(*) FROM {Quote(table)}", cancellationToken);
                if (targetRows != sourceRows)
                    throw new InvalidDataException(
                        $"Conversion row-count mismatch on '{table}': " +
                        $"source={sourceRows}, target={targetRows}.");
                totalRows += sourceRows;
            }

            var orphans = await CountForeignKeyOrphansAsync(
                target, transaction, cancellationToken);
            if (orphans.Count > 0)
                throw new InvalidDataException(
                    "Conversion produced foreign-key orphans: " +
                    string.Join("; ", orphans));

            await ResetPostgresSequencesAsync(
                target, transaction, targetColumns, cancellationToken);

            var (sourceDebit, sourceCredit) = await JournalTotalsAsync(
                source, null, cancellationToken);
            var (targetDebit, targetCredit) = await JournalTotalsAsync(
                target, transaction, cancellationToken);
            if (Math.Abs(sourceDebit - targetDebit) > 0.005m ||
                Math.Abs(sourceCredit - targetCredit) > 0.005m)
                throw new InvalidDataException(
                    $"Conversion journal totals do not tie out: source " +
                    $"debit={sourceDebit} credit={sourceCredit}; target " +
                    $"debit={targetDebit} credit={targetCredit}.");

            await transaction.CommitAsync(cancellationToken);
            if (emptyToNull > 0)
                warnings.Add(
                    $"{emptyToNull} empty-text value(s) became NULL where " +
                    "the PostgreSQL column type cannot hold empty text.");
            return new DbConvCopyReport(
                tables.Count, totalRows, sourceDebit, targetDebit,
                sourceCredit, targetCredit, warnings);
        }
        catch
        {
            try { await transaction.RollbackAsync(cancellationToken); }
            catch { /* the original failure is the one that matters */ }
            throw;
        }
    }

    /// <summary>Strict SQLite-to-PostgreSQL value conversion. Throws
    /// <see cref="InvalidDataException"/> naming table.column on any
    /// invalid or lossy value; empty text for a non-text target
    /// becomes NULL (a NOT NULL target then aborts the copy).</summary>
    public static object? ConvertValueForPostgres(
        object? value, string dataType, string udtName, string table, string column)
        => ConvertValue(value, dataType, udtName, table, column, out _);

    private static object? ConvertValue(
        object? value, string dataType, string udtName,
        string table, string column, out bool emptyToNull)
    {
        emptyToNull = false;
        if (value is null || value is DBNull)
            return null;
        var type = (udtName ?? string.Empty).Trim().ToLowerInvariant();
        var family = (dataType ?? string.Empty).Trim().ToLowerInvariant();
        var invariant = System.Globalization.CultureInfo.InvariantCulture;

        InvalidDataException Bad(string why) => new(
            $"Conversion value rejected at {table}.{column}: {why} " +
            $"(source value '{value}', target type {family}/{type}).");

        if (value is string text && text.Length == 0 &&
            family is not ("text" or "character varying" or "character"))
        {
            emptyToNull = true;
            return null;
        }

        switch (family)
        {
            case "boolean":
                return value switch
                {
                    bool b => b,
                    long l when l is 0 or 1 => l == 1,
                    int i when i is 0 or 1 => i == 1,
                    string s when bool.TryParse(s, out var parsed) => parsed,
                    string s when s is "0" or "1" => s == "1",
                    _ => throw Bad("not a boolean value")
                };
            case "smallint" or "integer" or "bigint":
                return value switch
                {
                    long l => l,
                    int i => (long)i,
                    double d when d == Math.Truncate(d) &&
                        d is >= -9.223372036854776E18 and <= 9.223372036854776E18
                        => (long)d,
                    string s when long.TryParse(s, System.Globalization.NumberStyles.Integer,
                        invariant, out var parsed) => parsed,
                    _ => throw Bad("not an integral value")
                };
            case "numeric" or "decimal" or "real" or "double precision":
                return value switch
                {
                    long l => (decimal)l,
                    int i => (decimal)i,
                    double d when double.IsFinite(d) => Convert.ToDecimal(d),
                    float f when float.IsFinite(f) => Convert.ToDecimal(f),
                    string s when decimal.TryParse(s,
                        System.Globalization.NumberStyles.Number, invariant,
                        out var parsed) => parsed,
                    _ => throw Bad("not a numeric value")
                };
            case "uuid":
                return value is string uuidText &&
                    Guid.TryParse(uuidText, out var guid)
                    ? guid
                    : throw Bad("not a UUID value");
            case "date":
                return value is string dateText &&
                    DateOnly.TryParse(dateText, invariant,
                        System.Globalization.DateTimeStyles.None, out var date)
                    ? date
                    : throw Bad("not a date value");
            case "timestamp without time zone" or "timestamp with time zone":
                if (value is string stampText &&
                    DateTime.TryParse(stampText, invariant,
                        System.Globalization.DateTimeStyles.RoundtripKind,
                        out var stamp))
                    return family == "timestamp with time zone"
                        ? new DateTimeOffset(DateTime.SpecifyKind(
                            stamp, DateTimeKind.Utc))
                        : stamp;
                throw Bad("not a timestamp value");
            case "time without time zone" or "time with time zone":
                return value is string timeText &&
                    TimeOnly.TryParse(timeText, invariant,
                        System.Globalization.DateTimeStyles.None, out var time)
                    ? time
                    : throw Bad("not a time value");
            case "json" or "jsonb":
                if (value is not string json)
                    throw Bad("not a JSON text value");
                try
                {
                    using var document = System.Text.Json.JsonDocument.Parse(json);
                }
                catch (System.Text.Json.JsonException)
                {
                    throw Bad("invalid JSON");
                }
                return json;
            case "bytea":
                return value is byte[] bytes
                    ? bytes
                    : throw Bad("not a binary value");
            case "text" or "character varying" or "character":
                return value switch
                {
                    string s => s,
                    long l => l.ToString(invariant),
                    int i => i.ToString(invariant),
                    double d => d.ToString("R", invariant),
                    Guid g => g.ToString(),
                    _ => throw Bad("cannot be represented as text without loss")
                };
            default:
                throw Bad($"unsupported target type family '{family}'");
        }
    }

    private sealed record PgColumn(
        string Name, string DataType, string UdtName, bool Generated);

    private static async Task<Dictionary<string, List<PgColumn>>> ReadPostgresColumnsAsync(
        DbConnection target, CancellationToken ct)
    {
        var result = new Dictionary<string, List<PgColumn>>(
            StringComparer.OrdinalIgnoreCase);
        await using var command = target.CreateCommand();
        command.CommandText = """
            SELECT table_name, column_name, data_type, udt_name, is_generated
            FROM information_schema.columns
            WHERE table_schema = 'public'
            ORDER BY table_name, ordinal_position;
            """;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var table = reader.GetString(0);
            if (!result.TryGetValue(table, out var list))
                result[table] = list = new List<PgColumn>();
            list.Add(new PgColumn(
                reader.GetString(1), reader.GetString(2), reader.GetString(3),
                string.Equals(reader.GetString(4), "ALWAYS",
                    StringComparison.OrdinalIgnoreCase)));
        }
        return result;
    }

    private static async Task<List<string>> CountForeignKeyOrphansAsync(
        DbConnection target, DbTransaction transaction, CancellationToken ct)
    {
        var keys = new Dictionary<string, (string Source, string Dest,
            List<(string SourceColumn, string DestColumn)> Pairs)>(
            StringComparer.OrdinalIgnoreCase);
        await using (var command = target.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT con.conname, src.relname, dst.relname,
                       sa.attname, da.attname
                FROM pg_constraint con
                JOIN pg_class src ON src.oid = con.conrelid
                JOIN pg_class dst ON dst.oid = con.confrelid
                JOIN LATERAL unnest(con.conkey)
                     WITH ORDINALITY AS k(attnum, ord) ON true
                JOIN pg_attribute sa
                     ON sa.attrelid = src.oid AND sa.attnum = k.attnum
                JOIN LATERAL unnest(con.confkey)
                     WITH ORDINALITY AS fk(attnum, ord) ON fk.ord = k.ord
                JOIN pg_attribute da
                     ON da.attrelid = dst.oid AND da.attnum = fk.attnum
                WHERE con.contype = 'f'
                  AND src.relnamespace = 'public'::regnamespace
                ORDER BY con.conname, k.ord;
                """;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                if (!keys.TryGetValue(name, out var entry))
                    keys[name] = entry = (reader.GetString(1),
                        reader.GetString(2),
                        new List<(string, string)>());
                entry.Pairs.Add((reader.GetString(3), reader.GetString(4)));
            }
        }

        var orphans = new List<string>();
        foreach (var (name, (sourceTable, destTable, pairs)) in keys)
        {
            var notNull = string.Join(" AND ",
                pairs.Select(p => $"s.{Quote(p.SourceColumn)} IS NOT NULL"));
            var match = string.Join(" AND ",
                pairs.Select(p =>
                    $"d.{Quote(p.DestColumn)} = s.{Quote(p.SourceColumn)}"));
            var count = await ScalarLongAsync(target, transaction,
                $"SELECT COUNT(*) FROM {Quote(sourceTable)} s WHERE {notNull} " +
                $"AND NOT EXISTS (SELECT 1 FROM {Quote(destTable)} d WHERE {match})",
                ct);
            if (count > 0)
                orphans.Add($"{name} on {sourceTable}: {count} orphan row(s)");
        }
        return orphans;
    }

    private static async Task ResetPostgresSequencesAsync(
        DbConnection target, DbTransaction transaction,
        Dictionary<string, List<PgColumn>> targetColumns, CancellationToken ct)
    {
        foreach (var (table, columns) in targetColumns)
        {
            if (string.Equals(table, "schema_migrations",
                    StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var column in columns.Where(c =>
                         c.DataType is "smallint" or "integer" or "bigint"))
            {
                await using var command = target.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    "SELECT pg_get_serial_sequence(@table, @column)";
                AddTextParameter(command, "@table", "public." + table);
                AddTextParameter(command, "@column", column.Name);
                var sequence = await command.ExecuteScalarAsync(ct) as string;
                if (string.IsNullOrEmpty(sequence))
                    continue;
                await ExecuteTargetAsync(target, transaction,
                    $"SELECT setval('{sequence.Replace("'", "''")}', " +
                    $"COALESCE((SELECT MAX({Quote(column.Name)}) FROM {Quote(table)}), 1), " +
                    $"EXISTS (SELECT 1 FROM {Quote(table)}))", ct);
            }
        }
    }

    private static async Task<(decimal Debit, decimal Credit)> JournalTotalsAsync(
        DbConnection connection, DbTransaction? transaction, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT COALESCE(SUM(debit),0), COALESCE(SUM(credit),0) " +
            "FROM journal_entry_lines";
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return (0m, 0m);
        return (Convert.ToDecimal(reader.GetValue(0),
                    System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToDecimal(reader.GetValue(1),
                    System.Globalization.CultureInfo.InvariantCulture));
    }

    private static async Task ExecuteTargetAsync(
        DbConnection target, DbTransaction transaction, string sql,
        CancellationToken ct)
    {
        await using var command = target.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<long> ScalarLongAsync(
        DbConnection connection, DbTransaction transaction, string sql,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct) ?? 0L,
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void AddTextParameter(
        DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"") + "\"";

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
        var directory = ResolveMigrationDirectory(provider);
        var expected = MigrationBundleReader.Load(directory);
        MigrationBundleReader.ValidateManifest(directory, provider, expected);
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
        // Packed bundle (customer install): no loose folder exists.
        if (ProtPack.Contains($"dba/mig/{provider}/sys.sql"))
            return Path.Combine(AppContext.BaseDirectory, "dba", "mig", provider);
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
            : "SELECT table_name FROM information_schema.tables WHERE table_type='BASE TABLE' AND table_schema = 'public' AND table_name <> 'schema_migrations' ORDER BY table_name;";
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(0));
        return result;
    }

    private sealed record ColumnShape(string TypeFamily, bool Nullable, bool PrimaryKey);

    private static async Task<Dictionary<string, ColumnShape>> ReadColumnsAsync(
        DbConnection connection, string provider, string table, CancellationToken ct)
    {
        var result = new Dictionary<string, ColumnShape>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        if (provider == "sqlite")
        {
            var escaped = table.Replace("\"", "\"\"");
            command.CommandText = $"PRAGMA table_info(\"{escaped}\");";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(1);
                var declaredType = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                var notNull = Convert.ToInt32(reader.GetValue(3)) != 0;
                var primaryKey = Convert.ToInt32(reader.GetValue(5)) != 0;
                result[name] = new ColumnShape(NormalizeSqliteType(declaredType), !notNull && !primaryKey, primaryKey);
            }
            return result;
        }

        command.CommandText = """
            SELECT column_name, data_type, is_nullable
            FROM information_schema.columns
            WHERE table_schema = 'public' AND lower(table_name) = lower(@table)
            ORDER BY ordinal_position;
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@table";
        parameter.Value = table.Contains('.') ? table[(table.LastIndexOf('.') + 1)..] : table;
        command.Parameters.Add(parameter);
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                var type = reader.GetString(1);
                var nullable = string.Equals(reader.GetString(2), "YES", StringComparison.OrdinalIgnoreCase);
                result[name] = new ColumnShape(NormalizePostgresType(type), nullable, false);
            }
        }

        await using var pk = connection.CreateCommand();
        pk.CommandText = """
            SELECT kcu.column_name
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
              ON tc.constraint_name = kcu.constraint_name
             AND tc.table_schema = kcu.table_schema
             AND tc.table_name = kcu.table_name
            WHERE tc.constraint_type = 'PRIMARY KEY'
              AND tc.table_schema = 'public'
              AND lower(tc.table_name) = lower(@table);
            """;
        var pkParameter = pk.CreateParameter();
        pkParameter.ParameterName = "@table";
        pkParameter.Value = table.Contains('.') ? table[(table.LastIndexOf('.') + 1)..] : table;
        pk.Parameters.Add(pkParameter);
        await using var pkReader = await pk.ExecuteReaderAsync(ct);
        while (await pkReader.ReadAsync(ct))
        {
            var name = pkReader.GetString(0);
            if (result.TryGetValue(name, out var shape))
                result[name] = shape with { PrimaryKey = true, Nullable = false };
        }
        return result;
    }

    private static string NormalizeSqliteType(string declaredType)
    {
        var type = declaredType.Trim().ToUpperInvariant();
        if (type.Contains("INT", StringComparison.Ordinal)) return "integer";
        if (type.Contains("CHAR", StringComparison.Ordinal) ||
            type.Contains("CLOB", StringComparison.Ordinal) ||
            type.Contains("TEXT", StringComparison.Ordinal)) return "text";
        if (type.Length == 0 || type.Contains("BLOB", StringComparison.Ordinal)) return "blob";
        if (type.Contains("REAL", StringComparison.Ordinal) ||
            type.Contains("FLOA", StringComparison.Ordinal) ||
            type.Contains("DOUB", StringComparison.Ordinal)) return "real";
        if (type.Contains("BOOL", StringComparison.Ordinal)) return "boolean";
        if (type.Contains("DATE", StringComparison.Ordinal) ||
            type.Contains("TIME", StringComparison.Ordinal)) return "temporal";
        if (type.Contains("JSON", StringComparison.Ordinal)) return "json";
        return "numeric";
    }

    private static string NormalizePostgresType(string dataType)
    {
        var type = dataType.Trim().ToLowerInvariant();
        return type switch
        {
            "smallint" or "integer" or "bigint" => "integer",
            "numeric" or "decimal" => "numeric",
            "real" or "double precision" => "real",
            "character" or "character varying" or "text" => "text",
            "boolean" => "boolean",
            "date" or "time without time zone" or "time with time zone" or
                "timestamp without time zone" or "timestamp with time zone" => "temporal",
            "bytea" => "blob",
            "json" or "jsonb" => "json",
            "uuid" => "uuid",
            _ => type
        };
    }


    /// <summary>
    /// Structural parity beyond tables/columns (issue 38): index names
    /// with uniqueness, trigger names per table, check-constraint counts
    /// per table, and columns carrying a default. Dialect expression
    /// text is not compared (SQLite/PG spell defaults and checks
    /// differently, and one PG trigger can cover the insert/update pair
    /// SQLite needs), so mismatches are warnings with examples, never
    /// silent and never a false blocker for a known grouping.
    /// </summary>
    private static async Task<List<string>> StructuralParityWarningsAsync(
        DbConnection source, string sourceKind,
        DbConnection target, string targetKind, CancellationToken ct)
    {
        var warnings = new List<string>();
        foreach (var (label, query) in new[]
        {
            ("index", "index"), ("trigger", "trigger"),
            ("check-constraint count", "check"), ("defaulted column", "default")
        })
        {
            var left = await ReadStructureAsync(source, sourceKind, query, ct);
            var right = await ReadStructureAsync(target, targetKind, query, ct);
            var onlyLeft = left.Except(right, StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            var onlyRight = right.Except(left, StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            if (onlyLeft.Count == 0 && onlyRight.Count == 0)
            {
                warnings.Add($"Structural parity: {label} sets match ({left.Count}).");
                continue;
            }
            static string Examples(List<string> items) =>
                string.Join(", ", items.Take(8)) + (items.Count > 8 ? ", ..." : "");
            warnings.Add(
                $"Structural parity: {label} sets differ " +
                $"(source-only {onlyLeft.Count}: {Examples(onlyLeft)}; " +
                $"target-only {onlyRight.Count}: {Examples(onlyRight)}). " +
                "Review before cutover; known dialect groupings may explain trigger pairs.");
        }
        return warnings;
    }

    private static async Task<HashSet<string>> ReadStructureAsync(
        DbConnection connection, string provider, string kind, CancellationToken ct)
    {
        var sql = (provider, kind) switch
        {
            ("sqlite", "index") =>
                "SELECT lower(m.tbl_name) || '.' || lower(m.name) || CASE WHEN i.\"unique\" = 1 THEN ':unique' ELSE '' END " +
                "FROM sqlite_master m JOIN pragma_index_list(m.tbl_name) i ON i.name = m.name " +
                "WHERE m.type = 'index' AND m.name NOT LIKE 'sqlite_%';",
            ("postgresql", "index") =>
                "SELECT lower(t.relname) || '.' || lower(i.relname) || CASE WHEN x.indisunique THEN ':unique' ELSE '' END " +
                "FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid " +
                "JOIN pg_class t ON t.oid = x.indrelid " +
                "JOIN pg_namespace n ON n.oid = t.relnamespace WHERE n.nspname = 'public';",
            ("sqlite", "trigger") =>
                "SELECT lower(tbl_name) || '.' || lower(name) FROM sqlite_master WHERE type = 'trigger';",
            ("postgresql", "trigger") =>
                "SELECT lower(t.relname) || '.' || lower(g.tgname) FROM pg_trigger g " +
                "JOIN pg_class t ON t.oid = g.tgrelid JOIN pg_namespace n ON n.oid = t.relnamespace " +
                "WHERE NOT g.tgisinternal AND n.nspname = 'public';",
            ("sqlite", "check") =>
                "SELECT lower(name) || ':' || (length(upper(sql)) - length(replace(upper(sql), 'CHECK', ''))) / 5 " +
                "FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND sql IS NOT NULL;",
            ("postgresql", "check") =>
                "SELECT lower(t.relname) || ':' || count(c.oid) FROM pg_class t " +
                "JOIN pg_namespace n ON n.oid = t.relnamespace AND n.nspname = 'public' " +
                "LEFT JOIN pg_constraint c ON c.conrelid = t.oid AND c.contype = 'c' " +
                "WHERE t.relkind = 'r' GROUP BY t.relname;",
            ("sqlite", "default") =>
                "SELECT lower(m.name) || '.' || lower(p.name) FROM sqlite_master m " +
                "JOIN pragma_table_info(m.name) p WHERE m.type = 'table' " +
                "AND m.name NOT LIKE 'sqlite_%' AND p.dflt_value IS NOT NULL;",
            ("postgresql", "default") =>
                "SELECT lower(table_name) || '.' || lower(column_name) " +
                "FROM information_schema.columns WHERE table_schema = 'public' " +
                "AND column_default IS NOT NULL;",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            if (!reader.IsDBNull(0)) result.Add(reader.GetString(0));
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
    IReadOnlyList<string> SchemaIssues,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Warnings)
{
    public bool PreflightPassed => Blockers.Count == 0;
}

/// <summary>Result of a committed SQLite-to-PostgreSQL conversion copy.</summary>
public sealed record DbConvCopyReport(
    int Tables, long Rows,
    decimal SourceDebit, decimal TargetDebit,
    decimal SourceCredit, decimal TargetCredit,
    IReadOnlyList<string> Warnings);
}

// ========== DbHlth.cs ==========
namespace ShouTech.Infrastructure
{
/// <summary>Checks connectivity using the supported SQLite and PostgreSQL providers.</summary>
public sealed class DatabaseHealth : IDatabaseHealth
{
    private readonly string _connectionString;
    private readonly string _provider;
    private readonly TimeSpan _timeout;

    public DatabaseHealth(string provider, string connectionString, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = Normalize(provider);
        _connectionString = connectionString;
        _timeout = timeout ?? TimeSpan.FromSeconds(5);
    }

    public async Task<DatabaseHealthResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await using var connection = _provider == "SQLite"
                ? (System.Data.Common.DbConnection)new SqliteConnection(_connectionString)
                : new GuardedPgConnection(_connectionString);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(_timeout);
            await connection.OpenAsync(timeoutSource.Token).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(timeoutSource.Token).ConfigureAwait(false);
            stopwatch.Stop();
            return new DatabaseHealthResult(true, _provider, "Database connection is healthy.", stopwatch.Elapsed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new DatabaseHealthResult(false, _provider, "Database connection timed out.", stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new DatabaseHealthResult(false, _provider, ex.Message, stopwatch.Elapsed);
        }
    }

    private static string Normalize(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
}
