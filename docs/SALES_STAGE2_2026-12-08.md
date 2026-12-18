# Stage 2 — Sales cycle review + develop (2026-12-08)

Branch: `reduce-latest-2026-12-04` only. Per Man's corrected rule,
`reduce` is synchronized only when all stages are complete, then CI runs
on `reduce`, then Man downloads and checks visually. `reduce-v2` untouched.
Definition of done: Man's `Sales_Cycle.txt` §18 checklists.
Method: audit current code first (docs proved stale in both directions),
compare against the benchmark set, build the remaining gaps found.

## Audit verdict

Already complete and proven in code: quotation/order/delivery/invoice/
return/receipt chain with line-keyed partials, stock reservation
(migration 139), delivery 1215 GL with partial invoicing, pricing
engine with BXGY and min-price/margin/discount enforcement, commissions,
contracts, recurring documents, RMA/warranty, POS integration, one
invoice window for all invoice kinds, stock entry/exit documents with
inventory effect only and no GL, service/non-stock materials never
moving stock, unit-equivalent deductions.

Gaps found and built in this stage are below. Remaining named gaps:
full 17-category filter matrix (project filter blocked — no project
column on sales documents; pricing/discount analysis, collections
dates, aging as-of, tax report export uniformity, orders/deliveries
full reports, contract profitability still partial), MatCard bonus
fields, promotion report, POS commission hook and commission territory
(owner rep/area source decisions), contract propagation QUO→SO and
native-invoice contract fulfillment, amendment/direct-conversion
buttons, service-layer RBAC beyond OrderService entry points,
cataloged-error masking at window seams, unknown-unit rejection.

## Comparison table (sales cycle)

| Dimension | Microsoft Dynamics 365 BC/Finance + Excel/Win11 | SAP Business One / Oracle NetSuite | QuickBooks / Xero / Sage / Zoho Books | ERPNext / Odoo | Al-Ameen V10 / Phenix v10 / Sahli Soft | ShouTech (this stage) |
|---|---|---|---|---|---|---|
| Purpose | Quote-to-cash with approvals, credit control, Excel-like grids | Enterprise order-to-cash, pricing, commissions | SMB invoicing, payments, simple reports | Quotation → Order → Delivery → Invoice → Payment | Strong Arabic windows (Al-Ameen), complete fields/tools (Phenix), flexible designs (Sahli) | Same full chain, offline-first desktop, Arabic RTL + 3 more languages |
| Fields | Customer, currency/rate, payment terms, dimensions, salesperson | Incoterms, tax codes, cost centers, price lists | Customer, due date, tax | Delivery date, warehouse, price list, terms | Rich header fields, schedule lookup for every field | Header fields persisted; customer settlement account now honoured in posting |
| Grid/schedule columns | Excel grid, totals, freeze panes | Line grids with UOM conversion | Simple line tables | Qty, rate, UOM, warehouse, discount per line | Excel-like schedules, totals row, zebra | Schedule grid, Enter-horizontal, unit equivalents; reports gain customer/rep/cost-center/currency filters |
| Actions/buttons | Ribbon commands, approval actions | Document actions menu | Save/send/receive payment | Create delivery/invoice from order, partial quantities | Essential buttons, More menu | Bottom essential buttons; approval requirement now switchable in Options |
| Workflow | Sequential approvals, credit hold | Approval templates, credit check | Basic approval | Partial delivery/invoicing, reservation | Approvals with audit | Approval workflow reachable via Options toggles; reservation, partials, cumulative returns |
| Options | Posting setup, number series, dimensions | Pricing/commission setup | Tax/payment settings | Selling settings, credit limits | Deep options governing windows | Options govern approval flags; pricing/discount/credit guards configurable |
| Posting/reports | AR aging, sales analysis by dimension | Revenue/COGS/tax reconciliation | Sales by customer/product, aging | Sales analytics, exception reports | Arabic sales reports, flexible print designs | Delivery-invoice settlement parity, customer-account GL, sales-by-group report, base-currency totals, net-of-returns by customer |

Adopted patterns: Dynamics/ERPNext customer posting-group account
(per-customer receivable account honoured at posting, not only on the
card), Phenix-style header settlement split on delivery-linked
invoices (cash/bank leg + remainder receivable, voucher number
stamped), and benchmark report filtering (customer/rep/cost-center/
currency dimensions) adapted to the central report framework.

## Built in this stage

- Delivery-linked invoice parity: paid amount, payment method, header
  party/goods accounts honoured; GL split cash/bank vs receivable
  remainder; RCV settlement ledger entry pre-allocated in the same
  transaction; journal document number stamped.
- Per-customer settlement account (`parties.gl_account_code`) resolved
  centrally and used in chain, direct-conversion, native invoice/
  return, allocation discount/FX, and voucher validation; invalid
  configured account refuses with cataloged SAL-7031 in 4 languages.
- RBAC seam on OrderService sales entry points (invoice post, order/
  quotation convert) with AUTH-2005 denial before any write.
- Options toggles for sales-document approval and sales-return
  approval (company-scoped, permission-gated, loaded-flag safe).
- Sales report filter core (customer/rep/cost-center/currency) applied
  to the sales catalog windows; by-customer net of returns; invoice
  list restricted to SAL/POS; base-currency aggregate totals; new
  sales-by-product-group report, ribbon-wired and permission-gated.

## Gates (this machine)

- App build: 0 errors / 0 warnings.
- Kern.Tests build: 0 errors / 0 warnings (execution on Windows owed).
- Sales report harness: 51 PASS / 0 FAIL. Chain settlement harness:
  23/23 PASS on migrated SQLite.
- No migrations touched; FILE_INDEX regenerated; `git diff --check`
  clean.

## Still owed

Windows pull/rebuild of `reduce latest`, visual click-through
Arabic/English, Kern.Tests execution, printer checks, live PostgreSQL
run. Synchronization to `reduce` only after all stages complete, then
CI on `reduce`, then Man's download and visual check.

Next stage: Stage 3 — Finance/accounting cycle review + develop.
