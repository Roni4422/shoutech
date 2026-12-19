using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Configuration;
using ShouTech.App.Navigation;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Licensing &amp; protection build (docs/LICENSING_BUILD.md). Pins,
/// against the REAL injectable seams (no host composition):
///   * the fingerprint matcher: identical → Match, one substantive
///     component changed → Drift, two or more (or MachineGuid +
///     BaseBoardSerial) → Mismatch, nothing comparable → Mismatch
///     (fail-closed), placeholder serials treated as absent;
///   * the encrypted-license evaluation: valid → writable; the
///     same valid file on another device → still writable (device
///     information is recorded, never a lock);
///     tampered payload → SignatureInvalid; expired past grace →
///     Expired; expired inside grace → GracePeriod; module lapse →
///     LIC-8002 for that module while core writes stay allowed;
///   * the provider chain: first non-null snapshot wins, null
///     providers fall through;
///   * the verdict store: accept → replay rejected → tamper
///     rejected → foreign rejected; CLEARED + overlay clears demo
///     (reactivation);
///   * DevMode fencing at the config layer: default off, and the
///     provider grants nothing while the flag is off.
/// A TEST vendor keypair is generated for the whole class and the
/// public half is published through VendorKey's internal test seam
/// (friend assemblies only; the env override is Debug-only and a
/// Release build ignores the environment entirely).
/// Execution is Windows-owed like the rest of this suite; the same
/// legs run headlessly today in tools/LicHarness (36/36).
/// </summary>
public sealed class LicensingTests : IDisposable
{
    [Fact]
    public void ActivationRequest_VerifiesAndPreservesCustomModuleScope()
    {
        using var installationKey = RSA.Create(3072);
        var payload = new ActivationRequestPayload
        {
            RequestId = "REQ-TEST-1",
            Fingerprint = new Dictionary<string, string> { ["MachineGuid"] = new string('a', 64) },
            CompanyCode = "C001",
            CompanyName = "Test Company",
            RequestedModules = new List<string> { "ACC", "INV", "SALES", "PURCH", "HR", "MFG" },
            RequestedMaxUsers = 12,
            RequestedMaxCompanies = 2,
            AppVersion = "10.0.0",
            RequestedAtUtc = DateTime.UtcNow
        };

        var requestJson = ActivationCore.CreateRequest(payload, installationKey);
        var verified = ActivationCore.TryVerifyRequest(requestJson);

        Assert.NotNull(verified);
        Assert.Equal(payload.RequestedModules, verified!.RequestedModules);
        Assert.Equal(payload.CompanyName, verified.CompanyName);
        Assert.Equal(payload.RequestedMaxUsers, verified.RequestedMaxUsers);
        Assert.Equal(ActivationCore.InstallationIdOf(installationKey), verified.InstallationId);
    }

    [Fact]
    public void ActivationRequest_TamperedModuleScopeIsRejected()
    {
        using var installationKey = RSA.Create(3072);
        var payload = new ActivationRequestPayload
        {
            RequestId = "REQ-TEST-2",
            Fingerprint = new Dictionary<string, string> { ["MachineGuid"] = new string('b', 64) },
            RequestedModules = new List<string> { "ACC", "INV", "HR" },
            RequestedAtUtc = DateTime.UtcNow
        };
        var requestJson = ActivationCore.CreateRequest(payload, installationKey);
        using var document = JsonDocument.Parse(requestJson);
        var payloadJson = document.RootElement.GetProperty("payload").GetString()!;
        var signature = document.RootElement.GetProperty("signature").GetString();
        var tamperedPayload = payloadJson.Replace("\"HR\"", "\"MFG\"", StringComparison.Ordinal);
        var tamperedRequest = JsonSerializer.Serialize(new { payload = tamperedPayload, signature });

        Assert.Null(ActivationCore.TryVerifyRequest(tamperedRequest));
    }

    [Fact]
    public void CustomModuleRequest_IncludesCoreAndOnlySelectedAddOns()
    {
        var modules = ModuleMap.ResolveRequestedModules(new[] { "HR", "MFG" });

        Assert.Contains("ACC", modules);
        Assert.Contains("INV", modules);
        Assert.Contains("SALES", modules);
        Assert.Contains("PURCH", modules);
        Assert.Contains("HR", modules);
        Assert.Contains("MFG", modules);
        Assert.DoesNotContain("CRM", modules);
        Assert.DoesNotContain("POS", modules);
    }

    [Fact]
    public void UpgradeRequest_PreservesExistingPurchasedModules()
    {
        var selected = ModuleMap.ResolveRequestedModules(new[] { "HR" });
        var upgraded = ModuleMap.MergeExistingModules(
            selected, new[] { "MFG", "MULTI_CUR", "WL" }, preserveExisting: true);

        Assert.Contains("HR", upgraded);
        Assert.Contains("MFG", upgraded);
        Assert.Contains("MULTI_CUR", upgraded);
        Assert.Contains("WL", upgraded);
    }

    [Fact]
    public void TrialRequest_CanNarrowTrialModuleScope()
    {
        var selected = ModuleMap.ResolveRequestedModules(new[] { "HR" });
        var narrowed = ModuleMap.MergeExistingModules(
            selected, new[] { "MFG", "POS" }, preserveExisting: false);

        Assert.Contains("HR", narrowed);
        Assert.DoesNotContain("MFG", narrowed);
        Assert.DoesNotContain("POS", narrowed);
    }

    [Fact]
    public void CustomModuleRequest_RejectsUnknownOrUnenforcedAddOns()
    {
        Assert.Throws<ArgumentException>(() =>
            ModuleMap.ResolveRequestedModules(new[] { "HR", "UNKNOWN" }));
    }

    [Fact]
    public void DefaultModuleRequest_ContainsEveryEnforcedAddOn()
    {
        var modules = ModuleMap.ResolveRequestedModules(null);
        foreach (var module in ModuleMap.PurchasableAddOnModules)
            Assert.Contains(module, modules);
    }

    private static readonly RSA Vendor = CreateVendor();
    private static readonly string VendorPrivatePem = Vendor.ExportPkcs8PrivateKeyPem();
    private static readonly string VendorPublicPem = Vendor.ExportSubjectPublicKeyInfoPem();

    private readonly string _root;
    private readonly HarnessLog _log = new();

    private static RSA CreateVendor()
    {
        var rsa = RSA.Create(4096);
        VendorKey.TestPublicKeyPemOverride = rsa.ExportSubjectPublicKeyInfoPem();
        return rsa;
    }

    public LicensingTests()
    {
        VendorKey.TestPublicKeyPemOverride = VendorPublicPem;
        _root = Path.Combine(Path.GetTempPath(), "lic-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ---------------------------------------------------------------
    // Devices
    // ---------------------------------------------------------------
    private static readonly Dictionary<string, string> RawA = new()
    {
        [FpComponent.MachineGuid] = "aaaaaaaa-1111-4222-8333-444444444444",
        [FpComponent.BaseBoardSerial] = "BOARD-A-001",
        [FpComponent.BiosSerial] = "BIOS-A-001",
        [FpComponent.DriveVolumeSerial] = "VOL-A-001",
        [FpComponent.NicMac] = "00-11-22-33-44-55",
        [FpComponent.MachineName] = "WS-A"
    };

    private static FingerprintSvc Fp(IReadOnlyDictionary<string, string> raw)
        => new(new RecordedComponentSource(new Dictionary<string, string>(raw)));

    private static Dictionary<string, string> Hashes(IReadOnlyDictionary<string, string> raw)
        => new(Fp(raw).Collect().Components);

    // ---------------------------------------------------------------
    // Fingerprint matcher
    // ---------------------------------------------------------------
    [Fact]
    public void Matcher_IdenticalSets_Match()
    {
        var bound = Hashes(RawA);
        var result = FingerprintMatcher.Evaluate(bound, bound);
        Assert.Equal(FpMatchKind.Match, result.Kind);
        Assert.Equal(5, result.ComparableCount);
    }

    [Fact]
    public void Matcher_OneComponentChanged_Drift()
    {
        var current = new Dictionary<string, string>(RawA) { [FpComponent.NicMac] = "00-11-22-33-44-66" };
        var result = FingerprintMatcher.Evaluate(Hashes(RawA), Hashes(current));
        Assert.Equal(FpMatchKind.Drift, result.Kind);
        Assert.Equal(new[] { FpComponent.NicMac }, result.ChangedComponents);
    }

    [Fact]
    public void Matcher_TwoStrongComponentsChanged_Mismatch()
    {
        var current = new Dictionary<string, string>(RawA)
        {
            [FpComponent.MachineGuid] = "bbbbbbbb-5555-4666-8777-888888888888",
            [FpComponent.BaseBoardSerial] = "BOARD-B-999"
        };
        var result = FingerprintMatcher.Evaluate(Hashes(RawA), Hashes(current));
        Assert.Equal(FpMatchKind.Mismatch, result.Kind);
    }

    [Fact]
    public void Matcher_NothingComparable_FailsClosed()
    {
        var current = new Dictionary<string, string> { [FpComponent.MachineName] = "WS-A" };
        var result = FingerprintMatcher.Evaluate(Hashes(RawA), Hashes(current));
        Assert.Equal(FpMatchKind.Mismatch, result.Kind);
        Assert.Equal(0, result.ComparableCount);
    }

    [Fact]
    public void Matcher_PlaceholderSerials_AreAbsent()
    {
        var raw = new Dictionary<string, string>(RawA)
        {
            [FpComponent.BaseBoardSerial] = "To be filled by O.E.M."
        };
        var fp = Fp(raw).Collect();
        Assert.False(fp.Components.ContainsKey(FpComponent.BaseBoardSerial));
        Assert.Equal(4, fp.SubstantiveCount);
    }

    // ---------------------------------------------------------------
    // Signed license evaluation through the real provider chain
    // ---------------------------------------------------------------
    private string IssueLicense(LicensePayload payload)
    {
        var payloadJson = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        using var signer = RSA.Create();
        signer.ImportFromPem(VendorPrivatePem);
        return ActivationCore.EncryptLicense(
            payloadJson, signer, "test-installation-a",
            payload.Fingerprint ?? new Dictionary<string, string>());
    }

    private LicensePayload BasePayload() => new()
    {
        LicenseId = "LIC-TEST-1",
        Customer = "Test Customer",
        Edition = "Core",
        Modules = new List<string> { "ACC", "INV", "SALES", "PURCH", "POS" },
        MaxUsers = 10,
        MaxCompanies = 1,
        Fingerprint = Hashes(RawA),
        IssuedAtUtc = DateTime.UtcNow.AddDays(-1),
        ExpiresAtUtc = DateTime.UtcNow.AddYears(1),
        GraceDays = 30
    };

    private EntitlementService BuildService(IReadOnlyDictionary<string, string> raw, string licenseText)
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var licensePath = Path.Combine(dir, "license.dat");
        File.WriteAllText(licensePath, licenseText);
        IReadOnlyList<TrustedTimeSample> samples =
        [
            new("TestSourceA", DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(40)),
            new("TestSourceB", DateTimeOffset.UtcNow.AddMilliseconds(100), TimeSpan.FromMilliseconds(45)),
            new("TestSourceC", DateTimeOffset.UtcNow.AddMilliseconds(200), TimeSpan.FromMilliseconds(50))
        ];
        var trustedTime = new TrustedTimeService(
            sampleProvider: _ => Task.FromResult(samples));
        var sync = trustedTime.SynchronizeAsync().GetAwaiter().GetResult();
        if (sync.State != TrustedTimeState.Synchronized)
            throw new InvalidOperationException("The deterministic licensing test clock did not synchronize.");

        var fileProvider = new LicenseFileProvider(
            Fp(raw), new DongleProbe(), new LastSeenStore(Path.Combine(dir, "lastseen.dat")), _log,
            new[] { licensePath }, trustedTime);
        return new EntitlementService(
            new IEntitlementProvider[] { fileProvider }, fileProvider, _log);
    }

    [Fact]
    public async Task License_ValidOnBoundDevice_Writable()
    {
        var service = BuildService(RawA, IssueLicense(BasePayload()));
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementStatus.Valid, snapshot.Status);
        Assert.True(service.CanWrite);
        Assert.False(service.IsDemoMode);
        Assert.True(service.IsEntitled("POS"));
    }

    [Fact]
    public async Task License_AnotherDevice_StillLicensed()
    {
        var foreign = new Dictionary<string, string>(RawA)
        {
            [FpComponent.MachineGuid] = "bbbbbbbb-5555-4666-8777-888888888888",
            [FpComponent.BaseBoardSerial] = "BOARD-B-999",
            [FpComponent.BiosSerial] = "BIOS-B-999"
        };
        var service = BuildService(foreign, IssueLicense(BasePayload()));
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementStatus.Valid, snapshot.Status);
        Assert.True(service.CanWrite);
        Assert.False(service.IsDemoMode);
        service.EnsureCanWrite();
    }

    [Fact]
    public async Task License_TamperedPayload_SignatureInvalid()
    {
        var issued = IssueLicense(BasePayload());
        var tamperNode = System.Text.Json.Nodes.JsonNode.Parse(issued)!.AsObject();
        tamperNode["payload"] = Convert.ToBase64String(new byte[32]);
        var tampered = tamperNode.ToJsonString();
        var service = BuildService(RawA, tampered);
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementStatus.SignatureInvalid, snapshot.Status);
        Assert.True(service.IsDemoMode);
    }

    [Fact]
    public async Task License_ExpiredPastGrace_Expired()
    {
        var payload = BasePayload();
        payload.ExpiresAtUtc = DateTime.UtcNow.AddDays(-60);
        payload.GraceDays = 30;
        var service = BuildService(RawA, IssueLicense(payload));
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementStatus.Expired, snapshot.Status);
        Assert.False(service.CanWrite);
    }

    [Fact]
    public async Task License_ExpiredInsideGrace_GracePeriodWritable()
    {
        var payload = BasePayload();
        payload.ExpiresAtUtc = DateTime.UtcNow.AddDays(-5);
        payload.GraceDays = 30;
        var service = BuildService(RawA, IssueLicense(payload));
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementStatus.GracePeriod, snapshot.Status);
        Assert.True(service.CanWrite);
    }

    [Fact]
    public async Task License_ModuleLapse_ModuleViewOnlyCoreWrites()
    {
        var payload = BasePayload();
        payload.Modules = new List<string> { "ACC", "INV" };
        var service = BuildService(RawA, IssueLicense(payload));
        await service.RefreshAsync();
        Assert.False(service.IsEntitled("POS"));
        var ex = Assert.Throws<AppError>(() => service.EnsureModuleWrite("POS"));
        Assert.Equal(ErrorCodes.ModuleNotLicensed, ex.Code);
        service.EnsureCanWrite();
        service.EnsureModuleWrite("ACC");
    }

    [Fact]
    public async Task License_NoFile_NotFoundDemo()
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var missing = Path.Combine(dir, "license.dat");
        var fileProvider = new LicenseFileProvider(
            Fp(RawA), new DongleProbe(), new LastSeenStore(Path.Combine(dir, "lastseen.dat")), _log,
            new[] { missing });
        var service = new EntitlementService(
            new IEntitlementProvider[] { fileProvider }, fileProvider, _log);
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementStatus.NotFound, snapshot.Status);
        Assert.True(service.IsDemoMode);
    }

    [Fact]
    public async Task License_DeveloperPayload_MarkedDeveloper()
    {
        var payload = BasePayload();
        payload.IsDeveloper = true;
        payload.Edition = "Developer";
        var service = BuildService(RawA, IssueLicense(payload));
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementStatus.Valid, snapshot.Status);
        Assert.True(snapshot.IsDeveloper);
        Assert.Equal("Developer", snapshot.Edition);
        Assert.True(service.CanWrite);
    }

    [Fact]
    public void Trial_NotStartedUntilStarted()
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var keyStore = new InstallationKeyStore(Path.Combine(dir, "installation-key.dat"));
        var secPath = Path.Combine(dir, "trial.dat");
        var cfgPath = Path.Combine(dir, "trial.json");
        var store = new TrialStore(keyStore, Fp(RawA), secPath, cfgPath,
            () => new DateTime(2026, 12, 2, 6, 0, 0, DateTimeKind.Utc));

        Assert.Equal(TrialState.NotStarted, store.Evaluate(createIfMissing: false).State);
        Assert.False(File.Exists(secPath));
        Assert.False(File.Exists(cfgPath));

        var started = store.Evaluate(createIfMissing: true);
        Assert.Equal(TrialState.Active, started.State);
        Assert.Equal(15, started.DaysRemaining);
    }

    // ---------------------------------------------------------------
    // Provider chain order
    // ---------------------------------------------------------------
    private sealed class StubProvider : IEntitlementProvider
    {
        private readonly EntitlementSnapshot? _snapshot;
        public StubProvider(string name, EntitlementSnapshot? snapshot)
        {
            Name = name;
            _snapshot = snapshot;
        }
        public string Name { get; }
        public Task<EntitlementSnapshot?> TryLoadAsync(CancellationToken ct = default)
            => Task.FromResult(_snapshot);
    }

    [Fact]
    public async Task Chain_FirstNonNullWins_NullsFallThrough()
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var licensePath = Path.Combine(dir, "license.dat");
        File.WriteAllText(licensePath, IssueLicense(BasePayload()));
        var fileProvider = new LicenseFileProvider(
            Fp(RawA), new DongleProbe(), new LastSeenStore(Path.Combine(dir, "lastseen.dat")), _log,
            new[] { licensePath });

        var canned = new EntitlementSnapshot
        {
            Status = EntitlementStatus.Valid,
            Source = EntitlementSource.Online,
            Edition = "Core"
        };
        var service = new EntitlementService(
            new IEntitlementProvider[]
            {
                new StubProvider("Null", null),
                new StubProvider("Canned", canned),
                fileProvider
            },
            fileProvider, _log);
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementSource.Online, snapshot.Source);
    }

    // ---------------------------------------------------------------
    // Verdict store + demo overlay (reactivation)
    // ---------------------------------------------------------------
    private string IssueVerdict(VerdictPayload payload)
    {
        var payloadJson = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        var signature = Vendor.SignData(
            Encoding.UTF8.GetBytes(payloadJson), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return JsonSerializer.Serialize(new VerdictEnvelope
        {
            Payload = payloadJson,
            Signature = Convert.ToBase64String(signature)
        });
    }

    [Fact]
    public async Task Verdict_MismatchDemo_ReplayTamperForeignRejected_ClearedReactivates()
    {
        var service = BuildService(RawA, IssueLicense(BasePayload()));
        await service.RefreshAsync();
        var store = new VerdictStore(Path.Combine(_root, "verdict-cache.json"), _log);
        VerdictEnvelope Env(string json) => JsonSerializer.Deserialize<VerdictEnvelope>(json)!;

        var mismatch = IssueVerdict(new VerdictPayload
        {
            InstallationId = "dev-test-1",
            LicenseId = "LIC-TEST-1",
            Verdict = "MISMATCH-CONFIRMED",
            ReasonCategory = "fingerprint",
            Seq = 1,
            IssuedAtUtc = DateTime.UtcNow
        });
        var accepted = store.Accept(Env(mismatch), "dev-test-1", "LIC-TEST-1");
        Assert.NotNull(accepted);
        service.ApplyVerdictOverlay(accepted!.ReasonCategory);
        Assert.True(service.IsDemoMode);
        Assert.False(service.CanWrite);

        Assert.Null(store.Accept(Env(mismatch), "dev-test-1", "LIC-TEST-1")); // replay

        var tampered = Env(mismatch);
        tampered.Signature = Convert.ToBase64String(new byte[512]);
        Assert.Null(store.Accept(tampered, "dev-test-1", "LIC-TEST-1"));

        var foreign = IssueVerdict(new VerdictPayload
        {
            InstallationId = "someone-else",
            LicenseId = "LIC-TEST-1",
            Verdict = "MISMATCH-CONFIRMED",
            Seq = 9,
            IssuedAtUtc = DateTime.UtcNow
        });
        Assert.Null(store.Accept(Env(foreign), "dev-test-1", "LIC-TEST-1"));

        var cleared = IssueVerdict(new VerdictPayload
        {
            InstallationId = "dev-test-1",
            LicenseId = "LIC-TEST-1",
            Verdict = "CLEARED",
            Seq = 2,
            IssuedAtUtc = DateTime.UtcNow
        });
        Assert.NotNull(store.Accept(Env(cleared), "dev-test-1", "LIC-TEST-1"));
        service.ApplyVerdictOverlay(null);
        Assert.False(service.IsDemoMode);
        Assert.True(service.CanWrite);
    }

    // ---------------------------------------------------------------
    // DevMode fencing (config layer)
    // ---------------------------------------------------------------
    [Fact]
    public void DevMode_DefaultsOff()
        => Assert.False(new AppSetng().Licensing.DevMode);

    [Fact]
    public async Task DevMode_ProviderGrantsNothingWhileDisabled()
    {
        var provider = new DevModeProvider(_log);
        Assert.Null(await provider.TryLoadAsync());
    }


    // ---------------------------------------------------------------
    // Safe-gap fixes: read-only expiry, trial not blocked by an
    // expired file, limits, dongle issuance, HTTPS, vendor key
    // ---------------------------------------------------------------
    [Fact]
    public async Task ExpiredLicense_ReadOnlyExportAllowedWriteRefusedWithActualReason()
    {
        var payload = BasePayload();
        payload.ExpiresAtUtc = DateTime.UtcNow.AddDays(-60);
        payload.GraceDays = 30;
        var service = BuildService(RawA, IssueLicense(payload));
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementStatus.Expired, snapshot.Status);
        Assert.Equal(ErrorCodes.LicenseExpired, snapshot.FailureCode);
        Assert.True(snapshot.AllowsExistingDataReadOnly);
        service.EnsureCanExportExistingData(); // view/export/backup-create
        var ex = Assert.Throws<AppError>(() => service.EnsureCanWrite());
        Assert.Equal(ErrorCodes.LicenseExpired, ex.Code);
    }

    [Fact]
    public async Task ExpiredFile_DoesNotBlockUsableTrial()
    {
        var payload = BasePayload();
        payload.ExpiresAtUtc = DateTime.UtcNow.AddDays(-60);
        payload.GraceDays = 30;
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var licensePath = Path.Combine(dir, "license.dat");
        File.WriteAllText(licensePath, IssueLicense(payload));
        var fileProvider = new LicenseFileProvider(
            Fp(RawA), new DongleProbe(), new LastSeenStore(Path.Combine(dir, "lastseen.dat")), _log,
            new[] { licensePath });
        var trial = new EntitlementSnapshot
        {
            Status = EntitlementStatus.Valid,
            Source = EntitlementSource.Trial,
            Edition = "Trial",
            IsTrial = true,
            Modules = DevModeProvider.AllModules
        };
        var service = new EntitlementService(
            new IEntitlementProvider[] { fileProvider, new StubProvider("Trial", trial) },
            fileProvider, _log);
        var snapshot = await service.RefreshAsync();
        Assert.Equal(EntitlementSource.Trial, snapshot.Source);
        Assert.True(service.CanWrite);
    }

    [Fact]
    public async Task Limits_SeatsCompaniesDevicesEnforcedAndCompanyOverlayReadOnly()
    {
        var payload = BasePayload();
        payload.MaxUsers = 2;
        payload.MaxCompanies = 1;
        payload.MaxDevices = 3;
        var service = BuildService(RawA, IssueLicense(payload));
        var snapshot = await service.RefreshAsync();
        Assert.Equal(3, snapshot.MaxDevices);
        Assert.True(service.CanAddUserSeat(1));
        Assert.False(service.CanAddUserSeat(2));
        Assert.Throws<AppError>(() => service.EnsureCanAddUserSeat(2));
        Assert.False(service.CanAddCompany(1));
        Assert.Throws<AppError>(() => service.EnsureCanAddCompany(1));
        Assert.True(service.CanAddDevice(2));
        Assert.False(service.CanAddDevice(3));

        service.ApplyCompanyLimitExceeded(true);
        Assert.True(service.IsDemoMode);
        Assert.False(service.CanWrite);
        Assert.Equal("license-limit", service.DemoReasonCategory);
        service.EnsureCanExportExistingData();
        service.ApplyCompanyLimitExceeded(false);
        Assert.True(service.CanWrite);
    }

    [Fact]
    public async Task Payload_UnknownModuleGrantsNothing_ZeroLimitFailsClosed()
    {
        var payload = BasePayload();
        payload.Modules = new List<string> { "ACC", "NOT_A_MODULE" };
        var service = BuildService(RawA, IssueLicense(payload));
        var snapshot = await service.RefreshAsync();
        Assert.DoesNotContain("NOT_A_MODULE", snapshot.Modules);

        var zero = BasePayload();
        zero.MaxUsers = 0;
        var zeroService = BuildService(RawA, IssueLicense(zero));
        var zeroSnapshot = await zeroService.RefreshAsync();
        Assert.Equal(EntitlementStatus.LimitExceeded, zeroSnapshot.Status);
        Assert.False(zeroService.CanWrite);
        zeroService.EnsureCanExportExistingData();
    }

    [Fact]
    public void DongleBoundIssuance_RefusedUntilProviderGrants()
    {
        Assert.Throws<NotSupportedException>(() =>
            ActivationCore.BuildLicensePayloadJsonDirect(
                "LIC-D1", "Co", "Core", new List<string> { "ACC" }, 1, 1,
                DateTime.UtcNow, DateTime.UtcNow.AddYears(1), 14,
                Hashes(RawA), false, "Dongle", "STK-1"));
        var hardware = ActivationCore.BuildLicensePayloadJsonDirect(
            "LIC-H1", "Co", "Core", new List<string> { "ACC" }, 1, 1,
            DateTime.UtcNow, DateTime.UtcNow.AddYears(1), 14,
            Hashes(RawA), false, "Hardware", null, maxDevices: 2);
        Assert.Contains("\"maxDevices\":2", hardware);
        Assert.Throws<ArgumentException>(() =>
            ActivationCore.BuildLicensePayloadJsonDirect(
                "LIC-H2", "Co", "Core", new List<string> { "BOGUS" }, 1, 1,
                DateTime.UtcNow, DateTime.UtcNow.AddYears(1), 14, Hashes(RawA)));
    }

    [Fact]
    public void SecureEndpoint_HttpsOnlyAndNoHostEscape()
    {
        Assert.True(SecureEndpoint.TryCreate("https://vendor.example", "/license/validate", out var uri));
        Assert.Equal("vendor.example", uri.Host);
        Assert.False(SecureEndpoint.TryCreate("http://vendor.example", "/license/validate", out _));
        Assert.False(SecureEndpoint.TryCreate("https://vendor.example", "https://evil.example/x", out _));
        Assert.False(SecureEndpoint.TryCreate("https://user@vendor.example", "/x", out _));
        Assert.False(SecureEndpoint.IsAllowedBaseUrl("not a url"));
        Assert.False(SecureEndpoint.IsAllowedBaseUrl(null));
    }

    [Fact]
    public void VendorKey_EnvOverrideIgnoredInRelease()
    {
        var previousOverride = VendorKey.TestPublicKeyPemOverride;
        var previousEnv = Environment.GetEnvironmentVariable(VendorKey.EnvOverrideName);
        try
        {
            VendorKey.TestPublicKeyPemOverride = null;
            Environment.SetEnvironmentVariable(VendorKey.EnvOverrideName, VendorPublicPem);
#if DEBUG
            Assert.Equal(VendorPublicPem.Trim(), VendorKey.ResolvePublicKeyPem());
#else
            Assert.Equal(VendorKey.ReleasePublicKeyPem, VendorKey.ResolvePublicKeyPem());
#endif
        }
        finally
        {
            VendorKey.TestPublicKeyPemOverride = previousOverride;
            Environment.SetEnvironmentVariable(VendorKey.EnvOverrideName, previousEnv);
        }
    }

    [Fact]
    public async Task OnlineProvider_PlaintextEndpointNeverCalled()
    {
        var handler = new CountingHandler();
        using var http = new System.Net.Http.HttpClient(handler);
        var provider = new OnlineProvider(
            new StubDeviceInfo(), Fp(RawA), new DongleProbe(), _log,
            licenseKey: () => "KEY-1",
            baseUrl: () => "http://vendor.example",
            http: http);
        Assert.Null(await provider.TryLoadAsync());
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void Activation_PlaintextServerCountsAsNotConfigured()
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var keyStore = new InstallationKeyStore(Path.Combine(dir, "installation-key.dat"));
        var plain = new ActivationSvc(keyStore, Fp(RawA), _log, () => "http://vendor.example");
        var secure = new ActivationSvc(keyStore, Fp(RawA), _log, () => "https://vendor.example");
        Assert.False(plain.ServerConfigured);
        Assert.True(secure.ServerConfigured);
    }

    private sealed class CountingHandler : System.Net.Http.HttpMessageHandler
    {
        public int Calls;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    private sealed class StubDeviceInfo : IDevInfoSv
    {
        public DeviceInfoSnapshot Current { get; } = new()
        {
            DeviceId = "DEV-1", HardwareId = "HW-1", AppVersion = "10.0.0"
        };
        public DeviceInfoSnapshot Collect() => Current;
        public Task RegisterWithServerAsync() => Task.CompletedTask;
    }

    private sealed class HarnessLog : ILogServ
    {
        public string LogFilePath => Path.Combine(Path.GetTempPath(), "lic-tests.log");
        public string ErrorsLogFilePath => Path.Combine(Path.GetTempPath(), "lic-tests-errors.log");
        public string LogDirectory => Path.GetTempPath();
        public void LogInfo(string category, string message) { }
        public void LogWarning(string category, string message) { }
        public void LogError(string category, string message, Exception? ex = null) { }
        public void LogError(string category, string code, string message, Exception? ex = null) { }
        public void LogDebug(string category, string message) { }
        public void LogLifecycle(string eventName, string message = "") { }
        public void LogOperation(string category, string action, string message) { }
        public void LogAuthAttempt(string username, bool success, string? reason = null) { }
        public void LogFileAccess(string filePath, string purpose, bool success = true, string? reason = null) { }
        public void LogSecurity(string eventType, string message, string? username = null) { }
    }
}
