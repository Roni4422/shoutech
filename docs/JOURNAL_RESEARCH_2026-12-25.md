# General Journal — Research and Comparison (2026-12-25)

Man: the general journal is a report showing all deferred and
non-deferred movements — every voucher in the database and any
movement in the program that affects the accounts. The daily report
merges into it with from/to dates.

## Distinction (Man's definitions govern)

- **General ledger**: deferred/financial movements of an account or
  party that create or settle a receivable/payable, ordered by
  account with opening and running balance.
- **Account statement**: all movements, cash or deferred, for one
  customer/supplier/employee/account.
- **General journal**: all movements, cash or deferred, for the
  whole company, ordered chronologically by voucher/entry. No
  opening balance; the daily report is the same register scoped by
  from/to dates and grouped by day, so it is merged, not separate.

## Sources compared

- **Odoo journal items / journal entry reports**: filters for date
  range, journal (sales/purchases/bank/miscellaneous), partner and
  state (draft/posted); lines carry date, number, reference,
  partner, journal, status, account, label, due date, debit,
  credit; debit/credit totals with a difference check; drill from
  an entry to its source document.
- **ERPNext journal entry / general ledger**: company, period,
  account, party, cost center, voucher number; every line linked
  to its source voucher; counter account.
- **Al-Ameen voucher register / ledger**: account or customer, cost
  center with branches, counter account, currency at line rate,
  user, invoice/voucher conditions, audit field, unposted entries
  option.

## What ShouTech built (own shape, best of the above)

Chronological entry lines with side-by-side top filter sections
(scope / period / sources / values / search / display), every
source family on by default (sales incl. POS and returns,
purchases and returns, receipt/payment vouchers, cheques, manual
journals and other — depreciation, FX, opening, reversal), status
defaulting to All so no voucher hides, account with children,
counter account, customer/supplier, cost center with children,
currency, document number, multi-part search in any order with
Arabic-Indic digits folded, amount range and debit/credit side,
whole-entry debit/credit/difference and line count computed over
all lines of the entry (balance check, unbalanced-only filter),
grouping by entry/day/source/month, newest-first option, limit
with truncation reported, double-click opens the source operation.
