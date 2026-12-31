using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;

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
    public const string BranchKeysEnvironmentVariable = "SHOUTECH_SYNC_BRANCH_KEYS";
    public const string RouteEnvironmentVariable = "SHOUTECH_SYNC_ROUTE";
    public const string PublicAckEnvironmentVariable = "SHOUTECH_SYNC_PUBLIC_ACK";
    public const string BranchHeaderName = "X-ShouTech-Branch";
    public const int MinSecretLength = 32;
    public const int MaxBodyBytes = 1024 * 1024;
    public const int MaxRequestsPerMinutePerIp = 240;
    public const int MaxAuthFailuresPerIp = 20;
    public const int AuthLockoutMinutes = 15;

    private readonly ConcurrentDictionary<string, (long WindowMs, int Count)> _rate = new();
    private readonly ConcurrentDictionary<string, (long WindowMs, int Count)> _authFailures = new();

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
    private static readonly Action<ILogger, string, Exception?> LogPublicPortWarning =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(8, nameof(LogPublicPortWarning)),
            "WARNING: sync receiver opening a PUBLIC port on {Listen}. The main-branch device will be reachable from the internet; keep HTTPS, per-branch keys and firewall rules in place, or use the private VPN route instead.");
    private static readonly Action<ILogger, string, Exception?> LogPublicNotAcknowledged =
        LoggerMessage.Define<string>(LogLevel.Error, new EventId(9, nameof(LogPublicNotAcknowledged)),
            "Sync receiver refused to start: {Listen} opens a public port. Set SHOUTECH_SYNC_PUBLIC_ACK=1 only after accepting that exposure, or bind the private VPN/LAN address instead.");
    private static readonly Action<ILogger, Exception?> LogBadBranchKeys =
        LoggerMessage.Define(LogLevel.Error, new EventId(10, nameof(LogBadBranchKeys)),
            "Sync receiver refused to start: SHOUTECH_SYNC_BRANCH_KEYS must be branchId=secret pairs separated by ';', each secret at least 32 characters and unique per branch.");
    private static readonly Action<ILogger, Exception?> LogRouteMismatch =
        LoggerMessage.Define(LogLevel.Error, new EventId(11, nameof(LogRouteMismatch)),
            "Sync receiver refused to start: SHOUTECH_SYNC_ROUTE must be vpn, public or both, and a vpn route must not bind a public address.");
    private static readonly Action<ILogger, Exception?> LogBranchSecurityGuidance =
        LoggerMessage.Define(LogLevel.Warning, new EventId(12, nameof(LogBranchSecurityGuidance)),
            "Branch security: VPN gateways require MFA/2FA with a strong unique password per branch (Windows built-in or router VPN only, no downloaded apps; never PPTP, L2TP is not a default; prefer IKEv2 with certificates or SSTP with SSL). If the main-branch Windows device shares files, SMB encryption and signing are required and unauthenticated/guest SMB is forbidden. Keep per-branch sync keys unique, firewall rules tight, and rate-limit/lockout enabled on the gateway.");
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
        var branchKeys = ParseBranchKeys(
            Environment.GetEnvironmentVariable(BranchKeysEnvironmentVariable));
        if (branchKeys is null)
        {
            LogBadBranchKeys(logger, null);
            return;
        }
        if (branchKeys.Count == 0
            && (string.IsNullOrWhiteSpace(secret) || secret.Length < MinSecretLength))
        {
            LogSecretTooShort(logger, SecretEnvironmentVariable, MinSecretLength, null);
            return;
        }
        // Both routes are supported (Man 2026-12-24): a private
        // VPN/LAN bind for remote/same-site branches and a public
        // HTTPS bind, separated by ';'. Opening a public port always
        // warns and needs explicit acknowledgement first.
        var route = (Environment.GetEnvironmentVariable(RouteEnvironmentVariable) ?? "both")
            .Trim().ToLowerInvariant();
        if (route is not ("vpn" or "public" or "both"))
        {
            LogRouteMismatch(logger, null);
            return;
        }
        var listens = listen.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var uris = new List<Uri>();
        foreach (var address in listens)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var parsed)
                || (parsed.Scheme != Uri.UriSchemeHttps && !parsed.IsLoopback))
            {
                LogNotHttps(logger, null);
                return;
            }
            uris.Add(parsed);
        }
        LogBranchSecurityGuidance(logger, null);
        var publicListens = listens.Where((_, i) => IsPublicBind(uris[i])).ToList();
        if (route == "vpn" && publicListens.Count > 0)
        {
            LogRouteMismatch(logger, null);
            return;
        }
        if (publicListens.Count > 0)
        {
            foreach (var address in publicListens)
                LogPublicPortWarning(logger, address, null);
            if (Environment.GetEnvironmentVariable(PublicAckEnvironmentVariable) != "1")
            {
                LogPublicNotAcknowledged(logger, string.Join(";", publicListens), null);
                return;
            }
        }
        var uri = uris[0];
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
        builder.WebHost.UseUrls(listens);
        if (uris.Any(u => u.Scheme == Uri.UriSchemeHttps))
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
            ReceivePosAsync(context, secret, branchKeys, connectionString, postgres));
        app.MapGet("/sync/master", (HttpContext context) =>
            MasterAsync(context, secret, branchKeys, connectionString, postgres));
        app.MapGet("/sync/report", (HttpContext context) =>
            ReportAsync(context, secret, branchKeys, connectionString, postgres));
        LogListening(logger, listen.Trim(), null);
        await app.RunAsync(stoppingToken);
    }

    /// <summary>Parse per-branch keys "branchId=secret;...". Empty
    /// when unset (shared secret mode); null when malformed, so the
    /// receiver refuses to start instead of guessing. Revoking a
    /// branch is removing its pair; other branches keep working.</summary>
    public static Dictionary<string, string>? ParseBranchKeys(string? value)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(value)) return keys;
        foreach (var pair in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var split = pair.IndexOf('=');
            if (split <= 0) return null;
            var branch = pair[..split].Trim();
            var secret = pair[(split + 1)..].Trim();
            // Each branch gets its own strong key: a secret shared by
            // two branches defeats per-branch revocation, so refuse it.
            if (branch.Length == 0 || secret.Length < MinSecretLength
                || keys.ContainsValue(secret)
                || !keys.TryAdd(branch, secret))
                return null;
        }
        return keys;
    }

    /// <summary>With per-branch keys configured, only the named
    /// branch's own key verifies; the shared secret no longer works.
    /// Without them, the shared secret is used as before.</summary>
    private static string? ResolveSecret(
        HttpContext context, string? sharedSecret,
        IReadOnlyDictionary<string, string> branchKeys)
    {
        if (branchKeys.Count == 0) return sharedSecret;
        var branch = context.Request.Headers[BranchHeaderName].ToString().Trim();
        return branch.Length > 0 && branchKeys.TryGetValue(branch, out var secret)
            ? secret
            : null;
    }

    /// <summary>True when binding this address exposes the receiver
    /// beyond loopback/private/VPN space: wildcard binds, public IPs
    /// and public hostnames. Private LAN (192.168/10/172.16), CGNAT
    /// VPN space (100.64/10), link-local and unique-local IPv6 are
    /// the private route and need no public-port warning.</summary>
    public static bool IsPublicBind(Uri uri)
    {
        var host = uri.Host.Trim('[', ']');
        if (uri.IsLoopback || host is "localhost") return false;
        if (host is "0.0.0.0" or "::" or "*" or "+") return true;
        if (!IPAddress.TryParse(host, out var ip)) return true;
        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return !(bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                || (bytes[0] == 169 && bytes[1] == 254));
        }
        return !(bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80) // fe80::/10
            && (bytes[0] & 0xfe) != 0xfc; // fc00::/7 unique local
    }

    private bool AllowRequest(string ip)
    {
        // Monotonic window: a device-clock change can neither
        // reset the rate limit nor freeze it forever.
        var now = AppClock.MonotonicMs;
        var entry = _rate.AddOrUpdate(ip,
            _ => (now, 1),
            (_, old) => now - old.WindowMs >= 60_000 ? (now, 1) : (old.WindowMs, old.Count + 1));
        return entry.Count <= MaxRequestsPerMinutePerIp;
    }

    /// <summary>Authenticate one request: per-IP failed-auth lockout
    /// (credential-stuffing guard), then the branch key's HMAC.
    /// Sets 429 while locked out, 401 on a bad signature.</summary>
    private bool Authorize(
        HttpContext context, string? secret,
        IReadOnlyDictionary<string, string> branchKeys, string key, string signedBody)
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var now = AppClock.MonotonicMs;
        if (_authFailures.TryGetValue(ip, out var failures)
            && now - failures.WindowMs < AuthLockoutMinutes * 60_000L
            && failures.Count >= MaxAuthFailuresPerIp)
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return false;
        }
        if (ResolveSecret(context, secret, branchKeys) is string branchSecret
            && VerifySignature(branchSecret,
                context.Request.Headers["X-ShouTech-Timestamp"].ToString(), key, signedBody,
                context.Request.Headers["X-ShouTech-Signature"].ToString()))
        {
            _authFailures.TryRemove(ip, out _);
            return true;
        }
        _authFailures.AddOrUpdate(ip,
            _ => (now, 1),
            (_, old) => now - old.WindowMs >= AuthLockoutMinutes * 60_000L
                ? (now, 1) : (old.WindowMs, old.Count + 1));
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return false;
    }

    /// <summary>Verify X-ShouTech-Signature over timestamp.key.body with
    /// a 5-minute freshness window, in constant time.</summary>
    public static bool VerifySignature(
        string secret, string? timestampHeader, string key, string body, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader)
            || !long.TryParse(timestampHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp))
            return false;
        var now = AppClock.UtcNowOffset.ToUnixTimeSeconds();
        if (Math.Abs(now - timestamp) > 300) return false;
        var signed = string.Create(CultureInfo.InvariantCulture, $"{timestamp}.{key}.{body}");
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var expected = "sha256=" + Convert.ToHexString(
            hmac.ComputeHash(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signatureHeader.Trim()));
    }

    private async Task ReceivePosAsync(
        HttpContext context, string? secret, IReadOnlyDictionary<string, string> branchKeys,
        string connectionString, bool postgres)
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
        if (!Authorize(context, secret, branchKeys, key, body))
            return;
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
                         grand_total, paid_amount, payload,
                         branch_code, branch_country, branch_time_zone,
                         posted_at_utc, doc_series, tax_program_code,
                         tax_amount, base_currency, exchange_rate,
                         base_grand_total, base_paid_amount)
                    VALUES (@key, @hash, @company, @branch, @warehouse,
                            @device, @event, @docNo, @docDate, @currency,
                            @grand, @paid, @payload,
                            @branchCode, @branchCountry, @branchTimeZone,
                            @postedUtc, @docSeries, @taxProgram,
                            @taxAmount, @baseCurrency, @rate,
                            @baseGrand, @basePaid)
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
                // Cross-country facts stored verbatim from the
                // branch payload (Man 2026-12-31): business date,
                // currency and frozen dated rate are never
                // rewritten to centre-local values. Legacy
                // payloads without them default to rate 1 and
                // base = document currency/amounts.
                var currency = Text(root, "currency");
                var rate = Number(root, "exchangeRate");
                if (rate <= 0m) rate = 1m;
                var baseCurrency = Text(root, "baseCurrency");
                Add(insert, "@branchCode", Text(root, "branchCode"));
                Add(insert, "@branchCountry", Text(root, "branchCountry"));
                Add(insert, "@branchTimeZone", Text(root, "branchTimeZone"));
                Add(insert, "@postedUtc", Text(root, "postedAtUtc"));
                Add(insert, "@docSeries", Text(root, "docSeries"));
                Add(insert, "@taxProgram", Text(root, "taxProgramCode"));
                Add(insert, "@taxAmount", Number(root, "taxAmount"));
                Add(insert, "@baseCurrency",
                    baseCurrency.Length > 0 ? baseCurrency : currency);
                Add(insert, "@rate", rate);
                Add(insert, "@baseGrand", HasNumber(root, "baseGrandTotal")
                    ? Number(root, "baseGrandTotal")
                    : Number(root, "grandTotal") * rate);
                Add(insert, "@basePaid", HasNumber(root, "basePaidAmount")
                    ? Number(root, "basePaidAmount")
                    : Number(root, "paidAmount") * rate);
                await insert.ExecuteNonQueryAsync(context.RequestAborted);
            }
            await transaction.CommitAsync(context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(
                new { accepted = true, docNo }, context.RequestAborted);
        }
    }

    private async Task MasterAsync(
        HttpContext context, string? secret, IReadOnlyDictionary<string, string> branchKeys,
        string connectionString, bool postgres)
    {
        var query = context.Request.QueryString.Value?.TrimStart('?') ?? string.Empty;
        if (!Authorize(context, secret, branchKeys, "master", query))
            return;
        var company = context.Request.Query["company"].ToString();
        var since = context.Request.Query["since"].ToString();
        // Keyset paging (2026-12-31): fetch one row past the page
        // cap to report hasMore; the branch pages with after /
        // custAfter ("updatedAt|code") and advances its cursor only
        // after the last page, so master rows past the cap are
        // never skipped. Customers are delta-filtered like items
        // (previously the full customer list every pull).
        const int pageSize = 5000;
        var (afterTs, afterCode) = ParseAfter(context.Request.Query["after"].ToString());
        var (custTs, custCode) = ParseAfter(context.Request.Query["custAfter"].ToString());
        await using var connection = Open(connectionString, postgres);
        await connection.OpenAsync(context.RequestAborted);
        var items = await ReadRowsAsync(connection, $"""
            SELECT code, name, short_name, class_code, units_json, prices_json,
                   CAST(is_deleted AS TEXT), CAST(updated_at AS TEXT)
            FROM items
            WHERE company_id IN (@company,
                    (SELECT company_id FROM companies WHERE company_code = @company))
              AND (@since = '' OR updated_at IS NULL OR CAST(updated_at AS TEXT) > @since)
              AND (@afterTs = '' OR COALESCE(CAST(updated_at AS TEXT), '') > @afterTs
                   OR (COALESCE(CAST(updated_at AS TEXT), '') = @afterTs AND code > @afterCode))
            ORDER BY COALESCE(CAST(updated_at AS TEXT), ''), code LIMIT {pageSize + 1}
            """, company, since, afterTs, afterCode, context.RequestAborted);
        var customers = await ReadRowsAsync(connection, $"""
            SELECT code, name_en, name_ar, credit_limit, price_tier, phone,
                   CAST(is_active AS TEXT), CAST(is_deleted AS TEXT),
                   CAST(updated_at AS TEXT)
            FROM parties
            WHERE kind = 'C'
              AND company_id IN (@company,
                    (SELECT company_id FROM companies WHERE company_code = @company))
              AND (@since = '' OR updated_at IS NULL OR CAST(updated_at AS TEXT) > @since)
              AND (@afterTs = '' OR COALESCE(CAST(updated_at AS TEXT), '') > @afterTs
                   OR (COALESCE(CAST(updated_at AS TEXT), '') = @afterTs AND code > @afterCode))
            ORDER BY COALESCE(CAST(updated_at AS TEXT), ''), code LIMIT {pageSize + 1}
            """, company, since, custTs, custCode, context.RequestAborted);
        var itemsMore = items.Count > pageSize;
        var customersMore = customers.Count > pageSize;
        if (itemsMore) items.RemoveAt(items.Count - 1);
        if (customersMore) customers.RemoveAt(customers.Count - 1);
        await context.Response.WriteAsJsonAsync(new
        {
            serverTime = AppClock.UtcNowOffset.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            hasMore = itemsMore || customersMore,
            nextAfter = itemsMore && items.Count > 0
                ? $"{items[^1][7] ?? string.Empty}|{items[^1][0]}" : string.Empty,
            nextCustAfter = customersMore && customers.Count > 0
                ? $"{customers[^1][8] ?? string.Empty}|{customers[^1][0]}" : string.Empty,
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

    private static (string Ts, string Code) ParseAfter(string value)
    {
        var split = value.LastIndexOf('|');
        return split < 0 ? (string.Empty, string.Empty)
            : (value[..split], value[(split + 1)..]);
    }

    private async Task ReportAsync(
        HttpContext context, string? secret, IReadOnlyDictionary<string, string> branchKeys,
        string connectionString, bool postgres)
    {
        var query = context.Request.QueryString.Value?.TrimStart('?') ?? string.Empty;
        if (!Authorize(context, secret, branchKeys, "report", query))
            return;
        var company = context.Request.Query["company"].ToString();
        await using var connection = Open(connectionString, postgres);
        await connection.OpenAsync(context.RequestAborted);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT branch_name, doc_date, event_kind, COUNT(*),
                   COALESCE(SUM(grand_total), 0), COALESCE(SUM(paid_amount), 0),
                   currency, base_currency,
                   COALESCE(SUM(base_grand_total), 0),
                   COALESCE(SUM(base_paid_amount), 0),
                   branch_country, branch_time_zone
            FROM sync_received
            WHERE (@company = '' OR company = @company)
            GROUP BY branch_name, doc_date, event_kind, currency,
                     base_currency, branch_country, branch_time_zone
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
                paidAmount = Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                // Consolidation sums base amounts only; document
                // currency totals stay separate per currency, so
                // KWD and SAR sales are never added together.
                // docDate is the branch-local business date.
                currency = Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? string.Empty,
                baseCurrency = Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture) ?? string.Empty,
                baseGrandTotal = Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
                basePaidAmount = Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture),
                branchCountry = Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture) ?? string.Empty,
                branchTimeZone = Convert.ToString(reader.GetValue(11), CultureInfo.InvariantCulture) ?? string.Empty
            });
        }
        await context.Response.WriteAsJsonAsync(new { rows }, context.RequestAborted);
    }

    private static async Task<List<string?[]>> ReadRowsAsync(
        DbConnection connection, string sql, string company, string since,
        string afterTs, string afterCode, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        Add(command, "@company", company);
        Add(command, "@since", since);
        Add(command, "@afterTs", afterTs);
        Add(command, "@afterCode", afterCode);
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
                      payload TEXT NOT NULL, received_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                      branch_code TEXT NOT NULL DEFAULT '', branch_country TEXT NOT NULL DEFAULT '',
                      branch_time_zone TEXT NOT NULL DEFAULT '', posted_at_utc TEXT NOT NULL DEFAULT '',
                      doc_series TEXT NOT NULL DEFAULT '', tax_program_code TEXT NOT NULL DEFAULT '',
                      tax_amount NUMERIC NOT NULL DEFAULT 0, base_currency TEXT NOT NULL DEFAULT '',
                      exchange_rate NUMERIC NOT NULL DEFAULT 1,
                      base_grand_total NUMERIC NOT NULL DEFAULT 0,
                      base_paid_amount NUMERIC NOT NULL DEFAULT 0);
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
                      payload TEXT NOT NULL, received_at TEXT NOT NULL DEFAULT (datetime('now')),
                      branch_code TEXT NOT NULL DEFAULT '', branch_country TEXT NOT NULL DEFAULT '',
                      branch_time_zone TEXT NOT NULL DEFAULT '', posted_at_utc TEXT NOT NULL DEFAULT '',
                      doc_series TEXT NOT NULL DEFAULT '', tax_program_code TEXT NOT NULL DEFAULT '',
                      tax_amount NUMERIC NOT NULL DEFAULT 0, base_currency TEXT NOT NULL DEFAULT '',
                      exchange_rate NUMERIC NOT NULL DEFAULT 1,
                      base_grand_total NUMERIC NOT NULL DEFAULT 0,
                      base_paid_amount NUMERIC NOT NULL DEFAULT 0);
                  CREATE TABLE IF NOT EXISTS sync_master_state (
                      state_key TEXT PRIMARY KEY, state_value TEXT NOT NULL DEFAULT '',
                      updated_at TEXT NOT NULL DEFAULT (datetime('now')));
                  """;
            command.ExecuteNonQuery();
            // Existing receiver databases predate the cross-country
            // columns; add any missing one in place (no migration
            // number consumed, defaults keep legacy rows readable).
            foreach (var (column, type) in new[]
            {
                ("branch_code", "TEXT NOT NULL DEFAULT ''"),
                ("branch_country", "TEXT NOT NULL DEFAULT ''"),
                ("branch_time_zone", "TEXT NOT NULL DEFAULT ''"),
                ("posted_at_utc", "TEXT NOT NULL DEFAULT ''"),
                ("doc_series", "TEXT NOT NULL DEFAULT ''"),
                ("tax_program_code", "TEXT NOT NULL DEFAULT ''"),
                ("tax_amount", "NUMERIC NOT NULL DEFAULT 0"),
                ("base_currency", "TEXT NOT NULL DEFAULT ''"),
                ("exchange_rate", "NUMERIC NOT NULL DEFAULT 1"),
                ("base_grand_total", "NUMERIC NOT NULL DEFAULT 0"),
                ("base_paid_amount", "NUMERIC NOT NULL DEFAULT 0")
            })
            {
                if (postgres)
                {
                    using var alter = connection.CreateCommand();
                    alter.CommandText =
                        $"ALTER TABLE sync_received ADD COLUMN IF NOT EXISTS {column} {type}";
                    alter.ExecuteNonQuery();
                }
                else
                {
                    using var pragma = connection.CreateCommand();
                    pragma.CommandText = "PRAGMA table_info(sync_received)";
                    var exists = false;
                    using (var reader = pragma.ExecuteReader())
                        while (reader.Read())
                            exists |= string.Equals(
                                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture),
                                column, StringComparison.OrdinalIgnoreCase);
                    if (!exists)
                    {
                        using var alter = connection.CreateCommand();
                        alter.CommandText =
                            $"ALTER TABLE sync_received ADD COLUMN {column} {type}";
                        alter.ExecuteNonQuery();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogEnsureTablesFailed(logger, ex);
            throw;
        }
    }

    private static DbConnection Open(string connectionString, bool postgres) => postgres
        ? new NpgsqlConnection(WithUtcSession(connectionString))
        : new SqliteConnection(connectionString);

    /// <summary>PostgreSQL sessions run in UTC, matching SQLite
    /// CURRENT_TIMESTAMP text for the same instant.</summary>
    private static string WithUtcSession(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var options = builder.Options ?? string.Empty;
        if (!options.Contains("timezone", StringComparison.OrdinalIgnoreCase))
            builder.Options = (options + " -c timezone=UTC").Trim();
        return builder.ToString();
    }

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

    private static bool HasNumber(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number;

    private static decimal Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDecimal(out var number)
            ? number
            : 0m;
}
