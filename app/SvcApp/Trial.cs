// ========================================================================
// FILE: Services/Trial.cs
// PROJECT: SHOUTECH ERP — demo mode: 50 entries or invoices,
// display only (owner directive 2026-12-30; this REPLACES the
// former 15-day / 100-journal-voucher trial entirely — there is
// no 15-day mode and no 100 limit anymore)
//
// The trial is an entitlement SOURCE inside the existing chain
// (Dongle → LicenseFile → Online → Trial → DevMode), never a
// parallel licensing system. The demo starts empty — the trial
// grants full features on the user's own fresh company — and
// turns off after 50 entries or invoices (every posted invoice
// collects as one journal entry, so the journal count is the
// combined counter) into the existing view-only demo state.
// There is no time limit. A journal voucher
// is the collector for any accounting operation: every posted
// journal entry counts once (each cash-journal line posts as its
// own entry, so it counts once too). The used count lives in the
// signed payload and merges monotonically (maximum wins), fed by
// the live journal_entries count, so deleting entries or a copy
// never buys vouchers back.
//
// Anti-reset design (study): the trial record is an RSA-PSS-signed
// envelope (license shape) signed with the per-installation key,
// bound to the device fingerprint, kept in redundant copies in
// AppData\Local (DPAPI-protected store and app-data copy), in an
// opaque ProgramData copy, and in the company database. Those are
// the only places the program writes (Man 2026-12-30): the former
// AppData\Roaming copy and the HKCU/HKLM registry copies are
// legacy only — read once for migration, then deleted (file and
// its folder when empty; registry value, and its key when empty)
// once the record is preserved in Local/ProgramData.
// Evaluation merges every readable copy — earliest signed start
// wins, latest last-seen wins, all copies rewritten converged —
// so deleting one copy restarts nothing. Effective time is
// max(now, lastSeen): turning the clock back never extends the
// trial. A present copy that fails verification with no valid
// copy beside it fails safe to EXPIRED, never to a fresh trial.
// Zero copies anywhere is the genuine first run.
//
// Honest limit (study): a desktop program cannot be made
// uncrackable. This makes casual resetting fail and real cracking
// deliberate, skilled work — signed, device-bound, tamper-evident.
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.Domain;

namespace ShouTech.App.Services
{
    /// <summary>The signed trial payload. Serialized once, signed
    /// verbatim, carried in a LicenseEnvelope — a trial record means
    /// the same thing however it was stored.</summary>
    public sealed class TrialPayload
    {
        public string TrialId { get; set; } = string.Empty;
        public Dictionary<string, string> Fingerprint { get; set; } = new();
        public DateTime StartedUtc { get; set; }
        public DateTime ExpiresUtc { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public long Seq { get; set; }
        /// <summary>Journal vouchers consumed (posted journal
        /// entries). Monotonic: merges take the maximum.</summary>
        public long JournalVouchersUsed { get; set; }
        /// <summary>Protection-dongle serial when one is present:
        /// the counter is bound to it, so the dongle carries the
        /// demo usage with it between devices.</summary>
        public string DongleSerial { get; set; } = string.Empty;
        /// <summary>Installation marker id. A surviving signed
        /// record whose install id no longer matches the marker on
        /// disk means delete + reinstall on this device.</summary>
        public string InstallId { get; set; } = string.Empty;
    }

    public enum TrialState
    {
        NotStarted,
        Active,
        Expired,
        Tampered,
        ForeignDevice,
        /// <summary>Demo record survives in protected copies but
        /// the installation marker is gone/different: the program
        /// was deleted and reinstalled on this device. Work stops
        /// until activation; data is preserved.</summary>
        Reinstalled
    }

    public sealed record TrialEvaluation(
        TrialState State,
        TrialPayload? Payload,
        DateTime EffectiveNowUtc,
        string? FailureCode)
    {
        public long DocumentsUsed => Payload?.JournalVouchersUsed ?? 0;

        public long DocumentsRemaining => Math.Max(0,
            TrialStore.DemoDocumentLimit - DocumentsUsed);
    }

    /// <summary>
    /// The redundant trial-record store. Written copies live only
    /// in AppData\Local (the DPAPI-protected security store and
    /// the app-data copy) and in the opaque ProgramData copy; the
    /// company-database copy is merged by the provider when a
    /// company is bound (TrialDbStore). The roamingPath and
    /// useRegistry seams address the LEGACY roaming/registry
    /// copies: read once, migrated, then deleted — never written.
    /// All seams (paths, key, fingerprint, clock) are injectable
    /// for the harness.
    /// </summary>
    public sealed class TrialStore
    {
        public const int DemoDocumentLimit = 50;

        private readonly string _securityPath;
        private readonly string _appDataPath;
        private readonly string? _programDataPath;
        private readonly bool _useRegistry;
        private readonly string? _installMarkerPath;
        private readonly string? _roamingPath;
        private readonly InstallationKeyStore _keyStore;
        private readonly FingerprintSvc _fingerprint;
        private readonly Func<DateTime> _clock;

        public TrialStore(
            InstallationKeyStore keyStore,
            FingerprintSvc fingerprint,
            string? securityPath = null,
            string? appDataPath = null,
            Func<DateTime>? clock = null,
            string? programDataPath = null,
            bool useRegistry = true,
            string? installMarkerPath = null,
            string? roamingPath = null)
        {
            _keyStore = keyStore;
            _fingerprint = fingerprint;
            _securityPath = securityPath ?? Path.Combine(AppPaths.Security, "trs.stc");
            _appDataPath = appDataPath ?? Path.Combine(AppPaths.Cfg, "trl.stc");
            _clock = clock ?? (() => AppClock.UtcNow);
            _programDataPath = programDataPath;
            _useRegistry = useRegistry;
            _installMarkerPath = installMarkerPath;
            _roamingPath = roamingPath;
        }

        public string SecurityPath => _securityPath;
        public string AppDataPath => _appDataPath;

        /// <summary>Evaluates the trial from every readable copy
        /// (the database copy, when supplied, joins the merge).
        /// Side effect: all file copies are rewritten converged, so
        /// a deleted copy is restored from its survivors and
        /// last-seen only ever moves forward.</summary>
        public TrialEvaluation Evaluate(string? dbEnvelopeJson = null, bool createIfMissing = true,
            long journalVouchersUsed = 0)
        {
            var now = _clock();
            var device = _fingerprint.Collect();

            // Origin matters: local copies live inside the app-data
            // folder with the installation key that sealed them;
            // redundant copies survive outside it. If the whole
            // local folder (key included) is deleted, surviving
            // redundant copies can no longer verify under the newly
            // minted key — that is a reinstall, not tampering.
            // Anti-reset redundancy (Man 2026-12-30): the signed
            // record also lives in opaque ProgramData, so deleting
            // the Local folders and reinstalling does not reset the
            // demo counter. The company-database copy and the device
            // fingerprint bind it further; when the company server
            // exists it knows the device/email and never re-grants,
            // and a present dongle carries the counter in the signed
            // payload. Honest limit: a fully offline device with
            // every trace deleted or a fresh Windows cannot be
            // prevented absolutely without a server or dongle.
            // Legacy roaming/registry copies (and the pre-opaque
            // ProgramData file) join this one evaluation so their
            // record is not lost, then are deleted once preserved
            // in Local/ProgramData — the only written locations.
            var programDataText = ReadPlainCopy(ProgramDataCopyPath);
            var roamingPath = _roamingPath ?? LegacyRoamingPath;
            var roamingExists = File.Exists(roamingPath);
            var roamingText = roamingExists ? ReadPlainCopy(roamingPath) : null;
            var legacyProgramDataExists = _programDataPath is null
                && File.Exists(LegacyProgramDataPath);
            var legacyProgramDataText = legacyProgramDataExists
                ? ReadPlainCopy(LegacyProgramDataPath) : null;
            var registryUserText = _useRegistry
                ? ReadRegistryCopy(localMachine: false) : null;
            var registryMachineText = _useRegistry
                ? ReadRegistryCopy(localMachine: true) : null;
            var legacyTexts = new[]
                {
                    roamingText, legacyProgramDataText,
                    registryUserText, registryMachineText
                }
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t!)
                .ToList();
            // A legacy file that exists but cannot be read still
            // counts as a surviving redundant copy: it must never
            // read as "no record anywhere" and re-grant the demo,
            // and it is not deleted until its evidence is
            // preserved or superseded by a converged record.
            var legacyUnreadable =
                (roamingExists && roamingText is null)
                || (legacyProgramDataExists && legacyProgramDataText is null);
            var legacyPresent = legacyTexts.Count > 0 || legacyUnreadable;

            // Delete the legacy copies only when this evaluation
            // preserved their evidence in Local/ProgramData (or
            // they carried none — an empty file/value/folder). If
            // every preservation write failed, keep them and retry
            // the migration next run instead of losing the record.
            void CleanupLegacy(bool preserved)
            {
                if (!legacyPresent || preserved)
                    DeleteLegacyCopies();
            }

            var copies = new List<(string? Text, bool Local, bool Legacy)>();
            copies.Add((ReadSecurityCopy(), true, false));
            copies.Add((ReadAppDataCopy(), true, false));
            copies.Add((programDataText, false, false));
            copies.Add((roamingText, false, true));
            copies.Add((legacyProgramDataText, false, true));
            copies.Add((registryUserText, false, true));
            copies.Add((registryMachineText, false, true));
            if (!string.IsNullOrWhiteSpace(dbEnvelopeJson))
                copies.Add((dbEnvelopeJson, true, false));

            var valid = new List<(TrialPayload Payload, string Envelope, bool Legacy)>();
            var tamperedPresent = false;
            var anyPresent = false;
            // A local file that exists but could not even be read
            // (corrupt container) still counts as a local copy:
            // its failure is tampering, never a reinstall.
            var localPresent = LocalCopyFileExists();
            var redundantPresent = false;

            foreach (var (copy, local, legacy) in copies)
            {
                if (string.IsNullOrWhiteSpace(copy))
                    continue;
                anyPresent = true;
                if (local) localPresent = true; else redundantPresent = true;
                var payload = TryVerify(copy);
                if (payload is null)
                {
                    tamperedPresent = true;
                    continue;
                }
                valid.Add((payload, copy, legacy));
            }
            if (legacyUnreadable)
            {
                anyPresent = true;
                redundantPresent = true;
                tamperedPresent = true;
            }

            var applicable = valid
                .Where(x => FingerprintMatcher.Evaluate(x.Payload.Fingerprint, device.Components).Kind != FpMatchKind.Mismatch)
                .ToList();
            var applicablePayloads = applicable.Select(x => x.Payload).ToList();

            // Copies verify against each other: two different demo
            // identities on one device means a copy was replaced.
            if (applicablePayloads.Select(p => p.TrialId)
                    .Distinct(StringComparer.Ordinal).Count() > 1)
            {
                // Preserve the tamper evidence in the allowed
                // locations before deleting any legacy copy: one
                // divergent envelope in Local, the other in
                // ProgramData, so the next evaluation still sees
                // two identities. If either write fails the legacy
                // copies stay and the migration retries.
                if (applicable.Where(x => !x.Legacy)
                        .Select(x => x.Payload.TrialId)
                        .Distinct(StringComparer.Ordinal).Count() > 1)
                {
                    // Divergence already lives in allowed copies;
                    // legacy copies carry no unique evidence.
                    CleanupLegacy(preserved: true);
                }
                else if (legacyPresent)
                {
                    var first = applicable[0];
                    var second = applicable.First(x => !string.Equals(
                        x.Payload.TrialId, first.Payload.TrialId,
                        StringComparison.Ordinal));
                    CleanupLegacy(WriteAppDataCopy(first.Envelope)
                        && WritePlainCopy(ProgramDataCopyPath, second.Envelope));
                }
                else
                    DeleteLegacyCopies();
                AppHost.Errors.Report(
                    ErrorCodes.TrialTampered,
                    new InvalidOperationException(
                        "Demo record copies disagree on identity."),
                    "Trial.Evaluate");
                return new TrialEvaluation(TrialState.Tampered, null, now,
                    ErrorCodes.TrialTampered);
            }

            // Reinstall detection: a surviving signed record bound
            // to a previous installation marker, while the marker
            // on disk is missing or different, means the program
            // was deleted and reinstalled on this device. Stop
            // until activation; never delete data, never re-grant.
            var marker = ReadInstallMarker();
            var recordedInstall = applicablePayloads
                .Select(p => p.InstallId)
                .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
            if (recordedInstall is not null &&
                !string.Equals(recordedInstall, marker, StringComparison.Ordinal))
            {
                // Migrate a legacy-only record into Local/
                // ProgramData (install id and counter preserved,
                // marker untouched) before deleting the legacy
                // copies, or the next run would re-grant the demo.
                if (legacyPresent)
                    CleanupLegacy(WriteCopies(MergePayloads(
                        applicablePayloads, recordedInstall, now,
                        journalVouchersUsed, device.Components)));
                else
                    DeleteLegacyCopies();
                return new TrialEvaluation(TrialState.Reinstalled,
                    applicablePayloads.OrderBy(p => p.StartedUtc).First(), now,
                    ErrorCodes.TrialExpired);
            }

            if (applicable.Count == 0)
            {
                if (valid.Count > 0)
                {
                    // Signed records exist, but for another device:
                    // a copied trial never starts here. Preserve a
                    // foreign envelope in ProgramData (Local as
                    // fallback) before deleting legacy copies, or
                    // the next run would start a fresh trial here.
                    if (legacyPresent)
                    {
                        var foreign = valid.Any(x => x.Legacy)
                            ? valid.First(x => x.Legacy) : valid[0];
                        CleanupLegacy(
                            WritePlainCopy(ProgramDataCopyPath, foreign.Envelope)
                            || WriteAppDataCopy(foreign.Envelope));
                    }
                    else
                        DeleteLegacyCopies();
                    return new TrialEvaluation(TrialState.ForeignDevice, null, now, ErrorCodes.LicenseBindingMismatch);
                }

                if (tamperedPresent && !localPresent && redundantPresent
                    && string.IsNullOrWhiteSpace(ReadInstallMarker()))
                {
                    // Every local trace is gone — app-data copies,
                    // install marker and the installation key that
                    // sealed the record — while redundant copies
                    // survive outside the deleted folder. They fail
                    // verification only because the key is new.
                    // That is delete + reinstall on this device:
                    // stop until activation, never re-grant the
                    // demo, and never accuse the user of tampering.
                    // Preserve one unverifiable legacy envelope
                    // verbatim in ProgramData before deleting the
                    // legacy copies: ProgramData (never Local, or
                    // the classification would flip to tampering)
                    // keeps proving a record survived the deletion.
                    if (legacyPresent)
                        CleanupLegacy(
                            !string.IsNullOrWhiteSpace(programDataText)
                            || (legacyTexts.Count > 0 && WritePlainCopy(
                                ProgramDataCopyPath, legacyTexts[0])));
                    else
                        DeleteLegacyCopies();
                    return new TrialEvaluation(TrialState.Reinstalled,
                        null, now, ErrorCodes.TrialExpired);
                }

                if (tamperedPresent || anyPresent)
                {
                    // Something was here and does not verify: fail
                    // safe to expired, never to a fresh trial.
                    // Legacy copies are deleted only once tamper
                    // evidence remains in an allowed location: a
                    // local copy, the ProgramData copy, or the
                    // legacy envelope preserved verbatim there.
                    if (legacyPresent)
                        CleanupLegacy(localPresent
                            || !string.IsNullOrWhiteSpace(programDataText)
                            || (legacyTexts.Count > 0 && WritePlainCopy(
                                ProgramDataCopyPath, legacyTexts[0])));
                    else
                        DeleteLegacyCopies();
                    AppHost.Errors.Report(
                        ErrorCodes.TrialTampered,
                        new InvalidOperationException("A trial record is present but does not verify."),
                        "Trial.Evaluate");
                    return new TrialEvaluation(TrialState.Tampered, null, now, ErrorCodes.TrialTampered);
                }

                if (!createIfMissing)
                {
                    // No record anywhere; still clear empty legacy
                    // containers (file/folder, value/key).
                    DeleteLegacyCopies();
                    return new TrialEvaluation(TrialState.NotStarted, null, now, null);
                }

                // Genuine first run: start the trial.
                var started = new TrialPayload
                {
                    TrialId = Guid.NewGuid().ToString("N"),
                    Fingerprint = new Dictionary<string, string>(device.Components),
                    StartedUtc = now,
                    ExpiresUtc = DateTime.MaxValue,
                    LastSeenUtc = now,
                    Seq = 1,
                    InstallId = EnsureInstallMarker(),
                    JournalVouchersUsed = Math.Max(0, journalVouchersUsed)
                };
                WriteCopies(started);
                DeleteLegacyCopies();
                return started.JournalVouchersUsed >= DemoDocumentLimit
                    ? new TrialEvaluation(TrialState.Expired, started, now, ErrorCodes.TrialExpired)
                    : new TrialEvaluation(TrialState.Active, started, now, null);
            }

            // Merge: earliest signed start wins (a later copy can
            // never restart the clock), latest last-seen wins.
            var merged = MergePayloads(applicablePayloads,
                recordedInstall, now, journalVouchersUsed,
                device.Components);

            // Effective time never goes backwards: a rolled-back
            // clock evaluates at last-seen, so it buys no time.
            var effectiveNow = merged.LastSeenUtc;

            // Converged record written to Local + ProgramData;
            // the legacy copies it subsumes are then deleted.
            CleanupLegacy(WriteCopies(merged));

            return effectiveNow >= merged.ExpiresUtc
                   || merged.JournalVouchersUsed >= DemoDocumentLimit
                ? new TrialEvaluation(TrialState.Expired, merged, effectiveNow, ErrorCodes.TrialExpired)
                : new TrialEvaluation(TrialState.Active, merged, effectiveNow, null);
        }

        private TrialPayload MergePayloads(
            List<TrialPayload> applicable, string? recordedInstall,
            DateTime now, long journalVouchersUsed,
            IReadOnlyDictionary<string, string> fingerprint)
        {
            var lastSeen = applicable.Max(p => p.LastSeenUtc);
            return new TrialPayload
            {
                TrialId = applicable.OrderBy(p => p.StartedUtc).First().TrialId,
                Fingerprint = new Dictionary<string, string>(fingerprint),
                StartedUtc = applicable.Min(p => p.StartedUtc),
                ExpiresUtc = DateTime.MaxValue,
                LastSeenUtc = lastSeen > now ? lastSeen : now,
                Seq = applicable.Max(p => p.Seq) + 1,
                InstallId = recordedInstall ?? EnsureInstallMarker(),
                DongleSerial = applicable
                    .Select(p => p.DongleSerial)
                    .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)) ?? string.Empty,
                JournalVouchersUsed = Math.Max(
                    applicable.Max(p => p.JournalVouchersUsed),
                    Math.Max(0, journalVouchersUsed))
            };
        }

        /// <summary>The current signed envelope for the database
        /// copy, after evaluation has converged the record.</summary>
        public string? CurrentEnvelopeJson()
            => ReadPlainCopy(_appDataPath) ?? ReadSecurityCopy();

        private TrialPayload? TryVerify(string envelopeJson)
        {
            // The trial record is an encrypted v2 envelope bound to
            // this device (ActivationCore): tampering or a copied
            // record from another device decrypts to nothing.
            string? json;
            using (var rsa = RSA.Create())
            {
                rsa.ImportFromPem(_keyStore.PublicKeyPem);
                json = ActivationCore.TryOpenEncrypted(envelopeJson, rsa, out _);
            }
            if (json is null)
                return null;
            try
            {
                return JsonSerializer.Deserialize<TrialPayload>(json, JsonDefs.AppSetngRead);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private string Sign(TrialPayload payload)
        {
            var json = JsonSerializer.Serialize(payload, JsonDefs.AppSetngRead);
            return ActivationCore.EncryptLicense(
                json, _keyStore.Key,
                ActivationCore.InstallationIdOf(_keyStore.Key), payload.Fingerprint);
        }

        // Opaque GUID-like folder/file names (Man 2026-12-30) in
        // legitimate locations only: never inside Windows system
        // folders, never impersonating Microsoft or Windows.
        // Existence is disclosed in the EULA; opaque names only
        // defeat casual delete-and-reinstall. The ProgramData copy
        // is written; the same names under AppData\Roaming and in
        // the registry are the legacy copies, read once for
        // migration and then deleted, never written.
        private const string OpaqueDir = "{7C4E9A21-5B8D-4F03-9E6A-2D1C8B47F530}";
        private const string OpaqueFile = "3f9a1c7e-8b24-4d6f-a512-9e07c3b8d461.dat";
        private const string LegacyRegistryKey = @"Software\" + OpaqueDir;
        private const string LegacyRegistryValue = "3f9a1c7e8b244d6fa5129e07c3b8d461";

        private static string ProgramDataPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            OpaqueDir, OpaqueFile);

        private string ProgramDataCopyPath => _programDataPath ?? ProgramDataPath;

        private static string LegacyRoamingPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            OpaqueDir, OpaqueFile);

        private static string LegacyProgramDataPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ShouTech", "demo.dat");

        private string InstallMarkerPath => _installMarkerPath ??
            Path.Combine(AppPaths.Settings, "ins.stc");

        private bool LocalCopyFileExists()
            => File.Exists(_securityPath) || File.Exists(_appDataPath)
               || File.Exists(Path.Combine(
                   Path.GetDirectoryName(_securityPath) ?? string.Empty, "trial.dat"))
               || File.Exists(Path.Combine(
                   Path.GetDirectoryName(_appDataPath) ?? string.Empty, "trial.json"));

        private string? ReadInstallMarker()
        {
            try
            {
                return SecSt.Read(InstallMarkerPath,
                    Path.Combine(AppPaths.Settings, "install.id"))?.Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private string EnsureInstallMarker()
        {
            var existing = ReadInstallMarker();
            if (!string.IsNullOrWhiteSpace(existing))
                return existing;
            var created = Guid.NewGuid().ToString("N");
            try
            {
                SecSt.Write(InstallMarkerPath, created,
                    Path.Combine(AppPaths.Settings, "install.id"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Trial.InstallMarker");
            }
            return created;
        }

        /// <summary>Writes the converged record to the only
        /// written locations — AppData\Local and opaque
        /// ProgramData (Man 2026-12-30); never roaming, never the
        /// registry. Returns true when at least one allowed copy
        /// was written, which is what licenses deleting the
        /// legacy copies the record subsumes.</summary>
        private bool WriteCopies(TrialPayload payload)
        {
            var envelope = Sign(payload);
            var appData = WriteAppDataCopy(envelope);
            var security = WriteSecurityCopy(envelope);
            var programData = WritePlainCopy(ProgramDataCopyPath, envelope);
            return appData || security || programData;
        }

        /// <summary>Deletes the legacy copies after migration:
        /// the roaming file and its opaque folder when empty, the
        /// pre-opaque ProgramData file likewise, and the registry
        /// value and its key when empty (HKCU and HKLM). Best
        /// effort: a locked file or an HKLM key the user cannot
        /// delete stays for the next run's retry; nothing here
        /// ever writes a record.</summary>
        private void DeleteLegacyCopies()
        {
            DeleteLegacyFile(_roamingPath ?? LegacyRoamingPath, OpaqueDir);
            if (_programDataPath is null)
                DeleteLegacyFile(LegacyProgramDataPath, "ShouTech");
            if (_useRegistry)
            {
                DeleteRegistryCopy(localMachine: false);
                DeleteRegistryCopy(localMachine: true);
            }
        }

        private void DeleteLegacyFile(string path, string folderName)
        {
            // An injected seam must never alias an allowed copy.
            if (SamePath(path, ProgramDataCopyPath)
                || SamePath(path, _appDataPath)
                || SamePath(path, _securityPath))
                return;
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException)
            {
                return;
            }
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)
                    && string.Equals(Path.GetFileName(dir), folderName,
                        StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(dir)
                    && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir, recursive: false);
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException)
            {
                // Folder not empty or locked: keep it.
            }
        }

        private static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a),
                    Path.GetFullPath(b),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException
                or NotSupportedException or PathTooLongException)
            {
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static string? ReadRegistryCopy(bool localMachine)
        {
            if (!OperatingSystem.IsWindows())
                return null;
            try
            {
                using var key = (localMachine
                        ? Microsoft.Win32.Registry.LocalMachine
                        : Microsoft.Win32.Registry.CurrentUser)
                    .OpenSubKey(LegacyRegistryKey);
                return key?.GetValue(LegacyRegistryValue) as string;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException
                or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        /// <summary>Legacy migration cleanup only: deletes the
        /// former registry copy's value, and its key when nothing
        /// else remains in it. The registry is never written.</summary>
        private static void DeleteRegistryCopy(bool localMachine)
        {
            if (!OperatingSystem.IsWindows())
                return;
            try
            {
                var hive = localMachine
                    ? Microsoft.Win32.Registry.LocalMachine
                    : Microsoft.Win32.Registry.CurrentUser;
                bool keyEmpty;
                using (var key = hive.OpenSubKey(LegacyRegistryKey, writable: true))
                {
                    if (key is null)
                        return;
                    key.DeleteValue(LegacyRegistryValue,
                        throwOnMissingValue: false);
                    keyEmpty = key.ValueCount == 0 && key.SubKeyCount == 0;
                }
                if (!keyEmpty)
                    return;
                using var software = hive.OpenSubKey("Software", writable: true);
                software?.DeleteSubKey(OpaqueDir, throwOnMissingSubKey: false);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException
                or UnauthorizedAccessException or IOException)
            {
                // HKLM may need elevation; the value stays and the
                // migration retries next run. Never written.
            }
        }

        private string? ReadAppDataCopy()
        {
            try
            {
                return SecSt.Read(_appDataPath,
                    Path.Combine(AppPaths.Settings, "trial.json"));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.TrialTampered, ex, "Trial.ReadAppDataCopy");
                return null;
            }
        }

        private bool WriteAppDataCopy(string envelope)
        {
            try
            {
                SecSt.Write(_appDataPath, envelope,
                    Path.Combine(AppPaths.Settings, "trial.json"));
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Trial.WriteAppDataCopy");
                return false;
            }
        }

        private static string? ReadPlainCopy(string path)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.TrialTampered, ex, "Trial.ReadPlainCopy");
                return null;
            }
        }

        private static bool WritePlainCopy(string path, string envelope)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(path, envelope);
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Trial.WritePlainCopy");
                return false;
            }
        }

        private string? ReadSecurityCopy()
        {
            try
            {
                var legacy = Path.Combine(AppPaths.Settings, "trial.dat");
                var readPath = File.Exists(_securityPath) ? _securityPath
                    : File.Exists(legacy) ? legacy : _securityPath;
                if (!File.Exists(readPath))
                    return null;
                var raw = File.ReadAllBytes(readPath);
                var plain = Unprotect(raw);
                return plain is null ? Encoding.UTF8.GetString(raw) : Encoding.UTF8.GetString(plain);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.TrialTampered, ex, "Trial.ReadSecurityCopy");
                return null;
            }
        }

        private bool WriteSecurityCopy(string envelope)
        {
            try
            {
                var dir = Path.GetDirectoryName(_securityPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                var bytes = Encoding.UTF8.GetBytes(envelope);
                File.WriteAllBytes(_securityPath, Protect(bytes));
                SecSt.DeleteLegacy(Path.Combine(AppPaths.Settings, "trial.dat"));
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Trial.WriteSecurityCopy");
                return false;
            }
        }

        // DPAPI calls isolated in their own methods (the
        // InstallationKeyStore pattern): a method that merely
        // references ProtectedData cannot JIT where the Windows-only
        // assembly is absent.
        private static byte[] Protect(byte[] plain)
            => OperatingSystem.IsWindows() ? ProtectWindows(plain) : plain;

        private static byte[] ProtectWindows(byte[] plain)
            => ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

        private static byte[]? Unprotect(byte[] stored)
        {
            try
            {
                return OperatingSystem.IsWindows() ? UnprotectWindows(stored) : stored;
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
            {
                return null;
            }
        }

        private static byte[] UnprotectWindows(byte[] stored)
            => ProtectedData.Unprotect(stored, null, DataProtectionScope.CurrentUser);
    }

    /// <summary>
    /// The company-database trial copy (migration 145,
    /// trial_state). Read/written only while a company is bound;
    /// a missing table (pre-migration database) reads as absent.
    /// The copy makes "delete the app-data files" insufficient to
    /// reset the trial: the record also lives with the data.
    /// </summary>
    public static class TrialDbStore
    {
        public static async Task<string?> ReadAsync(CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(AppState.CurrentCompanyCode))
                return null;
            try
            {
                var cs = DatabaseRuntime.GetConnectionString();
                if (string.IsNullOrWhiteSpace(cs))
                    return null;
                await using var connection = Open(cs);
                await connection.OpenAsync(ct).ConfigureAwait(false);
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT envelope FROM trial_state WHERE id = 1";
                var value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
                return value as string;
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                // Pre-migration database or unbound context: the
                // file copies carry the trial; the DB copy joins
                // once the schema lands. Not an error state.
                return null;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Trial.DbRead");
                return null;
            }
        }

        public static async Task WriteAsync(string envelopeJson, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(AppState.CurrentCompanyCode))
                return;
            try
            {
                var cs = DatabaseRuntime.GetConnectionString();
                if (string.IsNullOrWhiteSpace(cs))
                    return;
                await using var connection = Open(cs);
                await connection.OpenAsync(ct).ConfigureAwait(false);
                await using var command = connection.CreateCommand();
                command.CommandText = DatabaseRuntime.IsPostgreSql()
                    ? "INSERT INTO trial_state (id, envelope, updated_at) VALUES (1, @env, @now) " +
                      "ON CONFLICT (id) DO UPDATE SET envelope = EXCLUDED.envelope, updated_at = EXCLUDED.updated_at"
                    : "INSERT INTO trial_state (id, envelope, updated_at) VALUES (1, @env, @now) " +
                      "ON CONFLICT(id) DO UPDATE SET envelope = excluded.envelope, updated_at = excluded.updated_at";
                var env = command.CreateParameter();
                env.ParameterName = "@env";
                env.Value = envelopeJson;
                command.Parameters.Add(env);
                var now = command.CreateParameter();
                now.ParameterName = "@now";
                now.Value = AppClock.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                command.Parameters.Add(now);
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                // Same pre-migration tolerance as the read path.
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Trial.DbWrite");
            }
        }

        /// <summary>Counts issued accounting vouchers in the open
        /// company from their canonical journal rows. A posted general
        /// journal voucher emits one row; a posted sales/purchase
        /// invoice emits one row for its accounting voucher, so both
        /// kinds consume the same single counter without counting the
        /// invoice header a second time. Draft rows (status 0) do not
        /// count. Reversal rows (status 2) are separately issued
        /// vouchers and count once. Company match accepts its code or
        /// companies-registry GUID. Returns 0 when no company/schema is
        /// bound; the signed payload count still governs.</summary>
        public static long CountJournalVouchers()
        {
            if (string.IsNullOrWhiteSpace(AppState.CurrentCompanyCode))
                return 0;
            try
            {
                var cs = DatabaseRuntime.GetConnectionString();
                if (string.IsNullOrWhiteSpace(cs))
                    return 0;
                using var connection = Open(cs);
                connection.Open();
                return CountOn(connection);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                return 0;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Trial.VoucherCount");
                return 0;
            }
        }

        public static async Task<long> CountJournalVouchersAsync(CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(AppState.CurrentCompanyCode))
                return 0;
            try
            {
                var cs = DatabaseRuntime.GetConnectionString();
                if (string.IsNullOrWhiteSpace(cs))
                    return 0;
                await using var connection = Open(cs);
                await connection.OpenAsync(ct).ConfigureAwait(false);
                return CountOn(connection);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                return 0;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "Trial.VoucherCount");
                return 0;
            }
        }

        private static long CountOn(DbConnection connection)
        {
            // Count the emitted accounting voucher, not the invoice
            // header as a second record: both a posted invoice and a
            // manual posted journal voucher produce one journal row.
            // Drafts are deliberately excluded; reversals are new rows.
            // Companies registry present: match code or its GUID.
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT COUNT(*) FROM journal_entries
                    WHERE status IN (1, 2)
                      AND (CAST(company_id AS TEXT) = @company
                           OR CAST(company_id AS TEXT) IN
                              (SELECT CAST(company_id AS TEXT) FROM companies
                               WHERE company_code = @company))
                    """;
                AddParam(command, "@company", AppState.CurrentCompanyCode!.Trim());
                return Convert.ToInt64(command.ExecuteScalar() ?? 0,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (DbException)
            {
                // No companies registry (single-tenant layout):
                // entries key by the code itself.
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT COUNT(*) FROM journal_entries WHERE status IN (1, 2) AND CAST(company_id AS TEXT) = @company";
                AddParam(command, "@company", AppState.CurrentCompanyCode!.Trim());
                return Convert.ToInt64(command.ExecuteScalar() ?? 0,
                    System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        private static void AddParam(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        private static DbConnection Open(string connectionString)
            => DatabaseRuntime.IsPostgreSql()
                ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
                : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
    }

    /// <summary>
    /// The trial as an entitlement source. Grants full features
    /// (all modules, writable) while the signed record is inside
    /// its 50 entries or invoices; afterwards yields
    /// the expired snapshot that
    /// drives the view-only demo state and the login expired
    /// screen. A real license always outranks it (chain order), so
    /// activation revives the same data untouched.
    /// </summary>
    public sealed class TrialProvider : IEntitlementProvider
    {
        private readonly TrialStore _store;
        private readonly ILogServ _log;
        private readonly Func<Task<string?>> _readDb;
        private readonly Func<string, Task> _writeDb;
        private readonly Func<Task<long>> _countVouchers;

        public TrialProvider(
            TrialStore store,
            ILogServ log,
            Func<Task<string?>>? readDb = null,
            Func<string, Task>? writeDb = null,
            Func<Task<long>>? countVouchers = null)
        {
            _store = store;
            _log = log;
            _readDb = readDb ?? (() => TrialDbStore.ReadAsync());
            _writeDb = writeDb ?? (json => TrialDbStore.WriteAsync(json));
            _countVouchers = countVouchers ?? (() => TrialDbStore.CountJournalVouchersAsync());
        }

        public string Name => "Trial";

        public async Task<EntitlementSnapshot?> TryLoadAsync(CancellationToken ct = default)
        {
            var dbCopy = await _readDb().ConfigureAwait(false);
            var vouchers = await _countVouchers().ConfigureAwait(false);
            var evaluation = _store.Evaluate(dbCopy, createIfMissing: false, vouchers);

            var envelope = _store.CurrentEnvelopeJson();
            if (!string.IsNullOrWhiteSpace(envelope))
                await _writeDb(envelope).ConfigureAwait(false);

            _log.LogInfo("Entitlements",
                $"Trial provider: state={evaluation.State} documentsUsed={evaluation.DocumentsUsed}/{TrialStore.DemoDocumentLimit} code={evaluation.FailureCode ?? "-"}.");

            if (evaluation.State == TrialState.NotStarted)
                return null;

            return evaluation.State switch
            {
                TrialState.Active => new EntitlementSnapshot
                {
                    Status = EntitlementStatus.Valid,
                    Edition = "Trial",
                    IsTrial = true,
                    Modules = DevModeProvider.AllModules,
                    LicenseId = $"TRIAL-{evaluation.Payload!.TrialId[..8]}",
                    CustomerName = "Trial",
                    ExpiresAt = evaluation.Payload.ExpiresUtc,
                    Source = EntitlementSource.Trial,
                    ValidatedAtUtc = evaluation.EffectiveNowUtc
                },
                TrialState.Expired or TrialState.Reinstalled => new EntitlementSnapshot
                {
                    Status = EntitlementStatus.Expired,
                    Edition = "Trial",
                    IsTrial = true,
                    LicenseId = evaluation.Payload is null ? null : $"TRIAL-{evaluation.Payload.TrialId[..8]}",
                    ExpiresAt = evaluation.Payload?.ExpiresUtc,
                    Source = EntitlementSource.Trial,
                    FailureCode = ErrorCodes.TrialExpired,
                    ValidatedAtUtc = evaluation.EffectiveNowUtc
                },
                TrialState.ForeignDevice => new EntitlementSnapshot
                {
                    Status = EntitlementStatus.BindingMismatch,
                    Edition = "Trial",
                    IsTrial = true,
                    Source = EntitlementSource.Trial,
                    FailureCode = ErrorCodes.LicenseBindingMismatch,
                    ValidatedAtUtc = evaluation.EffectiveNowUtc
                },
                _ => new EntitlementSnapshot
                {
                    Status = EntitlementStatus.SignatureInvalid,
                    Edition = "Trial",
                    IsTrial = true,
                    Source = EntitlementSource.Trial,
                    FailureCode = ErrorCodes.TrialTampered,
                    ValidatedAtUtc = evaluation.EffectiveNowUtc
                }
            };
        }
    }
}
