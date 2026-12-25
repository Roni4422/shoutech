# Voucher Monitor — research (2026-12-25)

Man: the last vouchers window, monitor/adjust vouchers, is dangerous
and must not appear except for the admin. It should monitor vouchers
automatically and show voucher errors automatically — voucher
numbers, exchange-rate deviation, and the other kinds of voucher
checks.

## Benchmarks

- **Al-Ameen ERP 10, currency-rate audit** (docs.alameensoft.com):
  compares the parity rate of every invoice, voucher, negotiable
  instrument and entry with the currency-rates bulletin on its date,
  lists the differing documents with document rate, bulletin rate and
  equivalents, audit-only first. ShouTech takes the audit half:
  deviation is shown, never silently corrected; fixing belongs to
  the originating window or a compensating reversal.
- **ERPNext journal controls**: debit must equal credit, naming
  series continuity (duplicates and gaps break audit completeness),
  exchange rate reviewed at the source document, reversal as the
  one-way correction path, role restriction on journal access.
- **Odoo**: journal items audit by journal/partner/analytic, posted
  vs draft states.

## ShouTech shape

Admin only at three gates: ribbon group hidden, route refused,
window returns nothing for a non-admin. Report buttons only
(Preview/Print/Close). Automatic checks: unbalanced, no/single
line, missing/duplicate/gapped/out-of-order numbering, FX
deviation from the bulletin (threshold filter, default 0.5%),
foreign rate 1, base rate not 1, base amount not original x rate,
inactive/group/deleted/missing account, zero/both-side/negative
line, closed/mismatched/missing fiscal period, future date, old
draft, missing poster/description/source number, broken reversal
link, suspected duplicate. Double-click opens the source
operation where the fix belongs.
