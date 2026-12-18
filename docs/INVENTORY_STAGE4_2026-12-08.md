# Stage 4 — Inventory/warehouse cycle review + develop (2026-12-08)

Branch: `reduce-latest-2026-12-04` only. Per Man's corrected rule,
`reduce` is synchronized only when all stages are complete, then CI
runs on `reduce`, then Man downloads and checks visually.
`reduce-v2` untouched.
Scope: materials/units/equivalents (المعادل vs the first unit),
service/non-stock material never stock, warehouses, transfers,
adjustments, stocktaking, batches/serials, reorder alerts,
valuation/stock reports, stock entry/exit with no GL.
Method: audit current code first, compare against the benchmark set,
build/fix the real gaps found.

## Audit verdict

Already complete and proven in code: material card with units grid
(equivalent vs the FIRST/base unit; stock kept in base units,
line qty × equivalent, price restated per base unit — one rule in
`StkPost`/`UnitEquivalents`), service flag/type kept in agreement on
the card, warehouses with active/inactive guard, two-sided transfers
(value conserved exactly, batches/serials keep identity), delta-based
stocktaking/adjustment through the one valuation engine, batch/serial
allocation with FEFO/FIFO and expiry, cost methods
(weighted average/FIFO/LIFO/standard/last purchase) with layers and
recalculate-costs, stock reservation with free-stock protection,
reorder/min/max warnings governed by Options, shortage and stock
balance/valuation reports excluding service materials, and stock
entry/exit documents posting stock only (no journal, no party effect).

Gaps found and fixed in this stage:

1. **The service-material rule was not enforced at the one stock
   choke point.** Invoice/order/manufacturing paths checked
   stockable first, and count/transfer checked the flags, but
   `StockValuationEngine.Apply` itself — the single writer every
   stock path passes through — accepted a service/non-stock
   material, and a legacy row typed `Service` with inconsistent
   stocked flags passed the count/transfer pre-check. Such a
   movement created real stock for a material that must never be
   stock (owner rule, 2026-11-17). The engine now refuses it with
   the new cataloged error INV-6020 (all four languages), the
   count/transfer pre-check honors the Service type too, and the
   stock balance/shortage reports exclude the legacy Service type
   like they already excluded the flags.
2. **The shortage (reorder) list ignored reserved stock.** Its own
   contract says "available quantity, never counting reserved
   stock", and the stock-balance REORDER state already subtracts
   reservations, but the shortage query compared gross
   `available_qty` to the minimum — a material with 10 on hand,
   6 reserved and minimum 5 never appeared. It now compares and
   reports free stock (`available - reserved`), so the needed
   quantity and its value are computed on free stock too.

Remaining named gaps: `reorder_qty` semantics are split (warning
threshold and info-window reorder point vs planning demand
quantity) and `safety_stock` is stored but not yet an alert input —
left for a deliberate definition rather than redefining silently;
no per-warehouse minimum levels (minimum is per material).

## Comparison table (inventory/warehouse cycle)

| Dimension | Microsoft Dynamics 365 BC/Finance + Excel/Win11 | SAP Business One / Oracle NetSuite | QuickBooks / Xero / Sage / Zoho Books | ERPNext / Odoo | Al-Ameen V10 / Phenix v10 / Sahli Soft | ShouTech (this stage) |
|---|---|---|---|---|---|---|
| Purpose | Item ledger, locations, bins, planning | Enterprise inventory, warehouses, batches/serials | SMB stock tracking, low-stock alerts | Stock ledger, warehouses, batch/serial, reorder | Strong Arabic material/warehouse windows (Al-Ameen), complete fields/tools (Phenix), flexible reports (Sahli) | Same full inventory cycle, offline-first desktop, Arabic RTL + 3 more languages |
| Fields | Item, unit of measure conversions, reorder point, safety stock | Item master, UoM, min/max, batch/serial flags | SKU, qty on hand, reorder point | Item, UoM conversion, reorder level/qty, batch/serial | Rich material card, units with equivalent, min/max/reorder | Material card persisted fully; equivalent vs first unit; min/max/reorder/safety, batch/serial/expiry flags |
| Grid/schedule columns | Excel-like item journal, totals, freeze panes | Inventory posting grids with warehouse/batch columns | Simple stock tables | Stock entry line grid with warehouse/batch | Excel-like schedules, totals row, zebra | Schedule grids, Enter-horizontal, base-unit conversion per line; reports on free stock |
| Actions/buttons | Post, transfer, physical inventory, adjust | Goods issue/receipt, transfer, count | Adjust quantity, low-stock list | Stock entry, reconciliation, transfer | Essential buttons, More menu | Bottom essential buttons; transfer/count/adjust permission-gated with audit |
| Workflow | Reservation, planning, cycle counting | Batch/serial traceability, approvals | Manual adjustment | Reservation, batch expiry, stock reconciliation | Approvals with audit | Reservation with free-stock guard, FEFO/FIFO batch/serial, delta count, value-conserving transfer |
| Options | Posting setup, locations, costing method | Valuation method, negative-stock rules | Inventory settings | Valuation (FIFO/moving avg), negative stock toggle | Deep options governing windows | Options govern warnings (min/max/reorder/negative), cost method per material, cataloged errors in 4 languages |
| Posting/reports | Inventory valuation, availability by location | Stock audit, batch/serial reports | Inventory valuation summary, low stock | Stock balance, ledger, projected qty | Arabic stock reports, flexible print designs | Valuation from engine balances/layers, shortage list on free stock, service materials never in stock or stock reports (INV-6020) |

Adopted pattern: the benchmark rule that non-inventory/service
items cannot enter the stock ledger (Dynamics item type Service,
SAP non-inventory item, ERPNext maintain-stock off) enforced at the
single ledger writer rather than per window, and reorder/shortage
computed on free (unreserved) stock as in Dynamics/ERPNext
availability.

## Built in this stage

- `StockValuationEngine.Apply` refuses service/non-stock materials
  (flags or legacy `item_type = Service`) with cataloged INV-6020,
  added to the error catalog in Arabic, English, French, Turkish.
- Count/transfer material pre-check (`EnsureMaterialExists`) honors
  the Service item type on SQLite and PostgreSQL.
- Shortage list compares/reports free stock
  (`available_qty - reserved_qty`); shortage and stock-balance
  reports also exclude legacy Service-type materials.
- Regression coverage: StkRv harness checks (engine refusal for
  service and legacy Service type, shortage on free stock, report
  exclusions) and a Kern.Tests fact
  (`ServiceMaterial_EngineRefusesStockMovement_Inv6020`).
- No schema change, no migration needed: existing columns only.

## Gates (this machine)

- App build: 0 errors / 0 warnings. Kern.Tests build: 0/0
  (execution on Windows owed).
- StkRv harness: 34 PASS / 0 FAIL (5 new stage-4 checks).
- RTL audit: 212 windows, 0 pins. No migrations touched.
  `git diff --check` clean. FILE_INDEX regeneration produces only
  the automated source-commit refresh churn; the repository-index
  workflow refreshes it after push (the `[skip ci]` chore pattern
  of stages 1–3).
- Pre-existing unrelated audit failure on this branch, not
  introduced here: errcheck (2 silent catches in grid behaviors,
  same as stage 3).

## Still owed

Windows pull/rebuild of `reduce latest`, visual click-through
Arabic/English, Kern.Tests execution, printer checks, live
PostgreSQL run. Synchronization to `reduce` only after all stages
complete, then CI on `reduce`, then Man's download and visual check.

Next stage: Stage 5 — POS cycle review + develop.
