using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text.Json;
using System.Text;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;

namespace ShouTech.Svc;

/// <summary>Provider-neutral outbox dispatcher: webhooks, plus
/// Email (SMTP), SMS and WhatsApp (provider-agnostic HTTP adapters)
/// from msg_settings (migration 213), so queued messages send while
/// the desktop app is closed. Secrets resolve ONLY from
/// SHOUTECH_MSG_SECRET_&lt;REF&gt; environment variables here (the
/// database holds references, never values); an unconfigured
/// channel fails with a clear error and retries/backoff applies.</summary>
public sealed class OutboundMessageWorker : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);
    private const int BatchSize = 50;
    private static readonly Action<ILogger, Exception?> OutboxIdle =
        LoggerMessage.Define(
            LogLevel.Debug,
            new EventId(1, nameof(OutboxIdle)),
            "Outbox worker is idle: SHOUTECH_DB_CONNECTION is not configured.");
    private static readonly Action<ILogger, Exception?> QueueCycleFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2, nameof(QueueCycleFailed)),
            "Outbound queue cycle failed.");
    private static readonly Action<ILogger, long, int, Exception?> MessageFailedPermanently =
        LoggerMessage.Define<long, int>(
            LogLevel.Warning,
            new EventId(3, nameof(MessageFailedPermanently)),
            "Outbound message {MessageId} failed permanently after {Attempts} attempts.");
    private static readonly Action<ILogger, Exception?> UnsignedWebhookWarning =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(4, nameof(UnsignedWebhookWarning)),
            "SHOUTECH_WEBHOOK_SECRET is not configured: outbound webhooks are being sent UNSIGNED. Set the secret to enable HMAC-SHA256 payload signatures (X-ShouTech-Signature).");

    private readonly ILogger<OutboundMessageWorker> _logger;
    private readonly ServiceHealth _health;
    private bool _unsignedWarningLogged;

    public OutboundMessageWorker(ILogger<OutboundMessageWorker> logger, ServiceHealth health)
    {
        _logger = logger;
        _health = health;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var connectionString = Environment.GetEnvironmentVariable("SHOUTECH_DB_CONNECTION")
                    ?? Environment.GetEnvironmentVariable("SHOUTECH_CONNECTION_STRING");
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    OutboxIdle(_logger, null);
                }
                else
                {
                    await DrainQueueAsync(connectionString, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { QueueCycleFailed(_logger, ex); }

            _health.WriteHeartbeat(_logger);
            await Task.Delay(PollInterval, stoppingToken);
        }
    }

    private async Task DrainQueueAsync(string connectionString, CancellationToken ct)
    {
        var provider = NormalizeProvider(Environment.GetEnvironmentVariable("SHOUTECH_DB_PROVIDER") ?? "SQLite");
        await using var db = CreateConnection(provider, connectionString);
        await db.OpenAsync(ct).ConfigureAwait(false);
        // Recover messages abandoned by a process crash. HTTP dispatch has a 15-second timeout,
        // so a 15-minute lease gives a generous margin without leaving items stuck indefinitely.
        await using (var recover = db.CreateCommand())
        {
            recover.CommandText = provider == "SQLite"
                ? "UPDATE outbound_messages SET status = 'QUEUED', next_attempt_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP WHERE status = 'SENDING' AND updated_at <= datetime('now', '-15 minutes')"
                : "UPDATE outbound_messages SET status = 'QUEUED', next_attempt_at = CURRENT_TIMESTAMP, updated_at = CURRENT_TIMESTAMP WHERE status = 'SENDING' AND updated_at <= CURRENT_TIMESTAMP - INTERVAL '15 minutes'";
            await recover.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        var rows = new List<OutboundRow>();
        await using (var command = db.CreateCommand())
        {
            command.CommandText = $"SELECT outbound_message_id, channel, recipient_address, subject, body, body_format, attempt_count, max_attempts, CAST(company_id AS TEXT), attachment_name, attachment_mime, attachment_data FROM outbound_messages WHERE status = 'QUEUED' AND next_attempt_at <= {CurrentTimestamp(provider)} ORDER BY next_attempt_at, outbound_message_id LIMIT @limit";
            Add(command, "@limit", BatchSize);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(new OutboundRow(
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.GetString(5),
                    Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.IsDBNull(11) ? null : (byte[])reader.GetValue(11)));
            }
        }

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            await using (var claim = db.CreateCommand())
            {
                claim.CommandText = "UPDATE outbound_messages SET status = 'SENDING', updated_at = CURRENT_TIMESTAMP WHERE outbound_message_id = @id AND status = 'QUEUED'";
                Add(claim, "@id", row.Id);
                if (await claim.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1) continue;
            }

            var (ok, error) = await DispatchAsync(db, row, ct).ConfigureAwait(false);
            var attempts = row.AttemptCount + 1;
            await using var update = db.CreateCommand();
            if (ok)
            {
                update.CommandText = "UPDATE outbound_messages SET status = 'SENT', sent_at = CURRENT_TIMESTAMP, attempt_count = @attempts, last_error = NULL, updated_at = CURRENT_TIMESTAMP WHERE outbound_message_id = @id";
                _health.IncSent();
            }
            else
            {
                var exhausted = attempts >= row.MaxAttempts;
                var delayMinutes = Math.Min(Math.Pow(2, attempts), 360);
                var nextAttempt = AppClock.UtcNowOffset.AddMinutes(delayMinutes);
                update.CommandText = "UPDATE outbound_messages SET status = @status, attempt_count = @attempts, next_attempt_at = @next, last_error = @error, updated_at = CURRENT_TIMESTAMP WHERE outbound_message_id = @id";
                Add(update, "@status", exhausted ? "FAILED" : "QUEUED");
                Add(update, "@next", provider == "PostgreSQL" ? nextAttempt : nextAttempt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
                Add(update, "@error", error is { Length: > 950 } ? error[..950] : error ?? "Delivery failed.");
                _health.IncFailed();
                if (exhausted) MessageFailedPermanently(_logger, row.Id, attempts, null);
            }
            Add(update, "@attempts", attempts);
            Add(update, "@id", row.Id);
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task<(bool Ok, string? Error)> DispatchAsync(
        DbConnection db, OutboundRow row, CancellationToken ct)
    {
        if (row.Channel.ToUpperInvariant() is "EMAIL" or "SMS" or "WHATSAPP")
            return await DispatchMessagingAsync(db, row, ct).ConfigureAwait(false);
        if (!string.Equals(row.Channel, "WEBHOOK", StringComparison.OrdinalIgnoreCase))
            return (false, $"MSG-8807 unknown channel {row.Channel}.");
        if (!Uri.TryCreate(row.RecipientAddress, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return (false, "Webhook destination must be an absolute HTTP or HTTPS URL.");
        try
        {
            using var client = new HttpClient { Timeout = HttpTimeout };
            // Sign the exact bytes that will be transmitted (Phase 4).
            var bodyBytes = Encoding.UTF8.GetBytes(row.Body);
            using var content = new ByteArrayContent(bodyBytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
                row.BodyFormat.Equals("JSON", StringComparison.OrdinalIgnoreCase) ? "application/json" : "text/plain")
            { CharSet = "utf-8" };
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            var secret = WebhookSigner.GetConfiguredSecret();
            if (secret is not null)
            {
                request.Headers.TryAddWithoutValidation(
                    WebhookSigner.SignatureHeaderName,
                    WebhookSigner.ComputeSignatureHeaderValue(bodyBytes, secret));
            }
            else if (!_unsignedWarningLogged)
            {
                _unsignedWarningLogged = true;
                UnsignedWebhookWarning(_logger, null);
            }
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? (true, null) : (false, $"HTTP {(int)response.StatusCode} ({response.StatusCode})");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (false, "Webhook request timed out."); }
        catch (HttpRequestException ex) { return (false, ex.Message); }
    }

    private static DbConnection CreateConnection(string provider, string cs) => provider == "SQLite"
        ? new SqliteConnection(new SqliteConnectionStringBuilder(cs) { ForeignKeys = true }.ToString())
        : new NpgsqlConnection(ApplyPostgresSslMode(cs));

    // Phase 4: PostgreSQL transport security, mirroring DatabaseRuntime in the
    // app (the service is standalone). SHOUTECH_PG_SSLMODE: Disable/Prefer/
    // Require; default Prefer; the environment setting overrides the string.
    private static string ApplyPostgresSslMode(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var options = builder.Options ?? string.Empty;
        if (!options.Contains("timezone", StringComparison.OrdinalIgnoreCase))
            builder.Options = (options + " -c timezone=UTC").Trim();
        builder.SslMode = Environment.GetEnvironmentVariable("SHOUTECH_PG_SSLMODE")?.Trim().ToLowerInvariant() switch
        {
            "disable" => SslMode.Disable,
            "require" => SslMode.Require,
            _ => SslMode.Prefer
        };
        return builder.ToString();
    }
    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported provider '{provider}'. Use SQLite or PostgreSQL.")
    };
    private static string CurrentTimestamp(string provider) => provider == "SQLite" ? "CURRENT_TIMESTAMP" : "CURRENT_TIMESTAMP";
    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter(); parameter.ParameterName = name; parameter.Value = value; command.Parameters.Add(parameter);
    }
    private sealed record OutboundRow(long Id, string Channel, string RecipientAddress, string? Subject, string Body, string BodyFormat, int AttemptCount, int MaxAttempts, string? CompanyId, string? AttachmentName, string? AttachmentMime, byte[]? AttachmentData);
    private sealed record MsgSettings(
        string? SmtpHost, int SmtpPort, string SmtpTls, string? SmtpUser, string? SmtpFrom,
        string? SmtpSecretRef, string? SmsEndpoint, string? SmsSecretRef, string SmsAuthHeader,
        string? SmsPayload, string? WaEndpoint, string? WaSecretRef, string WaAuthHeader,
        string? WaPayload);

    private static async Task<(bool Ok, string? Error)> DispatchMessagingAsync(
        DbConnection db, OutboundRow row, CancellationToken ct)
    {
        MsgSettings? settings;
        await using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT smtp_host, smtp_port, smtp_tls, smtp_user, smtp_from, smtp_secret_ref, sms_endpoint, sms_secret_ref, sms_auth_header, sms_payload, wa_endpoint, wa_secret_ref, wa_auth_header, wa_payload FROM msg_settings WHERE company_id = @company";
            Add(command, "@company", row.CompanyId ?? string.Empty);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                return (false, $"MSG-8801 {row.Channel} is not configured for this company.");
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            settings = new MsgSettings(
                Text(0), Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                Text(2) ?? "StartTls", Text(3), Text(4), Text(5),
                Text(6), Text(7), Text(8) ?? "Authorization", Text(9),
                Text(10), Text(11), Text(12) ?? "Authorization", Text(13));
        }
        try
        {
            if (row.Channel.Equals("EMAIL", StringComparison.OrdinalIgnoreCase))
                await SendEmailAsync(settings, row, ct).ConfigureAwait(false);
            else if (row.Channel.Equals("SMS", StringComparison.OrdinalIgnoreCase))
                await SendHttpAsync(settings.SmsEndpoint, settings.SmsSecretRef,
                    settings.SmsAuthHeader, settings.SmsPayload, row, ct).ConfigureAwait(false);
            else
                await SendHttpAsync(settings.WaEndpoint, settings.WaSecretRef,
                    settings.WaAuthHeader, settings.WaPayload, row, ct).ConfigureAwait(false);
            return (true, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, "MSG-8804 messaging request timed out.");
        }
        catch (Exception ex) when (ex is HttpRequestException or SmtpException
            or InvalidOperationException or FormatException)
        {
            return (false, ex.Message);
        }
    }

    private static string? ResolveSecret(string? secretRef)
    {
        if (string.IsNullOrWhiteSpace(secretRef)) return null;
        var name = "SHOUTECH_MSG_SECRET_" + new string(secretRef
            .Select(c => char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_').ToArray());
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static async Task SendEmailAsync(MsgSettings settings, OutboundRow row, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.SmtpHost)
            || string.IsNullOrWhiteSpace(settings.SmtpFrom))
            throw new InvalidOperationException("MSG-8801 Email (SMTP) is not configured.");
        using var mail = new MailMessage(settings.SmtpFrom, row.RecipientAddress)
        {
            Subject = row.Subject ?? string.Empty,
            Body = row.Body,
            IsBodyHtml = false,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8
        };
        if (row.AttachmentData is { Length: > 0 })
        {
            mail.Attachments.Add(new Attachment(
                new MemoryStream(row.AttachmentData),
                row.AttachmentName ?? "attachment",
                row.AttachmentMime ?? "application/octet-stream"));
        }
        using var smtp = new SmtpClient(settings.SmtpHost, settings.SmtpPort)
        {
            EnableSsl = settings.SmtpTls is "StartTls" or "Ssl",
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = 30000
        };
        if (!string.IsNullOrWhiteSpace(settings.SmtpUser))
        {
            var secret = ResolveSecret(settings.SmtpSecretRef)
                ?? throw new InvalidOperationException(
                    "MSG-8806 SMTP secret reference cannot be resolved: set SHOUTECH_MSG_SECRET_<REF> for the service.");
            smtp.Credentials = new NetworkCredential(settings.SmtpUser, secret);
        }
        await smtp.SendMailAsync(mail, ct).ConfigureAwait(false);
    }

    private static async Task SendHttpAsync(
        string? endpoint, string? secretRef, string authHeader, string? payloadTemplate,
        OutboundRow row, CancellationToken ct)
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps
                && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new InvalidOperationException(
                $"MSG-8801 {row.Channel} provider endpoint is not configured (HTTPS required).");
        static string Esc(string value) => JsonEncodedText.Encode(value).ToString();
        var payload = (string.IsNullOrWhiteSpace(payloadTemplate)
                ? "{\"to\":\"{{to}}\",\"body\":\"{{body}}\"}" : payloadTemplate)
            .Replace("{{to}}", Esc(row.RecipientAddress), StringComparison.Ordinal)
            .Replace("{{subject}}", Esc(row.Subject ?? string.Empty), StringComparison.Ordinal)
            .Replace("{{body}}", Esc(row.Body), StringComparison.Ordinal);
        using var client = new HttpClient { Timeout = HttpTimeout };
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
        if (!string.IsNullOrWhiteSpace(secretRef))
        {
            var secret = ResolveSecret(secretRef)
                ?? throw new InvalidOperationException(
                    $"MSG-8806 {row.Channel} secret reference cannot be resolved: set SHOUTECH_MSG_SECRET_<REF> for the service.");
            var header = string.IsNullOrWhiteSpace(authHeader) ? "Authorization" : authHeader.Trim();
            var value = header.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                && !secret.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                && !secret.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
                ? "Bearer " + secret : secret;
            request.Headers.TryAddWithoutValidation(header, value);
        }
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"MSG-8805 {row.Channel} provider returned HTTP {(int)response.StatusCode}: {(text.Length > 300 ? text[..300] : text)}");
        }
    }
}
