# Microsoft Product Engineering Benchmark

**Branch:** `reduce`  
**Baseline reviewed:** 2026-12-04  
**Purpose:** Raise ShouTech's engineering quality by benchmarking relevant Microsoft products. This is a quality and engineering comparison, not a claim that an ERP should reproduce unrelated Microsoft product features.

## Benchmark rules

- Compare each capability with the Microsoft product that owns that discipline.
- Score only reproducible behavior. A class, window, service, or document entry is not proof that a feature works end to end.
- Use four evidence states: **Proven** (automated or repeatable runtime evidence), **Partial** (implemented but incomplete or incompletely tested), **Gap** (missing or known weakness), and **Unverified** (evidence is insufficient).
- Do not publish a numeric score until the same acceptance suite has run on a recorded commit. Do not infer Microsoft's internal quality or compare proprietary internal metrics.
- Reassess at each major release and after changes to startup, security, persistence, UI foundations, logging, packaging, or recovery.

## Product-to-discipline map

| Microsoft reference | ShouTech area to benchmark | Required evidence |
|---|---|---|
| Windows 11 / Fluent guidance | Window chrome, navigation, layout, DPI, RTL, keyboard, touch, accessibility | Visual/runtime matrix across windows, languages, scaling, resize and input methods |
| Word / Excel / Office | Document editing, grids, clipboard, keyboard workflows, printing, recovery | Scenario tests for editing, copy/paste, undo, validation, print preview and printer output |
| Visual Studio | Error diagnostics, logs, traces, crash reports, performance profiling | Coded error coverage, correlated logs, reproducible diagnostics, actionable support export |
| SQL Server | Transaction integrity, security, backup, restore, audit, indexing and recovery | SQLite/PostgreSQL parity, fault injection, restore drills, concurrency and query plans |
| Microsoft Defender | Local protection, tamper resistance, detection and response boundaries | Threat model, security tests, signed updates/artifacts, audit evidence and incident workflow |
| Microsoft Teams | Background work, notifications, connectivity loss and retry behavior | Offline/online transition tests, durable queue, bounded retries, delivery audit |
| Microsoft Edge | Secure distribution, update integrity, profile/session recovery and compatibility | Signed installer/update validation, rollback/recovery tests, supported Windows matrix |

The ERP is not a browser, office suite, endpoint detection platform, or database engine. The comparison applies the relevant engineering principles; it does not require copying unrelated product scope.

## Initial evidence-based baseline

This baseline is intentionally conservative. Some repository documents are historical snapshots and explicitly warn that their counts or measurements are not current. They are leads for re-audit, not current proof.

| Discipline | Initial state | Evidence and gap |
|---|---|---|
| Windows-style UI and RTL | **Partial** | Central RTL audit and visual token system exist. The RTL audit describes static source checks; its own documentation says Windows runtime visual proof remains outstanding. The current user-reported duplicate taskbar and caption-button defects must be retested on a real Windows desktop. |
| Office-style editing and printing | **Unverified** | A unified print designer and shared grid infrastructure exist in the product. The reviewed CI does not demonstrate end-user editing scenarios, keyboard/clipboard behavior, physical printer output, or thermal/label printer compatibility. |
| Visual Studio-style diagnostics | **Partial** | A central error catalog, stable error codes and log window exist. The error-reporting coverage document warns that its catch counts are historical and not a fresh scan. End-to-end vendor receipt, privacy filtering, correlation and support workflow have not been proven by the evidence reviewed here. |
| SQL Server-style data reliability | **Partial** | SQLite and PostgreSQL are the supported providers, with a database parity workflow. The latest recorded parity run passed on commit `3865c660`; it is not evidence of restore drills, crash recovery, high-contention behavior or production-scale query performance. SQL Server itself is not an active provider. |
| Defender-style protection | **Partial** | Native SecEng and device identity/licensing checks have build/self-test coverage. These do not make ShouTech an endpoint detection and response product. A full threat model, penetration assessment, signed-update validation and recovery exercise remain necessary. |
| Teams-style background delivery | **Partial** | A Windows worker and outbound webhook/outbox architecture are documented. The architecture document identifies email/SMS connectors and POS synchronization as not implemented active behavior. Offline retry and delivery observability need scenario tests. |
| Edge-style distribution and recovery | **Unverified** | Installer/signing and licensing work exists, but the reviewed CI does not establish update rollback, interrupted-update recovery, upgrade compatibility, or a supported Windows version matrix. |
| Performance and startup | **Unverified** | `tools/PerfT` measures selected headless segments; its source explicitly says these are not application startup timings. A cold-start-to-interactive-window measurement on Windows, plus CPU/memory/long-session profiling, is still required. |
| Security policy | **Gap — high priority** | `docs/SECURITY_ENTERPRISE.md` now records the owner-approved four-character minimum. New/default settings and existing configuration files are normalized to a floor of four; existing stored credentials remain valid for sign-in and are not forcibly reset. Four characters is still below the eight-character baseline cited by the standards commitment, so this control remains a known security limitation rather than a claim of standards compliance. |
| Quality gates | **Unverified — release gate** | Branch protection / ruleset state could not be verified with the available GitHub connection permissions. Do not assume required checks are enforced or disabled; confirm in repository settings. |

## CI findings from this review

- At commit `3865c660`, repository index generation and SQLite/PostgreSQL parity workflows completed successfully.
- The Windows CI run at that commit passed root build, default launch smoke test, full solution build, license issuer build, device identity build/self-test, and native SecEng build/tests; the .NET test step was still running at the time of the first review.
- The immediately preceding Windows run failed in integration tests because test fixtures could not locate `tools/SqlMigrator/bin/...`. The project reference builds the migrator under the shortened `tools/SqlMig` directory, while the test fixture expects a staged `tools/SqlMigrator` folder under its test output. The test project copy target was corrected to stage those files under `$(OutDir)`; subsequent Windows CI runs were cancelled by newer commits before the full test step, so the correction remains pending validation.
- A source audit found that `PwdPolicy.Validate` hard-coded a three-character minimum and ignored `PasswordPolicySettings.MinLength`, and also ignored the optional uppercase/lowercase/digit/special-character switches. The validator now honors the configured minimum and maximum (bounded to 3–128) and enforces only the character classes explicitly enabled by the operator. Regression tests cover a 12-character configured minimum, invalid bounds, each composition rule, and a fully compliant password. This is a code fix awaiting green Windows CI, not yet a proven runtime result.
- The latest branch head at the start of this review was `cfcb5718`. The successful index/parity runs and the in-progress Windows run were on `3865c660`, so they must not be represented as tests of the later head until CI reruns.

## Ribbon completeness — clarification (2026-12-04)

The latest static route census recorded **262 ribbon entries** and the
current `RibbonNav` source contains real language-switch handlers and a
separate `PermTplWin` route. The earlier `RIBBON_AUDIT.md` summary
(216 complete / 36 partial / 4 dead) is a historical snapshot and its
four dead-language-button statement is stale.

A route is not proof of a complete feature. The census can establish that a
key reaches a handler/window class, but it does not prove that the destination
contains all fields/actions implied by the label, reads the correct company
data, persists changes, enforces permissions, or behaves correctly on screen.
Some entries intentionally share a multi-mode destination (for example
`DocSearchWin`, `SupportWin`, and `DefManagerWin`); some are shell commands
or language switches and should not open a new window.

**Current honest answer:** the 262-entry static route map is substantially
wired, but it does not establish that all ribbon destinations are complete.
The outstanding work is per-button semantic/content review and Windows
click-through with real data. Do not advertise every ribbon function as
complete until each entry has an acceptance result.

## Priority remediation sequence

### P0 — Release-blocking evidence
1. Make Windows CI green, including all integration tests; fix the SQL migrator staging defect and retain test artifacts.
2. Run the UI on Windows 10 and 11 at supported DPI/scaling settings. Verify the duplicate taskbar, title-bar controls, hover states, resize/minimize/maximize, RTL/LTR and every startup window.
3. Execute backup/restore drills for both SQLite and PostgreSQL, including interrupted writes and corrupted-backup rejection.

### P1 — Security and supportability
1. The default password minimum remains 3 by an earlier product decision. The password validator previously ignored the configurable MinLength value despite documentation saying operators could raise it; this defect is now fixed in Auth.cs and regression tests cover a 12-character configured minimum plus invalid bounds. CI must pass before this fix is marked proven. Decide separately whether the commercial default should be raised; changing the default affects new/changed passwords, while existing hashes remain verifiable.
2. Re-audit every exception boundary against the current source tree; identify silent catches and ensure log-sink failure cannot recurse.
3. Prove error-report delivery end to end, including consent/EULA basis, data minimization, redaction, retry, deduplication, customer-visible controls and vendor-side acknowledgement. Offline operation must remain unaffected.
4. Establish signed release/update verification and a tested rollback/recovery path.
5. Verify the branch ruleset in repository settings, then require successful Windows CI, database parity and engineering-index checks before merging; restrict direct pushes where appropriate.

### P2 — Product experience and performance
1. Build a repeatable Office-style workflow suite for grids, keyboard navigation, clipboard, undo/redo, document editing and printing.
2. Add Windows UI Automation/accessibility checks for names, keyboard focus, contrast, text scaling and screen-reader navigation.
3. Measure cold and warm startup, time-to-interactive, CPU, memory, allocations and long-session growth on a defined Windows reference machine.
4. Exercise background delivery during network loss, application restart, duplicate messages and server throttling.

## Acceptance evidence required before a score is published

- Exact commit SHA, operating system/build, hardware profile, test command and test artifact.
- Pass/fail count and the full list of skipped or quarantined tests.
- For UI: screenshots or recordings for both LTR and RTL, DPI settings, window dimensions and interaction scenarios.
- For performance: at least 10 cold-start and 10 warm-start samples; report median and p95, not a single best run.
- For data safety: restore result, integrity checks, transaction rollback and provider-specific parity evidence.
- For security: threat model, test vectors, negative tests, signed artifact verification and documented residual risks.

## Official Microsoft reference material

- [Windows app development best practices](https://learn.microsoft.com/en-us/windows/apps/get-started/best-practices) — UX, performance, accessibility, security, window behavior and input methods.
- [Windows design guidelines](https://learn.microsoft.com/en-us/windows/apps/design/) — Fluent layout, typography, navigation, commanding, motion and materials.
- [Windows accessibility checklist](https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessibility-checklist) — keyboard access, contrast, readable text and automated regression checks.
- [Visual Studio profiling overview](https://learn.microsoft.com/visualstudio/profiling/profiling-overview) — CPU, memory, .NET counters and event-based diagnostics.
- [Secure your SQL Server](https://learn.microsoft.com/en-us/sql/relational-databases/security/secure-sql-server) — least privilege, auditing, encryption, monitoring, backup and restore.
- [Microsoft Defender for Endpoint: EDR overview](https://learn.microsoft.com/en-us/defender-endpoint/overview-endpoint-detection-response) — incident correlation, investigation and response boundaries.

## Related ShouTech evidence

- `docs/ARCHITECTURE.md`
- `docs/SECURITY_ENTERPRISE.md`
- `docs/ERROR_CATALOG.md`
- `docs/ERROR_REPORTING_COVERAGE.md`
- `docs/VISUAL_PASS.md`
- `docs/RTL_MIRROR_AUDIT.md`
- `docs/STARTUP_PERF_STUDY.md`
- `tools/PerfT/Program.cs`
- `.github/workflows/windows-ci.yml`

## Compact dynamic typography and density — 2026-12-05

**Implementation status:** Partial — focused Windows build and unit tests passed; the real WPF visual sweep remains outstanding.

- Options -> Font now selects the entire application or one of nine UI areas: table rows, table headers, input fields, field labels, buttons, menus, window titles, ribbon/toolbar and status bar.
- Per-area overrides are optional and inherit the global font size when unset. Changing the whole-application size clears old area overrides only when the global value actually changes; saving unrelated Options no longer erases custom area sizes.
- Legacy preference version 3 used 13 as a sentinel for the theme's 11pt default. Version 4 migrates that legacy value to 11pt while preserving explicit Quick Access choices made after version 3.
- Compact metric targets at font sizes 10 / 11 / 13 / 16 / 18 / 20:
  - Single-line fields: 21 / 22 / 25 / 29 / 32 / 35px.
  - Grid rows: 19 / 20 / 23 / 27 / 29 / 32px.
  - Grid headers: 21 / 22 / 25 / 29 / 32 / 35px.
  - Buttons: 31 / 32 / 35 / 39 / 41 / 44px.
- Internal padding stays deliberately small in both the live visual-tree applier and the base WPF styles, including controls generated after window load: 2px horizontal and 0px vertical for fields; 2px horizontal and 0px vertical for grid cells; 1px horizontal and 0px vertical for inline grid editors; 3px horizontal and 0px vertical for headers; 5px horizontal and 1px vertical for buttons. Paired form labels align to the field-facing edge in LTR and RTL; Options label-to-field spacing is 2px rather than 8px.
- Grid rows and headers use compact minimum heights with automatic height enabled, so wrapped content can expand instead of being clipped. Inline grid editors inherit the grid font and row minimum. Multiline text fields retain their existing extra-line space and grow only when the selected font requires it.
- The POS touch surfaces remain exempt from desktop compact scaling. RTL/LTR continues to come from the existing shell language-direction service; this change does not set a fixed flow direction.
- **Microsoft comparison:** follows Fluent's centralized typography/metric-token principle and Excel's dense grid presentation. The current automated source audits are not a substitute for Windows DPI, keyboard, screen-reader, high-contrast and runtime text-clipping checks.
- **ERP comparison:** Al Ameen v10 and Phenix v10 remain reference points for dense entry forms and compact schedules; ERPNext and Odoo remain reference points for user-level presentation preferences and responsive data views. This implementation does not claim functional parity with those products; only the measurable font/metric behavior is in scope here.
- **Automated validation:** the focused Windows build completed with zero warnings and zero errors; all 14 compact scaling tests passed (0 failed, 0 skipped). SQLite and PostgreSQL parity checks also passed on the same code snapshot.
- **Remaining repository gate:** the broader Windows CI is still blocked before compilation by the pre-existing screen-fit audit for CoaWin (declared minimum 1080x600 exceeds the audit cap 684x384). This file was not changed by the scaling work.
- **POS workspace and scanner input:** both standalone and shell-launched POS windows now open maximized. POS geometry persistence is disabled so an old saved child-window size cannot override the cashier workspace. The barcode/name input uses 2-DIP horizontal padding, zero vertical padding and single-line text to prevent the visible value from being clipped. The screen-fit audit now asserts these POS rules. The focused Windows build on the POS code commit succeeded with 0 warnings, 0 errors and 40/40 tests; the full Windows workflow remains blocked earlier by the unrelated CoaWin 1080x600 screen-fit declaration.

## Material directory hierarchy and group-prefixed numbering — 2026-12-05

- The material directory now uses the material's `GroupCode` as its authoritative parent link. Group cards nest through `ParentCode`; material cards render as leaves under their assigned group. The older `Category` field remains a separate classification and is only a compatibility fallback when no group code is stored.
- Creating a material from a selected group defaults the new card to that parent. Creating from a selected material uses that material's group parent.
- New grouped material codes use the group code as the leading segment and a numeric suffix. Preview and transactional allocation use the same prefix for SQLite and PostgreSQL; save validates that the parent group belongs to the active company and that manually entered codes preserve the parent prefix.
- Existing material codes are not rewritten when an existing material is moved between groups. This preserves references in posted documents, stock movements, barcodes and integrations; a dedicated controlled renumbering/migration operation would be required before changing established codes.
- **Microsoft comparison:** the hierarchy follows the familiar parent/child tree model used in Microsoft management consoles and the predictable code-plus-description navigation pattern used in Microsoft Dynamics. Search keeps the matching group context visible rather than flattening the hierarchy.
- **ERP comparison:** the parent group and child item model is aligned with the category/item browsing pattern found in Al Ameen v10, Phenix v10, ERPNext and Odoo. The implementation preserves separate product classification fields instead of overloading one field for both hierarchy and reporting.
- **Validation:** source checks confirm GroupCode drives the tree, the selected parent flows into new material cards, and preview/save share the same group prefix. SQLite and PostgreSQL parity and the Windows build/test workflows are running for this revision. The broader Windows UI workflow remains subject to the existing CoaWin screen-fit gate.

## Integration checkpoint — 2026-12-06

### UI, shell and workflow comparison

- **Microsoft Windows 11 / Fluent:** shared visual identity remains centralized; the dashboard clock uses WPF-native ScaleTransform animation rather than unsupported projection APIs. The main shell's caption glyphs are enlarged, the unused quick-access row collapses with its preference, and the dashboard preserves physical left/center/right regions in RTL and LTR. Static audits still do not prove Windows DPI, high-contrast, screen-reader or real-device rendering.
- **Microsoft Excel / Office:** invoice, order, cheque and cash-entry grids gain shared lookup suggestions, searchable rows, explicit numeric alignment and material-unit options. This is not a claim of full Excel editing parity; clipboard, undo/redo, and large-grid performance still need runtime acceptance.
- **Al Ameen ERP v10 / Phenix ERP v10:** dense invoice headers, fast account/material lookup, serial and unit selection, and compact form spacing are the relevant comparison points. The current implementation keeps source-document traceability and database-backed records as the acceptance criteria; no parity claim is made without click-through tests.
- **ERPNext / Odoo:** material group hierarchy, user-level display preferences, multi-language direction, report shortcuts and company-scoped persistence are the comparison points. The implementation preserves ShouTech's SQLite/PostgreSQL provider choice per company and does not copy their multi-provider assumptions.

### Integration changes and evidence

- Per-area font sizes are optional and bounded; unset areas inherit the application font. Legacy quick-access preferences migrate to hidden by default, while explicit current-version choices remain intact.
- The material directory now exposes the selected group as its parent, retains a compatibility fallback for older records, and opens a new material card prefilled with the selected parent.
- Invoice lines can use the material card's saved unit rows, barcode and conversion factor. Invalid stored unit JSON is reported and safely treated as no unit rows.
- The main dashboard rotates two selected learning topics and one ShouTech topic daily. Its ten topic filters and report shortcuts are localized in Arabic, English, French and Turkish; the offline guide contains the expanded knowledge library.
- SQLite and PostgreSQL parity, migrations, conversion preflight and tests passed on intermediate commit `72c19ae62c423ca1d828ea913678af8d49e585a4`. This evidence predates the later help-window and localization additions; the latest branch head must pass its own CI before any merge.
- The draft integration branch is not release-ready until Windows CI, UI-scaling CI and both database-provider parity jobs pass on the same latest commit, and the remaining overlapping files receive semantic review.
