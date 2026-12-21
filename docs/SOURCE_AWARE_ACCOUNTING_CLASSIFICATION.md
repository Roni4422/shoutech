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
| Purchase invoice or return | Purchases | Purchases only | Yes |
| Receipt allocated to a prior sales invoice | Settlement | Neither | No new P&L |
| Payment allocated to a prior purchase invoice | Settlement | Neither | No new P&L |
| Direct cash receipt explicitly marked Sale | Sales | Sales | Yes |
| Direct cash payment explicitly marked Purchase | Purchases | Purchases | Yes |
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
