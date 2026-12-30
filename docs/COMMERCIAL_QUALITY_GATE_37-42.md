# Commercial Quality Gate — Issues #37–#42

**Target branch:** `v3`  
**Purpose:** One evidence-led release gate for the six integrated workstreams. This document is a tracking and acceptance contract, not a declaration that the product is ready.

## Installment accounting gate update

The installment source-link audit is recorded in `docs/INSTALLMENT_ACCOUNTING_LINK_AUDIT.md`. On the temporary quality-gate branch, migration 176 and the application workflow now add stable SAL/POS source identity, validate the posted invoice/customer/currency/open balance, prevent duplicate source plans, open the shared installment window from the posted invoice, atomically allocate receipt postings to the invoice, and release net invoice balance on installment refunds. General reconciliation is blocked from bypassing an active installment plan; legacy unlinked plans are view-only for collection/refund, and plan deletion is blocked after voucher history.

Issue #37 remains **OPEN**. The separately approved customer-receivable source path, controlled legacy-plan backfill, partial refund cancellation and re-correction of a cancellation voucher, governed rescheduling after collections, and due-alert/Windows acceptance remain outstanding. A full posted refund can now be cancelled by a separate opposite customer receipt voucher that restores invoice allocation and schedule balances atomically. No build or tests were run; the implementation is statically reviewed only.

## Non-negotiable rules

1. A changed file, merged commit, or closed GitHub issue is not proof of completion.
2. Every acceptance item must have reproducible evidence: command, environment, expected result, actual result, and artifact/log where applicable.
3. Do not run destructive migration, conversion, restore, or data-cleanup tests against customer databases.
4. Coordinate shared schema changes before implementation. Preserve `material_id` for material records and foreign keys; `cls_id` is for Classes only.
5. Preserve the v3 accounting classification model (`FinAnW` Type/SystemRole); do not substitute account-prefix or account-name heuristics.
6. No direct unreviewed push/merge into `v3`; no new branches without owner approval.
7. Full build and comprehensive regression run happen after the integrated fixes are ready. Targeted tests may be run during development, but must not be presented as the final release gate.
8. A commercial release remains **FAIL** until every mandatory gate below is proven. A cancelled or skipped CI run is not a pass.

## Evidence baseline captured 2026-12-26

This baseline summarizes GitHub issue descriptions and their recorded comments. It is not a fresh local build or a substitute for checking the latest CI run.

### #37 — Installments, accounting links, and alerts

Recorded progress comment references commit `8bdbbe0e076f30c0712256ffbe366f7bee4d5d09` and migration 214. It reports:
- Customer, supplier, employee-advance, and GL-account directions; foreign currency using dated rates; GL + party-ledger + FIFO allocation in one transaction; compensating reversal; period lock; due alerts.
- Idempotency key and unique company-scoped index; duplicate retry replay and conflicting payload rejection; optimistic schedule update guard.
- Fresh SQLite harness passed the listed FX, balance, duplicate, concurrency, allocation, reversal, edit, and period-lock cases.
- Migration bundle/checksum checks and database-parity CI were reported successful at that commit.

**Proof still explicitly owed in the issue comment:** Windows CI green through the new installment tests; owner-run Windows UI test (collect/reverse/edit, Arabic RTL); live PostgreSQL collect/reverse execution.

**2026-12-30 source-linked installment implementation:** migration 176 adds source invoice identity, a company-scoped unique active-plan index, allocation-release tracking, and installment refund audit rows in both providers. Plan creation validates a posted SAL/POS invoice in the active company, exact customer/currency, and exact open balance. The posted-invoice window opens the shared installment editor prefilled from the source. Receipt posting now calls the normal reconciliation allocation path inside the posting transaction; refund posting releases the matching invoice allocation and reduces invoice `paid_amount` in the same transaction. General reconciliation cannot bypass an active installment plan. Unlinked legacy plans are not collectable/refundable, and plans with voucher history cannot be deleted. These changes are not yet built or tested.

**Acceptance before closing:** all party types and approved standalone receivable sources; legacy-plan link/backfill; partial payments and residual balances; dated FX and missing-rate fail-closed; balanced journals; durable collection-to-journal linkage; duplicate and concurrent attempts; opposite-voucher refund cancellation with allocation restoration; governed rescheduling; locked periods; company isolation; due-today/tomorrow notifications with company language/timezone/permissions; SQLite and PostgreSQL execution; Windows WPF workflow evidence.

### #38 — Database migrations and SQLite/PostgreSQL parity

Recorded progress comment references migration 213 and reports:
- SQLite/PostgreSQL migration registry and bundle/checksum verification.
- Fresh SQLite migration chain, idempotent rerun, integrity and foreign-key checks.
- Populated pre-migration upgrade with sentinel preservation.
- Checksum tamper rejection and SQLite backup/restore.
- Database-parity CI passing for both providers at the referenced commit.

**Gaps explicitly recorded:** PostgreSQL backup/restore on a real company database; full SQLite-to-PostgreSQL conversion cutover; preflight parity for indexes, triggers, checks, defaults, and sequences; clean Windows install/upgrade/restore.

**Acceptance before closing:** fresh install and supported upgrade on both providers; same logical schema and behavior; checksum/tamper protection; idempotency; FK/index/trigger/default/sequence parity; transaction and decimal/date/boolean semantics; backup and restore for both providers; conversion preflight and cutover rehearsal; company data isolation; no customer-data mutation during tests.

**2026-12-29 database backup audit:** `docs/DATABASE_BACKUP_RESTORE_AUDIT.md` confirms that the current `.stb` STEI package is encrypted/signed company-data exchange, not a full provider-native disaster-recovery backup; it excludes installation/security identity and audit/engine-history tables. No native PostgreSQL `pg_dump`/`pg_restore` drill is evidenced, and the read-only conversion preflight is structural only. The database parity workflow was aligned to PostgreSQL 16 to match the migration-smoke workflow and now waits on `pg_isready` with bounded retries. This is a CI reliability correction, not proof of database restore.
**2026-12-30 SQLite connection-integrity correction:** the standalone `SqlMigrator` SQLite connection factory now sets `ForeignKeys=true` before opening the connection, matching the desktop startup migrator and `StDbConv`. This closes a per-connection enforcement gap in the administrative migration path; the runner now also checks the live connection pragma and aborts before migration if it is not enabled.
**2026-12-30 foreign-key parity correction:** `DbConv.InspectAsync` now compares actual SQLite/PostgreSQL foreign-key signatures, including ordered source/reference columns, referenced table, update/delete actions, and match mode.
**2026-12-30 semantic index parity correction:** the preflight now compares index uniqueness, access method, ordered key terms, and normalized partial predicates without depending on provider-specific index names. **2026-12-30 column-default parity correction:** the preflight now reads provider column defaults and compares normalized expressions, including common timestamp and boolean defaults. Provider-specific sequence expressions remain outside the proof.
It also compares composite primary-key column order, preserves SQLite's documented nullable-composite-key behavior (while accounting for INTEGER rowid aliases, STRICT and WITHOUT ROWID tables), and blocks PostgreSQL INCLUDE columns and NULLS NOT DISTINCT indexes that cannot be represented by the current SQLite contract. Trigger execution shape and per-table CHECK counts are compared; CHECK expression signatures are now extracted from both providers and conservatively normalized, with dialect differences surfaced for manual semantic review. Generated-column mode and BY DEFAULT identity/sequence generation semantics are compared; foreign-key deferrability and initially-deferred counts are compared per table. Generated-expression equivalence, trigger body semantics, and live sequence values remain manual/data-state gates. The changes have not yet been exercised by a fresh migration/upgrade/parity run; #38 remains open.



**2026-12-30 expanded schema parity inspection:** `DbChk` now uses SQLite `table_xinfo` and PostgreSQL `information_schema.columns` to detect generated columns and identity generation. It compares generated mode, BY DEFAULT/ALWAYS identity semantics, and foreign-key deferrability counts. It extracts CHECK expressions from SQLite table DDL and PostgreSQL `pg_get_constraintdef`; dialect differences are warnings requiring manual semantic review, while unvalidated PostgreSQL CHECK constraints block. Current sequence values and trigger function/body equivalence are not claimed as automatically proven.

**2026-12-30 SQLite enforcement audit:** Microsoft.Data.Sqlite connections are required to enable foreign keys per connection. Company-management fallback and warehouse-seeding paths were corrected to use the central normalizer. `DatabaseHealth` now verifies `PRAGMA foreign_keys=1`, and desktop `SchemaMigrator` verifies the pragma before acquiring the migration lock. The standalone `SqlMigrator` and read-only `StDbConv` already enabled it. `DbChk` already runs SQLite `integrity_check` and `foreign_key_check`, and checks PostgreSQL unvalidated FKs. Static review only; no build or database execution.

**Still open:** inventory all runtime connection creation paths, verify SQLite/PostgreSQL indexes/triggers/checks/defaults/generated columns/sequences parity, prove migration execution on both providers, and run a controlled orphan-row/constraint-enforcement drill.
### #39 — Reports and financial statements

No progress evidence was present in the issue comments at the time of this baseline.

**Acceptance before closing:** trial balance, GL, account statement, balance sheet, income statement, cash flow, AR/AP aging, inventory valuation, sales, purchases, and tax reports reconcile to source documents and the GL; correct opening/closing balances, signs, periods, currency, and rounding; exact source drill-down; read-only report behavior; filtered totals/exports; permission-gated, offline-capable Financial Analysis; ratios hidden when required source data is absent.

**2026-12-29 accounting audit:** `docs/ACCOUNTING_REMEDIATION_PRIORITY.md` records the prioritized source review. The Financial Analysis liabilities/equity ratio now derives both totals from the as-of Balance Sheet so unclosed current earnings are included. Installment creation now validates an active customer in the same company and rechecks financed-schedule count, sequencing, positive amounts, and total at the repository transaction boundary; a regression test was added but not run. Remaining confirmed installment gaps include source-document/outstanding-balance linkage, proof of down-payment settlement, and the absence of an Edit/Save workflow in the current UI/service. GL/subledger tie-outs and full statement-family acceptance remain open.

### #40 — Central WPF window, grid, and button consistency

No progress evidence was present in the issue comments at the time of this baseline.

**Acceptance before closing:** inventory of affected windows; shared fixes rather than duplicated per-window patches; owner/activation/z-order/centering/modal behavior; company/database/theme/language inheritance; true RTL/LTR; Excel-like editing and keyboard navigation; searchable Name-first-column lookup; clipboard and row semantics; usable column sizing; distinct but accessible invoice colors; consistent action ordering; report Preview/Print/Close and editable-grid New/Edit/Delete/Cancel/Close plus Preview/Print; reproducible checks across invoice, voucher, journal, lookup, report, and POS windows.

**2026-12-29 report-window rule:** `RptBase`, standalone `TaxReportWin`, and scheduled-report workspace `RptSchWin` opt into the shared `BaseWin.OpenMaximized` policy. Reports open maximized, but retain standard Minimize/Maximize/Restore/Close controls and border resizing after Restore; per-user/company normal bounds remain persisted. WPF manual verification remains outstanding.

**2026-12-29 ordinary-window rule:** first-open `BaseWin` windows retain their declared width, center horizontally over the main shell, and take their initial height from the bottom of the live `RibbonControl` to the top of `MainStatusBar`. Saved per-user/company geometry remains authoritative; startup/about windows that opt out of work-window behavior are unaffected. This replaces the former 50% first-open cap. WPF manual verification across DPI and multi-monitor layouts remains outstanding.

### #41 — Security, permissions, audit, and backup

No progress evidence was present in the issue comments at the time of this baseline.

**Acceptance before closing:** threat model with severity and mitigations; authentication/session/lockout/privilege review; service-boundary authorization tests (not UI-only); audit coverage for posting, reversal, recycle-bin/restore, export, permission changes, sessions, and backups; hardened import/export (validation, paths, formula injection, malformed/oversized files, data exposure); backup encryption/key custody/retention/failure reporting; verified restore; backward-compatible password hashes; no forced password reset or policy weakening without owner approval; residual risk register.

### #42 — Cross-module integration and commercial release gate

Recorded progress comment references commit `f7cce5d0861fa5a6de128b76f7bd30d7456f8917` and reports a 66/66 expected-vs-actual balance harness on one migrated SQLite database, including sales/purchases/returns, receipts/payments, POS offline, transfers, manufacturing, reversal, trial balance, inventory-to-GL tie-out, company isolation, idempotency, licensing trial, migration rerun, and year close.

The same comment explicitly records **FAIL — not sale-ready**: Windows CI test stage failed (52/1911 at that snapshot), live PostgreSQL/clean install/two-branch certificate proof outstanding, printer verification outstanding, and external commercial/security items including Authenticode, EULA/legal review, vendor key custody, server decisions, and pilot evidence.

**Acceptance before closing:** reproducible end-to-end scenarios with expected/actual stock, party, cash, tax, journal, and GL balances; Windows build and tests; SQLite/PostgreSQL parity; offline and company-switch tests; backup/restore; installer upgrade preserving company data; licensing and signing checks; print/PDF verification; security and support documentation; explicit pass/fail release decision with residual risks.

## Temporary-branch implementation log — 2026-12-26

Work is being performed on `work/quality-gate-37-42`, branched from `v3`.

### Proven code changes committed to the temporary branch

- **#37 deletion safety:** `SoftDeleteInstallmentAsync` now checks schedule history inside the same transaction and refuses to soft-delete a plan if any schedule row has a positive `paid_amount`. This prevents paid financial history from disappearing through the plan-delete path.
- **#37 regression coverage added:** `Installment_CannotSoftDeletePlanWithRecordedPayments` verifies that a partially paid plan remains present and retains its paid total when deletion is attempted.
- **#38 CI coverage correction:** the database-parity workflow now includes `v3` in its push and pull-request branch filters. Previously, that workflow did not run for `v3`.
- **#38 schema-parity blocker addressed in code:** the recorded PostgreSQL conversion preflight found `itm_grp_promo_rule.valid_from` and `valid_to` nullable on SQLite but NOT NULL on PostgreSQL. Added migration 175 for both providers: normalize legacy date-only/NULL bounds, rebuild SQLite with the NOT NULL/check contract, and enforce the same NOT NULL/check contract on PostgreSQL; appended both provider bundle segments and checksum entries. This remains pending a fresh migration/parity CI pass.
- **#38 targeted SQLite migration check:** executed migration 175 against a legacy SQLite table containing NULL bounds, date-only bounds, and full timestamps. All three rows were preserved, legacy values were normalized to explicit start/end times, both columns became NOT NULL, and both lookup indexes were recreated. This is a focused SQL check, not the final CI/provider-parity proof.
- **#38 migration smoke assertions extended:** clean-install CI now explicitly checks `valid_from` and `valid_to` are NOT NULL in both SQLite and PostgreSQL, in addition to checking promotion columns and indexes.
- **#37 test analyzer correction:** changed the new schedule-row assertion to xUnit's predicate overload after Windows CI identified analyzer rule xUnit2031. The earlier Windows CI run also showed the full solution build itself succeeded before this test analyzer error.
- **#40 read-only tax report actions:** added a shared `XptServ.PrintGrid` path and a Print action to `TaxReportWin`, alongside Preview and Close. The selected summary/register/withholding grid is printed with its active columns, company, period, and RTL direction.
- **#41 security CI coverage:** added the existing real-service permission/Inspector harness (`tools/Perm/PermHarness.csproj`) to Windows CI, with explicit build and execution steps. This exercises role/template/user grants, explicit deny precedence, DOC permission semantics, audit rows, and company scoping. It does not by itself prove the full security/backup gate.
- **#41 backup authorization regression:** extended that harness to invoke the real `BkpServ` with a minimal user and assert both backup creation and restore are denied without their respective permissions, with two denial audit events recorded. Full backup encryption/restore/cross-provider drills remain outstanding.

### Existing implementation evidence reviewed on the temporary branch

- **#39 reports:** `RptQuery.TrialBalanceAsync` and `BalanceSheetAsync` use company-scoped posted journal lines with statuses 1/2 and base amounts; the trial balance includes opening/period/closing movements, and the balance sheet includes current earnings. `TaxReportingSvc` joins tax snapshots to posted journals and tax-account lines, with reversal signs. The existing `tools/FinT` headless harness exercises the journal/report/tax reconciliation and is already included in Windows CI. The previous Windows CI run failed during test compilation before this harness ran, so this implementation is not yet release-proven.
- **#40 reports:** `RptBase` already provides the shared read-only report action path; the standalone tax report was the identified exception missing Print and has now been brought onto the shared grid-print path.
- **#39 period validation:** both standard and classified trial-balance query services now reject an inverted date range, with matching headless finance-harness regression checks.

### Explicitly not yet proven / still blocking

- The existing `CollectInstallmentAsync` path still updates the schedule and writes a standalone `party_ledger` entry. It has **not** yet been replaced by the required voucher-first lifecycle. The required design must attach the schedule row to a receipt/payment/journal draft, update the schedule only in the successful posting transaction, and release/reverse the allocation in the corresponding reversal transaction. Do not close #37 until this is implemented and tested.
- Current installment UI/model paths do not yet establish complete coverage for customers, suppliers, employee advances, and general-ledger accounts.
- No Windows build, full automated test run, live PostgreSQL collection/reversal, or WPF manual acceptance has been executed for this temporary branch. No green CI result is claimed.

## Integrated execution order

1. Freeze the current v3 baseline and inventory existing tests, migrations, CI failures, and issue-linked commits. Do not merge branches based only on commit counts.
2. Resolve shared schema contracts for #37/#38 before changing persisted fields or migrations.
3. Complete accounting lifecycle (#37), then provider parity and upgrade/restore proof (#38).
4. Reconcile reports to the now-verified posting model (#39).
5. Apply central UI fixes and verify representative windows (#40).
6. Complete security, authorization, audit, and backup/restore proof (#41).
7. Run cross-module scenarios and the full commercial gate (#42).
8. Only then run the final full solution build, all automated tests, database parity suite, WPF smoke matrix, and release packaging checks.

## Evidence record template

For every acceptance item, record:
- **Status:** Not started / In progress / Blocked / Proven.
- **Scope:** exact module, file, migration, and provider.
- **Command/environment:** exact reproducible command and OS/runtime/database version.
- **Expected / actual:** explicit values, including monetary and stock balances where applicable.
- **Evidence:** CI run, log, test name, screenshot/video, or restore verification.
- **Residual risk / owner:** what remains and who must supply the missing proof.

**Current overall release verdict: FAIL / NOT YET VERIFIED.** This is intentional fail-closed reporting, not a claim that the six workstreams contain no implementation.

## Direct v3 branch audit — first implementation pass

Branch under work: `work/quality-gate-37-42` (created from `v3`; all writes in this pass are isolated here).

### #37 — confirmed source-level gaps

The current v3 source was inspected directly (not inferred from the older `reduce-latest` progress comment):

- `src/Infra/DefRp.cs` currently implements `CollectInstallmentAsync` by updating `installment_schedule` and writing an `INS` row directly to `party_ledger`. It does **not** create a GL journal or durable collection-to-journal link. This also conflicts with the later owner-approved workflow: creating a plan/schedule must not post accounting; a due schedule row must open the appropriate receipt/payment/journal document, and only that document's posting may create the accounting effect.
- The current collection path resolves party kind `C` only. `app/Views/CshWin.cs` supports receipt/customer and payment/supplier links through `voucher_party_links`, but the posting validation accepts only customer receipts and supplier payments. Employee-advance and general-ledger-account schedule directions are not implemented in this v3 path.
- `src/App/SvcApp/DefSv.cs` exposes a direct `CollectInstallmentAsync` operation; `app/Views/InsW.cs` exposes a Collect button and calls it directly. This is the wrong user workflow and must be replaced by schedule-row drill-through to a voucher/journal editor.
- The checked v3 tree contains migration 174 for plan currency, but not the migration-214 idempotent collection schema described by the older branch comment. The older commit is therefore not evidence that v3 already has those changes.
- The inspected v3 installment window has no verified due-today/tomorrow notification integration. Notification behavior still needs to be implemented and tested against company language, timezone, settings, and permissions.

### First defensive code change in this branch

- `src/Infra/DefRp.cs`: soft deletion now runs transactionally and refuses to hide an installment plan once any schedule row has a recorded payment. This protects accounting history from being removed before the linked accounting document is reversed.
- `tests/Kern.Tests/DefSvT.cs`: added `Installment_CannotSoftDeletePlanWithRecordedPayments` to verify the guard and confirm the plan and paid amount remain visible.
- This is a targeted integrity safeguard only. It does **not** close #37 and does not resolve the direct-collection workflow gap above.

### Validation status for this pass

- Source edits were committed to the temporary branch.
- Automated tests and the full solution build have **not** been executed in this environment; the new test is therefore pending execution.
- No issue has been closed and no changes have been merged to `v3`.


## Owner scope clarification and latest CI record — 2026-12-26

### Installment workflow scope

The owner clarified that the installment plans in this workflow represent **customer receivables only**. Selecting a due installment opens a **receipt voucher only**. Do not introduce payment vouchers or general journals into this installment UI route. The receipt draft must carry the resolved customer identity independently from its receivables GL account; the customer party code must never be interpreted as an account code. Broader party/direction cases in the original issue description are not part of this owner-approved installment workflow unless the owner explicitly changes the scope.

The current candidate prefill correction resolves the customer in the active company, resolves the configured customer settlement account (or receivables control account) through the same provider-neutral rule used during journal posting, and pre-populates the receipt's party code/kind and counterpart account. The receipt still must not update the installment's paid amount merely by opening or saving a draft. The remaining lifecycle gate is a durable schedule-to-voucher link and an atomic schedule update on successful voucher posting, with the corresponding reversal, duplicate/concurrency protection, partial-collection, period-lock, and provider tests.

### Latest evidence

- Target v3 Windows CI run 51932947591, attempt 2: screen-fit/RTL audits, root build, dotnet run smoke, full solution/test-project build, SecEng staging, finance harness, period-close harness, information-window harness, performance harness, license issuer/device identity builds and checks, native SecEng rejection, and focused regression tests have passed. The full Kern.Tests run is still in progress; no full-suite pass is claimed.
- Candidate commit 6a7feec0: SQLite and PostgreSQL migration smoke jobs passed; SQLite and PostgreSQL database-parity jobs passed. Migration files are unchanged in later candidate commits.
- Candidate commit 6a7feec0 Windows CI found CA1512 analyzer errors in the installment receipt/account-resolver argument guards. These were corrected with the prescribed .NET guard helpers in candidate commit e487c060b621f48470818b43968bcb0f9a4b4c7e. Fresh Windows CI, migration smoke, and database parity runs for that commit are queued/in progress.
- Draft review remains PR #43 from work/quality-gate-37-42 to v3. It is not merged. The branch remains substantially divergent from v3 and requires a complete review; no issue is closed by these results.

**Release verdict remains FAIL / NOT YET VERIFIED** until the outstanding issue acceptance gates and the full test/release evidence are complete.

## Current branch audit update — 2026-12-29

The following are focused code-review updates on `work/quality-gate-37-42`; they do not close any issue or replace the acceptance evidence above.

- **#39 Financial Intelligence refresh consistency:** `FinIntWin.RefreshAsync` previously assigned each chart data collection immediately after its individual query completed. If a later query failed, the visible dashboard could combine datasets from different refresh attempts/period contexts. Commit `8d6dfa030c0c81dd7d26eef6e6c8459bf56a6b99` now stages all five report results locally and publishes them only after all queries succeed. On failure, all chart inputs are cleared and redrawn as empty rather than presenting stale or mixed financial values. This is a static code change only; no build or runtime test is claimed.
- **#40 Tax report print action:** the current candidate already contains Preview and Print actions in `TaxReportWin`, routed through the shared `XptServ.PreviewGrid` and `XptServ.PrintGrid` services for the selected summary/register/withholding tab. The earlier missing-Print note is therefore historical for this candidate and should not be treated as a current code gap. Real-printer output and WPF manual verification remain outstanding.
- **Financial Intelligence inventory source:** commit `1adcadaced408e9def8c7deb89eb991bf10ddbee` connects the Inventory source button to `Reports.StockBalances`. HR and Manufacturing source buttons remain deliberately unavailable until a suitable authorized, source-backed report route is established; do not enable them with placeholder actions.
- **Branch state:** the current working ref remains `work/quality-gate-37-42`. No merge or push to `v3` was performed.

The dashboard change follows the project benchmark direction documented in `SHOUTECH_INTELLIGENCE_CENTER_GAP_ANALYSIS_AND_ROADMAP.md`: shared filters, consistent chart snapshots, and actionable source navigation. The comparison remains a design benchmark, not evidence that the same internal refresh implementation exists in Microsoft Dynamics 365, Al-Ameen 10, Phenix 10, ERPNext, or Odoo.


### 2026-12-29 installment source decision and reconciliation blocker

The owner approved installment plans for either (a) a posted sales invoice or (b) a separately approved customer receivable. The invoice footer must provide an **Installments** button beside Total paid; it opens the shared installment window prefilled with invoice identity, customer, date, currency, total, paid, and open balance. Only the open balance is scheduled. Separately approved receivables must be selected from a real posted customer-debit source, never represented by free text alone.

A further P0 source audit found that the current installment receipt synchronization updates the installment schedule but does not insert the corresponding `payment_allocations` row against a linked sales invoice. Since the reconciliation open-document query subtracts `payment_allocations`, an installment receipt can leave the source invoice appearing open and expose it to duplicate collection. Acceptance now explicitly requires atomic source-invoice allocation on receipt posting, hiding the same receipt from unallocated payments, and releasing/reversing the allocation with the corresponding opposite voucher/reversal while preserving the original receipt. A second active plan must not claim the same invoice balance.

This is a newly documented blocker, not a completed code fix. No build or tests are claimed.


### 2026-12-29 field-density audit (#40)

The owner requested 2px vertical spacing between adjacent top-form fields and
compact lower editor/totals fields to preserve more height for the working
grid. The central BaseWin spacing pass was corrected to retain 2px between
independent fields in vertical stacks and multi-row grids while keeping
horizontal lookup composites tight. Invoice lookup buttons now align with
the 22px field height. POS touch sizing and major section spacing remain
unchanged. Details: `docs/FIELD_DENSITY_AUDIT.md`.

This is a source-level correction only. Build/tests and Windows visual proof
in Arabic RTL and English LTR remain pending; #40 stays open.


### Field-density follow-up: section boundary preservation

The compact-field pass no longer normalizes margins on every child of any panel that happens to contain a field. That behavior could erase intentional vertical margins around whole header, grid, and footer containers. The broad panel pass has been removed; only individual field controls receive the 2px vertical row gap, while horizontal composites remain tight and container spacing is preserved. Details are in `docs/FIELD_DENSITY_AUDIT.md`. Build/tests and visual verification remain outstanding.


The shared `F2Ui` form builder was also corrected: label/control row margins now use 2px (previously 1px), and its compact-height helper references the central 22px `FieldHeight` token rather than hardcoding 26px. This brings F2 operational forms into the same density rule.


The shared F2 document header container now uses 2px vertical padding (down from 4px) while preserving its 3px separation from the grid. This trims unused header height without removing the section boundary.


The window-density coverage pass confirmed that the inspected XAML-backed windows and the warehouse stock-count/material-merge dialogs inherit `BaseWin`; embedded UserControls are hosted inside those windows and participate in its visual-tree normalization. The data-exchange approval modal was the input-bearing exception and now explicitly uses the shared field-height token and compact spacing. Desktop RTL/LTR/DPI visual proof remains open.

