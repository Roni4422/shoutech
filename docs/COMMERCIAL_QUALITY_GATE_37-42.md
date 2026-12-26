# Commercial Quality Gate — Issues #37–#42

**Target branch:** `v3`  
**Purpose:** One evidence-led release gate for the six integrated workstreams. This document is a tracking and acceptance contract, not a declaration that the product is ready.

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

**Acceptance before closing:** all party types and GL schedules; partial payments and residual balances; dated FX and missing-rate fail-closed; balanced journals; durable collection-to-journal linkage; duplicate and concurrent attempts; reversal; locked periods; company isolation; due-today/tomorrow notifications with company language/timezone/permissions; SQLite and PostgreSQL execution; Windows WPF workflow evidence.

### #38 — Database migrations and SQLite/PostgreSQL parity

Recorded progress comment references migration 213 and reports:
- SQLite/PostgreSQL migration registry and bundle/checksum verification.
- Fresh SQLite migration chain, idempotent rerun, integrity and foreign-key checks.
- Populated pre-migration upgrade with sentinel preservation.
- Checksum tamper rejection and SQLite backup/restore.
- Database-parity CI passing for both providers at the referenced commit.

**Gaps explicitly recorded:** PostgreSQL backup/restore on a real company database; full SQLite-to-PostgreSQL conversion cutover; preflight parity for indexes, triggers, checks, defaults, and sequences; clean Windows install/upgrade/restore.

**Acceptance before closing:** fresh install and supported upgrade on both providers; same logical schema and behavior; checksum/tamper protection; idempotency; FK/index/trigger/default/sequence parity; transaction and decimal/date/boolean semantics; backup and restore for both providers; conversion preflight and cutover rehearsal; company data isolation; no customer-data mutation during tests.

### #39 — Reports and financial statements

No progress evidence was present in the issue comments at the time of this baseline.

**Acceptance before closing:** trial balance, GL, account statement, balance sheet, income statement, cash flow, AR/AP aging, inventory valuation, sales, purchases, and tax reports reconcile to source documents and the GL; correct opening/closing balances, signs, periods, currency, and rounding; exact source drill-down; read-only report behavior; filtered totals/exports; permission-gated, offline-capable Financial Analysis; ratios hidden when required source data is absent.

### #40 — Central WPF window, grid, and button consistency

No progress evidence was present in the issue comments at the time of this baseline.

**Acceptance before closing:** inventory of affected windows; shared fixes rather than duplicated per-window patches; owner/activation/z-order/centering/modal behavior; company/database/theme/language inheritance; true RTL/LTR; Excel-like editing and keyboard navigation; searchable Name-first-column lookup; clipboard and row semantics; usable column sizing; distinct but accessible invoice colors; consistent action ordering; report Preview/Print/Close and editable-grid New/Edit/Delete/Cancel/Close plus Preview/Print; reproducible checks across invoice, voucher, journal, lookup, report, and POS windows.

### #41 — Security, permissions, audit, and backup

No progress evidence was present in the issue comments at the time of this baseline.

**Acceptance before closing:** threat model with severity and mitigations; authentication/session/lockout/privilege review; service-boundary authorization tests (not UI-only); audit coverage for posting, reversal, recycle-bin/restore, export, permission changes, sessions, and backups; hardened import/export (validation, paths, formula injection, malformed/oversized files, data exposure); backup encryption/key custody/retention/failure reporting; verified restore; backward-compatible password hashes; no forced password reset or policy weakening without owner approval; residual risk register.

### #42 — Cross-module integration and commercial release gate

Recorded progress comment references commit `f7cce5d0861fa5a6de128b76f7bd30d7456f8917` and reports a 66/66 expected-vs-actual balance harness on one migrated SQLite database, including sales/purchases/returns, receipts/payments, POS offline, transfers, manufacturing, reversal, trial balance, inventory-to-GL tie-out, company isolation, idempotency, licensing trial, migration rerun, and year close.

The same comment explicitly records **FAIL — not sale-ready**: Windows CI test stage failed (52/1911 at that snapshot), live PostgreSQL/clean install/two-branch certificate proof outstanding, printer verification outstanding, and external commercial/security items including Authenticode, EULA/legal review, vendor key custody, server decisions, and pilot evidence.

**Acceptance before closing:** reproducible end-to-end scenarios with expected/actual stock, party, cash, tax, journal, and GL balances; Windows build and tests; SQLite/PostgreSQL parity; offline and company-switch tests; backup/restore; installer upgrade preserving company data; licensing and signing checks; print/PDF verification; security and support documentation; explicit pass/fail release decision with residual risks.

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
