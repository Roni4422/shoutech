# General Ledger Rebuild — Research and Comparison (2026-12-25)

Man: the general ledger is the most important accounting report and
was very weak, with no fields, not expressing the program's power.
He asked to research its fields, filters and checkboxes on the web,
compare global and local programs, and always choose the best.

## Sources compared

- **Al-Ameen ERP 10 — ledger / account statement**
  (https://docs.alameensoft.com/amn10/accounts/reports/ledger/):
  account or customer, cost center with its branches, counter
  account with its branches, detail level, currency at the line
  date rate, category, user, invoice/voucher conditions, previous
  balance then movements with running balance then totals; optional
  fields for voucher number and origin, previous/final balance,
  original currency, counter account, cost center and audit field;
  options to zero the balance at period start, combine repeated
  accounts in the same voucher, by cost centers, from last
  reconciliation, unposted entries.
- **ERPNext — General Ledger**
  (https://docs.frappe.io/erpnext/general-ledger): company, period,
  account, party, cost center, project, voucher number; grouping
  by account, voucher or party; every line linked to its source
  voucher; counter account and running balance.
- **Odoo — journal items / general ledger**: top filters for
  period, journals, accounts, partners, analytic accounts,
  posted/draft; open an account on its entries; drill from any
  amount to its entries; show all, active or non-zero accounts.

## What ShouTech took (own shape, function only)

The report opens directly (no first options window) with rich
filter sections side by side in the top section, like the
warehouse reports:

- **Scope:** account by code or name with child accounts from the
  real parent chain, account type, account level, counter
  account, customer, supplier (through the party GL account),
  cost center with child centers, currency.
- **Period:** from/to stacked, entry status
  (posted/draft/reversed/all), created by.
- **Sources:** document number search and source-family
  checkboxes — sales, purchases, receipt/payment vouchers,
  cheques, manual journals and other.
- **Values:** amount from/to (base currency), debit/credit side.
- **Display and grouping:** detail lines or grouping by account,
  entry, month or cost center; show opening balance, zero the
  balance at period start, combine a repeated account in the same
  entry, show zero lines, line limit with a truncation note.

Rows carry date, account code/name, document number, description,
counter accounts of the same entry, cost center, debit, credit and
running balance per account from its opening balance; hidden
columns add party, source kind/number, reference, note, invoice
reference, original currency amounts and rate, account
type/parent/level, status, audit mark, creator and poster.
Double-click opens the source operation. Opening balances are per
account under the same scope filters, so the ledger reconciles to
the trial balance; an account with an opening balance and no
movement in the period still shows its opening row.

Not taken: project filter (journal lines carry no project) and
branch filter (journal entries carry no branch; branch lives on
source documents) — a filter with no real source would be
decorative, so both wait for a journal dimension column.
