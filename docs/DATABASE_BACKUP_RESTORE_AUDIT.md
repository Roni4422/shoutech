# Database Backup and Restore Audit

## Scope reviewed

Reviewed the current candidate branch implementation in:
- `app/SvcApp/Backup.cs` (`BkpServ`, `SteiSvc`, package validation and restore)
- `tools/SqlMig/Program.cs` (provider-specific schema migrations)
- `tools/StDbConv/Program.cs` and `src/Infra/DbChk.cs` (read-only provider-conversion preflight)
- `.github/workflows/db-parity.yml` and `.github/workflows/db-migrations-smoke.yml`

## Findings

1. The application's `.stb` backup is an encrypted STEI company-data package. It exports table rows and validates package decryption, payload hash, signature and company metadata. It is not a native physical/logical database backup.
2. STEI deliberately excludes installation/security identity and engine-history tables, including `companies`, `users`, `roles`, permission bindings, `journal_audit_events`, `schema_migrations`, and `sqlite_sequence`. These exclusions are appropriate for ordinary company-data exchange, but mean the package alone cannot restore a complete installation or recover the full database state after host/database loss.
3. `BkpServ.CreateBackupCoreAsync` validates the package before retaining it, which is useful package-integrity evidence. It does not perform a clean restore into an isolated database and reconcile the restored database's schema, users, audit history, document counters, GL, stock, and subledgers.
4. The current PostgreSQL path in `SteiSvc` uses SQL-provider operations for table export/import; the reviewed backup service does not invoke `pg_dump`, `pg_restore`, or a PostgreSQL-native backup API. No full PostgreSQL database backup/restore drill is evidenced.
5. The read-only `StDbConv` preflight is not a backup, transfer, or restore. Its structural checks now include table/column shape, normalized type families, nullability, ordered primary-key membership/position with SQLite rowid/STRICT/WITHOUT ROWID nullability semantics, foreign-key column mappings/actions, normalized column defaults, semantic index shape, trigger execution shape, and per-table CHECK constraint counts (uniqueness, access method, ordered key terms, and normalized partial predicates). It also rejects PostgreSQL-only INCLUDE and NULLS NOT DISTINCT index semantics. Triggers, check constraints, defaults, generated columns, deferrability, sequences, row digests and accounting reconciliation remain outside the current proof.
6. The parity CI workflow previously used PostgreSQL 15 while the migration-smoke workflow used PostgreSQL 16. The parity workflow is now aligned to PostgreSQL 16 and waits for `pg_isready` with bounded retries instead of a fixed sleep. This aligns test environments; it is not a backup/restore proof.
7. The desktop startup migrator and the `StDbConv` read-only preflight enable SQLite foreign keys through the connection string. The standalone `SqlMigrator` initially opened SQLite without setting this per-connection option, so its migration transactions could run without foreign-key enforcement. Its connection factory has now been aligned to set `ForeignKeys=true` before opening the connection, and it immediately reads back `PRAGMA foreign_keys` and fails closed unless the result is `1`. The SQLite pragma cannot reliably be enabled after a migration transaction begins. This is a code-path correction; a fresh migration/upgrade run is still required to prove the behavior end to end.
8. `DbConv.InspectAsync` previously validated that each database had no current FK violations but did not compare the FK definitions between providers. It now compares source/target table and column mappings, referenced table/columns, update/delete actions, and match mode. It intentionally does not yet compare deferrability or the separate index/check/default/trigger/sequence contracts.

## Required product distinction

Keep two separate operations with clear names and contracts:

- **Company data exchange / portable package:** STEI `.stb`, encrypted and signed, with an explicit data scope and documented exclusions. It is not to be presented as full disaster-recovery backup.
- **Full database backup / disaster recovery:** provider-native, consistent backup containing the complete database schema and data, with the correct provider identity and restore procedure. For PostgreSQL, use a supported `pg_dump` archive and `pg_restore` workflow (and separately protect cluster-global roles/tablespaces where required). For SQLite, use the SQLite Online Backup API or an equivalent provider-supported consistent snapshot; do not copy a live database file blindly, especially when WAL is active.

## Required acceptance sequence

1. Add provider-aware full backup metadata: provider, database identity, company identity, schema/migration version, application version, timestamp, and integrity digest. Do not store credentials in the backup manifest.
2. Implement PostgreSQL full-database backup using a managed `pg_dump` process with safe argument handling, protected credential delivery, bounded execution, cancellation, exit-code checks, output validation, and secret-redacted logs.
3. Implement PostgreSQL restore to a separately provisioned target database using `pg_restore`, with explicit target confirmation, compatibility checks, failure cleanup, and no implicit overwrite of the active company database.
4. Implement SQLite consistent backup through the SQLite backup API and verify integrity plus foreign-key consistency on the resulting copy.
5. Restore both provider-native backup types into isolated disposable targets. Verify schema migrations, identity/security records, audit events, document numbering, company scoping, row counts/digests, and business control totals (trial balance, AR/AP, cash/bank, inventory quantity/value).
6. Keep STEI import/export as a distinct business-data interchange operation. Its exclusions and merge semantics must remain explicit and must not be confused with disaster recovery.
7. Record backup/restore commands, engine versions, logs, artifact digests, restore duration, and reconciled totals. Never run restore acceptance against customer production data.

## Benchmark comparison

- Microsoft SQL Server backup guidance separates database backup/restore from application-level data exchange, recommends encryption and least privilege, and requires restore drills rather than relying only on a successful backup command.
- PostgreSQL documents `pg_dump` as a consistent logical export and `pg_restore` as the matching restore utility for archive formats. Cluster-global roles/tablespaces require separate handling when a complete cluster recovery is intended.
- SQLite provides an Online Backup API for consistent database copies; ordinary file copying while a database is active has important failure and consistency caveats.
- ERPNext/Frappe Bench backup creates a database dump and can separately include public/private files; its restore command restores the database and selected file archives. Odoo.sh documents backups containing the database dump and filestore, plus logs and sessions. These are application/site recovery packages, not a mere export of selected business rows. See the official [Bench backup](https://docs.frappe.io/framework/user/en/bench/reference/backup), [Bench restore](https://docs.frappe.io/framework/user/en/bench/reference/restore), and [Odoo.sh backups](https://www.odoo.com/documentation/20.0/administration/odoo_sh/getting_started/branches.html) documentation.
- Al Ameen ERP v10 and Phenix ERP v10 are commercial comparison targets for operator-facing backup/restore workflows. Public evidence available in this review does not establish their internal backup implementation; no unsupported implementation claim is made.

## Verification status

No build, automated tests, production backup, or restore was executed during this audit. The PostgreSQL 16 CI workflow adjustment is committed but its queued run has not yet produced a result. Issue #38 remains open until provider-native restore drills and reconciliation evidence pass for both supported providers.
