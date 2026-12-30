# Backup completeness — 2026-12-30

Owner concern: the backup skipped some database data, e.g. users.
He was right.

## Root cause

Users, roles and permission grants live **inside the company
database** (`users`, `roles`, `user_roles`, `role_permissions`,
`user_permissions`, permission templates), plus a local company-admin
record in `Database/companies.json`. Backup creation reused the
DatWin data-exchange export (`SteiSvc.ExportAsync`), whose contract
deliberately excludes identity tables and redacts secret columns so
an exchange package can land in another company. Reusing it for
backup meant the `.stb` package contained no users, no roles, no
grants and no password hashes, and import skipped identity even if a
package carried it. The Backup window meanwhile claimed the mirror
included "database, users, preferences" — it did not. Two more
completeness flaws: tables with zero rows were omitted (so restore
merged instead of replacing them), and preference/design files and
the registry record never travelled.

## Design: two scopes, never confused

- **Exchange (`CompanyData`)** — unchanged: identity excluded,
  secrets redacted, DatWin import into another company.
- **Complete backup (`CompanyBackup`)** — every schema table
  discovered from the live schema, including identity, audit and
  empty tables; password hashes/salts inside the AES-256-GCM
  encrypted, RSA-PSS signed package. Ordinary import refuses this
  scope; restore is its only consumer.

Table inclusion is schema-discovered with declared categories
(identity / reference-catalog / audit / company / child /
global-reference). The only excluded tables are `sqlite_sequence`
(rebuilt by inserts) and `schema_migrations` (target migrator state;
the manifest records the source top migration and restore refuses a
newer schema). A secret-bearing column that is not classified
(password hash/salt, POS entry hash/salt, certificate/secret
references) fails backup creation closed instead of being silently
redacted. Backup creation also fails if the company row or users are
absent.

External stores carried as hash-checked files: the sanitized company
registry record (profile + local admin hash; DPAPI PostgreSQL blob,
machine paths and license stripped, target connection fields
preserved on restore), transitional preference files
(`userprefs.json`, search prefs, `{company}_{user}.prefs.json`)
until preferences live in database tables — those tables then travel
automatically by company/user scope — and design files under
`Settings/Designs/**`. Attachments and DB image blobs already
travelled and still do.

Declared exclusions, named in the signed manifest and shown in the
Backup window: schema migrations, sqlite sequence, license/trial
device state, backup encryption key, signing private key, DPAPI
secret files (messaging/e-invoice/export keys — re-entered on the
target), device identity and logs. The backup key has a
password-protected recovery-key export/import; restore requires the
signing fingerprint to be this installation's or pinned.

## Restore

Full replacement in one serializable transaction, never a silent
merge: every included table including empty ones is cleared for this
company and reinserted; the company row is updated in place (its id
anchors foreign keys); permission ids are mapped by
`permission_code` into the target catalog (missing catalog rows are
inserted, grants never dropped); colliding role/template ids are
reallocated with references rewritten; the audit chain head travels
with its audit rows. Files are staged with backup/rollback around
the database commit. Before any row is replaced, a safety backup of
the current company is written to `Backups/<code>/pre-restore/`
(rotation never prunes it); if it cannot be created, restore does
not run. Corrupt package, wrong company, wrong provider, untrusted
signing key, newer schema and identity-less "complete" packages are
refused before writing. PostgreSQL sequences are repaired after
explicit-id inserts. Legacy packages still restore their data but
are labelled legacy — users/permissions NOT included — in the
window, never "complete".

Consistency: one read snapshot (SQLite deferred transaction pinning
the snapshot; PostgreSQL repeatable-read read-only), the same
principle as SQLite's Online Backup API / `VACUUM INTO` and
`pg_dump`'s internally consistent snapshot; the Backup window closes
secondary windows and freezes the shell while it works (owner rule
2026-12-30), so no half-transaction is copied. Verification follows
the SQL Server pattern (checksum + `RESTORE VERIFYONLY` + test
restore): SHA-256 payload hash, signature, manifest/payload count
consistency, and a restore drill into a throwaway migrated database
at creation time for SQLite. PostgreSQL drill still honestly
reports the CREATEDB gap instead of pretending.

## Proof

`tests/Kern.Tests/BkpCmpT.cs` — seed company, non-admin user with a
real password hash, role grant, per-user deny, audit row, warehouse,
preference and design files; create complete backup; assert manifest
completeness (identity, empty table, stores, exclusions); assert the
exchange package still excludes users and ordinary import refuses
the backup package; restore into a clean company shell with a stray
row in a table empty in the backup; compare per-table row counts and
SHA-256 fingerprints before/after; verify preference/design bytes;
log in as the non-admin user with the original password and check
exactly the backed-up permissions. Execution requires Windows
(DPAPI), like the existing STEI tests; PostgreSQL backup proof needs
a live server and remains owed.

## Clean-device path

Install ShouTech, create/open a company shell with the same code and
provider, import the backup recovery key and pin the signing
fingerprint if the backup came from another device, restore from the
Backup window, then log in with the backed-up users. License/trial
state and DPAPI secrets are re-entered; they are declared exclusions,
not silent losses.
