# Tamper-evident audit hash chain (migration 175)

Friend-review / ERPNext-comparison gap: the audit logs were append-only
by convention — "no hash chain against tampering", document events
half-wired, app-layer and deletion audit not unified.

## Benchmark comparison

| Product | Audit shape | Limit |
|---|---|---|
| Dynamics 365 Business Central | Immutable posted GL + approval-entry history; configurable Change Log (field before/after, off by default) | Change log must be configured per table/field; no cryptographic chaining |
| ERPNext | Document Version log (before/after, user, time), cancel-and-amend for submitted docs | Versions can be pruned; tamper-evident only, not chained |
| Odoo | Chatter field tracking on chosen fields | Deleted record takes its chatter with it; no chain |
| ShouTech (175) | Both audit streams hash-chained at write time, in the business transaction, with a head anchor and one-click verification | Legacy pre-175 rows are unprovable by construction; deletion/journal audit tables not yet chained |

## Design (original to ShouTech)

Two streams: `SEC` (`security_audit_log`) and `DOC`
(`sau_document_events`). Every writer — `AuditTx` (infrastructure
in-transaction), `SecurityAuditLog` (app auth/license/export),
permission-template audit, `DocEvents` — reserves the next sequence
under the `audit_chain_head` row lock inside its own transaction
(PostgreSQL `SELECT … FOR UPDATE`; SQLite write lock), computes
SHA-256 over length-prefixed canonical fields (stream, seq, prev
hash, writer-stamped UTC instant, stored column values in order),
inserts the row with `chain_seq/prev_hash/row_hash`, and advances the
head — atomically. Unique indexes on all three chain columns refuse
forked inserts even if a writer bypasses the lock.

Verification (`AuditChain.Verify`, Activity Log → Verify audit chain,
sensitive permission `AUDIT.CHAIN.VERIFY`, result itself audited as
`AUDIT_CHAIN_VERIFIED`/`AUDIT_CHAIN_BROKEN`, error SYS-0012) checks:
sequence contiguity from 1, prev-hash linkage, per-row hash
recomputation (edited row), head agreement (tail truncation or forged
head), and no unchained row stamped after the chain started (bypass
writer). Pre-175 rows keep NULL chain columns and are reported as the
legacy segment — never silently counted as proven. A pre-175 database
keeps the legacy insert shape until migrated; the chain starts at the
genesis hash on the first post-175 write.

Hash canonicalization is provider-independent (lowercase hex, Guid
"D" lowercase, UTC microsecond instant), so a chain verifies
identically on SQLite and PostgreSQL.

## Evidence

`tools/AudT` harness on a real migrated SQLite database: fresh
migration + rerun no-op, populated pre-175 upgrade (legacy rows
preserved, 175 applies once), chained writes through the real
`AuditTx`/`DocEvents`, both streams verify, and edit / middle-delete /
tail-truncate / fork / late-unchained tampering each detected, with
rollback leaving the chain untouched. xUnit twin `AudChainT` for
Windows CI. Live PostgreSQL 175 and the Windows visual check of the
verify button remain owed.

## Remaining audit gaps (not closed here)

- `deletion_audit_log` and `journal_audit_events` are not chained yet
  (deletion unification is tracked with the archive work).
- Field-level before/after history (BC Change Log shape) does not
  exist; document events record lifecycle, not field diffs.
- No external anchoring (shipping the head hash off-box); a database
  administrator who rewrites rows, head and indexes consistently can
  still forge a chain. The chain makes tampering detectable against
  any retained copy/backup, it is not WORM storage.
