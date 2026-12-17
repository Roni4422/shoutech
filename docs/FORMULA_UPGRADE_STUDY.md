# Formula upgrade study — power (Al-Ameen) + completeness (Phenix) + flexibility (Sahli Soft)

Directive (Man, 2026-12-02): "I need my app to be power like al ameen and complete
like Phenix and flexible like Sahli soft" — upgrade to this formula. Emphasized
the same day: "Work hard to make my app look like al ameen and complete like
phenix and flexible like Sahli soft" — Al-Ameen's simple strong form in
ShouTech's own original design (function and simplicity from evidence, never
copied windows), Phenix completeness, Sahli flexibility. Upgrade means
better in ALL sections (code, tests, UI, operations, all windows). Compare first,
then choose the best. Branch `feat/formula-upgrade` from `reduce` `a2aec9f8`.

Scope boundary: InvoiceWin (second schedule) and OptWin/ToolsWin (options
comparison) are owned by parallel workstreams; their verdicts are recorded here
as owned elsewhere and their files are not edited on this branch.

## Formula, operationalized

- **Power (Al-Ameen):** simple, strong windows — compact tight fields, the
  schedule dominates, few visible controls, posting that never lies.
- **Completeness (Phenix):** more options, tools, and fields — no needed field
  dropped for simplicity; depth lives in Options/Tools.
- **Flexibility (Sahli Soft):** report/output flexibility — clear totals,
  grouping, filters, print/export from the grid.

## Per-family verdicts (evidence from code at `a2aec9f8`)

### Vouchers (CshWin / JrnWin / PayRecWin / ChqWin)
Strong. Account-first lines, cost-center column (JrnWin), amount-in-words
(CshWin), full cheque lifecycle (ChqWin), allocation with suggested matches
(PayRecWin). Power: compact central form, bottom buttons. Completeness gaps
(ranked tranche 2): voucher attachments (attachments exist on cards/invoices,
not vouchers), recurring journal templates (recurring exists for sales only).
Flexibility: journal list + account statement cover output.

### Cards (MatCard / CstCard / CoaWin / MatDirWin)
Strong. Tree directory + chart, units with equivalents and autocomplete,
service-material rule enforced, attachments present. Power: compact fields
landed centrally. Completeness gap: group/class store separation still a
schema decision (recorded, Man's call); ClsWin parent picker restoration is
Man's word only. Flexibility: card statements/aging exist.

### Orders (OrdWin family)
Strong. Full chain to delivery/invoice, stock reservation with reserved-qty
visibility, partial flows. Completeness gap: delivery-cost GL auto-posting is
recording-only (owner decision). Flexibility: order tracking + chain
exceptions exist.

### POS
Complete per L4–L7 (loyalty at till, X/Z with denomination count, real
tenders with commission, standalone password routing). Remaining gap:
payment-terminal hardware integration (needs hardware/protocol evidence).
Owned partially by the options workstream; no POS files changed here.

### Reports + Report Designer — TRANCHE 1 (built here)
Designer is flexible (per-cell formulas, encrypted designs). Report windows
are numerous (70+ RptBase windows) with filters, totals, Excel/PDF export,
print. **Proven gap: Man's sales spec §13 lists 17 report classes; five
had no window/route at this base** — sales by period (daily/monthly/annual),
sales by customer (service existed, no window), sales by warehouse, sales
returns with reasons (reasons are persisted, never reported), contract
fulfillment (contract lines carry contracted/delivered/invoiced quantities,
never reported) — and the sales invoice list could not filter by document
status (posted/unposted/cancelled). Tranche 1 builds exactly these, reading
real posted documents, totals reconciling across reports.

### Manufacturing
Largest completeness gap (tranche 2): no operations/routing, work centres,
job cards, capacity, subcontracting; variance reports exist
(MfgVarianceAsync). Power/ease pattern: one job-card screen per operation.

### HR / payroll
Gap (tranche 2): no formula engine or statutory packs; fixed 30-day divisor;
payslip window exists (HrPayslipWin), bank payment file absent; attendance
shifts/devices absent.

### CRM
Gap (tranche 2): no lead scoring/assignment rules; opportunity items table
missing (quotation conversion re-enters lines); forecast/win-rate reports
exist in services.

### Maintenance / services
Partial. Maintenance wizard + recalc + integrity checks exist; Al-Ameen-style
explaining wizards (warn → auto-fix → report the rest) and audit-as-report
remain tranche 2. Document audit + task scheduling absent.

### InvoiceWin / OptWin / ToolsWin — owned elsewhere
Invoice second schedule and Al-Ameen/Phenix options comparison are running on
parallel branches; verdicts land with those branches.

## Ranked tranches

1. **Tranche 1 (this branch): sales report catalog completion** — the five
   missing §13 classes + invoice-list status filter, ribbon-routed,
   four-language, totals proven by harness.
2. **Tranche 2:** manufacturing operations/job cards; HR formula engine +
   bank file; CRM opportunity items + scoring; voucher attachments +
   recurring journals; maintenance wizards + audit-as-report.
3. **Tranche 3:** F1 encrypted help build; scheduled/automated report
   dispatch (needs email transport); terminal hardware integration (needs
   hardware evidence).

### Materials menu evidence (Man, 2026-12-02, Al-Ameen)
Movement/stocktake/profit/analytical/aging groups are covered (MatMoveWin,
GroupMoveWin, MatMoveChartWin, StkBalWin, StkAdjRptWin, InvoiceProfitsWin,
ItemProfitWin, ShortListWin, StagnantWin, MostActiveWin, NegativeStockWin,
BranchMatWin, ExpiredWin, BatchBalWin). Cross reports: by-customer covered
(InvCustomersWin); by-price/by-unit/by-invoice movement pivots are tranche 2.
Serial group: serials + movement allocations existed with **no report** —
proven gap, built here (SerialMoveWin). Tools: quick search, price edits,
invoice consolidation (CompressInvoicesWin), material limits (MatCard +
ShortListWin) covered; FIFO valuation (engine is weighted-average),
material-movement transfer, and bulk card generation are tranche 2.

### Accounts menu evidence (Man, 2026-12-02, Al-Ameen)
Ledger, journal book, trial balance, balances, movement, cost-center
reports, budgets, collection ratio, aging, dormant accounts, balance
sheet, P&L, and trading account (ClosingAccountsWin mode) are covered.
Proven gaps built here: **currency balance** (ميزان العملات — no report
grouped GL by currency) and **currency ledger** (the account statement had
no currency filter). Matching accounts are partially covered by the AR
reconciliation in SalExceptWin. Account tools (move account movement,
balance settlement/matching) conflict with ShouTech's immutable-posted-
snapshot discipline; tranche 2 designs them as audited reversal+repost,
never silent edits. Observed inconsistency recorded for tranche 2:
AccountStatementAsync counts status 1 only while the trial balance counts
1+2 — verify reversal presentation on Windows evidence.

### Customers / vouchers / invoices / file menus (Man, 2026-12-02, Al-Ameen)
Customers: card, statement, balances, due invoices, payments covered;
**new customers** had no report — built here. Vouchers: journal, receipt,
payment, cheques received/paid covered. Invoice types: sales, purchase,
returns, quotation, stock in/out, opening, transfer, packing list covered.
**Cutting invoice (فاتورة قص) is a proven document-type gap**: materials
carry dimensions (Length/Width/Height/DimUnit on MatCard) but no document
kind derives line quantity from cut dimensions priced per area. It needs
InvoiceWin coordination (owned elsewhere) — tranche 2, ranked first there.
Transfer-with-journal (مناقلة بقيد) is tranche 2. File menu: DatWin
import/export and BkpWin backup cover the substance; handheld export and
dynamic-exchange settings are recorded gaps (obsolete-pattern candidates,
tranche 3 review).

### Company chooser + login (Man, 2026-12-02, Al-Ameen photos)
ComWin already follows the stays-and-choose pattern (comwin-stays). Proven
gap vs the Al-Ameen Files window: no file-info shown for the listed
companies — built here (database location line under each company name,
from the real company record). LogWin already shows company context; Man's
hide-username/password-identifies-user design is built on its own branch
awaiting his merge approval — no duplicate build here.

## Tranche 1 build record

Built on `feat/formula-upgrade`:
- Sales reports: SalPeriodWin (daily/monthly/annual net), SalByCustWin,
  SalByWhWin, SalReturnsWin (with reason names), ContractFulWin;
  SalListWin gained the Posted/Draft/Cancelled status filter.
- Materials: SerialMoveWin (serial movement trace).
- Accounts: CurrencyBalWin; AccStmtWin currency filter (currency ledger).
- Customers: NewCustWin.
- ComWin: database-location line under each company.
- All ribbon-routed (Reports tab), four-language catalogs, central report
  styling (RptBase). No migrations added. SalRptHarness proves totals
  reconcile across reports (see gate record in the branch report).
