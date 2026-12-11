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

## Open conflicts (honest gaps, not yet closed)

- Cards: code-built cards (customer/supplier, bank, cost center,
  currency, sales rep) have no serial navigator/search-only number
  bar and no last+1 preview, unlike material/account/category/
  warehouse cards. Button sets/order and footer chrome differ;
  some cards lack Close. Tint is declared but invisible where a
  card has no table; category/warehouse trees are untinted.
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
