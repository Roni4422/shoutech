# Stage 3 — Finance/accounting cycle review + develop (2026-12-08)

Branch: `reduce-latest-2026-12-04` only. Per Man's corrected rule,
`reduce` is synchronized only when all stages are complete, then CI
runs on `reduce`, then Man downloads and checks visually.
`reduce-v2` untouched.
Scope: chart of accounts, journal vouchers/reversal, cash/bank/checks,
receipts/payments, reconciliation, fiscal periods/close, trial
balance, balance sheet, income/tax reports, multi-currency/equivalence.
Method: audit current code first, compare against the benchmark set,
build/fix the real gaps found.

## Audit verdict

Already complete and proven in code: one canonical chart
(`chart_of_accounts`, tree, postable/summary, lifecycle guards),
journal draft/post/reverse with compensating entry + audit events,
cash/bank/check vouchers with party-ledger settlement and allocation,
cheque lifecycle (deposit/clear/bounce/endorse/cancel), bank
statement import (CSV/OFX/QIF) with preview, duplicate control and
user-confirmed matching, period close/reopen with unposted-item
listing and permission gates, fiscal-year close guard, trial
balance / balance sheet / tax report computed from posted journal
lines in base currency, multi-currency equivalence stored per line
(`base_debit`/`base_credit`, migration 062), realized FX on
cross-currency allocation.

Gap found and fixed in this stage: **reversal netting was
inconsistent**. Reversal marks the original entry Reversed
(status 2) and posts a compensating entry (status 1), so every
finance aggregate must count statuses 1+2 together — the trial
balance, balance sheet, tax report, currency balances and budget
actuals already did, but the income statement, account statement
(opening and lines), cost-center report/trial, average currency
rate, exchange-rate differences, account movement chart, cash-flow
sections, cash position, dormant accounts, account comparison,
cash journal, bank balances, chart-of-accounts balances and
lifecycle totals, account info window, cost-center and bank
balances in the master-card repository, bank-reconciliation book
lines, trial-balance integrity audit, and the fiscal-year-close
unclosed-revenue/expense check all counted status 1 alone. A
reversed sale therefore showed as negative revenue in the P&L,
understated cash, left a phantom bank-book line that could never
clear, and could block year close. All now use the one posted
basis (1+2). Deliberately unchanged: checks for a still-active
posting (source-document duplicate guards, PO advance summary,
allocation source validity) keep status 1 / exclude status 2,
because there the question is "is this posting still in force",
not "what is the balance".

Remaining named gaps: no unrealized FX revaluation run at period
end (realized FX exists); cash-flow statement is a documented
indirect approximation classified by counterpart account type;
cash/bank report account detection still matches account names
(cash/bank/box) rather than an account flag.

## Comparison table (finance/accounting cycle)

| Dimension | Microsoft Dynamics 365 BC/Finance + Excel/Win11 | SAP Business One / Oracle NetSuite | QuickBooks / Xero / Sage / Zoho Books | ERPNext / Odoo | Al-Ameen V10 / Phenix v10 / Sahli Soft | ShouTech (this stage) |
|---|---|---|---|---|---|---|
| Purpose | Full GL, dimensions, period close, financial reporting | Enterprise GL, multi-currency, consolidations | SMB accounting, bank feeds, simple P&L/BS | GL with cost centers, journal entries, trial balance | Strong Arabic account windows (Al-Ameen), complete voucher fields/tools (Phenix), flexible report designs (Sahli) | Same full finance cycle, offline-first desktop, Arabic RTL + 3 more languages |
| Fields | Account, dimensions, currency/rate, posting groups | Account, segment, currency, tax code | Account, class/location, currency | Account, cost center, party, currency | Rich voucher headers, schedule lookup for every field | Header fields persisted; equivalence/base amount stored per journal line |
| Grid/schedule columns | Excel-like journal grid, totals, freeze panes | Journal line grids with FC/LC amounts | Simple transaction tables | Debit/credit line grid with running totals | Excel-like schedules, totals row, zebra | Schedule grid, Enter-horizontal, debit/credit + base amounts; reports from posted lines only |
| Actions/buttons | Post, reverse, close period, reconcile | Post, reverse, revalue, close | Save, reconcile, close books | Submit, cancel (reversal), close period | Essential buttons, More menu | Bottom essential buttons; post/reverse/close/reopen permission-gated with audit |
| Workflow | Approval, period close checklist, audit trail | Period locks, FX revaluation, allocations | Bank rules, matching | Period closing, payment reconciliation | Approvals with audit | Draft→post→compensating reversal; close refuses drafts/unbalanced; bank import preview + confirmed matching |
| Options | Posting setup, number series, dimensions | Currencies, tax, period setup | Chart/tax/payment settings | Fiscal year, cost centers, exchange rates | Deep options governing windows | Options govern tax system, fiscal bounds, approval flags; cataloged errors in 4 languages |
| Posting/reports | TB, BS, IS, cash flow, dimension analysis | TB/BS/IS by segment/currency | P&L, BS, cash flow, aging | TB, BS, P&L, cash flow, general ledger | Arabic finance reports, flexible print designs | TB/BS/IS/tax/cash-flow/cost-center/currency reports on one posted basis (1+2) in base currency — reversal pair nets to zero everywhere |

Adopted pattern: the benchmark GL rule that a reversed entry and
its compensating reversal are both part of the ledger (Dynamics,
SAP, ERPNext/Odoo all keep both legs visible and netting), applied
uniformly to every ShouTech finance aggregate, listing, balance
and close check instead of only the trial balance/balance sheet.

## Built in this stage

- One posted basis (status 1 Posted + 2 Reversed original) in:
  income statement, account statement, cost-center report/trial,
  average currency rate, exchange-rate differences, account
  movement chart, cash-flow sections, cash position, dormant
  accounts, account comparison, cash journal, bank balances
  (both), chart balances + lifecycle posted totals, account info
  totals, master-card cost-center/bank balances, bank book lines
  for reconciliation, trial-balance integrity audit, and the
  fiscal-year-close unclosed check.
- Regression coverage: FinT harness checks (P&L, account
  statement, cash position, cost centers, bank
  book lines, TB integrity after a reversal; chart balance in Kern) and a Kern.Tests
  fact (`ReversedPair_NetsToZero_InFinanceReportsAndChartBalances`).
- Chart/info/master-card balances now sum base amounts
  (`COALESCE(base_debit, debit)`) like the report queries, so a
  foreign-currency entry shows at converted value everywhere.
- No schema change, no new UI strings, no migration needed:
  existing windows/reports now agree with the trial balance.

## Gates (this machine)

- App build: 0 errors / 0 warnings. Kern.Tests build: 0/0
  (execution on Windows owed).
- FinT harness: 32 PASS / 0 FAIL (6 new reversal-netting checks).
- No migrations touched. `git diff --check` clean. FILE_INDEX
  regeneration produces only the automated source-commit refresh
  churn; the repository-index workflow refreshes it after push
  (the `[skip ci]` chore pattern of stages 1–2).
- Pre-existing unrelated audit failures on this branch, not
  introduced here and left for their owning stages: engcheck
  (catalog parity / Arabic comments), errcheck (2 silent catches
  in grid behaviors), migcheck (PostgreSQL 002 checksum),
  audit_window_context. schema_audit and rtl_audit pass.

## Still owed

Windows pull/rebuild of `reduce latest`, visual click-through
Arabic/English, Kern.Tests execution, printer checks, live
PostgreSQL run. Synchronization to `reduce` only after all stages
complete, then CI on `reduce`, then Man's download and visual check.

Next stage: Stage 4 — Inventory/warehouse cycle review + develop.
