# Cycles Interconnection Audit — 2026-12-11

Base: `95f074cd` on `reduce-latest-2026-12-04`. Read-only audit of every cycle
end-to-end (document -> stock -> GL -> subledger -> report -> reversal), then
fixes in disjoint parallel branches merged into `audit/cycles-interconnected`.
Build success is not Windows proof; live PostgreSQL/printer proof still owed.

## Verdict
Not commercially safe yet. Chain purchase path (PO->receipt->GRNI 2203->match
1%/5%->payment block) and GL core (balanced, duplicate guard, mirror reversal)
are strong. Defects concentrate where a second path (manual invoice, legacy
manufacturing Post, UI year-close, recurring, order conversion) bypasses the
canonical engine, and in report/company-key inconsistencies.

## P0 found (fixing in this round)
- Finance: seeded COA types derived from first code digit — revenue 301 becomes
  EQUITY, expense 505/509 become REVENUE, equity 2104 becomes LIABILITY
  (`Accounting.cs:284`, `Company.cs` seeding). Opening-balance equity `32`
  does not exist in templates (retained earnings is `2104`).
  UI year-close flips flags bypassing checked engine; no closing entry.
- Purchase/inventory: manual purchase debits Purchases 402, never Inventory,
  while stock rises and sales credit Inventory (`InvRepo.cs:5874`) — GL vs
  stock valuation diverge by construction. Manual receipt cost ignores line
  discount and FX (`StkPost.cs:145`). Count posts stock value with no GL.
  Bins only on manual path; bin qty is line qty not base qty; directed pick
  ignores expiry. PG `COALESCE(bool,0)` crashes QC/bin paths.
- Sales/AR/POS: duplicate material lines each emit full grouped COGS
  (`InvRepo.cs:5620`). Partial POS refund writes full base amount to party
  ledger. Settlement discount/FX GL legs have no party-ledger mirror; realized
  FX missing when payment currency = invoice currency at changed rate.
  Recurring SAL posts revenue with no stock/COGS/commission. Editing a
  consolidated invoice draft strips source attribution -> COGS 0, 1215 stranded.
- Manufacturing/CRM/reports: legacy one-step Post puts all-line cost+overhead
  into FG stock, GL only raw (`MfgOdR.cs:361`). Staged cancel reverses scrap
  GL but leaves valued scrap stock. CRM document link cross-company
  (`CrmRp.cs:1012`). Report authorization source-blind (custom/scheduled/
  standard windows). Projects have no cost/billing/WIP dimension at all.
- Reports: inventory reconciliation missing `$asOfText` bind (valuation 0 /
  PG error); sales reports filter company code only, chain docs store GUID and
  vanish; AR recon nets 2206 advances against GL 1201 (permanent false diff).

## P1 backlog (next rounds, in order)
Cheque bounce non-atomic + collected cheque cannot bounce; bank recon match
stealing + closed statement editable; duplicate ZATCA clearance possible;
fixed assets no acquisition/disposal GL; backup exports other companies'
company_code tables (tax/e-invoice incl. secrets), no snapshot, attachments
materialized after commit under source company folder; order->invoice born-
Posted bypassing approval/bin/commission; chain delivery/conversion no bin
effects; POS return/exchange no idempotency, sync not transactional outbox,
drawer movements no GL; commission basis incl. tax, txn currency as base, no
clawback on chain reversal; receipt reversal loses batch/serial identity and
backdates; three-way variance ignores header discount/extra; supplier advance
has no refund and PO cancel ignores advances; BOM versions mutable in place;
by-product share repeats per partial finish; standard cost not rolled;
payroll no proration, retroactive attendance after posting, loan over-recovery;
warranty repair/replace and service requests move no stock/GL; legal hold
guards only bin/purge; audit gaps (COA, cheque, bank, assets, e-invoice).

## Coordination
Parallel sessions (169 sync/password, friend-notes P1 archive/bins/reversals/
HR/reports, family audit) were not touched. Fixes landed on disjoint branches
`audit/fix-coa`, `audit/fix-invrepo`, `audit/fix-mfgcrm`, `audit/fix-purchase`,
`audit/fix-reports`, merged into `audit/cycles-interconnected` for parent
integration into `reduce latest`, then sync to `reduce` + CI. `v3` not merged;
`reduce-v2` untouched.

Merged into reduce-latest 2026-12-11: COA repair migration renumbered 175 -> 177 at merge (175 is audit hash chain, 176 unified approval); report company dual-key fix combined with catalog filter matrix.

## P1 round merged 2026-12-11
Bank/cheque (178), assets/backup/ZATCA (179, renumbered at merge),
order/POS/commission (180), purchase/manufacturing/HR/warranty/legal
hold (182). Combined build app + Kern.Tests 0/0; migcheck 347 OK.
Remaining named gaps: other cheque transitions atomicity, ZATCA
unknown-outcome operator UI, native invoice reversal commission
clawback, drawer clearing reconciliation, warranty repair parts,
GRNI header terms booking decision, legal-hold exhaustive surfaces.
Windows/PostgreSQL live proof owed.
