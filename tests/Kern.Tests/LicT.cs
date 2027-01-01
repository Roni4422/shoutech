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
        var fileProvider = new LicenseFileProvider(
            Fp(raw), new DongleProbe(), new LastSeenStore(Path.Combine(dir, "lastseen.dat")), _log,
            new[] { licensePath });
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
            () => new DateTime(2026, 12, 2, 6, 0, 0, DateTimeKind.Utc),
            programDataPath: Path.Combine(dir, "demo.dat"), useRegistry: false,
            installMarkerPath: Path.Combine(dir, "install.id"),
            roamingPath: Path.Combine(dir, "roaming-demo.dat"));

        Assert.Equal(TrialState.NotStarted, store.Evaluate(createIfMissing: false).State);
        Assert.False(File.Exists(secPath));
        Assert.False(File.Exists(cfgPath));

        var started = store.Evaluate(createIfMissing: true);
        Assert.Equal(TrialState.Active, started.State);
        // Demo 50 replaces the 15-day/100 trial: no time limit,
        // 50 entries or invoices.
        Assert.Equal(0, started.DocumentsUsed);
        Assert.Equal(50, started.DocumentsRemaining);
        Assert.Equal(DateTime.MaxValue, started.Payload!.ExpiresUtc);

        // The single counter is fed by emitted journal rows: a posted
        // invoice contributes its one accounting voucher, and a manual
        // journal voucher contributes its one row. They share the same
        // allowance rather than receiving separate 50-document pools.
        var fortyNineIssued = store.Evaluate(journalVouchersUsed: 49);
        Assert.Equal(TrialState.Active, fortyNineIssued.State);
        Assert.Equal(49, fortyNineIssued.DocumentsUsed);
        Assert.Equal(1, fortyNineIssued.DocumentsRemaining);

        var fiftyIssued = store.Evaluate(journalVouchersUsed: 50);
        Assert.Equal(TrialState.Expired, fiftyIssued.State);
        Assert.Equal(50, fiftyIssued.DocumentsUsed);
        Assert.Equal(0, fiftyIssued.DocumentsRemaining);
        // Writes only to Local + ProgramData (Man 2026-12-30):
        // the roaming copy is never written.
        Assert.True(File.Exists(Path.Combine(dir, "demo.dat")));
        Assert.False(File.Exists(Path.Combine(dir, "roaming-demo.dat")));
    }

    [Fact]
    public void Demo_ReinstallDetectedFromSurvivingRecord()
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var keyStore = new InstallationKeyStore(Path.Combine(dir, "installation-key.dat"));
        var marker = Path.Combine(dir, "install.id");
        TrialStore Store() => new(keyStore, Fp(RawA),
            Path.Combine(dir, "trial.dat"), Path.Combine(dir, "trial.json"),
            () => new DateTime(2026, 12, 30, 6, 0, 0, DateTimeKind.Utc),
            programDataPath: Path.Combine(dir, "programdata-demo.dat"),
            useRegistry: false,
            installMarkerPath: marker,
            roamingPath: Path.Combine(dir, "roaming-demo.dat"));

        var started = Store().Evaluate(createIfMissing: true, journalVouchersUsed: 10);
        Assert.Equal(TrialState.Active, started.State);
        // Fingerprint is hashed, never raw hardware numbers.
        Assert.All(started.Payload!.Fingerprint.Values,
            v => Assert.Matches("^[0-9A-Fa-f]{64}$", v));

        // Delete the program folder data and reinstall: Local
        // copies and the install marker are gone, the opaque
        // ProgramData record survives (roaming is never written).
        Assert.False(File.Exists(Path.Combine(dir, "roaming-demo.dat")));
        File.Delete(Path.Combine(dir, "trial.dat"));
        File.Delete(Path.Combine(dir, "trial.json"));
        File.Delete(marker);
        var reinstalled = Store().Evaluate(createIfMissing: true);
        Assert.Equal(TrialState.Reinstalled, reinstalled.State);
        Assert.Equal(10, reinstalled.DocumentsUsed);
    }

    [Fact]
    public void Demo_DeletedLocalFolderWithSurvivingCopiesIsReinstalledNotTampered()
    {
        // Man 2026-12-30 live defect: he deleted the whole
        // %LocalAppData%\ShouTech folder — trial copies, install
        // marker AND the installation key that sealed the record —
        // while the ProgramData copy survived. Under the
        // newly minted key they cannot verify; that must read as
        // "installed before, activate", never as tampering, and
        // must never re-grant a fresh demo.
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var marker = Path.Combine(dir, "install.id");
        TrialStore Store(InstallationKeyStore keys) => new(keys, Fp(RawA),
            Path.Combine(dir, "trs.stc"), Path.Combine(dir, "trl.stc"),
            () => new DateTime(2026, 12, 30, 6, 0, 0, DateTimeKind.Utc),
            programDataPath: Path.Combine(dir, "programdata-demo.dat"),
            useRegistry: false,
            installMarkerPath: marker,
            roamingPath: Path.Combine(dir, "roaming-demo.dat"));

        var firstKeys = new InstallationKeyStore(Path.Combine(dir, "iky.stc"));
        Assert.Equal(TrialState.Active,
            Store(firstKeys).Evaluate(createIfMissing: true).State);

        // Delete the local folder's contents, key included.
        File.Delete(Path.Combine(dir, "trs.stc"));
        File.Delete(Path.Combine(dir, "trl.stc"));
        File.Delete(marker);
        File.Delete(Path.Combine(dir, "iky.stc"));

        // A fresh installation key is minted on next run.
        var freshKeys = new InstallationKeyStore(Path.Combine(dir, "iky.stc"));
        Assert.False(File.Exists(Path.Combine(dir, "roaming-demo.dat")));
        var after = Store(freshKeys).Evaluate(createIfMissing: true);
        Assert.Equal(TrialState.Reinstalled, after.State);
        Assert.NotEqual(TrialState.Tampered, after.State);
        Assert.NotEqual(TrialState.Active, after.State);
    }

    [Fact]
    public void Demo_DivergentCopyIsTamper()
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var keyStore = new InstallationKeyStore(Path.Combine(dir, "installation-key.dat"));
        TrialStore Store(string sub) => new(keyStore, Fp(RawA),
            Path.Combine(dir, sub, "trial.dat"), Path.Combine(dir, sub, "trial.json"),
            () => new DateTime(2026, 12, 30, 6, 0, 0, DateTimeKind.Utc),
            programDataPath: Path.Combine(dir, sub, "demo.dat"),
            useRegistry: false,
            installMarkerPath: Path.Combine(dir, sub, "install.id"),
            roamingPath: Path.Combine(dir, sub, "roaming.dat"));
        Directory.CreateDirectory(Path.Combine(dir, "a"));
        Directory.CreateDirectory(Path.Combine(dir, "b"));
        Store("a").Evaluate(createIfMissing: true);
        Store("b").Evaluate(createIfMissing: true);
        // Plant b's record over a's app-data copy: identities differ.
        File.Copy(Path.Combine(dir, "b", "trial.json"),
            Path.Combine(dir, "a", "trial.json"), overwrite: true);
        Assert.Equal(TrialState.Tampered, Store("a").Evaluate().State);
    }

    [Fact]
    public void Demo_LegacyRoamingCopy_MergedOnceThenFileAndFolderDeleted()
    {
        // Man 2026-12-30: writes only to ProgramData and
        // AppData\Local. A legacy roaming copy is read once —
        // its higher counter merges — then its file and opaque
        // folder are deleted and never rewritten.
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var keyStore = new InstallationKeyStore(Path.Combine(dir, "iky.stc"));
        var roamingDir = Path.Combine(dir,
            "{7C4E9A21-5B8D-4F03-9E6A-2D1C8B47F530}");
        var roaming = Path.Combine(roamingDir,
            "3f9a1c7e-8b24-4d6f-a512-9e07c3b8d461.dat");
        var programData = Path.Combine(dir, "programdata-demo.dat");
        TrialStore Store() => new(keyStore, Fp(RawA),
            Path.Combine(dir, "trs.stc"), Path.Combine(dir, "trl.stc"),
            () => new DateTime(2026, 12, 30, 6, 0, 0, DateTimeKind.Utc),
            programDataPath: programData,
            useRegistry: false,
            installMarkerPath: Path.Combine(dir, "install.id"),
            roamingPath: roaming);

        Assert.Equal(TrialState.Active,
            Store().Evaluate(createIfMissing: true, journalVouchersUsed: 10).State);
        Assert.False(File.Exists(roaming));
        var earlierProgramData = File.ReadAllText(programData);
        var earlierSecurity = File.ReadAllBytes(Path.Combine(dir, "trs.stc"));
        var earlierAppData = File.ReadAllBytes(Path.Combine(dir, "trl.stc"));
        Assert.Equal(20, Store()
            .Evaluate(journalVouchersUsed: 20).DocumentsUsed);
        Assert.False(File.Exists(roaming));
        // Simulate the pre-change build: the count-20 record also
        // sits in roaming, while Local/ProgramData roll back to 10,
        // so only the legacy read can restore the count.
        Directory.CreateDirectory(roamingDir);
        File.Copy(programData, roaming);
        File.WriteAllText(programData, earlierProgramData);
        File.WriteAllBytes(Path.Combine(dir, "trs.stc"), earlierSecurity);
        File.WriteAllBytes(Path.Combine(dir, "trl.stc"), earlierAppData);

        var merged = Store().Evaluate();
        Assert.Equal(TrialState.Active, merged.State);
        Assert.Equal(20, merged.DocumentsUsed);
        Assert.False(File.Exists(roaming));
        Assert.False(Directory.Exists(roamingDir));
        // Converged record now lives in ProgramData; roaming
        // stays deleted on the next evaluation.
        Assert.Equal(20, Store().Evaluate().DocumentsUsed);
        Assert.False(File.Exists(roaming));
    }

    [Fact]
    public void Demo_LegacyRoamingOnlyAfterLocalDeletion_ReinstalledPreservedInProgramData()
    {
        // Legacy roaming is the sole surviving copy and the Local
        // folder (key included) is gone: reinstall, not tamper,
        // never a fresh demo. The unverifiable envelope is
        // preserved verbatim in ProgramData before the roaming
        // file/folder are deleted, so the verdict survives.
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var roamingDir = Path.Combine(dir,
            "{7C4E9A21-5B8D-4F03-9E6A-2D1C8B47F530}");
        var roaming = Path.Combine(roamingDir,
            "3f9a1c7e-8b24-4d6f-a512-9e07c3b8d461.dat");
        var programData = Path.Combine(dir, "programdata-demo.dat");
        var marker = Path.Combine(dir, "install.id");
        TrialStore Store(InstallationKeyStore keys) => new(keys, Fp(RawA),
            Path.Combine(dir, "trs.stc"), Path.Combine(dir, "trl.stc"),
            () => new DateTime(2026, 12, 30, 6, 0, 0, DateTimeKind.Utc),
            programDataPath: programData,
            useRegistry: false,
            installMarkerPath: marker,
            roamingPath: roaming);

        var firstKeys = new InstallationKeyStore(Path.Combine(dir, "iky.stc"));
        Assert.Equal(TrialState.Active, Store(firstKeys)
            .Evaluate(createIfMissing: true, journalVouchersUsed: 7).State);
        // Pre-change build had also written roaming; then the
        // whole Local folder and the ProgramData copy are deleted.
        Directory.CreateDirectory(roamingDir);
        File.Copy(programData, roaming);
        File.Delete(Path.Combine(dir, "trs.stc"));
        File.Delete(Path.Combine(dir, "trl.stc"));
        File.Delete(marker);
        File.Delete(Path.Combine(dir, "iky.stc"));
        File.Delete(programData);

        var freshKeys = new InstallationKeyStore(Path.Combine(dir, "iky.stc"));
        var after = Store(freshKeys).Evaluate(createIfMissing: true);
        Assert.Equal(TrialState.Reinstalled, after.State);
        Assert.NotEqual(TrialState.Tampered, after.State);
        Assert.False(File.Exists(roaming));
        Assert.False(Directory.Exists(roamingDir));
        Assert.True(File.Exists(programData));
        // Evidence preserved: still reinstalled, never re-granted.
        Assert.Equal(TrialState.Reinstalled,
            Store(freshKeys).Evaluate(createIfMissing: true).State);
        Assert.False(File.Exists(roaming));
    }

    [Fact]
    public void Demo_TrialStore_NeverWritesRoamingOrRegistry()
    {
        // Source guard (Man 2026-12-30): Trial.cs writes only to
        // ProgramData and AppData\Local. The registry is read
        // once for legacy migration and then deleted — no key or
        // value is ever created or set.
        var trial = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "app", "SvcApp", "Trial.cs"));
        Assert.DoesNotContain("CreateSubKey", trial);
        Assert.DoesNotContain(".SetValue(", trial);
        Assert.DoesNotContain("WriteRegistryCopy", trial);
        Assert.DoesNotContain("WritePlainCopy(_roamingPath", trial);
        Assert.DoesNotContain("WritePlainCopy(roamingPath", trial);
        Assert.Contains("DeleteValue", trial);
        Assert.Contains("DeleteSubKey", trial);
    }

    // ---------------------------------------------------------------

    [Fact]
    public void License_PerUserEmailPassword_VerifierOnly_FailClosed()
    {
        // Owner 2026-12-31: simple issuance bound to the user's
        // email + small company password; only a PBKDF2 verifier
        // enters the payload, never the plain password.
        var verifier = ActivationCore.CreatePasswordVerifier("small-pass-1");
        Assert.StartsWith("pbkdf2-sha256$600000$", verifier, StringComparison.Ordinal);
        var payloadJson = ActivationCore.BuildLicensePayloadJsonDirect(
            "LIC-TEST-USER", "Test Customer", "Core",
            new List<string> { "ACC" }, 5, 1,
            DateTime.UtcNow, DateTime.UtcNow.AddYears(1), 14,
            Hashes(RawA), userEmail: "User@Example.com",
            passwordVerifier: verifier);
        Assert.DoesNotContain("small-pass-1", payloadJson, StringComparison.Ordinal);
        Assert.True(ActivationCore.PayloadCredentials(payloadJson, out var email, out _));
        Assert.Equal("user@example.com", email);
        Assert.True(ActivationCore.CredentialsMatch(
            payloadJson, " user@example.com ", "small-pass-1"));
        Assert.False(ActivationCore.CredentialsMatch(
            payloadJson, "other@example.com", "small-pass-1"));
        Assert.False(ActivationCore.CredentialsMatch(
            payloadJson, "user@example.com", "wrong-pass"));
        Assert.False(ActivationCore.CredentialsMatch(payloadJson, null, null));
        // Half-bound payload (email without verifier) never matches.
        var half = ActivationCore.BuildLicensePayloadJsonDirect(
            "LIC-TEST-HALF", "Test Customer", "Core",
            new List<string> { "ACC" }, 5, 1,
            DateTime.UtcNow, DateTime.UtcNow.AddYears(1), 14,
            Hashes(RawA), userEmail: "user@example.com");
        Assert.False(ActivationCore.CredentialsMatch(
            half, "user@example.com", "small-pass-1"));
        // Unbound legacy/developer payload needs no credentials.
        var unbound = ActivationCore.BuildLicensePayloadJsonDirect(
            "LIC-TEST-LEGACY", "Test Customer", "Core",
            new List<string> { "ACC" }, 5, 1,
            DateTime.UtcNow, DateTime.UtcNow.AddYears(1), 14,
            Hashes(RawA), isDeveloper: true, bindingMode: "Legacy");
        Assert.True(ActivationCore.CredentialsMatch(unbound, null, null));
        Assert.False(ActivationCore.IsValidEmail("not-an-email"));
        Assert.True(ActivationCore.IsValidEmail("user@example.com"));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
               && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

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
            ReasonClass = "fingerprint",
            Seq = 1,
            IssuedAtUtc = DateTime.UtcNow
        });
        var accepted = store.Accept(Env(mismatch), "dev-test-1", "LIC-TEST-1");
        Assert.NotNull(accepted);
        service.ApplyVerdictOverlay(accepted!.ReasonClass);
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
        Assert.Equal("license-limit", service.DemoReasonClass);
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
        public void LogInfo(string logClass, string message) { }
        public void LogWarning(string logClass, string message) { }
        public void LogError(string logClass, string message, Exception? ex = null) { }
        public void LogError(string logClass, string code, string message, Exception? ex = null) { }
        public void LogDebug(string logClass, string message) { }
        public void LogLifecycle(string eventName, string message = "") { }
        public void LogOperation(string logClass, string action, string message) { }
        public void LogAuthAttempt(string username, bool success, string? reason = null) { }
        public void LogFileAccess(string filePath, string purpose, bool success = true, string? reason = null) { }
        public void LogSecurity(string eventType, string message, string? username = null) { }
    }
}

/// <summary>Clock guard (Man 2026-12-25): date, time and UTC are
/// the same everywhere and protected from tampering. One central
/// AppClock; UTC instants; company-zone business dates; effective
/// time never moves backwards; protected ratchet store.</summary>
public sealed class ClockGuardT
{
    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void RollbackFloorsEffectiveTime()
    {
        var high = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
        var rolled = AppClock.Evaluate(high.AddDays(-30), 1_000_000, high);
        Assert.True(rolled.RollbackSuspected);
        Assert.Equal(high, rolled.EffectiveUtc);
        Assert.Equal(high, rolled.HighWaterUtc);

        // Ordinary correction inside tolerance is not tampering.
        var corrected = AppClock.Evaluate(high.AddMinutes(-5), 1_000_000, high);
        Assert.False(corrected.RollbackSuspected);
        Assert.Equal(high, corrected.EffectiveUtc);
    }

    [Fact]
    public void MonotonicElapsedProvesTimeInsideOneBoot()
    {
        var anchor = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
        // Wall rolled back an hour, but 30 monotonic minutes passed.
        var obs = AppClock.Evaluate(
            anchor.AddHours(-1), 1_800_000, anchor, anchor, 0);
        Assert.True(obs.RollbackSuspected);
        Assert.Equal(anchor.AddMinutes(30), obs.EffectiveUtc);

        // Forward jump inside one boot is flagged.
        var jump = AppClock.Evaluate(
            anchor.AddDays(2), 60_000, anchor, anchor, 0);
        Assert.True(jump.ForwardJumpSuspected);
    }

    [Fact]
    public void BusinessDateIsCompanyZoneFromSameUtcInstant()
    {
        try
        {
            // 21:30 UTC = 00:30 next day in Kuwait (+03).
            var utc = new DateTimeOffset(2026, 12, 25, 21, 30, 0, TimeSpan.Zero);
            AppClock.ConfigureForTests(new FakeTime(utc));
            Assert.True(AppClock.ConfigureBusinessZone("KW"));
            Assert.Equal(new DateOnly(2026, 12, 26), AppClock.BusinessDate);
            Assert.Equal(utc, AppClock.WallUtcNow);
            Assert.Equal(0, AppClock.LocalNowOffset.Hour);
            Assert.Equal(30, AppClock.LocalNowOffset.Minute);

            Assert.NotNull(AppClock.ResolveZone("Kuwait"));
            Assert.NotNull(AppClock.ResolveZone("Asia/Kuwait"));
            Assert.Null(AppClock.ResolveZone("Not/AZone"));
            Assert.Null(AppClock.ResolveZone(""));
            // Damascus only when Syria is actually the company.
            Assert.Equal("Asia/Damascus", AppClock.ResolveZone("SY")?.Id
                ?? AppClock.ResolveZone("Asia/Damascus")?.Id);
        }
        finally
        {
            AppClock.ConfigureForTests(null, TimeZoneInfo.Local);
            AppClock.ConfigureBusinessZone(null);
        }
    }

    [Fact]
    public void LastSeenStoreRatchetsAndRejectsPlainForgery()
    {
        var dir = Path.Combine(Path.GetTempPath(),
            "clockguard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "lastseen.dat");
            var store = new LastSeenStore(path);
            var high = new DateTime(2026, 12, 25, 18, 0, 0, DateTimeKind.Utc);
            store.Write(high);
            store.Write(high.AddDays(-30)); // ratchet: never back
            Assert.Equal(high, store.Read());

            // Plain forged earlier timestamp over the protected
            // main copy: ignored, tamper flagged, backup wins.
            File.WriteAllText(path, high.AddDays(-30).ToString("O",
                System.Globalization.CultureInfo.InvariantCulture));
            var reread = new LastSeenStore(path);
            Assert.Equal(high, reread.Read());
            Assert.True(reread.TamperSuspected);

            // Deleting the main copy does not reset the mark.
            File.Delete(path);
            Assert.Equal(high, new LastSeenStore(path).Read());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LegacyPlainValueUpgradesToProtectedFormat()
    {
        var dir = Path.Combine(Path.GetTempPath(),
            "clockguard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "lastseen.dat");
            var legacy = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
            File.WriteAllText(path, legacy.ToString("O",
                System.Globalization.CultureInfo.InvariantCulture));
            var store = new LastSeenStore(path);
            Assert.Equal(legacy, store.Read());
            store.Observe();
            // After upgrade both copies exist and read back at
            // or after the legacy mark.
            Assert.True(File.Exists(path + ".bak"));
            Assert.True(new LastSeenStore(path).Read() >= legacy);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void NoDirectWallClockReadsOutsideAppClock()
    {
        var root = FindRepoRoot();
        var offenders = new List<string>();
        foreach (var area in new[] { "app", "src", "svc" })
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, area), "*.cs",
                     SearchOption.AllDirectories))
        {
            if (file.EndsWith(Path.Combine("Dom", "NumFmt.cs"),
                    StringComparison.OrdinalIgnoreCase))
                continue;
            var text = File.ReadAllText(file);
            foreach (var pattern in new[]
                     {
                         "DateTime.Today", "DateTime.Now", "DateTime.UtcNow",
                         "DateTimeOffset.Now", "DateTimeOffset.UtcNow"
                     })
                if (text.Contains(pattern, StringComparison.Ordinal))
                    offenders.Add($"{Path.GetRelativePath(root, file)}: {pattern}");
        }
        Assert.True(offenders.Count == 0,
            "Direct wall-clock reads bypass AppClock:\n" +
            string.Join("\n", offenders));

        // PostgreSQL sessions pinned to UTC; migration 215 both.
        Assert.Contains("timezone=UTC",
            File.ReadAllText(Path.Combine(root, "src", "Infra", "GuardedDb.cs")));
        Assert.Contains("215_clock_guard.sql",
            File.ReadAllText(Path.Combine(root, "dba", "mig", "sqlite", "sys.sql")));
        Assert.Contains("215_clock_guard.sql",
            File.ReadAllText(Path.Combine(root, "dba", "mig", "postgresql", "sys.sql")));
        // No silent Damascus default.
        Assert.DoesNotContain("Asia/Damascus",
            File.ReadAllText(Path.Combine(root, "cfg", "appset.json")));
    }

    private static string FindRepoRoot()
    {
        // dba/mig alone is not the repo marker: the migrations
        // are copied into the test bin output, so that check
        // matched the bin folder itself in CI and root/app did
        // not exist. The project file only exists at the root.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !(File.Exists(Path.Combine(dir.FullName,
                     "ShouTech.ERP.csproj")) &&
                 Directory.Exists(Path.Combine(dir.FullName,
                     "dba", "mig"))))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
