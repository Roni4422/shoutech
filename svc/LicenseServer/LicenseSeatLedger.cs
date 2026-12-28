using System.Globalization;
using Microsoft.Data.Sqlite;

namespace ShouTech.LicenseServer;

public enum SeatOperationStatus
{
    Granted,
    Renewed,
    Released,
    AlreadyReleased,
    CapacityReached,
    DuplicateRequest,
    NotFound,
    Expired,
    InvalidRequest
}

public sealed record SeatLease(
    string LeaseId,
    string LicenseId,
    string FeatureCode,
    string ClientId,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public sealed record SeatOperationResult(
    SeatOperationStatus Status,
    SeatLease? Lease = null,
    int ActiveSeats = 0,
    int SeatLimit = 0);

/// <summary>
/// Durable, process-safe seat accounting. SQLite's immediate write
/// transaction serializes competing claims before capacity is counted.
/// This component does not decide whether a license entitlement is
/// authentic; callers must supply limits from a verified vendor grant.
/// </summary>
public sealed class LicenseSeatLedger
{
    public static readonly TimeSpan MaximumLeaseDuration = TimeSpan.FromMinutes(15);
    private readonly string _connectionString;

    public LicenseSeatLedger(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("A database path is required.", nameof(databasePath));

        var fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
            DefaultTimeout = 15
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = FULL;
            CREATE TABLE IF NOT EXISTS license_seat_leases (
                lease_id TEXT NOT NULL PRIMARY KEY,
                license_id TEXT NOT NULL,
                feature_code TEXT NOT NULL,
                client_id TEXT NOT NULL,
                idempotency_key TEXT NOT NULL,
                status TEXT NOT NULL CHECK(status IN ('Active','Released','Expired')),
                issued_utc_ms INTEGER NOT NULL,
                expires_utc_ms INTEGER NOT NULL,
                UNIQUE(license_id, feature_code, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS ix_license_seat_leases_active
                ON license_seat_leases(license_id, feature_code, status, expires_utc_ms);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<SeatOperationResult> ClaimAsync(
        string licenseId,
        string featureCode,
        string clientId,
        string idempotencyKey,
        int seatLimit,
        DateTimeOffset nowUtc,
        TimeSpan? leaseDuration = null,
        CancellationToken cancellationToken = default)
    {
        var duration = leaseDuration ?? MaximumLeaseDuration;
        if (!ValidIdentity(licenseId, 128) || !ValidIdentity(featureCode, 96) ||
            !ValidIdentity(clientId, 160) || !ValidIdentity(idempotencyKey, 160) ||
            seatLimit < 1 || duration <= TimeSpan.Zero || duration > MaximumLeaseDuration)
            return new SeatOperationResult(SeatOperationStatus.InvalidRequest, SeatLimit: Math.Max(0, seatLimit));

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var now = nowUtc.ToUnixTimeMilliseconds();
        await ExpireStaleAsync(connection, transaction, now, cancellationToken).ConfigureAwait(false);

        var existing = await FindByIdempotencyAsync(
            connection, transaction, licenseId, featureCode, idempotencyKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.Status == "Active" &&
                string.Equals(existing.ClientId, clientId, StringComparison.Ordinal) &&
                existing.ExpiresAtUtc > nowUtc)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                var active = await CountActiveAsync(connection, licenseId, featureCode, now, cancellationToken).ConfigureAwait(false);
                return new SeatOperationResult(SeatOperationStatus.Granted, existing, active, seatLimit);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SeatOperationResult(SeatOperationStatus.DuplicateRequest, existing, SeatLimit: seatLimit);
        }

        var activeSeats = await CountActiveAsync(connection, licenseId, featureCode, now, cancellationToken, transaction).ConfigureAwait(false);
        if (activeSeats >= seatLimit)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SeatOperationResult(SeatOperationStatus.CapacityReached, ActiveSeats: activeSeats, SeatLimit: seatLimit);
        }

        var lease = new SeatLease(
            Guid.NewGuid().ToString("N"), licenseId, featureCode, clientId,
            nowUtc, nowUtc.Add(duration));
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO license_seat_leases
                    (lease_id, license_id, feature_code, client_id, idempotency_key,
                     status, issued_utc_ms, expires_utc_ms)
                VALUES ($lease, $license, $feature, $client, $key, 'Active', $issued, $expires);
                """;
            insert.Parameters.AddWithValue("$lease", lease.LeaseId);
            insert.Parameters.AddWithValue("$license", licenseId);
            insert.Parameters.AddWithValue("$feature", featureCode);
            insert.Parameters.AddWithValue("$client", clientId);
            insert.Parameters.AddWithValue("$key", idempotencyKey);
            insert.Parameters.AddWithValue("$issued", lease.IssuedAtUtc.ToUnixTimeMilliseconds());
            insert.Parameters.AddWithValue("$expires", lease.ExpiresAtUtc.ToUnixTimeMilliseconds());
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SeatOperationResult(SeatOperationStatus.Granted, lease, activeSeats + 1, seatLimit);
    }

    public async Task<SeatOperationResult> RenewAsync(
        string leaseId,
        string clientId,
        DateTimeOffset nowUtc,
        TimeSpan? leaseDuration = null,
        CancellationToken cancellationToken = default)
    {
        var duration = leaseDuration ?? MaximumLeaseDuration;
        if (!ValidIdentity(leaseId, 64) || !ValidIdentity(clientId, 160) ||
            duration <= TimeSpan.Zero || duration > MaximumLeaseDuration)
            return new SeatOperationResult(SeatOperationStatus.InvalidRequest);

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var now = nowUtc.ToUnixTimeMilliseconds();
        await ExpireStaleAsync(connection, transaction, now, cancellationToken).ConfigureAwait(false);

        var current = await FindByLeaseIdAsync(connection, transaction, leaseId, cancellationToken).ConfigureAwait(false);
        if (current is null || !string.Equals(current.ClientId, clientId, StringComparison.Ordinal))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SeatOperationResult(SeatOperationStatus.NotFound);
        }
        if (current.Status != "Active" || current.ExpiresAtUtc <= nowUtc)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SeatOperationResult(SeatOperationStatus.Expired, current);
        }

        var renewed = current with
        {
            IssuedAtUtc = nowUtc,
            ExpiresAtUtc = nowUtc.Add(duration)
        };
        await using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE license_seat_leases
            SET issued_utc_ms = $issued, expires_utc_ms = $expires
            WHERE lease_id = $lease AND client_id = $client
              AND status = 'Active' AND expires_utc_ms > $now;
            """;
        update.Parameters.AddWithValue("$issued", renewed.IssuedAtUtc.ToUnixTimeMilliseconds());
        update.Parameters.AddWithValue("$expires", renewed.ExpiresAtUtc.ToUnixTimeMilliseconds());
        update.Parameters.AddWithValue("$lease", leaseId);
        update.Parameters.AddWithValue("$client", clientId);
        update.Parameters.AddWithValue("$now", now);
        if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SeatOperationResult(SeatOperationStatus.Expired, current);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SeatOperationResult(SeatOperationStatus.Renewed, renewed);
    }

    public async Task<SeatOperationResult> ReleaseAsync(
        string leaseId,
        string clientId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ValidIdentity(leaseId, 64) || !ValidIdentity(clientId, 160))
            return new SeatOperationResult(SeatOperationStatus.InvalidRequest);

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var current = await FindByLeaseIdAsync(connection, transaction, leaseId, cancellationToken).ConfigureAwait(false);
        if (current is null || !string.Equals(current.ClientId, clientId, StringComparison.Ordinal))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SeatOperationResult(SeatOperationStatus.NotFound);
        }
        if (current.Status == "Released")
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SeatOperationResult(SeatOperationStatus.AlreadyReleased, current);
        }
        if (current.Status == "Expired" || current.ExpiresAtUtc <= nowUtc)
        {
            await using var expire = connection.CreateCommand();
            expire.Transaction = transaction;
            expire.CommandText = """
                UPDATE license_seat_leases SET status = 'Expired'
                WHERE lease_id = $lease AND status = 'Active';
                """;
            expire.Parameters.AddWithValue("$lease", leaseId);
            await expire.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SeatOperationResult(SeatOperationStatus.Expired, current);
        }

        await using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE license_seat_leases SET status = 'Released'
            WHERE lease_id = $lease AND client_id = $client AND status = 'Active';
            """;
        update.Parameters.AddWithValue("$lease", leaseId);
        update.Parameters.AddWithValue("$client", clientId);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new SeatOperationResult(SeatOperationStatus.Released, current with { ExpiresAtUtc = nowUtc });
    }

    public async Task<int> GetActiveSeatCountAsync(
        string licenseId,
        string featureCode,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ValidIdentity(licenseId, 128) || !ValidIdentity(featureCode, 96))
            return 0;

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        return await CountActiveAsync(
            connection, licenseId, featureCode, nowUtc.ToUnixTimeMilliseconds(), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SeatLease>> GetActiveLeasesAsync(
        string licenseId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ValidIdentity(licenseId, 128))
            return Array.Empty<SeatLease>();

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT lease_id, license_id, feature_code, client_id, issued_utc_ms, expires_utc_ms
            FROM license_seat_leases
            WHERE license_id = $license AND status = 'Active' AND expires_utc_ms > $now
            ORDER BY feature_code, issued_utc_ms, lease_id;
            """;
        command.Parameters.AddWithValue("$license", licenseId);
        command.Parameters.AddWithValue("$now", nowUtc.ToUnixTimeMilliseconds());

        var leases = new List<SeatLease>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            leases.Add(new SeatLease(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5))));
        }
        return leases;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA busy_timeout = 15000;
            PRAGMA synchronous = FULL;
            PRAGMA foreign_keys = ON;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static async Task ExpireStaleAsync(
        SqliteConnection connection, SqliteTransaction transaction, long now,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE license_seat_leases SET status = 'Expired'
            WHERE status = 'Active' AND expires_utc_ms <= $now;
            """;
        command.Parameters.AddWithValue("$now", now);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> CountActiveAsync(
        SqliteConnection connection, string licenseId, string featureCode, long now,
        CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*) FROM license_seat_leases
            WHERE license_id = $license AND feature_code = $feature
              AND status = 'Active' AND expires_utc_ms > $now;
            """;
        command.Parameters.AddWithValue("$license", licenseId);
        command.Parameters.AddWithValue("$feature", featureCode);
        command.Parameters.AddWithValue("$now", now);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static async Task<SeatLeaseRow?> FindByIdempotencyAsync(
        SqliteConnection connection, SqliteTransaction transaction,
        string licenseId, string featureCode, string key, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT lease_id, license_id, feature_code, client_id, status, issued_utc_ms, expires_utc_ms
            FROM license_seat_leases
            WHERE license_id = $license AND feature_code = $feature AND idempotency_key = $key;
            """;
        command.Parameters.AddWithValue("$license", licenseId);
        command.Parameters.AddWithValue("$feature", featureCode);
        command.Parameters.AddWithValue("$key", key);
        return await ReadLeaseAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SeatLeaseRow?> FindByLeaseIdAsync(
        SqliteConnection connection, SqliteTransaction transaction,
        string leaseId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT lease_id, license_id, feature_code, client_id, status, issued_utc_ms, expires_utc_ms
            FROM license_seat_leases WHERE lease_id = $lease;
            """;
        command.Parameters.AddWithValue("$lease", leaseId);
        return await ReadLeaseAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SeatLeaseRow?> ReadLeaseAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new SeatLeaseRow(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)));
    }

    private static bool ValidIdentity(string? value, int maximumLength)
        => !string.IsNullOrWhiteSpace(value) && value.Length <= maximumLength &&
           string.Equals(value, value.Trim(), StringComparison.Ordinal) &&
           value.All(ch => !char.IsControl(ch));

    private sealed record SeatLeaseRow(
        string LeaseId, string LicenseId, string FeatureCode, string ClientId,
        string Status, DateTimeOffset IssuedAtUtc, DateTimeOffset ExpiresAtUtc)
    {
        public static implicit operator SeatLease(SeatLeaseRow row)
            => new(row.LeaseId, row.LicenseId, row.FeatureCode, row.ClientId, row.IssuedAtUtc, row.ExpiresAtUtc);
    }
}
