# Licensing & protection build (feat/licensing)

Status: **ready to merge** into `reduce` (central merge; full gate
suite to be re-run on the integrated tree). Base: reduce tip
`4eafea21`. Migrations used: **none** (client-side licensing needs
no schema; the check-in/backup state lives in local files under
AppPaths, exactly as the telemetry study designed).

Governing documents: `~/workspace/research/dongle-module-licensing-design.md`
and `docs/TELEMETRY_BACKUP_STUDY.md` (feat/telemetry-backup).

## What is REAL today

- **Entitlement core** (`Services/Entitlements.cs`): provider chain
  in config order (default Dongle → LicenseFile → Online → DevMode),
  first non-null snapshot wins; the chain always produces an
  explicit snapshot — worst case `NotFound` (view-only), never a
  silent grant. `AppHost.Entitlements` is the one live gate;
  `InitializeAsync` runs in the splash license step (SplWin).
- **LicenseFile provider — fully real**: RSA-PSS-SHA256 signed
  license envelope (`{payload, signature}`, payload signed
  verbatim), verified against the vendor public key (env override
  `SHOUTECH_LICENSE_PUBLIC_KEY` → embedded release key). Payload:
  license id, customer, edition, modules, max users/companies/
  devices, dongle serial, device fingerprint map, issue/expiry,
  grace days, trial/viewer flags. Failure priority: signature →
  dongle binding (LIC-8005 missing / LIC-8006 wrong) → fingerprint
  (LIC-8006) → clock-rollback suspicion (LIC-8006) → expired past
  grace (LIC-8003) → grace (LIC-8009) → Valid.
- **Device fingerprint** (`Services/Fingerprint.cs`): per-component
  SHA-256, domain-separated (`SHOUTECH-FP-v1|<type>|<normalized>`);
  raw serials never leave the machine. Placeholder serials ("To be
  filled by O.E.M.", all-zeros, the Phoenix default UUID, …) count
  as absent. Matcher (study §4.4): 0 substantive changes = Match,
  1 = Drift (same device), ≥2 (or both strong components) =
  Mismatch. Windows collector reads MachineGuid (registry), base
  board/BIOS serials and system-drive volume serial (WMI), first
  physical NIC MAC, machine name; every component is individually
  guarded and collection failures report ONL-8504.
- **Dongle evidence**: `DongleProbe` calls the native
  ST_IsDonglePresent through the existing SecEng interop when the
  engine ships; payload dongle-serial binding consumes config
  serial evidence today and probe-detected serial automatically
  when HID lands.
- **Nav guard**: `RibbonNav.TryHandle` consults
  `Navigation/ModuleMap` (prefix defaults POS/MFG/CRM/HR + the
  design's exceptions; Help/Exit/Menu = PLATFORM, never gated). A
  gated module the license lacks opens **view-only** with a
  once-per-module-per-session LIC-8002 surfacing; the window still
  opens. The check sits at the two funnel points every ribbon path
  passes through (MWin's click dispatch and RibbonNav's head);
  `MainShVM.HandleRibbonAction` is only ever called downstream of
  that funnel, so it deliberately carries no third copy. MWin
  surfaces the snapshot in the status bar
  (edition · source · grace countdown · DEMO state) with a
  persistent demo banner; quick-access buttons route through the
  same click path and are covered.
- **Demo gate**: `IsDemoMode = !CanWrite`, derived at login from
  signed artifacts only (license snapshot + verified server-verdict
  overlay). State-changing entry points refuse with LIC codes at
  the service layer: journal/invoice posting engines, POS posting,
  invoice repository save/post, backup **restore** (backup
  *creation* deliberately stays allowed — study §7.4), and the
  re-pointed AccServ/InvServ facades. UI disabling is presentation
  only.
- **LicenseWin** is the real status/activation surface: snapshot
  (status, edition, source, modules, dongle serial, fingerprint
  ShortId, expiry/grace), **Import signed license file**
  (verified before it may overwrite; a bad file is refused with
  LIC-8007 and the old license stays), online validation, and the
  check-in/backup status section with manual triggers.
- **Check-in + daily backup client** (`Services/CheckIn.cs`):
  allowlist report only (study §4 subsets; a harness test asserts
  the serialized report contains no forbidden key), requests signed
  with a per-installation RSA keypair (private key DPAPI-protected
  on Windows; on non-Windows dev machines only, a plain file —
  Windows DPAPI failure is a hard failure), verdicts RSA-PSS
  verified against the vendor key with per-installation monotonic
  `seq` anti-replay; a MISMATCH-CONFIRMED verdict applies the demo
  overlay via `EntitlementService.ApplyVerdictOverlay`, CLEARED /
  EXEMPT remove it; a missing or corrupt verdict cache means "no
  verdict", never demo. Backup upload: descriptor read from the
  STEI `.stb` manifest, initiate → SHA-256-hashed resumable parts →
  complete, idempotent by PackageId; daily marker per company set
  only after login/company-open; the cycle is triggered from the
  post-login path, **never** the splash/startup critical path.
  Inert when no server URL is configured.
- **SyncServ governed**: the dormant path that snapshotted raw
  local files (including `license.local.json`) for unauthenticated
  POST is retired — snapshot creation now purges legacy artifacts
  and creates nothing; queue processing performs no HTTP and drains
  legacy items. Proven dead by LicHarness (legacy artifacts are
  purged, no snapshot files are created, and the mock records zero
  requests of any kind while the retired methods run).
- **Vendor tooling** (`dev/LicenseCreator.exe`): small offline
  genkey / issue / verify program for creating encrypted license
  files, kept as ONE executable file only. By the owner's order
  (2026-12-31) the source files that produced it (formerly
  `dev/LicCr/`) were deleted from the project; the source is
  recoverable only from git history before that commit. The
  private key is never embedded in the executable. The exe was
  published single-file self-contained win-x64 and is NOT yet
  Windows-tested — the owner must run it, issue a license with
  his key, and import it into ShouTech to prove it. It lives in
  `dev/` with `dev/developer-license.dat`;
  delete the whole `dev/` folder before publishing to customers.
  The installer build fails closed if `dev/`, `LicenseCreator`,
  or `developer-license.dat` reaches the publish output. The release keypair was generated
  2026-11-24; the public half is embedded in
  `VendorKey.ReleasePublicKeyPem`. **The private half is held by
  the owner outside the repository**
  (`~/workspace/vendor-keys/shoutech-vendor-license-private.pem`,
  mode 600 — hand to the owner for offline custody; it is the
  issuance key for every customer license and for verdict signing).
  Note: the embedded key was rotated once during development,
  before any license had been issued against the first pair, so no
  issued license is affected.
- **Errors**: LIC-8002..8009 and ONL-8501..8506 added to
  `ErrorCodes.cs`, all four `Errors/*.json` catalogs, and
  `docs/ERROR_CATALOG.md` (catalog total 185 codes ×4).
- **EULA**: clause 7A (license-condition telemetry/backup +
  demo-conversion enforcement) adopted into
  `docs/legal/EULA_TEMPLATE.md`, replacing the contradictory §7
  sentence; marked pending lawyer review.

## Owner decision — modular offline licensing (2026-12-03)

The commercial default is a signed license file plus a physical USB
security dongle. The file carries modules and limits; the dongle is
the hardware proof. A customer may instead buy a Hardware-bound
license file without a dongle. Both modes are offline after issuance
and use the same entitlement gate.

Implemented in this phase:

- LicensePayload.BindingMode supports Dongle, Hardware, and Legacy.
  Legacy is compatibility-only for existing/developer licenses; the
  vendor issuer does not allow it for new commercial issuance.
- LicenseCreator defaults commercial issuance to Dongle and
  requires an explicit dongle serial. Hardware mode requires at
  least three substantive fingerprint components.
- Hardware mode compares enrolled SHA-256 component hashes at
  runtime, requires at least three comparable components, tolerates
  one component drift, and rejects a multi-component mismatch.
- Dongle mode requires a non-empty serial in the signed payload and
  matching physical serial evidence. A serial typed into app
  configuration is no longer accepted as proof.
- The licensing harness covers matching/foreign hardware, tolerated
  drift, insufficient fingerprint evidence, missing/wrong dongle
  evidence, and config-only serial spoofing.

Important release gate: the native interface now reports no dongle
and returns not_implemented for challenge-response until a real
hardware protocol is implemented. It does not yet enumerate the
customer dongle or read an authenticated serial. No production
dongle-bound license may be shipped until the actual dongle model,
VID/PID, firmware protocol, per-device secret provisioning, and native
challenge-response implementation are selected and tested on real
hardware. The application intentionally fails closed rather than
trusting a configured serial or a generic USB serial number.

The Hardware-bound mode is implemented independently of internet
access. TPM-backed installation identity and hardware replacement
recovery remain planned hardening; the current fingerprint uses
MachineGuid, baseboard/BIOS, system volume, and NIC hashes with a
minimum evidence threshold.

## Plug-in points (built ready, awaiting the owner's assets)

- **Dongle as an entitlement source**: DongleProvider is present in
  the chain, but the native device protocol is deliberately fail-closed.
  ST_IsDonglePresent reports false until a supported hardware model is
  implemented; ST_ChallengeDongle returns not_implemented. The provider
  cannot grant from a presence bit or a user-editable serial.
- **Receiving server**: none exists. The client speaks study §6.1
  and is proven against the in-process mock in LicHarness
  (including retention-3 on the double). Verdict signing uses the
  vendor key seam; CLEARED/EXEMPT handling is live client-side.
- **Online provider grants** only from a *signed* entitlements
  claim in the validation response; unsigned responses refresh
  LicenSvc status but never grant.

## DevMode fencing — proof

- Config default: `Licensing.DevMode` has no enabling initializer;
  shipped `cfg/appset.json` carries `"DevMode": false`.
- The grant exists only inside `#if DEBUG` in `DevModeProvider`;
  a Release build logs a coded warning if a field-edited config
  asks for it and grants nothing.
- `tools/verify_devmode_fence.py` (run at this landing): **OK** —
  fails on a DevMode-enabled shipped config, an unfenced grant, or
  a default-true initializer.

## SyncServ disposition

Retired as a data path (see above). `ISyncServ` surface kept for
composition compatibility; snapshot/queue methods are governed
no-ops with purge semantics. The one behavior change: installations
that had a server URL configured stop uploading raw local files —
that upload was unauthenticated and included the license file; the
study (§3.3) required it gone before any server ships.

## Retirements in this build

- `Services/License.cs` (the dead fake gate: LicServ granted
  Enterprise + all modules whenever SecEng validated, "development
  mode" Core otherwise; nothing constructed it) — deleted.
  AccServ/InvServ re-pointed at `IEntitlementService`;
  ModMenuServ derives the visible-module set from the snapshot;
  BkpServ's unused ILicServ constructor removed.
- Design deviation, recorded: entitlement types live in the **app
  layer** (the design placed them in Domain) because src/ LicSvc /
  ILicProv are unconstructible dead code and AppHost is the live
  composition root; the Domain `ModKey` vocabulary is used as-is.
- Telemetry status surface lives in **LicenseWin**, not the OptWin
  Backup section the study suggested, to avoid colliding with the
  OptWin workstream's active edits on reduce.

## Gates (this branch, per landing)

- Solution build `--no-incremental`: 0 errors / 0 warnings.
- SqlMigrator fresh-apply through 126 + idempotent second run
  (no migrations added by this build).
- 4 audits (window context, screenfit, english source, schema):
  exit 0.
- Errors parity 185 ×4 exact-set; Lang parity ×4 (License section
  43 keys ×4 exact-set).
- Harnesses: P2p 39/39, W1 36/36, Bin 22/22, Num 27/27,
  Info 35/35, **LicHarness 56/56**.
- Kern.Tests additions (provider matrix, chain order, gate matrix,
  matcher recorded sets, verdict store, DevMode default) compile;
  execution is Windows-owed like the rest of Kern.Tests.

## LicHarness (tools/LicHarness) — what it proves

Eleven legs against the real seams: (1) issue → verify →
encrypted round-trip on the recorded device; (2) the same valid file on another device → still licensed (device-information difference recorded, not blocking); tampered file → refused,
writes refused with LIC-8006; (3) one-component drift still
matches; (4) module lapse → LIC-8002 for that module, core still
writes; (5) signed verdicts — MISMATCH-CONFIRMED demos a valid
license, replay/tamper/foreign verdicts rejected, CLEARED
reactivates; (6) the real check-in cycle against the §6.1 double —
allowlist-only report shape (exact key sets asserted, forbidden
item absent), the request signature verifies against the
installation public key the report itself carries, the verdict in
the report response is applied, the daily marker is recorded;
(7) backup upload — hashed parts, resume skips server-held parts,
retention-3 enforced by the double; (8) SyncServ retired path
purges and makes zero requests; (9) DevMode defaults off, grants
nothing while disabled, and the shipped config carries it off.

The double sits at the `HttpMessageHandler` seam (the standard
.NET test position for HttpClient clients): this sandbox denies
outbound TCP from agent-spawned processes, so a socket listener
cannot be reached from the harness process here. The client still
builds and signs real requests; the double sees the exact bytes
and headers and returns the exact §6.1 responses. On the owner's
Windows machine the same legs run unchanged.

### Defects the harness caught in this build (fixed at the cause)

1. `VerdictStore` logged discards through `AppHost.Logging`,
   which is null under headless composition — a replayed verdict
   crashed with NullReferenceException instead of being discarded.
   The store now takes an optional `ILogServ` and falls back
   null-safely; `CheckInSvc.Shared` passes the host log.
2. `InstallationKeyStore.Protect/Unprotect` referenced
   `ProtectedData` inside the same method that branch-guarded it,
   so the method could not be JITted at all on a host without the
   Windows-only assembly — the "plain storage on non-Windows"
   path could never run. The DPAPI calls now live in their own
   Windows-only methods the wrappers branch to.
3. Finding (no code change): `AppCfgSvc.ApplyDevelopmentDefaults`
   forcibly empties `Licensing.Activation.ActivationServer` when
   `Application.EnvironmentType` is "Development" (the class
   default). A Development install therefore can never check in —
   coherent with the DevMode philosophy (dev machines do not phone
   home), but silent; the harness config runs as Production, the
   customer shape. Worth the owner's awareness when testing the
   server later: a test install must set EnvironmentType to
   Production or the client stays inert with no error.

## Conflict-watch files for the central merge

`src/Domain/ErrorCodes.cs`, `cod/app/src/Resources/Errors/{En,Ar,Fr,Tr}.json`,
`cod/app/src/Resources/Lang/{En,Ar,Fr,Tr}.json`,
`cod/app/src/Services/{AppHost,Online,Backup,Accounting,Inventory,Shell,Auth,Entitlements,Fingerprint,CheckIn,InvRepo,StkPost,RibbonNav,Security,ErrorCatalog}.cs`,
`cod/app/src/Views/{MWin.xaml,MWin.xaml.cs,LicenseWin.cs,AddonsWin.cs,SplWin.xaml.cs,LogWin.xaml.cs}`,
`cod/app/src/ViewModels/MainShVM.cs` (untouched by this build; listed for awareness),
`cod/app/src/Navigation/ModuleMap.cs` (new),
`cod/app/src/Configuration/AppConfig.cs`, `cfg/appset.json`,
`cod/app/src/MainApp.csproj` (System.Management reference),
`src/App/Services/JournalService.cs`,
`docs/ERROR_CATALOG.md`, `docs/legal/EULA_TEMPLATE.md`,
`docs/LICENSING_BUILD.md`,
`dev/{LicenseCreator.exe,developer-license.dat}`,
`tools/{LicHarness,verify_devmode_fence.py}`,
`tests/Kern.Tests/LicensingTests.cs`.
Deleted: `cod/app/src/Services/License.cs`.
No migration numbers were taken; nothing to renumber.

## Customer-selected custom module requests — 2026-12-05

- LicenseWin offers only add-ons enforced by ModuleMap: CRM, HR, MFG, POS, AI and ADV_RPT. Core ACC/INV/SALES/PURCH entitlements are always included.
- Previously licensed non-trial modules are retained in upgrade requests, including known legacy keys not yet offered for new sales. The customer UI locks already licensed add-ons; trial selections may be narrowed.
- The signed activation request contains the installation fingerprint, company identity, requested module scope and limits, but no business records.
- The vendor License Creator verifies the request signature before preloading company, modules and limits. The issuance CLI verifies the request again before creating a vendor-signed license.
- The customer imports the signed license through the existing verification path. A request alone never activates modules.
- Direct payment, live pricing, quote approval and order management are not included in this offline request flow.


## Simple vendor tools (owner 2026-12-31)

Research/comparison, briefly: mature offline issuers (signed-token
license files verified by an embedded public key; single-purpose
keygen windows where the vendor alone holds the private key, e.g.
the offline licence-file makers and small licensor tools surveyed
2026-12-31) converge on one simple form — signing key, buyer
identity, terms, issue — and verification inside the product at
import/startup, never a server requirement. ShouTech follows that
shape with its own identity: `dev/LicenseCreator.exe` is one simple window
(key file, user email, small company-issued password, company,
device/request, modules, limits, expiry, Create/Verify). Only a
PBKDF2-HMAC-SHA256 verifier (600k iterations, random salt, the
StAct format) enters the signed encrypted payload; import in
LicenseWin asks email + password and refuses fail-closed with
LIC-8013 and a persisted attempt lockout (5 failures, 15 minutes
doubling), the same limit as StAct. `dev/BkpDec` is likewise one
simple window (ZIP, private key file, Inspect shows
company/email/date after manifest verification, Decrypt writes
one restore-ready package + audit line) sharing the CLI logic.
Both stay developer-only under `dev/`; the installer build fails
closed if either leaks into the customer package (guard test
`Installer_DeveloperToolsNeverShip`).
