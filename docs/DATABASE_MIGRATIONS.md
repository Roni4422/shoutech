# Database Migrations

ShouTech supports SQLite and PostgreSQL. A company selects exactly one provider; migrations for the other provider are never executed against that company database.

## Canonical layout

- SQLite bundles: `dba/mig/sqlite/`
- PostgreSQL bundles: `dba/mig/postgresql/`
- Each provider has the same ten functional bundle names: `sys`, `card`, `inv`, `acc`, `vch`, `pur`, `sal_crm`, `mfg`, `hr`, and `pos_tax`.
- The repository therefore contains twenty active SQL files in total. Provider SQL remains separate because SQLite and PostgreSQL have different dialects and capabilities.

A bundle is a compact container, not one indivisible migration. Every embedded migration starts with a `-- @shoutech-migration` marker carrying its original SQL filename (the immutable migration ID), legacy checksum variants, and a checksum of the SQL segment. The reader extracts and applies each segment separately in case-insensitive ID order. Duplicate IDs are rejected before a database is opened.

## Checksums and existing databases

- Applied migrations are recorded individually in `schema_migrations`; each migration runs in its own transaction.
- Checksum validation accepts the historical Windows CRLF checksum, Linux LF checksum, and exact original-byte checksum. This preserves compatibility with databases that were migrated from either operating system before bundling.
- A marker may also carry historical variant checksums (between the raw checksum and the segment content checksum). A database that applied an earlier shipped variant of a migration records that variant's checksum; accepting it keeps such databases startable without editing the segment. Migration `140_migration_variant_convergence.sql` brings the schema of those older databases to the canonical shape.
- `dba/mig/checksums.json` pins every migration's segment content checksum and accepted checksum set. `python3 tools/migcheck.py` fails when a segment or marker changes without a deliberate manifest regeneration (`--write`), which is only for appending a new migration or adding a historical variant checksum.
- New migrations are append-only. Never edit an already-applied migration or rewrite a bundle by hand.
- Existing databases without migration history are not modified automatically. Take a backup, inspect the schema and migration list, then use `--baseline-existing` only when the existing schema is verified to match the baseline.

## Add a migration

Create the provider-specific SQL source outside the active bundle directory, then append it to the appropriate functional bundle:

```powershell
python tools/bundle_migrations.py append --provider sqlite --bundle inv --id 120_inventory_rule.sql --source .\new-migrations\120_inventory_rule.sqlite.sql
python tools/bundle_migrations.py append --provider postgresql --bundle inv --id 120_inventory_rule.sql --source .\new-migrations\120_inventory_rule.postgresql.sql
python tools/bundle_migrations.py verify
```

The append source is a scratch file: do not keep a copy in the repository. Until 2026-12-25 `dba/mig/source/` held 90 such copies, byte-identical to the shipped bundle segments; they were deleted as duplicates and the bundle segment is the canonical, checksum-pinned SQL (tests read segments through `MigrationBundleReader`).

One deliberate exception to sequential numbering: `198z_item_legacy_price_archive.sql` sorts after 198 and before 199 so that, on a database that has not yet applied the 199/200/203 price-type deletions, it first archives every non-empty deleted value (item columns, `units_json` keys, deleted `item_price_list` rows, remapped party price tiers) into `legacy_price_archive`. Its inserts are column-guarded, so partially upgraded databases archive whatever still exists; values already dropped by an earlier 199/200/203 run cannot be recovered.

Choose the bundle by business domain. Use the same migration ID for the equivalent SQLite and PostgreSQL change. Keep provider-specific SQL in the respective source files.

## Run migrations

```powershell
dotnet run --project tools/SqlMigrator -- --provider sqlite --connection "Data Source=./shoutech_erp.sqlite3" --dry-run
dotnet run --project tools/SqlMigrator -- --provider sqlite --connection "Data Source=./shoutech_erp.sqlite3"
dotnet run --project tools/SqlMigrator -- --provider postgresql --connection "Host=localhost;Database=shoutech;Username=...;Password=..." --dry-run
```

Connection strings can be passed through `SHOUTECH_CONNECTION_STRING` or `SHOUTECH_DB_CONNECTION`; select the provider with `SHOUTECH_DB_PROVIDER`.

The desktop startup migrator and administrative `SqlMigrator` use the same bundle reader and migration identity/checksum rules. CI (`.github/workflows/db-parity.yml`, PostgreSQL 17 matching the bundled 17.12 major) verifies the twenty bundles and runs fresh-database plus repeat-run smoke tests for both providers, a pre-199 upgrade rehearsal on both providers, checksum-tamper refusal (nothing applied), a failed-migration rollback with retry, the SQLite to PostgreSQL conversion copy, and native PostgreSQL `pg_dump`/`pg_restore` of both the converted and the upgraded database into new databases whose migration ledger, archived values and journal totals are asserted and on which the migrator then applies nothing. The application STEI backup package restore into PostgreSQL is not covered by that Linux CI proof: its restore drill currently targets a throwaway SQLite database and the package tests run on Windows, so a live Windows drill against the bundled PostgreSQL 17.12 remains owed before sale.

## Background outbox

The migration-managed `outbound_messages` table is available on both providers. The Windows service reads `SHOUTECH_DB_CONNECTION` (or `SHOUTECH_CONNECTION_STRING`) and `SHOUTECH_DB_PROVIDER` (`SQLite` by default or `PostgreSQL`). Only HTTP/HTTPS webhook dispatch is implemented; email/SMS require explicit connectors. Queue rows should be inserted by application code through a parameterized outbox API and should not be edited manually in production.

## Per-company provider isolation

The provider is selected independently for each company record. Different companies on the same desktop installation may use different providers; branch-local SQLite databases are also permitted where the approved offline/synchronization topology is used.

- Company creation must receive a dedicated target for the selected provider. SQLite requires its own file path; PostgreSQL requires its own server/database/user settings. Creation never borrows the active company's connection, Default connection, or process environment connection as a fallback.
- Unknown provider names fail closed. They must never silently normalize to SQLite.
- A company is not registered in the local company index unless its selected database was successfully initialized and its company data was saved. A local-only ghost company is not a successful creation.
- On opening or switching companies, the selected record determines the provider and connection before migrations or company services are initialized. The complete company service scope is rebound to that immutable provider/connection pair.
- Only the selected provider's migration chain, connection factory, backup/restore path, and database maintenance routines may run for that company. A failed connection must stop the operation; there is no cross-provider fallback.
- Restore validation must identify the backup's source provider and company code and match both to the active company before any destructive work. A SQLite backup cannot be restored directly into PostgreSQL (or vice versa); use StDbConv for a provider migration.
- Selecting SQLite removes PostgreSQL from that company's runtime scope; it must not stop a machine-level PostgreSQL service because another company or background worker may still depend on it. Server lifecycle is shared-resource management and may stop a bundled server only after proving that no company, worker, or synchronization process is using it.
- SQLite's native library and the PostgreSQL client provider may both be present in the application package to support different companies. The bundled PostgreSQL server binaries may also be shipped, but their cluster is provisioned and the server is started only when a company explicitly selects the bundled PostgreSQL deployment; external PostgreSQL deployments do not install a local server.
- A provider change is a data migration, not an edit to a setting. It must go through StDbConv, pass reconciliation, and require explicit cutover approval. Existing source data remains preserved for rollback.

This is an application-level isolation boundary. It does not prohibit a separate branch device from using SQLite while its head office uses PostgreSQL; that topology is governed by the authenticated synchronization contract in docs/BRANCH_COST_NET.md.

## SQLite ↔ PostgreSQL company conversion

Provider support and schema migrations do **not** by themselves provide a safe provider-conversion workflow. The current `SqlMigrator` applies schema migrations to one selected provider; it does not copy a live company's records between providers.

The existing STEI encrypted data-exchange package is also **not** a full database-conversion mechanism. It is designed for company-data import/export and intentionally excludes installation/security identity tables (`companies`, `users`, `roles`, permission bindings), migration bookkeeping (`schema_migrations`), and `journal_audit_events`. Those exclusions are appropriate for ordinary company-data exchange but are unacceptable for a complete provider move where company identity, users, access assignments, and audit history must be preserved.

Until a dedicated conversion tool passes the gates below, operators must not change `SHOUTECH_DB_PROVIDER` or the active `Default` connection string to point at an empty database and assume that the company has been migrated.

### Read-only conversion preflight command

The standalone `StDbConv` tool exposes the first conversion stage. It validates each database against its own provider-specific migration bundle and checks basic database integrity; it performs no writes and copies no rows.

```powershell
dotnet run --project tools/StDbConv/StDbConv.csproj -- --check `
  --src-provider sqlite --src "Data Source=C:\Company\shoutech.db" `
  --dst-provider postgresql --dst "Host=dbhost;Database=shoutech;Username=...;Password=..."
```

Exit code `0` means the read-only preflight passed; `4` means blockers were found; `2` means invalid arguments or an inspection error. A pass is not a transfer-ready or cutover approval. The read-only stage compares table and column presence, normalized type families, nullability, and primary-key membership; index, trigger, check-constraint and default-expression parity remain open; sequences are reset by the copy stage below. Company-scope checks, row digests, and full accounting/inventory reconciliation are also required later stages.

### Required conversion workflow

1. **Preflight, read-only:** identify the source provider and company; verify source migration history/checksums, supported schema version, database integrity, company scope, available disk/connection capacity, and target PostgreSQL connectivity. Refuse unknown or partially migrated schemas.
2. **Consistent source snapshot:** stop all application writers and background workers for that company. Create and validate a provider-native backup. Do not copy an active SQLite file using ordinary file copy while writes are occurring.
3. **Prepare target:** create a dedicated empty PostgreSQL database, apply the complete PostgreSQL migration chain, and verify its migration IDs/checksums. Never copy the source `schema_migrations` table over the target's provider-specific history.
4. **Transfer complete company state:** copy every approved application table, including company identity, users, roles, permission assignments, journal audit events, branch/cost-center dimensions, document rows, attachments metadata, and operational state. Preserve primary keys, foreign-key relationships, soft-delete flags, timestamps, posted/reversed states, and all document numbers. Explicitly map SQLite storage types to PostgreSQL types (notably UUID, boolean, date/time, decimal, and binary values). Do not rely on matching column names alone.
5. **Restore identity generators:** reset PostgreSQL identity/sequence generators above the maximum imported key. Preserve application-managed identifiers and document numbering counters exactly.
6. **Verify before cutover:** compare table and row counts, primary/foreign-key integrity, nullability/uniqueness constraints, selected deterministic row digests, and business control totals. At minimum reconcile trial balance by account and period, stock quantity/value by company/warehouse/item, open customer/supplier balances, cash/bank balances, and document counts/number ranges. A mismatch blocks cutover.
7. **Cut over once:** write the new provider and connection details to the company's protected configuration only after verification succeeds. The old SQLite database becomes read-only and is retained as a dated rollback artifact. The application must open exactly one authoritative provider.
8. **Post-cutover observation:** run read-only reconciliation and application smoke checks before allowing normal posting. A rollback after new PostgreSQL writes have begun is not a simple connection-string reversal; it requires a controlled reverse transfer or recovery plan.

### Conversion acceptance gates

- A dry-run report lists source/target providers, company identity, schema versions, every included/excluded table with a reason, estimated rows, and compatibility errors.
- A failed transfer leaves the source unchanged and the target disposable/restartable; retries must not duplicate rows.
- A successful transfer preserves company/security identity and audit history, not merely operational master and transaction rows.
- Both provider migration chains are applied and validated independently; provider-specific migration history is never cross-copied.
- Tests cover SQLite → PostgreSQL and PostgreSQL → SQLite, empty and populated databases, large tables, interrupted transfers, duplicate retry, type conversion, identity/sequence reset, foreign-key violations, and financial/inventory reconciliation.
- Production cutover requires a tested backup restore, an explicit maintenance window, and an operator confirmation.

**Implementation status:** the standalone `StDbConv` project provides the read-only preflight (`--check`) and, since issue 38, an atomic SQLite to PostgreSQL copy stage (`--copy`). The copy re-runs the preflight, then in one PostgreSQL transaction empties the target business tables (keeping the target's own migration ledger), inserts every source row with explicit per-column value conversion (boolean, UUID, date/time, decimal, JSON, binary), verifies per-table row counts, foreign-key orphans and journal debit/credit control totals, and resets identity sequences. Any invalid or lossy value rolls the whole copy back, so a retry never duplicates rows. It requires a PostgreSQL role allowed to set `session_replication_role`. CI seeds a migrated SQLite source, copies it into a separate migrated PostgreSQL database, and asserts counts and journal totals there; CI also rehearses upgrades from the pre-199 schema (SqlMigrator `--up-to 197_nonstock_item_guard.sql`) on both providers. Still not implemented or certified: PostgreSQL to SQLite reverse conversion, resumable/interrupted transfer, deterministic row digests, full trial-balance/stock/open-balance reconciliation beyond journal totals, company-scope selection inside a multi-company file, and the cutover wizard. Do not advertise one-click provider conversion until all acceptance gates above pass.

## Issue 38 acceptance ledger (2026-12-25, migration 213)

Benchmark pattern followed: Microsoft Dynamics/SQL Server (immutable applied
migrations, checksum refusal, per-migration transaction, backup before
upgrade), ERPNext/Odoo (forward-only patches, idempotent rerun, fresh and
upgrade paths both tested), Al-Ameen-class local ERPs (offline SQLite company
file, restore validated before destructive work). ShouTech keeps its own
bundle/checksum design; no benchmark schema or text is copied.

Verified at dev head with migration `213_messaging.sql` on both providers
(SQLite 209 migrations, PostgreSQL 212; early IDs are provider-specific by
design, IDs match from the shared chain onward):

- `bundle_migrations.py verify` and checksum manifest audit: 421 migrations OK.
- Fresh SQLite: full chain applies to 213; rerun is a no-op (all SKIP);
  integrity_check ok, 0 FK violations, 284 tables / 673 indexes / 12 triggers.
- Upgrade: populated pre-213 SQLite copy (208 migrations, queued outbound
  message sentinel) applies only 213; sentinel row, FK integrity preserved.
- Checksum tamper on an applied migration: migrator refuses, exit 3.
- SQLite backup/restore: online backup copy restores with integrity ok,
  209 migrations, 0 FK violations.
- PostgreSQL fresh chain, conversion preflight and provider tests run in the
  Database Parity Check CI (PostgreSQL 15 service); a cancelled leg is not a
  pass and must be rerun.

Named gaps, not proven here: PostgreSQL backup/restore drill on a real
company database, full SQLite-to-PostgreSQL data conversion cutover (only
read-only preflight plus earlier single-transaction proof), index/trigger/
check/default/sequence parity in preflight, and clean-Windows install,
upgrade and restore on Man's machine (ground truth).

## Issue 38 closure pass (2026-12-31, migration 222)

Research/comparison before this pass: PostgreSQL system catalogs
(`pg_index`/`pg_trigger`/`pg_constraint`/`pg_attrdef`, postgresql.org
catalogs overview) and SQLite introspection (`sqlite_master`,
`PRAGMA index_list/index_info/table_info`, sqlite.org pragma docs) are
the authoritative schema sources on each engine; mature migration
tools (Flyway/EF Core pattern already followed here) treat applied
migrations as immutable and refuse checksum drift. ShouTech keeps its
own bundle/checksum design; no benchmark schema or text is copied.

Found and fixed internally:

- `tools/migcheck.py` failed on the development head: migration 222's
  accepted-checksum arrays in `dba/mig/checksums.json` were unsorted,
  so the pinned-manifest gate false-failed both providers. The
  manifest entries are now sorted (ordering only, no checksum value
  changed) and the gate compares accepted checksums as a set so
  ordering can never false-fail again. Gate now: 439 migrations OK.
- `tools/paritycheck.py` now gates index and trigger parity, not only
  tables/FK-index/top-number: live SQLite indexes (477 named) versus
  PostgreSQL-declared indexes surviving later `DROP INDEX`/`DROP
  TABLE` (customers/suppliers/accounts party unification, journal
  number scope, PRQ multi-link), and triggers with the three
  documented PG-one-trigger/SQLite-pair groupings. Gate passes.
- `DbConv.InspectAsync` preflight now compares structural
  index/trigger/check/default parity on live connections (warnings
  with counts and examples), closing the named "not compared" gap;
  guard test `PgSqlT.ConversionPreflight_ComparesStructuralParity`.

Still owed, not proven here: live PostgreSQL run of the new preflight
queries (CI Database Parity leg / Man's bundled 17.12), PostgreSQL
backup/restore drill on a real company database, STEI package restore
into PostgreSQL, reverse PostgreSQL-to-SQLite conversion, row digests
and full trial-balance/stock/open-balance reconciliation, the
workflow-file update (`.github/workflows/db-parity.yml` still triggers
on deleted `main` and runs postgres:15, not bundled 17.12; push token
lacks workflow scope), legacy PostgreSQL-only tables keep/drop owner
decision (19 tables listed by paritycheck), and clean-Windows
install/upgrade/restore on Man's machine.
