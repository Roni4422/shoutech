# Reports catalog completion (2026-12-11)

Branch: `feat/reports-catalog` from `f79b38e9`
(`reduce-latest-2026-12-04`). Not pushed/merged by this task.
Scope: sales spec §13 (17 report categories) + purchase catalog
mirror, against the `RptRun` designer/scheduled source registry
(36 sources after P1) and the `RptBase` report windows.

## Audit table — 17 sales categories

| # | Category | Before | Now |
|---|---|---|---|
| 1 | Sales (daily/monthly/annual) | Window, **not a designer source** | + `SalesByPeriod` source |
| 2 | Customers | Window + source | + full filter matrix |
| 3 | Products | Window + source | + full filter matrix |
| 4 | Product groups | Window + source | + full filter matrix |
| 5 | Representatives | Window, **defective**: summed every doc kind gross at face value (orders/deliveries double-counted); no source, no filters, ungated | Fixed to net posted SAL/POS−SRT base-currency (reconciles with period net), filters, `SALES.REPORTS.VIEW` gate, `SalesByRep` + `SalesRepCollections` sources |
| 6 | Warehouses | Window + source | + full filter matrix |
| 7 | Invoices (posted/unposted/cancelled) | Sales list had status; **purchase list had no status/filter matrix** | Purchase list mirrors sales (status + supplier/warehouse/material/group/cost-center/currency) |
| 8 | Returns | Window + source | + full filter matrix |
| 9 | Profitability | Windows + sources | unchanged (already complete) |
| 10 | Pricing (price/discount analysis) | **Missing** (raw price history only) | New `SalesPricing` + `PurchasePricing`: gross, line discount given, discount %, net, avg/min/max price by material, returns netted |
| 11 | Collections (receipts/outstanding) | All-time collection rates, no date range | New `CustomerCollections`: invoiced/collected in period + balance as of period end, from party ledger |
| 12 | Receivables aging | Window + source | unchanged |
| 13 | Orders (open/pending/overdue) | **No dedicated report** (exceptions sections only, no filters/totals) | New `SalesOrdersOpen`: ordered/delivered/remaining qty+value from SO→DLV links, Open/Overdue/Completed state |
| 14 | Deliveries (delivered/outstanding) | **No dedicated report** | New `SalesDeliveriesOpen`: delivered vs invoiced (DLV→SAL links), uninvoiced remainder |
| 15 | Taxes | `TaxReportWin` (summary/register/withholding, permission+settings gated service) | Unchanged; deliberately **not** a designer source — its service throws when tax is unconfigured/unauthorized, which would break scheduled runs. Named gap below. |
| 16 | POS (cashier/terminal) | Window, **not a source** (only PosCash) | + `PosPerformance` source |
| 17 | Contracts | Window, **not a source** | + `ContractFulfillment` source |

Purchase mirror gaps closed the same way: `PurchasePricing`,
`PurchaseOrdersOpen` (PO→RCV remaining, overdue past required-by),
`SupplierPayments` (invoiced/paid in period + balance owed).

Registry: **36 → 48 sources**, one execution path for designer and
scheduled reports. New windows are `RptBase` (Silver family tint,
spreadsheet schedule, Analysis tab, print/Excel/PDF from the same
`RptData` rows+totals as the screen), ribbon buttons under
Reports ▸ Sales/Purchases, gated on `SALES.REPORTS.VIEW` /
`PURCH.REPORTS.VIEW` in `RptNav` (the whole sales catalog now
gates, not only by-group/by-material). Titles/columns/filters in
en/ar/fr/tr.

## Filter matrix

Every catalog window now offers date range + customer/supplier +
rep (sales) + warehouse + material + material group + cost center
+ currency; status where it varies (invoice lists,
open orders/deliveries state). Posted-only aggregates do not offer
a status filter (it could only lie). Collections/payments offer
customer/supplier + currency only — party-ledger rows carry no
rep/warehouse/material columns, so those filters would be
decorative. Contracts keep customer + currency (no rep/cost-center
columns on contract rows).

Semantics, stated in code: warehouse is a header column and
reconciles exactly across all views. Material/group on header
reports select documents containing a matching line (document
totals stay whole); on line reports (by-material/by-group/pricing)
only matching lines sum. `RptBase` warehouse/material-group choice
loaders now default to the company masters instead of empty.

## Basis

Posted documents only (orders/deliveries/receipts count when
Posted; drafts and cancelled never enter), company-scoped
(dual code/Guid company key where the chain writes Guid),
base-currency (`grand_total × exchange_rate`) for aggregates,
document-currency with a Currency column for invoice/returns
lists. Totals are the `RptWinUtil.SumTotals` of the displayed
rows, so screen, print and export agree by construction.
Pricing discount is the **line** discount (gross − line subtotal);
header `discount_amount` has no recorded line allocation and is
not spread by guesswork.

## Tests / evidence

- `tests/Kern.Tests/RptCatT.cs`: by-rep == period == by-customer
  == by-warehouse net with SO/DLV present; pricing discount net of
  returns (sales + purchase); open SO/DLV/PO remaining from links
  incl. overdue/completed states; collections/payments ledger
  movement + balance; warehouse/material/group restriction;
  registry guard (48 keys, no duplicates, every new source
  executes). Execution needs Windows like the rest of Kern.Tests.
- New SQL shapes additionally validated against a minimal SQLite
  schema/seed headlessly (orders remaining 6/600, collections
  balance 742, pricing gross/discount).
- Build: app `ShouTech.ERP.csproj` **0 errors / 0 warnings** and
  `tests/Kern.Tests` **0 errors / 0 warnings** (Linux compile,
  `EnableWindowsTargeting`, `--no-restore -m:1`).
  `tools/errcheck.py` PASS. `git diff --check` clean.
  FILE_INDEX regeneration produced line-ending churn only and was
  reverted; refresh at integration.

## Remaining gaps (honest)

- Tax summary is not a designer/scheduled source (above); adding
  it needs a settings/permission-aware empty-result contract in
  `TaxReportingSvc`, not a silent swallow.
- No project filter: sales/purchase documents carry no project
  column (spec §13 lists it; cannot be honoured honestly).
- Header discount is not allocated into pricing-by-material.
- Collections rep dimension exists only via allocations
  (`SalesRepCollections`), not on the ledger report.
- Windows visual/RTL check of the 7 new windows + wider filter
  bars, Kern.Tests execution, and a live PostgreSQL run are owed.
