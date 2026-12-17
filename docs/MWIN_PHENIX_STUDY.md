# MWin vs Phenix main window — comparison study

Evidence: owner photo 2026-12-02 (Phenix Accounting System main
window, Arabic RTL). Functional benchmark only: menu classes,
toolbar actions, company/user identity, clock, alerts, recycle bin.
ShouTech keeps its own form: one native ribbon menu bar, text-only
quick bar beneath it (owner directive 2026-12-02 — no icons), central
Win11 styling, whole-window RTL mirroring in Arabic.

## Menu bar (ribbon tabs) vs Phenix menu classes

| Phenix menu (photo) | ShouTech ribbon tab | Verdict |
|---|---|---|
| المستودعات (warehouses) | Inventory (cards, barcode, movements, material reports) | Covered, deeper |
| الحسابات (accounts) | Accounts (chart, tax, currencies, reports, statements) | Covered, deeper |
| الفواتير (invoices) | Invoices + Bonds (vouchers, cheques) | Covered |
| نقاط المبيع (POS) | Point of Sale | Covered |
| طلبيات (orders) | Orders | Covered |
| عميل (customer) | Customers (+ CRM) | Covered |
| مندوب (sales rep) | Sales Representative | Covered |
| التصنيع (manufacturing) | Manufacturing (incl. work centers, job cards) | Covered |
| البنوك (banks) | Banks | Covered |
| تقارير (reports) | Reports | Covered |
| أدوات / أدوات أخرى (tools) | Tools (incl. Other Tools group) | Covered |
| عرض (view) | View (trees, info window, data exchange) | Covered |
| خيارات الخروج (exit options) | Exit (lock, switch company, exit) | Covered |
| مساعدة (help) | Help (updates, instructions, support, license) | Covered |
| — | File, HR | ShouTech superset |

Gap found and fixed: the HR tab header was missing from the central
ribbon-tab localization map (`UiLoczr.RibbonTabKeys`), so it stayed
"HR" in Arabic. `TabHR → Menu.HR` is now mapped.

## Quick bar vs Phenix toolbar

Phenix toolbar (photo): material card, chart of accounts, ledger,
journal, journal voucher, customer card, customer statement,
customer overview, backup, info window, suggestions.

ShouTech quick bar before: dashboard, sales invoice, POS, journal
voucher, receipt voucher, material tree, customer card, sales order,
receipt cheque, banks, reports, recycle bin, accent picker.

Built now (real windows, same routers as the ribbon): material card,
chart of accounts, general ledger, general journal, customer
statement, customer balances (the overview equivalent), backup
(opens `BkpWin`), info window (`InfoWin.ShowLast`), suggestions.
Routes are logically grouped with separators; the panel wraps
(`WrapPanel`, strip `MinHeight` 38) so narrow windows wrap instead
of clipping routes. The license navigation notice now applies to
quick routes as it does to ribbon clicks. Icons stay removed per
the owner's text-only directive; the accent swatch remains a color
display, not an icon.

## Identity, clock, alerts

Phenix shows company + user in a side panel, a large clock, a
recycle-bin shortcut, and an alerts area with a backup reminder.

ShouTech status bar already carried company, user, database, trial
days, optional Hijri date, and the recycle bin (live count in the
tooltip). Built now:

- Status labels are localized (`POS.StatusCompany/User/Database`)
  instead of hardcoded English.
- The database item also shows the provider (SQLite/PostgreSQL)
  from `ShellContext.ActiveDatabaseProvider`.
- Gregorian date + live clock are bound (`MainShVM.CurrentDate` /
  `CurrentTime`, refreshed by the existing 1-second timer); the
  optional Hijri date stays governed by Options.
- A backup alert item reads the real backup store
  (`AppHost.Backup.ListBackups`): it shows the localized
  no-backup-yet message when the company has no backups and the
  stale warning when the newest backup is more than 7 days old —
  the same rule Options and the self-check use. It refreshes on
  shell load, language change, company switch, and backup-window
  close. No fake alerts: a fresh backup hides it.

## Recorded gaps (not built, no fake entries)

- Phenix live-support section: ShouTech has Help → Technical
  support and Suggestions windows, but no live-chat service;
  building one needs a support backend decision.
- Dedicated customer-overview window: Phenix's لمحة عن عميل maps to
  ShouTech's customer balances + statement + party search; there is
  no separate overview window.
- Phenix side panel / branding: not copied; ShouTech identity lives
  in the status bar and window title by its own design.

## Verification

ShellFixHarness census updated: one menu bar, expanded quick-route
set, wrap behavior, localized identity + provider + clock + backup
alert presence, HR tab localization. Windows Arabic/English visual
check remains owed (WPF cannot run on the build machine).
