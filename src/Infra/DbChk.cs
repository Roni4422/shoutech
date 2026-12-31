using System.Data;
using System.Data.Common;
using ShouTech.Domain;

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

        var schemaIssues = new List<string>();
        var conversionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var sourceSet = new HashSet<string>(sourceTables, StringComparer.OrdinalIgnoreCase);
        var targetSet = new HashSet<string>(targetTables, StringComparer.OrdinalIgnoreCase);
        foreach (var table in sourceSet.Except(targetSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
            schemaIssues.Add($"Target is missing table '{table}'.");
        foreach (var table in targetSet.Except(sourceSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
            schemaIssues.Add($"Target has extra table '{table}'.");

        var sourceColumnShapes = new Dictionary<string, Dictionary<string, ColumnShape>>(StringComparer.OrdinalIgnoreCase);
        var targetColumnShapes = new Dictionary<string, Dictionary<string, ColumnShape>>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in sourceSet.Intersect(targetSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
        {
            var sourceColumns = await ReadColumnsAsync(source, sourceKind, table, cancellationToken);
            var targetColumns = await ReadColumnsAsync(target, targetKind, table, cancellationToken);
            sourceColumnShapes[table] = sourceColumns;
            targetColumnShapes[table] = targetColumns;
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
                if (left.PrimaryKeyOrder != right.PrimaryKeyOrder)
                    schemaIssues.Add($"Column '{table}.{column}' has different primary-key membership or ordinal position.");
                if (!string.Equals(left.GeneratedKind, right.GeneratedKind, StringComparison.OrdinalIgnoreCase))
                    schemaIssues.Add($"Column '{table}.{column}' has different generated-column mode ({left.GeneratedKind} vs {right.GeneratedKind}).");
                if (!string.Equals(left.IdentityMode, right.IdentityMode, StringComparison.OrdinalIgnoreCase))
                    schemaIssues.Add($"Column '{table}.{column}' has different identity/sequence generation semantics ({left.IdentityMode} vs {right.IdentityMode}).");

                var identityDefaultsEquivalent = string.Equals(left.IdentityMode, "BY DEFAULT", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(right.IdentityMode, "BY DEFAULT", StringComparison.OrdinalIgnoreCase);
                if (!identityDefaultsEquivalent && !string.Equals(
                    NormalizeDefaultExpressionForComparison(left.DefaultExpression, left.TypeFamily, right.TypeFamily),
                    NormalizeDefaultExpressionForComparison(right.DefaultExpression, right.TypeFamily, left.TypeFamily),
                    StringComparison.OrdinalIgnoreCase))
                    schemaIssues.Add($"Column '{table}.{column}' has different default expressions.");

                if (!string.IsNullOrWhiteSpace(left.GeneratedKind) || !string.IsNullOrWhiteSpace(right.GeneratedKind))
                {
                    var leftExpression = NormalizeIndexSqlTokens(left.GenerationExpression);
                    var rightExpression = NormalizeIndexSqlTokens(right.GenerationExpression);
                    if (leftExpression.Length == 0 || rightExpression.Length == 0
                        || !string.Equals(leftExpression, rightExpression, StringComparison.OrdinalIgnoreCase))
                        warnings.Add($"Generated expression parity for '{table}.{column}' requires manual review; the providers expose different expression metadata.");
                }
            }
        }

        var sourceForeignKeys = await ReadForeignKeySignaturesAsync(source, sourceKind, sourceTables, cancellationToken);
        var targetForeignKeys = await ReadForeignKeySignaturesAsync(target, targetKind, targetTables, cancellationToken);
        var sourceForeignKeySet = new HashSet<string>(sourceForeignKeys, StringComparer.OrdinalIgnoreCase);
        var targetForeignKeySet = new HashSet<string>(targetForeignKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var signature in sourceForeignKeySet.Except(targetForeignKeySet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            schemaIssues.Add($"Target is missing foreign key '{signature}'.");
        foreach (var signature in targetForeignKeySet.Except(sourceForeignKeySet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            schemaIssues.Add($"Target has extra foreign key '{signature}'.");

        var sourceDeferrability = await ReadForeignKeyDeferrabilityCountsAsync(source, sourceKind, sourceTables, cancellationToken);
        var targetDeferrability = await ReadForeignKeyDeferrabilityCountsAsync(target, targetKind, targetTables, cancellationToken);
        foreach (var table in sourceDeferrability.Keys.Union(targetDeferrability.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var left = sourceDeferrability.GetValueOrDefault(table, new ForeignKeyDeferrability(0, 0));
            var right = targetDeferrability.GetValueOrDefault(table, new ForeignKeyDeferrability(0, 0));
            if (left != right)
                schemaIssues.Add($"Table '{table}' has different foreign-key deferrability counts ({left.Deferrable}/{left.InitiallyDeferred} vs {right.Deferrable}/{right.InitiallyDeferred}).");
        }

        var sourceCheckExpressions = await ReadCheckConstraintSignaturesAsync(source, sourceKind, sourceTables, schemaIssues, cancellationToken);
        var targetCheckExpressions = await ReadCheckConstraintSignaturesAsync(target, targetKind, targetTables, schemaIssues, cancellationToken);
        foreach (var table in sourceCheckExpressions.Keys.Union(targetCheckExpressions.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var left = sourceCheckExpressions.GetValueOrDefault(table) ?? new List<string>();
            var right = targetCheckExpressions.GetValueOrDefault(table) ?? new List<string>();
            var sourceColumnsForTable = sourceColumnShapes.GetValueOrDefault(table)
                ?? new Dictionary<string, ColumnShape>(StringComparer.OrdinalIgnoreCase);
            var targetColumnsForTable = targetColumnShapes.GetValueOrDefault(table)
                ?? new Dictionary<string, ColumnShape>(StringComparer.OrdinalIgnoreCase);
            var effectiveLeft = left.Where(expression =>
                !IsBooleanDomainCheck(expression,
                    sourceColumnsForTable.TryGetValue(GetBooleanCheckColumn(expression), out var sourceColumn)
                        ? sourceColumn.TypeFamily : string.Empty,
                    targetColumnsForTable.TryGetValue(GetBooleanCheckColumn(expression), out var targetColumn)
                        ? targetColumn.TypeFamily : string.Empty)).ToList();

            if (effectiveLeft.Count != right.Count)
                schemaIssues.Add($"Table '{table}' has a different number of effective CHECK constraints after accounting for native boolean columns ({effectiveLeft.Count} vs {right.Count}).");

            if (!new HashSet<string>(effectiveLeft, StringComparer.OrdinalIgnoreCase).SetEquals(right))
                warnings.Add($"Table '{table}' CHECK expressions differ after conservative normalization; manual semantic review is required before provider cutover.");
        }

        var sourceTriggers = await ReadTriggerSignaturesAsync(source, sourceKind, sourceTables, schemaIssues, cancellationToken);
        var targetTriggers = await ReadTriggerSignaturesAsync(target, targetKind, targetTables, schemaIssues, cancellationToken);
        var sourceTriggerSet = new HashSet<string>(sourceTriggers, StringComparer.OrdinalIgnoreCase);
        var targetTriggerSet = new HashSet<string>(targetTriggers, StringComparer.OrdinalIgnoreCase);
        foreach (var signature in sourceTriggerSet.Except(targetTriggerSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            schemaIssues.Add($"Target is missing trigger shape '{signature}'.");
        foreach (var signature in targetTriggerSet.Except(sourceTriggerSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            schemaIssues.Add($"Target has extra trigger shape '{signature}'.");

        var sourceIndexes = await ReadIndexSignaturesAsync(source, sourceKind, sourceTables, schemaIssues, cancellationToken);
        var targetIndexes = await ReadIndexSignaturesAsync(target, targetKind, targetTables, schemaIssues, cancellationToken);
        var sourceIndexSet = new HashSet<string>(sourceIndexes, StringComparer.OrdinalIgnoreCase);
        var targetIndexSet = new HashSet<string>(targetIndexes, StringComparer.OrdinalIgnoreCase);
        foreach (var signature in sourceIndexSet.Except(targetIndexSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            schemaIssues.Add($"Target is missing index '{signature}'.");
        foreach (var signature in targetIndexSet.Except(sourceIndexSet, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            schemaIssues.Add($"Target has extra index '{signature}'.");

        foreach (var issue in schemaIssues) blockers.Add("Schema mismatch: " + issue);
        foreach (var pair in conversionCounts.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            warnings.Add($"Explicit value conversion required for {pair.Value} column(s): {pair.Key}. The future copy stage must validate every non-null source value and abort atomically on invalid or lossy data.");
        warnings.Add("This is a structural preflight only. A passed result does not validate row values or authorize data copy, provider switch, or cutover.");
        warnings.Add("Schema comparison covers tables, columns (including generated-column mode and identity/sequence generation semantics), normalized type families/defaults, nullability, primary-key membership, foreign-key column mappings/actions and deferrability counts, index uniqueness/method/ordered key terms/partial predicates, trigger timing/event/row-level shape, and CHECK counts plus normalized expression signatures. Trigger body semantics, generated-expression equivalence, and live sequence-state parity still require explicit review.");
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

    private sealed record ColumnShape(
        string TypeFamily, bool Nullable, int PrimaryKeyOrder, string DefaultExpression,
        string GeneratedKind, string IdentityMode, string GenerationExpression);

    private static async Task<Dictionary<string, ColumnShape>> ReadColumnsAsync(
        DbConnection connection, string provider, string table, CancellationToken ct)
    {
        var result = new Dictionary<string, ColumnShape>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        if (provider == "sqlite")
        {
            var escaped = table.Replace("\"", "\"\"");
            command.CommandText = $"PRAGMA table_xinfo(\"{escaped}\");";
            var sqliteColumns = new List<(string Name, string Type, bool NotNull, int PrimaryKeyOrder, string DefaultExpression, int Hidden)>();
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    sqliteColumns.Add((
                        reader.GetString(1),
                        reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        Convert.ToInt32(reader.GetValue(3)) != 0,
                        Convert.ToInt32(reader.GetValue(5)),
                        reader.IsDBNull(4) ? string.Empty : Convert.ToString(reader.GetValue(4), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                        reader.FieldCount > 6 ? Convert.ToInt32(reader.GetValue(6)) : 0));
                }
            }

            var primaryKeyCount = sqliteColumns.Count(x => x.PrimaryKeyOrder > 0);
            var tableSql = string.Empty;
            await using (var definition = connection.CreateCommand())
            {
                definition.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = @table;";
                var tableParameter = definition.CreateParameter();
                tableParameter.ParameterName = "@table";
                tableParameter.Value = table;
                definition.Parameters.Add(tableParameter);
                tableSql = Convert.ToString(
                    await definition.ExecuteScalarAsync(ct),
                    System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            }

            var strictTable = System.Text.RegularExpressions.Regex.IsMatch(
                tableSql, @"\bSTRICT\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var withoutRowId = System.Text.RegularExpressions.Regex.IsMatch(
                tableSql, @"\bWITHOUT\s+ROWID\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var hasPrimaryKeyIndex = false;
            await using (var indexes = connection.CreateCommand())
            {
                indexes.CommandText = $"PRAGMA index_list(\"{escaped}\");";
                await using var indexReader = await indexes.ExecuteReaderAsync(ct);
                while (await indexReader.ReadAsync(ct))
                {
                    if (!indexReader.IsDBNull(3)
                        && string.Equals(indexReader.GetString(3), "pk", StringComparison.OrdinalIgnoreCase))
                    {
                        hasPrimaryKeyIndex = true;
                        break;
                    }
                }
            }

            foreach (var column in sqliteColumns)
            {
                var integerRowIdAlias = primaryKeyCount == 1
                    && column.PrimaryKeyOrder == 1
                    && string.Equals(column.Type.Trim(), "INTEGER", StringComparison.OrdinalIgnoreCase)
                    && !hasPrimaryKeyIndex
                    && !withoutRowId;
                var primaryKeyImplicitlyNotNull = column.PrimaryKeyOrder > 0
                    && (strictTable || withoutRowId || integerRowIdAlias);
                var generatedKind = column.Hidden switch
                {
                    2 => "VIRTUAL",
                    3 => "STORED",
                    1 => "HIDDEN",
                    _ => string.Empty
                };
                result[column.Name] = new ColumnShape(
                    NormalizeSqliteType(column.Type),
                    !column.NotNull && !primaryKeyImplicitlyNotNull,
                    column.PrimaryKeyOrder,
                    column.DefaultExpression,
                    generatedKind,
                    integerRowIdAlias ? "BY DEFAULT" : string.Empty,
                    string.Empty);
            }
            return result;
        }

        command.CommandText = """
            SELECT column_name, data_type, is_nullable, column_default,
                   is_generated, generation_expression, is_identity, identity_generation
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
                var defaultExpression = reader.IsDBNull(3)
                    ? string.Empty
                    : Convert.ToString(reader.GetValue(3), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                var generatedKind = !reader.IsDBNull(4)
                    && string.Equals(reader.GetString(4), "ALWAYS", StringComparison.OrdinalIgnoreCase)
                    ? "STORED"
                    : string.Empty;
                var generationExpression = reader.IsDBNull(5)
                    ? string.Empty
                    : Convert.ToString(reader.GetValue(5), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                var isIdentity = !reader.IsDBNull(6)
                    && string.Equals(reader.GetString(6), "YES", StringComparison.OrdinalIgnoreCase);
                var identityMode = isIdentity
                    ? (reader.IsDBNull(7) ? string.Empty : reader.GetString(7).ToUpperInvariant())
                    : defaultExpression.Contains("nextval(", StringComparison.OrdinalIgnoreCase) ? "BY DEFAULT" : string.Empty;
                result[name] = new ColumnShape(
                    NormalizePostgresType(type), nullable, 0, defaultExpression,
                    generatedKind, identityMode, generationExpression);
            }
        }

        await using var pk = connection.CreateCommand();
        pk.CommandText = """
            SELECT kcu.column_name, kcu.ordinal_position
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
            var primaryKeyOrder = Convert.ToInt32(pkReader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
            if (result.TryGetValue(name, out var shape))
                result[name] = shape with { PrimaryKeyOrder = primaryKeyOrder, Nullable = false };
        }
        return result;
    }

    private sealed record SqliteForeignKeyPart(
        int Id, int Sequence, string ReferencedTable, string SourceColumn,
        string ReferencedColumn, string OnUpdate, string OnDelete, string Match);

    private static async Task<List<string>> ReadForeignKeySignaturesAsync(
        DbConnection connection, string provider, IReadOnlyList<string> tables, CancellationToken ct)
    {
        var result = new List<string>();
        if (provider == "sqlite")
        {
            foreach (var table in tables)
            {
                var escaped = table.Replace("\"", "\"\"");
                await using var command = connection.CreateCommand();
                command.CommandText = $"PRAGMA foreign_key_list(\"{escaped}\");";
                var parts = new List<SqliteForeignKeyPart>();
                await using (var reader = await command.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        parts.Add(new SqliteForeignKeyPart(
                            Convert.ToInt32(reader.GetValue(0)),
                            Convert.ToInt32(reader.GetValue(1)),
                            reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                            reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                            reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                            reader.IsDBNull(5) ? "NO ACTION" : reader.GetString(5),
                            reader.IsDBNull(6) ? "NO ACTION" : reader.GetString(6),
                            reader.IsDBNull(7) ? "NONE" : reader.GetString(7)));
                    }
                }

                foreach (var group in parts.GroupBy(x => x.Id))
                {
                    var ordered = group.OrderBy(x => x.Sequence).ToArray();
                    var referencedColumns = ordered.All(x => string.IsNullOrWhiteSpace(x.ReferencedColumn))
                        ? await ReadPrimaryKeyColumnsAsync(connection, ordered[0].ReferencedTable, ct)
                        : ordered.Select(x => x.ReferencedColumn).ToArray();
                    if (referencedColumns.Length != ordered.Length)
                    {
                        result.Add(BuildForeignKeySignature(
                            table, ordered.Select(x => x.SourceColumn), ordered[0].ReferencedTable,
                            new[] { "<unresolved-primary-key>" }, ordered[0].OnUpdate,
                            ordered[0].OnDelete, ordered[0].Match));
                        continue;
                    }

                    result.Add(BuildForeignKeySignature(
                        table, ordered.Select(x => x.SourceColumn), ordered[0].ReferencedTable,
                        referencedColumns, ordered[0].OnUpdate, ordered[0].OnDelete, ordered[0].Match));
                }
            }

            return result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT source_table.relname,
                       target_table.relname,
                       array_agg(source_column.attname::text ORDER BY source_key.ordinality),
                       array_agg(target_column.attname::text ORDER BY source_key.ordinality),
                       constraint_row.confupdtype::text,
                       constraint_row.confdeltype::text,
                       constraint_row.confmatchtype::text
                FROM pg_constraint AS constraint_row
                JOIN pg_class AS source_table
                  ON source_table.oid = constraint_row.conrelid
                JOIN pg_namespace AS source_schema
                  ON source_schema.oid = source_table.relnamespace
                JOIN pg_class AS target_table
                  ON target_table.oid = constraint_row.confrelid
                CROSS JOIN LATERAL unnest(constraint_row.conkey)
                    WITH ORDINALITY AS source_key(attnum, ordinality)
                CROSS JOIN LATERAL unnest(constraint_row.confkey)
                    WITH ORDINALITY AS target_key(attnum, ordinality)
                JOIN pg_attribute AS source_column
                  ON source_column.attrelid = source_table.oid
                 AND source_column.attnum = source_key.attnum
                JOIN pg_attribute AS target_column
                  ON target_column.attrelid = target_table.oid
                 AND target_column.attnum = target_key.attnum
                WHERE constraint_row.contype = 'f'
                  AND source_schema.nspname = 'public'
                  AND source_key.ordinality = target_key.ordinality
                GROUP BY source_table.relname, target_table.relname,
                         constraint_row.conname, constraint_row.confupdtype,
                         constraint_row.confdeltype, constraint_row.confmatchtype
                ORDER BY source_table.relname, constraint_row.conname;
                """;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var sourceColumns = reader.GetFieldValue<string[]>(2);
                var targetColumns = reader.GetFieldValue<string[]>(3);
                result.Add(BuildForeignKeySignature(
                    reader.GetString(0), sourceColumns, reader.GetString(1), targetColumns,
                    NormalizePostgresAction(reader.GetString(4)),
                    NormalizePostgresAction(reader.GetString(5)),
                    NormalizePostgresMatch(reader.GetString(6))));
            }
        }

        return result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static async Task<string[]> ReadPrimaryKeyColumnsAsync(
        DbConnection connection, string table, CancellationToken ct)
    {
        var escaped = table.Replace("\"", "\"\"");
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{escaped}\");";
        var columns = new List<(int Position, string Name)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var position = Convert.ToInt32(reader.GetValue(5));
            if (position > 0)
                columns.Add((position, reader.GetString(1)));
        }
        return columns.OrderBy(x => x.Position).Select(x => x.Name).ToArray();
    }

    private static string BuildForeignKeySignature(
        string sourceTable, IEnumerable<string> sourceColumns, string targetTable,
        IEnumerable<string> targetColumns, string onUpdate, string onDelete, string match)
        => string.Join("|",
            sourceTable.ToLowerInvariant(),
            string.Join(",", sourceColumns.Select(x => x.ToLowerInvariant())),
            targetTable.ToLowerInvariant(),
            string.Join(",", targetColumns.Select(x => x.ToLowerInvariant())),
            NormalizeSqliteAction(onUpdate),
            NormalizeSqliteAction(onDelete),
            NormalizeSqliteMatch(match));

    private static string NormalizeSqliteAction(string action)
        => action.Trim().ToUpperInvariant() switch
        {
            "NO ACTION" => "no action",
            "RESTRICT" => "restrict",
            "CASCADE" => "cascade",
            "SET NULL" => "set null",
            "SET DEFAULT" => "set default",
            _ => action.Trim().ToLowerInvariant()
        };

    private static string NormalizePostgresAction(string action)
        => action.Trim().ToLowerInvariant() switch
        {
            "a" => "no action",
            "r" => "restrict",
            "c" => "cascade",
            "n" => "set null",
            "d" => "set default",
            _ => action.Trim().ToLowerInvariant()
        };

    private static string NormalizeSqliteMatch(string match)
        => match.Trim().ToUpperInvariant() switch
        {
            "NONE" or "SIMPLE" => "simple",
            "FULL" => "full",
            "PARTIAL" => "partial",
            _ => match.Trim().ToLowerInvariant()
        };

    private static string NormalizePostgresMatch(string match)
        => match.Trim().ToLowerInvariant() switch
        {
            "s" => "simple",
            "f" => "full",
            "p" => "partial",
            _ => match.Trim().ToLowerInvariant()
        };

    private sealed record SqliteIndexInfo(string Name, bool Unique, string Origin, bool Partial);

    private sealed record ForeignKeyDeferrability(int Deferrable, int InitiallyDeferred);

    private static async Task<Dictionary<string, ForeignKeyDeferrability>> ReadForeignKeyDeferrabilityCountsAsync(
        DbConnection connection, string provider, IReadOnlyList<string> tables, CancellationToken ct)
    {
        var result = new Dictionary<string, ForeignKeyDeferrability>(StringComparer.OrdinalIgnoreCase);
        if (provider == "sqlite")
        {
            foreach (var table in tables)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = @table;";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@table";
                parameter.Value = table;
                command.Parameters.Add(parameter);
                var sql = Convert.ToString(
                    await command.ExecuteScalarAsync(ct),
                    System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                var deferrable = System.Text.RegularExpressions.Regex.Matches(
                    sql, @"\bDEFERRABLE\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count
                    - System.Text.RegularExpressions.Regex.Matches(
                        sql, @"\bNOT\s+DEFERRABLE\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
                var deferred = System.Text.RegularExpressions.Regex.Matches(
                    sql, @"\bINITIALLY\s+DEFERRED\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
                result[table] = new ForeignKeyDeferrability(Math.Max(0, deferrable), deferred);
            }
            return result;
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT table_row.relname,
                       COUNT(*) FILTER (WHERE constraint_row.condeferrable),
                       COUNT(*) FILTER (WHERE constraint_row.condeferred)
                FROM pg_constraint AS constraint_row
                JOIN pg_class AS table_row ON table_row.oid = constraint_row.conrelid
                JOIN pg_namespace AS table_schema ON table_schema.oid = table_row.relnamespace
                WHERE table_schema.nspname = 'public'
                  AND constraint_row.contype = 'f'
                GROUP BY table_row.relname
                ORDER BY table_row.relname;
                """;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                result[reader.GetString(0)] = new ForeignKeyDeferrability(
                    Convert.ToInt32(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture));
        }
        foreach (var table in tables)
            result.TryAdd(table, new ForeignKeyDeferrability(0, 0));
        return result;
    }

    private static async Task<Dictionary<string, int>> ReadCheckConstraintCountsAsync(
        DbConnection connection, string provider, IReadOnlyList<string> tables, CancellationToken ct)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (provider == "sqlite")
        {
            foreach (var table in tables)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = @table;";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@table";
                parameter.Value = table;
                command.Parameters.Add(parameter);
                var sql = Convert.ToString(
                    await command.ExecuteScalarAsync(ct),
                    System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                var count = System.Text.RegularExpressions.Regex.Matches(
                    sql, @"\bCHECK\s*\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
                result[table] = count;
            }
            return result;
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT table_row.relname, COUNT(*)
                FROM pg_constraint AS constraint_row
                JOIN pg_class AS table_row ON table_row.oid = constraint_row.conrelid
                JOIN pg_namespace AS table_schema ON table_schema.oid = table_row.relnamespace
                WHERE table_schema.nspname = 'public'
                  AND constraint_row.contype = 'c'
                GROUP BY table_row.relname
                ORDER BY table_row.relname;
                """;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                result[reader.GetString(0)] = Convert.ToInt32(
                    reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
        }
        foreach (var table in tables)
            result.TryAdd(table, 0);
        return result;
    }

    private static async Task<Dictionary<string, List<string>>> ReadCheckConstraintSignaturesAsync(
        DbConnection connection, string provider, IReadOnlyList<string> tables,
        List<string> schemaIssues, CancellationToken ct)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (provider == "sqlite")
        {
            foreach (var table in tables)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = @table;";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@table";
                parameter.Value = table;
                command.Parameters.Add(parameter);
                var sql = Convert.ToString(
                    await command.ExecuteScalarAsync(ct),
                    System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                result[table] = ExtractCheckExpressions(sql).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            }
            return result;
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT table_row.relname,
                       pg_get_constraintdef(constraint_row.oid, false),
                       constraint_row.convalidated
                FROM pg_constraint AS constraint_row
                JOIN pg_class AS table_row ON table_row.oid = constraint_row.conrelid
                JOIN pg_namespace AS table_schema ON table_schema.oid = table_row.relnamespace
                WHERE table_schema.nspname = 'public'
                  AND constraint_row.contype = 'c'
                ORDER BY table_row.relname, constraint_row.conname;
                """;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var table = reader.GetString(0);
                if (!reader.GetBoolean(2))
                    schemaIssues.Add($"PostgreSQL CHECK constraint on '{table}' is not validated.");
                if (!result.TryGetValue(table, out var signatures))
                    result[table] = signatures = new List<string>();
                var definition = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var expressions = ExtractCheckExpressions(definition);
                if (expressions.Count == 0)
                    schemaIssues.Add($"PostgreSQL CHECK constraint on '{table}' has an unreadable expression.");
                signatures.AddRange(expressions);
            }
        }

        foreach (var table in tables)
            result.TryAdd(table, new List<string>());
        foreach (var signatures in result.Values)
            signatures.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    internal static string GetBooleanCheckColumn(string expression)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            NormalizeCheckExpression(expression),
            @"^(?<column>[a-z_][a-z0-9_]*)in\(0,1\)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["column"].Value : string.Empty;
    }

    internal static bool IsBooleanDomainCheck(
        string expression, string sourceTypeFamily, string targetTypeFamily)
        => GetBooleanCheckColumn(expression).Length > 0
           && string.Equals(sourceTypeFamily, "integer", StringComparison.OrdinalIgnoreCase)
           && string.Equals(targetTypeFamily, "boolean", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> ExtractCheckExpressions(string sql)
    {
        var result = new List<string>();
        var quote = (char)0;
        var bracketIdentifier = false;
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (bracketIdentifier)
            {
                if (c == ']')
                    bracketIdentifier = false;
                continue;
            }
            if (quote != (char)0)
            {
                if (c == quote)
                {
                    if (i + 1 < sql.Length && sql[i + 1] == quote)
                    {
                        i++;
                        continue;
                    }
                    quote = (char)0;
                }
                continue;
            }
            if (c == '[')
            {
                bracketIdentifier = true;
                continue;
            }
            if (c == (char)39 || c == (char)34 || c == (char)96)
            {
                quote = c;
                continue;
            }
            if (!IsSqlWordAt(sql, i, "CHECK"))
                continue;
            var open = i + "CHECK".Length;
            while (open < sql.Length && char.IsWhiteSpace(sql[open]))
                open++;
            if (open >= sql.Length || sql[open] != '(')
                continue;
            var close = FindSqlMatchingParenthesis(sql, open);
            if (close <= open)
                continue;
            result.Add(NormalizeCheckExpression(sql[(open + 1)..close]));
            i = close;
        }
        return result;
    }

    private static bool IsSqlWordAt(string sql, int index, string word)
    {
        if (index < 0 || index + word.Length > sql.Length
            || !sql.AsSpan(index, word.Length).Equals(word.AsSpan(), StringComparison.OrdinalIgnoreCase))
            return false;
        var beforeIsWord = index > 0 && (char.IsLetterOrDigit(sql[index - 1]) || sql[index - 1] == '_');
        var after = index + word.Length;
        var afterIsWord = after < sql.Length && (char.IsLetterOrDigit(sql[after]) || sql[after] == '_');
        return !beforeIsWord && !afterIsWord;
    }

    private static int FindSqlMatchingParenthesis(string sql, int openIndex)
    {
        var depth = 0;
        var quote = (char)0;
        var bracketIdentifier = false;
        for (var i = openIndex; i < sql.Length; i++)
        {
            var c = sql[i];
            if (bracketIdentifier)
            {
                if (c == ']')
                    bracketIdentifier = false;
                continue;
            }
            if (quote != (char)0)
            {
                if (c == quote)
                {
                    if (i + 1 < sql.Length && sql[i + 1] == quote)
                    {
                        i++;
                        continue;
                    }
                    quote = (char)0;
                }
                continue;
            }
            if (c == '[')
            {
                bracketIdentifier = true;
                continue;
            }
            if (c == (char)39 || c == (char)34 || c == (char)96)
            {
                quote = c;
                continue;
            }
            if (c == '(')
                depth++;
            else if (c == ')' && --depth == 0)
                return i;
        }
        return -1;
    }

    private static string NormalizeCheckExpression(string expression)
    {
        var value = expression.Trim();
        while (value.Length >= 2 && value[0] == '(' && FindSqlMatchingParenthesis(value, 0) == value.Length - 1)
            value = value[1..^1].Trim();

        var builder = new System.Text.StringBuilder(value.Length);
        var quote = (char)0;
        var bracketIdentifier = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (bracketIdentifier)
            {
                builder.Append(c);
                if (c == ']')
                    bracketIdentifier = false;
                continue;
            }
            if (quote != (char)0)
            {
                builder.Append(c);
                if (c == quote)
                {
                    if (i + 1 < value.Length && value[i + 1] == quote)
                    {
                        builder.Append(value[++i]);
                        continue;
                    }
                    quote = (char)0;
                }
                continue;
            }
            if (c == '[')
            {
                bracketIdentifier = true;
                builder.Append(c);
                continue;
            }
            if (c == (char)39 || c == (char)34 || c == (char)96)
            {
                quote = c;
                builder.Append(c);
                continue;
            }
            if (!char.IsWhiteSpace(c))
                builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }

    private static async Task<List<string>> ReadTriggerSignaturesAsync(
        DbConnection connection, string provider, IReadOnlyList<string> tables,
        List<string> schemaIssues, CancellationToken ct)
    {
        var result = new List<string>();
        if (provider == "sqlite")
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT tbl_name, sql FROM sqlite_master WHERE type = 'trigger' AND sql IS NOT NULL ORDER BY tbl_name, name;";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var table = reader.GetString(0);
                if (!tables.Contains(table, StringComparer.OrdinalIgnoreCase))
                    continue;
                var sql = reader.GetString(1);
                var timing = System.Text.RegularExpressions.Regex.Match(
                    sql, @"\b(BEFORE|AFTER|INSTEAD\s+OF)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var action = System.Text.RegularExpressions.Regex.Match(
                    sql, @"\b(INSERT|UPDATE|DELETE)\b(?:\s+OF\s+[^;]+?)?\s+ON\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!timing.Success || !action.Success)
                {
                    schemaIssues.Add($"SQLite trigger on '{table}' has an unsupported or unreadable definition.");
                    continue;
                }
                var timingValue = System.Text.RegularExpressions.Regex.Replace(timing.Value, @"\s+", " ").ToLowerInvariant();
                result.AddRange(BuildTriggerShapeSignatures(
                    table, timingValue, "row", action.Groups[1].Value));
            }
            return result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT table_row.relname,
                       CASE
                           WHEN (trigger_row.tgtype & 64) <> 0 THEN 'instead of'
                           WHEN (trigger_row.tgtype & 2) <> 0 THEN 'before'
                           ELSE 'after'
                       END,
                       (trigger_row.tgtype & 1) <> 0,
                       concat_ws(',',
                           CASE WHEN (trigger_row.tgtype & 4) <> 0 THEN 'insert' END,
                           CASE WHEN (trigger_row.tgtype & 16) <> 0 THEN 'update' END,
                           CASE WHEN (trigger_row.tgtype & 8) <> 0 THEN 'delete' END,
                           CASE WHEN (trigger_row.tgtype & 32) <> 0 THEN 'truncate' END),
                       trigger_row.tgenabled
                FROM pg_trigger AS trigger_row
                JOIN pg_class AS table_row ON table_row.oid = trigger_row.tgrelid
                JOIN pg_namespace AS table_schema ON table_schema.oid = table_row.relnamespace
                WHERE table_schema.nspname = 'public'
                  AND NOT trigger_row.tgisinternal
                ORDER BY table_row.relname, trigger_row.tgname;
                """;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var table = reader.GetString(0);
                var rowLevel = reader.GetBoolean(2);
                var enabled = Convert.ToString(
                    reader.GetValue(4), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                if (enabled is not ("O" or "A"))
                    schemaIssues.Add($"PostgreSQL trigger on '{table}' is not enabled for normal sessions.");
                result.AddRange(BuildTriggerShapeSignatures(
                    table, reader.GetString(1), rowLevel ? "row" : "statement", reader.GetString(3)));
            }
        }
        return result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static async Task<List<string>> ReadIndexSignaturesAsync(
        DbConnection connection, string provider, IReadOnlyList<string> tables,
        List<string> schemaIssues, CancellationToken ct)
    {
        var result = new List<string>();
        if (provider == "sqlite")
        {
            foreach (var table in tables)
            {
                var escapedTable = table.Replace("\"", "\"\"");
                var indexes = new List<SqliteIndexInfo>();
                await using (var list = connection.CreateCommand())
                {
                    list.CommandText = $"PRAGMA index_list(\"{escapedTable}\");";
                    await using var reader = await list.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                    {
                        indexes.Add(new SqliteIndexInfo(
                            reader.GetString(1),
                            Convert.ToInt32(reader.GetValue(2)) != 0,
                            reader.IsDBNull(3) ? "c" : reader.GetString(3),
                            reader.FieldCount > 4 && Convert.ToInt32(reader.GetValue(4)) != 0));
                    }
                }

                foreach (var index in indexes.Where(x => !string.Equals(x.Origin, "pk", StringComparison.OrdinalIgnoreCase)))
                {
                    string? definition = null;
                    await using (var sql = connection.CreateCommand())
                    {
                        sql.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = @name;";
                        var parameter = sql.CreateParameter();
                        parameter.ParameterName = "@name";
                        parameter.Value = index.Name;
                        sql.Parameters.Add(parameter);
                        definition = Convert.ToString(await sql.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
                    }

                    var parsed = ParseSqliteIndexDefinition(definition);
                    var terms = new List<string>();
                    var escapedIndex = index.Name.Replace("\"", "\"\"");
                    await using (var info = connection.CreateCommand())
                    {
                        info.CommandText = $"PRAGMA index_xinfo(\"{escapedIndex}\");";
                        await using var reader = await info.ExecuteReaderAsync(ct);
                        while (await reader.ReadAsync(ct))
                        {
                            if (reader.FieldCount > 5 && Convert.ToInt32(reader.GetValue(5)) == 0)
                                continue;
                            var sequence = Convert.ToInt32(reader.GetValue(0));
                            var name = reader.IsDBNull(2) ? null : reader.GetString(2);
                            var term = sequence < parsed.Terms.Length
                                ? parsed.Terms[sequence]
                                : name ?? "<expression>";
                            if (sequence >= parsed.Terms.Length && name is null)
                                schemaIssues.Add($"SQLite index '{index.Name}' on '{table}' has an expression term that could not be read from its SQL definition.");
                            if (Convert.ToInt32(reader.GetValue(3)) != 0
                                && !term.EndsWith(" desc", StringComparison.OrdinalIgnoreCase))
                                term += " DESC";
                            var collation = reader.IsDBNull(4) ? string.Empty : reader.GetString(4);
                            if (!string.IsNullOrWhiteSpace(collation)
                                && !string.Equals(collation, "BINARY", StringComparison.OrdinalIgnoreCase)
                                && !term.Contains("collate", StringComparison.OrdinalIgnoreCase))
                                term += " COLLATE " + collation;
                            terms.Add(NormalizeIndexTerm(term));
                        }
                    }

                    var predicate = index.Partial ? NormalizeIndexPredicate(parsed.Predicate) : string.Empty;
                    if (index.Partial && predicate.Length == 0)
                        schemaIssues.Add($"SQLite partial index '{index.Name}' on '{table}' has no readable predicate.");
                    result.Add(BuildIndexSignature(table, index.Unique, "btree", terms, predicate));
                }
            }

            return result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT table_row.relname,
                       index_row.indisunique,
                       index_row.indnullsnotdistinct,
                       index_row.indisvalid,
                       index_row.indisready,
                       index_row.indnatts,
                       index_row.indnkeyatts,
                       access_method.amname,
                       COALESCE(pg_get_expr(index_row.indpred, index_row.indrelid), ''),
                       (
                           SELECT array_agg(pg_get_indexdef(index_row.indexrelid, key_row.ordinality::int, true)
                                            ORDER BY key_row.ordinality)
                           FROM generate_series(1, index_row.indnkeyatts) AS key_row(ordinality)
                       ),
                       (
                           SELECT array_agg((index_row.indoption[key_row.ordinality - 1] & 1) <> 0
                                            ORDER BY key_row.ordinality)
                           FROM generate_series(1, index_row.indnkeyatts) AS key_row(ordinality)
                       )
                FROM pg_index AS index_row
                JOIN pg_class AS table_row
                  ON table_row.oid = index_row.indrelid
                JOIN pg_namespace AS table_schema
                  ON table_schema.oid = table_row.relnamespace
                JOIN pg_class AS index_table
                  ON index_table.oid = index_row.indexrelid
                JOIN pg_am AS access_method
                  ON access_method.oid = index_table.relam
                WHERE table_schema.nspname = 'public'
                  AND NOT index_row.indisprimary
                ORDER BY table_row.relname, index_row.indexrelid;
                """;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var table = reader.GetString(0);
                if (reader.GetBoolean(2))
                    schemaIssues.Add($"PostgreSQL index on '{table}' uses NULLS NOT DISTINCT, which has no equivalent in the current SQLite schema contract.");
                var valid = reader.GetBoolean(3);
                var ready = reader.GetBoolean(4);
                if (!valid || !ready)
                    schemaIssues.Add($"PostgreSQL has an invalid or not-ready index on '{table}'.");
                var totalAttributes = Convert.ToInt32(reader.GetValue(5), System.Globalization.CultureInfo.InvariantCulture);
                var keyAttributes = Convert.ToInt32(reader.GetValue(6), System.Globalization.CultureInfo.InvariantCulture);
                var rawTerms = reader.GetFieldValue<string[]>(9);
                var descendingTerms = reader.GetFieldValue<bool[]>(10);
                var terms = rawTerms.Select((term, index) =>
                {
                    var withoutSort = System.Text.RegularExpressions.Regex.Replace(
                        term,
                        @"\s+(?:ASC|DESC)(?:\s+NULLS\s+(?:FIRST|LAST))?$",
                        string.Empty,
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    return NormalizeIndexTerm(withoutSort + (descendingTerms[index] ? " DESC" : string.Empty));
                }).ToList();
                if (totalAttributes != keyAttributes)
                    schemaIssues.Add($"PostgreSQL index on '{table}' uses INCLUDE columns that are not represented by SQLite indexes.");
                var predicate = NormalizeIndexPredicate(reader.GetString(8));
                result.Add(BuildIndexSignature(
                    table, reader.GetBoolean(1), reader.GetString(7), terms, predicate));
            }
        }

        return result.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static (string[] Terms, string Predicate) ParseSqliteIndexDefinition(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return (Array.Empty<string>(), string.Empty);

        var on = System.Text.RegularExpressions.Regex.Match(sql, @"\bON\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!on.Success)
            return (Array.Empty<string>(), string.Empty);
        var open = sql.IndexOf('(', on.Index + on.Length);
        if (open < 0)
            return (Array.Empty<string>(), string.Empty);

        var terms = new List<string>();
        var start = open + 1;
        var depth = 0;
        char quote = (char)0;
        var close = -1;
        for (var i = open + 1; i < sql.Length; i++)
        {
            var current = sql[i];
            if (quote != (char)0)
            {
                if (current == quote)
                {
                    if (i + 1 < sql.Length && sql[i + 1] == quote && quote != ']')
                    {
                        i++;
                        continue;
                    }
                    quote = (char)0;
                }
                continue;
            }

            if (current == '\'' || current == '"' || current == (char)96)
            {
                quote = current;
                continue;
            }
            if (current == '[')
            {
                quote = ']';
                continue;
            }
            if (current == '(')
            {
                depth++;
                continue;
            }
            if (current == ')')
            {
                if (depth == 0)
                {
                    terms.Add(sql[start..i].Trim());
                    close = i;
                    break;
                }
                depth--;
                continue;
            }
            if (current == ',' && depth == 0)
            {
                terms.Add(sql[start..i].Trim());
                start = i + 1;
            }
        }

        if (close < 0)
            return (Array.Empty<string>(), string.Empty);
        var tail = sql[(close + 1)..].Trim();
        var where = System.Text.RegularExpressions.Regex.Match(
            tail, @"^\s*WHERE\b([\s\S]*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return (terms.Where(x => x.Length > 0).ToArray(), where.Success ? where.Groups[1].Value.Trim() : string.Empty);
    }

    private static string BuildIndexSignature(
        string table, bool unique, string method, IEnumerable<string> terms, string predicate)
        => string.Join("|",
            table.ToLowerInvariant(),
            unique ? "unique" : "nonunique",
            method.Trim().ToLowerInvariant(),
            string.Join(",", terms),
            predicate.Length > 0 ? "partial:" + predicate : "full");

    internal static string NormalizeIndexTerm(string value)
    {
        var normalized = NormalizeIndexSqlTokens(value);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"('(?:''|[^'])*')::(?:character varying|varchar|text|uuid)\b",
            "$1",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"\btrim\s*\(\s*both\s+from\s+",
            "trim(",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var parts = System.Text.RegularExpressions.Regex.Split(
            normalized, "('(?:''|[^'])*')");
        for (var i = 0; i < parts.Length; i += 2)
            parts[i] = System.Text.RegularExpressions.Regex.Replace(parts[i], @"\s+", string.Empty);
        return string.Concat(parts);
    }

    internal static string NormalizeIndexPredicate(string value)
    {
        var arrayExpressions = System.Text.RegularExpressions.Regex.Replace(
            value,
            @"\bARRAY\s*\[([^\]]*)\]",
            "ARRAY$1",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var normalized = NormalizeIndexSqlTokens(arrayExpressions);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"\btrim\s*\(\s*both\s+from\s+",
            "trim(",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"(?<column>[a-z_][a-z0-9_]*)\s*=\s*any\s*\(\s*array\s*(?<values>'(?:''|[^'])*'(?:\s*::(?:text|varchar|character varying))?(?:\s*,\s*'(?:''|[^'])*'(?:\s*::(?:text|varchar|character varying))?)*)\s*\)",
            "${1} in (${2})",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"\b(is_deleted|is_active|is_postable|is_default|is_system|is_archived|is_recoverable|is_compound|enabled)\s+in\s*\(\s*'0'(?:\s*::(?:text|varchar|character varying))?\s*,\s*'false'(?:\s*::(?:text|varchar|character varying))?\s*\)",
            "$1=false",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"\(?\s*([+-]?\d+(?:\.\d+)?)\s*\)?\s*::(?:numeric|integer|bigint|real|double precision)\b",
            "$1",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"('(?:''|[^'])*')\s*::(?:character varying|varchar|text|boolean|uuid|numeric|integer|bigint|real|double precision)\b",
            "$1",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"\b(is_deleted|is_active|is_postable|is_default|is_system|is_archived|is_recoverable|is_compound|enabled)::text\b",
            "$1",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized,
            @"\b(is_deleted|is_active|is_postable|is_default|is_system|is_archived|is_recoverable|is_compound|enabled)\s+in\s*\(\s*'0'\s*,\s*'false'\s*\)",
            "$1=false",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        var parts = System.Text.RegularExpressions.Regex.Split(normalized, "('(?:''|[^'])*')");
        for (var i = 0; i < parts.Length; i += 2)
        {
            parts[i] = System.Text.RegularExpressions.Regex.Replace(
                parts[i],
                @"\b(is_[a-z0-9_]+|has_[a-z0-9_]+|enabled)\s*=\s*(?:0|false)\b",
                "$1=false");
            parts[i] = System.Text.RegularExpressions.Regex.Replace(
                parts[i],
                @"\b(is_[a-z0-9_]+|has_[a-z0-9_]+|enabled)\s*=\s*(?:1|true)\b",
                "$1=true");
            parts[i] = System.Text.RegularExpressions.Regex.Replace(
                parts[i],
                @"\b(is_[a-z0-9_]+|has_[a-z0-9_]+|enabled)\b(?!\s*(?::|=|<>|!=|<|>|is\b))",
                "$1=true");
            parts[i] = System.Text.RegularExpressions.Regex.Replace(
                parts[i],
                @"('(?:''|[^'])*')\s*::(?:character varying|varchar|text|boolean|uuid|numeric|integer|bigint|real|double precision)\b",
                "$1",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            parts[i] = System.Text.RegularExpressions.Regex.Replace(
                parts[i],
                @"\b(is_deleted|is_active|is_postable|is_default|is_system|is_archived|is_recoverable|is_compound|enabled)::text\b",
                "$1",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        var unwrapped = RemoveRedundantPredicateParentheses(string.Concat(parts));
        return System.Text.RegularExpressions.Regex.Replace(unwrapped, @"\s+", string.Empty);
    }

    private static string RemoveRedundantPredicateParentheses(string value)
    {
        var normalized = value;
        var changed = true;
        while (changed)
        {
            changed = false;
            for (var open = 0; open < normalized.Length; open++)
            {
                if (normalized[open] != '(')
                    continue;

                var close = FindMatchingParenthesis(normalized, open);
                if (close <= open)
                    continue;

                var inner = normalized[(open + 1)..close];
                var prefixEnd = open - 1;
                while (prefixEnd >= 0 && char.IsWhiteSpace(normalized[prefixEnd]))
                    prefixEnd--;
                var suffixStart = close + 1;
                while (suffixStart < normalized.Length && char.IsWhiteSpace(normalized[suffixStart]))
                    suffixStart++;

                var wrapsWholeExpression = prefixEnd < 0 && suffixStart >= normalized.Length;
                var prefixToken = ReadTrailingSqlToken(normalized, prefixEnd);
                var isFunctionCall = prefixToken.Length > 0 &&
                    !prefixToken.Equals("and", StringComparison.OrdinalIgnoreCase) &&
                    !prefixToken.Equals("or", StringComparison.OrdinalIgnoreCase) &&
                    !prefixToken.Equals("not", StringComparison.OrdinalIgnoreCase) &&
                    !prefixToken.Equals("in", StringComparison.OrdinalIgnoreCase) &&
                    !prefixToken.Equals("is", StringComparison.OrdinalIgnoreCase) &&
                    !prefixToken.Equals("where", StringComparison.OrdinalIgnoreCase) &&
                    !prefixToken.Equals("any", StringComparison.OrdinalIgnoreCase) &&
                    !prefixToken.Equals("all", StringComparison.OrdinalIgnoreCase) &&
                    !prefixToken.Equals("exists", StringComparison.OrdinalIgnoreCase);

                var containsLogicalOperator =
                    System.Text.RegularExpressions.Regex.IsMatch(
                        inner, @"\b(?:and|or)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var containsAtomicPredicate =
                    System.Text.RegularExpressions.Regex.IsMatch(
                        inner,
                        @"(?:=|<>|!=|<=|>=|<|>|\bis\s+(?:not\s+)?null\b|\bis\s+(?:not\s+)?(?:true|false)\b|\b(?:like|between|in)\b)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                if (!wrapsWholeExpression &&
                    (isFunctionCall || containsLogicalOperator || !containsAtomicPredicate))
                    continue;

                normalized = normalized[..open] + inner + normalized[(close + 1)..];
                changed = true;
                break;
            }
        }

        return normalized;
    }

    private static int FindMatchingParenthesis(string value, int open)
    {
        var depth = 0;
        var inString = false;
        for (var index = open; index < value.Length; index++)
        {
            var current = value[index];
            if (current == '\'')
            {
                if (inString && index + 1 < value.Length && value[index + 1] == '\'')
                {
                    index++;
                    continue;
                }
                inString = !inString;
                continue;
            }

            if (inString)
                continue;
            if (current == '(')
                depth++;
            else if (current == ')' && --depth == 0)
                return index;
        }

        return -1;
    }

    private static string ReadTrailingSqlToken(string value, int end)
    {
        if (end < 0)
            return string.Empty;

        var start = end;
        while (start >= 0 &&
               (char.IsLetterOrDigit(value[start]) || value[start] == '_'))
            start--;
        return value[(start + 1)..(end + 1)];
    }

    private static string NormalizeIndexSqlTokens(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var current = value[i];
            if (current == '\'')
            {
                builder.Append(current);
                while (++i < value.Length)
                {
                    builder.Append(value[i]);
                    if (value[i] == '\'')
                    {
                        if (i + 1 < value.Length && value[i + 1] == '\'')
                        {
                            builder.Append(value[++i]);
                            continue;
                        }
                        break;
                    }
                }
                continue;
            }

            if (current == '"' || current == (char)96 || current == '[')
            {
                var closing = current == '[' ? ']' : current;
                while (++i < value.Length)
                {
                    if (value[i] == closing)
                    {
                        if (i + 1 < value.Length && value[i + 1] == closing)
                        {
                            builder.Append(char.ToLowerInvariant(value[++i]));
                            continue;
                        }
                        break;
                    }
                    builder.Append(char.ToLowerInvariant(value[i]));
                }
                continue;
            }

            builder.Append(char.ToLowerInvariant(current));
        }
        return builder.ToString().Trim();
    }

    internal static string NormalizeDefaultExpressionForComparison(
        string value, string typeFamily, string otherTypeFamily)
    {
        var left = typeFamily?.Trim().ToLowerInvariant() ?? string.Empty;
        var right = otherTypeFamily?.Trim().ToLowerInvariant() ?? string.Empty;
        var comparisonType = (left, right) is ("integer", "boolean") or ("boolean", "integer")
            ? "boolean"
            : left;
        return NormalizeDefaultExpression(value, comparisonType);
    }

    internal static IReadOnlyList<string> BuildTriggerShapeSignatures(
        string table, string timing, string rowLevel, string events)
    {
        var normalizedTable = table.Trim().ToLowerInvariant();
        var normalizedTiming = System.Text.RegularExpressions.Regex.Replace(
            timing.Trim(), @"\s+", " ").ToLowerInvariant();
        var normalizedRowLevel = rowLevel.Trim().ToLowerInvariant();
        return events.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => value.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .Select(value => string.Join("|", normalizedTable, normalizedTiming, normalizedRowLevel, value))
            .ToArray();
    }

    private static string NormalizeDefaultExpression(string value, string typeFamily)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var normalized = NormalizeIndexSqlTokens(value).Trim();
        while (normalized.Length >= 2 && normalized[0] == '(' && normalized[^1] == ')')
            normalized = normalized[1..^1].Trim();

        normalized = System.Text.RegularExpressions.Regex.Replace(
            normalized, @"::(?:character varying|varchar|text|boolean|integer|bigint|numeric|real|double precision)\b", string.Empty);
        if (typeFamily.Equals("boolean", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized switch
            {
                "0" or "0.0" => "false",
                "1" or "1.0" => "true",
                _ => normalized
            };
        }
        if (normalized is "current_timestamp" or "now()" or "datetime('now')")
            return "current_timestamp";
        if (normalized.StartsWith("nextval(", StringComparison.OrdinalIgnoreCase))
            return System.Text.RegularExpressions.Regex.Replace(normalized, @"\s+", string.Empty);
        return System.Text.RegularExpressions.Regex.Replace(normalized, @"\s+", string.Empty);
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
