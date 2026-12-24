using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace ShouTech.Svc;

/// <summary>
/// Central multi-branch sync receiver, hosted on the main-branch
/// device itself (Man 2026-12-24: no cloud required, very secure).
/// Branches sell offline against their local database and push POS
/// documents from the transactional outbox to POST /sync/pos; master
/// data, prices and customers flow down via GET /sync/master;
/// GET /sync/report aggregates everything received per branch.
///
/// Security is fail-closed: the listener starts only when
/// SHOUTECH_SYNC_LISTEN is set, the shared secret
/// SHOUTECH_POS_SYNC_SECRET is at least 32 characters, and the
/// address is HTTPS (plain HTTP is accepted on loopback only, for
/// same-device testing). Every request must carry a fresh
/// HMAC-SHA256 signature over timestamp.key.body (5-minute window,
/// constant-time compare); unsigned or stale requests are refused.
/// Bodies are size-capped, per-IP rate limited, never logged, and
/// the database port is never exposed — branches talk only to this
/// API. Delivery is at-least-once: sync_received dedupes by the
/// checkout idempotency key (409 duplicate, 422 key reuse with
/// different content), so a branch can never double-count a sale.
/// </summary>
public sealed class SyncApiService(ILogger<SyncApiService> logger) : BackgroundService
{
    public const string ListenEnvironmentVariable = "SHOUTECH_SYNC_LISTEN";
    public const string CertPfxEnvironmentVariable = "SHOUTECH_SYNC_CERT_PFX";
    public const string CertPasswordEnvironmentVariable = "SHOUTECH_SYNC_CERT_PASSWORD";
    public const string SecretEnvironmentVariable = "SHOUTECH_POS_SYNC_SECRET";
    public const int MinSecretLength = 32;
    public const int MaxBodyBytes = 1024 * 1024;
    public const int MaxRequestsPerMinutePerIp = 240;

    private readonly ConcurrentDictionary<string, (DateTimeOffset Window, int Count)> _rate = new();

    private static readonly Action<ILogger, string, Exception?> LogDisabled =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(1, nameof(LogDisabled)),
            "Sync receiver disabled: {Variable} is not configured.");
    private static readonly Action<ILogger, string, int, Exception?> LogSecretTooShort =
        LoggerMessage.Define<string, int>(LogLevel.Error, new EventId(2, nameof(LogSecretTooShort)),
            "Sync receiver refused to start: {Variable} must be at least {Min} characters.");
    private static readonly Action<ILogger, Exception?> LogNotHttps =
        LoggerMessage.Define(LogLevel.Error, new EventId(3, nameof(LogNotHttps)),
            "Sync receiver refused to start: listen address must be HTTPS (HTTP only on loopback).");
    private static readonly Action<ILogger, Exception?> LogNoDatabase =
        LoggerMessage.Define(LogLevel.Error, new EventId(4, nameof(LogNoDatabase)),
            "Sync receiver refused to start: SHOUTECH_DB_CONNECTION is not configured.");
    private static readonly Action<ILogger, string, Exception?> LogNoCertificate =
        LoggerMessage.Define<string>(LogLevel.Error, new EventId(5, nameof(LogNoCertificate)),
            "Sync receiver refused to start: {Variable} must point to the HTTPS certificate (.pfx).");
    private static readonly Action<ILogger, string, Exception?> LogListening =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(6, nameof(LogListening)),
            "Sync receiver listening on {Listen}.");
    private static readonly Action<ILogger, Exception?> LogEnsureTablesFailed =
        LoggerMessage.Define(LogLevel.Error, new EventId(7, nameof(LogEnsureTablesFailed)),
            "Sync receiver could not ensure its tables.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var listen = Environment.GetEnvironmentVariable(ListenEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(listen))
        {
            LogDisabled(logger, ListenEnvironmentVariable, null);
            return;
        }
        var secret = Environment.GetEnvironmentVariable(SecretEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < MinSecretLength)
        {
            LogSecretTooShort(logger, SecretEnvironmentVariable, MinSecretLength, null);
            return;
        }
        if (!Uri.TryCreate(listen.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback))
        {
            LogNotHttps(logger, null);
            return;
        }
        var connectionString = Environment.GetEnvironmentVariable("SHOUTECH_DB_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            LogNoDatabase(logger, null);
            return;
        }
        var postgres = string.Equals(
            Environment.GetEnvironmentVariable("SHOUTECH_DB_PROVIDER"),
            "PostgreSQL", StringComparison.OrdinalIgnoreCase);

        EnsureTables(connectionString, postgres);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(listen.Trim());
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            var pfx = Environment.GetEnvironmentVariable(CertPfxEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(pfx) || !File.Exists(pfx))
            {
                LogNoCertificate(logger, CertPfxEnvironmentVariable, null);
                return;
            }
            var password = Environment.GetEnvironmentVariable(CertPasswordEnvironmentVariable);
            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.ConfigureHttpsDefaults(https =>
                    https.ServerCertificate =
                        System.Security.Cryptography.X509Certificates.X509CertificateLoader
                            .LoadPkcs12FromFile(pfx, password)));
        }
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "no-store";
            if (!AllowRequest(context.Connection.RemoteIpAddress?.ToString() ?? "unknown"))
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }
            await next();
        });
        app.MapPost("/sync/pos", (HttpContext context) =>
            ReceivePosAsync(context, secret, connectionString, postgres));
        app.MapGet("/sync/master", (HttpContext context) =>
            MasterAsync(context, secret, connectionString, postgres));
        app.MapGet("/sync/report", (HttpContext context) =>
            ReportAsync(context, secret, connectionString, postgres));
        LogListening(logger, listen.Trim(), null);
        await app.RunAsync(stoppingToken);
    }

    private bool AllowRequest(string ip)
    {
        var now = DateTimeOffset.UtcNow;
        var entry = _rate.AddOrUpdate(ip,
            _ => (now, 1),
            (_, old) => now - old.Window >= TimeSpan.FromMinutes(1) ? (now, 1) : (old.Window, old.Count + 1));
        return entry.Count <= MaxRequestsPerMinutePerIp;
    }

    /// <summary>Verify X-ShouTech-Signature over timestamp.key.body with
    /// a 5-minute freshness window, in constant time.</summary>
    public static bool VerifySignature(
        string secret, string? timestampHeader, string key, string body, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader)
            || !long.TryParse(timestampHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp))
            return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Math.Abs(now - timestamp) > 300) return false;
        var signed = string.Create(CultureInfo.InvariantCulture, $"{timestamp}.{key}.{body}");
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var expected = "sha256=" + Convert.ToHexString(
            hmac.ComputeHash(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signatureHeader.Trim()));
    }

    private static async Task ReceivePosAsync(
        HttpContext context, string secret, string connectionString, bool postgres)
    {
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 200)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (context.Request.ContentLength is > MaxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(context.RequestAborted);
        if (body.Length > MaxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        if (!VerifySignature(secret,
                context.Request.Headers["X-ShouTech-Timestamp"].ToString(), key, body,
                context.Request.Headers["X-ShouTech-Signature"].ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        JsonDocument document;
        try { document = JsonDocument.Parse(body); }
        catch (JsonException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        using (document)
        {
            var root = document.RootElement;
            var eventKind = Text(root, "eventKind");
            var docNo = Text(root, "docNo");
            if (eventKind is not ("POS_SALE" or "POS_RETURN") || string.IsNullOrWhiteSpace(docNo))
            {
                context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                return;
            }
            var hash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
            await using var connection = Open(connectionString, postgres);
            await connection.OpenAsync(context.RequestAborted);
            await using var transaction = await connection.BeginTransactionAsync(context.RequestAborted);
            string? existingHash;
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText =
                    "SELECT payload_sha256 FROM sync_received WHERE idempotency_key = @key";
                Add(select, "@key", key);
                existingHash = await select.ExecuteScalarAsync(context.RequestAborted) as string;
            }
            if (existingHash is not null)
            {
                await transaction.RollbackAsync(context.RequestAborted);
                context.Response.StatusCode = existingHash == hash
                    ? StatusCodes.Status409Conflict
                    : StatusCodes.Status422UnprocessableEntity;
                return;
            }
            await using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO sync_received
                        (idempotency_key, payload_sha256, company, branch_name, warehouse_name,
                         device_id, event_kind, doc_no, doc_date, currency,
                         grand_total, paid_amount, payload)
                    VALUES (@key, @hash, @company, @branch, @warehouse,
                            @device, @event, @docNo, @docDate, @currency,
                            @grand, @paid, @payload)
                    """;
                Add(insert, "@key", key);
                Add(insert, "@hash", hash);
                Add(insert, "@company", Text(root, "company"));
                Add(insert, "@branch", Text(root, "branchName"));
                Add(insert, "@warehouse", Text(root, "warehouseName"));
                Add(insert, "@device", Text(root, "deviceId"));
                Add(insert, "@event", eventKind);
                Add(insert, "@docNo", docNo);
                Add(insert, "@docDate", Text(root, "docDate"));
                Add(insert, "@currency", Text(root, "currency"));
                Add(insert, "@grand", Number(root, "grandTotal"));
                Add(insert, "@paid", Number(root, "paidAmount"));
                Add(insert, "@payload", body);
                await insert.ExecuteNonQueryAsync(context.RequestAborted);
            }
            await transaction.CommitAsync(context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(
                new { accepted = true, docNo }, context.RequestAborted);
        }
    }

    private static async Task MasterAsync(
        HttpContext context, string secret, string connectionString, bool postgres)
    {
        var query = context.Request.QueryString.Value?.TrimStart('?') ?? string.Empty;
        if (!VerifySignature(secret,
                context.Request.Headers["X-ShouTech-Timestamp"].ToString(), "master", query,
                context.Request.Headers["X-ShouTech-Signature"].ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        var company = context.Request.Query["company"].ToString();
        var since = context.Request.Query["since"].ToString();
        await using var connection = Open(connectionString, postgres);
        await connection.OpenAsync(context.RequestAborted);
        var items = await ReadRowsAsync(connection, """
            SELECT code, name, short_name, class_code, units_json, prices_json,
                   CAST(is_deleted AS TEXT), CAST(updated_at AS TEXT)
            FROM items
            WHERE company_id IN (@company,
                    (SELECT company_id FROM companies WHERE company_code = @company))
              AND (@since = '' OR updated_at IS NULL OR CAST(updated_at AS TEXT) > @since)
            ORDER BY code LIMIT 5000
            """, company, since, context.RequestAborted);
        var customers = await ReadRowsAsync(connection, """
            SELECT code, name_en, name_ar, credit_limit, price_tier, phone,
                   CAST(is_active AS TEXT), CAST(is_deleted AS TEXT)
            FROM parties
            WHERE kind = 'C'
              AND company_id IN (@company,
                    (SELECT company_id FROM companies WHERE company_code = @company))
            ORDER BY code LIMIT 5000
            """, company, string.Empty, context.RequestAborted);
        await context.Response.WriteAsJsonAsync(new
        {
            serverTime = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            items = items.ConvertAll(r => new
            {
                code = r[0], name = r[1], shortName = r[2], classCode = r[3],
                unitsJson = r[4], pricesJson = r[5], isDeleted = r[6], updatedAt = r[7]
            }),
            customers = customers.ConvertAll(r => new
            {
                code = r[0], nameEn = r[1], nameAr = r[2], creditLimit = r[3],
                priceTier = r[4], phone = r[5], isActive = r[6], isDeleted = r[7]
            })
        }, context.RequestAborted);
    }

    private static async Task ReportAsync(
        HttpContext context, string secret, string connectionString, bool postgres)
    {
        var query = context.Request.QueryString.Value?.TrimStart('?') ?? string.Empty;
        if (!VerifySignature(secret,
                context.Request.Headers["X-ShouTech-Timestamp"].ToString(), "report", query,
                context.Request.Headers["X-ShouTech-Signature"].ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        var company = context.Request.Query["company"].ToString();
        await using var connection = Open(connectionString, postgres);
        await connection.OpenAsync(context.RequestAborted);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT branch_name, doc_date, event_kind, COUNT(*),
                   COALESCE(SUM(grand_total), 0), COALESCE(SUM(paid_amount), 0)
            FROM sync_received
            WHERE (@company = '' OR company = @company)
            GROUP BY branch_name, doc_date, event_kind
            ORDER BY doc_date DESC, branch_name, event_kind
            LIMIT 500
            """;
        Add(command, "@company", company);
        var rows = new List<object>();
        await using var reader = await command.ExecuteReaderAsync(context.RequestAborted);
        while (await reader.ReadAsync(context.RequestAborted))
        {
            rows.Add(new
            {
                branch = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                docDate = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                eventKind = Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                documents = Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                grandTotal = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                paidAmount = Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture)
            });
        }
        await context.Response.WriteAsJsonAsync(new { rows }, context.RequestAborted);
    }

    private static async Task<List<string?[]>> ReadRowsAsync(
        DbConnection connection, string sql, string company, string since, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        Add(command, "@company", company);
        Add(command, "@since", since);
        var rows = new List<string?[]>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new string?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                row[i] = reader.IsDBNull(i)
                    ? null
                    : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
            rows.Add(row);
        }
        return rows;
    }

    private void EnsureTables(string connectionString, bool postgres)
    {
        try
        {
            using var connection = Open(connectionString, postgres);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = postgres
                ? """
                  CREATE TABLE IF NOT EXISTS sync_received (
                      idempotency_key TEXT PRIMARY KEY, payload_sha256 TEXT NOT NULL,
                      company TEXT NOT NULL DEFAULT '', branch_name TEXT NOT NULL DEFAULT '',
                      warehouse_name TEXT NOT NULL DEFAULT '', device_id TEXT NOT NULL DEFAULT '',
                      event_kind TEXT NOT NULL DEFAULT '', doc_no TEXT NOT NULL DEFAULT '',
                      doc_date TEXT NOT NULL DEFAULT '', currency TEXT NOT NULL DEFAULT '',
                      grand_total NUMERIC NOT NULL DEFAULT 0, paid_amount NUMERIC NOT NULL DEFAULT 0,
                      payload TEXT NOT NULL, received_at TIMESTAMPTZ NOT NULL DEFAULT now());
                  CREATE TABLE IF NOT EXISTS sync_master_state (
                      state_key TEXT PRIMARY KEY, state_value TEXT NOT NULL DEFAULT '',
                      updated_at TIMESTAMPTZ NOT NULL DEFAULT now());
                  """
                : """
                  CREATE TABLE IF NOT EXISTS sync_received (
                      idempotency_key TEXT PRIMARY KEY, payload_sha256 TEXT NOT NULL,
                      company TEXT NOT NULL DEFAULT '', branch_name TEXT NOT NULL DEFAULT '',
                      warehouse_name TEXT NOT NULL DEFAULT '', device_id TEXT NOT NULL DEFAULT '',
                      event_kind TEXT NOT NULL DEFAULT '', doc_no TEXT NOT NULL DEFAULT '',
                      doc_date TEXT NOT NULL DEFAULT '', currency TEXT NOT NULL DEFAULT '',
                      grand_total NUMERIC NOT NULL DEFAULT 0, paid_amount NUMERIC NOT NULL DEFAULT 0,
                      payload TEXT NOT NULL, received_at TEXT NOT NULL DEFAULT (datetime('now')));
                  CREATE TABLE IF NOT EXISTS sync_master_state (
                      state_key TEXT PRIMARY KEY, state_value TEXT NOT NULL DEFAULT '',
                      updated_at TEXT NOT NULL DEFAULT (datetime('now')));
                  """;
            command.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            LogEnsureTablesFailed(logger, ex);
            throw;
        }
    }

    private static DbConnection Open(string connectionString, bool postgres) => postgres
        ? new NpgsqlConnection(connectionString)
        : new SqliteConnection(connectionString);

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static decimal Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDecimal(out var number)
            ? number
            : 0m;
}
