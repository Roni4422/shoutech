# Report options research — 2026-12-25

Man: pre-report windows were very poor in filters; alternative —
merge options into the top section of the report itself, no first
window on request; if a dialog, vertical taller than wide with
sections side by side.

## Comparison

| Aspect | Al-Ameen V10 | Odoo | ERPNext | Phenix |
|---|---|---|---|---|
| Entry | Conditions window first, then Preview/Print/Export | Report/list opens directly, search bar on top | Report opens directly, filter row on top | Report window with filter tabs/fields |
| Richness | Very rich per-report conditions (account, customer, cost center, contra, level, dates, price/policy, posted/unposted, sources) | Preconfigured + custom filters, group by, favorites in top dropdown | Standard + custom filters per report, saved views | Many fields per window, tabs by purpose |
| After running | Option List panel in viewer, Apply; some conditions only in first window | Facets stay visible/removable on top | Filters stay on top, re-run | Fields stay in window |
| Weakness | Extra window before seeing anything; split conditions (some only first, some in panel) | Custom-filter builder can overwhelm; report-specific conditions less deep | Filter row can crowd; advanced conditions uneven | Dense windows, steep learning |

Sources: Al-Ameen docs (Ledger, Balance Sheet, Materials Profits
report pages, docs.alameensoft.com), Odoo search/filter/group docs.

## Chosen for ShouTech (hybrid, own identity)

1. Report opens directly — no first options window (Odoo/ERPNext).
2. Rich filters merged into the top section, grouped side by side
   in purpose sections: Main / Period / Values / Sources / Search
   (Al-Ameen richness, Phenix tabs).
3. Every report by name/purpose: its own filters plus the common
   rich set its columns support — multi-part search over related
   data, unit, price from/to, quantity from/to, stagnation days,
   source checkboxes (purchases / sales / returns / stock in /
   stock out). Values really filter; totals recompute.
4. Options button opens the same fields in a vertical dialog,
   taller than wide, sections side by side — advanced path only.
5. From/to pairs always on one row; labels localized in 4
   languages, no raw keys; header filter combos work.

## Start-window professional pass (Man, later 2026-12-25)

Man: fix the start windows of the reports that need start
windows; every report that has a start window must have a
professional one, compared with the global programs.

Audit: only the final statements (operating, trading, income
statement, balance sheet) open options-first; all 95 RptBase
reports share the same central options/start window, so fixing
that one window fixes every report that has one. Direct-open
reports keep the hybrid above — no new first window was added
where Man removed it.

Compared and adopted, in ShouTech's own form:
- Al-Ameen conditions window: purpose header, rich grouped
  conditions, Preview/Print from the conditions window, saved
  options reopened next time.
- Dynamics request page: SaveValues (last options remembered
  per company/user/report), From <= To validation in the
  dialog before running, defaults reset.
- Odoo/ERPNext: period presets (today / this month / this
  year / all dates), filters stay visible and editable.
- Cancel restores the exact pre-dialog values and editing in
  the dialog never re-queries behind it (both were defects:
  check/choice/date changes refreshed the hidden report and
  Cancel kept the edits).
- Size fits the report's own fields inside the work area
  instead of a fixed 820x920 for every report; central theme
  brushes, report title + hint, first field focused, Enter
  runs, inline localized validation error.
- Buttons: Run / Preview / Print / Close, Reset defaults at
  the start side. No More, no New/Edit/Delete/Cancel row.
