#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Configuration;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Messaging infrastructure (functional-gaps stage 2026-12-25,
/// migration 213): Email (SMTP), SMS and WhatsApp (provider-agnostic
/// HTTP adapters) on the existing outbound_messages queue, so sending
/// is offline-first — messages queue while offline and dispatch with
/// retry/backoff when connectivity returns, from the app loop here or
/// from the svc worker (svc/OutMWr.cs) when the app is closed.
///
/// Secrets are NEVER stored in the database or logs: msg_settings
/// holds only secret REFERENCES. A reference resolves from a
/// DPAPI-protected file under the Settings folder (the EinvSvc
/// pattern, CurrentUser scope) or from the environment variable
/// SHOUTECH_MSG_SECRET_&lt;REF&gt; (the svc-worker route). When no
/// provider is configured for a channel, enqueue refuses with
/// MSG-8801 instead of pretending success.
///
/// Consumers: scheduled-report delivery (RptSch approve), in-app
/// support tickets (SupportWin), installment due alerts (optional
/// channel in settings), invoice/voucher send-to-party
/// (DocSearchWin / MsgWin). Templates live in the four language
/// catalogs under Messaging.Templates.* (Arabic only in Ar.json).
/// </summary>
public static class MsgSvc
{
    public const string ChannelEmail = "EMAIL";
    public const string ChannelSms = "SMS";
    public const string ChannelWhatsApp = "WHATSAPP";
    public static readonly string[] Channels = { ChannelEmail, ChannelSms, ChannelWhatsApp };
    public static readonly string[] TemplateKeys =
        { "Invoice", "Voucher", "InstallmentDue", "ReportReady", "SupportTicket", "Test" };
    public const string DefaultPayload = "{\"to\":\"{{to}}\",\"body\":\"{{body}}\"}";

    public sealed record Settings(
        string? SmtpHost, int SmtpPort, string SmtpTls, string? SmtpUser,
        string? SmtpFrom, string? SmtpSecretRef,
        string? SmsEndpoint, string? SmsSecretRef, string SmsAuthHeader, string? SmsPayload,
        string? WaEndpoint, string? WaSecretRef, string WaAuthHeader, string? WaPayload,
        string? SupportEmail, string AlertChannel, int AlertDaysBefore, int MaxAttempts)
    {
        public static Settings Defaults => new(
            null, 587, "StartTls", null, null, "smtp",
            null, "sms", "Authorization", DefaultPayload,
            null, "whatsapp", "Authorization", DefaultPayload,
            null, "NONE", 3, 6);
    }

    public sealed record QueueRow(
        long Id, string Channel, string Recipient, string? Subject, string Status,
        int Attempts, int MaxAttempts, string CreatedAt, string? LastError,
        string? SourceKind, string? SourceRef, string? ErrorCode);

    public sealed record Outbound(
        long Id, string Company, string Channel, string Recipient, string? Subject,
        string Body, int AttemptCount, int MaxAttempts,
        string? AttachmentName, string? AttachmentMime, byte[]? AttachmentData);

    /// <summary>Transport seam: production SMTP/HTTP below; tests
    /// inject a fake. A transport must throw on failure — returning
    /// is success, with the provider reference when it gives one.</summary>
    public interface ITransport
    {
        Task<string?> SendAsync(Settings settings, Outbound message, CancellationToken ct);
    }

    /// <summary>Store seam for the dispatcher core (queue claim,
    /// retry/backoff, audit) so tests prove the logic with an
    /// in-memory store and a fake transport.</summary>
    public interface IStore
    {
        Task<IReadOnlyList<Outbound>> DueAsync(string company, int limit, CancellationToken ct);
        Task<bool> ClaimAsync(long id, CancellationToken ct);
        Task MarkSentAsync(Outbound message, string? providerRef, string actor, CancellationToken ct);
        Task MarkFailedAsync(Outbound message, string errorCode, string detail,
            DateTimeOffset nextAttemptUtc, bool exhausted, string actor, CancellationToken ct);
    }

    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;
    private static string User => AppState.CurrentUser?.Username ?? string.Empty;
    private static string CompanyName =>
        string.IsNullOrWhiteSpace(AppState.CurrentCompanyDisplayName)
            ? Company : AppState.CurrentCompanyDisplayName;

    // ------------------------------------------------------------------
    // Pure logic (unit-tested)
    // ------------------------------------------------------------------

    /// <summary>Exponential backoff: 2, 4, 8 ... minutes, capped at
    /// 6 hours — the same curve the svc webhook worker uses.</summary>
    public static TimeSpan Backoff(int attemptCount)
        => TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Max(1, attemptCount)), 360));

    /// <summary>Renders {{name}} placeholders; unknown placeholders
    /// stay visible instead of silently vanishing.</summary>
    public static string Render(string template, IReadOnlyDictionary<string, string> values)
        => Regex.Replace(template ?? string.Empty, @"\{\{(\w+)\}\}",
            match => values.TryGetValue(match.Groups[1].Value, out var value)
                ? value : match.Value);

    /// <summary>JSON-escapes a value substituted into a provider
    /// payload template, so a quote in a customer name cannot break
    /// or inject into the payload.</summary>
    public static string RenderPayload(string payloadTemplate, string to, string subject, string body)
    {
        static string Esc(string value) => JsonEncodedText.Encode(value).ToString();
        return Render(payloadTemplate, new Dictionary<string, string>
        {
            ["to"] = Esc(to),
            ["subject"] = Esc(subject),
            ["body"] = Esc(body)
        });
    }

    public static bool IsValidEmail(string? address)
        => !string.IsNullOrWhiteSpace(address) &&
           Regex.IsMatch(address.Trim(), @"^[^@\s]+@[^@\s]+\.[^@\s]+$");

    public static bool IsValidPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return false;
        var digits = phone.Count(char.IsDigit);
        return digits is >= 7 and <= 15 &&
               phone.All(c => char.IsDigit(c) || c is '+' or ' ' or '-' or '(' or ')');
    }

    /// <summary>True only when the channel can really send: endpoint
    /// present and, when a secret reference is named, its value
    /// resolvable. This is what the UI shows instead of fake success.</summary>
    public static bool IsConfigured(string channel, Settings settings, Func<string?, bool> secretExists)
        => channel switch
        {
            ChannelEmail => !string.IsNullOrWhiteSpace(settings.SmtpHost)
                && IsValidEmail(settings.SmtpFrom)
                && (string.IsNullOrWhiteSpace(settings.SmtpUser)
                    || secretExists(settings.SmtpSecretRef)),
            ChannelSms => IsUsableEndpoint(settings.SmsEndpoint)
                && (string.IsNullOrWhiteSpace(settings.SmsSecretRef)
                    || secretExists(settings.SmsSecretRef)),
            ChannelWhatsApp => IsUsableEndpoint(settings.WaEndpoint)
                && (string.IsNullOrWhiteSpace(settings.WaSecretRef)
                    || secretExists(settings.WaSecretRef)),
            _ => false
        };

    /// <summary>Provider endpoints must be HTTPS; plain HTTP only to
    /// a loopback gateway on the same device.</summary>
    public static bool IsUsableEndpoint(string? endpoint)
        => Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttps
               || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    public static bool CanManage(Func<string, bool> hasPermission)
        => hasPermission(PermCat.Messaging.Manage);
    public static bool CanSend(Func<string, bool> hasPermission)
        => hasPermission(PermCat.Messaging.Send);
    public static bool CanView(Func<string, bool> hasPermission)
        => hasPermission(PermCat.Messaging.View)
           || hasPermission(PermCat.Messaging.Send)
           || hasPermission(PermCat.Messaging.Manage);

    public static void ValidateSettings(Settings settings)
    {
        if (settings.SmtpPort is < 1 or > 65535)
            throw new AppError(ErrorCodes.MsgSettingsInvalid, "SMTP port must be 1-65535.");
        if (settings.SmtpTls is not ("None" or "StartTls" or "Ssl"))
            throw new AppError(ErrorCodes.MsgSettingsInvalid, "SMTP TLS mode is invalid.");
        if (!string.IsNullOrWhiteSpace(settings.SmtpFrom) && !IsValidEmail(settings.SmtpFrom))
            throw new AppError(ErrorCodes.MsgSettingsInvalid, "SMTP from address is not a valid email.");
        if (!string.IsNullOrWhiteSpace(settings.SupportEmail) && !IsValidEmail(settings.SupportEmail))
            throw new AppError(ErrorCodes.MsgSettingsInvalid, "Support email is not a valid email.");
        foreach (var endpoint in new[] { settings.SmsEndpoint, settings.WaEndpoint })
            if (!string.IsNullOrWhiteSpace(endpoint) && !IsUsableEndpoint(endpoint))
                throw new AppError(ErrorCodes.MsgSettingsInvalid,
                    "Provider endpoint must be an absolute HTTPS URL (HTTP only for a loopback gateway).");
        foreach (var payload in new[] { settings.SmsPayload, settings.WaPayload })
            if (!string.IsNullOrWhiteSpace(payload)
                && (!payload.Contains("{{to}}", StringComparison.Ordinal)
                    || !payload.Contains("{{body}}", StringComparison.Ordinal)))
                throw new AppError(ErrorCodes.MsgSettingsInvalid,
                    "Provider payload template must contain {{to}} and {{body}}.");
        if (settings.AlertChannel is not ("NONE" or ChannelEmail or ChannelSms or ChannelWhatsApp))
            throw new AppError(ErrorCodes.MsgSettingsInvalid, "Installment alert channel is invalid.");
        if (settings.AlertDaysBefore is < 0 or > 90 || settings.MaxAttempts is < 1 or > 20)
            throw new AppError(ErrorCodes.MsgSettingsInvalid,
                "Alert days must be 0-90 and max attempts 1-20.");
    }

    // ------------------------------------------------------------------
    // Secret references (DPAPI file or environment; never the DB)
    // ------------------------------------------------------------------

    private static string SecretFolder => AppPaths.Data; // msc-<ref>.protected files in Data root, no folder

    private static string SafeRef(string secretRef)
        => new(secretRef.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());

    public static string EnvName(string secretRef)
        => "SHOUTECH_MSG_SECRET_" + new string(secretRef
            .Select(c => char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_').ToArray());

    public static bool SecretExists(string? secretRef)
        => !string.IsNullOrWhiteSpace(secretRef)
           && (Environment.GetEnvironmentVariable(EnvName(secretRef)) is { Length: > 0 }
               || File.Exists(Path.Combine(SecretFolder, "msc-" + SafeRef(secretRef) + ".protected")));

    public static string? ResolveSecret(string? secretRef)
    {
        if (string.IsNullOrWhiteSpace(secretRef)) return null;
        var env = Environment.GetEnvironmentVariable(EnvName(secretRef));
        if (!string.IsNullOrEmpty(env)) return env;
        var path = Path.Combine(SecretFolder, "msc-" + SafeRef(secretRef) + ".protected");
        if (!File.Exists(path)) return null;
        try
        {
            var plain = ProtectedData.Unprotect(
                File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or CryptographicException)
        {
            AppHost.Errors.Report(ErrorCodes.MsgSecretUnreadable, ex, "MsgSvc.ResolveSecret");
            return null;
        }
    }

    /// <summary>Stores a secret value DPAPI-protected on this device
    /// (CurrentUser). The database only ever sees the reference.</summary>
    public static void SaveSecret(string secretRef, string value)
    {
        Require(PermCat.Messaging.Manage);
        if (string.IsNullOrWhiteSpace(secretRef) || string.IsNullOrEmpty(value))
            throw new AppError(ErrorCodes.MsgSettingsInvalid,
                "A secret reference and value are both required.");
        Directory.CreateDirectory(SecretFolder);
        var protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(
            Path.Combine(SecretFolder, "msc-" + SafeRef(secretRef) + ".protected"), protectedBytes);
    }

    // ------------------------------------------------------------------
    // Settings persistence (every field has a consumer below)
    // ------------------------------------------------------------------

    public static async Task<Settings> LoadSettingsAsync(CancellationToken ct = default)
    {
        var rows = await QueryAsync(
            "SELECT * FROM msg_settings WHERE company_id = $company;",
            ct, ("$company", Company));
        if (rows.Count == 0) return Settings.Defaults;
        var r = rows[0];
        return new Settings(
            NullIfBlank(S(r, "smtp_host")), I(r, "smtp_port", 587),
            TextOr(S(r, "smtp_tls"), "StartTls"), NullIfBlank(S(r, "smtp_user")),
            NullIfBlank(S(r, "smtp_from")), NullIfBlank(S(r, "smtp_secret_ref")),
            NullIfBlank(S(r, "sms_endpoint")), NullIfBlank(S(r, "sms_secret_ref")),
            TextOr(S(r, "sms_auth_header"), "Authorization"), NullIfBlank(S(r, "sms_payload")),
            NullIfBlank(S(r, "wa_endpoint")), NullIfBlank(S(r, "wa_secret_ref")),
            TextOr(S(r, "wa_auth_header"), "Authorization"), NullIfBlank(S(r, "wa_payload")),
            NullIfBlank(S(r, "support_email")), TextOr(S(r, "alert_channel"), "NONE"),
            I(r, "alert_days_before", 3), I(r, "max_attempts", 6));
    }

    public static async Task SaveSettingsAsync(Settings settings, CancellationToken ct = default)
    {
        Require(PermCat.Messaging.Manage);
        ValidateSettings(settings);
        await ExecuteAsync("""
            INSERT INTO msg_settings
                (company_id, smtp_host, smtp_port, smtp_tls, smtp_user, smtp_from,
                 smtp_secret_ref, sms_endpoint, sms_secret_ref, sms_auth_header, sms_payload,
                 wa_endpoint, wa_secret_ref, wa_auth_header, wa_payload,
                 support_email, alert_channel, alert_days_before, max_attempts,
                 updated_by, updated_at)
            VALUES
                ($company,$host,$port,$tls,$user,$from,$smtpRef,$smsUrl,$smsRef,$smsHdr,$smsPay,
                 $waUrl,$waRef,$waHdr,$waPay,$support,$alert,$days,$max,$by,CURRENT_TIMESTAMP)
            ON CONFLICT(company_id) DO UPDATE SET
                smtp_host=excluded.smtp_host, smtp_port=excluded.smtp_port,
                smtp_tls=excluded.smtp_tls, smtp_user=excluded.smtp_user,
                smtp_from=excluded.smtp_from, smtp_secret_ref=excluded.smtp_secret_ref,
                sms_endpoint=excluded.sms_endpoint, sms_secret_ref=excluded.sms_secret_ref,
                sms_auth_header=excluded.sms_auth_header, sms_payload=excluded.sms_payload,
                wa_endpoint=excluded.wa_endpoint, wa_secret_ref=excluded.wa_secret_ref,
                wa_auth_header=excluded.wa_auth_header, wa_payload=excluded.wa_payload,
                support_email=excluded.support_email, alert_channel=excluded.alert_channel,
                alert_days_before=excluded.alert_days_before, max_attempts=excluded.max_attempts,
                updated_by=excluded.updated_by, updated_at=CURRENT_TIMESTAMP;
            """, ct,
            ("$company", Company), ("$host", NullIfBlank(settings.SmtpHost)),
            ("$port", settings.SmtpPort), ("$tls", settings.SmtpTls),
            ("$user", NullIfBlank(settings.SmtpUser)), ("$from", NullIfBlank(settings.SmtpFrom)),
            ("$smtpRef", NullIfBlank(settings.SmtpSecretRef)),
            ("$smsUrl", NullIfBlank(settings.SmsEndpoint)),
            ("$smsRef", NullIfBlank(settings.SmsSecretRef)),
            ("$smsHdr", TextOr(settings.SmsAuthHeader, "Authorization")),
            ("$smsPay", NullIfBlank(settings.SmsPayload)),
            ("$waUrl", NullIfBlank(settings.WaEndpoint)),
            ("$waRef", NullIfBlank(settings.WaSecretRef)),
            ("$waHdr", TextOr(settings.WaAuthHeader, "Authorization")),
            ("$waPay", NullIfBlank(settings.WaPayload)),
            ("$support", NullIfBlank(settings.SupportEmail)),
            ("$alert", settings.AlertChannel), ("$days", settings.AlertDaysBefore),
            ("$max", settings.MaxAttempts), ("$by", User));
        await AuditAsync(null, "SETTINGS_SAVED", null,
            $"smtp={settings.SmtpHost ?? "-"} sms={settings.SmsEndpoint ?? "-"} wa={settings.WaEndpoint ?? "-"}",
            ct);
    }

    // ------------------------------------------------------------------
    // Enqueue (permission + configured-provider gate, audit, dedupe)
    // ------------------------------------------------------------------

    public static async Task<long> EnqueueAsync(
        string channel, string recipient, string? subject, string body,
        string? templateKey = null, string? language = null,
        string? sourceKind = null, string? sourceRef = null, string? dedupeKey = null,
        string? attachmentName = null, string? attachmentMime = null,
        byte[]? attachmentData = null, bool requireSendPermission = true,
        CancellationToken ct = default)
    {
        if (requireSendPermission) Require(PermCat.Messaging.Send);
        channel = channel.Trim().ToUpperInvariant();
        if (!Channels.Contains(channel))
            throw new AppError(ErrorCodes.MsgChannelInvalid, $"Unknown channel '{channel}'.");
        var settings = await LoadSettingsAsync(ct);
        if (!IsConfigured(channel, settings, SecretExists))
            throw new AppError(ErrorCodes.MsgNotConfigured,
                $"{channel} is not configured. Open Messaging settings and configure the provider first.");
        if (channel == ChannelEmail && !IsValidEmail(recipient))
            throw new AppError(ErrorCodes.MsgRecipientInvalid, "Recipient email is invalid.");
        if (channel != ChannelEmail && !IsValidPhone(recipient))
            throw new AppError(ErrorCodes.MsgRecipientInvalid, "Recipient phone is invalid.");
        if (string.IsNullOrWhiteSpace(body))
            throw new AppError(ErrorCodes.MsgRecipientInvalid, "Message body is empty.");

        var ignore = DatabaseRuntime.IsPostgreSql()
            ? "ON CONFLICT (dedupe_key) DO NOTHING" : string.Empty;
        var insert = DatabaseRuntime.IsPostgreSql() ? "INSERT" : "INSERT OR IGNORE";
        var inserted = await QueryAsync($"""
            {insert} INTO outbound_messages
                (company_id, channel, recipient_address, subject, body, body_format,
                 status, max_attempts, dedupe_key, template_key, language_code,
                 source_kind, source_ref, created_by,
                 attachment_name, attachment_mime, attachment_data)
            VALUES
                ($company,$channel,$to,$subject,$body,'TEXT','QUEUED',$max,$dedupe,
                 $template,$lang,$srcKind,$srcRef,$by,$attName,$attMime,$attData)
            {ignore}
            RETURNING outbound_message_id AS id;
            """, ct,
            ("$company", Company), ("$channel", channel), ("$to", recipient.Trim()),
            ("$subject", NullIfBlank(subject)), ("$body", body),
            ("$max", settings.MaxAttempts), ("$dedupe", NullIfBlank(dedupeKey)),
            ("$template", NullIfBlank(templateKey)),
            ("$lang", NullIfBlank(language) ?? CurrentLanguage()),
            ("$srcKind", NullIfBlank(sourceKind)), ("$srcRef", NullIfBlank(sourceRef)),
            ("$by", User), ("$attName", NullIfBlank(attachmentName)),
            ("$attMime", NullIfBlank(attachmentMime)), ("$attData", attachmentData));
        var rows = inserted.Count > 0 ? inserted : await QueryAsync(
            "SELECT outbound_message_id AS id FROM outbound_messages WHERE dedupe_key = $dedupe;",
            ct, ("$dedupe", dedupeKey));
        var id = rows.Count > 0 ? Convert.ToInt64(rows[0]["id"] ?? 0, CultureInfo.InvariantCulture) : 0;
        await AuditAsync(id, "QUEUED", null, $"{channel} to {recipient.Trim()} ({sourceKind ?? "manual"})", ct);
        return id;
    }

    /// <summary>Renders a catalog template in the chosen language
    /// (default: live UI language) and queues it.</summary>
    public static async Task<long> EnqueueTemplateAsync(
        string channel, string recipient, string templateKey,
        IReadOnlyDictionary<string, string> values, string? language = null,
        string? sourceKind = null, string? sourceRef = null, string? dedupeKey = null,
        string? attachmentName = null, string? attachmentMime = null,
        byte[]? attachmentData = null, bool requireSendPermission = true,
        CancellationToken ct = default)
    {
        var lang = NullIfBlank(language) ?? CurrentLanguage();
        var subject = Render(TemplateText(templateKey, "Subject", lang), values);
        var body = Render(TemplateText(templateKey, "Body", lang), values);
        return await EnqueueAsync(channel, recipient,
            channel == ChannelEmail ? subject : null,
            channel == ChannelEmail ? body : subject + "\n" + body,
            templateKey, lang, sourceKind, sourceRef, dedupeKey,
            attachmentName, attachmentMime, attachmentData, requireSendPermission, ct);
    }

    public static string TemplateText(string templateKey, string part, string language)
        => AppHost.Localization.GetString(
            $"Messaging.Templates.{templateKey}.{part}", language,
            $"Messaging.Templates.{templateKey}.{part}");

    public static string CurrentLanguage()
    {
        try { return AppHost.Localization.GetCurrentLanguage(); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, ex, "MsgSvc.CurrentLanguage");
            return "en";
        }
    }

    // ------------------------------------------------------------------
    // Dispatcher core + production transports
    // ------------------------------------------------------------------

    /// <summary>One dispatch pass over due messages. A failure
    /// requeues with backoff until max attempts, then FAILED; every
    /// outcome is audited with a numbered error code. Offline simply
    /// means the transport throws and the queue waits.</summary>
    public static async Task<(int Sent, int Failed)> DispatchDueAsync(
        IStore store, ITransport transport, Settings settings, string company,
        string actor, Func<DateTimeOffset>? clock = null, CancellationToken ct = default)
    {
        var now = clock ?? (() => AppClock.UtcNowOffset);
        var due = await store.DueAsync(company, 50, ct);
        var sent = 0;
        var failed = 0;
        foreach (var message in due)
        {
            ct.ThrowIfCancellationRequested();
            if (!await store.ClaimAsync(message.Id, ct)) continue;
            try
            {
                var providerRef = await transport.SendAsync(settings, message, ct);
                await store.MarkSentAsync(message, providerRef, actor, ct);
                sent++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var attempts = message.AttemptCount + 1;
                var exhausted = attempts >= message.MaxAttempts;
                var code = ex is AppError appError ? appError.Code : ErrorCodes.MsgSendFailed;
                AppHost.Errors.Report(code, ex, "MsgSvc.Dispatch");
                await store.MarkFailedAsync(message, code, SafeDetail(ex),
                    now() + Backoff(attempts), exhausted, actor, ct);
                failed++;
            }
        }
        return (sent, failed);
    }

    /// <summary>Dispatch with the production store/transports.
    /// Requires MSG.SEND for a manual pass; the background loop
    /// passes requirePermission: false (system work, audited).</summary>
    public static async Task<(int Sent, int Failed)> DispatchNowAsync(
        bool requirePermission = true, CancellationToken ct = default)
    {
        if (requirePermission) Require(PermCat.Messaging.Send);
        var settings = await LoadSettingsAsync(ct);
        return await DispatchDueAsync(
            new DbStore(), new ProductionTransport(), settings, Company,
            requirePermission ? User : "system", null, ct);
    }

    private static CancellationTokenSource? _loopCts;

    /// <summary>Offline-first loop while the app runs: every minute,
    /// due messages dispatch; offline failures back off in-queue.
    /// The svc worker covers app-closed sending.</summary>
    public static void StartLoop()
    {
        if (_loopCts is not null) return;
        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(Company))
                        await DispatchNowAsync(requirePermission: false, token);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.MsgSendFailed, ex, "MsgSvc.Loop");
                }
                try { await Task.Delay(TimeSpan.FromMinutes(1), token); }
                catch (OperationCanceledException) { break; }
            }
        }, token);
    }

    private sealed class ProductionTransport : ITransport
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

        public async Task<string?> SendAsync(Settings settings, Outbound message, CancellationToken ct)
            => message.Channel switch
            {
                ChannelEmail => await SendEmailAsync(settings, message, ct),
                ChannelSms => await SendHttpAsync(settings.SmsEndpoint, settings.SmsSecretRef,
                    settings.SmsAuthHeader, settings.SmsPayload, message, ct),
                ChannelWhatsApp => await SendHttpAsync(settings.WaEndpoint, settings.WaSecretRef,
                    settings.WaAuthHeader, settings.WaPayload, message, ct),
                _ => throw new AppError(ErrorCodes.MsgChannelInvalid,
                    $"Unknown channel '{message.Channel}'.")
            };

        private static async Task<string?> SendEmailAsync(
            Settings settings, Outbound message, CancellationToken ct)
        {
            if (!IsConfigured(ChannelEmail, settings, SecretExists))
                throw new AppError(ErrorCodes.MsgNotConfigured, "Email (SMTP) is not configured.");
            using var mail = new MailMessage(settings.SmtpFrom!, message.Recipient)
            {
                Subject = message.Subject ?? string.Empty,
                Body = message.Body,
                IsBodyHtml = false,
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8
            };
            if (message.AttachmentData is { Length: > 0 })
            {
                var stream = new MemoryStream(message.AttachmentData);
                mail.Attachments.Add(new Attachment(stream,
                    message.AttachmentName ?? "attachment",
                    message.AttachmentMime ?? "application/octet-stream"));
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
                    ?? throw new AppError(ErrorCodes.MsgSecretUnreadable,
                        "SMTP secret reference cannot be resolved on this device.");
                smtp.Credentials = new NetworkCredential(settings.SmtpUser, secret);
            }
            await smtp.SendMailAsync(mail, ct);
            return null;
        }

        private static async Task<string?> SendHttpAsync(
            string? endpoint, string? secretRef, string authHeader, string? payloadTemplate,
            Outbound message, CancellationToken ct)
        {
            if (!IsUsableEndpoint(endpoint))
                throw new AppError(ErrorCodes.MsgNotConfigured,
                    $"{message.Channel} provider endpoint is not configured.");
            var payload = RenderPayload(
                string.IsNullOrWhiteSpace(payloadTemplate) ? DefaultPayload : payloadTemplate,
                message.Recipient, message.Subject ?? string.Empty, message.Body);
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = content };
            if (!string.IsNullOrWhiteSpace(secretRef))
            {
                var secret = ResolveSecret(secretRef)
                    ?? throw new AppError(ErrorCodes.MsgSecretUnreadable,
                        $"{message.Channel} secret reference cannot be resolved on this device.");
                var header = string.IsNullOrWhiteSpace(authHeader) ? "Authorization" : authHeader.Trim();
                var value = header.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                    && !secret.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    && !secret.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
                    ? "Bearer " + secret : secret;
                request.Headers.TryAddWithoutValidation(header, value);
            }
            using var response = await Http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new AppError(ErrorCodes.MsgProviderRejected,
                    $"{message.Channel} provider returned HTTP {(int)response.StatusCode}: {Truncate(text, 300)}");
            return ProviderRef(text);
        }

        /// <summary>Best-effort provider message id from a JSON
        /// response (id / message_id / messageId); never required.</summary>
        internal static string? ProviderRef(string responseText)
        {
            try
            {
                using var doc = JsonDocument.Parse(responseText);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                foreach (var name in new[] { "id", "message_id", "messageId" })
                    if (doc.RootElement.TryGetProperty(name, out var value)
                        && value.ValueKind == JsonValueKind.String)
                        return value.GetString();
                return null;
            }
            catch (JsonException) { return null; }
        }
    }

    private sealed class DbStore : IStore
    {
        public async Task<IReadOnlyList<Outbound>> DueAsync(
            string company, int limit, CancellationToken ct)
        {
            // Recover claims abandoned by a crash (15-minute lease,
            // the svc worker's rule), then take due rows for this
            // company on messaging channels only (webhooks belong to
            // the POS-sync/svc path).
            var recover = DatabaseRuntime.IsPostgreSql()
                ? "UPDATE outbound_messages SET status='QUEUED', next_attempt_at=CURRENT_TIMESTAMP, updated_at=CURRENT_TIMESTAMP WHERE status='SENDING' AND updated_at <= CURRENT_TIMESTAMP - INTERVAL '15 minutes' AND channel IN ('EMAIL','SMS','WHATSAPP')"
                : "UPDATE outbound_messages SET status='QUEUED', next_attempt_at=CURRENT_TIMESTAMP, updated_at=CURRENT_TIMESTAMP WHERE status='SENDING' AND updated_at <= datetime('now','-15 minutes') AND channel IN ('EMAIL','SMS','WHATSAPP')";
            await ExecuteAsync(recover, ct);
            var rows = await QueryAsync($"""
                SELECT outbound_message_id, channel, recipient_address, subject, body,
                       attempt_count, max_attempts, attachment_name, attachment_mime, attachment_data
                FROM outbound_messages
                WHERE company_id = $company AND status = 'QUEUED'
                  AND channel IN ('EMAIL','SMS','WHATSAPP')
                  AND next_attempt_at <= CURRENT_TIMESTAMP
                ORDER BY next_attempt_at, outbound_message_id LIMIT {Math.Clamp(limit, 1, 200)};
                """, ct, ("$company", company));
            return rows.Select(r => new Outbound(
                Convert.ToInt64(r["outbound_message_id"] ?? 0, CultureInfo.InvariantCulture),
                company, S(r, "channel"), S(r, "recipient_address"),
                NullIfBlank(S(r, "subject")), S(r, "body"),
                I(r, "attempt_count", 0), I(r, "max_attempts", 6),
                NullIfBlank(S(r, "attachment_name")), NullIfBlank(S(r, "attachment_mime")),
                r.TryGetValue("attachment_data", out var data) ? data as byte[] : null)).ToList();
        }

        public async Task<bool> ClaimAsync(long id, CancellationToken ct)
            => await ExecuteAsync(
                "UPDATE outbound_messages SET status='SENDING', updated_at=CURRENT_TIMESTAMP WHERE outbound_message_id=$id AND status='QUEUED';",
                ct, ("$id", id)) == 1;

        public async Task MarkSentAsync(Outbound message, string? providerRef, string actor, CancellationToken ct)
        {
            await ExecuteAsync("""
                UPDATE outbound_messages SET status='SENT', sent_at=CURRENT_TIMESTAMP,
                    attempt_count=attempt_count+1, last_error=NULL, error_code=NULL,
                    provider_ref=$ref, updated_at=CURRENT_TIMESTAMP
                WHERE outbound_message_id=$id;
                """, ct, ("$ref", NullIfBlank(providerRef)), ("$id", message.Id));
            await AuditAsync(message.Id, "SENT", null,
                $"{message.Channel} to {message.Recipient}", ct, actor);
        }

        public async Task MarkFailedAsync(Outbound message, string errorCode, string detail,
            DateTimeOffset nextAttemptUtc, bool exhausted, string actor, CancellationToken ct)
        {
            var next = DatabaseRuntime.IsPostgreSql()
                ? nextAttemptUtc
                : (object)nextAttemptUtc.UtcDateTime.ToString(
                    "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            await ExecuteAsync("""
                UPDATE outbound_messages SET status=$status, attempt_count=attempt_count+1,
                    next_attempt_at=$next, last_error=$error, error_code=$code,
                    updated_at=CURRENT_TIMESTAMP
                WHERE outbound_message_id=$id;
                """, ct, ("$status", exhausted ? "FAILED" : "QUEUED"), ("$next", next),
                ("$error", Truncate(detail, 950)), ("$code", errorCode), ("$id", message.Id));
            await AuditAsync(message.Id, exhausted ? "FAILED" : "RETRY", errorCode,
                Truncate(detail, 500), ct, actor);
        }
    }

    // ------------------------------------------------------------------
    // Queue view / retry
    // ------------------------------------------------------------------

    public static async Task<IReadOnlyList<QueueRow>> ListQueueAsync(
        int limit = 200, CancellationToken ct = default)
    {
        if (!CanView(AppHost.Permissions.Has))
            throw new AppError(ErrorCodes.PermissionDenied, "Missing permission: MSG.VIEW.");
        var rows = await QueryAsync($"""
            SELECT outbound_message_id, channel, recipient_address, subject, status,
                   attempt_count, max_attempts, CAST(created_at AS TEXT) AS created_at,
                   last_error, source_kind, source_ref, error_code
            FROM outbound_messages
            WHERE company_id = $company AND channel IN ('EMAIL','SMS','WHATSAPP')
            ORDER BY outbound_message_id DESC LIMIT {Math.Clamp(limit, 1, 500)};
            """, ct, ("$company", Company));
        return rows.Select(r => new QueueRow(
            Convert.ToInt64(r["outbound_message_id"] ?? 0, CultureInfo.InvariantCulture),
            S(r, "channel"), S(r, "recipient_address"), NullIfBlank(S(r, "subject")),
            S(r, "status"), I(r, "attempt_count", 0), I(r, "max_attempts", 6),
            S(r, "created_at"), NullIfBlank(S(r, "last_error")),
            NullIfBlank(S(r, "source_kind")), NullIfBlank(S(r, "source_ref")),
            NullIfBlank(S(r, "error_code")))).ToList();
    }

    public static async Task<int> RetryFailedAsync(CancellationToken ct = default)
    {
        Require(PermCat.Messaging.Send);
        var count = await ExecuteAsync("""
            UPDATE outbound_messages SET status='QUEUED', attempt_count=0,
                next_attempt_at=CURRENT_TIMESTAMP, updated_at=CURRENT_TIMESTAMP
            WHERE company_id=$company AND status='FAILED'
              AND channel IN ('EMAIL','SMS','WHATSAPP');
            """, ct, ("$company", Company));
        await AuditAsync(null, "RETRY_FAILED", null, $"{count} message(s) requeued", ct);
        return count;
    }

    // ------------------------------------------------------------------
    // Consumers
    // ------------------------------------------------------------------

    /// <summary>Scheduled-report delivery: queues one email per
    /// recipient with the generated file attached. Called by
    /// RptSch.ApproveOutboxAsync inside its approval; an
    /// unconfigured provider refuses (MSG-8801) so approval never
    /// fakes a send.</summary>
    public static async Task<int> QueueReportDeliveryAsync(
        string reportName, IReadOnlyList<string> recipients,
        string? attachmentName, byte[]? attachmentData, string sourceRef,
        CancellationToken ct = default)
    {
        var queued = 0;
        foreach (var recipient in recipients.Where(IsValidEmail))
        {
            await EnqueueTemplateAsync(ChannelEmail, recipient, "ReportReady",
                new Dictionary<string, string>
                {
                    ["company"] = CompanyName,
                    ["report"] = reportName
                },
                sourceKind: "REPORT", sourceRef: sourceRef,
                dedupeKey: $"report:{sourceRef}:{recipient.Trim().ToLowerInvariant()}",
                attachmentName: attachmentName,
                attachmentMime: attachmentName?.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) == true
                    ? "application/pdf"
                    : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                attachmentData: attachmentData,
                requireSendPermission: false, ct: ct);
            queued++;
        }
        if (queued == 0)
            throw new AppError(ErrorCodes.MsgRecipientInvalid,
                "The schedule has no valid recipient email address.");
        return queued;
    }

    /// <summary>Support-ticket sending: queues the ticket to the
    /// configured support address. Returns false when email or the
    /// support address is not configured — the ticket then stays in
    /// the local register and the window says so.</summary>
    public static async Task<bool> QueueSupportTicketAsync(
        string ticketNo, string subject, string body, string? contactEmail,
        CancellationToken ct = default)
    {
        var settings = await LoadSettingsAsync(ct);
        if (!IsValidEmail(settings.SupportEmail)
            || !IsConfigured(ChannelEmail, settings, SecretExists))
            return false;
        await EnqueueTemplateAsync(ChannelEmail, settings.SupportEmail!, "SupportTicket",
            new Dictionary<string, string>
            {
                ["company"] = CompanyName,
                ["ticket"] = ticketNo,
                ["subject"] = subject,
                ["body"] = body,
                ["contact"] = contactEmail ?? string.Empty
            },
            sourceKind: "SUPPORT", sourceRef: ticketNo,
            dedupeKey: $"support:{Company}:{ticketNo}",
            requireSendPermission: false, ct: ct);
        return true;
    }

    /// <summary>Installment due alerts on the optional channel from
    /// settings. Deduped per schedule row + due date + channel, so
    /// pressing the button (or a future loop) never double-sends.</summary>
    public static async Task<int> QueueInstallmentAlertsAsync(CancellationToken ct = default)
    {
        Require(PermCat.Messaging.Send);
        var settings = await LoadSettingsAsync(ct);
        var channel = settings.AlertChannel;
        if (channel == "NONE" || !IsConfigured(channel, settings, SecretExists))
            throw new AppError(ErrorCodes.MsgNotConfigured,
                "Installment alerts are off or their channel is not configured in Messaging settings.");
        var until = AppClock.Today.AddDays(settings.AlertDaysBefore)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var rows = await QueryAsync("""
            SELECT s.id AS schedule_id, s.due_date, s.amount, s.paid_amount,
                   i.party_code, p.name_en, p.email, p.mobile, p.phone
            FROM installment_schedule s
            INNER JOIN installments i ON i.id = s.installment_id
            LEFT JOIN parties p ON p.company_id = s.company_id
                AND p.code = i.party_code AND CAST(p.is_deleted AS TEXT) IN ('0','false')
            WHERE s.company_id = $company
              AND CAST(s.due_date AS TEXT) <= $until
              AND s.amount > COALESCE(s.paid_amount, 0)
              AND LOWER(COALESCE(s.status,'')) NOT IN ('paid','cancelled','closed')
              AND LOWER(COALESCE(i.status,'')) NOT IN ('cancelled','closed')
              AND CAST(i.is_deleted AS TEXT) IN ('0','false')
            ORDER BY s.due_date LIMIT 500;
            """, ct, ("$company", Company), ("$until", until));
        var queued = 0;
        foreach (var r in rows)
        {
            var recipient = channel == ChannelEmail
                ? S(r, "email")
                : TextOr(S(r, "mobile"), S(r, "phone"));
            if (channel == ChannelEmail ? !IsValidEmail(recipient) : !IsValidPhone(recipient))
                continue;
            var due = S(r, "due_date");
            if (due.Length > 10) due = due[..10];
            var remaining = Dec(r, "amount") - Dec(r, "paid_amount");
            await EnqueueTemplateAsync(channel, recipient, "InstallmentDue",
                new Dictionary<string, string>
                {
                    ["company"] = CompanyName,
                    ["party"] = TextOr(S(r, "name_en"), S(r, "party_code")),
                    ["amount"] = remaining.ToString("N2", CultureInfo.InvariantCulture),
                    ["due"] = due
                },
                sourceKind: "INSTALLMENT", sourceRef: S(r, "schedule_id"),
                dedupeKey: $"inst:{S(r, "schedule_id")}:{due}:{channel}",
                ct: ct);
            queued++;
        }
        return queued;
    }

    /// <summary>Invoice/voucher send-to-party: finds the document
    /// (sales/purchase invoice or receipt/payment voucher), resolves
    /// the party's contact, and queues on the first configured
    /// channel that has an address (email, then WhatsApp, then SMS).
    /// Returns the channel and recipient actually queued.</summary>
    public static async Task<(string Channel, string Recipient)> QueueDocumentAsync(
        string docKind, string docNo, CancellationToken ct = default)
    {
        Require(PermCat.Messaging.Send);
        var doc = await FindDocumentAsync(docKind, docNo, ct)
            ?? throw new AppError(ErrorCodes.MsgRecipientInvalid,
                $"Document {docKind} {docNo} was not found in this company.");
        var settings = await LoadSettingsAsync(ct);
        var candidates = new[]
        {
            (ChannelEmail, doc.Email),
            (ChannelWhatsApp, doc.Phone),
            (ChannelSms, doc.Phone)
        };
        foreach (var (channel, recipient) in candidates)
        {
            var valid = channel == ChannelEmail ? IsValidEmail(recipient) : IsValidPhone(recipient);
            if (!valid || !IsConfigured(channel, settings, SecretExists)) continue;
            var isVoucher = docKind.Trim().ToUpperInvariant() is "RCV" or "PAY" or "VCH-RCV" or "VCH-PAY";
            await EnqueueTemplateAsync(channel, recipient!,
                isVoucher ? "Voucher" : "Invoice",
                new Dictionary<string, string>
                {
                    ["company"] = CompanyName,
                    ["party"] = doc.Party,
                    ["doc"] = docNo,
                    ["date"] = doc.Date,
                    ["total"] = doc.Total.ToString("N2", CultureInfo.InvariantCulture),
                    ["currency"] = doc.Currency
                },
                sourceKind: isVoucher ? "VOUCHER" : "INVOICE",
                sourceRef: $"{docKind}:{docNo}", ct: ct);
            return (channel, recipient!);
        }
        throw new AppError(ErrorCodes.MsgNotConfigured,
            "No configured channel can reach this party: configure Email/SMS/WhatsApp in Messaging settings and check the party card contact.");
    }

    private sealed record DocInfo(
        string Party, string Date, decimal Total, string Currency,
        string? Email, string? Phone);

    private static async Task<DocInfo?> FindDocumentAsync(
        string docKind, string docNo, CancellationToken ct)
    {
        var kind = docKind.Trim().ToUpperInvariant() switch
        {
            "VCH-RCV" => "RCV",
            "VCH-PAY" => "PAY",
            var k => k
        };
        if (kind is "RCV" or "PAY")
        {
            var vouchers = await QueryAsync("""
                SELECT v.party_code, v.amount, v.currency_code,
                       CAST(j.entry_date AS TEXT) AS doc_date,
                       p.name_en, p.email, p.mobile, p.phone
                FROM voucher_party_links v
                LEFT JOIN journal_entries j ON j.journal_entry_id = v.journal_entry_id
                LEFT JOIN parties p ON p.company_id = v.company_id
                    AND p.code = v.party_code AND p.kind = v.party_kind
                    AND CAST(p.is_deleted AS TEXT) IN ('0','false')
                WHERE v.company_id = $company AND v.doc_kind = $kind AND v.doc_no = $no
                LIMIT 1;
                """, ct, ("$company", Company), ("$kind", kind), ("$no", docNo));
            if (vouchers.Count == 0) return null;
            var v = vouchers[0];
            return new DocInfo(TextOr(S(v, "name_en"), S(v, "party_code")),
                ShortDate(S(v, "doc_date")), Dec(v, "amount"),
                TextOr(S(v, "currency_code"), string.Empty),
                NullIfBlank(S(v, "email")),
                NullIfBlank(TextOr(S(v, "mobile"), S(v, "phone"))));
        }
        foreach (var table in new[] { "sales_documents", "purchase_documents" })
        {
            var docs = await QueryAsync($"""
                SELECT d.party_code, d.party_name, CAST(d.doc_date AS TEXT) AS doc_date,
                       d.grand_total, d.currency_code, p.name_en, p.email, p.mobile, p.phone
                FROM {table} d
                LEFT JOIN parties p ON p.company_id = d.company_id
                    AND p.code = d.party_code
                    AND CAST(p.is_deleted AS TEXT) IN ('0','false')
                WHERE d.company_id = $company AND d.doc_kind = $kind AND d.doc_no = $no
                  AND CAST(d.is_deleted AS TEXT) IN ('0','false')
                LIMIT 1;
                """, ct, ("$company", Company), ("$kind", kind), ("$no", docNo));
            if (docs.Count == 0) continue;
            var d = docs[0];
            return new DocInfo(
                TextOr(S(d, "party_name"), TextOr(S(d, "name_en"), S(d, "party_code"))),
                ShortDate(S(d, "doc_date")), Dec(d, "grand_total"),
                TextOr(S(d, "currency_code"), string.Empty),
                NullIfBlank(S(d, "email")),
                NullIfBlank(TextOr(S(d, "mobile"), S(d, "phone"))));
        }
        return null;
    }

    // ------------------------------------------------------------------
    // Plumbing
    // ------------------------------------------------------------------

    private static void Require(string permission)
    {
        if (!AppHost.Permissions.Has(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"Missing permission: {permission}.");
    }

    private static async Task AuditAsync(long? messageId, string evt, string? errorCode,
        string detail, CancellationToken ct, string? actor = null)
    {
        try
        {
            await ExecuteAsync("""
                INSERT INTO msg_audit (company_id, message_id, event, error_code, detail, actor)
                VALUES ($company,$id,$event,$code,$detail,$actor);
                """, ct, ("$company", Company), ("$id", messageId), ("$event", evt),
                ("$code", NullIfBlank(errorCode)), ("$detail", Truncate(detail, 900)),
                ("$actor", actor ?? User));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "MsgSvc.Audit");
        }
    }

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new AppError(ErrorCodes.DatabaseConnectionFailed,
                "No company database is open.");
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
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

    private static async Task<List<Dictionary<string, object?>>> QueryAsync(
        string sql, CancellationToken ct, params (string, object?)[] parameters)
    {
        await using var connection = Open();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) Add(command, name, value);
        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    private static async Task<int> ExecuteAsync(
        string sql, CancellationToken ct, params (string, object?)[] parameters)
    {
        await using var connection = Open();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static string S(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var value) && value is not null
            ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
            : string.Empty;

    private static int I(Dictionary<string, object?> row, string key, int fallback)
        => row.TryGetValue(key, out var value) && value is not null
            ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : fallback;

    private static decimal Dec(Dictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var value) && value is not null
            ? Convert.ToDecimal(value, CultureInfo.InvariantCulture) : 0m;

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string TextOr(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string ShortDate(string value)
        => value.Length > 10 ? value[..10] : value;

    private static string Truncate(string value, int max)
        => value.Length > max ? value[..max] : value;

    /// <summary>Error detail for queue/audit: message only, never a
    /// secret (secrets are never put into exception text).</summary>
    private static string SafeDetail(Exception ex) => Truncate(ex.Message, 900);
}
