# Window family consistency

Owner rule (2026-12-11): windows of one family resemble each other —
invoices with invoices, vouchers with vouchers, cards with cards,
reports with reports. The only intended visual difference inside a
family is the table (schedule) tint per window. Shared structure
lives in central templates (`BaseWin.CreateFormGrid`,
`BaseWin.CreateRecordNumberBar`, central field/button/grid styles in
`Themes/VisuId.xaml`, `ScheduleTintName`); a window must not copy a
family template locally with different sizes or spacing.

## Verified this round

- Invoices: one `InvoiceWin` for every kind (sales, sales return,
  POS sale document, purchase, purchase return, stock in/out,
  transfer, opening stock, inventory count, quotation). Header is
  six shared rows for every kind with the sales header as visual
  reference. Purchase due date and quotation valid-till sit beside
  the invoice date in row 1's middle group; stock-transfer
  destination uses row 2's empty end group. No kind adds a solo
  seventh row, so header height matches. Guard: `InvHdrT`.
- Central: compact-field pass no longer re-clamps record-navigation
  arrow margins; the central arrow gap is final.
- Cards: warehouse card label columns unified to the central
  `FormLabelWidth` (108).
- Reports (2026-12-11, parallel family audit): the two `RptBase`
  reports that overrode the family Silver tint (POS performance
  Damson, POS Z Juniper) now inherit Silver from `RptBase`; guard
  test `FamT.ReportWindowsDoNotOverrideFamilyTint` scans every
  `RptBase` subclass block so a new override fails CI.
- Vouchers (2026-12-11): journal/cash/cheque entry windows declare
  `EssentialActionKeys` (New, Save, purpose verbs, Print) so the
  generic overflow can no longer bury Post/Reverse/Deposit/Clear;
  guard test `FamT.VoucherWindowsDeclareEssentialActions`.
- Cards (2026-12-11): the code-built cards (customer/supplier,
  bank, cost center, currency, sales rep) now carry the serial
  navigator like material/account/category/warehouse. Identity on
  these cards is a user code, not a stored numeric serial, so —
  the account card's model — the serial is the record's one-based
  position in code order: the window opens as New previewing
  last + 1, typing a position or an exact code fetches that
  record, and first/prev-10/prev/next/next-10/last walk the same
  list (customer and supplier number separately by party kind).
  One central mechanism: `BaseWin.CreateCardNavigator` builds the
  shared `CreateRecordNumberBar` strip (search-only box at the
  reading-direction end, Western digits, catalog-reported
  failures); the serial box is never read on save, so each card's
  code field stays the persisted identity. Guard tests
  `FamT.CodeBuiltCardsHaveSerialNavigator`,
  `FamT.CardSerialIndex_LoadedPositionOrNewPastLast`,
  `FamT.CardSerialSearch_TypedPositionOrCodeFetches`. Windows
  visual/RTL proof remains owed.

## Open conflicts (honest gaps, not yet closed)

- Cards: serial navigators closed 2026-12-11 (see Verified).
  Still open: button sets/order and footer chrome differ; some
  cards lack Close. Tint is declared but invisible where a
  card has no table; category/warehouse trees are untinted.
  Navigator lists come from the master-card list queries, which
  cap at 1000 rows in code order, so positions beyond that cap
  are not reachable by serial until the cap is revisited.
- Vouchers: entry windows (journal/cash/cheque) still differ in
  serial placement (cheque inline in header vs record-bar row),
  header field positions/row counts, button order, footer stack, and
  physical RTL margins. (Essential purpose verbs fixed 2026-12-11,
  see Verified.) Payment
  reconciliation is a separate sub-family with bank reconciliation
  and cheque list. Fixed this round: cash voucher duplicated its
  serial box in header and record bar (probable runtime break);
  reconciliation grids now use the central schedule styles.
- Reports: 82 `RptBase` reports share one shell and the Silver tint
  (overrides removed 2026-12-11, guard in `FamT`), but adjacent
  report windows use parallel
  templates/tints/sizes, filter order/kind/defaults are
  definition-local, and screen/print/PDF/Excel totals and column
  chunking diverge. Fixed this round: language switch no longer
  destroys the tint, empty filter band collapses, Choice filter
  defaults are honored.

Rule for closing a family: compare every window in it (header
order/sizes/spacing/height, serial group and arrows, bottom action
bar order, grid style and tint, RTL/LTR), fix conflicts in the
central template where possible, add a guard test or audit, and
record evidence here. Windows visual proof remains owed.
