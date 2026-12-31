# Accounts Analysis windows (Man 2026-12-25)

Scope: Accounts tab > Analysis group — Inactive accounts,
Receivables aging, Payment reconciliation, Collection ratios,
Account comparison, Local financial analysis, AI financial
analysis. Each window inspected; rich purpose filters in
side-by-side sections (Scope / Period / Content / Display),
full columns, Preview/Print/Close on reports, no More and no
New/Edit/Delete/Cancel on reports.

## Research

- Al-Ameen ERP 10, Inactive Accounts: last-level accounts with
  no movement between two dates plus balance; conditions
  account (with sub-accounts), customer, cost center, currency,
  date period, Balanced Accounts and Empty Accounts checkboxes,
  report sources. https://docs.alameensoft.com/en/amn10/accounts/reports/inactive-accounts/
- ERPNext Accounts Receivable: company, posting/report date,
  customer, receivable account, cost center; invoiced, paid,
  credit note, outstanding, due date, age days and aging
  buckets; summary per customer for collection meetings.
  https://docs.frappe.io/erpnext/accounts-receivables
- Odoo Aged Receivable: date (as-of), account, partners, due
  date vs invoice date basis, bucket days, posted entries,
  currency/account display, hide zero lines; buckets current,
  1-30, 31-60, 61-90, 91-120, older.
- Odoo Executive Summary ratios: gross/net margin, ROI,
  average debtor/creditor days, current assets to liabilities;
  standard set adds quick/cash ratio, working capital, debt
  ratio, ROA/ROE, receivables turnover, inventory turnover.

Function adopted in ShouTech shape; no copied text or code.

## What changed per window

- Inactive accounts: was one Days field and 6 columns. Now
  account search, account type, active-only, postable-only,
  dormant days, balanced/empty checkboxes, balance side,
  minimum |balance|, sort code/largest/longest dormant;
  columns add type, days dormant, parent, movement count,
  status. Query returns type/parent/active/postable/count and
  no longer hides balanced/empty accounts in SQL — the
  checkboxes decide, as in Al-Ameen.
- Receivables aging: was no filters, buckets only. Now as-of
  date (reproduces a past period-end), customer search,
  overdue-only (31+), minimum balance, sort largest overdue;
  columns add overdue amount, overdue %, share %.
- Collection ratios: was no filters, all-time. Now period
  from/to, customer search, minimum invoiced, sort weakest
  collection first; columns add invoice/payment counts, last
  invoice/payment dates, phone, share %. Query gained a
  period overload; the old signature is kept as a wrapper.
- Account comparison: two periods kept, plus account search,
  type, changed-only, minimum |difference|, sort largest
  difference; columns add type, change %, parent. Difference
  is now period 1 minus period 2 so growth reads positive
  (the query's Diff was the reverse and is no longer used).
- Local financial analysis: was 6 ratios, Refresh/Close only.
  Now 14 ratios grouped liquidity/solvency/profitability/
  efficiency (quick, cash, working capital, debt ratio, ROA,
  ROE, receivables turnover, payables days added), each with
  inputs, previous-equal-period comparison with change, and
  Preview/Print/Close. Cash = 11* or cash/bank-named accounts;
  inventory = 13* or inventory/stock-named (existing rule);
  current ratio still uses total assets/liabilities because
  the chart has no current/non-current split — stated in the
  row inputs.
- Payment reconciliation: an allocation work window, not a
  report, so Allocate/Suggest/Unallocate/Refund stay. Added
  party multi-part search, currency, overdue-only, minimum
  open filters over both grids, and Preview/Print of the open
  documents.
- AI financial analysis: added Preview/Print of the computed
  answer beside Approve/Reject/Close.

## Verification

- Guard test tests/Kern.Tests/AcctAnT.cs pins the filters,
  buttons, comparison direction and four-language keys.
- Build/CI and Man's Windows run are the proof; see the
  delivery report for exact results. Not synced to reduce.

## Issue 39 closing / GRNI / withholding research (2026-12-31)

Compared before implementation (function only, ShouTech shape):

- ERPNext Period Closing Voucher: transfers net income/expense
  balance to a non-group equity (retained earnings) account dated
  the period end; balance-sheet accounts untouched; a later
  correction needs another voucher, never a silent rewrite.
  https://docs.frappe.io/erpnext/period-closing-voucher
- Microsoft Dynamics 365 Business Central Close Income Statement:
  batch job reverses every income-statement posting account into a
  specified retained-earnings account (Balance or Details), journal
  reviewed before posting; closing does not itself lock periods.
  https://learn.microsoft.com/hu-hu/dynamics365/business-central/year-close-income-statement
- Odoo: P&L resets by fiscal-year boundary, result sits in
  Current Year Earnings until one dated allocation entry moves it
  to retained earnings/reserves; lock dates are separate.
  https://atakhadivi.com/blog/odoo-erp-news-updates-for-oman-businesses-2/odoo-19-year-end-closing-93
- ERPNext GRNI: receipt Dr Stock / Cr Stock Received But Not
  Billed; supplier invoice Dr clearing / Cr AP; month-end clearing
  balance must equal open received-not-billed value, reviewed
  before closing. https://docs.frappe.io/erpnext/purchase-cycle-ledger-impact

Chosen for ShouTech: explicit Generate Closing Entry in the
rollover/year window (BC reviewability + ERPNext retained-earnings
transfer): one posted journal dated fiscal-year end, one reversing
line per revenue/expense account at its cumulative base balance,
one retained-earnings balancing line (role RETAINED_EARNINGS,
else 2104, else legacy 32), source CLS/<fiscalYearId> so it can
never generate twice live; reversal through the normal journal
reversal path re-arms generation. Period locking stays the
existing checked Close Period / Close Year sequence, so the entry
is generated while the final period is still open. Ratios use
average (opening+closing)/2 balances for ROA/ROE and
receivables/payables/inventory turnover-days (Odoo executive
summary average debtor/creditor days), never closing alone.
Withholding on a partial purchase return reverses only the
returned share of the original withholding, capped at the
unreversed remainder; cumulative thresholds net posted returns
and ignore future-dated invoices.
