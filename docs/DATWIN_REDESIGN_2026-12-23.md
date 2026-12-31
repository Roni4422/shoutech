# DatWin redesign — 2026-12-23

Status: Man's design specification, recorded for implementation. This document
does not claim the redesign is built or Windows-proven.

DatWin is ShouTech's single data-exchange window for import and export. The
redesign replaces a scattered, multi-step feel with one window in which the
user chooses the direction and format, attaches or names a file, sees what
can be exported, checks the attached file, and previews its columns before
anything is written to the database.

## Benchmark comparison (brief)

Benchmarks are functional reference only. ShouTech keeps its own identity,
layout, wording, and rules; nothing below is copied.

| Reference | What it does well | Limit / difference | What DatWin takes from the comparison |
|---|---|---|---|
| Microsoft Dynamics 365 Business Central — configuration packages and Excel | Packages group tables, fields, and filters; data moves to and from Excel; a package is validated before it is applied, with errors reported per table/row. "Edit in Excel" covers quick list editing. | Aimed at consultants and setup migration; package definition is a separate, heavier workflow than an everyday user needs, and plain Excel carries no encryption or portability guarantee. | Validate-before-apply discipline and a clear error result, but in one everyday window: no separate package-definition step, and encrypted/portable formats beside Excel. |
| ERPNext — Data Import | Per-DocType downloadable template (CSV/Excel), column guidance, import preview/logs, row-level error reporting, option to update existing records, background processing for large files. | Template-first and DocType-by-DocType; the user works around the tool's file rather than attaching any conforming file, and there is no encrypted, device-portable package format. | Template discipline and honest row/error reporting, while DatWin accepts a conforming file directly, pre-checks it against the live database columns, and previews its actual columns. |
| Odoo — import/export | Export any list's chosen fields to Excel/CSV; import with field mapping, a validation/test pass before import, and per-row error messages; external IDs support updating records. | Mapping is exposed to the user on every import, which is flexible but error-prone for non-technical users; files are plain and unencrypted. | A test/check pass before committing, but no manual mapping burden: English headers match database columns by name, extra columns are reported by name, and encrypted formats protect the file in transit. |
| Al-Ameen / Phenix / Sahli Soft — local functional reference only | The local expectation set: fast, familiar data transfer between installations and to Excel, usable by accountants without consultant help, in the user's language on screen. | Functional reference only — no window, layout, text, or behaviour is copied, and no feature is claimed for them here beyond that general expectation. | Power like Al-Ameen, completeness like Phenix, flexibility like Sahli Soft, in ShouTech's own design: one window, both directions, three formats, check and preview before import. |

Net position: the global tools separate template, mapping, validation, and
apply across screens and leave files plain. DatWin's design puts direction,
format, file, exportable-data list, file check, and column preview in one
window, and adds what none of them offer the everyday user: an encrypted,
portable file (encrypted PDF or the program's own `.stei` extension) that
opens on another device running the same program version.

## Man's DatWin design (2026-12-23)

Two adjacent sections fill the window, with the action buttons at the bottom.

### Left section — direction, format, file, exportable data

- **Import** and **Export** buttons at the top. Each is a combo button: the
  button performs the action, and its attached dropdown chooses the format —
  **Excel**, **PDF**, or **Encrypted**.
- **File field** directly below the buttons: shows the attached file for
  import, or the destination file for export. Accepted/produced files:
  - Excel workbook;
  - encrypted PDF (see "Encrypted PDF payload" below);
  - `.stei`, the program's own encrypted extension.
  - Encrypted files are **portable across devices**: a file produced on one
    machine imports on another machine running the same program version.
    Encryption is not bound to the producing device; a version mismatch is
    reported by the file check instead of failing obscurely.
- **Large exportable-data list** below the file field, taking the remaining
  height of the section: the datasets that can be exported, selectable for
  export. It is the main working area of the left section, not a small
  dropdown.

### Right section — file check and preview

- **File check and its result** in a small area at the top: checking the
  attached file reports, compactly, whether the file is acceptable — format
  and version, dataset, column match against the database (below), and any
  problem found — before import is allowed to proceed.
- **Table preview** below the check area, filling the rest of the section:
  a **non-editable** table showing the attached file's columns (and rows) as
  they are in the file, so the user sees exactly what would be imported.
  Preview never edits the file or the database.

### Bottom — New and Close

- **New**: clears the window back to exactly its just-opened state — file
  field emptied, format choices and exportable-data selection reset to their
  opening defaults, check result and preview cleared. Nothing from the
  previous operation carries over.
- **Close**: closes DatWin.

The window follows the main window's live context (language, company, theme,
preferences, currency, session/permissions) like every other window; in
Arabic the two sections mirror with the whole window (RTL), and numbers are
Western digits throughout.

## Preserved rules (unchanged by the redesign)

- **Pre-check against database columns**: before any insert, the attached
  file is checked and compared against the database columns of its dataset.
  Import proceeds only on a passed check; the check result is what the
  right section's top area shows.
- **Extra columns**: a column that has a place in the database is accepted;
  a column with no place is reported by name, never silently dropped or
  silently inserted. A shortened file (subset of columns, any order) imports
  by header name.
- **English headers**: exported/imported files are exclusively English —
  headers, sheet names, dataset keys, and templates — regardless of UI
  language. Data values stay exactly as entered. Export omits columns that
  are empty in every exported row.
- **Dynamic units**: item export/import carries unlimited units as dynamic
  `Unit1..UnitN` columns (with each unit's equivalent and related fields);
  there is no fixed unit count. Prices and amounts travel as exact decimals,
  with no floating-point tails.
- **Atomic import**: an import either lands completely or not at all. Any
  failure rolls the whole import back — no partial rows, no silent skips —
  and the result states honestly what happened.
- **Encrypted PDF payload**: the PDF format is an encrypted PDF carrying the
  data payload inside it, so the same file is both a readable document and
  the importable data source. Import reads the embedded payload; it does not
  scrape or OCR page text, and a plain PDF without the payload is rejected
  by the file check.

## Acceptance sketch

1. Open DatWin: left section shows Import/Export combo buttons (Excel / PDF /
   Encrypted), empty file field, large exportable-data list; right section
   shows the small check area and an empty preview; New and Close at the
   bottom.
2. Export each format; import each back on the same machine and, for the
   encrypted formats, on another device with the same program version.
3. Attach a file with reordered/subset columns, an extra column that has a
   database place, and one that does not: check accepts/reports each by name
   correctly, preview shows the file's columns non-editably, and import is
   atomic (force a bad row: nothing lands).
4. Export items with more than five units: all units appear as dynamic
   columns and re-import intact, amounts exact.
5. Press New after any operation: the window is indistinguishable from
   just-opened. Repeat the walk in Arabic (RTL mirrored) and English.


---

## DatWin export/import round-trip diagnosis and fix

# DatWin export/import (.stei) — round-trip diagnosis and fix

Date: 2026-11-17 · Branch: `fix/rtl-and-datwin` · Engine: `SteiSvc` in
`cod/app/src/Services/Backup.cs` (the code behind DatWin's package
export/import and BkpServ backups).

## Format decision

**The .stei container format is unchanged** (ZIP: format.txt /
manifest.json / payload.bin / payload.tag / signing-public.key;
AES-256-GCM + PBKDF2-SHA256 310k; RSA-PSS-SHA256 signature;
FormatVersion 1). Every fix is in the export/import *logic*, so packages
exported by older builds remain importable by this build, and packages
exported by this build remain readable by older builds (they simply
contain no leaked foreign-company rows and no `schema_migrations`
bookkeeping table).

## How it was proven

A headless harness compiled the **real** `Services/Backup.cs` into a
console project (with disclosed shims: DPAPI `ProtectedData` pass-through —
Windows-only — and a settable `DatabaseRuntime` mirroring the production
SQLite semantics incl. `Foreign Keys=True`). It seeded a migrated company
database (fiscal year/period, COA, ledger accounts with Arabic names and
decimals, items, sales documents, a **posted** journal entry created
the draft→lines→post way, projects, allocations, assets, stock, outbound
messages with Arabic body text), exported with `SteiSvc.ExportAsync`,
imported into a fresh migrated database with `SteiSvc.ImportAsync`, and
diffed the decrypted package against the target table by table. The same
scenarios are pinned in-repo as `tests/Kern.Tests/SteiRoundTripTests.cs`
(Windows execution).

## Before the fix (reproduced)

```
EXPORT: Success=True Tables=25 Rows=59
COVERAGE-DIFF brands: expected 0 company rows, package has 1
IMPORT-A: Success=False Partial=True Rows=50 FailedRows=9
IMPORT-A-MSG: Import completed with issues; no database changes were committed.
IMPORT-A-ERR: brands: FOREIGN KEY constraint failed
IMPORT-A-ERR: fiscal_periods: FOREIGN KEY constraint failed
IMPORT-A-ERR: journal_entries: 'Journal entries must be inserted as drafts
              and posted after lines are added'
IMPORT-A-ERR: journal_entry_lines: FOREIGN KEY constraint failed (x2)
IMPORT-A-ERR: item_group_items: FOREIGN KEY constraint failed
IMPORT-A-ERR: products: FOREIGN KEY constraint failed
IMPORT-A-ERR: project_tasks: FOREIGN KEY constraint failed
IMPORT-A-ERR: sales_document_lines: FOREIGN KEY constraint failed
DIFF-A: every seeded table missing in the target (total rollback)
```

### Root causes

1. **Journal posting-guard trigger** (`trg_journal_post_insert_requires_open_period`,
   migration 009) aborts any INSERT of an already-posted entry. The guard
   is a *workflow* rule (entries are created as drafts and posted through
   the app); applied to restore it makes every real company's package
   unimportable.
2. **Alphabetical insertion order** (the payload's table order) violates
   foreign keys: `fiscal_periods`→`fiscal_years`, `item_group_items`→
   `item_groups`/`items`, `products`→`units_of_measure`, and the
   underscore sort puts `sales_document_lines`/`project_tasks` before
   their parents. Any single failure rolled back the **entire** import.
3. **Export company-filter fallback**: when the company filter matched
   zero rows in a table that contained data, the exporter re-read the
   table **unfiltered** — silently leaking other companies' rows into the
   package (and those rows then failed the target's FK to `companies`).
4. **Dishonest results**: `INSERT OR IGNORE` silently dropped conflicting
   rows, and `SteiResult.Rows` reported `total − failed` even when the
   transaction had rolled back and nothing was imported.
5. `schema_migrations` (engine bookkeeping with target-local timestamps)
   was exported as if it were company data.

## Fixes (all in `SteiSvc` unless noted)

1. **FK-topological import order** computed from the *target* database's
   FK metadata (SQLite `PRAGMA foreign_key_list`; PostgreSQL
   `information_schema`), parents before children, deterministic
   alphabetical tie-breaks.
2. **Multi-pass insertion**: rows failing with an FK violation are queued
   and retried after later tables land (resolves self-referencing tables
   and residual ordering edges); rows still failing after a no-progress
   pass are reported as failed rows.
3. **Trigger suspension inside the import transaction**: journal posting
   triggers on `journal_entries` are captured and dropped (SQLite) /
   `DISABLE TRIGGER USER` (PostgreSQL), then restored from the captured
   definitions **before commit**. DDL is transactional on both providers,
   so a rolled-back import leaves the target schema untouched — verified:
   all 4 triggers present in the target after import, and the posted
   entry lands with `status = 1`.
4. **Fallback removed**: a company filter that matches nothing exports
   nothing for that table. No cross-company data can enter a package.
5. **Honest accounting**: `InsertIgnoreAsync` returns the affected-row
   count; `SteiResult.Rows` is the number of rows *actually inserted*
   (0 on rollback); new `SteiResult.SkippedDuplicates` counts rows that
   already existed (import never overwrites); the result message states
   the skip count, and DatWin shows a localized “Skipped duplicates” line
   (`DataExchange.SkippedDuplicates` added to En/Ar/Fr/Tr catalogs).
6. **`schema_migrations` excluded** from export (documented in the
   `Excluded` set comment alongside the identity/security tables).

The Phase 4 governance in DatWin (DATA.EXPORT permission gate +
`security_audit_log` entries) is untouched. The Excel dataset path
(`DataExportSvc`) was audited at source level: it already parses with
`CultureInfo.InvariantCulture` and is single-table scoped, so it does not
share these failure classes.

## After the fix (same harness, same seed)

```
EXPORT: Success=True Tables=23 Rows=28
PACKAGE: 23 tables, 28 rows — coverage: package row counts match the
         active company's rows in every table (no leak)
IMPORT-A: Success=True Partial=False Rows=28 FailedRows=0
DIFF-A-SUMMARY: tables compared=23 clean=23 dirty=0 missingRows=0
                extraRows=0 changedRows=0 typeOnlyChanges=0
IMPORT-B (re-import): Success=True Rows=0 — "28 row(s) already existed
                and were skipped — import never overwrites existing rows."
IMPORT-C (target row locally edited, then re-import): the local value is
                preserved (never-overwrite semantics) and the skip is
                reported instead of silently diverging.
RESULT: ROUND TRIP CLEAN
```

Arabic text, decimals (19.99 / 500.25 / 1234.56 / 85000.00), dates,
NULLs and the posted journal state all round-trip byte-identically.

## Still owed

- PostgreSQL live run of the same scenarios (topological ordering uses
  `information_schema`; trigger suspension uses `ALTER TABLE … DISABLE
  TRIGGER USER`, which needs owner rights on `journal_entries`).
- Kern.Tests execution on Windows (test host is net8.0-windows; the
  signing key is DPAPI-protected).
