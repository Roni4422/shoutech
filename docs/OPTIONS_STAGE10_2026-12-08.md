# Stage 10 — Options, tools, security, licensing (2026-12-08)

Branch: `reduce-latest-2026-12-04` only. Per Man's corrected rule,
`reduce` is synchronized only when all stages are complete, then CI
runs on `reduce`, then Man downloads and checks visually.
`reduce-v2` untouched.
Scope: Options governing all windows (no dead toggles), tools,
users/permissions/RBAC, audit, recycle bin, activation/license
file (encrypted device information inside the file, not a lock
that makes it unusable elsewhere), trial 15 days / 100 journal
vouchers with the Contact us / Trial message, telemetry/backup
rules, error catalog/log/index.

## Audit verdict

Already complete and proven in code: `OptWin` sections
(general/appearance/font/numbers/behavior/warnings/defaults/
company/session/POS/layouts/printing/barcode/backup/numbering/
fiscal) with personal vs company scope stated per section;
personal options persist in `UsrPref` and govern program-wide
through central consumers (`NumFmt.Current` for qty/price/equiv
digits, grouping, zeros, rounding, date/time patterns;
`WarnGate`/`WarnEval` for every warning toggle; `SearchMatch`
word-beginnings; compact mode, animations, tooltips, auto-focus,
auto-save, confirm delete/exit through `BaseWin`; Hijri date,
closing accounts, distinguish customers, clear statement, card
code/barcode increment, price basis in their windows); company
options persist in `company_options` (migration 144, both
dialects) and are consumed at the ops-lock choke, invoice
per-line requirements, duplicate-item-name rule, expiry
FIFO strategy, invoice grouping, and unit-change price behavior;
POS/printing/barcode option sets persist through their services
and drive POS, print headers/copies/printer, and scale-barcode
parsing. `ToolsWin` is one catalog-driven home (overview health
from live stores, backup & automation settings with real
consumers, every other tool launched through the same ribbon
routes — no duplicated logic, no consumer-less settings shown).
Users/permissions/RBAC: `PermCat` catalog, `PermServ.Require/
RequireDoc` with access-denied audit logging, permission admin
and templates (`PermTplWin`), hide-username login with unique
passwords, change-password window. Audit: security audit log,
journal audit events, activity log window, access-denied and
license-blocked events. Recycle bin: `BinWin` + `RecycleBinSvc`/
`DocBinSvc` restore/purge for master data and documents with
conflict/reference guards (BIN catalog codes) and operation
logging. Activation/license: encrypted signed envelope
(`ActivationCore`, AES-GCM + RSA-PSS) carrying hashed device
fingerprint components inside the file — raw serials never
appear; binding mode is explicit in issued licenses; activation
request allowlist payload (no business data), file or online
seam, verified import installs nothing on a bad signature;
dongle → license file → online → trial → dev entitlement chain
with module gate and view-only demo derivation. Telemetry/
backup: signed check-in report (allowlisted subset only),
verdict overlay with anti-replay, daily backup upload with
server-side retention of 2 copies (owner 2026-12-30, superseding 3), offline-first (local signed
license at startup, no heartbeat/time lock). Error catalog:
numbered codes (`ErrorCodes`), localized catalogs
`Resources/Errors/{En,Ar,Fr,Tr}.json`, one-line
`AppHost.Errors.Report(code, ex, context)` stamping code + name
into `errors.log`/`log.log` in the app folder, `error-index.json`
regenerated from the catalog at startup.

Gap found and fixed in this stage — the trial was 15 days only,
with the old unlicensed wording. Man's confirmed model (the
change that had stopped at a security check; he confirmed
processing all synchronization copies without referring back):

1. **100-journal-voucher limit built.** A journal voucher is the
   collector for any accounting operation: every posted journal
   entry (status posted or reversed, reversal entries included;
   drafts excluded) counts once — each cash-journal line posts
   as its own entry, so it counts once too.
   `TrialDbStore.CountJournalVouchers[Async]` counts the open
   company's entries (code or companies-registry GUID, CAST-safe
   on SQLite and PostgreSQL, parameterized). The used count is
   stored in the signed, encrypted, device-bound trial payload
   and merges monotonically (maximum wins across the three
   copies and the live count), so deleting entries or a copy
   never buys vouchers back. The trial expires at 15 days or
   100 vouchers, whichever comes first: at the startup gate, on
   entitlement refresh, and in-session — `EnsureCanWrite`
   re-evaluates a live trial against the posted-journal count
   so the crossing write is refused with LIC-8010. License
   window shows vouchers used of 100 beside days left.
2. **Startup message corrected.** After the splash, when neither
   dongle nor license file is found, the message says exactly
   that and that the program will run a trial of 15 days or 100
   journal vouchers, with two buttons: **Contact us** first
   (opens the license window — activation request / license
   import, the vendor contact path) and **Trial** second. An
   expired trial offers Contact us or Close, data preserved.
   New keys `License.ContactUs/TrialButton/TrialVouchersUsed`
   and updated `UnlicensedMessage/TrialExpiredMessage` in
   en/ar/fr/tr; LIC-8010 message updated in all four error
   catalogs. RTL through the existing central window direction.
3. **Harness leg 10b** (`tools/LicT`): 99 vouchers active with 1
   left, 100th expires with LIC-8010 inside the 15 days, signed
   count monotonic when the live count drops to 0, expired
   snapshot cannot write.

No schema change, no migration (the count rides the existing
signed trial payload and `trial_state` copy). No posting change.

Remaining named gaps (unchanged): write-gate coverage is the
existing service seam (Accounting/Inventory/Backup call
`EnsureCanWrite`); windows that write through other paths rely
on the startup gate + demo derivation — widening that seam is
cross-cutting and was not smuggled into this stage. Dongle
module enforcement remains postponed by Man until ribbon
windows finish. Online activation/check-in need the vendor
server (local file path works now). Pre-existing, out of scope:
`tools/errcheck.py` fails on two intentional fallback catches
(`GridSearchBehavior.cs:223`, `GridSortBehavior.cs:164`, queued
for Stage 11) and `tools/engcheck.py` catalog drift — both
verified identical on the clean tree before this stage (this
stage only adds its three keys to all four catalogs).

Stage 11 title-bar rules (Man, 2026-12-08, reiterated during
this stage): custom-drawn title bars are cancelled. MWin and
all windows use the native Windows title bar and caption buttons
only from Windows libraries, never custom-drawn; buttons follow
the language direction, window title on the opposite side,
centrally — Arabic RTL, en/fr/tr LTR. All windows except the
startup windows have minimize/maximize/close; startup windows
(splash/company/login/setup) have close only.

## Comparison table (options/tools/security/licensing)

| Dimension | Microsoft Dynamics 365 BC/Finance + Excel/Win11 | SAP Business One / Oracle NetSuite | QuickBooks / Xero / Sage / Zoho Books | ERPNext / Odoo | Al-Ameen V10 / Phenix v10 / Sahli Soft | ShouTech (this stage) |
|---|---|---|---|---|---|---|
| Purpose | Company/personal setup, permission sets, audit log | General settings, authorizations, license administration | Company settings, user roles, audit log/activity | System settings, role permissions, audit trail | Options window governing all windows, services/tools, users & permissions | One Options window (personal + company scope) governing all windows; one Tools home; RBAC + audit + recycle bin |
| Fields | Setup fields per area, number formats | Company details, posting periods, authorizations | Preferences, user access levels | Settings doctypes, role rights per doctype | Deep option fields per window family | Language/currency/accent/font/numbers/warnings/defaults/company locks & requirements/POS/printing/barcode/backup/numbering/fiscal |
| Grid/schedule columns | Permission-set and audit grids | Authorization matrix | User list, activity log | Permission matrix, document audit | User/permission grids, activity lists | Permission catalog + templates, activity/security audit, recycle-bin schedule with restore/purge |
| Actions/buttons | Save setup, assign permissions | Authorize, license refresh | Invite users, view audit | Save settings, assign roles | Save options, open tools/services | Bottom essential buttons; Tools cards launch the real windows; Contact us / Trial at the license gate |
| Workflow | Setup → permissions → audit review | Settings → authorizations → license check | Preferences → roles → activity review | Settings → roles → audit | Options → tools → users/permissions | Options govern live consumers program-wide; tools launch real routes; trial/activation gate at startup |
| Options | Personalization vs company setup split | Company vs user settings | Company vs user preferences | Global vs user settings | File-manager (company) vs program options | Personal (`UsrPref`) vs company (`company_options`) scope stated per section; no dead toggles |
| Posting/reports | Audit log reads posted changes | Change log on documents | Audit log report | Version/audit trail per document | Activity and error reports | Security/journal audit events, access-denied log, numbered error catalog + log/index, license/trial status in License window |
| Licensing/trial | Subscription licensing, trial tenants | License file + hardware key options | Subscription seats, trial period | Open-source / subscription modules | Dongle/license file, demo limits | Dongle → encrypted license file (device info inside, explicit binding) → online → trial 15 days or 100 journal vouchers → view-only demo; Contact us first, Trial second |

Adopted pattern: Microsoft's personal-vs-company setup split and
permission sets, SAP's explicit license administration, ERPNext/
Odoo role rights, Al-Ameen's simple strong options and
file-manager company settings, Phenix's completeness of options
and tools, Sahli flexibility — synthesized as ShouTech's own
Options/Tools windows, RBAC catalog, and signed trial/activation
model. No protected windows, text, or code copied.

## Built in this stage

- `app/SvcApp/Trial.cs`: `JournalVouchersUsed` in the signed
  payload, `TrialJournalVoucherLimit = 100`, monotonic merge,
  expiry at days-or-vouchers, `TrialDbStore` posted-journal
  count (sync + async, both dialects), provider count seam.
- `app/SvcApp/Entitlements.cs`: trial evaluation/start fed by
  the live voucher count; in-session `EnsureCanWrite` trial
  re-evaluation (LIC-8010 on the crossing write).
- `app/Views/UnlW.cs` + `app/SvcApp/LicenseGate.cs`: neither-
  dongle-nor-license-file message, 15 days or 100 journal
  vouchers, Contact us first / Trial second.
- `app/Views/LicenseWin.cs`: vouchers used of 100 in trial info.
- Lang keys + LIC-8010 message in en/ar/fr/tr (JSON validated).
- `tools/LicT/Program.cs`: leg 10b voucher-limit checks.
- No schema change, no migration. No posting change.

## Gates

- App build `ShouTech.ERP.csproj`: 0 errors / 0 warnings.
- `tests/Kern.Tests` build: 0 errors / 0 warnings.
- `tools/LicT` harness build: 0/0 (net10.0-windows; execution
  needs Windows — Windows proof owed, as every stage).
- `tools/errcheck.py` / `tools/engcheck.py`: pre-existing
  failures only, verified against the clean tree (see above).
- Migrator: not applicable (no schema change).
- FILE_INDEX refreshed; `git diff --check` clean.
- Windows proof owed: pull, rebuild, unlicensed message
  (Contact us / Trial, Arabic RTL + English), trial voucher
  count in License window, Kern.Tests + LicT execution, live
  PostgreSQL voucher count.
