# Stage 1 — Purchase cycle review + develop (2026-12-08)

Branch: `reduce-latest-2026-12-04`, then synchronized to `reduce`.
Definition of done: Man's `Purchase_cycle.txt` §12 checklist.
Method: audit current code first (docs proved stale in both directions),
compare against the benchmark set, build only the remaining gap.

## Audit verdict on the known open items

| Item | Verdict on current branch |
|---|---|
| Withholding / TDS | Already built (generic configurable rules, invoice-time deduction, reversal mirror, report/certificate). Country-pack content remains Man's decision; nothing country-specific seeded. |
| Cross-currency allocation | Already built (document-currency amount required, realized FX gain/loss posted in-allocation). |
| Posted purchase-return reversal wiring | Already wired: reversing a posted PRT calls `RewindPurchaseReturnMatches` in the reversal transaction and cancels the PRT. |
| PRT warehouse-lineage edge | Lineage validation no longer pins the return warehouse to a NULL original warehouse; material/unit/price/tax lineage and remaining-quantity guards remain enforced. |
| Partial (per-line) requisition conversion | **Was missing — built in this stage** (below). |
| Duplicate supplier liability / landed cost / GRNI | Proven by the P2P harness (50 PASS / 0 FAIL) including GRNI tie-out, landed-cost party credit, PRT unwind/rewind. |

## Comparison table (purchase cycle)

| Dimension | Microsoft Dynamics 365 BC/Finance + Excel/Win11 | SAP Business One / Oracle NetSuite | QuickBooks / Xero / Sage / Zoho Books | ERPNext / Odoo | Al-Ameen V10 / Phenix v10 / Sahli Soft | ShouTech (this stage) |
|---|---|---|---|---|---|---|
| Purpose | Full procure-to-pay with approvals, three-way match, Excel-like grids | Enterprise P2P, landed costs, approval templates | SMB bills, PO, payments, simple approvals | Material Request → RFQ → SQ → PO → Receipt → Invoice → Payment | Strong Arabic windows (Al-Ameen), complete fields/tools (Phenix), flexible designs (Sahli) | Same full chain, offline-first desktop, Arabic RTL + 3 more languages |
| Fields | Vendor, currency/rate, payment terms, dimensions | Incoterms, tax codes, cost centers | Vendor, due date, tax | Required-by, request type, warehouse, department | Rich header fields, schedules for every lookup | Header + line fields persisted; required-by, request type, department, warehouse round-trip |
| Grid/schedule columns | Excel grid, freeze panes, totals | Line grids with UOM conversion | Simple line tables | Qty, rate, UOM, warehouse per line | Excel-like schedules, totals row | Schedule grid + new Convert qty column for partial conversion; totals, zebra, Enter-horizontal |
| Actions/buttons | Ribbon commands, approval actions | Document actions menu | Save/approve/pay | Create PO/RFQ from request, partial quantities | Essential buttons, More menu | Bottom essential buttons; Convert creates PO for selected quantities or all remaining |
| Workflow | Sequential approvals, budget control | Approval templates, budget check | Basic approval | Sequential approval, partial conversion to multiple POs | Approvals with audit | Sequential approvals + budget guard + **partial conversion to multiple POs, cumulative cap** |
| Options | Posting setup, number series | Landed-cost allocation methods | Tax/payment settings | Buying settings, three-way match policy | Deep options governing windows | Options govern behavior; three-way match policy, withholding rules configurable |
| Posting/reports | GRNI, AP aging, inventory valuation | Landed cost capitalization, GRNI reconciliation | AP aging, bill reports | GRNI aging/tie-out, purchase reports | Arabic purchase reports, flexible print designs | GRNI tie-out exact in harness, landed-cost valuation, withholding report, purchase reports |

Adopted pattern: ERPNext/Odoo partial material-request conversion
(per-line quantities, multiple purchase orders, remaining-quantity
tracking) adapted to ShouTech's workflow table without a schema change:
converted quantities are derived from linked purchase-order lines, which
preserve requisition line numbers; the requisition stays Approved until
cumulative conversion covers every line, then becomes Converted.

## Built in this stage

- `ConvertPartialToPurchaseOrderDraftAsync` service API with per-line
  selections; whole conversion now converts only the remaining quantity.
- Cumulative over-conversion rejected; partial conversion audited with a
  `PartiallyConverted` workflow event; latest PO kept on the workflow row.
- Purchase requisition window: Convert qty schedule column (localized
  en/ar/fr/tr); Convert button uses selected quantities when filled,
  otherwise converts all remaining.
- Kern.Tests: partial conversion to two purchase orders, over-conversion
  rejection, remaining-quantity whole conversion, status transitions.

## Gates (this machine)

- App build: 0 errors / 0 warnings.
- Kern.Tests build: 0 errors / 0 warnings (execution on Windows owed).
- P2P harness: 50 PASS / 0 FAIL.
- No migrations touched; FILE_INDEX regenerated; `git diff --check` clean.

## Still owed

Windows pull/rebuild, visual click-through Arabic/English, Kern.Tests
execution, printer checks, live PostgreSQL run. Country withholding
pack content remains Man's decision.

Next stage: Stage 2 — Sales cycle review + develop.
