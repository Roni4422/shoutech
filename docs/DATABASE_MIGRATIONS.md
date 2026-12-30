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
- `dba/mig/checksums.json` pins every migration's segment content checksum and accepted checksum set. `python3 tools/audit_migration_checksums.py` fails when a segment or marker changes without a deliberate manifest regeneration (`--write`), which is only for appending a new migration or adding a historical variant checksum.
- New migrations are append-only. Never edit an already-applied migration or rewrite a bundle by hand.
- Migration `160_material_class_names.sql` is the canonical inventory-name transition: material tables use `cls*`, material groups use `itm_grp*`, and category records use `cls_cat`. Application SQL, reporting, posting, recycle-bin paths and test fixtures must use the post-migration names. In PostgreSQL, existing unique indexes referenced by foreign keys are renamed rather than dropped.
- Migration `161_inventory_schema_compatibility.sql` is a temporary compatibility bridge for older application SQL. Migration `162_inventory_compact_schema.sql` completes the cutover by restoring the compact `cls*`, `itm_grp*`, and `cls_cat` schema after that bridge. The final application schema is compact; the bridge must not be treated as the final schema.
- Migration `164_chart_account_roles.sql` adds the canonical `chart_of_accounts.account_role` and `system_role` columns on both providers. These columns are required by the operational posting-account resolver and the COA template seeder; existing accounts receive empty/null defaults so legacy account-code fallback remains safe. CI verifies both columns on fresh SQLite and PostgreSQL databases and re-runs migrations to prove idempotence.
- Existing databases without migration history are not modified automatically. Take a backup, inspect the schema and migration list, then use `--baseline-existing` only when the existing schema is verified to match the baseline.

## Add a migration

Create the provider-specific SQL source outside the active bundle directory, then append it to the appropriate functional bundle:

```powershell
python tools/bundle_migrations.py append --provider sqlite --bundle inv --id 120_inventory_rule.sql --source .\new-migrations\120_inventory_rule.sqlite.sql
python tools/bundle_migrations.py append --provider postgresql --bundle inv --id 120_inventory_rule.sql --source .\new-migrations\120_inventory_rule.postgresql.sql
python tools/bundle_migrations.py verify
```

Choose the bundle by business domain. Use the same migration ID for the equivalent SQLite and PostgreSQL change. Keep provider-specific SQL in the respective source files.

## Run migrations

```powershell
dotnet run --project tools/SqlMigrator -- --provider sqlite --connection "Data Source=./shoutech_erp.sqlite3" --dry-run
dotnet run --project tools/SqlMigrator -- --provider sqlite --connection "Data Source=./shoutech_erp.sqlite3"
dotnet run --project tools/SqlMigrator -- --provider postgresql --connection "Host=localhost;Database=shoutech;Username=...;Password=..." --dry-run
```

Connection strings can be passed through `SHOUTECH_CONNECTION_STRING` or `SHOUTECH_DB_CONNECTION`; select the provider with `SHOUTECH_DB_PROVIDER`.

The desktop startup migrator and administrative `SqlMigrator` use the same bundle reader and migration identity/checksum rules. CI verifies the twenty bundles and runs fresh-database plus repeat-run smoke tests for both providers. For SQLite, both migration runners must enable foreign-key enforcement at connection open (the administrative runner sets `ForeignKeys=true` in its connection string and verifies `PRAGMA foreign_keys=1` immediately after opening); a `PRAGMA foreign_keys=ON` statement inside a migration transaction is too late because SQLite treats it as a no-op there.

## Background outbox

The migration-managed `outbound_messages` table is available on both providers. The Windows service reads `SHOUTECH_DB_CONNECTION` (or `SHOUTECH_CONNECTION_STRING`) and `SHOUTECH_DB_PROVIDER` (`SQLite` by default or `PostgreSQL`). Only HTTP/HTTPS webhook dispatch is implemented; email/SMS require explicit connectors. Queue rows should be inserted by application code through a parameterized outbox API and should not be edited manually in production.

## CI provider-version alignment

The database parity workflow and migration smoke workflow must exercise the same supported PostgreSQL major version. The parity workflow now uses PostgreSQL 16, matching the migration smoke service, and waits on `pg_isready` with a bounded retry loop rather than assuming a fixed startup delay. This avoids a false pass/fail split caused by validating migrations against different server majors and makes service startup failure explicit in the job log.

The EF Core provider matrix is not a direct fit for this application because its persistence layer uses `Microsoft.Data.Sqlite` and `Npgsql` directly rather than EF Core. The applicable Microsoft guidance is still relevant at the provider-contract level: pin compatible client/provider versions and test the exact database engine versions used in production. SQLite-specific limitations (including no cross-host WAL) must not be hidden by a generic SQL abstraction. See the upstream provider compatibility and SQLite WAL documentation.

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

## Full database backup versus STEI data exchange

The operator-facing `.stb` package is an encrypted and signed STEI company-data interchange package, not a complete provider-native disaster-recovery backup. It deliberately excludes installation/security identity and migration/audit engine tables. The exact findings and acceptance plan are in `docs/DATABASE_BACKUP_RESTORE_AUDIT.md`.

Do not represent successful STEI package validation as proof of full PostgreSQL or SQLite database recovery. Issue #38 remains open until provider-native backup artifacts are restored into isolated targets and verified against schema, identity/security, audit, document numbering, and financial/inventory control totals.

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

Exit code `0` means the read-only preflight passed; `4` means blockers were found; `2` means invalid arguments or an inspection error. A pass is not a transfer-ready or cutover approval. The read-only stage compares table and column presence, normalized type families, nullability, ordered primary-key membership/position with SQLite rowid/STRICT/WITHOUT ROWID nullability semantics, foreign-key column mappings/actions, normalized column defaults, semantic index shape, trigger execution shape, and per-table CHECK constraint counts (uniqueness, method, ordered key terms, partial predicates). It blocks PostgreSQL INCLUDE columns and NULLS NOT DISTINCT indexes that have no current SQLite equivalent. Trigger, check-constraint, default-expression, generated-column, deferrability, and sequence parity remain open. Company-scope checks, data copy, row digests, and accounting/inventory reconciliation are also required later stages.

### Required conversion workflow

1. **Preflight, read-only:** identify the source provider and company; verify source migration history/checksums, supported schema version, database integrity, company scope, available disk/connection capacity, and target PostgreSQL connectivity. Refuse unknown or partially migrated schemas.
2. **Consistent source snapshot:** stop all application writers and background workers for that company. Create and validate a provider-native backup. Do not copy an active SQLite file using ordinary file copy while writes are occurring.
3. **Prepare target:** create a dedicated empty PostgreSQL database, apply the complete PostgreSQL migration chain, and verify its migration IDs/checksums. Never copy the source `schema_migrations` table over the target's provider-specific history.
4. **Transfer complete company state:** copy every approved application table, including company identity, users, roles, permission assignments, journal audit events, branch/cost-center dimensions, document rows, attachments metadata, and operational state. Preserve primary keys, foreign-key relationships, soft-delete flags, timestamps, posted/reversed states, and all document numbers. Explicitly map SQLite storage types to PostgreSQL types (notably UUID, boolean, date/time, decimal, and binary values). Do not rely on matching column names alone.
5. **Restore identity generators:** reset PostgreSQL identity/sequence generators above the maximum imported key. Preserve application-managed identifiers and document numbering counters exactly.
6. **Verify before cutover:** compare table and row counts, primary/foreign-key integrity, nullability/uniqueness constraints, selected deterministic row digests, and business control totals. At minimum reconcile trial balance by account and period, stock quantity/value by company/warehouse/material, open customer/supplier balances, cash/bank balances, and document counts/number ranges. A mismatch blocks cutover.
7. **Cut over once:** write the new provider and connection details to the company's protected configuration only after verification succeeds. The old SQLite database becomes read-only and is retained as a dated rollback artifact. The application must open exactly one authoritative provider.
8. **Post-cutover observation:** run read-only reconciliation and application smoke checks before allowing normal posting. A rollback after new PostgreSQL writes have begun is not a simple connection-string reversal; it requires a controlled reverse transfer or recovery plan.

### Conversion acceptance gates

- A dry-run report lists source/target providers, company identity, schema versions, every included/excluded table with a reason, estimated rows, and compatibility errors.
- A failed transfer leaves the source unchanged and the target disposable/restartable; retries must not duplicate rows.
- A successful transfer preserves company/security identity and audit history, not merely operational master and transaction rows.
- Both provider migration chains are applied and validated independently; provider-specific migration history is never cross-copied.
- Tests cover SQLite → PostgreSQL and PostgreSQL → SQLite, empty and populated databases, large tables, interrupted transfers, duplicate retry, type conversion, identity/sequence reset, foreign-key violations, and financial/inventory reconciliation.
- Production cutover requires a tested backup restore, an explicit maintenance window, and an operator confirmation.

**Implementation status:** the standalone `StDbConv` project now provides a read-only preflight CLI with its own `DbConv` inspection service, compiled only into the external tool. CI creates a fully migrated temporary SQLite source and checks it against a fully migrated PostgreSQL target. This validates provider-specific migration ledgers and basic integrity only. The neutral transfer package, complete table/column mapping, resumable data copy, identity preservation, row digests, business reconciliation, reverse conversion, and cutover wizard are not implemented or certified. Do not advertise one-click provider conversion until all acceptance gates above pass.



## Migration 176 — installment source and allocation refund tracking

Migration `176_installment_source_link.sql` is appended to the SQLite and PostgreSQL `vch` bundles and pinned in `dba/mig/checksums.json`. It adds stable source-document fields to installment plans, a unique active-plan index by company/source, `released_amount` to payment allocations, and an auditable installment allocation refund table. Existing free-text plans are intentionally left unlinked; no source identity is guessed from their document reference.


## SQLite foreign-key enforcement — 2026-12-30

SQLite foreign-key definitions do not enforce themselves: enforcement is connection-scoped and must be enabled for every connection. Microsoft.Data.Sqlite's `SqliteConnectionStringBuilder.ForeignKeys = true` sends `PRAGMA foreign_keys=1` immediately after opening the connection; SQLite documents that changing the pragma inside an active transaction has no effect. The desktop runtime's `DatabaseRuntime.NormalizeSqliteConnectionString` already sets this option, and the standalone `SqlMigrator` verifies it before taking the migration lock.

The additional runtime gaps found and addressed on the quality-gate branch:

- Company-management code had a fallback that could return an unprepared raw connection string, plus a warehouse-seeding path that constructed its own SQLite string. Both now pass through the central normalizer; direct company SQLite opens normalize defensively.
- `DatabaseHealth` now builds SQLite connections with foreign keys enabled and verifies `PRAGMA foreign_keys = 1` rather than reporting only `SELECT 1` connectivity.
- The desktop startup `SchemaMigrator` now verifies foreign-key enforcement immediately after opening SQLite and before beginning migration work.
- `StDbConv` already opens SQLite read-only with `ForeignKeys = true`; `SqlMigrator` already enables and verifies it.
- `DbChk.CheckIntegrityAsync` already runs both `PRAGMA integrity_check` and `PRAGMA foreign_key_check` for SQLite, and checks for unvalidated PostgreSQL foreign-key constraints.

Official references:
- Microsoft.Data.Sqlite `ForeignKeys`: https://learn.microsoft.com/dotnet/api/microsoft.data.sqlite.sqliteconnectionstringbuilder.foreignkeys
- SQLite foreign-key enforcement: https://sqlite.org/foreignkeys.html
- Npgsql pooled-connection reset: https://www.npgsql.org/doc/performance.html

The remaining #38 work is a complete inventory of every runtime connection factory and provider-specific schema object parity (indexes, triggers, check constraints, defaults, generated values, and sequences). No build or database execution was performed for this audit update.


## Provider schema parity inspection — 2026-12-30

The read-only `DbChk` parity preflight was extended beyond column names and index presence:

- SQLite now uses `PRAGMA table_xinfo`, not `table_info`, so generated and hidden columns are visible. PostgreSQL column metadata reads `is_generated`, `generation_expression`, `is_identity`, and `identity_generation`.
- The comparison now checks generated-column mode and whether integer keys/serial or identity columns have equivalent BY DEFAULT generation semantics. Generated-expression equivalence remains a manual review warning because SQLite's pragma does not expose the expression separately.
- Foreign-key deferrability and initially-deferred counts are compared per table; PostgreSQL CHECK constraints that are not validated are blockers.
- CHECK expression signatures are extracted from SQLite table DDL and PostgreSQL `pg_get_constraintdef`, then conservatively normalized. Dialect-level differences are reported for manual semantic review rather than silently treated as equivalent.
- Existing index comparison already includes uniqueness, access method, ordered key terms, expressions, collations, and partial predicates. Trigger comparison checks timing/event/row-level shape and enabled state.

Remaining manual/data-state gates: trigger body semantics, generated-expression equivalence, and current sequence values/next-value safety after restore or provider migration. SQLite's `sqlite_sequence` is specific to `AUTOINCREMENT`; PostgreSQL identity/serial sequences are inspected through catalog metadata. Sequence values must be verified in the restore/cutover drill, not equated by their current numeric value during schema comparison.

Official metadata references:
- SQLite `table_xinfo`: https://www.sqlite.org/pragma.html#pragma_table_xinfo
- SQLite `sqlite_sequence`: https://www.sqlite.org/fileformat.html#the_sqlite_sequence_table
- PostgreSQL `information_schema.columns`: https://www.postgresql.org/docs/18/infoschema-columns.html
- PostgreSQL system information functions: https://www.postgresql.org/docs/18/functions-info.html

Microsoft's provider guidance supports per-connection foreign-key enforcement through `SqliteConnectionStringBuilder.ForeignKeys`. For the ERP comparison, SQL Server/Dynamics patterns treat constraints and generated keys as database contracts; ERPNext and Odoo likewise rely on relational database constraints and migration-aware schema definitions. Public implementation evidence is not sufficient to claim exact Al Ameen or Phenix internal trigger/sequence designs; Phenix comparisons must remain tied to the user-supplied schema/export evidence.
