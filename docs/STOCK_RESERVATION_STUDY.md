# Stock Reservation Order Flow — Study and Verdict

Date: 2026-12-01  
Branch: `feat/stock-reservation` (base: `reduce` 1508acf8)

## Scope

Close the sales-cycle §18 gap: posting a sales order must reserve physical
stock, every later stock consumer must see only unreserved stock as free,
delivery/direct invoice must consume the order's own reservation, and
cancel/close/amend must release what is no longer owed. The build covers
reserve, partial reserve, release, consume, reversal restore, refusal of
issues into other orders' reserved stock, audit, catalog errors, order
progress visibility, POS/report availability, and both database providers.

## Comparison (research-first)

| Pattern | ERPNext | Odoo | ShouTech verdict |
|---|---|---|---|
| Reservation point | Stock reservation is created for a submitted sales order; available-to-promise separates on-hand from reserved. | Stock moves reserve when the delivery is confirmed/assigned; allocation reporting shows reserved vs available. | Reserve when the sales order posts (ShouTech's confirmation point). Quotations never reserve. |
| Partial stock | Partial reservation is representable; unreserved quantity stays visible as shortage/backorder. | Partial assignment is normal; the remainder stays unassigned. | Partial reservation is allowed and shown honestly: reserved quantity is capped at free stock, the rest remains unreserved/backordered. Order posting is not blocked by shortage. |
| Consumption | Delivery consumes the reservation; stock leaves on delivery, not on reservation. | Validating the delivery consumes the reserved move quantity. | Delivery posting consumes reserved quantity first. A delivery may also use free stock for the unreserved balance. Stock leaves only through `StockValuationEngine`. |
| Direct invoice | An invoice that ships goods must not double-count a delivery reservation. | Invoice does not move stock when a delivery already did. | Direct SO→SAL conversion consumes the reservation while issuing stock. DLV-linked SAL never consumes again. |
| Release | Cancelling/closing the order releases unfulfilled reservation. | Cancelling the move/order releases assignment. | Cancel, close, and amend-to-draft release the remaining hold in the same transaction. |
| Protection | Reserved stock is excluded from available quantity for other transactions. | Reserved quantity is not available to other moves. | `StockValuationEngine` refuses any issue that would enter reserved stock unless the issue carries its own reservation consumption. POS, native invoices, transfers, manufacturing, counts, and chain deliveries all pass through that engine. |
| Reversal | Reversing the consuming document restores the stock position. | Returning/cancelling a done move restores availability. | DLV reversal restores the consumed reservation after the stock receipt. Direct SO→SAL reversal now also reverses its stock issue and restores its reservation consumption. |

Sources consulted 2026-12-01:

- ERPNext stock reservation / ATP guide: https://nexeves.com/blog/ERPNext/erpnext-stock-reservation-available-to-promise
- ERPNext partial deliveries: https://www.upeo.academy/blog/erpnext-partial-delivery-sales-order
- ERPNext stock reservation PR: https://github.com/frappe/erpnext/pull/34805
- Odoo allocation report docs: https://www.odoo.com/documentation/saas-19.4/applications/inventory_and_mrp/inventory/warehouses_storage/reporting/allocation_report.html
- Odoo forum on reservation by delivery date: https://www.odoo.com/forum/help-1/when-odoo-reserves-stock-for-sales-orders-can-it-do-so-taking-into-account-the-date-of-the-order-134741

Al-Ameen V10 and Phenix ERP v10 reservation internals are not publicly
verifiable from the evidence available in this repository; no behaviour is
claimed for them. ShouTech keeps its own order/delivery form and adopts the
ERPNext/Odoo functional pattern above, which is stronger on power (partial
holds, protected availability, reversal restore) and ease (posting never
fails merely because stock is short; the order shows reserved vs remaining).

No code was copied from ERPNext or Odoo. The implementation is original
ShouTech code adapted to its existing order chain, valuation engine,
company-code stock keying, unit-equivalent rule, and SQLite/PostgreSQL
migration system.

## Design

- Migration 139 adds `stock_reservations` (one row per sales-order line,
  warehouse, and item) and `stock_reservation_events` (Reserve /
  Consume / Release / Restore audit rows with source document, actor, and
  reason). Quantities are stored in base units.
- `item_stock_balances.reserved_qty` remains the fast aggregate. It is
  maintained transactionally with the ledger; `available_qty` remains the
  physical on-hand quantity, so free quantity is
  `available_qty - reserved_qty`.
- `StockReservations` (infrastructure) reserves on SO post, releases on
  cancel/close/amend, plans and records consumption for DLV and direct
  SO→SAL, reconciles after fulfillment (including fulfillment from another
  warehouse), and restores consumption on reversal.
- `StockMovementRequest.ReservedQtyToConsume` carries the owning order's
  consumption into `StockValuationEngine`. The engine locks the balance,
  validates the consumption against the aggregate hold, refuses issues into
  other reservations with SAL-7030, and decrements `reserved_qty` in the
  same balance update that issues the stock.
- Service and non-stock items never reserve. Unit quantities reserve and
  consume in base units (`qty × equivalent`), matching posting.
- Reservation is automatic under the existing order permissions
  (post/cancel/convert/delivery). No separate reservation permission is
  added because there is no manual reserve/release action to gate; adding a
  dead permission would weaken, not strengthen, RBAC.
- Order progress exposes reserved quantity per line and the order window
  shows it beside fulfilled/billed. Stock-balance reporting shows free
  quantity, reserved quantity, and physical on-hand without double-counting.
  POS already sells only `on-hand - reserved`; the engine guard now backs
  that display at posting time.
- Errors: SAL-7011 (`StockReservationInvalid`) covers invalid reservation
  state/over-reservation; SAL-7030 (`StockReservedByOrder`) refuses an
  issue into stock reserved for sales orders. Both are catalogued in all
  four languages.

## Recorded limits

- Reservation is at item + warehouse level. Batch/serial balances are
  not pinned to a specific order; the item-level hold still prevents
  other issues from taking the reserved quantity, and the owning delivery
  allocates batches/serials through the existing engine rules.
- Incoming stock does not auto-top-up a partial reservation. A later
  delivery can still use free stock for the unreserved balance, and the
  order progress keeps showing the shortfall until then. Deterministic
  receipt-time allocation by order priority is a separate warehouse
  allocation feature, not silently implied here.
- Sales orders posted before migration 139 are not retro-reserved by the
  migration. If such an order is later delivered or directly invoiced, the
  flow first creates its reservation for the remaining quantity from
  currently free stock, so it cannot steal reservations created after the
  upgrade. Amending and reposting also reserves normally.
- The quotation→invoice shortcut does not reserve (a quotation is not an
  order) and its existing no-stock chain posting is unchanged.

## Phase evidence

Branch `feat/stock-reservation`, base `reduce` `1508acf8`, .NET SDK
10.0.404, run 2026-12-01:

- `dotnet build ShouTech.ERP.csproj` — succeeded, 0 warnings, 0 errors.
- `dotnet build tests/Kern.Tests/Kern.Tests.csproj` — succeeded,
  0 warnings, 0 errors (execution owed on Windows).
- SqlMigrator on a fresh SQLite database applied through
  `139_stock_reservations.sql`; a second run skipped every migration
  (idempotent). `tools/bundle_migrations.py verify`: sqlite 132
  migrations / 10 groups, postgresql 135 / 10 groups.
- StkResvHarness (real order chain on migrated SQLite): **29 PASS /
  0 FAIL** — quotation never reserves; full + partial + unit-equivalent
  reserve; service skip; second order takes only free stock; foreign
  issue and over-hold direct invoice refused with SAL-7030 and rolled
  back; stock report free/reserved/on-hand without double-count;
  partial delivery consumes; DLV and direct-invoice reversals restore
  stock and hold; DLV-linked invoice does not double-consume; close and
  cancel release; amend releases and repost re-reserves; recycle-bin
  delete releases and restore re-reserves; second-company isolation;
  Reserve/Consume/Release/Restore events and document Allocated events.
- Regression harnesses rebuilt and rerun: P2pHarness 50/50, PosHarness
  35/35, InfoHarness 35/35, RecalcHarness 35/35, DemoHarness 17/17.
- Audits: `audit_error_reporting.py` PASS (1208 catches, 21 documented
  exemptions); `rtl_audit.py` exit 0; `audit_schedules.py` OK;
  `verify_english_source.py` exit 0 (pre-existing Lang asymmetries
  unchanged; the two new keys exist in all four catalogs). Error
  catalogs: exact parity, 198 codes × 4 languages, including SAL-7030.

Still owed on Man's Windows machine: Kern.Tests execution, WPF
click-through of the order window's Reserved column, and a live
PostgreSQL migration run through 139. No readiness claim is made from
the headless evidence alone.
