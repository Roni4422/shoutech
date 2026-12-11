# Warehouse bins, putaway, goods in transit — comparison and choice

Microsoft-friend review item 5. Researched 2026-12-11; original
ShouTech implementation, no copied code or text.

## Compared

| Aspect | Dynamics 365 Business Central | ERPNext | Odoo | ShouTech choice |
|---|---|---|---|---|
| Bin model | Bins inside a location; Bin Mandatory tier per location; directed put-away/pick is the top tier | Warehouse tree (room/row/shelf/bin as nested warehouses) | Hierarchical internal locations | Bins as optional sub-locations of a warehouse (zone/aisle/rack/shelf/bin), `bin_mandatory` per warehouse — a warehouse without bins keeps working unchanged |
| Putaway | Default/fixed bin per item/variant/UoM; directed rules with bin ranking/capacity | Putaway rule: item + warehouse to target location, capacity, priority; receipt split by capacity | Rule on product or category, arrives-in to store-to; most specific wins | Rule on material, category, or group; specificity material > category > group, then priority, skipping full bins; warehouse default bin fallback |
| Capacity | Bin capacity in directed warehousing | Rule/location capacity stops suggestion when full | Storage-category capacity | Bin capacity + optional rule capacity, enforced on putaway and in suggestion |
| In transit | In-transit location buffers transfer orders; stock owned, cannot be reserved/picked/sold | Material Transfer "Add to Transit" into a Transit warehouse, ended at destination | Transit location between warehouses | `stock_in_transit` custody record: Shipped / PartiallyReceived / Received / Cancelled, partial receipt, cancel returns to source bin; never sellable from either side |
| Ledger | Bin contents under item ledger | Stock ledger per warehouse node | Moves history per location | `bin_stock_balances` + `bin_stock_movements` under the warehouse stock ledger; bin moves never change warehouse totals |

## Implemented (migration 166, SQLite + PostgreSQL)

- `warehouse_bins`, `bin_stock_balances`, `bin_stock_movements`,
  `putaway_rules`, `stock_in_transit`, `warehouses.bin_mandatory`,
  permissions `INV.BIN.VIEW` / `INV.BIN.MANAGE`.
- Central service `WarehouseBins` (`src/Infra/BinSvc.cs`): create/list
  bins, putaway suggestion, putaway/pick/bin-move with balance and
  capacity guards, ship/receive/cancel in transit, bin-mandatory
  gate. All inside the caller's transaction; service/non-stock
  materials refused (INV-6020); errors INV-6023..6028 in the catalog
  in four languages.
- UI: `WhBinWin` from the warehouse card (Bins button), family shape
  (form, schedule, bottom buttons), bins grid + open in-transit grid,
  four languages, RTL follows the window.
- Evidence: `tools/WhBinT` harness 26/26 on a freshly migrated
  SQLite database (schema through 166, rerun no-op); xUnit
  `WhBinT` scenarios compile for Windows CI; app + tests Release
  builds 0 warnings / 0 errors; migration bundle + checksum manifest
  verified (319).

## Honest gaps

- Receipt/invoice posting does not yet auto-putaway into the
  suggested bin, and picks are not yet bin-directed from sales/POS;
  the service and gate exist, the posting integration is the next
  step. Warehouse totals remain the stock engine's authority.
- No bin-level reservation or FEFO-by-bin yet.
- PostgreSQL 166 not run live here; Windows visual/RTL proof owed.

## Posting integration (2026-12-11)
InvRepo.Post applies bin effects inside the posting transaction via
BinRepo.ApplyPostingEffects: purchase/sales-return/stock-in/opening
put away into the suggested bin; sales/POS/purchase-return/stock-out
pick directed from fullest bins, splitting across bins. No-bin
warehouses untouched unless bin-mandatory (posting refused).
Service/non-stock lines never touch bins. Legacy un-binned shortfall
in non-mandatory warehouses stays un-binned.

## FEFO lots + bin-level reservation (2026-12-11, migration 171)

Compared Dynamics 365 Business Central directed pick, ERPNext stock
reservation, Odoo FEFO/FIFO removal strategies; adapted as ShouTech's
own. `bin_stock_lots` is the batch/expiry sub-ledger of
`bin_stock_balances` (untracked stock = empty-batch lot, no expiry,
picked last; pre-171 balances backfilled as untracked lots).
`bin_reservations` is the bin-level hold ledger under the
warehouse-level `stock_reservations` (139): owner kind/id/line, bin,
material, lot, consumed/released quantities, Active /
PartiallyConsumed / Consumed / Released.

- Receipt posting carries the line's batch/expiry capture into FEFO
  lots in the suggested bin; issue posting picks directed FEFO across
  bins (earliest expiry first), splitting across lots/bins.
- Sales-order reservation syncs its bin hold inside the same
  transaction on reserve, fulfilment consumption, reconcile,
  reversal restore and cancel/close release
  (`StockReservations` -> `WarehouseBins.SyncBinReservationAsync`).
  Growth allocates FEFO from free lot quantity; shrinkage releases
  latest-expiry holds first. Partial bin holds are normal.
- Reserved bin quantity is not pickable by other documents: directed
  pick, direct bin pick, bin move and in-transit ship all refuse or
  skip other owners' holds (INV-6029); the owning document picks
  against its hold and consumes it. Service/non-stock materials
  never enter lots or holds (INV-6020). New errors INV-6029/6030 in
  the catalog in four languages.
- PostgreSQL lot/reservation rows are locked `FOR UPDATE` inside the
  caller's transaction; SQLite serializes on the write transaction.

Honest gaps:

- Delivery-note fulfilment (commercial-document path) does not itself
  pick bins; its reservation consumption syncs/releases the bin hold,
  but the bin balance is only decremented by invoice/POS/stock-out
  posting through `BinRepo`. A sales invoice posted through InvRepo
  has no sales-order linkage, so it cannot consume that order's bin
  hold by identity; the hold is released by the reservation
  reconcile after fulfilment.
- A receipt does not top up existing orders' bin holds until the
  order reservation is re-run/reconciled.
- Bin quantities follow the posting line's unit basis (pre-existing),
  while warehouse reservations are base units; with a unit factor
  other than 1 the bin hold quantity basis can differ.
- In-transit ship/receive does not carry batch/expiry identity; the
  received quantity lands in the untracked lot.
- No bin-reservation UI yet (service + posting integration only);
  PostgreSQL 171 not run live here; Windows visual/RTL proof owed.
