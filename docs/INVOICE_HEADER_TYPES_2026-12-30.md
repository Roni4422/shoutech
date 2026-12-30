# Invoice header homes and behavioral types (P0-1/P0-3, 2026-12-30)

Research before implementation (Man's rule). Functional reference only;
ShouTech keeps its own window, names and arrangement.

## Comparison

- ERPNext: a submitted Sales Invoice records receivable, income and
  output tax in the GL; with Update Stock it also reduces stock and
  posts COGS. A Purchase Invoice records expense/asset, recoverable
  input tax and the supplier liability; a return (credit note)
  reverses sales, tax, receivable and stock. Drafts have no ledger
  effect. (docs.frappe.io/erpnext/sales-invoice,
  how-transactions-affect-the-ledger)
- Odoo: customer invoice, vendor bill, customer credit note and
  vendor refund are distinct behavioral types; posting writes the
  journal entry, bills affect payables, invoices receivables, credit
  notes reduce what the customer owes. Stock moves are separate
  transfers unless configured. (Odoo invoicing book, cybrosys.com)
- Phenix (Man's CSV comparison, names/counts only): ~152 invoice-type
  settings and homeless header facts (insurance, print counter,
  references, representative, UUID) had no ShouTech home.

Chosen ShouTech pattern: one invoice window, Man's 8-field commercial
header unchanged, every other header fact homed in Additional Fields
with persistence, and one central behavior matrix
(`InvPostingPolicy`) declaring per kind: GL, party ledger, stock and
its direction, tax, settlement, credit guard, sign. Posting reads
the matrix; no kind is a name only.

## Header field homes (audit)

8-field header: party, warehouse, party account, statement, date,
cash/credit, currency, equivalence. Document number is the navigator
strip, not a ninth field.

Additional Fields (all persisted, loaded, and reported through the
document): goods account, tax system/code, cost center, sales rep
(representative), due date (purchase), valid till (quotation),
branch, receipt no., reference, export block (incoterm, ports,
country of origin, customs ref, vessel/flight, gross/net weight),
supplier credit-note ref (purchase return), return reason/source,
original document link, journal voucher no.

New homes in migration 222 (both engines, sales + purchase headers):
- `insurance_amount` — insurance charged on the document, entered in
  Additional Fields, persisted, included in the document total
  exactly like the header extra amount.
- `print_count` — incremented on every real print of the document,
  shown read-only in Additional Fields; never user-edited.
- `doc_uuid` — stable document UUID minted at first save, unique per
  company table, for e-invoice/external identity; never changes on
  edit, copy mints a new one.

Stock entry/exit keep warehouse+date+number only; transfer and
opening keep their calm headers. No UI-only header field remains:
every field above round-trips through InvRepo save/load.

## Behavior matrix (enforced in posting)

| Kind | Stock | GL | Party | Tax | Sign |
|---|---|---|---|---|---|
| SalesInvoice | out | yes | receivable | output | + |
| PosSale | out | yes | receivable/tenders | output | + |
| SalesReturn | in | yes | reverses receivable | reverses output | - |
| PurchaseInvoice | in | yes | payable | input | + |
| PurchaseReturn | out | yes | reverses payable | reverses input | - |
| StockIn | in | no | no | no | 0 |
| StockOut | out | no | no | no | 0 |
| OpeningStock | in | no | no | no | 0 |
| StockTransfer | move | no | no | no | 0 |
| InventoryCount | adjust | no | no | no | 0 |
| Quotation | none | no | no | quoted only | 0 |

Service/non-stock lines never move stock on any kind (existing
StkPost gate). Cash/credit commercial totals must be > 0 (existing
guard); stock-only kinds carry no payment allocation, no tax
statement and no party ledger (matrix-enforced).

Proof owed: Windows run (Additional Fields insurance/print count,
print increments), live PostgreSQL migration 222, printer proof.
