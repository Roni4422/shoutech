using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Services;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>Messaging guards (migration 213): queue dispatch with
/// retry/backoff and audit through a fake store/transport (tests
/// only — production transports are SMTP/HTTP in MsgSvc and the svc
/// worker), template rendering + four-language catalog parity,
/// permission predicates, configured-provider honesty, payload
/// escaping, and consumer wiring (scheduled reports, support,
/// installments, document send).</summary>
public sealed class MsgT
{
    private sealed class FakeStore : MsgSvc.IStore
    {
        public List<MsgSvc.Outbound> Due { get; } = new();
        public List<string> Events { get; } = new();
        public HashSet<long> Claimed { get; } = new();

        public Task<IReadOnlyList<MsgSvc.Outbound>> DueAsync(
            string company, int limit, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<MsgSvc.Outbound>>(Due.Take(limit).ToList());

        public Task<bool> ClaimAsync(long id, CancellationToken ct)
            => Task.FromResult(Claimed.Add(id));

        public Task MarkSentAsync(MsgSvc.Outbound message, string? providerRef,
            string actor, CancellationToken ct)
        {
            Events.Add($"SENT:{message.Id}:{providerRef}:{actor}");
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(MsgSvc.Outbound message, string errorCode,
            string detail, DateTimeOffset nextAttemptUtc, bool exhausted,
            string actor, CancellationToken ct)
        {
            Events.Add($"{(exhausted ? "FAILED" : "RETRY")}:{message.Id}:{errorCode}:{nextAttemptUtc:O}");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTransport : MsgSvc.ITransport
    {
        private readonly Func<MsgSvc.Outbound, string?> _behavior;
        public List<long> Sent { get; } = new();
        public FakeTransport(Func<MsgSvc.Outbound, string?> behavior) => _behavior = behavior;

        public Task<string?> SendAsync(MsgSvc.Settings settings, MsgSvc.Outbound message,
            CancellationToken ct)
        {
            var result = _behavior(message);
            Sent.Add(message.Id);
            return Task.FromResult(result);
        }
    }

    private static MsgSvc.Outbound Msg(long id, int attempts = 0, int max = 6)
        => new(id, "C1", MsgSvc.ChannelEmail, "a@b.example", "Hi", "Body",
            attempts, max, null, null, null);

    [Fact]
    public async Task Dispatch_SendsDue_AndAudits()
    {
        var store = new FakeStore();
        store.Due.Add(Msg(1));
        store.Due.Add(Msg(2));
        var transport = new FakeTransport(m => "prov-" + m.Id);
        var (sent, failed) = await MsgSvc.DispatchDueAsync(
            store, transport, MsgSvc.Settings.Defaults, "C1", "tester");
        Assert.Equal(2, sent);
        Assert.Equal(0, failed);
        Assert.Equal(new[] { "SENT:1:prov-1:tester", "SENT:2:prov-2:tester" }, store.Events);
    }

    [Fact]
    public async Task Dispatch_FailureRequeuesWithBackoff_ThenExhausts()
    {
        var store = new FakeStore();
        store.Due.Add(Msg(1, attempts: 0, max: 6));
        store.Due.Add(Msg(2, attempts: 5, max: 6));
        var transport = new FakeTransport(
            _ => throw new AppError(ErrorCodes.MsgProviderRejected, "HTTP 400"));
        var now = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var (sent, failed) = await MsgSvc.DispatchDueAsync(
            store, transport, MsgSvc.Settings.Defaults, "C1", "tester", () => now);
        Assert.Equal(0, sent);
        Assert.Equal(2, failed);
        // Attempt 1 backs off 2 minutes; attempt 6 exhausts.
        Assert.Contains($"RETRY:1:{ErrorCodes.MsgProviderRejected}:{now.AddMinutes(2):O}",
            store.Events);
        Assert.Contains(store.Events, e => e.StartsWith(
            $"FAILED:2:{ErrorCodes.MsgProviderRejected}:", StringComparison.Ordinal));
        Assert.Equal(TimeSpan.FromMinutes(2), MsgSvc.Backoff(1));
        Assert.Equal(TimeSpan.FromHours(6), MsgSvc.Backoff(20));
    }

    [Fact]
    public void Templates_Render_AndPayloadEscapes()
    {
        var rendered = MsgSvc.Render("Invoice {doc} for {{party}} total {{total}}",
            new Dictionary<string, string> { ["party"] = "Acme", ["total"] = "10.00" });
        Assert.Equal("Invoice {doc} for Acme total 10.00", rendered);
        var payload = MsgSvc.RenderPayload(
            MsgSvc.DefaultPayload, "+123", "s", "a \"quoted\" \\ body");
        using var doc = JsonDocument.Parse(payload);
        Assert.Equal("a \"quoted\" \\ body", doc.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public void Configured_RequiresEndpointAndResolvableSecret()
    {
        var defaults = MsgSvc.Settings.Defaults;
        Assert.False(MsgSvc.IsConfigured(MsgSvc.ChannelEmail, defaults, _ => true));
        Assert.False(MsgSvc.IsConfigured(MsgSvc.ChannelSms, defaults, _ => true));
        var smtp = defaults with
        {
            SmtpHost = "mail.example.com", SmtpFrom = "erp@example.com", SmtpUser = "erp"
        };
        Assert.False(MsgSvc.IsConfigured(MsgSvc.ChannelEmail, smtp, _ => false));
        Assert.True(MsgSvc.IsConfigured(MsgSvc.ChannelEmail, smtp, _ => true));
        var sms = defaults with { SmsEndpoint = "http://provider.example.com/send" };
        Assert.False(MsgSvc.IsConfigured(MsgSvc.ChannelSms, sms, _ => true));
        sms = defaults with { SmsEndpoint = "https://provider.example.com/send" };
        Assert.True(MsgSvc.IsConfigured(MsgSvc.ChannelSms, sms, _ => true));
        Assert.Throws<AppError>(() => MsgSvc.ValidateSettings(
            defaults with { SmsPayload = "{\"x\":1}" }));
    }

    [Fact]
    public void Permissions_GateManageSendView()
    {
        Assert.True(MsgSvc.CanManage(p => p == PermCat.Messaging.Manage));
        Assert.False(MsgSvc.CanManage(p => p == PermCat.Messaging.Send));
        Assert.True(MsgSvc.CanSend(p => p == PermCat.Messaging.Send));
        Assert.False(MsgSvc.CanSend(p => p == PermCat.Messaging.View));
        Assert.True(MsgSvc.CanView(p => p == PermCat.Messaging.View));
        Assert.False(MsgSvc.CanView(_ => false));
    }

    [Fact]
    public void Catalogs_HaveMessagingUiAndTemplatesInFourLanguages()
    {
        var root = FindRepoRoot();
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(
                Path.Combine(root, "app", "Resources", "Lang", lang + ".json")));
            var messaging = doc.RootElement.GetProperty("Messaging");
            foreach (var key in new[]
                     {
                         "Title", "NotConfigured", "SmtpHost", "SmsEndpoint",
                         "WaEndpoint", "SaveSettings", "Queue", "SendNow"
                     })
                Assert.False(string.IsNullOrWhiteSpace(
                    messaging.GetProperty(key).GetString()), $"{lang}: Messaging.{key}");
            var templates = messaging.GetProperty("Templates");
            foreach (var template in MsgSvc.TemplateKeys)
                foreach (var part in new[] { "Subject", "Body" })
                {
                    var text = templates.GetProperty(template).GetProperty(part).GetString();
                    Assert.False(string.IsNullOrWhiteSpace(text),
                        $"{lang}: template {template}.{part}");
                    Assert.DoesNotContain(text!, c => c is >= '\u0660' and <= '\u0669');
                }
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement
                .GetProperty("Tools").GetProperty("Messaging").GetString()));
            using var errors = JsonDocument.Parse(File.ReadAllText(
                Path.Combine(root, "app", "Resources", "Errors", lang + ".json")));
            foreach (var code in new[]
                     {
                         ErrorCodes.MsgNotConfigured, ErrorCodes.MsgRecipientInvalid,
                         ErrorCodes.MsgSettingsInvalid, ErrorCodes.MsgSendFailed,
                         ErrorCodes.MsgProviderRejected, ErrorCodes.MsgSecretUnreadable,
                         ErrorCodes.MsgChannelInvalid
                     })
                Assert.False(string.IsNullOrWhiteSpace(
                    errors.RootElement.GetProperty(code).GetProperty("message").GetString()),
                    $"{lang}: {code}");
        }
    }

    [Fact]
    public void Migration207_AndConsumersAreWired_NoSecretColumns()
    {
        var root = FindRepoRoot();
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var bundle = File.ReadAllText(
                Path.Combine(root, "dba", "mig", provider, "sys.sql"));
            Assert.Contains("213_messaging.sql", bundle);
            Assert.Contains("CREATE TABLE IF NOT EXISTS msg_settings", bundle);
            Assert.Contains("CREATE TABLE IF NOT EXISTS msg_audit", bundle);
            Assert.Contains("'WHATSAPP'", bundle);
            Assert.Contains("'MSG.MANAGE'", bundle);
            var settings = bundle[(bundle.IndexOf("msg_settings", StringComparison.Ordinal))..];
            settings = settings[..settings.IndexOf("msg_audit", StringComparison.Ordinal)];
            Assert.DoesNotContain("password", settings, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secret_ref", settings);
        }
        Assert.Contains("QueueReportDeliveryAsync", File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "RptSch.cs")));
        Assert.Contains("QueueSupportTicketAsync", File.ReadAllText(
            Path.Combine(root, "app", "Views", "SupportWin.cs")));
        Assert.Contains("QueueInstallmentAlertsAsync", File.ReadAllText(
            Path.Combine(root, "app", "Views", "MsgWin.cs")));
        Assert.Contains("QueueDocumentAsync", File.ReadAllText(
            Path.Combine(root, "app", "Views", "DocSearchWin.cs")));
        Assert.Contains("case \"Tools.Messaging\": Show(new MsgWin()",
            File.ReadAllText(Path.Combine(root, "app", "SvcApp", "RibbonNav.cs")));
        Assert.Contains("DispatchMessagingAsync", File.ReadAllText(
            Path.Combine(root, "svc", "OutMWr.cs")));
        var svc = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "MsgSvc.cs"));
        Assert.DoesNotContain(svc, c => c is >= '\u0600' and <= '\u06FF');
        Assert.Contains("ProtectedData.Protect", svc);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
               && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
               ?? throw new InvalidOperationException("repo root not found");
    }
}
