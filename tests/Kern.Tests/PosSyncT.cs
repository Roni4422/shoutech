using System;
using System.IO;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class PosSyncT
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(9, 60)]
    public void BackoffDoublesAndCaps(int attempt, int minutes) =>
        Assert.Equal(minutes, PosSyncEngine.BackoffMinutes(attempt));

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, true)]
    [InlineData(204, true)]
    [InlineData(409, true)] // duplicate idempotency key per receiver contract
    [InlineData(400, false)]
    [InlineData(500, false)]
    public void AcceptedStatuses(int status, bool expected) =>
        Assert.Equal(expected, PosSyncEngine.IsAccepted(status));

    [Theory]
    [InlineData(400, true)]
    [InlineData(401, true)]
    [InlineData(403, true)]
    [InlineData(404, true)]
    [InlineData(422, true)]
    [InlineData(408, false)]
    [InlineData(429, false)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    public void PermanentFailureStatuses(int status, bool expected) =>
        Assert.Equal(expected, PosSyncEngine.IsPermanentFailure(status));

    [Fact]
    public void SignatureVector_BindsTimestampKeyAndBody()
    {
        // Independently computed HMAC-SHA256 vector (secret
        // "test-secret" over "1766000000.attempt-1.{\"schemaVersion\":1}").
        Assert.Equal(
            "sha256=e6e6e2ce72fd6b5cf1b783c01231cc17468bd13b40a3388ce4a950e4434b1698",
            PosSyncEngine.ComputeSignatureHeaderValue(
                "test-secret", 1766000000, "attempt-1", "{\"schemaVersion\":1}"));
        // Replay under a fresh key or later timestamp must not verify.
        Assert.NotEqual(
            PosSyncEngine.ComputeSignatureHeaderValue("test-secret", 1766000000, "attempt-1", "{}"),
            PosSyncEngine.ComputeSignatureHeaderValue("test-secret", 1766000000, "attempt-2", "{}"));
        Assert.NotEqual(
            PosSyncEngine.ComputeSignatureHeaderValue("test-secret", 1766000000, "attempt-1", "{}"),
            PosSyncEngine.ComputeSignatureHeaderValue("test-secret", 1766000300, "attempt-1", "{}"));
        Assert.Equal("SHOUTECH_POS_SYNC_SECRET", PosSyncEngine.SecretEnvironmentVariable);
    }

    [Fact]
    public void VerifySignature_FreshOnlyAndConstantShape()
    {
        var header = PosSyncEngine.ComputeSignatureHeaderValue(
            "test-secret", 1766000000, "master", "company=001&since=");
        Assert.True(PosSyncEngine.VerifySignature(
            "test-secret", 1766000000, "master", "company=001&since=", header, 1766000100));
        // Stale timestamp (replay) and tampered body are refused.
        Assert.False(PosSyncEngine.VerifySignature(
            "test-secret", 1766000000, "master", "company=001&since=", header, 1766001000));
        Assert.False(PosSyncEngine.VerifySignature(
            "test-secret", 1766000000, "master", "company=002&since=", header, 1766000100));
        Assert.False(PosSyncEngine.VerifySignature(
            "test-secret", 1766000000, "master", "company=001&since=", null, 1766000100));
    }

    [Theory]
    [InlineData("https://main-branch:7443/sync/pos", "https://main-branch:7443")]
    [InlineData("https://example.com/erp/sync/pos", "https://example.com/erp")]
    [InlineData("http://main-branch:7443/sync/pos", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void DeriveSyncBaseUrlCases(string? url, string? expected) =>
        Assert.Equal(expected, PosSyncEngine.DeriveSyncBaseUrl(url));

    [Fact]
    public void CentralReceiverIsBuiltSecureAndWired()
    {
        var root = FindRepoRoot();
        var api = File.ReadAllText(Path.Combine(root, "svc", "SyncApi.cs"));
        Assert.Contains("MapPost(\"/sync/pos\"", api);
        Assert.Contains("MapGet(\"/sync/master\"", api);
        Assert.Contains("MapGet(\"/sync/report\"", api);
        Assert.Contains("FixedTimeEquals", api);
        Assert.Contains("MinSecretLength = 32", api);
        Assert.Contains("Status409Conflict", api);
        Assert.Contains("sync_received", api);
        // Both routes + public-port warning gate + per-branch keys.
        Assert.Contains("SHOUTECH_SYNC_BRANCH_KEYS", api);
        Assert.Contains("SHOUTECH_SYNC_PUBLIC_ACK", api);
        Assert.Contains("LogPublicPortWarning", api);
        Assert.Contains("IsPublicBind", api);
        Assert.Contains("ParseBranchKeys", api);
        var program = File.ReadAllText(Path.Combine(root, "svc", "Program.cs"));
        Assert.Contains("AddHostedService<SyncApiService>()", program);
        var engine = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PosSync.cs"));
        Assert.Contains("PullMasterAsync", engine);
        Assert.Contains("GetConsolidatedReportJsonAsync", engine);
        Assert.Contains("sync_master_state", engine);
    }

    [Fact]
    public void BranchSecuritySpecsAreEnforcedAndDocumented()
    {
        // Man 2026-12-25: SMB encryption+signing, no guest SMB; VPN
        // MFA/2FA, strong unique per-branch passwords/keys, rate
        // limit/lockout, never PPTP, L2TP not a default, Windows or
        // router VPN only (no downloaded apps).
        var root = FindRepoRoot();
        var api = File.ReadAllText(Path.Combine(root, "svc", "SyncApi.cs"));
        Assert.Contains("LogBranchSecurityGuidance", api);
        Assert.Contains("MFA/2FA", api);
        Assert.Contains("SMB encryption and signing are required", api);
        Assert.Contains("never PPTP", api);
        Assert.Contains("keys.ContainsValue(secret)", api); // unique per branch
        Assert.Contains("MaxAuthFailuresPerIp = 20", api);
        Assert.Contains("AuthLockoutMinutes = 15", api);
        Assert.Contains("Status429TooManyRequests", api);
        var contract = File.ReadAllText(Path.Combine(root, "docs", "POS_SYNC_RECEIVER.md"));
        Assert.Contains("Branch network security requirements", contract);
        Assert.Contains("unauthenticated/guest SMB", contract);
        Assert.Contains("no downloaded VPN", contract);
        var guide = File.ReadAllText(Path.Combine(root, "docs", "USER_GUIDE_EN.md"));
        Assert.Contains("SMB", guide);
        Assert.Contains("MFA/2FA", guide);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = File.ReadAllText(Path.Combine(
                root, "app", "Resources", "Lang", lang + ".json"));
            Assert.Contains("\"SecurityNote\"", json);
        }
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "PosSyncWin.cs"));
        Assert.Contains("PosSync.SecurityNote", win);
    }

    [Fact]
    public void EngineIsWiredProducerAndDrain()
    {
        var root = FindRepoRoot();
        var posting = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PosPosting.cs"));
        Assert.Contains("PosSyncEngine.EnqueuePosted(posted, \"POS_SALE\")", posting);
        Assert.Contains("PosSyncEngine.EnqueuePosted(postedReturn, \"POS_RETURN\")", posting);
        var engine = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PosSync.cs"));
        Assert.Contains("Idempotency-Key", engine);
        Assert.Contains("status = 'SENDING'", engine);
        Assert.Contains("UriSchemeHttps", engine);
        Assert.Contains("ReclaimStaleClaims", engine);
        Assert.Contains("schemaVersion = 1", engine);
        Assert.Contains("ReconcilePosted()", engine);
        Assert.Contains("branchName = doc.BranchName", engine);
        Assert.Contains("warehouseName = doc.WarehouseName", engine);
        Assert.Contains("SHOUTECH_POS_SYNC_BRANCH_ID", engine);
        Assert.Contains("X-ShouTech-Branch", engine);
        var contract = File.ReadAllText(Path.Combine(root, "docs", "POS_SYNC_RECEIVER.md"));
        Assert.Contains("Idempotency-Key", contract);
        Assert.Contains("409", contract);
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "PosSyncWin.cs"));
        Assert.Contains("PosSyncEngine.ProcessDueAsync()", win);
    }

    [Fact]
    public void SenderIsFailClosedUnsignedOrCleartext()
    {
        // Stage 5: no secret or non-HTTPS endpoint -> nothing is
        // sent; the refusal routes through the retry path so the
        // message stays queued with the reason recorded.
        var root = FindRepoRoot();
        var engine = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PosSync.cs"));
        Assert.Contains("unsigned deliveries are not sent", engine);
        Assert.Contains("endpoint is not an absolute HTTPS URL", engine);
        Assert.DoesNotContain("deliveries then go unsigned", engine);
        var contract = File.ReadAllText(Path.Combine(root, "docs", "POS_SYNC_RECEIVER.md"));
        Assert.Contains("fail-closed", contract);
        Assert.DoesNotContain("deliveries are sent unsigned", contract);
    }

    [Fact]
    public void BackgroundLoopAndMasterPagingAreWired()
    {
        // 2026-12-31 gaps: outbox drained only on posting/manual
        // window, and master pull silently truncated at the page
        // cap while advancing the cursor past unpulled rows.
        var root = FindRepoRoot();
        var engine = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PosSync.cs"));
        Assert.Contains("StartBackgroundLoop", engine);
        Assert.Contains("PeriodicTimer", engine);
        Assert.Contains("hasMore", engine);
        Assert.Contains("nextAfter", engine);
        var shell = File.ReadAllText(Path.Combine(root, "app", "Views", "MWin.xaml.cs"));
        Assert.Contains("PosSyncEngine.StartBackgroundLoop()", shell);
        var receiver = File.ReadAllText(Path.Combine(root, "svc", "SyncApi.cs"));
        Assert.Contains("ParseAfter", receiver);
        Assert.Contains("custAfter", receiver);
        Assert.Contains("pageSize + 1", receiver);
    }

    [Fact]
    public void CrossCountryFactsFrozenAtDocument()
    {
        // Man 2026-12-31: branches in two countries differ in
        // currency, time and sometimes date. Base amount uses the
        // document's frozen dated rate (100 SAR at 0.082 = 8.2 KWD),
        // never a sync-time revaluation; series keeps branch
        // numbering distinct when counters overlap.
        Assert.Equal(8.2m, PosSyncEngine.BaseAmount(100m, 0.082m));
        Assert.Equal(100m, PosSyncEngine.BaseAmount(100m, 0m));
        Assert.Equal("KW1-POS-", PosSyncEngine.DocSeries("KW1-POS-000123"));
        Assert.Equal("SA1-POS-", PosSyncEngine.DocSeries("SA1-POS-000123"));
        var root = FindRepoRoot();
        var engine = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PosSync.cs"));
        foreach (var field in new[]
        {
            "postedAtUtc", "businessDate", "branchTimeZone",
            "branchCountry", "taxProgramCode", "baseCurrency",
            "exchangeRate", "baseGrandTotal", "docSeries"
        })
            Assert.Contains(field, engine);
        var receiver = File.ReadAllText(Path.Combine(root, "svc", "SyncApi.cs"));
        Assert.Contains("base_grand_total", receiver);
        Assert.Contains("GROUP BY branch_name, doc_date, event_kind, currency", receiver);
        Assert.Contains("ADD COLUMN IF NOT EXISTS", receiver);
        var contract = File.ReadAllText(Path.Combine(root, "docs", "POS_SYNC_RECEIVER.md"));
        Assert.Contains("two countries", contract);
        Assert.Contains("never revalued on sync", contract);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
