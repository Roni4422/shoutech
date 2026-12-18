# Reset Settings + Self-Check Study

Owner directives (2026-12-02): add a Tools button that resets the
settings the user made back to defaults, with a warning that all
user settings will be deleted, the app returns to how it was the
first time it was opened, and the app must restart (08:36). In
that situation the app checks itself: all files OK, no harm, no
missing files, all data exists, backups, operations (08:40),
explicitly including `log.log`, `errors.log`, and the other app
files/components (08:43).

## 1. Benchmark comparison (compare first)

- **Al-Ameen (repo evidence):** the Options shortcuts page carries
  a scoped "restore default" action for shortcuts only. No repo
  evidence shows a whole-profile Al-Ameen reset, so none is
  claimed. The scoped-restore pattern confirms reset actions are
  expected to name exactly what they restore.
- **Phenix v10:** no reset-to-defaults behavior is documented in
  `docs/PHENIX_V10_EVIDENCE.md`; marked unverified, not invented.
- **ERPNext/Frappe:** defaults are layered — global defaults,
  company defaults, user defaults, and session defaults scoped
  to the current user/session
  (https://docs.frappe.io/erpnext/session-defaults,
  https://docs.frappe.io/erpnext/global-defaults). The layering
  lesson: a user reset must never touch company/global layers.
- **Odoo:** preferences are per user; user-defined defaults can
  be removed without touching other users
  (https://www.odoo.com/documentation/20.0/applications/general/users.html).
- **Windows/WPF restart:** start a new process from the running
  executable, then shut the current one down
  (https://learn.microsoft.com/en-us/answers/questions/1140368/restart-wpf-app-(netcoreapp3-1)).

Adopted pattern: a current-user-only reset (ERPNext/Odoo layering)
with an explicit warning and restart, plus a read-only self-check
that reuses the existing integrity audits instead of inventing
parallel ones.

## 2. Reset behavior

Tools → Utilities gains two cards (Tools cards pattern, searchable
like every tool): **Check the app** and **Reset settings to
defaults**. The Overview "Run checks" button runs the same
self-check into the health readouts.

Pressing reset shows a warning (OK/Cancel, Cancel preselected):
all user settings will be deleted, the app returns to how it was
the first time it was opened, it must restart now, and company
data will not be deleted. Cancel changes nothing — no store is
touched, nothing is audited, no restart happens.

On confirm, exactly these stores are deleted:

1. `userprefs.json` — the whole `UsrPref` store (language and
   first-run flag, theme/accent/font, formats, behavior and
   warning preferences, startup preferences, shell geometry,
   recent companies/items/documents, remembered username).
2. The current company/current user `WinPref` bag — window
   geometry, report column layouts, grid sort states, and named
   per-window values for that user only.
3. `serwin.json` — search-window geometry.
4. `pos-settings.json` — the per-user cash-drawer printer choice.

Never deleted: company databases, the companies index, backups,
attachments, designs, company settings stored in the database
(print/tax/company options), machine configuration
(`cfg/appset.json`), license/device/security files, sync
queues/snapshots, log files, user accounts and password hashes,
other users' or companies' `WinPref` bags, and the
company-defaults bag.

Mechanics (`app/Services/PrefReset.cs`):

- A save-suppression latch is set before deletion and checked by
  `UsrPref.Save`, `WinPref.SaveBag`, `SerWinPrefs.Save`, and
  `CashDrawerService.SavePrinter`, so a window closing during
  shutdown cannot resurrect the deleted stores. The window-state
  cache is cleared before and after the moves.
- Deletion is staged: each existing store is moved aside first;
  only when every move succeeds are the staged copies deleted.
  Any failure rolls the stores back, resumes saving, reports
  `TLS-8504`, and does not restart.
- The reset is audit-logged (`USER_SETTINGS_RESET` in
  `security_audit_log` plus the user-action log) with store names
  only — no setting values, paths, or business data.
- The app restarts from its own executable, preserving arguments
  and adding `--post-reset-check`. If the restart itself fails,
  `TLS-8505` tells the user the settings were reset and to reopen
  the app; saves stay suppressed so the old session cannot
  resurrect them.
- After restart the existing first-run path applies: with
  `userprefs.json` gone, `LangSet` is false, so the language
  picker (English default) and the company window appear exactly
  as on first open. Companies still exist, so no setup wizard is
  forced.

## 3. Self-check scope

The self-check (`app/Services/SelfChk.cs`) is read-only: it
reports and never repairs business data. It runs from Tools
(Overview readouts + the Check-the-app card result window) and
automatically after a reset restart, once the user is back in
the main window. The result window lists every component with a
plain OK / Warning / Problem verdict in the current language.

Checked components:

- **App files:** the executable assemblies (`ShouTech.ERP`,
  `Domain`, `App`, `Infra`), runtime configuration,
  `cfg/appset.json`, the four language catalogs, the four error
  catalogs, and both migration bundles must be present,
  non-empty, and readable. JSON components must parse and
  assemblies must carry readable metadata, so a damaged file is
  reported by name, not just a missing one.
- **Log files:** `log.log` and `errors.log` must exist in the app
  log folder and be writable (opened read/write and closed
  without writing, so the check changes nothing). Logs living in
  the fallback folder instead of the app log folder are reported
  as a warning.
- **Company data:** the companies index must parse and contain
  the current company, and the SQLite database file must exist
  and be non-empty. Only the company code and enabled flag are
  read from the index; stored credentials are never read into
  the report.
- **Database:** connection health, applied-migration ledger,
  and the provider integrity audit (SQLite `integrity_check` +
  `foreign_key_check`; PostgreSQL invalid-index and
  unvalidated-constraint catalog checks — PostgreSQL has no
  built-in page-level equivalent, and the report does not claim
  one).
- **Operations:** the trial-balance integrity audit — posted
  entries balance per period and individually, no orphan journal
  lines, no posted entries without lines — plus outbound sync
  message counts (failed messages are a warning).
- **Backups:** backup count and newest-backup age; no backups is
  a warning, a newest backup older than seven days is a warning.

Limits, stated honestly:

- Without a signed installer manifest, the app-file check proves
  presence, readability, parseability, and assembly metadata —
  not cryptographic authenticity against a tampered-but-readable
  file.
- Operations consistency is proven at the level the existing
  audits support (journal balance/orphans, sync outbox). It does
  not re-derive every document total or stock valuation; the
  Maintenance window's deeper checks remain the place for that.
- A check whose data source is unavailable (for example no
  company open) reports "Not checked" as a warning instead of
  claiming health.

Failures inside a check report through the error catalog
(`TLS-8502`) and surface as a Problem row; the check itself
never throws into the UI and never writes to the database.

## 4. Verification

`tools/ResetHarness` proves, against temporary stores and a real
migrated SQLite database: cancel is a no-op; a blocked store
rolls the reset back; confirm deletes only the current user's
four stores with other users/companies and company data
untouched; the audit runs after deletion; the restart path is
taken with saves suppressed; a restart failure keeps the stores
deleted; the self-check passes clean on a healthy copy and
detects a missing app file, a missing log file, a missing
database, and a corrupted database; `TLS-8504`/`TLS-8505`
resolve and the new texts exist in all four languages.

The harness also exposed a pre-existing defect on reduce: the
`INV-6019` error-catalog entry was a bare string instead of an
entry object, which made the whole catalog fail to load and
every code resolve as unknown. The entry was repaired to the
standard object shape in all four catalogs so cataloged errors
resolve again.

## 5. Gate evidence

- .NET 10 build (`ShouTech.ERP.csproj`, Release): 0 warnings,
  0 errors.
- Kern.Tests build (Release): 0 warnings, 0 errors. Execution
  remains Windows-owed.
- ResetHarness: 45 PASS / 0 FAIL.
- Audits pass: error-reporting, button-minimum, RTL, window
  context, schedules, migration checksums, schema, new-look.
  `verify_english_source.py` still reports the pre-existing
  Fr/Tr catalog drift (82 missing / 28 extra keys) that is
  identical on unmodified reduce; this branch adds its 35 new
  keys to all four catalogs and does not change that drift.
- Windows-owed: the reset warning, restart, first-run return,
  and self-check result window need Man's Windows run (Arabic +
  English) for visual and keyboard confirmation; the harness
  proves the service behavior headlessly.
