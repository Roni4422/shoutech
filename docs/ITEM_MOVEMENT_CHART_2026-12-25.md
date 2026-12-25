# Item movement chart (مخطط حركة مادة) — 2026-12-25

Man's live defect: the window opened small with a lone year field
(2026), no item choice, and a table — its name is a chart/graph.

## Comparison (purpose / fields / actions / workflow)

| Aspect | Al-Ameen item movement | Odoo forecast/graph | Phenix-style conditions | ShouTech now |
|---|---|---|---|---|
| Purpose | Movement conditions per item/warehouse/period/unit with running balance and average cost | Graph + table together, on-hand/incoming/outgoing/forecast | Rich condition tabs, operation families checked | Graph above monthly table, series check boxes |
| Item choice | Item condition field | Product context | Search field | Self-searching multi-part item field, Enter/F9 picker |
| Period | From/to dates | Date range | From/to per tab | From/to stacked, year shortcut |
| Scope | Warehouse, unit | Warehouse/location | Warehouse/class | Warehouse + unit (equivalent conversion) |
| Series | Movement types | In/out/forecast | Operation families | Sale, purchase, both together, sales/purchase returns, stock in/out, transfers, adjustments, offers (QUO), sales orders (SO), purchase orders (PO), stock balance, average price, value |
| Output | Table/print | Graph + table | Table/print | Bar/line graph + monthly table, central Preview/Print/Export, options persisted per user |

Benchmarks are functional reference only; layout and identity are
ShouTech's own. Offers/orders never move stock, so they are separate
series and never enter the running balance. The balance includes the
opening balance before the period. Quantities are base-unit; a chosen
unit converts by its equivalent (المعادل), average price inversely,
value unchanged.

## Verification owed

Windows run: open the chart, search an item (multi-part), toggle
series, switch bar/line, change warehouse/unit/dates, print/export.
