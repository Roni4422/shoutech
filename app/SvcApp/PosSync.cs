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
using ShouTech.Domain;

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
    private static int _backgroundStarted;

    /// <summary>Background drain/pull (gap closed 2026-12-31):
    /// previously the outbox only drained on a new POS posting or
    /// the manual PosSync window, so a branch that sold offline and
    /// then regained connectivity sent nothing until the next sale.
    /// Idempotent start; ticks are no-ops with no receiver
    /// configured, and failures are reported, never silent.</summary>
    public static void StartBackgroundLoop()
    {
        if (Interlocked.Exchange(ref _backgroundStarted, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(CoOptSvc.Load().PosSyncUrl)) continue;
                    await ProcessDueAsync().ConfigureAwait(false);
                    await PullMasterAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.NonFatalInternalFailure, ex, "PosSyncEngine.BackgroundLoop");
                }
            }
        });
    }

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
    public const string BranchIdEnvironmentVariable = "SHOUTECH_POS_SYNC_BRANCH_ID";
    public const string BranchHeaderName = "X-ShouTech-Branch";
    public const string SignatureHeaderName = "X-ShouTech-Signature";
    public const string TimestampHeaderName = "X-ShouTech-Timestamp";

    /// <summary>Configured signing secret, or null when none is
    /// configured. Sending is fail-closed (stage 5): without a
    /// secret nothing is sent unsigned — the message stays queued
    /// with the reason recorded (see docs/POS_SYNC_RECEIVER.md).</summary>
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
        // Cross-country contract (Man 2026-12-31): the document
        // carries its own facts frozen at posting — UTC instant,
        // branch business date + branch time zone, branch
        // country/tax, document currency + amount, company base
        // currency + the document's dated exchange rate + base
        // amount, and its branch numbering series. The receiver
        // stores them verbatim and never rewrites date, currency
        // or rate to centre-local values, so a sale at 23:30 in
        // one country keeps that country's date even when the
        // centre is already on the next day, and consolidation
        // sums base amounts only. Rate is the document's frozen
        // ExchangeRate (dated at the document), never revalued
        // on sync; period close follows the branch business date.
        var (branchCode, branchCountry) = LookupBranch(doc.BranchName);
        var rate = doc.ExchangeRate > 0m ? doc.ExchangeRate : 1m;
        var baseCurrency = CoCcy.Code();
        var postedUtc = AppClock.TryParseUtc(doc.PostedAt, out var parsedPosted)
            ? AppClock.FormatUtc(parsedPosted)
            : AppClock.FormatUtc(AppClock.UtcNowOffset);
        var payload = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            eventKind,
            idempotencyKey = key,
            company = AppState.CurrentCompanyCode,
            branchCode,
            branchName = doc.BranchName,
            branchCountry,
            branchTimeZone = AppClock.BusinessZoneId,
            taxProgramCode = doc.TaxProgramCode,
            taxCode = doc.TaxCode,
            taxAmount = doc.PostingTaxAmount,
            warehouseId = doc.WarehouseId,
            warehouseName = doc.WarehouseName,
            deviceId = AppHost.DeviceInfo?.Current.DeviceId,
            originalDocNo = doc.OriginalDocNo,
            postedBy = doc.PostedBy,
            postedAt = doc.PostedAt,
            postedAtUtc = postedUtc,
            docNo = doc.DocNo,
            docSeries = DocSeries(doc.DocNo),
            docKind = doc.KindCode,
            docDate = doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            businessDate = doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            partyCode = doc.PartyCode,
            currency = doc.CurrencyCode,
            grandTotal = doc.PostingTotal,
            paidAmount = doc.PaidAmount,
            baseCurrency = baseCurrency.Length > 0 ? baseCurrency : doc.CurrencyCode,
            exchangeRate = rate,
            baseGrandTotal = BaseAmount(doc.PostingTotal, rate),
            basePaidAmount = BaseAmount(doc.PaidAmount, rate),
            baseTaxAmount = BaseAmount(doc.PostingTaxAmount, rate),
            lines = doc.Lines.ConvertAll(l => new
            {
                lineNo = l.LineNo, itemCode = l.ItemCode,
                qty = l.Qty, unitPrice = l.UnitPrice,
                taxCode = l.TaxCode, taxRate = l.TaxRate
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

    /// <summary>Base-currency amount at the document's frozen
    /// dated rate. Pure: sync never revalues at a later rate.</summary>
    public static decimal BaseAmount(decimal amount, decimal rate) =>
        decimal.Round(amount * (rate > 0m ? rate : 1m), 4,
            MidpointRounding.AwayFromZero);

    /// <summary>Numbering series of a branch document number:
    /// the non-numeric prefix (POS-, KW1-POS-), so branches in
    /// different countries keep distinct series at the centre
    /// even when their counters overlap. Pure.</summary>
    public static string DocSeries(string? docNo)
    {
        var text = (docNo ?? string.Empty).Trim();
        var end = text.Length;
        while (end > 0 && char.IsDigit(text[end - 1])) end--;
        return end > 0 ? text[..end] : text;
    }

    /// <summary>Branch code/country for the payload stamp, looked
    /// up by the document's branch name/code in this branch's own
    /// database. Empty when unmatched — the stamp is then blank,
    /// never invented from the centre's country.</summary>
    private static (string Code, string Country) LookupBranch(string? branchName)
    {
        if (string.IsNullOrWhiteSpace(branchName)) return (string.Empty, string.Empty);
        try
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT code, COALESCE(country, '') FROM branches
                WHERE company_id IN (@company,
                        (SELECT company_id FROM companies WHERE company_code = @company))
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                  AND (code = @name OR name_en = @name OR name_ar = @name)
                LIMIT 1
                """;
            Add(command, "@company", AppState.CurrentCompanyCode);
            Add(command, "@name", branchName.Trim());
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? (Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                   Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty)
                : (string.Empty, string.Empty);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ErrorCodes.NonFatalInternalFailure, ex, "PosSyncEngine.LookupBranch");
            return (string.Empty, string.Empty);
        }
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
            var defaultSender = sender is null;
            sender ??= SendHttpAsync;
            if (defaultSender && GetConfiguredSecret() is null)
            {
                // Fail closed without burning retry attempts: the
                // queue waits, visibly, for the signing secret.
                using var waitConnection = Open();
                using var wait = waitConnection.CreateCommand();
                var next = DatabaseRuntime.IsPostgreSql()
                    ? "CURRENT_TIMESTAMP + INTERVAL '15 minutes'"
                    : "datetime('now', '+15 minutes')";
                wait.CommandText = $"""
                    UPDATE outbound_messages
                    SET last_error = @error, next_attempt_at = {next},
                        updated_at = CURRENT_TIMESTAMP
                    WHERE channel = 'WEBHOOK' AND status = 'QUEUED'
                    """;
                Add(wait, "@error",
                    $"POS sync signing secret is not configured ({SecretEnvironmentVariable}); refusing to send unsigned.");
                wait.ExecuteNonQuery();
                return 0;
            }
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
        // Fail closed (stage 5): a branch sender must never emit an
        // unsigned or cleartext sync payload. Throwing
        // HttpRequestException routes through ProcessDue's retry
        // path, so the message stays queued with this reason as its
        // last_error instead of being silently delivered or lost.
        var secret = GetConfiguredSecret()
            ?? throw new HttpRequestException(
                "POS sync refused: " + SecretEnvironmentVariable +
                " is not configured; unsigned deliveries are not sent.");
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
            throw new HttpRequestException(
                "POS sync refused: endpoint is not an absolute HTTPS URL.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        request.Headers.TryAddWithoutValidation("User-Agent", "ShouTech-POS-Sync/1");
        AddBranchHeader(request);
        // Sign each attempt fresh (new timestamp; key/body stable).
        var timestamp = AppClock.UtcNowOffset.ToUnixTimeSeconds();
        request.Headers.TryAddWithoutValidation(TimestampHeaderName,
            timestamp.ToString(CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation(SignatureHeaderName,
            ComputeSignatureHeaderValue(secret, timestamp, idempotencyKey, json));
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        return (int)response.StatusCode;
    }

    /// <summary>Verify a signature header over timestamp.key.body with
    /// a 5-minute freshness window, in constant time. Mirror of the
    /// central receiver check (svc SyncApi); pure for unit tests.</summary>
    public static bool VerifySignature(
        string secret, long timestampSeconds, string key, string body, string? header,
        long? nowSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(header)) return false;
        var now = nowSeconds ?? AppClock.UtcNowOffset.ToUnixTimeSeconds();
        if (Math.Abs(now - timestampSeconds) > 300) return false;
        var expected = ComputeSignatureHeaderValue(secret, timestampSeconds, key, body);
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(header.Trim()));
    }

    /// <summary>Base address of the central receiver derived from the
    /// configured POS endpoint: branches configure
    /// https://main-branch:7443/sync/pos and master/report live
    /// beside it. Null when no endpoint is configured.</summary>
    public static string? DeriveSyncBaseUrl(string? posSyncUrl)
    {
        if (string.IsNullOrWhiteSpace(posSyncUrl)
            || !Uri.TryCreate(posSyncUrl.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
            return null;
        var path = uri.AbsolutePath;
        var suffix = "/sync/pos";
        if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            path = path[..^suffix.Length];
        return $"{uri.Scheme}://{uri.Authority}{path.TrimEnd('/')}";
    }

    /// <summary>Down-sync: pull items (with units/prices JSON) and
    /// customers from the main-branch receiver and upsert them into
    /// the local branch database by code, in one transaction, then
    /// store the server cursor. Returns (items, customers) applied,
    /// or null when no receiver/secret is configured. The branch
    /// keeps selling offline; a failed pull changes nothing.</summary>
    public static async Task<(int Items, int Customers)?> PullMasterAsync(
        CancellationToken ct = default)
    {
        var baseUrl = DeriveSyncBaseUrl(CoOptSvc.Load().PosSyncUrl);
        var secret = GetConfiguredSecret();
        if (baseUrl is null || secret is null) return null;
        string since;
        using (var connection = Open())
        using (var select = connection.CreateCommand())
        {
            select.CommandText =
                "SELECT state_value FROM sync_master_state WHERE state_key = 'master_cursor'";
            since = select.ExecuteScalar() as string ?? string.Empty;
        }
        // Keyset paging (gap closed 2026-12-31): the receiver caps
        // each page, and the cursor must advance only after the
        // last page, or rows past the cap were skipped forever.
        // The stored cursor is the first page's server time, so
        // rows changed during paging are re-pulled next time
        // (upserts are idempotent).
        var totalItems = 0;
        var totalCustomers = 0;
        var after = string.Empty;
        var custAfter = string.Empty;
        string? firstServerTime = null;
        for (var page = 0; page < 200; page++)
        {
            var query = "company=" + Uri.EscapeDataString(AppState.CurrentCompanyCode ?? string.Empty)
                + "&since=" + Uri.EscapeDataString(since)
                + "&after=" + Uri.EscapeDataString(after)
                + "&custAfter=" + Uri.EscapeDataString(custAfter);
            var json = await SignedGetAsync(baseUrl + "/sync/master?" + query, "master", query, secret, ct)
                .ConfigureAwait(false);
            if (json is null) return page == 0 ? null : (totalItems, totalCustomers);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            firstServerTime ??= JsonText(root, "serverTime");
            var hasMore = root.TryGetProperty("hasMore", out var more)
                && more.ValueKind == JsonValueKind.True;
            var (items, customers) = ApplyMasterPage(root,
                hasMore ? null : firstServerTime);
            totalItems += items;
            totalCustomers += customers;
            if (!hasMore) break;
            after = JsonText(root, "nextAfter");
            custAfter = JsonText(root, "nextCustAfter");
            if (after.Length == 0 && custAfter.Length == 0) break;
        }
        return (totalItems, totalCustomers);
    }

    private static (int Items, int Customers) ApplyMasterPage(
        JsonElement root, string? storeCursor)
    {
        var items = 0;
        var customers = 0;
        using var connection2 = Open();
        using var transaction = connection2.BeginTransaction();
        if (root.TryGetProperty("items", out var itemRows))
            foreach (var row in itemRows.EnumerateArray())
            {
                var code = JsonText(row, "code");
                if (string.IsNullOrWhiteSpace(code)) continue;
                using var update = connection2.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE items SET name = @name, short_name = @short,
                        class_code = @class, units_json = @units,
                        prices_json = @prices, is_deleted = @deleted,
                        updated_at = CURRENT_TIMESTAMP
                    WHERE company_id = @company AND code = @code
                    """;
                Add(update, "@name", JsonText(row, "name"));
                Add(update, "@short", JsonText(row, "shortName"));
                Add(update, "@class", JsonText(row, "classCode"));
                Add(update, "@units", JsonText(row, "unitsJson", "[]"));
                Add(update, "@prices", JsonText(row, "pricesJson", "[]"));
                Add(update, "@deleted", IsTruthy(JsonText(row, "isDeleted")) ? 1 : 0);
                Add(update, "@company", AppState.CurrentCompanyCode);
                Add(update, "@code", code);
                if (update.ExecuteNonQuery() == 0)
                {
                    using var insert = connection2.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText = """
                        INSERT INTO items (company_id, code, name, short_name,
                            class_code, units_json, prices_json, is_deleted)
                        VALUES (@company, @code, @name, @short, @class, @units, @prices, @deleted)
                        """;
                    Add(insert, "@company", AppState.CurrentCompanyCode);
                    Add(insert, "@code", code);
                    Add(insert, "@name", JsonText(row, "name"));
                    Add(insert, "@short", JsonText(row, "shortName"));
                    Add(insert, "@class", JsonText(row, "classCode"));
                    Add(insert, "@units", JsonText(row, "unitsJson", "[]"));
                    Add(insert, "@prices", JsonText(row, "pricesJson", "[]"));
                    Add(insert, "@deleted", IsTruthy(JsonText(row, "isDeleted")) ? 1 : 0);
                    insert.ExecuteNonQuery();
                }
                items++;
            }
        if (root.TryGetProperty("customers", out var customerRows))
            foreach (var row in customerRows.EnumerateArray())
            {
                var code = JsonText(row, "code");
                if (string.IsNullOrWhiteSpace(code)) continue;
                using var update = connection2.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE parties SET name_en = @nameEn, name_ar = @nameAr,
                        credit_limit = @credit, price_tier = @tier, phone = @phone,
                        is_active = @active, is_deleted = @deleted,
                        updated_at = CURRENT_TIMESTAMP
                    WHERE company_id = @company AND kind = 'C' AND code = @code
                    """;
                Add(update, "@nameEn", JsonText(row, "nameEn"));
                Add(update, "@nameAr", JsonText(row, "nameAr"));
                Add(update, "@credit", ParseDecimal(JsonText(row, "creditLimit")));
                Add(update, "@tier", JsonText(row, "priceTier"));
                Add(update, "@phone", JsonText(row, "phone"));
                Add(update, "@active", IsTruthy(JsonText(row, "isActive")) ? 1 : 0);
                Add(update, "@deleted", IsTruthy(JsonText(row, "isDeleted")) ? 1 : 0);
                Add(update, "@company", AppState.CurrentCompanyCode);
                Add(update, "@code", code);
                if (update.ExecuteNonQuery() == 0)
                {
                    using var insert = connection2.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText = """
                        INSERT INTO parties (id, company_id, kind, code, name_en, name_ar,
                            credit_limit, price_tier, phone, is_active, is_deleted)
                        VALUES (@id, @company, 'C', @code, @nameEn, @nameAr,
                            @credit, @tier, @phone, @active, @deleted)
                        """;
                    Add(insert, "@id", Guid.NewGuid().ToString("N"));
                    Add(insert, "@company", AppState.CurrentCompanyCode);
                    Add(insert, "@code", code);
                    Add(insert, "@nameEn", JsonText(row, "nameEn"));
                    Add(insert, "@nameAr", JsonText(row, "nameAr"));
                    Add(insert, "@credit", ParseDecimal(JsonText(row, "creditLimit")));
                    Add(insert, "@tier", JsonText(row, "priceTier"));
                    Add(insert, "@phone", JsonText(row, "phone"));
                    Add(insert, "@active", IsTruthy(JsonText(row, "isActive")) ? 1 : 0);
                    Add(insert, "@deleted", IsTruthy(JsonText(row, "isDeleted")) ? 1 : 0);
                    insert.ExecuteNonQuery();
                }
                customers++;
            }
        if (storeCursor is not null)
        using (var cursor = connection2.CreateCommand())
        {
            cursor.Transaction = transaction;
            cursor.CommandText = DatabaseRuntime.IsPostgreSql()
                ? """
                  INSERT INTO sync_master_state (state_key, state_value, updated_at)
                  VALUES ('master_cursor', @value, CURRENT_TIMESTAMP)
                  ON CONFLICT (state_key) DO UPDATE
                  SET state_value = EXCLUDED.state_value, updated_at = CURRENT_TIMESTAMP
                  """
                : """
                  INSERT INTO sync_master_state (state_key, state_value, updated_at)
                  VALUES ('master_cursor', @value, CURRENT_TIMESTAMP)
                  ON CONFLICT(state_key) DO UPDATE
                  SET state_value = excluded.state_value, updated_at = CURRENT_TIMESTAMP
                  """;
            Add(cursor, "@value", storeCursor);
            cursor.ExecuteNonQuery();
        }
        transaction.Commit();
        return (items, customers);
    }

    /// <summary>Consolidated branch report from the centre: rows of
    /// branch/date/event with document count and totals, as JSON.
    /// Null when no receiver/secret is configured.</summary>
    public static async Task<string?> GetConsolidatedReportJsonAsync(
        CancellationToken ct = default)
    {
        var baseUrl = DeriveSyncBaseUrl(CoOptSvc.Load().PosSyncUrl);
        var secret = GetConfiguredSecret();
        if (baseUrl is null || secret is null) return null;
        var query = "company=" + Uri.EscapeDataString(AppState.CurrentCompanyCode ?? string.Empty);
        return await SignedGetAsync(baseUrl + "/sync/report?" + query, "report", query, secret, ct)
            .ConfigureAwait(false);
    }

    private static async Task<string?> SignedGetAsync(
        string url, string key, string query, string secret, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        var timestamp = AppClock.UtcNowOffset.ToUnixTimeSeconds();
        request.Headers.TryAddWithoutValidation(TimestampHeaderName,
            timestamp.ToString(CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation(SignatureHeaderName,
            ComputeSignatureHeaderValue(secret, timestamp, key, query));
        request.Headers.TryAddWithoutValidation("User-Agent", "ShouTech-POS-Sync/1");
        AddBranchHeader(request);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Per-branch key identity: each branch carries its own
    /// secret (SHOUTECH_POS_SYNC_SECRET on that branch) and names
    /// itself with SHOUTECH_POS_SYNC_BRANCH_ID so the centre can
    /// verify with that branch's key only and revoke one branch
    /// without touching the others.</summary>
    private static void AddBranchHeader(HttpRequestMessage request)
    {
        var branch = Environment.GetEnvironmentVariable(BranchIdEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(branch))
            request.Headers.TryAddWithoutValidation(BranchHeaderName, branch.Trim());
    }

    private static string JsonText(JsonElement row, string name, string fallback = "") =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback
            : fallback;

    private static bool IsTruthy(string? value) =>
        value is "1" or "true" or "True" or "TRUE";

    private static decimal ParseDecimal(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
            ? number
            : 0m;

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
