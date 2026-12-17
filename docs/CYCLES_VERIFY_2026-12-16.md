# Cycles Interconnection Verification — 2026-12-16

Base: `origin/reduce-latest-2026-12-04` (53b0ba9b), branch `fix/cycles-verify`.
Scope: connected posting / reversal / ledger / stock / party integrity across
all cycles. Windows are owned by the menu agents and were not touched.
Benchmarks: Business Central, SAP S/4HANA, ERPNext, Odoo, Al-Ameen 10,
Phenix 10, Sahli Soft. Pattern chosen per area is the strongest of those,
adapted to ShouTech (offline-first, SQLite + PostgreSQL, Arabic-first).

## Comparison per cycle

| Cycle | Best benchmark pattern | ShouTech state found | Verdict |
|---|---|---|---|
| Purchase (req→PO→receipt→GRNI→3-way→invoice→payment) | BC/SAP: header charges/discounts allocated to item cost + GR/IR at receipt; invoice clears GR/IR, only true price/FX diff to variance | Chain, GRNI 2203, 1%/5% match, payment block strong; BUT header terms were booked only at invoice, so agreed discount/extra landed in purchase-price variance and stock was valued at line price | **Fixed here** (allocation at receipt) |
| Sales (quote→order→delivery→invoice→AR→receipt) | ERPNext/BC: stock+COGS at delivery/invoice once, AR subledger = GL control, returns mirror | Converted + manual paths post stock/COGS/party ledger in one transaction; reservation + bin pick connected | Connected; no new defect in scope |
| Finance (cash/bank/cheques/settlements) | BC: settlement discount/FX legs mirrored in subledger; cheque lifecycle atomic | Settlement/FX mirror present; cheque atomicity owned by parallel `fix/chq-atomic` agent | Connected except parallel-owned item |
| Accounting (GL, periods, year close, reversal) | SAP/BC: balanced immutable journals, compensating reversal, period gates | GlPosting balanced + duplicate guard + mirror reversal; legal hold guards sales/purchase/journal subjects | Connected; legal-hold exhaustive surfaces remain a gap |
| Inventory (valuation, bins, batch/serial, count, transfer) | SAP/BC: every stock issue moves bins + valuation + GL together | Warranty replacement issued stock+GL but skipped bins; repair parts did not exist | **Fixed here** (parts + bins) |
| POS | BC/Odoo: shift close posts drawer cash/over-short to GL | Owned by parallel `fix/pos-shift-gl` agent | Parallel-owned |
| Manufacturing | SAP: staged issue/finish/close with WIP + variance; service-layer authorization | Staged workflow connected; service layer had NO permission gate (windows only) | **Fixed here** (RBAC) |
| HR / Payroll | BC/ERPNext: payroll post/reverse, leave approve, settlement post are separate authorized operations | Operations connected to GL; service layer had NO permission gate | **Fixed here** (RBAC) |
| CRM / Service | Dynamics/ERPNext: lead conversion creates party once; service parts issue from stock | Conversion/quotation ungated at service layer; warranty repair parts missing | **Fixed here** (RBAC + parts) |
| Assets / Projects / Reports | BC: acquisition/depreciation/disposal GL; reports tie subledger to GL control | Asset GL present (mig 179); GRNI report used line amounts only, so it would diverge from GL 2203 once header terms allocate at receipt | **Fixed here** (GRNI report net factor) |

## Defects fixed at cause

1. **PO header terms → variance instead of inventory/GRNI** (`OrdDcR.cs`,
   `PurMatchRepo.cs`, `Rpt.cs`). Receipt now carries its pro-rata share of
   the PO header discount/extra on its own header, folds it into stock unit
   cost and the GRNI journal (inventory/non-stock split proportional,
   rounding residue on the non-stock leg). Invoice matching clears GRNI at
   the net receipt value; the three-way evaluation's expected side is
   computed per matched receipt line (legacy line-only receipts still
   re-apply the PO factor, new receipts do not double-count), in both the
   posting evaluation and the on-demand re-evaluation. Receipt returns
   unwind GRNI at net value and carry their share of the terms. The three
   GRNI report queries (detail, reconciliation, by-period) apply the same
   receipt net factor, so report = GL 2203.
2. **Warranty repair parts moved no stock/GL** (`Warranty.cs`). Approved
   Repair claims accept `WarrantyRepairPart` lines: issued through
   StockValuationEngine + bins in the decision transaction, expensed with
   the external repair cost in one journal (Dr expense / Cr part inventory
   accounts / Cr credit account); stored `repair_cost` is the total.
   Service/non-stock parts are refused (book as external cost). The
   replacement path now also decrements bins like every other issue.
3. **Service-layer permissions missing in HR/CRM/manufacturing**
   (`HrService.cs`, `CrmService.cs`, `MfgOdS.cs`, `AppHost.cs` wiring).
   AssetService predicate pattern: composition root passes
   `Permissions.Has`; payroll post/reverse, leave approve/reject (+override
   separately), loan create/cancel, settlement post/reverse, bank file,
   lead conversion, quotation creation, manufacturing post/cancel and
   staged confirm/issue/return/finish/close now throw the cataloged
   permission error for a direct caller without the permission.

## Evidence

- Tests extended/added: `OrdChT.ThreeWayMatch_HeaderDiscountExtra_*`
  (receipt header terms stored, stock value 57 not 60, GL 2203 net zero
  after invoice, agreed terms Pass, supplier extra beyond PO still
  Blocks), `BtSerT.Warranty_Replace_*` (repair part + external cost:
  stock empty, Dr 401 60 / Cr 1203 50 / Cr 2201 10, total repair cost 60),
  `CycVerT` (HR/CRM/MFG permission denial before any DB access).
- Build: `~/.dotnet10/dotnet build tests/Kern.Tests/Kern.Tests.csproj
  -m:1` — **0 warnings, 0 errors** (25 min under parallel-agent load;
  first attempt lost to a VM restart, rebuilt once).
- Test execution could NOT complete on this Linux machine: the test
  project targets net10.0-windows and `Microsoft.WindowsDesktop.App`
  is absent; removing it from the bin runtimeconfig makes testhost
  hang on assembly load. The three targeted tests compile and must
  run in Windows CI / Man's Windows run — not claimed as passed here.

## Remaining gaps (named, not hidden)

- Legal hold guards only sales/purchase/journal subjects; cheques, POS
  sessions, payroll runs, manufacturing orders, fixed assets are not yet
  hold subjects (needs subject-table extension + mutation gates per path).
- Cheque transition atomicity, POS shift-close GL, sales commission
  clawback: parallel agents own these (`fix/chq-atomic`, `fix/pos-shift-gl`,
  `fix/commissions`); not duplicated here.
- Supplier cheque/payment-voucher three-way bypass: fixed on
  `fix/pay-3way`, already merged into local `reduce-latest`, not in this
  branch's origin base.
- Warranty parts have no window UI yet (menu agents own windows); the
  service API is ready for it. Batch-tracked parts need batch allocation
  input on the part record before a window exposes them.
- Partial-receipt header allocation rounding: **closed** after this
  note — allocation is cumulative (`CumulativeCarriedShare` in
  `OrdDcR.cs`: rounded share through this document minus rounded
  share before it), so partial receipts/invoices/returns sum to the
  PO header total exactly at completion; proven by
  `PartialReceipts_HeaderTermsCumulativeRounding_SumsToPoTotal`.
- Windows visual run + live PostgreSQL proof still owed (cannot run here);
  build/test success is not Windows proof.
