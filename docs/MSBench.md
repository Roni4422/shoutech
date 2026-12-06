# Microsoft Product Engineering Benchmark

**Branch:** `reduce`  
**Baseline reviewed:** 2026-12-05  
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
| Dynamics 365 Business Central | ERP finance, inventory, purchasing, sales, dimensions, approvals, role centers and audit | End-to-end posting scenarios, journal/stock reconciliation, period close, role/approval checks and module-upgrade compatibility |
| Power BI | Semantic models, KPI definitions, dashboards, drill-through and row-level security | Measure consistency, filter propagation, refresh/lineage checks and row-level security tests |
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

## Owner-priority remediation update — 2026-12-05

- **Arabic direction conflict:** a single resolver now prefers the live localization catalog. At startup, an explicit user choice (LangSet=true) wins; otherwise AppCfgSvc.Languages.Default supplies the first-run language. Company.DefaultLanguage remains company metadata, not global UI direction. The first-run picker now uses that configured default, and ribbon language changes persist the explicit-choice flag. The main-window attached language stamp no longer overrides live language for child windows. Resolver precedence, whitespace/region normalization and RTL direction classification have unit tests; RTL visual behavior still requires Windows runtime evidence.
- **Field and startup consistency:** startup single-line fields now use the same 22px token as all other input fields. Startup company/login/language/splash dimensions are centralized and enlarged within the 50%-work-area screen-fit rule. This is not a DPI or visual pass until the Windows matrix is recorded.
- **Custom modules:** customers select enforced add-ons in LicenseWin; core modules are automatic, and existing non-trial entitlements are retained. The signed request is verified and preloads the vendor License Creator's company/module/limit fields; the CLI verifies it again before issuing. Activation still requires importing the vendor-signed license. Direct payment, live pricing and order management remain gaps.
- **Microsoft comparison remains evidence-based:** Windows 11/Fluent is the reference for window chrome, direction, DPI and accessibility; Office/Excel for grids, keyboard and clipboard; Visual Studio for diagnostics; SQL Server for transaction/recovery discipline (while ShouTech currently supports SQLite/PostgreSQL); Defender for threat controls; Teams for offline delivery; Edge for signed distribution and rollback. No numeric Microsoft-equivalence score is published without matching runtime evidence.

## CI findings from this review

- Windows CI run [47477063251](https://github.com/Roni4422/shoutech/actions/runs/47477063251) completed with **802 passed, 3 failed, 0 skipped** out of 805 tests on code commit ae3ba019721bc6ac50c4110c3f92f678c5c04011. All preceding static audits, root build/launch, full solution build, License Creator build, device identity build/self-test and native SecEng build/rejection test passed. The three failures were two contradictory duplicate expectations in `PgChT.cs` (the same text-to-integer and text-to-json conversions were each expected both supported and unsupported) and one overbroad assertion in `UsrPfT.cs` that treated the unrelated `RememberPassword` preference flag as a plaintext database password.
- The conversion test now uses genuinely unsupported type-family pairs for its negative cases. The preference test now inspects only the serialized company-database preference object and asserts its exact safe field set (`CompanyCode`, `Provider`, `SavedAtUtc`). These test corrections are committed as [b005ce3](https://github.com/Roni4422/shoutech/commit/b005ce387c30c5841e3e06c38c4a5c8b2fb29c1a) and [3b48216](https://github.com/Roni4422/shoutech/commit/3b48216e017e5775fab90982f33a1e3d6a45fa7e); **the rerun is pending/in progress and is not yet evidence of a pass**.
- Database parity run [47477063187](https://github.com/Roni4422/shoutech/actions/runs/47477063187) completed successfully for both SQLite and PostgreSQL on the earlier reviewed code commit. New parity validation is running on the corrected branch head.
- Engineering index run [47477063186](https://github.com/Roni4422/shoutech/actions/runs/47477063186) completed successfully on the earlier reviewed commit. A refreshed index is running on the corrected branch head.
- The earlier SQL migrator staging mismatch was corrected so test fixtures can locate the built migrator. The full solution build passed in the Windows run; the remaining observed gate was the three test failures listed above.
- Kern.Tests intentionally disables parallel execution because AppState, AppHost permissions and connection settings are shared. Several fixtures launch the SQL migrator with bounded 120-second waits, so the full suite is materially slower than the compile and static-audit stages.
- The password-policy validator honors configured bounds and enabled composition rules. Its regression tests are part of the Windows suite; no new claim of full security-policy compliance is made.


- Follow-up Windows CI run [47481733280](https://github.com/Roni4422/shoutech/actions/runs/47481733280) reached the full test-project build but failed before executing the suite: `UsrPfT.cs` used LINQ `Select` without importing `System.Linq`. The missing import is fixed in commit [d3b8b74](https://github.com/Roni4422/shoutech/commit/d3b8b74603754e40bfb15ce4c9048cdbaf275eda); the new commit requires a fresh Windows CI run before the fix is considered verified.
- Database parity run [47481733265](https://github.com/Roni4422/shoutech/actions/runs/47481733265) passed for both SQLite and PostgreSQL, including migrations, the SQLite-to-PostgreSQL conversion preflight, and the database-only test suite.
- Engineering index run [47481733307](https://github.com/Roni4422/shoutech/actions/runs/47481733307) passed and refreshed the repository inventory on the branch.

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
1. The owner-approved password minimum is **4 characters** for new or changed passwords. The validator also honors configured bounds and explicitly enabled composition rules; regression tests cover a 12-character configured minimum, invalid bounds and optional character classes. Existing stored hashes remain verifiable and are not forcibly reset. Four characters remains below the eight-character baseline cited by the standards commitment, so this is a documented residual risk, not standards compliance.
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
- **Validation:** the selected `Category` field is the canonical directory parent and numbering prefix; `GroupCode` is retained only as a legacy fallback. Regression tests cover category precedence, legacy fallback and an unassigned parent. Preview and transactional save use the same category prefix. SQLite/PostgreSQL parity, UI scaling and Windows build/test workflows must pass on the exact PR head before merge.


## Expanded Microsoft product benchmark — beyond Dynamics 365

The benchmark is intentionally multi-product. ShouTech is an ERP, but it depends on the same disciplines that Microsoft validates across its desktop, data, identity, collaboration, analytics and developer products. These are separate reference tracks; one product is not a proxy for another.

| Microsoft product family | What we compare in ShouTech | Concrete acceptance evidence |
|---|---|---|
| **Windows 11 / Fluent / WinUI** | Window lifecycle, title bars, command surfaces, layout, DPI, high contrast, RTL/LTR, focus and touch | Runtime matrix on Windows 10/11; 100%, 125%, 150%, 200% scaling; keyboard-only path; RTL/LTR screenshots; resize/minimize/restore; UI Automation tree |
| **Microsoft 365 / Word** | Document editor ergonomics, styles, pagination, print preview, keyboard shortcuts and recovery | Create/edit/print representative invoices, quotations, statements and reports; reopen saved documents; verify page breaks, fonts, headers/footers and printer output |
| **Excel** | Dense editable grids, validation feedback, sort/filter, multi-select, copy/paste, fill, undo and import/export | Grid scenario suite for invoice lines, inventory counts and journal lines; keyboard-only editing; clipboard round-trip; large-data responsiveness; no phantom blank columns |
| **Access** | Relational form/subform behavior, lookup controls, parent-child navigation and data validation | Company-scoped foreign-key tests; parent-to-child card navigation; combo lookup keyboard behavior; delete/restrict/cascade policy tests; duplicate and orphan rejection |
| **SQL Server** | ACID transaction boundaries, concurrency, backup/restore, audit, indexes and query plans | Rollback/fault-injection tests; simultaneous posting tests; backup restore drills; integrity checks; SQLite/PostgreSQL parity; measured query plans on realistic volumes |
| **Visual Studio / .NET diagnostics** | Build reproducibility, test isolation, structured logs, crash diagnosis, profiling and support bundles | Clean Windows build; full test artifacts; correlated error IDs; redacted support export; CPU/memory/allocation profiles; reproducible crash reports |
| **Microsoft Entra ID** | User identity lifecycle, role-based access, session boundaries and optional enterprise federation | Permission matrix by role/company/branch; revoke/disable tests; session expiry; audit of privileged actions; federation only when actually implemented |
| **Microsoft Defender / Defender for Endpoint** | Threat model, malware-resistant update path, tamper resistance, event visibility and incident handling | Signed artifact verification; update tamper rejection; least-privilege tests; secrets scan; dependency review; incident/audit evidence. This does not claim ShouTech replaces endpoint protection |
| **BitLocker / Windows data protection** | At-rest protection assumptions for local databases, backups and exported files | Documented encryption boundary; encrypted backup/export tests; key custody and recovery drill; verify temporary files and logs do not leak secrets |
| **SharePoint** | Document metadata, version history, controlled sharing and retention concepts | Attachment/document version tests; access checks; retention/soft-delete audit; restore previous version; no cross-company file disclosure |
| **Power BI** | KPI consistency, semantic definitions, drill-through, filters, refresh and row-level visibility | Reconcile dashboard totals to posted ledgers; test filter propagation; verify branch/company data boundaries; refresh lineage and stale-data indication |
| **Teams / Outlook** | Notifications, approvals, scheduled reminders and delivery reliability | Durable outbox; offline/online transition; bounded retries; duplicate suppression; delivery audit; actionable failure state. No silent success when delivery has not occurred |
| **Edge / Microsoft Update engineering** | Signed distribution, update integrity, staged rollout, rollback and compatibility | Interrupted-update recovery; signature/hash validation; rollback drill; supported Windows build matrix; migration compatibility test |

### Scoring rules

- Use **Proven**, **Partial**, **Gap**, or **Unverified** for each product-family capability. Do not collapse the matrix into one average that hides critical failures.
- A static source audit proves only source structure. A passing unit test proves only its tested behavior. UI claims require runtime evidence; security claims require negative tests and threat-model evidence; recovery claims require an actual restore.
- Record the exact commit SHA, workflow run, operating system, configuration, test data scale and artifacts with each result.
- Microsoft product behavior is a reference target, not a claim that ShouTech has Microsoft's cloud infrastructure, threat intelligence, telemetry scale or service-level guarantees.

### How the Microsoft comparison changes implementation priorities

1. **Windows + Office + Excel:** consistent shell, predictable keyboard paths, accessible controls, and a grid that behaves like a professional spreadsheet where appropriate.
2. **Access + SQL Server:** normalized relationships, company/branch isolation, transactional posting, provider parity, migration safety and recoverability.
3. **Visual Studio + Defender + BitLocker:** repeatable builds, diagnostics, signed releases, encryption boundaries and auditable security controls.
4. **SharePoint + Power BI + Teams + Outlook:** document lifecycle, trustworthy reporting, approvals and reliable asynchronous notifications.
5. **Dynamics 365:** ERP process integration across finance, inventory, purchasing, sales, CRM and manufacturing. Dynamics is one reference among several, not the entire Microsoft benchmark.

### Official Microsoft references

- Windows inclusive design: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/designing-inclusive-software
- Windows keyboard accessibility: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/keyboard-accessibility
- Windows accessibility checklist: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessibility-checklist
- Windows Win32 accessibility and DPI best practices: https://learn.microsoft.com/en-us/windows/win32/winauto/accessibility-best-practices
- Power BI report accessibility: https://learn.microsoft.com/en-us/power-bi/create-reports/desktop-accessibility-creating-reports
- SQL Server security: https://learn.microsoft.com/en-us/sql/relational-databases/security/secure-sql-server
- Microsoft Defender for Endpoint overview: https://learn.microsoft.com/en-us/defender-endpoint/overview-endpoint-detection-response

## Integration branch validation note — 2026-12-05

- The first Windows CI attempt reached the screen-fit audit and failed because CoaWin declared MinWidth=1080 and MinHeight=600, exceeding the repository's 684x384 minimum-window cap at the 1366x768 reference size.
- The integration branch reduced only the minimum to 680x380 while preserving the intended wide default workspace at 1400x760. This keeps the account directory/card window wider than tall and allows smaller displays to fit.
- Windows CI must be repeated on the updated head before this fix is considered validated. The earlier run did not produce a test-result artifact because the screen-fit gate stopped the job before the test stage.
- Do not merge PR #5 while Windows CI or either database parity job is pending or failing.
