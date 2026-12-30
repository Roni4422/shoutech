using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>
/// Reads provider-specific migration bundles while preserving migration IDs
/// and checksums produced by both LF and CRLF working trees.
/// </summary>
public static class MigrationBundleReader
{
    public sealed record Migration(
        string Id,
        string Path,
        string Sql,
        string Hash,
        string AlternateHash,
        string RawHash)
    {
        /// <summary>
        /// Checksums of earlier shipped variants of this migration. A database
        /// that applied an earlier variant records that variant's checksum;
        /// accepting it here keeps such databases startable while the SQL
        /// segment itself stays immutable.
        /// </summary>
        public IReadOnlyList<string> HistoricalHashes { get; init; } = Array.Empty<string>();

        public bool MatchesHash(string candidate)
        {
            var value = candidate.Trim();
            return AcceptedHashes.Any(hash =>
                string.Equals(hash, value, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Every checksum a database may legitimately have recorded
        /// for this migration, in marker order without duplicates.</summary>
        public IReadOnlyList<string> AcceptedHashes =>
            new[] { Hash, AlternateHash, RawHash }
                .Concat(HistoricalHashes)
                .Select(hash => hash.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        /// <summary>Checksum of the exact SQL segment shipped in the bundle.</summary>
        public string ContentHash => ComputeHash(Sql);
    }

    // Marker hashes: the last hash is the segment content checksum. Two hashes
    // are the legacy form (one accepted checksum + content). Four or more are
    // the current form: Windows, Linux and raw checksums of the canonical
    // segment, then any historical variant checksums, then the content hash.
    // Bundle cache: Load+ValidateManifest used to re-read, re-hash
    // (SHA-256 per segment, ~351) and re-parse the 128 KB checksum
    // manifest on EVERY company open / login / main-window entry.
    // The shipped bundle cannot change inside a process (packed
    // installs are immutable; loose dev files are stamp-checked by
    // name+length+mtime), so verify once per stamp and reuse.
    private static readonly ConcurrentDictionary<string, IReadOnlyList<Migration>>
        BundleCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte>
        ValidatedCache = new(StringComparer.OrdinalIgnoreCase);

    private static string BundleStamp(string directory, string provider)
    {
        if (ProtPack.IsPresent)
            return "pack|" + provider;
        try
        {
            var parts = Directory.GetFiles(directory, "*.sql")
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .Select(f => { var i = new FileInfo(f); return $"{i.Name}:{i.Length}:{i.LastWriteTimeUtc.Ticks}"; });
            var manifest = new FileInfo(Path.Combine(directory, "..", "checksums.json"));
            return string.Join(";", parts) + $"|manifest:{manifest.Length}:{manifest.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable bundle: no cache, let Load fail closed as before.
            return Guid.NewGuid().ToString("N");
        }
    }

    private static readonly Regex BundleMarker = new(
        @"^-- @shoutech-migration (?<id>[A-Za-z0-9_.-]+) (?<hashes>[A-Fa-f0-9]{64}(?: [A-Fa-f0-9]{64})+)[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyList<Migration> Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var provider = Path.GetFileName(directory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var key = Path.GetFullPath(directory) + "|" + BundleStamp(directory, provider);
        return BundleCache.GetOrAdd(key, _ => LoadUncached(directory));
    }

    private static IReadOnlyList<Migration> LoadUncached(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        // Customer installations carry the bundle encrypted in the
        // resource pack: the directory may not exist at all, and a
        // planted loose .sql file must never override the packed,
        // authenticated bundle. The provider is the folder name.
        var provider = Path.GetFileName(directory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var packed = ProtPack.List($"dba/mig/{provider}", ".sql")
            .Where(p => p.Count(c => c == '/') == 3)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var sources = new List<(string Path, byte[] Bytes)>();
        if (packed.Length > 0)
        {
            foreach (var entry in packed)
            {
                if (!ProtPack.TryRead(entry, out var packedBytes))
                    throw new InvalidDataException($"Migration bundle entry is missing from the resource pack: {entry}");
                sources.Add((Path.Combine(directory, Path.GetFileName(entry)), packedBytes));
            }
        }
        else
        {
            if (!Directory.Exists(directory))
                throw new DirectoryNotFoundException($"Migration directory not found: {directory}");
            foreach (var file in Directory.GetFiles(directory, "*.sql", SearchOption.TopDirectoryOnly)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                sources.Add((file, File.ReadAllBytes(file)));
        }

        var migrations = new List<Migration>();
        foreach (var (path, bytes) in sources)
        {
            var content = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            var markers = BundleMarker.Matches(content);

            if (markers.Count == 0)
            {
                if (content.Contains("-- @shoutech-migration", StringComparison.Ordinal))
                    throw new InvalidDataException($"Malformed migration marker in {path}.");

                var hashes = ComputeLegacyHashes(bytes, content);
                migrations.Add(new Migration(
                    Path.GetFileName(path), path, content,
                    hashes.Windows, hashes.Linux, hashes.Raw));
                continue;
            }

            var matches = markers;
            if (!string.IsNullOrWhiteSpace(content[..matches[0].Index]))
                throw new InvalidDataException($"Unexpected content before the first migration marker in {path}.");

            var sawLegacyFormat = false;
            var sawCurrentFormat = false;
            for (var index = 0; index < matches.Count; index++)
            {
                var marker = matches[index];
                var start = marker.Index + marker.Length;
                if (start < content.Length && content[start] == '\r')
                    start++;
                if (start < content.Length && content[start] == '\n')
                    start++;

                var end = index + 1 < matches.Count ? matches[index + 1].Index : content.Length;
                if (end < start)
                    throw new InvalidDataException($"Invalid migration segment boundaries in {path}.");

                var sql = content[start..end];
                var hashes = marker.Groups["hashes"].Value
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(hash => hash.ToUpperInvariant())
                    .ToArray();
                if (hashes.Length == 3)
                    throw new InvalidDataException(
                        $"Malformed migration marker in {path}: {marker.Groups["id"].Value}.");

                var expectedContentHash = hashes[^1];
                var actualContentHash = ComputeHash(sql);
                if (!string.Equals(actualContentHash, expectedContentHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        $"Migration bundle checksum mismatch: {marker.Groups["id"].Value} in {path}.");

                if (hashes.Length >= 4)
                {
                    sawCurrentFormat = true;
                    migrations.Add(new Migration(
                        marker.Groups["id"].Value,
                        path,
                        sql,
                        hashes[0],
                        hashes[1],
                        hashes[2])
                    {
                        HistoricalHashes = hashes[3..^1]
                    });
                }
                else
                {
                    sawLegacyFormat = true;
                    migrations.Add(new Migration(
                        marker.Groups["id"].Value, path, sql,
                        hashes[0], hashes[0], hashes[0]));
                }
            }

            if (sawLegacyFormat && sawCurrentFormat)
                throw new InvalidDataException($"Mixed migration bundle formats in {path}.");
        }

        var duplicates = migrations
            .GroupBy(migration => migration.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (duplicates.Length > 0)
            throw new InvalidDataException(
                "Duplicate migration IDs were discovered (IDs are case-insensitive): " +
                string.Join(", ", duplicates));

        return migrations
            .OrderBy(migration => migration.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static Migration FindHistory(IReadOnlyList<Migration> migrations)
    {
        var history = migrations.FirstOrDefault(migration =>
            string.Equals(migration.Id, "000_history.sql", StringComparison.OrdinalIgnoreCase));
        return history ?? throw new FileNotFoundException(
            "Required DBA migration-history bootstrap is missing.");
    }

    /// <summary>
    /// Verifies the shipped bundle against dba/mig/checksums.json. The
    /// manifest is part of the customer package: a missing, extra, renamed,
    /// or re-checksummed migration fails closed before the database opens.
    /// </summary>
    public static void ValidateManifest(
        string directory,
        string provider,
        IReadOnlyList<Migration> migrations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(migrations);

        var cacheKey = Path.GetFullPath(directory) + "|" + provider
            + "|" + BundleStamp(directory, provider)
            + "|" + migrations.Count;
        if (ValidatedCache.ContainsKey(cacheKey))
            return;

        var manifestPath = Path.GetFullPath(Path.Combine(directory, "..", "checksums.json"));
        // Packed manifest (customer install) or loose file (dev);
        // when a pack is present a planted loose manifest is ignored.
        var manifestJson = ProtPack.ReadText("dba/mig/checksums.json", manifestPath);
        if (manifestJson == null)
            throw new InvalidDataException(
                $"Migration checksum manifest is missing: {manifestPath}. " +
                "Reinstall or restore the complete ShouTech package; migrations were not applied.");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(manifestJson);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"Migration checksum manifest is invalid: {manifestPath}.", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(provider, out var providerElement) ||
                providerElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(
                    $"Migration checksum manifest has no '{provider}' section: {manifestPath}.");

            var recorded = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in providerElement.EnumerateObject())
            {
                if (!recorded.TryAdd(property.Name, property.Value))
                    throw new InvalidDataException(
                        $"Migration checksum manifest contains duplicate ID '{property.Name}' for {provider}.");
            }

            var shipped = migrations.ToDictionary(
                migration => migration.Id, StringComparer.OrdinalIgnoreCase);
            var missing = shipped.Keys.Except(recorded.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
            var extra = recorded.Keys.Except(shipped.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
            if (missing.Length > 0 || extra.Length > 0)
                throw new InvalidDataException(
                    "Migration checksum manifest does not match the shipped bundle. " +
                    $"Missing from manifest: {JoinOrNone(missing)}; " +
                    $"missing from bundle: {JoinOrNone(extra)}. Migrations were not applied.");

            foreach (var migration in migrations)
            {
                var entry = recorded[migration.Id];
                if (entry.ValueKind != JsonValueKind.Object ||
                    !entry.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String ||
                    !string.Equals(idElement.GetString(), migration.Id, StringComparison.Ordinal) ||
                    !entry.TryGetProperty("content", out var contentElement) ||
                    contentElement.ValueKind != JsonValueKind.String ||
                    !string.Equals(contentElement.GetString(), migration.ContentHash,
                        StringComparison.OrdinalIgnoreCase) ||
                    !entry.TryGetProperty("accepted", out var acceptedElement) ||
                    acceptedElement.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException(
                        $"Migration checksum manifest entry is invalid or changed: {migration.Id}.");

                var accepted = acceptedElement.EnumerateArray()
                    .Select(element => element.ValueKind == JsonValueKind.String
                        ? element.GetString()?.Trim().ToUpperInvariant() ?? string.Empty
                        : string.Empty)
                    .ToArray();
                if (accepted.Length == 0 || accepted.Any(string.IsNullOrWhiteSpace) ||
                    accepted.Distinct(StringComparer.OrdinalIgnoreCase).Count() != accepted.Length ||
                    !accepted.OrderBy(hash => hash, StringComparer.OrdinalIgnoreCase)
                        .SequenceEqual(
                            migration.AcceptedHashes.OrderBy(
                                hash => hash, StringComparer.OrdinalIgnoreCase),
                            StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        $"Migration accepted-checksum set changed in the manifest: {migration.Id}. " +
                        "Applied migrations are immutable; migrations were not applied.");
            }
        }

        MarkValidated(cacheKey);
    }

    private static void MarkValidated(string cacheKey) => ValidatedCache[cacheKey] = 1;

    /// <summary>Applied IDs that this build does not ship. A database from a
    /// newer or foreign build must never be opened as if it were current.</summary>
    public static IReadOnlyList<string> UnknownAppliedIds(
        IReadOnlyList<Migration> migrations,
        IEnumerable<string> appliedIds)
    {
        ArgumentNullException.ThrowIfNull(migrations);
        ArgumentNullException.ThrowIfNull(appliedIds);
        var shipped = migrations.Select(migration => migration.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return appliedIds
            .Select(id => id?.Trim() ?? string.Empty)
            .Where(id => id.Length == 0 || !shipped.Contains(id))
            .Select(id => id.Length == 0 ? "<empty>" : id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string JoinOrNone(IReadOnlyList<string> values) =>
        values.Count == 0 ? "none" : string.Join(", ", values);

    public static string ComputeHash(string content)
    {
        var normalized = NormalizeLineEndings(content);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static (string Windows, string Linux, string Raw) ComputeLegacyHashes(
        byte[] rawBytes, string content)
    {
        var hasUtf8Bom = rawBytes.Length >= 3
            && rawBytes[0] == 0xEF
            && rawBytes[1] == 0xBB
            && rawBytes[2] == 0xBF;
        var normalizedLf = NormalizeLineEndings(content);
        var linuxBytes = Encoding.UTF8.GetBytes(normalizedLf);
        var windowsBytes = Encoding.UTF8.GetBytes(normalizedLf.Replace("\n", "\r\n", StringComparison.Ordinal));

        if (hasUtf8Bom)
        {
            var bom = new byte[] { 0xEF, 0xBB, 0xBF };
            linuxBytes = bom.Concat(linuxBytes).ToArray();
            windowsBytes = bom.Concat(windowsBytes).ToArray();
        }

        return (
            Convert.ToHexString(SHA256.HashData(windowsBytes)),
            Convert.ToHexString(SHA256.HashData(linuxBytes)),
            Convert.ToHexString(SHA256.HashData(rawBytes)));
    }

    private static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
}

/// <summary>
/// Cross-process migration lock. PostgreSQL uses a session advisory lock;
/// a file-backed SQLite company database uses an exclusive lock file beside
/// the database, so the desktop app and the administrative migrator cannot
/// upgrade the same company at once. The lock is fail-fast: the second
/// process is told to wait for the first instead of racing the ledger.
/// </summary>
public sealed class MigrationLock : IAsyncDisposable
{
    private const int PostgresLockKey1 = 1937017843;
    private const int PostgresLockKey2 = 158;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> MemoryLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly DbConnection? _connection;
    private readonly FileStream? _fileLock;
    private readonly string? _lockPath;
    private readonly SemaphoreSlim? _memoryLock;
    private bool _disposed;

    private MigrationLock(
        DbConnection? connection = null,
        FileStream? fileLock = null,
        SemaphoreSlim? memoryLock = null,
        string? lockPath = null)
    {
        _connection = connection;
        _fileLock = fileLock;
        _memoryLock = memoryLock;
        _lockPath = lockPath;
    }

    public static async Task<MigrationLock> AcquireAsync(
        string provider,
        string connectionString,
        DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(connection);

        if (string.Equals(provider, "postgresql", StringComparison.OrdinalIgnoreCase))
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT pg_try_advisory_lock({PostgresLockKey1}, {PostgresLockKey2})";
            var acquired = await command.ExecuteScalarAsync(cancellationToken)
                .ConfigureAwait(false);
            if (acquired is not true)
                throw Locked();
            return new MigrationLock(connection: connection);
        }

        if (!string.Equals(provider, "sqlite", StringComparison.OrdinalIgnoreCase))
            throw new AppError(
                ErrorCodes.UnsupportedDatabaseProvider,
                $"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.");

        // Callers may pass a bare database file path (the migrator's
        // long-standing contract); only a string containing '=' is a
        // connection string.
        var builder = connectionString.Contains('=')
            ? new SqliteConnectionStringBuilder(connectionString)
            : new SqliteConnectionStringBuilder { DataSource = connectionString.Trim() };
        var dataSource = builder.DataSource?.Trim() ?? string.Empty;
        if (dataSource.Length == 0 ||
            string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase) ||
            builder.Mode == SqliteOpenMode.Memory)
        {
            var gate = MemoryLocks.GetOrAdd(connectionString, _ => new SemaphoreSlim(1, 1));
            if (!await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
                throw Locked();
            return new MigrationLock(memoryLock: gate);
        }

        var databasePath = Path.GetFullPath(dataSource);
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var lockPath = databasePath + ".migration.lock";
        try
        {
            var stream = new FileStream(
                lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new MigrationLock(fileLock: stream, lockPath: lockPath);
        }
        catch (IOException ex)
        {
            throw new AppError(
                ErrorCodes.MigrationFailed,
                "Another ShouTech process is already migrating this company database. " +
                "Wait for it to finish, then try again.",
                ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new AppError(
                ErrorCodes.MigrationFailed,
                "The migration lock file beside the company database cannot be opened. " +
                "Check folder permissions; migrations were not applied.",
                ex);
        }
    }

    private static AppError Locked() => new(
        ErrorCodes.MigrationFailed,
        "Another ShouTech process is already migrating this company database. " +
        "Wait for it to finish, then try again.");

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_connection is not null)
        {
            await using var command = _connection.CreateCommand();
            command.CommandText =
                $"SELECT pg_advisory_unlock({PostgresLockKey1}, {PostgresLockKey2})";
            await command.ExecuteScalarAsync().ConfigureAwait(false);
        }

        _fileLock?.Dispose();
        // The lock file is transient: remove it so each company
        // leaves only its database in the folder. Best effort;
        // a racing process recreates it if it still needs it.
        if (_lockPath is not null)
        {
            try { File.Delete(_lockPath); }
            catch (IOException) { /* another process holds it */ }
            catch (UnauthorizedAccessException) { /* folder permissions */ }
        }
        _memoryLock?.Release();
    }
}
