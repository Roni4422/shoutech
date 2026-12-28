using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ShouTech.LicenseServer;

public enum GrantRegistrationStatus
{
    Registered,
    AlreadyRegistered,
    InvalidGrant,
    WrongServer,
    StaleGrant
}

public sealed record RegisteredLicenseGrant(
    string LicenseId,
    string Customer,
    string Edition,
    IReadOnlySet<string> Modules,
    int MaxUsers,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    string ServerIdentity,
    string ServerSigningPublicKeyPem);

public sealed record GrantRegistrationResult(
    GrantRegistrationStatus Status,
    RegisteredLicenseGrant? Grant = null);

/// <summary>
/// Stores only vendor-verified grants. Registration never accepts a seat
/// limit or module list from an API caller; those values come from the
/// authenticated vendor envelope.
/// </summary>
public sealed class LicenseGrantRegistry
{
    private readonly string _connectionString;

    public LicenseGrantRegistry(string databasePath)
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
            CREATE TABLE IF NOT EXISTS license_grants (
                license_id TEXT NOT NULL PRIMARY KEY,
                envelope_sha256 TEXT NOT NULL,
                vendor_envelope_json TEXT NOT NULL,
                customer TEXT NOT NULL,
                edition TEXT NOT NULL,
                modules_json TEXT NOT NULL,
                max_users INTEGER NOT NULL CHECK(max_users > 0),
                issued_utc_ms INTEGER NOT NULL,
                expires_utc_ms INTEGER NULL,
                server_identity TEXT NOT NULL,
                server_signing_public_key_pem TEXT NOT NULL,
                status TEXT NOT NULL CHECK(status IN ('Active','Revoked')),
                registered_utc_ms INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_license_grants_status
                ON license_grants(status, expires_utc_ms);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var schema = connection.CreateCommand();
        schema.CommandText = "PRAGMA table_info(license_grants);";
        await using var reader = await schema.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var hasEnvelopeColumn = false;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(reader.GetString(1), "vendor_envelope_json", StringComparison.OrdinalIgnoreCase))
                hasEnvelopeColumn = true;
        }
        await reader.DisposeAsync().ConfigureAwait(false);
        if (!hasEnvelopeColumn)
        {
            await using var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE license_grants ADD COLUMN vendor_envelope_json TEXT NOT NULL DEFAULT '';"; 
            await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<GrantRegistrationResult> RegisterAsync(
        string vendorEnvelopeJson,
        string vendorPublicKeyPem,
        string expectedServerIdentity,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        var validation = VendorLicenseGrantVerifier.Validate(vendorEnvelopeJson, vendorPublicKeyPem, nowUtc);
        if (!validation.IsValid || validation.Grant is null)
            return new GrantRegistrationResult(GrantRegistrationStatus.InvalidGrant);

        var grant = validation.Grant;
        if (!FixedEquals(grant.LicenseServerIdentity, expectedServerIdentity))
            return new GrantRegistrationResult(GrantRegistrationStatus.WrongServer);

        var envelopeHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(vendorEnvelopeJson)));
        var modulesJson = JsonSerializer.Serialize(grant.Modules.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);

        await using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = """
                SELECT envelope_sha256, issued_utc_ms
                FROM license_grants WHERE license_id = $license;
                """;
            find.Parameters.AddWithValue("$license", grant.LicenseId);
            await using var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var existingHash = reader.GetString(0);
                var existingIssued = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1));
                await reader.DisposeAsync().ConfigureAwait(false);
                if (string.Equals(existingHash, envelopeHash, StringComparison.Ordinal))
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    var existing = await GetActiveAsync(
                        grant.LicenseId, vendorPublicKeyPem, expectedServerIdentity, nowUtc, cancellationToken).ConfigureAwait(false);
                    return existing is null
                        ? new GrantRegistrationResult(GrantRegistrationStatus.StaleGrant)
                        : new GrantRegistrationResult(GrantRegistrationStatus.AlreadyRegistered, existing);
                }
                if (grant.IssuedAtUtc <= existingIssued)
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new GrantRegistrationResult(GrantRegistrationStatus.StaleGrant);
                }
            }
        }

        await using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO license_grants
                    (license_id, envelope_sha256, vendor_envelope_json, customer, edition, modules_json, max_users,
                     issued_utc_ms, expires_utc_ms, server_identity,
                     server_signing_public_key_pem, status, registered_utc_ms)
                VALUES ($license, $hash, $envelope, $customer, $edition, $modules, $max_users,
                        $issued, $expires, $identity, $signing_key, 'Active', $registered)
                ON CONFLICT(license_id) DO UPDATE SET
                    envelope_sha256 = excluded.envelope_sha256,
                    vendor_envelope_json = excluded.vendor_envelope_json,
                    customer = excluded.customer,
                    edition = excluded.edition,
                    modules_json = excluded.modules_json,
                    max_users = excluded.max_users,
                    issued_utc_ms = excluded.issued_utc_ms,
                    expires_utc_ms = excluded.expires_utc_ms,
                    server_identity = excluded.server_identity,
                    server_signing_public_key_pem = excluded.server_signing_public_key_pem,
                    status = 'Active',
                    registered_utc_ms = excluded.registered_utc_ms;
                """;
            upsert.Parameters.AddWithValue("$license", grant.LicenseId);
            upsert.Parameters.AddWithValue("$hash", envelopeHash);
            upsert.Parameters.AddWithValue("$envelope", vendorEnvelopeJson);
            upsert.Parameters.AddWithValue("$customer", grant.Customer);
            upsert.Parameters.AddWithValue("$edition", grant.Edition);
            upsert.Parameters.AddWithValue("$modules", modulesJson);
            upsert.Parameters.AddWithValue("$max_users", grant.MaxUsers);
            upsert.Parameters.AddWithValue("$issued", grant.IssuedAtUtc.ToUnixTimeMilliseconds());
            upsert.Parameters.AddWithValue("$expires", grant.ExpiresAtUtc?.ToUnixTimeMilliseconds() is long expires ? expires : DBNull.Value);
            upsert.Parameters.AddWithValue("$identity", grant.LicenseServerIdentity);
            upsert.Parameters.AddWithValue("$signing_key", grant.LicenseServerSigningPublicKeyPem);
            upsert.Parameters.AddWithValue("$registered", nowUtc.ToUnixTimeMilliseconds());
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new GrantRegistrationResult(
            GrantRegistrationStatus.Registered,
            ToRegisteredGrant(grant));
    }

    public async Task<RegisteredLicenseGrant?> GetActiveAsync(
        string licenseId,
        string vendorPublicKeyPem,
        string expectedServerIdentity,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(licenseId))
            return null;

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT envelope_sha256, issued_utc_ms, vendor_envelope_json
            FROM license_grants
            WHERE license_id = $license AND status = 'Active';
            """;
        command.Parameters.AddWithValue("$license", licenseId);
        string? storedHash;
        string? envelopeJson;
        long storedIssuedAt;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            storedHash = reader.GetString(0);
            storedIssuedAt = reader.GetInt64(1);
            envelopeJson = reader.GetString(2);
        }

        if (string.IsNullOrWhiteSpace(envelopeJson) || string.IsNullOrWhiteSpace(storedHash))
            return null;
        var actualHash = Convert.ToHexString(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(envelopeJson)));
        if (!FixedEquals(actualHash, storedHash))
            return null;

        var validation = VendorLicenseGrantVerifier.Validate(envelopeJson, vendorPublicKeyPem, nowUtc);
        if (!validation.IsValid || validation.Grant is null ||
            validation.Grant.IssuedAtUtc.ToUnixTimeMilliseconds() != storedIssuedAt ||
            !FixedEquals(validation.Grant.LicenseServerIdentity, expectedServerIdentity) ||
            !FixedEquals(validation.Grant.LicenseId, licenseId))
            return null;
        return ToRegisteredGrant(validation.Grant);
    }

    public async Task<bool> RevokeAsync(
        string licenseId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(licenseId))
            return false;

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE license_grants SET status = 'Revoked', registered_utc_ms = $now
            WHERE license_id = $license AND status = 'Active';
            """;
        command.Parameters.AddWithValue("$license", licenseId);
        command.Parameters.AddWithValue("$now", nowUtc.ToUnixTimeMilliseconds());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout = 15000; PRAGMA synchronous = FULL;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static RegisteredLicenseGrant ToRegisteredGrant(VendorLicenseGrant grant)
        => new(grant.LicenseId, grant.Customer, grant.Edition,
            new HashSet<string>(grant.Modules, StringComparer.OrdinalIgnoreCase),
            grant.MaxUsers, grant.IssuedAtUtc, grant.ExpiresAtUtc,
            grant.LicenseServerIdentity, grant.LicenseServerSigningPublicKeyPem);

    private static bool FixedEquals(string? actual, string? expected)
    {
        if (string.IsNullOrWhiteSpace(actual) || string.IsNullOrWhiteSpace(expected))
            return false;
        var left = System.Text.Encoding.UTF8.GetBytes(actual);
        var right = System.Text.Encoding.UTF8.GetBytes(expected);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }
}
