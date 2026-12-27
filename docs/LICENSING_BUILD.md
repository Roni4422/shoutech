# Licensing & protection build (feat/licensing)

Status: **in development**. Device-local licensing has an implemented signed-entitlement path; LocalNetwork and Server remain fail-closed until the authenticated lease service and its full acceptance suite exist. This document is a living implementation record, not a release or merge approval.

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
- **Vendor tooling** (`dev/LicenseCreator`): small offline
  genkey / issue / verify program for creating encrypted license
  files. It lives in `dev/` with `dev/developer-license.dat`;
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
material absent), the request signature verifies against the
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
`dev/{LicenseCreator,developer-license.dat}`,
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


## License scope enforcement — 2026-12-27

The setup window's three choices are configuration intent, not proof that a
license server exists. The signed entitlement payload now carries
`LicenseScope` (`ThisDevice`, `LocalNetwork`, or `Server`). Missing
scope on older signed payloads defaults to `ThisDevice` for compatibility.

The runtime evaluator currently grants only `ThisDevice`. A signed
`LocalNetwork` or `Server` payload is rejected fail-closed until the
corresponding authenticated lease protocol is implemented and verified.
This prevents a UI selection, a configured endpoint, or a signed scope
string by itself from granting seats.

The License status window displays the scope read from the verified payload.
It is not inferred from PostgreSQL settings: the database server and the
license server remain independent services.

Remaining implementation gates for LocalNetwork / Server:
- DNS-SD/mDNS discovery for the ShouTech license service, with discovery
  results treated as untrusted until the server identity is verified.
- TLS identity pinning or an equivalent vendor-trusted server identity.
- Authenticated seat leases, heartbeat, safe release, concurrent-seat limits,
  replay protection, and offline borrow/grace policy.
- Vendor issuance support and automated tests for scope mismatch, invalid
  server identity, lease expiry, seat exhaustion, and network interruption.

No network/server license should be issued or advertised as operational
before those gates are implemented and tested. The device-local entitlement
path remains independent of internet availability.


## License scope, discovery, and connection settings — 2026-12-27

The signed `LicensePayload` now includes `LicenseScope`. Older signed
payloads without the field default to `ThisDevice` for compatibility.
The common evaluator recognizes `ThisDevice`, `LocalNetwork`, and
`Server`, rejects unknown values, and currently rejects the two network
scopes fail-closed. Scope is included in entitlement snapshot change
detection and shown in LicenseWin. The setup selection itself never grants
a license.

The company setup dialog has three scope choices, independent of SQLite
or PostgreSQL:
- This device: no network fields.
- Local network: service discovery action, service name, and optional
  service credential (not a Wi-Fi password).
- Server: DNS/IP and port, plus an optional username/password pair.

Local discovery now uses Haukcode.Mdns 1.1.24 (MIT) and the
`_shoutech-license._tcp` DNS-SD service type. Candidate advertisements
must include TXT values `product=shoutech-erp`, `service=license`,
and `protocol=1`. The client filters unusable addresses and shows the
discovered name and endpoint. mDNS/TXT metadata is untrusted discovery
input only: it does not authenticate the server and cannot grant a seat.
The setup dialog reports that the service identity remains unverified.

The company registry now carries the selected scope and endpoint fields.
Network service passwords are protected with the same Windows DPAPI
CurrentUser protection used for PostgreSQL passwords; plaintext values
are transient request data and are not written into the company registry.
The network endpoint remains separate from PostgreSQL fields.

A separate TLS probe now tests discovered and manually configured license
endpoints using `SslStream`, TLS 1.2/1.3, platform certificate-chain and
hostname validation, and online revocation checking. It does not install a
custom certificate-validation callback. The result reports the negotiated
protocol and SHA-256 certificate fingerprint. A successful probe is only a
transport check: it does not authenticate the license account, acquire a
seat, or grant an entitlement. LicHarness now includes a self-signed
certificate rejection test.


Not implemented yet:
- ShouTech license-server host/Windows service and its signed discovery
  advertisement.
- TLS certificate identity pinning or vendor-signed server identity
  handshake; default certificate validation must never be bypassed.
- Lease claim/renew/release protocol, transactional seat concurrency,
  crash recovery, revocation, anti-replay, and offline borrow/grace.
- Runtime connection from EntitlementService to a verified network lease.
- Real dongle enumeration and authenticated serial/challenge response.
- End-to-end tests against a real or deterministic local TLS license server.

Until those items and tests are complete, only device-local entitlement
scope can grant access. LocalNetwork and Server licenses must not be issued
or represented as operational.

## Benchmark notes for licensing and network architecture

These notes are limited to public vendor documentation and source
repositories; they do not claim undocumented internal behavior.

| Product / platform | Publicly documented behavior | ShouTech acceptance implication |
|---|---|---|
| Microsoft Windows | Recommends Credential Manager first, then DPAPI for locally persisted secrets; TLS certificate validation remains mandatory. | Use OS-protected credentials, no plaintext config/logs, and no certificate bypass. |
| Thales Sentinel LDK | Local and remote license managers search for keys; network concurrency is expressed as floating seats and the license manager tracks availability. | Implement a central seat authority, heartbeat/release, and seat exhaustion handling. |
| Wibu CodeMeter | Supports device-bound, dongle, and network/floating license models, including offline-capable containers and borrow/grace options. | Keep device/network/server scope explicit and define bounded offline borrowing. |
| Al Ameen ERP 10 | Public docs describe simultaneous-user license counts, cloud/database hosting, and branch replication through SQL Server Merge Replication and SQL Server Agent. | Distinguish user concurrency from database connectivity and branch replication; test seat limits and replication separately. |
| Phenix 10 | Public docs describe server/client database access, HL and legacy Sentinel drivers, and PTP branch transfer that can continue during direct-link outages. | Separate license hardware support from data-server access; document offline branch queues and recovery. |
| ERPNext / Frappe | Each Frappe site is a tenant with its own database; deployment config separates web, database, cache, and background services. | Keep tenant/company identity and database routing explicit; do not reuse the license endpoint as the DB endpoint. |
| Odoo | Uses a multi-tier application architecture with PostgreSQL; database selection and dbfilter are security-sensitive in multi-database deployments. | Keep presentation, application services, data store, and tenant selection isolated and validated. |

Public references:
- Microsoft credential guidance: https://learn.microsoft.com/en-gb/windows/win32/secbp/handling-passwords
- Microsoft CredWrite: https://learn.microsoft.com/en-us/windows/desktop/api/WinCred/nf-wincred-credwritea
- Sentinel network license manager: https://docs.sentinel.thalesgroup.com/softwareandservices/ldk/LDKdocs/SPNL/LDK_SLnP_Guide/Distributing/License_Manager/060-Managing_access_to_lm.htm
- CodeMeter license models: https://www.wibu.systems/smart-licensing/license-models/
- Al Ameen license and replication docs: https://blogs.alameensoft.com/blogs/alameensoft/faq and https://docs.alameensoft.com/en/amn10/replication/
- Phenix server/client, PTP, and drivers: https://helpdesk.phenixsoft.com/kb/faq.php?id=3 and https://helpdesk.phenixsoft.com/kb/faq.php?id=6 and https://phenixsoft.com/en/download
- Frappe sites: https://docs.frappe.io/framework/user/en/basics/sites
- Odoo architecture: https://www.odoo.com/documentation/18.0/developer/tutorials/server_framework_101/01_architecture.html
