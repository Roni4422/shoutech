# User preferences in the database (2026-12-30)

Owner decision: every user preference — language/direction, theme,
last company/user, window position/size/state, and the rest — is
stored in a database, never in `%LocalAppData%` settings files.

## Comparison (functional reference only, own identity)

- **Microsoft Dynamics 365**: personalization (column layout,
  views, filters) belongs to the user, is stored server-side in
  the system database scoped by user and legal entity/company,
  can be cleared/exported by an administrator, and company
  defaults sit under user overrides. User options (theme,
  default company, language) are likewise per-user records.
- **Odoo**: user language/preferences live on the user record in
  the database; user-defined defaults carry explicit user and
  company scope (empty user = all users, empty company = all
  companies), stored as database records, not client files.
- **ERPNext**: user defaults and desk personalization are
  database documents per user/company.
- **Microsoft Windows app guidance**: LocalSettings is the
  packaged-app answer for device-local preferences, but roaming
  settings no longer roam (Windows 11), and app data dies with
  the app. For a multi-user, multi-company ERP whose company
  backup must restore the user's working state on a clean
  device, device-local files are the wrong home.
- **Al-Ameen / Phenix / Sahli** (from owner evidence): fast
  per-user working state (last company, window/grid state) is
  expected to just be there on reopen; the storage mechanism is
  not visible and is not copied.

Chosen ShouTech design: two database homes by scope, one row
shape (`scope, owner_key, pref_key, value_json, updated_utc`).

## Inventory before / after

| Preference | Before | After | Scope |
|---|---|---|---|
| Language/direction, theme/accent, fonts/sizes, currency, formats, warnings, behavior, print copies, quick access, recent companies/items/documents, last tab, chart options, main-window size/state, remembered username, hide-username, auto-open last company, EULA acknowledgement, company DB provider hint | `Settings/userprefs.json` | System DB `usrpref` row (+ mirror in open company DB) | User-global (Windows user) |
| Window geometry/size/maximized per window, report/grid column layout (visibility/order/width), grid sort, named window values (panes, tabs, dashboard facts, recycle-bin place, grid search column/filter, info properties, tax-watch state), last report start options | `Settings/{company}_{user}.prefs.json` | Company DB `user_preferences` (migration 218), keyed by user; system DB before a company opens or for another company's bag | User + company (defaults bag under user) |
| Search-window size | `Settings/serwin.json` | System DB `serwin` row | User-global/device |
| Cash-drawer printer choice | `Settings/pos-settings.json` | System DB `pos.cashDrawer` row | Device/user |
| Company options, print settings, POS settings, tax settings | Already company DB tables | Unchanged | Company |
| Designs (print/barcode templates) | `Settings/Designs` files | Unchanged here — company data, owned by the backup-completeness work | Company |
| License, device id, backup/export keys, message secrets, PG vendor password | Protected files in Settings | Unchanged — secrets, never preferences | Secret store |

## Bootstrap problem and answer

Language/theme/last company are needed before a company or user
is chosen, so they cannot live only in a company database. The
system database (`Database/system.db`, SQLite, beside the
company databases) holds bootstrap/global preferences keyed by
Windows user. Company+user state lives in the company database
so it travels with the company backup and restores on a clean
device; a bag belonging to a different company than the open one
is kept in the system database, never leaked into the wrong
company's database. On save, the global preference document is
also mirrored into the open company database.

Window position: size and maximized state are restored from the
database, clamped to the work area, and every window still
opens screen-centred (owner rule 2026-12-30) — a saved position
from another device/screen set can never strand a window
off-screen. Reset lives in Options (geometry/layouts/all) and
the full settings reset, which now deletes the database rows
plus any not-yet-migrated legacy files.

## Migration

Legacy `userprefs.json`, `{company}_{user}.prefs.json`,
`serwin.json` and `pos-settings.json` are read once, stored in
the database, and archived beside themselves as
`*.migrated.bak` — never silently deleted, never written again.
When the database already holds a value it wins. Migration 218
creates `user_preferences` in SQLite and PostgreSQL company
databases (218 because 217 is taken by the parallel
source-linked installments work); a runtime create-if-missing
guard keeps a not-yet-migrated company database working.

## Guards

`tests/Kern.Tests/PrefDbT.cs`: system-DB round trip, legacy
file migrates once and is archived with the database value
winning afterwards, and a source guard that the four former
file stores contain no `File.WriteAllText` and do use `PrefDb`,
plus migration 218 present for both providers.
