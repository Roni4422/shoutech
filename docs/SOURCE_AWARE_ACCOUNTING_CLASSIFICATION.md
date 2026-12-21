# Source-aware accounting classification

## Policy

Every posted financial transaction has three independent identities:

1. **Source kind** — the document or workflow that created the posting.
2. **Transaction nature** — what the economic event actually represents.
3. **Report class** — which operational report and financial statement category may include it.

The classifier must never infer the business nature from debit/credit direction or account names.

## Posting and report rules

| Source / event | Report class | Sales / purchases reports | Profit or loss |
|---|---|---|---|
| Sales invoice or return | Sales | Sales only | Yes |
| Purchase invoice or return | Purchases | Purchases only | No immediate P&L; inventory/expense posting determines timing |
| Receipt allocated to a prior sales invoice | Settlement | Neither | No new P&L |
| Payment allocated to a prior purchase invoice | Settlement | Neither | No new P&L |
| Direct cash receipt explicitly marked Sale | Sales | Sales | Yes |
| Direct cash payment explicitly marked Purchase | Purchases | Purchases | No immediate P&L for stock purchases; expense nature is classified separately |
| Incidental cash receipt | Other income | Neither | Yes |
| Operating cash payment | Other expenses | Neither | Yes |
| Bank interest | Interest income | Neither | Yes |
| FX gain / loss | FX gain / loss | Neither | Yes |
| Fixed-asset acquisition | Fixed-asset acquisition | Neither | No immediate P&L |
| Fixed-asset disposal | Fixed-asset disposal | Neither | Disposal gain/loss only |
| Depreciation | Depreciation | Neither | Yes |
| Internal cash/bank transfer | Balance-sheet only | Neither | No |

A cash receipt/payment that settles an existing invoice remains a settlement even if the voucher line carries a conflicting declared nature. The settlement source reference is authoritative and must point to the original invoice.

## Controls

- A direct cashbook or journal transaction requires an explicit nature.
- A cash receipt cannot be called a purchase; a cash payment cannot be called a sale.
- Fixed-asset acquisition/disposal is never included in commercial sales/purchases.
- Asset disposal gains/losses use dedicated accounts and remain outside revenue.
- Settlement references require source type and source ID; the source number is retained for navigation.
- Posted transaction classification is immutable. Corrections use reversal/replacement postings.
- Sales and purchase reports must filter by report class, not by cash direction or account type.
- Cash movement reports remain independent from sales/purchase reports.

## ERP alignment

This design keeps the source-document/journal separation used by Microsoft Dynamics 365 Business Central, ERPNext and Odoo; the voucher-first traceability expected in Al Ameen ERP; and the posting/group separation common to Phenix. It preserves ShouTech's own voucher series and central JRN numbering.

The domain classifier is the single policy entry point. The next integration boundary is persistence on journal headers, capture in receipt/payment/journal screens, and report-source filtering. Do not silently infer or backfill historical voucher intent from account names.

## Implementation in v3

- Migration 170 adds the company-scoped `journal_entry_classifications` table.
- Migrations 171 and 172 backfill only source types whose economic nature is provable from the source document: sales/purchase invoices and returns, and asset depreciation. Historical receipt/payment vouchers and manual journals are deliberately not guessed from account names.
- `JournalService` persists classification with the draft in the same database transaction and restores it when a journal is reopened.
- Receipt and payment voucher windows require an explicit nature. A customer/supplier-linked voucher must be a settlement; supplier advances must also be settlements. The repository refuses to post an RCV/PAY/JV draft unless its stored classification matches the voucher series.
- Manual journal vouchers require an explicit nature and support sale, purchase, other income/expense, interest, FX gain/loss, adjustment and internal transfer.
- The automatic GL posting path classifies sales/POS invoices, sales returns, purchase invoices, purchase returns and depreciation by their source document type.
- Reversal journals inherit the original classification, with the reversal sign applied by the report query.
- The Reports ribbon now exposes an Accounting Transactions register for classified RCV/PAY/JV entries. Double-click opens the original cash voucher or journal voucher; reversal rows net the source and link back to that source.
- Direct cash receipt sales are separately shown in the sales-by-period, customer, warehouse and material-group summaries. Because these vouchers do not carry material lines, they appear in an explicit non-itemized cashbook bucket; no quantity, warehouse, material or tax allocation is fabricated.
- Manual journal entries explicitly marked as Sales or Purchases remain visible in the classification register. Their voucher total is shown separately from base-currency amount; they are not silently treated as itemized invoice sales/purchases.
- Direct cash receipt sales are included in the sales period, customer, warehouse and material-group summaries as a separate non-itemized bucket. Manual-journal sales are not included in those summaries until their revenue/tax amount can be isolated safely from other journal lines. Direct cash purchases and manual-journal purchases are available in the classification register; the purchase-invoice list remains invoice-only.

## Reporting boundary

The classification register is the authoritative voucher-level view. It intentionally does not fabricate material, quantity, warehouse or tax-line allocation for direct cash sales recorded without item lines. Those sales are classified as Sales, but material-level reports must continue to show only itemized sales documents unless a separate itemized cash-sale workflow supplies real material lines. Likewise, historical cash vouchers remain unclassified until a user makes an explicit, auditable correction; the system does not guess their nature.

## Fixed-asset workflow boundary

The classifier has dedicated `FixedAssetAcquisition` and `FixedAssetDisposal` source/nature/report classes, and tests ensure they never enter commercial purchases or sales. The current asset module still needs its dedicated acquisition/disposal posting workflow wired to these source kinds. Until that workflow is connected, do not use a sales invoice or a general journal voucher as a substitute for asset disposal.
