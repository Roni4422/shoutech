using System;
using System.Data.Common;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Reporting.Invoices;

namespace ShouTech.App.Services;

/// <summary>
/// POS sync engine (friend-review item: POS sync was a viewer over an
/// outbox nobody produced into or drained). Model chosen after comparing
/// Dynamics 365 Commerce offline/channel sync, ERPNext POS and Odoo POS:
/// local-first transactional outbox, one stable idempotency key per sale
/// attempt, single-flight push, per-message ok/duplicate/error outcome (receiver contract:
/// docs/POS_SYNC_RECEIVER.md), stale-claim crash recovery,
/// exponential backoff and a dead-letter state (FAILED at max attempts)
/// the PosSync window can retry. The endpoint is the company's own
/// HTTPS receiver (Options: PosSyncUrl); with no endpoint configured
/// nothing is queued and POS stays fully local — no fake sending.
/// </summary>
public static class PosSyncEngine
{
    public delegate Task<int> Sender(string url, string idempotencyKey, string json, CancellationToken ct);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Minutes after which a SENDING claim is presumed crashed
    /// (process died after claiming, possibly after the receiver already
    /// committed) and is reclaimed for redelivery. Redelivery is safe
    /// only because the receiver contract is idempotent — see
    /// docs/POS_SYNC_RECEIVER.md.</summary>
    public const int StaleClaimMinutes = 10;

    /// <summary>Receiver answers that mean "we hold this message":
    /// any 2xx, or 409 for an Idempotency-Key the receiver already
    /// stored (contract: 409 is reserved for exactly that).</summary>
    public static bool IsAccepted(int status) => status is >= 200 and < 300 || status == 409;

    /// <summary>Answers retrying cannot fix (bad payload, bad endpoint,
    /// refused credentials): dead-letter at once instead of burning the
    /// backoff schedule. 408/429/5xx stay transient.</summary>
    public static bool IsPermanentFailure(int status) =>
        status is 400 or 401 or 403 or 404 or 410 or 422;

    /// <summary>Environment variable holding the POS sync signing
    /// secret. Environment only — never the company database or
    /// Options, where a copied company file would leak it. Distinct
    /// from SHOUTECH_WEBHOOK_SECRET: the POS receiver is a different
    /// party than the generic webhook receiver.</summary>
    public const string SecretEnvironmentVariable = "SHOUTECH_POS_SYNC_SECRET";
    public const string SignatureHeaderName = "X-ShouTech-Signature";
    public const string TimestampHeaderName = "X-ShouTech-Timestamp";

    /// <summary>Configured signing secret, or null when signing is
    /// disabled (deliveries then go unsigned for receiver
    /// compatibility; see docs/POS_SYNC_RECEIVER.md).</summary>
    public static string? GetConfiguredSecret()
    {
        var secret = Environment.GetEnvironmentVariable(SecretEnvironmentVariable);
        return string.IsNullOrWhiteSpace(secret) ? null : secret;
    }

    /// <summary>Header value <c>sha256=&lt;hex HMAC-SHA256&gt;</c> over
    /// <c>timestamp.idempotencyKey.rawBody</c>. Binding the timestamp
    /// and key stops replaying a captured body under a fresh key or
    /// at a later time; receivers reject timestamps beyond a
    /// 5-minute window. Pure so the vector is unit-testable.</summary>
    public static string ComputeSignatureHeaderValue(
        string secret, long timestampSeconds, string idempotencyKey, string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        var signed = string.Create(CultureInfo.InvariantCulture,
            $"{timestampSeconds}.{idempotencyKey}.{json}");
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(signed));
        return "sha256=" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Backoff minutes after attempt n (1-based): 1,2,4,... capped.</summary>
    public static int BackoffMinutes(int attempt) =>
        Math.Min(60, 1 << Math.Clamp(attempt - 1, 0, 6));

    /// <summary>Queue one posted POS document for sync. Idempotent:
    /// the dedupe key is the checkout attempt key, so a retry of the
    /// same sale never queues a second message.</summary>
    public static void EnqueuePosted(InvDoc doc, string eventKind)
    {
        var url = CoOptSvc.Load().PosSyncUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException(
                "POS sync endpoint must be an absolute HTTPS URL (Options).");
        var key = string.IsNullOrWhiteSpace(doc.PosIdempotencyKey)
            ? $"{eventKind}-{doc.DocNo}"
            : doc.PosIdempotencyKey.Trim();
        var payload = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            eventKind,
            idempotencyKey = key,
            company = AppState.CurrentCompanyCode,
            branchName = doc.BranchName,
            warehouseId = doc.WarehouseId,
            warehouseName = doc.WarehouseName,
            deviceId = AppHost.DeviceInfo?.Current.DeviceId,
            originalDocNo = doc.OriginalDocNo,
            postedBy = doc.PostedBy,
            postedAt = doc.PostedAt,
            docNo = doc.DocNo,
            docKind = doc.KindCode,
            docDate = doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            partyCode = doc.PartyCode,
            currency = doc.CurrencyCode,
            grandTotal = doc.GrandTotal,
            paidAmount = doc.PaidAmount,
            lines = doc.Lines.ConvertAll(l => new
            {
                lineNo = l.LineNo, itemCode = l.ItemCode,
                qty = l.Qty, unitPrice = l.UnitPrice, taxRate = l.TaxRate
            })
        });
        using var connection = Open();
        using var command = connection.CreateCommand();
        var ignore = DatabaseRuntime.IsPostgreSql()
            ? "ON CONFLICT (dedupe_key) DO NOTHING"
            : string.Empty;
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? $"""
              INSERT INTO outbound_messages
                  (company_id, channel, recipient_address, subject, body, body_format, dedupe_key)
              VALUES (@company, 'WEBHOOK', @url, @subject, @body, 'JSON', @key) {ignore}
              """
            : """
              INSERT OR IGNORE INTO outbound_messages
                  (company_id, channel, recipient_address, subject, body, body_format, dedupe_key)
              VALUES (@company, 'WEBHOOK', @url, @subject, @body, 'JSON', @key)
              """;
        Add(command, "@company", AppState.CurrentCompanyCode);
        Add(command, "@url", uri.ToString());
        Add(command, "@subject", $"{eventKind} {doc.DocNo}");
        Add(command, "@body", payload);
        Add(command, "@key", key);
        command.ExecuteNonQuery();
    }

    /// <summary>Crash-gap reconciliation: EnqueuePosted runs after the
    /// posting transaction commits, so a crash between commit and
    /// enqueue would strand a posted sale locally forever. Before each
    /// drain, re-queue every posted POS sale/return carrying an
    /// idempotency key that has no outbox row yet. Enqueue is deduped
    /// by that key, so this is safe to run repeatedly and is what makes
    /// the outbox effectively transactional without coupling posting
    /// to the network. No-op when no receiver is configured.</summary>
    public static int ReconcilePosted()
    {
        var url = CoOptSvc.Load().PosSyncUrl;
        if (string.IsNullOrWhiteSpace(url)) return 0;
        var missing = new System.Collections.Generic.List<(long Id, InvDocKind Kind, string Key)>();
        using (var connection = Open())
        using (var select = connection.CreateCommand())
        {
            select.CommandText = """
                SELECT doc_id, doc_kind, pos_idempotency_key
                FROM sales_documents
                WHERE UPPER(status) = 'POSTED' AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                  AND pos_idempotency_key IS NOT NULL AND pos_idempotency_key <> ''
                  AND doc_kind IN ('POS', 'SRT')
                  AND company_id IN (@company,
                      (SELECT company_id FROM companies WHERE company_code = @company))
                  AND NOT EXISTS (SELECT 1 FROM outbound_messages o
                                  WHERE o.dedupe_key = sales_documents.pos_idempotency_key)
                ORDER BY doc_id
                LIMIT 200
                """;
            Add(select, "@company", AppState.CurrentCompanyCode);
            using var reader = select.ExecuteReader();
            while (reader.Read())
                missing.Add((Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) == "SRT"
                        ? InvDocKind.SalesReturn : InvDocKind.PosSale,
                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty));
        }
        var queued = 0;
        foreach (var item in missing)
        {
            var doc = InvRepo.Load(item.Id, item.Kind);
            if (doc is null) continue;
            doc.PosIdempotencyKey = item.Key;
            EnqueuePosted(doc, item.Kind == InvDocKind.SalesReturn ? "POS_RETURN" : "POS_SALE");
            queued++;
        }
        return queued;
    }

    /// <summary>Drain due QUEUED messages single-flight. Returns how
    /// many were sent. 2xx = sent (a duplicate answer is also success:
    /// the receiver already holds this idempotency key); anything else
    /// reschedules with backoff until max_attempts, then FAILED.</summary>
    public static async Task<int> ProcessDueAsync(
        Sender? sender = null, int batch = 50, CancellationToken ct = default)
    {
        if (!await Gate.WaitAsync(0, ct).ConfigureAwait(false)) return 0;
        try
        {
            sender ??= SendHttpAsync;
            ReconcilePosted();
            var sent = 0;
            using var connection = Open();
            ReclaimStaleClaims(connection);
            var due = new System.Collections.Generic.List<(long Id, string Url, string Key, string Body, int Attempts, int Max)>();
            using (var select = connection.CreateCommand())
            {
                select.CommandText = """
                    SELECT outbound_message_id, recipient_address,
                           COALESCE(dedupe_key, ''), body, attempt_count, max_attempts
                    FROM outbound_messages
                    WHERE channel = 'WEBHOOK' AND status = 'QUEUED'
                      AND next_attempt_at <= CURRENT_TIMESTAMP
                    ORDER BY outbound_message_id
                    LIMIT @batch
                    """;
                Add(select, "@batch", Math.Clamp(batch, 1, 500));
                using var reader = select.ExecuteReader();
                while (reader.Read())
                    due.Add((Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                        Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
                        Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture)));
            }

            foreach (var message in due)
            {
                ct.ThrowIfCancellationRequested();
                // Claim first so a second process cannot send it too.
                if (!Claim(connection, message.Id)) continue;
                try
                {
                    var status = await sender(message.Url, message.Key, message.Body, ct)
                        .ConfigureAwait(false);
                    if (IsAccepted(status))
                    {
                        Update(connection, message.Id, "SENT", null, null);
                        sent++;
                    }
                    else if (IsPermanentFailure(status))
                    {
                        Update(connection, message.Id, "FAILED", message.Attempts + 1,
                            $"HTTP {status} (permanent, not retried)");
                    }
                    else
                    {
                        Fail(connection, message, $"HTTP {status}");
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    Fail(connection, message, ex.Message);
                }
            }
            return sent;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Crash recovery: a message claimed (SENDING) by a
    /// process that died before recording the outcome would otherwise
    /// be stuck forever — ProcessDue only drains QUEUED. Stale claims
    /// return to QUEUED for redelivery under the same idempotency key.</summary>
    private static void ReclaimStaleClaims(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        var cutoff = DatabaseRuntime.IsPostgreSql()
            ? $"CURRENT_TIMESTAMP - INTERVAL '{StaleClaimMinutes} minutes'"
            : $"datetime('now', '-{StaleClaimMinutes} minutes')";
        command.CommandText = $"""
            UPDATE outbound_messages
            SET status = 'QUEUED', next_attempt_at = CURRENT_TIMESTAMP,
                last_error = 'Recovered stale SENDING claim (sender crash presumed)',
                updated_at = CURRENT_TIMESTAMP
            WHERE channel = 'WEBHOOK' AND status = 'SENDING'
              AND updated_at <= {cutoff}
            """;
        command.ExecuteNonQuery();
    }

    private static bool Claim(DbConnection connection, long id)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "UPDATE outbound_messages SET status = 'SENDING', updated_at = CURRENT_TIMESTAMP " +
            "WHERE outbound_message_id = @id AND status = 'QUEUED'";
        Add(command, "@id", id);
        return command.ExecuteNonQuery() == 1;
    }

    private static void Fail(DbConnection connection,
        (long Id, string Url, string Key, string Body, int Attempts, int Max) message, string error)
    {
        var attempts = message.Attempts + 1;
        if (attempts >= message.Max)
        {
            Update(connection, message.Id, "FAILED", attempts, error);
            return;
        }
        using var command = connection.CreateCommand();
        var next = DatabaseRuntime.IsPostgreSql()
            ? $"CURRENT_TIMESTAMP + INTERVAL '{BackoffMinutes(attempts)} minutes'"
            : $"datetime('now', '+{BackoffMinutes(attempts)} minutes')";
        command.CommandText = $"""
            UPDATE outbound_messages
            SET status = 'QUEUED', attempt_count = @attempts,
                last_error = @error, next_attempt_at = {next},
                updated_at = CURRENT_TIMESTAMP
            WHERE outbound_message_id = @id
            """;
        Add(command, "@attempts", attempts);
        Add(command, "@error", error);
        Add(command, "@id", message.Id);
        command.ExecuteNonQuery();
    }

    private static void Update(DbConnection connection, long id, string status, int? attempts, string? error)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE outbound_messages
            SET status = @status,
                attempt_count = COALESCE(@attempts, attempt_count),
                last_error = @error,
                sent_at = CASE WHEN @status = 'SENT' THEN CURRENT_TIMESTAMP ELSE sent_at END,
                updated_at = CURRENT_TIMESTAMP
            WHERE outbound_message_id = @id
            """;
        Add(command, "@status", status);
        Add(command, "@attempts", attempts);
        Add(command, "@error", error);
        Add(command, "@id", id);
        command.ExecuteNonQuery();
    }

    private static async Task<int> SendHttpAsync(
        string url, string idempotencyKey, string json, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        request.Headers.TryAddWithoutValidation("User-Agent", "ShouTech-POS-Sync/1");
        // Sign each attempt fresh (new timestamp; key/body stable)
        // when the operator configured the secret.
        if (GetConfiguredSecret() is string secret)
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            request.Headers.TryAddWithoutValidation(TimestampHeaderName,
                timestamp.ToString(CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation(SignatureHeaderName,
                ComputeSignatureHeaderValue(secret, timestamp, idempotencyKey, json));
        }
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        return (int)response.StatusCode;
    }

    private static DbConnection Open()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
            : new SqliteConnection(
                DatabaseRuntime.NormalizeSqliteConnectionString(connectionString ?? string.Empty));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
