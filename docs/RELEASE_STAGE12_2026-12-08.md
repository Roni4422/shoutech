# Stage 12 — Database, backup, performance, release readiness (2026-12-08)

Branch: `reduce-latest-2026-12-04` only until this stage completes;
then `reduce` is synchronized, CI runs on `reduce`, and Man
downloads and checks visually on Windows. `reduce-v2` untouched.
Man confirmed processing this specific fetched copy.

Scope: SQLite/PostgreSQL parity, bundled PostgreSQL, company files,
backup/restore, performance/virtualization, installer, signing,
sale package, final Windows verification — plus verification that
Man's additions during the stages are present (comprehensive
original help, compact same-size ComWin/LogWin, MWin menu/clock/
recycle-bin/right-side fields, native caption rules, modern About).

## Comparison table (best pattern adopted as ShouTech's own design)

| Aspect | Microsoft (Dynamics 365 / SQL Server / Windows 11) | Global (SAP B1 / NetSuite / QuickBooks / Xero / Sage / Zoho / ERPNext / Odoo) | Local (Al-Ameen V10 / Phenix v10 / Sahli Soft) | ShouTech Stage 12 |
|---|---|---|---|---|
| Database | Managed SQL, per-company isolation, transactional migrations | SAP HANA/SQL, cloud DBs, ERPNext MariaDB/PostgreSQL, Odoo PostgreSQL | Local company files, scheduled backup (Al-Ameen) | SQLite default per company file; PostgreSQL (bundled mini server, employee-set password only, or external) per company; provider isolation, no cross-provider fallback |
| Migrations | Versioned, checksum-verified, idempotent deployment | Versioned schema upgrades with history | Program update upgrades company data | 145 SQLite + 148 PostgreSQL migrations in 10 bundles each, per-migration transaction + checksum manifest (`migcheck`), fresh + repeat run proven, append-only |
| Backup | Automated backup with verification and restore drills | Scheduled/cloud backup, retention, point-in-time restore | Backup copy + restore operations | Encrypted signed `.stb` packages, retention rotation, due rule, provider/company restore guard, **creation-time validation drill in the service (this stage)**, unique names that never overwrite (this stage) |
| Restore | Restore to verified target, never silently overwrite | Restore wizard with validation | Restore company data | Validate before restore, shell isolation, recovery mode on failure, login handoff; cross-provider restore refused (StDbConv preflight for conversion) |
| Performance | Virtualized grids, lazy loading, ReadyToRun packaging option | Server paging, dense grids | Fast local windows/schedules | Central row virtualization + recycling, unlimited schedule rows, lazy localization/nav bodies, no artificial splash delay; segment harness `tools/PerfT` |
| Installer/release | Signed MSIX/MSI, SmartScreen reputation | Web deployment or signed desktop installers | Windows setup programs | Inno Setup single offline `setup.exe`, self-contained win-x64, in-place upgrade preserving data, uninstall data prompt, dev-folder fence, Authenticode signing once certificate exists |
| Release gates | CI build + tests on Windows | CI + staging verification | Vendor testing | Windows CI (build 0/0, Kern.Tests execution, native SecEng tests) + Database Parity CI (SQLite/PostgreSQL) on `reduce`; Linux gates recorded separately, never claimed as Windows proof |

No protected windows, text, or code copied; patterns adapted.

## Audit verdict

Already complete and proven in code: per-company provider
isolation with fail-closed unknown providers; bundled PostgreSQL
staging that fails the installer build if server binaries or the
PostgreSQL license are missing, employee-only activation, DPAPI
password blob, exactly Settings/Database/Backups per-user folders;
checksum-pinned migration bundles with historical-variant
acceptance; encrypted signed backup packages with retention,
due-interval rule, RBAC at window and service, provider/company
restore guard; central grid virtualization; Inno Setup packaging
with version read from the project (10.6.0 everywhere); sale
package (installer, demo company, quick-start guide).

Man's additions verified present from Stages 9/11: comprehensive
original help with search and F1 map for 114 windows (Al-Ameen
help reviewed as functional benchmark only, nothing copied);
ComWin/LogWin same compact 460x320, password fully visible;
MWin tight menu, large flip clock, fully visible draggable
recycle bin, right-side favorite-report fields deleted; native
Windows caption only, buttons in language direction with title
opposite, startup + About close-only, other windows full buttons;
modern About window with real license/company/support/system
information.

## Defects found and fixed in this stage

1. **Backup could overwrite the last known-good package.**
   File names had minute resolution and `File.Move(overwrite:
   true)`, so a manual and a scheduled backup in the same minute
   (or a retry) silently replaced the earlier package. Names now
   carry seconds and `ResolveUniqueBackupPath` suffixes `_2`,
   `_3`, … instead of overwriting; the move itself refuses
   overwrite. Covered by a new Kern.Tests fact.
2. **Created backups were not proven restorable in the service.**
   Only the backup window validated after creation; scheduled and
   online backups became the newest retained package — and
   rotation could prune an older known-good one — without any
   integrity proof. `CreateBackupCoreAsync` now runs the restore
   validation drill (decrypt, hash, signature, provider/company
   match, schema simulation) on the temporary package before it
   is moved into place; a failed drill fails the backup and
   prunes nothing.
3. **Retention ordering could prune the newest package.**
   Rotation sorted only by last-write time; packages written in
   the same timestamp tick ordered arbitrarily. Ordering now
   tie-breaks by creation time, then name.
4. **Release audit `tools/devfence.py` was stale and failing.**
   It looked for `app/Services/Entitlements.cs` after the folder
   became `app/SvcApp`, so the DevMode fence check always failed
   instead of proving the grant is Debug-only. Path corrected;
   fence now passes (shipped config clean, grant fenced, default
   off).
5. **English-only audit `tools/engcheck.py` was stale and
   failing.** Its intentional-fixture exemptions named pre-rename
   test files (`SteiRoundTripTests.cs`,
   `DataExchangeStep10Tests.cs`); updated to `StiRtT.cs` /
   `DtExT.cs`. Two Arabic report names in `Rpt.cs` comments were
   real violations and are now English. Audit passes with zero
   Arabic lines outside approved catalogs; catalogs have no
   missing keys in any language.

No schema change and no new migration in this stage; both
dialects untouched. No posting path changed.

## Gates

- App build Release `-warnaserror`: 0 errors, 0 warnings.
- Kern.Tests build Release `-warnaserror`: 0 errors, 0 warnings
  (execution is Windows CI; it cannot run on this Linux machine).
- SqlMigrator build 0/0; fresh SQLite database applies all 145
  migrations through `153_crm_service_requests.sql`; second run
  skips every migration (idempotent); `PRAGMA integrity_check`
  returns `ok`.
- `migcheck` OK (293 migrations match the checksum manifest);
  `bundle_migrations.py verify` OK (145 SQLite / 148 PostgreSQL).
- `devfence` OK; `engcheck` OK; `errcheck`, `btncheck`,
  `rtl_audit`, `audit_new_look`, `main_dashboard_audit`,
  `verify_screenfit`, `audit_schedules`, `audit_window_context`,
  `ribbon_census` all pass.
- `git diff --check` clean. FILE_INDEX regenerated by the
  repository index workflow after push.

## Remaining release blockers (honest, unchanged)

1. Man's Windows download/rebuild/visual check after final
   synchronization + CI, including Kern.Tests execution result,
   printer checks, and bundled-PostgreSQL activation on Windows.
2. Authenticode signing certificate (owner purchase) — unsigned
   installers warn in SmartScreen; build script signs with
   `-Sign` once it exists.
3. Vendor signing-key offline custody, support terms, hosting
   for license check-in/online backup, pricing/module decisions.
4. Full SQLite↔PostgreSQL data conversion remains preflight-only
   (StDbConv); it must not be advertised as one-click conversion.
5. Installer compilation is Windows-only (Inno Setup); the
   clean-machine install/upgrade/uninstall checklist in
   `packaging/README.md` still needs its Windows run.
