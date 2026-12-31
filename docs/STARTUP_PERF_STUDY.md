# Startup Performance Study — feat/startup-perf

Owner directive (2026-11-24 20:23): «البرنامج بطيئ في الاقلاع هل يمكن
تسريعه» — the program is slow to launch; make cold startup to an
interactive main window measurably faster, **without changing any
behavior**.

Base: `origin/reduce` @ `07a1e5bcb0d6e13b01c53bc2f9cbbb71ff3a7d18`
("feat(optwin): Landing 1 — Font + Numbers/date/time sections govern
the program"). Worktree `~/workspace/projects/ShouTech-perf`, branch
`feat/startup-perf`. No migrations are added by this workstream.

Method: full code trace of the startup chain in execution order
(App.xaml.cs → SplWin → ComWin → LogWin → MWin), plus segment timings
from `tools/PerfHarness` (headless, on this Linux VM — segment timings
only, **not** app-startup times; the real before/after is measured on
the owner's Windows machine from the log lines §4 defines).

---

## 1. The critical path, in code order

### Phase 0 — Runtime and framework (before any ShouTech code)
Process start, .NET 8 runtime + WPF framework load, JIT of every
method on the chain the first time it runs. `MainApp.csproj` sets
`PublishReadyToRun=false`. Cost class: **high on cold start**,
inherent to a framework-dependent WPF app.
**Ruling: keep** (code scope). ReadyToRun is a *packaging* decision —
it changes published artifacts, cannot be verified from this VM, and
is recorded in §6 as an owner decision, not silently flipped.

### Phase 1 — App construction (before OnStartup)
1. `App.xaml` resources: merged dictionaries `Themes/VisuId.xaml`
   (**220 KB**) + `Themes/ShRibn.xaml` are parsed and ~30 application
   styles are built. Cost: medium-high, one-time, must exist before
   any window. **Ruling: keep.**
2. `App.Localization` property initializer constructs **LocSvc #1**.
   Its constructor (a) `BuildLabelIndex()` — enumerates and fully
   parses **all four** Lang catalogs (Ar/En/Fr/Tr ≈ 838 KB of JSON)
   with a recursive flatten that re-serializes and re-parses every
   nested object, and (b) `LoadResources()` — parses En.json **again**.
   Cost: **high** (≈5 full catalog parses before OnStartup begins).
   **Ruling: lazy** — §3/L3.
3. The first touch of any `AppHost` static runs its static
   initializers, including `_fallbackLocalization = new LocSvc()` —
   **LocSvc #2**, a second full repetition of the same ≈5 parses.
   Its catalogs are only ever used when `Application.Current` is not
   an `App` (tools/harnesses); in the real app every call returns
   `App.Localization` instead. Cost: **high, wasted** in the app.
   **Ruling: lazy** (`Lazy<LocSvc>`) — §3/L3.

### Phase 2 — `App.OnStartup`, synchronous, splash not yet shown
Everything here delays the *first visible pixel*.

| # | Operation | Cost | Ruling |
|---|-----------|------|--------|
| 2.1 | Class-handler registrations (digits, window logging, F1) | negligible | keep |
| 2.2 | `UsrPref.Load()` — small JSON read+parse (also re-read at SplWin step 4 and by WinPref) | low | keep |
| 2.3 | `SetApplicationLanguage(pref.Lang)` → `LocSvc.SetLanguage` → for a non-English language, `LoadResources()` parses En base **+** active overlay (2 more parses); `ApplyToAllWindows` is a no-op (no windows yet) | medium | cheapen via L3 (this becomes the single load point) |
| 2.4 | `NumFmt.Current = pref.ToNumFmtSettings()` | negligible | keep |
| 2.5 | DI container build (6 registrations) | low | keep |
| 2.6 | `SchemaBootstrapper.EnsureSchema()` — the embedded resources `ShouTech.App.dba.lite.sql` / `dba.pg.sql` **do not exist** in the build (`EnableDefaultEmbeddedResourceItems=false`, no `EmbeddedResource` item anywhere in the solution — verified by csproj search and by PerfHarness listing the built assembly's manifest resources). With the shipped `cfg/appset.json` the Default connection string is also empty, so this returns at the first check. Either way it performs **no schema work at startup today**; real provisioning is `SchemaMigrator` (company creation) + `SqliteSchemaBootstrapper.EnsureDatabase` (validation/seed). | low (dead path) | keep — do **not** "fix" by embedding the scripts; that would change behavior and is out of scope. Noted so nobody mistakes it for the migration path. |
| 2.7 | `RecycleBinSvc.InitializeAuditInfrastructureAsync().GetAwaiter().GetResult()` — sync-over-async; with no Default connection configured it throws, is caught, and logs the "deferred" warning. With one configured it opens that DB and ensures the deletion-audit table (idempotent DDL). | low–medium | keep on the path: the code's stated invariant is "audit infrastructure before any business screen can mutate data", and the measured segment (§5) does not justify weakening it. |
| 2.8 | `AppHost.Initialize()` — `LogServ` ctor (creates log dir, headers; cheap), `AppCfgSvc.Load()` (appset.json parse), then construction of ~30 module services. Each `CreatePhase3Service` only resolves config strings and constructs a repository object — **no DB I/O in any constructor on this path** (verified by reading the factories). Mostly assembly load + JIT surface. | low–medium | keep |
| 2.9 | `Audit.LogSystemStartAsync()` — fire-and-forget (`_ =`), off the path | — | keep |

### Phase 3 — Splash (`SplWin`), shown only after all of Phase 2
`SplWin.OnLoaded` runs an 8-step pipeline, then the company check,
then hands off to ComWin.

| # | Operation | Cost | Ruling |
|---|-----------|------|--------|
| 3.1 | **Artificial floor: `MaxSplashSeconds = 4.0`.** After all real work, `OnLoaded` awaits `4.0s − elapsed` before proceeding. **Every launch waits at least ≈4.0 s at the splash, on any machine, however fast.** | **HIGH — dominant, artificial** | **remove** — §3/L2 |
| 3.2 | **Budget skip:** `RunStepAsync` silently *skips a step's action entirely* once elapsed ≥ 3.85 s (it only sets the progress number). On a slow machine the license check / background-services start can be skipped *because the machine is slow*. | correctness quirk | **remove with the floor** — every step always runs; splash duration becomes the real work time |
| 3.3 | **Pacing delays:** every `RunStepAsync` ends with `SafeDelay(40)` — 8 steps ≈ **320 ms** of pure delay on the happy path (plus 80 ms per warning step) | medium, artificial | **remove** — §3/L2 |
| 3.4 | `VerifyIntegrityAsync` — `File.ReadAllBytes(entryAssembly)` + SHA-256 of the whole entry assembly, **whose result is discarded** (`_ =`); the only behavioral effect is throwing when the file is < 1024 bytes | low–medium (whole-file read+hash) | **cheapen**: `FileInfo.Length` gives the identical pass/fail — §3/L2 |
| 3.5 | `VerifyApplicationBinariesAsync` (4 × FileInfo), `ScanUnauthorizedModificationsAsync` (6 directory pattern scans, top-level only) | low | keep |
| 3.6 | `ValidateConfigAndUserFilesAsync` — re-loads UsrPref (2nd read) | negligible | keep |
| 3.7 | `CheckDeviceAndDongleAsync` → `DevInfoSv.Collect()` — env values + HWID hash + one small JSON cache write; **no WMI** | low | keep |
| 3.8 | `CheckLicenseAsync` → `LicenSvc.InitializeAsync()` — local license file load + offline validation + save | low | keep |
| 3.9 | `PrepareUserDataAsync` → `SyncServ.SnapshotLocalUserDataAsync()` — reads 3 named user files, writes one snapshot JSON, saves the sync queue | low | keep |
| 3.10 | `StartBackgroundServicesAsync` → `OnlineCoordinator.Start()` — starts background loops, returns immediately | low | keep |
| 3.11 | `CoRegSvc.HasCompaniesAsync()` → `GetCompaniesAsync()` → local store JSON + (only when a Default connection is configured) `LoadFromDatabaseAsync`. The PostgreSQL variant calls `SqliteSchemaBootstrapper.EnsureDatabase` only in its SQLite sibling `LoadFromSqliteAsync` — see §2 note below. | low as shipped | keep |

**Note on `SqliteSchemaBootstrapper.EnsureDatabase`** (measured in §5):
it validates core tables, then re-seeds the enterprise permission
schema **on every call**: 21 `permission_groups` inserts, one
`INSERT … ON CONFLICT DO UPDATE` **per `PermCat` code**, full
`DELETE` + re-`INSERT` rebuilds of the `ROLE_USER` and `ROLE_VIEWER`
role-permission sets, and `MatRepo.EnsureWarehouseSchema`. Its call
sites are company create/save/delete/restore/list operations — the
list path (`LoadFromSqliteAsync`) reaches it only when a Default
connection string is configured, which the shipped config does not
do. The re-seed is *self-healing by design* (it is how catalog
changes reach existing databases), so **this workstream does not
skip or gate it**; §5 records its measured cost so the owner can
judge, and §6 records the candidate (a seed-version probe) as a
future decision, since a probe removes the self-heal property and
is therefore a behavior change.

### Phase 4 — Company window (`ComWin`)
Constructor + XAML, `Loaded → LoadCompaniesAsync` (the same
`GetCompaniesAsync` as 3.11 + local store). Window construction is
ordinary WPF cost. On **Open**: `CoLocalStore.LoadAllAsync` (JSON
re-read), `ConfigureRuntimeDatabase` (in-memory config rewrite —
cheap), `AppHost.RebindDatabaseContext()` (reconstructs the ~25
connection-bound services — same object-construction cost class as
2.8, no DB I/O), then LogWin. **Ruling: keep** — nothing here is
repeated wastefully except the double company-list load (splash
3.11 then ComWin), which is one small JSON/registry read and keeps
the two windows independent; noted, not changed.

### Phase 5 — Login (`LogWin` → `MWin`)
- LogWin construction is light; `UiLoczr.ApplyToWindow` walks its
  small tree on Loaded.
- Login itself (after the user's action): user lookup +
  **`PwdHash` PBKDF2 at 600,000 iterations** — a deliberate security
  cost (by design, ~hundreds of ms on a slow CPU, once per login).
  **Ruling: keep, explicitly not a defect.**
- `PermServ.LoadForUserAsync` — a handful of SQL queries. Low.
- `App.ShowMainApp` → `SchemaBootstrapper.EnsureSchema()` again —
  the dead path of 2.6, returns immediately. Low.

### Phase 6 — Main window (`MWin`) construction → interactive
| # | Operation | Cost | Ruling |
|---|-----------|------|--------|
| 6.1 | `MainShVM` ctor — commands, localized strings, `ShowDashboard()`, fire-and-forget `LoadSessionAsync` | low–medium | keep |
| 6.2 | `InitializeComponent()` — `MWin.xaml` is 1,000 lines and contains the **full retained ribbon**: every tab/group/~266 `RibbonButton`s as real controls (the ribbon is the nav state source by design) | **high** — largest single XAML parse on the chain | keep — rebuilding the ribbon lazily would redesign the shell's state model; recorded in §6 as a future candidate, out of this workstream's safe scope |
| 6.3 | `BuildNavShell()` — creates one nav `Button` **per ribbon button (~266)** plus group labels, each with 2 bindings, for **all** tabs, synchronously in the constructor | medium–high | **defer**: build the initially shown section's body in the constructor; build every other section body on first demand (header click / `ExpandNavSection`) or at `Loaded`-priority right after first render, whichever comes first — identical controls, bindings and behavior, constructed later — §3/L4 |
| 6.4 | `UiLoczr.ApplyToWindow(MWin)` — full visual-tree localization walk (ribbon + nav + chrome); plus `GlobalWindowLoaded`'s `ShellContext.ApplyToWindow` (sync + one deferred re-apply) | medium | keep — deferring it would flash unlocalized text on first paint for ar/fr/tr; the phase marks (§4) will show its share on Windows |
| 6.5 | `RefreshRecycleBinBadgeAsync()` — fire-and-forget DB count | off-path | keep |
| 6.6 | First render of the maximized shell | inherent | keep |

### What is NOT on the path (verified, so nobody optimizes ghosts)
- `SchemaMigrator.ApplyAllAsync` (reads + SHA-256-hashes all 115
  SQLite migration files, ~860 KB, then compares checksums) runs
  **only** at company creation and in the standalone SqlMigrator
  tool — never at launch or company open. Its all-skipped cost is
  measured in §5 purely to document this.
- No network access occurs anywhere on the startup path
  (device registration / sync are background-coordinator work,
  started at 3.10 and operating asynchronously).
- The error catalog loads lazily (`Lazy<>` English index, ~39 KB)
  on first use. Keep.

---

## 2. Summary of rulings

| Landing | Change | Expected effect |
|---------|--------|-----------------|
| L1 | `StartupTiming` phase marks through LogServ (§4) | measurement itself; ~zero cost |
| L2 | SplWin: remove the 4.0 s floor, the budget-skip, and the 40 ms/step pacing; `VerifyIntegrityAsync` via `FileInfo.Length` | **−≈4.3 s of artificial delay on every launch** + whole-file read/hash removed |
| L3 | LocSvc: label index and resource load become lazy (first use); `AppHost._fallbackLocalization` becomes `Lazy<LocSvc>` | catalog parses at startup drop from ≈11 full parses (two instances × index+loads + SetLanguage reloads) to **1–2** (En base + active overlay, once) |
| L4 | MWin: nav section bodies for non-initial tabs built deferred/on-demand | MWin constructor sheds ~250 button constructions + ~500 bindings from the show path |

Behavior preservation: every change is timing/construction-order
only. Error-catalog reporting coverage on the startup chain is
untouched (all existing `AppHost.Errors.Report` sites stay; the
removed budget-skip *strengthens* it — security steps can no longer
be skipped on slow machines). Shell live context, language/RTL
adoption order (language is still adopted before any window), and
all functional gates are unchanged.

## 3. Landings

- **L1 — Instrumentation.** `StartupTiming` (in `App.xaml.cs`, next
  to `SchemaBootstrapper`): a process-start `Stopwatch`, buffered
  marks, flushed through `LogServ.LogLifecycle` as soon as logging
  exists, direct writes afterwards. Marks: `OnStartup.Begin`,
  `PrefsLoaded`, `LanguageAdopted`, `ContainerBuilt`,
  `SchemaEnsured`, `AuditInfraEnsured`, `AppHostInitialized`,
  `SplashShown`, `SplashPipelineDone`, `CompaniesChecked`,
  `ComWinShown`, `LogWinShown`, `LoginCompleted`, `MWinConstructed`,
  `MWinShown`, `MWinInteractive` (first `ApplicationIdle` after
  MWin shows).
- **L2 — Splash honesty.** As tabled in §1 Phase 3.
- **L3 — Lazy localization.** As tabled in §1 Phase 1/2.3.
- **L4 — Deferred nav bodies.** As tabled in §1 Phase 6.3.

Each landing is gated (§5 gate set) and pushed before the next.

## 4. How the owner measures on Windows

Every launch writes lines like this to `log.log` (LIFE/Lifecycle):

```
[2026-.. ..:..:ss.fff] [LIFE] [Lifecycle] [Company=-] [User=-] STARTUP [MWinShown] t=+1234ms d=56ms
```

`t=` is milliseconds since process start; `d=` is the delta from
the previous phase. Compare the same lines before/after (the
pre-change build writes only the phases that exist — for a true
before/after, the L1 build *is* the baseline: it adds marks and
changes nothing else). The phases that matter for the owner's
complaint: `SplashShown` (time to first feedback),
`ComWinShown`, and `MWinInteractive` (total cold-start time).

## 5. Segment timings (headless, this VM — NOT app timings)

Measured by `tools/PerfHarness` against the real code on a real
SchemaMigrator-built SQLite database. Filled in as landings proceed:

| Segment | Before | After | Note |
|---------|--------|-------|------|
| LocSvc construct + SetLanguage("en") | **196.3 ms** | first lookup still pays the load once — see L3 note below | per instance; startup constructs two |
| LocSvc construct + SetLanguage("ar") | **189.2 ms** | first lookup still pays the load once — see L3 note below | per instance |
| LocSvc label-index build (all 4 catalogs) | inside the ≈190 ms ctor above (fresh-instance `TryResolveKeyFromLabel` segment: 133.3 ms, ctor-dominated) | deferred to first use | L3 |
| LocSvc construct **only** (L3, new segment) | ≈190 ms (the old ctor above) | **0.3 ms** (both L3 runs) | constructor no longer parses any catalog |
| MWin nav bodies (L4) | 266 item buttons + ~532 bindings built in the constructor | first tab's 7 buttons in the constructor; **259 buttons + ~518 bindings deferred** to first demand / Loaded-priority pass | counted from MWin.xaml (266 ribbon buttons, 18 tabs). No headless timing exists for a WPF window on this VM — the owner's `MWinConstructed` phase line (§4) is the before/after |
| `EnsureDatabase` on a migrated DB (re-seed) | **530.3 ms** | unchanged (by ruling) | §1 note + §6.2 |
| `SchemaMigrator.ApplyAllAsync`, all applied | **48.6 ms** | unchanged (not on path) | §1 |
| Entry-assembly full read + SHA-256 (8,985,088-byte file) | **98.7 ms** | `FileInfo.Length`: **0.2 ms** | L2 |
| Manifest resources of built MainApp assembly | `dba.lite.sql` **ABSENT** (1 resource total) — proof of §1/2.6 | — | — |

Baseline run: PerfHarness against base code (commit `627ec0a2` +
harness), this VM, warm-up instance first for the LocSvc segments.

**L3 measurement note (honest record).** After L3, the constructor
parses nothing: `locsvc-construct-only` measured **0.3 ms** in both
runs (vs the ≈190 ms eager constructor). The deferred work still
exists exactly once, at first use — `construct+en` first lookup
136.7 / 264.7 ms, `construct+ar` 878.4 / 801.0 ms, first
`TryResolveKeyFromLabel` 1750.1 / 803.8 ms across two runs. Those
absolute first-use numbers are **not comparable** to the quiet-VM
baselines above: the L3 runs were taken while several sibling
workstreams built concurrently on this shared 1.5-CPU VM, and
control segments L3 does not touch swung wildly between the same
two runs (`EnsureDatabase` 5529.3 → 3905.9 ms vs its 530.3 ms
baseline; migrator-all-applied 326.3 → 26.8 ms vs 48.6 ms). The
structural claim is what the code proves: startup catalog parses
drop from ≈11 to 1–2 (the App instance's En base + active overlay,
once, at first lookup; the AppHost fallback instance is never
constructed in the real app). The owner's Windows phase lines (§4)
remain the real before/after.

Gate set per landing (branch standard): solution build
`--no-incremental` = 0 errors / 0 warnings; SqlMigrator fresh-apply
+ idempotent through migration 124; `tools/audit_window_context.py`,
`verify_screenfit.py`, `verify_english_source.py`, `schema_audit.py`
exit 0; errors + Lang parity ×4; P2pHarness 39/39, W1Harness 36/36,
BinHarness 22/22, NumHarness 27/27, InfoHarness 35/35.

## 6. Deferred / owner-decision items (not done here, with reasons)

1. **PublishReadyToRun** — packaging decision; changes published
   artifacts; unverifiable from this VM. Expected to cut Phase 0
   JIT cost meaningfully on the owner's laptop.
2. **Permission re-seed cheapening** (`EnsureDatabase`, measured
   **530.3 ms** per call on a migrated DB): two candidates, both
   deliberately NOT landed here — (a) a seed-version probe that
   skips the re-seed removes its self-heal property (a behavior
   change, owner's call); (b) running the same statements inside
   one transaction (identical end state on success) touches the
   exact permission tables the parallel permissions workstream is
   building on (its migration 125) — landing it here invites a
   merge collision for a segment that is not on the shipped-config
   startup path. Quantified for a future, coordinated landing.
3. **Lazy ribbon construction in MWin.xaml** — the retained ribbon
   is the nav state source; virtualizing it is a shell redesign,
   not a timing tweak.
4. **Splash-before-init restructure** (showing SplWin before
   `AppHost.Initialize`) — L2 removes the artificial floor, after
   which the pre-splash Phase 2 work is small (and L3 shrinks it
   further); the remaining gain is first-feedback time only, and
   reordering OnStartup around the language-adoption invariant is
   the riskiest change in this file. Revisit only if the Windows
   phase lines show `SplashShown` still dominating.

---

## 7. Dec-16 regression + build 524-699 s (fix/perf-startup)

Owner report: build 524 s (WPF 510 s), later 699 s (WPF 672 s),
startup ~109 s; "before startup not slow".

### Bisect evidence (Dec-11 `fa04f4a5` -> Dec-16 `477f775a`)

- Startup-chain files (`App.xaml.cs`, SplWin, ComWin, LogWin, MWin,
  SchMig, MigBdR, Localization, Data) are **byte-identical**; XAML
  count unchanged (30), app+src bytes +1.6%. Size is not the cause.
- What changed on the window-open path: Dec-16 central-grid
  (`6a19f3d3`) + ms-form/all-menus (`990774cf`) — `BaseWin.OnBaseLoaded`
  gained extra full-tree walks (visual **and** logical grid collect,
  bottom-close button collect, focus-first walk) and every grid in
  every window (incl. unselected tabs) now gets cell interaction,
  context menu, sort, layout persistence and initial-row selection.
  `GridLayoutBehavior` subscribed to `LayoutUpdated` (fires on every
  layout pass) to re-walk columns. Tree walks descended into
  realized DataGrid rows/cells.
- Earlier Dec-9/10 additions on the company-open path:
  migration checksum manifest validation (`292d1ebc`) and the
  encrypted resource pack (`8a4bb0a2`): every company open re-read,
  re-hashed (~351 SHA-256) and re-parsed the 128 KB manifest;
  pre-splash `OnStartup` migrated the default DB and installed
  audit triggers (full table/column/trigger scan) before the first
  pixel, then company-open did it again for the selected company.

### Fixes landed on this branch

Build (WPF markup pass dominates because XAML referencing local
types makes MSBuild compile the whole app C# twice: wpftmp temp
assembly + final, ~335 app files / 310k lines incl. src+tests):

- Debug: recommended analyzers off (`Directory.Build.targets`);
  Release/CI keep them, so the 0/0 gate is unchanged where enforced.
- `AlwaysCompileMarkupFilesInSeparateDomain=false` (no AppDomain
  spawn per markup pass), shared compilation.
- Reference assemblies for Dom/App/Infra: body-only library edits
  no longer force the WPF app + wpftmp to recompile.
- Removed unused Hosting + Serilog packages (zero code references);
  DI referenced directly. Smaller restore/reference/copy graph.
- Root holds exactly one build entry (`ShouTech.ERP.csproj`); a
  root `.slnx` beside it broke plain `dotnet build` with MSB1011
  (owner defect 2026-12-17, removed). Stale `*_wpftmp.csproj`
  cleanup in the csproj keeps plain build/run unambiguous.

Startup / window-open:

- No DB work before splash: schema + audit triggers run once at
  company-open for the selected company (cached per connection;
  invalidated when a migration actually applies).
- Migration bundle + manifest validation cached per bundle stamp
  (packed installs immutable; loose files stamp-checked).
- Localization flatten is single-parse (was re-parse per nesting
  level); recycle-bin badge refresh throttled to 30 s;
  `GridLayoutBehavior` hooks columns on `CollectionChanged`, not
  `LayoutUpdated`; central tree walks prune DataGrid/TreeView/
  ListBox descent.
- `packaging/` renamed to `pkg/` (all refs updated; output paths
  inside the installer are relative and unchanged in layout).
  `Properties/`, `tools/`, `tests/`, `docs/` keep their names:
  VS publish-profile convention and hundreds of CI/script/test
  path references; renaming them buys nothing and risks CI.
  Migration source files are never renamed (applied/checksum).

### Guard

`tests/Kern.Tests/PerfBudgetT.cs`: tracked-file budget (955),
XAML budget (30), app/*.cs budget (335), no DB work in OnStartup
before AppHost init, no `LayoutUpdated` grid hook, no Serilog/
Hosting, markup-domain + analyzer/reference-assembly settings,
root solution present. Raising a budget is a deliberate edit there.

### Still owed / next structural step

- Windows before/after from the STARTUP log lines (this VM cannot
  run WPF; Linux build timing is recorded in the branch report).
- The durable build fix is splitting views/XAML from services so
  the wpftmp pass compiles only view code; services and views
  currently reference each other, so that is a separate, reviewed
  restructuring, not a tuning tweak.
- ReadyToRun remains a packaging decision (see section 6).

## 2026-12-31 — report load + window settle (Man live)

Man: program generally slow; a window freezes on first open and
needs 1-2 s to settle, still slow after close/re-enter, on a
strong PC. Benchmark: Al-Ameen opens a statement/report with
28,000 data rows in 4 s. Targets: beat 4 s at 28,000 rows;
ordinary window settles instantly; startup under 4 s.
Strength in simplicity: fewer central passes/layers on hot
paths, no behavior loss.

Research (functional reference): Microsoft WPF guidance — defer
initialization past first render, minimize layout passes
(`UpdateLayout` forces synchronous layout), UI virtualization +
container recycling for large grids, no built-in data
virtualization so materialization stays off the UI thread; cold
vs warm differ by page faults/JIT. DataGrid tuning: row+column
virtualization, Recycling, bounded height, lean cells, load on
separate threads.

Root causes found (cold and warm):

1. Reports loaded on the UI thread by default
   (`RptBase.LoadOffUiThread => false`; 1 of ~95 windows opted
   in). Query + full materialization froze the window; rendering
   virtualization was already correct everywhere.
2. Post-load UI scans: common filters after the await, totals
   recomputed over all shown rows on every grid
   `CollectionChanged`, analysis pivot/chart bound over all rows
   even when its tab was never opened.
3. Settle jitter: deferred central slices re-ran
   `ApplyGridDominantLayout` already done pre-paint; 4 slices
   mutated layout in steps after first paint.

Fixes (this commit):

- `LoadOffUiThread` default true; serialized per-window load
  gate so a superseded loader still running cannot race the
  next load (the old opt-in reason); common filters inside the
  worker; `ReportLoadTiming` log line (rows + ms, >= 50 ms).
- Totals coalesced to one queued Background pass; analysis
  bound lazily on first Analysis-tab selection.
- BaseWin: duplicate grid-dominant pass removed from deferred
  slices; wiring slices merged 4 -> 3. Slice-0 layout walks
  7 -> 6.
- Simplification measured: tracked files 1070 -> 1070 (no new
  files; budget at cap), redundant MatMoveWin override deleted,
  central deferred slices 4 -> 3, duplicate layout pass 1 -> 0.
  No file was genuinely duplicate enough to delete safely in
  this stage; consolidation beyond hot-path passes needs its
  own reviewed pass, not a blind merge.

Proof owed: Man's Windows run with `WindowOpenTiming` /
`ReportLoadTiming` log lines — first-open freeze, settle,
28,000-row statement under 4 s. Linux build proves compilation
only.

---

## 2026-12-31 — 3-4 minute waits at creation/login/indexing/main window

Man live, photo of the main window ribbon with wait cursor:
waiting is "the master of the situation" at company creation,
login, company indexing (شفط الشركات) and main-window opening,
3-4 minutes each. The report-load stage above did not touch this
path. Research before fixing: Microsoft WPF startup guidance
(defer initialization until after the first usable window;
minimize external resources on the startup path) and SQLite
locking references (shared-cache mode locks tables/schema
between connections of one process with SQLITE_LOCKED, which the
busy handler cannot queue; SQLite calls shared cache obsolete —
private cache + file locking + a bounded busy timeout is the
supported shape; WAL noted but NOT adopted here because several
backup/copy paths copy only the .db file and would miss a -wal
sidecar — that needs its own reviewed pass).

Ranked root causes found by code trace:

1. **Shared-cache SQLite everywhere.** Central connection
   normalization forced `Cache=Shared` with the 30 s default busy
   timeout and no WAL. The background index scan, audit-trigger
   ensure, migration probe, badge count and login queries are
   separate connections of one process, so they schema/table
   locked each other (`database schema is locked: main`, Man's
   photo the same evening) and stacked 30 s waits into minutes.
   Fix: private cache + `DefaultTimeout=10` centrally (migration
   commands keep their explicit 600 s); in-memory databases keep
   caller-set shared cache, its one legitimate use.
2. **Encrypted company index parsed as plain JSON.**
   `ComWin.TryLoadCachedIndex` did `File.ReadAllText` +
   `JsonDocument.Parse` on `coms.stci`, an encrypted container —
   always threw, always empty. Every company-window load fell
   through to a database query AND launched a full background
   index rebuild scanning/opening/writing every retained `.db`,
   racing company-open migration and login. Fix: read through
   `CoLocalStore.ReadIndexFile` (decrypts; legacy plaintext still
   accepted); no background rebuild — indexing is the explicit
   Reindex button and restore re-indexes its own company.
3. **Unbounded, uncached WMI fingerprint.** Four WMI queries per
   `FingerprintSvc.Collect()`, no timeout, no cache; entitlement
   refresh (splash license step, license gate, company switch,
   trial) collected repeatedly. A sick WMI service on a POS
   machine stalls each query. Fix: process-wide cache for the
   Windows source (hardware identity cannot change in-process;
   injected test sources uncached) + 3 s WMI enumeration timeout
   per component (timed-out component = absent, reduced quality).
4. **History-table DDL write on every company open.**
   `SchemaMigrator.ApplyAll` ran the ledger DDL before reading
   the ledger, so even a fully current company took a schema
   write lock on open. Fix: read-only fast probe first; full
   checksum validation still runs; DDL only when the ledger is
   missing or migrations are pending.
5. **Database query on every main-window activation.**
   `RefreshCompanyShellStateAsync` (Loaded + every Activated)
   called `HasCompaniesAsync`, opening the company database.
   Fix: a bound current-company code already proves an open
   company; `HasCompaniesAsync` itself now answers from the
   encrypted index before any database merge.
6. **Splash critical path carried deferrable work.** License
   entitlement refresh ran in the splash and again in the gate;
   sync-snapshot purge and the online coordinator (connectivity
   probe + startup backup cycle) started before the company
   window. Fix: gate is the single license refresh; snapshot +
   coordinator start after the company/login window is visible.
7. **Indexing probed registered databases.** Retained scan
   opened and wrote revive flags into every `.db` including
   registered companies, 30 s timeout each. Fix: skip registered
   paths, 5 s timeout, private cache.

Timing proof: permanent `STARTUP [phase] t=+…ms d=…ms` marks now
cover each splash step (`Splash.Binaries/Integrity/Scan/Config/
Device`), `CompaniesChecked`, `ComWinListLoaded`,
`CompanyOpenBegin`, `CompanyDbVerified`, `CompanySchemaReady`,
`LogWinShown`, `LoginSubmitted`, `LoginAuthenticated`,
`MWinConstructBegin/Constructed/Shown/Interactive`. Man's
`log.log` after retest shows exactly which phase owns any
remaining wait; target startup-to-usable < 4 s, login→main
instant feel, indexing seconds.

Guards: `PerfBudgetT.StartupWaitsCannotRegress` pins private
cache, decrypted index read, no background rebuild, fingerprint
cache/timeout, probe-before-DDL, no activation database query,
deferred splash work, no `Thread.Sleep` on the splash path.

Frank limits: Linux build proves compilation only; Windows
timing, WMI behavior on Man's POS, and the company-creation
wizard freeze (separate agent) are not proven here. Not
sale-ready.

### Window-to-window heaviness + company switch (Man 19:55/19:56)

- Every window open/reactivate called `CloseShellRibbonPopups`, which
  walked the ENTIRE main-window visual tree (ribbon ~259 buttons,
  dashboard, docked content) to find the ribbon and close its dropdown.
  The ribbon is now cached (WeakReference) after the first find;
  subsequent opens close it directly with no tree walk.
- Per-window timing: `WindowActivator` logs `WindowOpenTiming
  <Type> construct|show|show-modeless <ms>` when a phase reaches
  50 ms (construction measured at the factory entry); BaseWin already
  logs first-paint/slice/settle-total at the same threshold. Ordinary
  instant opens stay silent; a heavy window names itself and its phase.
- Company switch (7-8 minutes to the other company's login) shares
  the startup causes — shared-cache schema locks between the frozen
  shell's background work (badge/audit/index scan), the logout audit
  write, the schema DDL probe, and repeated uncached WMI fingerprint
  collection in the license gate — all fixed above. Switch phases are
  now timed: `Switch.Begin/WindowsClosed/LoggedOut/SchemaReady/
  GateDone/LoginConstructBegin/LoginShown/LoginDone` in the
  `STARTUP [...]` log lines, so any remaining wait is attributable.
- Remaining known heaviness, not changed here: BaseWin runs ~16
  central tree-walk passes per window (slices 0-2, one dispatcher
  turn) and the shell alignment walk runs at Loaded/ContentRendered/
  DispatcherLoaded; the language agent owns the switch/alignment path.
  The new timing lines will show whether these dominate on Man's PC
  before consolidating them (layout contracts are guarded; a blind
  consolidation risks the settled window appearance).

### Main window frozen immediately after login (Man 20:00)

Cannot move/minimize/close means the UI thread is blocked after first
paint, not merely disabled controls. Synchronous first-paint work in
the shell: automation-name walk over the whole ribbon tree in the
constructor, report-schedule/message loops whose first tick queries
the company DB and dispatches messages immediately on Loaded, and the
backup-folder scan inside UnfreezeAfterCompanyLogin — all contending
with the shared-cache schema locks above. All three are now deferred
to ApplicationIdle (`MWin.BackgroundLoopsStart`,
`MWin.AutomationNamesDone` marks); the window is movable/closable
first, background work follows.

### Today regression vs yesterday (Man 20:24, bisect d6338db2b..eba161972)

Yesterday's reduce (d6338db2b family) was fast; today's integrated
reduce (eba161972) freezes on any move/window request. Diff
inspection of the hot paths found three today-only UI-thread costs,
all now fixed above/in this pass:

1. `25b187b40` (issue 40) changed BaseWin central settle slices from
   sliced Background turns to ONE dispatcher turn — input
   (move/close/minimize) blocked for the whole settle on every
   window. Restored yesterday's sliced turns (input yields between
   slices); settle-total timing kept. Guard updated in WinLayT.
2. `25b187b40` added `CloseShellRibbonPopups()` before every ribbon
   command, and WindowActivator already called it per open — each
   call walked the entire main-window visual tree. Ribbon now cached.
3. Background first-tick contention added today: report/message
   loops on MWin Loaded plus `PosSyncEngine.StartBackgroundLoop`
   (c142f9854, 2-minute timer, not immediate) — loops deferred to
   ApplicationIdle; PosSync timer itself is not a first-paint cost.

Not regressors on inspection: DlgSvc conversion (dialog-only),
Entitlements per-user import gate (import-only), report off-UI gate
8e4a6b639 (UI stays free; a superseded loader can hold the gate but
not the UI thread), backup pipe server (background thread).
The shared-cache schema-lock family predates today but today's extra
background DB work (loops, index rebuild racing login, audit writes)
made its 30 s waits stack into minutes — fixed by private cache +
10 s cap + no background rebuild + read-only schema probe.

### Man's file-conflict theory tested (20:31)

Checked in d6338db2b..eba161972: no new RegisterClassHandler, no
LayoutUpdated subscriptions, no new DispatcherTimer/LanguageChanged
subscriptions on hot paths (two Loaded handlers added in new
windows), XAML changes only MWin.xaml +1 line (LicCr excluded from
the app), no merged-dictionary additions. Verdict: no duplicate/
conflicting handler registration was introduced today. What IS true
in his description: heavy central work hangs on every window —
~16 BaseWin tree-walk passes, alignment walk at
Loaded/ContentRendered/DispatcherLoaded, UiLoczr walks — and today
the one-turn settle + per-click full-shell ribbon walk + extra
background DB contention turned that weight into freezes. The
companies→login ~3 s is the schema/fingerprint/gate path timed by
the new Switch.*/Company* marks.

### Man timeline + acceptance bar (20:33/20:34)

Timeline evidence: company-creation window 7-8 s to appear; created
company تجربة; success message + error message; ~3 minutes until
that company's login window; no window testing possible today.
Acceptance bar: Phenix on the same device opens/saves/shows/hides/
moves windows in a fraction of a second and has run ~2 years without
hang or degradation; yesterday's ShouTech was fast at startup/
response. Ordinary window = fraction of a second; long-running
stability = no timer/handler/memory accumulation. Leak check in this
pass: clock timers are per-window and stopped on Unloaded (DashVw);
background loops are singletons (Interlocked/CTS guard); the new
ribbon cache is a WeakReference; BaseWin language handler is
unsubscribed on close (existing). No accumulating subscription was
found in today's diff.

### Build time (Man 20:35: 4-5 minutes on his device)

Verified: analyzers remain Release-only
(`EnableNETAnalyzers` true in Release, false otherwise,
ShouTech.ERP.csproj:41-42), unchanged in today's integration
(no diff to Directory.Build.props/csproj in d6338db2b..eba161972).
A Release build on his device therefore pays full latest-recommended
analysis over 622 C# files; Debug/local builds skip analyzers and
are the fast loop. WPF markup compile covers only 28 XAML files.
This Linux VM's Release build took ~7:45 and one run was OOM-killed
(csc exit 137) — build weight is real but separate from runtime
freezes; CI analysis is not weakened. Recommendation stands: build
Debug locally, Release only for delivery/CI.
