# Purchases menu audit (2026-12-16)

Base: `origin/reduce-latest-2026-12-04` (4180ffc1). Branch: `fix/menu-purchases-finance`.
Scope: every ribbon entry that belongs to the purchase cycle — there is no
single "Purchases" ribbon tab in MWin; the entries live in Invoices >
Purchasing, Orders (purchase subset), and Reports > Purchases/Parties.
Each window was checked for: opens from ribbon, Close/basic buttons at the
bottom, search-field Enter (search or open search window), table behaviour
and selected-row colour, persistence, posting/reversal/three-way/GRNI
where applicable, RTL (central BaseWin/FlowAlign), and serial-number rule.
Windows proof (live WPF run) is still owed; this is a code audit + build.

## Per window

| Ribbon entry | Window | Verdict / fix |
|---|---|---|
| Invoices.PurchaseInvoice | InvoiceWin(PurchaseInvoice) | Opened, bottom bar, serial bar, material Enter/search + row move existed. **No window Close button** — added to bottom bar. Posting/reversal/3-way via InvRepo (existing). |
| Invoices.PurchaseReturn | PurchaseReturnWin | Bottom Load/Post/Close. **Enter in invoice no. did nothing** — now loads. **DialogResult set on a modeless window threw after posting** — removed, Post disabled, window closes. First line highlighted after load. |
| Purchasing.ReturnGoodsReceipt | PurchaseReceiptReturnWin | Bottom buttons incl. reverse receipt/return, attachments. **Enter in receipt no. did nothing** — now loads. GRNI/stock reversal via Orders repo (existing). |
| Purchasing.MatchPolicy | PurchaseMatchPolicyWin | Bottom Save/Refresh/Release/Re-evaluate/Close; policy persists via PurchaseMatchService + audit. **History grid cell-selection: row never coloured** — full-row. |
| Orders.PurchaseOrder | OrdWin(Purchase) | Serial bar + Enter fetch, party/material search, bottom bar. **Only "Close order" (status), no window Close** — added. Receipt/invoice conversion, amend, cancel/close status exist. |
| Orders.RequestForQuotation | OrdWin(RFQ) + SupplierQuotationEntryWin + SupplierQuotationCompareWin | Entry: bottom buttons; **Enter on supplier fields did nothing** — opens supplier search. Compare: **cell selection broke split-award `SelectedItems` and row colour** — full-row both grids, first offer highlighted. |
| Orders.PurchaseRequisitions | PurchaseRequisitionWin | Serial bar (last+1, Enter fetch, arrows), bottom buttons. **Supplier was raw typed id/name; material code had no search** — Enter opens supplier search; material code cell searches/fills (unique match) or opens material search. **Approvals grid was editable/add-rows** — read-only full-row. |
| Orders.LandedCosts | PurchaseLandedCostWin | Bottom buttons, create/post/reverse persist via service. **Search Enter did nothing** — searches history, first match highlighted; history full-row + double-click/Enter loads voucher; voucher GUID field read-only. Gap: document number is user-typed (no auto serial/last+1, no New button) — needs service-side numbering decision. |
| Orders.DefineOrders | DefSets.OrderDefinitions (generic definitions window) | Opens via RibbonNav ShowDef; not purchase-specific code. Not changed. |
| Orders.OrderReceiptDelivery | SalesDeliveryWin | Shared sales/purchase receive-deliver window; bottom bar exists. Not changed (sales-owned surface). |
| Orders.TrackOrders | OrderTrackWin | Bottom Refresh/Open/Close. **Row never coloured (cell selection), Enter did not open** — full-row, Enter/double-click opens, first row highlighted. |
| Orders.SearchOrders | DocSearchWin(Orders) | Bottom Search/Prev/Next/Open/Close. **Enter in search field did nothing** — searches; full-row grids; Enter opens row; first result highlighted. |
| Orders.OrderPayments | OrderPaymentsWin (RptBase) | Report base fixes below. |
| Reports.PurchasesBySupplier/ByMaterial/ByPeriod/ByWarehouse/ByGroup, PurchaseReturns, GrniClosings, PurchasePricing, PurchaseOrdersOpen, SupplierPayments | PurRpt.cs windows (RptBase) | See RptBase. BySupplier drill to supplier statement: **discarded if statement already open** — now re-targets it. |
| Reports.GoodsReceivedNotInvoiced | GrniWin (RptBase) | Detail/exceptions/reconciliation on one as-of boundary (existing). RptBase fixes. |
| Reports.SupplierBalances / SupplierAging / SupplierStatement / PurchaseInvoiceList | SupAgingWin.cs windows (RptBase) | RptBase fixes. Statement: **InitialSearch overrode the user's Search text forever** — first-load only now. |

## RptBase (all purchase reports above)

- **No Close button** — added at the bottom bar (Refresh/Columns/Export/Print/Close + report extras), localized `Common.Close`.
- **Selected row never coloured / `SelectedRow` unreliable**: `SelectionUnit=FullRow` was set *before* `GridEngine.ApplyStandard`, which overwrote it with the entry-grid cell policy. Restored after.
- **Enter in filter/search fields did nothing** — now runs the report; material filter Enter opens the material search window (or re-runs when a material is picked); choosing a material re-runs and moves to/highlights its row.
- Enter on a grid row drills/opens like double-click.

## Central

- `VisuDataGridRowStyle`: entry grids select cells, so the working row never
  changed colour. Row containing the focused cell now takes
  `TableSelectedBrush` (same as selected row), so choosing/typing a material
  visibly highlights its row. RTL-safe (background, no side bar).

## Verified already present (no change)

- Posting/reversal: purchase invoice/return (InvRepo.Post + reversal),
  receipt return + receipt/return reversal (GRNI restore), landed-cost
  post/reverse, GRNI closings save/approve with permission gates,
  three-way match policy/release/re-evaluate, requisition
  submit/approve/convert/cancel/close, RFQ award -> draft PO.
- Persistence: all entry windows write through services/repositories;
  report column layout + sort persist per user/company (WinPref).
- RTL: BaseWin flow direction + FlowAlign.End bottom bars; no new
  physical left/right pins added.
- Serial: InvoiceWin/OrdWin/PurchaseRequisitionWin central number bar
  (search-only, arrows, last+1 on new).

## Remaining gaps (not fixed here)

1. Landed-cost document number user-typed; no auto serial/New (service decision).
2. Requisition warehouse is a raw id text field (no picker/search).
3. Supplier quotation entry: Select Supplier button sits in the form, not
   the bottom bar (Enter now also opens search).
4. Known from prior audit, outside these windows: supplier cheque/payment
   voucher can bypass the three-way-match block; PO header terms fall into
   price variance instead of inventory cost/GRNI.
5. Live Windows run (Arabic/English, keyboard, row colour) still owed.
