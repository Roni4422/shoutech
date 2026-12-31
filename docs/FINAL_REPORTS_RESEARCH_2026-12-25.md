# Final reports research — 2026-12-25

Man's requirement: the final reports are very important. Their
start window carries from/to dates, account level 1-4 and more
fields; the operating account, trading account, financial
position statement and balance sheet were researched with the
accounts linked to each and the levels at which accounts show.

## Sources consulted (function reference, own identity)

- Arabic final-accounts teaching material: operating account
  (opening raw materials, purchases, direct labor, industrial
  expenses, less closing raw/WIP = production cost, transferred
  to trading), trading account (opening inventory, purchases /
  production cost against sales and closing inventory = gross
  profit/loss), profit & loss, and the balance sheet / financial
  position (fixed and current assets against liabilities and
  equity, balanced).
  - https://madrsah.com/stage-secondary/accounting-sec2-eb/accounting-sec2-eb-unit-1/acc-sec2-u1-l4-final-accounts/
  - https://faculty.uobasrah.edu.iq/uploads/teaching/1625850786.pdf
  - https://qa3at.online/learn/eg/11/accounting-eb-t1/eb11-acc-to-final-accounts
- ERPNext Balance Sheet and financial-statement notes: position
  at a date, accumulated values, provisional (unclosed) profit
  inside equity until closing, dimensions/cost center/currency,
  root-type classification, drill to the general ledger.
  - https://docs.frappe.io/erpnext/balance-sheet
  - https://docs.frappe.io/erpnext/financial-statements-show-unexpected-numbers
- Odoo dynamic financial reports: top filters, period
  comparison, hierarchy unfolding to a chosen level, analytic
  accounts, posted/draft choice, hide zero rows, drill-down,
  export as shown.
  - https://apps.odoo.com/apps/modules/20.0/om_dynamic_reports
  - https://apps.odoo.com/apps/modules/19.0/odoo_dynamic_financial_report
  - https://way4tech.com/odoo-guides/odoo-community-financial-reports/
- Al-Ameen closing accounts pattern already in the product
  rules: instant final accounts, T/list shapes, level choice.

## Start window (same for all final reports)

Side-by-side sections, shown first on open and kept in the
report top section afterwards:

- Period: from/to stacked (default start of period to today),
  entry status (posted default, draft/reversed/all), compare
  with the previous equal-length period.
- Scope: branch (through the cost center linked to its branch
  card — journal lines carry no branch column), cost center
  with children, currency.
- Display: account level 1/2/3/4 (default 4), list/T shape,
  show zero rows.

Columns: section, side (T shape), code, name, level, amount,
comparison amount, change, change %, hidden account role and
parent. Double-click opens the account ledger for the period.
Report buttons stay Preview / Print / Close only.

## Linked accounts and totals

Classification prefers the semantic `account_role`
(migration 183), then the shipped industrial codes/names
(408/412 direct labor, 409/414/520-523 industrial, 401/406/410
cost of sales, 301/302/305 sales, 402/403/405/415 purchases).

ShouTech posts perpetual inventory (purchases debit inventory,
sales debit COGS), so the traditional periodic sections are
reconciled, never double-counted:

- Operations: opening raw/WIP + purchases (purchases accounts
  in a periodic chart, otherwise inventory additions) + direct
  labor + industrial expenses - closing raw/WIP = production
  cost.
- Trading: opening finished/merchandise inventory + purchases /
  production inputs - closing inventory, against net sales;
  actual COGS movement wins when present, otherwise the
  traditional cost; result is gross profit/loss.
- Profit & Loss / Income Statement: revenue, cost of sales,
  gross profit, other income, operating expenses (manufacturing
  accounts already capitalized into COGS/WIP excluded), finance
  and tax, net profit.
- Balance Sheet / Financial Position: fixed assets, current
  assets, current liabilities, non-current liabilities, equity
  plus unclosed profit to the report date, totals and a balance
  check that must be zero.

Display rolls each account's own amount up to its ancestor at
the chosen level (1-4); totals sum own amounts only, so a
parent is never added together with its children. The previous
period is the equal-length period immediately before From, with
the same scope filters on opening, period and cumulative
figures, so comparison and balance check stay honest.

## Proof still owed

Windows click-through in Arabic and English (start window,
levels, T/list, drill), printing, Kern.Tests execution and a
live PostgreSQL pass. Linux build/CI is not Windows proof.

## 2026-12-31 gap pass (agent 10/10, research first)

Compared again with ERPNext (balance sheet provisional profit,
drill to GL, periodicity comparison —
https://docs.frappe.io/erpnext/balance-sheet) and Odoo reporting
(comparison periods, analytic/journal filters, drill-down —
https://www.odoo.com/documentation/20.0/applications/finance/accounting/reporting.html).
Two internal defects found and fixed:

- Net profit dropped uncapitalized direct-labor/industrial
  cost: both the final P&L and FinClass.Aggregate excluded
  those roles from operating expenses on the assumption they
  reach profit through COGS, but no capitalization posting
  credits them, so net income disagreed with the GL earnings
  movement. Residual movement is now included (a future
  capitalization credit reduces it naturally, never double
  counts). Expected-number test: net 3200 = earnings cum.
- Cash-flow sections classified the whole cash line by the
  FIRST counterpart line, so multi-counterpart entries
  (asset 1000 = cash 600 + loan 400) landed in one section by
  line order. Now every non-cash counterpart contributes the
  negative of its signed amount to its section
  (Investing -1000, Financing +400, net -600), pure
  cash/bank transfers contribute nothing, previous-period
  beginning balance is real (was 0), and a balance-check row
  reports section net minus cash-position movement.

Still owed: Windows click-through, printing, live PostgreSQL,
Kern.Tests execution in CI. Remaining known gaps: ratios use
closing (not average) balances; cash-flow scope filters
(branch/cost center/currency/status) not yet on CashFlowWin;
periodicity columns (month/quarter) not yet in final
statements.
