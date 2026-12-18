# Branch analysis into reduce-latest — 2026-12-08

Target: `reduce-latest-2026-12-04`. Method: fetch all remote heads; compare ancestry, unique commits, changed files, value, duplication, stale status, conflict/workflow risk against Man's rules (POWER Al-Ameen, COMPLETE Phenix, FLEXIBLE Sahli Soft, Microsoft shape/behavior/options/languages/alignment, complete pillars, no dead controls).

## Merged / ported (better than target)
- `feature/sales-settlement-coa`: chart-based sales settlement account flow, credit-customer enforcement, legacy cash/bank label resolution, Arabic fallback matching, cheque bank resolution, cash voucher chart defaults, plus tests. Ported by cherry-pick (unrelated snapshot history; blind merge would regress newer target files). Conflict fixes kept target account tuple shape (`Name`/`NameAr`).
- Per-unit sales price resolution (`2e030747`) + test (`71dd2bc6`) from sales branches: sales prices resolve from each material unit row.
- Native Windows title-bar buttons adopted per Man: `UseAeroCaptionButtons=True` centrally and on MWin; custom-drawn caption buttons hidden; title bar follows `AppFlowDirection` so the window name sits opposite the native buttons (title left/buttons right in LTR; title right/buttons left in Arabic RTL). Alignment audit passes.

## Already contained in target
- `archive/reduce-latest-before-integration-2026-12-06`, `feature/grid-header-sorting`, `feature/main-dashboard`, `feature/window-chrome-controls`, `fix/ci-material-card-test-fixtures-2026-12-07`, `fix/compact-invoice-voucher-layout-2026-12-07`, `integration/draggable-recycle-bin`, `integration/resolve-wpf-clock-conflicts-2026-12-07`, `integration/window-chrome-controls`.
- Grid sorting, dashboard, draggable recycle bin, compact invoice/voucher layout, material-card fixtures, WPF flip-clock fixes are already in target history/content.

## Partially useful but superseded / not merged
- `ci/verify-reduce-latest-baseline-2026-12-07`: only HelpWin change removes `INativeWindowChrome`; target already has CA1859 fix with native chrome preserved, so merging would regress.
- `feature/draggable-recycle-bin`: integration version already contained; feature tip is older than target MWin.
- `validation/grid-header-sorting`: grid sorting content identical to target.
- `validation/main-dashboard`, `validation/main-dashboard-final`, `fix/wpf-flip-clock-projection`: dashboard/clock work already integrated through newer target merges; remaining diffs are older bases.
- Sales variants `feature/sales-coa-payment-accounts`, `feature/sales-invoice-ledger-accounts`, `feature/sales-coa-database-payment-accounts`, `verify/sales-settlement-coa`: overlapping settlement implementations; the most complete settlement line was ported instead of merging duplicates.

## Stale / archive / unrelated snapshot lines (not merged)
- `main`, `reduce`, `reduce-before-restore-2026-12-06`, `reduce-v2`, `archive/reduce-before-integration-2026-12-06`, `integrate/reduce-inventory-pos`, `integrate/reduce-inventory-pos-v2`, `integration/resolve-reduce-conflicts-2026-12-06`, `feature/larger-window-caption-controls`: older or unrelated histories; blind merge would regress target and/or touch workflow files (token lacks workflow scope). Caption sizing in target already restored native sizing; native buttons now adopted centrally.

## Gates
- App build 0 errors / 0 warnings; Kern.Tests build 0/0; RTL audit 211 windows, 0 pins; dashboard audit 0 failures; FILE_INDEX regenerated; diff check clean.
- Windows visual/printer/Kern.Tests execution/PostgreSQL proof remains owed on Man's Windows machine.
