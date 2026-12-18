# Warehouse Inventory (جرد المستودعات) — research & comparison, 2026-12-18

Man's direction (2026-12-18 10:07): this is a very important window; Phenix
filters from many top fields — by units, most-sold, clicking table headers,
many filters. The window must open filling the full bounds of the main
window, never freeze, and clicking a material opens Material Movement
(حركة مادة). Functional reference only; ShouTech keeps its own identity,
no copied text/layout.

## Sources studied

- Microsoft Dynamics 365 Supply Chain, On-hand list: filter pane by product
  and storage/tracking dimensions, add/remove filters, Dimensions dialog
  chooses which dimension columns show (saved setup), grid column-header
  dropdowns filter/sort further, quick filter above the grid, jump to
  Warehouse transactions with the same filters applied.
  https://learn.microsoft.com/en-us/dynamics365/supply-chain/inventory/inventory-on-hand-list
- Odoo Inventory reporting (Stocks/Locations/Valuation): product, unit cost,
  total value, on hand, free to use, incoming/outgoing; category sidebar;
  built-in + custom filters; group by category/type; valuation at a date;
  click through to locations/adjustment.
  https://www.odoo.com/documentation/saas-18.2/zh_CN/applications/inventory_and_mrp/inventory/warehouses_storage/reporting/stock.html
  and https://www.cybrosys.com/odoo/odoo-books/v18/inventory/reporting/
- ERPNext stock ledger/balance (GitHub): filters item, item group, brand,
  warehouse, date range, include-UOM conversion; columns balance qty,
  valuation rate, balance value, batch/serial.
  https://gitlab.nixpend.com/awad/erpnext/-/blob/707bb2052c4aed8a18e2e0151fe04577a613fbd0/erpnext/stock/report/stock_ledger/stock_ledger.py
- Al-Ameen ERP 10: stagnant materials report (group, warehouse, customer,
  account, cost center, date range, currency, price type, movement-count
  threshold, empty/zero-balance options) and most-sold panel (rank by net
  sales / quantity / profit, period, share of sales, click material opens
  its card, row menu).
  https://docs.alameensoft.com/amn10/materials/reports/inactive-materials/
  https://docs.alameensoft.com/amn10/tiles/sales/best-selling-materials/
- Phenix (public pages + Man's description): warehouse balances across
  branches, serial/expiry/batch tracking, low-stock alerts, most-moving and
  stagnant reports, many top-field filters incl. units and most-sold,
  header-click filtering. https://phenixsoft.com/ar/service/inventory
- ABC / days-of-cover practice: A = first 80% of period usage value,
  B to 95%, C the rest; days of supply = on hand / average daily sales;
  last sale date, sell-through, configurable columns.
  https://docs.anevex.com/en/docs/inventory/inv-analysis/
  https://help.thrivemetrics.com/en/articles/13945385-product-performance-report
- WPF grid practice: Excel-style header filter popup (contains/equals,
  distinct values, sort asc/desc, clear), row+column virtualization,
  async value loading, paged data sources for very large sets.
  https://github.com/hibrahimboz/virtualadgv

## Comparison table

| Capability | Dynamics | Odoo | ERPNext | Al-Ameen | Phenix (per Man) | ShouTech before | ShouTech now |
|---|---|---|---|---|---|---|---|
| Top filters: material/warehouse | yes | yes | yes | yes | yes | material, warehouse | yes, fields search themselves |
| Class (صنف) filter | dimensions | category | item group | group | yes | items group only | class filter; NO items-group top field (Man 2026-12-18 10:14: not essential in most windows, research does not prove it essential here — class is the stock classification; items group stays only as an optional hidden column) |
| Filter/convert by unit | UOM dimension | UOM | include UOM | unit | yes | no | choose any unit; qty/price converted by equivalent; unlimited units |
| Most-sold / stagnant ranking | no | filters | no | yes | yes | separate windows | ranking filter + Top N in-window |
| Date range for sales period | transactions | valuation date | yes | yes | yes | no | from/to drives sold qty/value, ABC, days cover |
| Quantity range / price range | header filters | custom filters | no | price type | many filters | stock status only | qty from/to, price basis + from/to |
| Header click sort | yes | yes | yes | — | yes | sort only | sort + header filter popup (search, values, clear) |
| Addable columns, saved per user | Dimensions (saved) | configurable | columns | options | yes | chooser, 10 columns | chooser, 27 columns, saved layout |
| Right-click row commands | transactions jump | locations/adjustment | drill | row menu | rich | generic grid menu | movement, card, filter by warehouse/class, columns, clear filters + generic |
| Click material → movement | warehouse transactions | moves | ledger | card | yes | double-click nothing | click code/name (or double-click/Enter) opens حركة مادة for the period |
| On hand / reserved / available | yes | yes | balance | balance | yes | yes | yes + min/reorder/max, shortage state |
| Valuation: avg cost, value, sale price/value | cost | yes | valuation rate | price type | yes | avg cost, value | + sale price/value, sold value |
| ABC, days cover, last sale/movement | no | partial | no | stagnant | most-moving | separate windows | optional columns |
| Barcode/brand/shelf bin | tracking dims | lot/serial | batch/serial | — | serial/expiry | no | optional columns (batch/serial stay in their windows) |
| Full main-window bounds on open | full page | full page | full page | — | — | 1040x620, 50% cap | opens at owner's full bounds every time |
| No freeze on large data | server paging | grouped queries | server report | — | — | sync choices + UI-thread query risk, unbounded rows | off-UI-thread load + choices, cancellable refresh, page-size cap + Show more, row/column virtualization |
| Service/non-stock never stock | n/a | service filter | n/a | — | — | excluded | excluded (StockedOnly), guard-tested |

## Decisions / semantics

- Balances are current book balances per warehouse; the date range is the
  sales/movement period for QtySold, sold value, ABC and days cover (it is
  not an as-of rewind — End of Period Stock remains that window).
- Net sold = SAL/POS out − SRT in, base (first) unit, from the movement
  ledger; sold value = net sold × current sale price (labelled as such in
  code); ABC by sold cost share (80/95) over the filtered set.
- Unit choice: only materials that have that unit (any of their unlimited
  units, units_json authoritative) appear; quantities divide by the unit's
  equivalent (المعادل), unit prices multiply by it, value unchanged.
- Page size default 1000 rows with a status note when truncated and a
  Show more command; All remains available. Totals cover loaded rows;
  header filtering re-totals the visible rows.
- Report buttons stay the report family set: Refresh (top, icon+word),
  Preview/Print/Close bottom, Columns/Export/Search/extra in More.

## Known gaps (not claimed)

- Incoming (open purchase orders) and batch/serial/expiry columns are not
  in this window; BatchBalWin/ExpiredWin/SerialMoveWin cover them.
- No as-of-date balance rewind here (see above).
- Windows visual/RTL/printer proof is Man's run; none claimed here.
