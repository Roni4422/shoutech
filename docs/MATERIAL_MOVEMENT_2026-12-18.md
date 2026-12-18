# Material Movement window (حركة مادة) — 2026-12-18

Owner directive: requestable ANYWHERE a material appears via right-mouse;
table shows ALL movements on that material; from-date/to-date plus
operation filters (sales / purchases / both / purchase returns / sales
returns / …), DEFAULT everything. Phenix pattern: many filters in small
tabs above the fields, each tab with several filters/search fields and
date from-to. No Items-group filter field (owner 2026-12-18 10:14 —
not essential in most windows); class/material/date/type filters only.

## Comparison (functional reference only, ShouTech identity)

| Aspect | Phenix / Al-Ameen (owner-described) | ERPNext Stock Ledger | Odoo Moves Analysis | ShouTech before | ShouTech now |
|---|---|---|---|---|---|
| Entry | Right-mouse on material anywhere | Item dashboard / report menu | Product form moves history | Ribbon/report + a few windows | Central right-mouse item (BaseWin menu + central grid menu) wherever a material is the current selection or a grid row carries a material code/id; opens preset to that material |
| Filter layout | Small tabs above fields, each tab several filters + date from-to | Flat filter bar (item, warehouse, dates, voucher) | Search bar facets (incoming/outgoing/internal, date ranges) | Flat 6 filters | 3 small filter tabs (Operation / Document / Material), each with its own filters/search + date from-to; ranges intersect |
| Operation types | Sales/purchases/both/returns/etc., default all | Voucher type single choice | Incoming/outgoing/internal facets | Single-choice type, missing ENT/EXT/OPN/TRN/CNT | Checkboxes per operation family (sales+POS, purchases, sales returns, purchase returns, stock in+opening, stock out, transfers, adjustments+count), ALL checked by default; unchecking narrows; none checked = no rows (honest) |
| Columns | Date/document/type/warehouse/qty/balance/price | Posting date, voucher, qty in/out, running balance, valuation rate, party | Date, reference, from/to, qty, unit, status, value | Date/type/doc/warehouse/material/qty in/out/avg cost/value/balance/note | + unit, unit price, party, cost center, user; running balance per warehouse+material in first-unit (base) quantity |
| Service / non-stock | Sellable/purchasable, never stock | Non-stock items excluded from stock ledger | Service products have no moves | Invisible (stocked-only query) | Shown from posted sales/purchase documents (sales, POS, returns, purchases) with qty in/out, unit, price — balance left blank, never invented |
| Drill-down | Open source document | Every row links to source voucher | Reference opens transfer | None | Double-click / Enter opens the source invoice/document window (POS rows open via invoice kind mapping guard) |
| Print | Design choice | Print formats | — | Preview/Print + design dropdown (RptBase) | Unchanged, inherited: Preview, Print with design dropdown, Refresh re-queries |
| Volume | — | Paged report | Paged list | Unbounded query | Async query, row cap (5000) applied after running-balance computation, virtualized grid |
| Opening size | Full window (owner 2026-12-18 10:15, بكامل النافذة like warehouse stock count) | — | — | 1040×620, 50% cap | Full work-area bounds at first open (cap-exempt, trimmed to work area), minimum stays cap-safe, geometry key bumped so old small saved size cannot override |

Sources: ERPNext stock ledger field/report descriptions
(docs.frappe.io, deepwiki frappe/erpnext-14 stock ledger entry);
Odoo Moves Analysis documentation (odoo.com saas-19.4) and stock
valuation dashboard (saas-18.2). Phenix/Al-Ameen behaviour is
owner-described in the directive; no copied text or layout.

## Semantics locked by this change

- Default = everything: every operation checkbox starts checked, so
  the first load is all movements in the date range.
- Quantities and running balance are in the material's FIRST (base)
  unit — stock postings already convert qty × equivalent(unit);
  the Unit column shows the transacted document-line unit when
  known, else the first/default unit, and Unit Price is the
  transacted price for that unit (service rows: line qty/unit/price
  exactly as entered). Units per material are unlimited (UnitsJson);
  nothing here caps them.
- Service/non-stock rows come from posted documents only; their
  Balance cell is empty (no stock exists to balance).
- Date ranges on the three tabs intersect (latest from, earliest to);
  empty tab dates do not bound.
- Right-mouse entry resolves the material from the window's
  IInfoContextProvider selection, else the central InfoContextHub
  selection, else (grid menu) the clicked row's MaterialCode/
  MaterialId. Windows that publish no material selection and whose
  rows carry no material code get no dead menu item.
