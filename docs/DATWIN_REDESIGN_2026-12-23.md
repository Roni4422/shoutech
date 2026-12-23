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
