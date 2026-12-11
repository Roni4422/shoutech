# P1 — Purchase reports catalog + GRNI closing (2026-12-11)

Branch: `p1-purrpt` from `ebdd9e42`. Not pushed/merged by this task.

## Audit verdict

Sales had a full catalog (by period/customer/warehouse/group,
returns, contracts, reps); purchases had only the invoice list,
supplier balances/aging/statement and the GRNI detail/exceptions
window. The custom-report/scheduled source registry (`RptRun`) had
28 sources and no purchase aggregates. There was no way to freeze a
GRNI period-end tie-out as saved/approved evidence.

## Built

- **Queries** (`RptQuery`, `PurFlt` mirror of `SalFlt`): purchases by
  supplier (paid/open split, share %), by material (qty, weighted
  avg base price, supplier count, last purchase), by period
  (day/month/year), by warehouse, by material group, purchase
  returns (with original invoice), and sales by material (the sales
  gap). All posted-only, PUR net of PRT (SAL/POS net of SRT), base
  currency (`grand_total * exchange_rate`), dual purchase company-key
  join (manual code key + chain Guid key), shared parameterized
  supplier/cost-center/currency filter fragment. All views reconcile
  to the same period net.
- **Windows** (`PurRpt.cs`, `SalByMatWin`): one `RptBase` window per
  report, totals row, Analysis tab, export/print from the base;
  double-click drills to the supplier statement (by-supplier,
  returns) via a new central `RptBase` drill hook. New central
  `RptFltKind.Supplier` filter. Ribbon: new Reports ▸ Purchases
  group (7 buttons) + Sales by material; `RptNav` gates purchases on
  `PURCH.REPORTS.VIEW`, sales-by-material on `SALES.REPORTS.VIEW`.
- **Registry**: `RptRun` sources 28 → 36 (7 purchase/sales aggregates
  + `GrniClosings`), so the custom-report designer and scheduled
  reports run them through the same execution path.
- **GRNI closing** (`GrniClose` + `GrniCloseWin`, migration **174**
  `174_purchase_grni_closing` SQLite + PostgreSQL, bundled into
  `pur.sql`, checksums regenerated): Save freezes the tie-out on the
  GrniWin boundary contract (optional from-date bounds both sides;
  detail cross-checked against the control figure before saving) as
  a Draft; re-save refreshes the draft; Approve locks it
  (approver/stamp, audit log); approved boundaries cannot be
  re-saved or re-approved. One live closing per company+boundary
  (partial unique index). Permissions `PURCH.GRNI.MANAGE`
  (admin+user) / `PURCH.GRNI.APPROVE` (admin, sensitive), seeded by
  174. Extra bottom-bar actions come from a new central `RptBase`
  hook; existing reports keep exactly the essential four buttons.
- **Localization**: all titles/columns/filters/group in en/ar/fr/tr.
- **Tests** (`tests/Kern.Tests/PurRptT.cs`): cross-view
  reconciliation across both company-key spellings, draft/other-
  company exclusion, filters, returns, sales-by-material, GRNI
  closing lifecycle, registry execution. Execution needs Windows like the rest of Kern.Tests.
  Build: first app build found 2 errors (missing Domain using in
  GrniWin.cs), fixed; the confirming rebuild was stopped on the
  parent's instruction to skip the full build (parent builds the
  merged tree once) — so compile of the final tree is UNVERIFIED.

## Gaps / owed

- Windows visual/RTL check of the 8 new windows + ribbon group, and
  Kern.Tests execution, still owed (Linux compile only here).
- Live PostgreSQL run of migration 174 + queries owed; SQL is
  provider-neutral by construction (same patterns as sales catalog).
- No maker-checker rule on GRNI approval (approver may be the saver
  if they hold both rights); separation is by permission assignment.
- Drill-through only where a target window supports pre-filtering
  (supplier statement); by-material/by-period have no drill target
  yet. Purchase returns show document-currency amounts (sales
  returns convention), not base.
- Migration number 174 assumes 170–173 are taken by parallel work;
  renumber at integration if that assumption is wrong.
