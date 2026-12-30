# Trial Balance — Research and Comparison (2026-12-25)

Man: the trial balance is a very important report; it shows the
balances of ALL accounts, listing every account, and the columns
after the account are Debit, Credit, Debit balance, Credit
balance. Research it, and it does not need a start window.

## Sources compared

- **Al-Ameen ERP 10 — Trial Balance**
  (https://docs.alameensoft.com/en/amn10/accounts/reports/trial-balance/):
  for each account total debit, total credit and balance in the
  period; three kinds of figures (totals, account balances,
  balance of balances); conditions window first. Main conditions:
  account (empty = every account, with its sub-accounts),
  customer, level 0-9, cost center with sub-centers, date
  from/to, category, currency with exchange rate and parity type
  (historical/current cost), monthly trial balance. Show
  options: balance of balances (debit balance / credit balance
  columns, on), totals (debit / credit, off), balances (total
  debit balance / total credit balance, off), sub accounts,
  main accounts as a tree with sub-account totals, accounts
  receivable, collective accounts, balanced accounts (movement
  but zero balance, hidden by default), empty accounts (hidden
  by default), posted entries on / unposted off, previous
  balance band with opening entry detail, by category, by
  customer, by account currency, by entry number range, report
  sources. Totals add last-level accounts only, so a main
  account is never added together with its sub-accounts; when
  the entries are balanced, total debit balances equal total
  credit balances.
- **ERPNext — Trial Balance**: fiscal year, from/to date, cost
  center, project, finance book, presentation currency; columns
  opening debit/credit, period debit/credit, closing
  debit/credit; group accounts shown with children (totals then
  double-count if summed flat), net values in opening/closing
  columns optional, zero-value rows filtered, unclosed fiscal
  year P&L balances, period-closing entry options.
- **Odoo — Trial Balance**: date range (month/quarter/year/
  custom), comparison (previous period, same period last year,
  custom), journals, accounts, partners, analytic accounts,
  posted/draft entries, unfold all, cash basis, currency display
  scale; initial balance, period debit/credit, ending balance
  per account; total debit equals total credit; export PDF/XLSX;
  hide zero lines.

## Decision for ShouTech (Man's words govern)

- **No start/options window**: the report opens directly, rich
  filters integrated in its top section in sections side by
  side, like the other account reports. This deliberately
  differs from Al-Ameen's conditions-window-first pattern.
- **Every account listed by default**, empty and balanced
  accounts included (Man: all accounts), with checkboxes to
  hide main, sub, empty or balanced accounts (Al-Ameen options,
  defaulted on instead of off).
- **Visible columns exactly Man's four** after code and name:
  Debit, Credit (period movement), Debit balance, Credit
  balance (closing balance split by side). Opening
  debit/credit, signed opening/closing balance, balance check,
  type, parent, level, line count and last movement are hidden
  columns (ERPNext opening/closing split + Al-Ameen audit
  fields), available from the column chooser.
- **Filters**: scope (account by code or name with children
  from the real parent chain, account type, level,
  customer/supplier party account, cost center with children,
  entry currency, active only), period from/to stacked with
  entry status (posted default, draft/reversed/all — Al-Ameen
  posted/unposted and Odoo posted/draft), search text, display
  (main/sub/empty/balanced checkboxes, balance side, minimum
  balance, sort by code/debit balance/credit balance/name).
- **Main accounts roll up their children**; totals sum
  last-level accounts only and do not change when display
  checkboxes hide rows (Al-Ameen totals rule). The status line
  states balanced, or names the debit-minus-credit difference.
- **Double-click** a row opens the general ledger of that
  account for the same period (Odoo drill-down, ShouTech shape).
- Posted-lines basis and base-currency amounts, company-scoped,
  parameterized SQL, SQLite and PostgreSQL alike; opening is
  every line before the period under the same scope filters, so
  the closing balance reconciles to the ledger and to account
  balance under the same filters.
- Not adopted: currency conversion at a typed current rate,
  monthly trial balance band, by-category/by-customer row
  splitting, entry-number range, comparison period, cash basis
  — no matching stored data or no need beside the ledger and
  account comparison reports; named here as gaps, not built as
  dead controls.
