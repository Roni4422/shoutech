# Finance/Accounting + Banks/Cheques menu audit (2026-12-16)

Scope: ribbon tabs **Accounts** (37 entries), **Bonds/Vouchers** (15,
including cheques) and **Banks** (4) in `app/Views/MWin.xaml` — 56
entries. Each was traced through its route (`MWin` named buttons,
`RibbonReportRouter`, `RibbonNav`, `RptNav`) to its window and checked
for: opens, Close/basic buttons at the bottom, search-field Enter +
found-row highlight color, table behavior, persistence,
posting/reversal, chart-of-accounts size/usability, RTL, and serial
number handling. Base: `origin/reduce-latest-2026-12-04` (4180ffc1),
branch `fix/menu-purchases-finance`. Windows visual proof is still owed (this
audit ran on Linux; build/tests only).

## Defects found and fixed

1. **All RptBase reports had no Close button** (about 20 finance/bank
   report windows below) and no visible Search action. `RptBase` now
   carries Search + Close in the bottom bar (Refresh/Search/Print/
   Close essential, Columns/Export overflow), Enter in any filter
   field runs the report, a material filter Enter opens the material
   search window, and after a search/refresh the first row is
   selected, scrolled into view and highlighted by the selected-row
   color.
2. **No Close button** in `CcCard`, `CurCard`, `BnkCard`, `JrnWin`,
   `CshWin` (receipt/payment) and `ChqWin` (incoming/outgoing cheque).
   Added to each bottom bar; voucher essential keys now keep Close
   visible instead of Print (Print stays in the overflow menu).
3. **Duplicate ribbon keys opened the wrong window**: "AI financial
   analysis" reused `Accounts.FinancialAnalysis` (opened the local
   ratio window, never the AI assistant) — now `Tools.AI`/`AiWin`.
   "Daily voucher" reused `Bonds.JournalVoucher` — now its own
   `Bonds.DailyVoucher` key (4 languages) routed to the journal
   voucher window.
4. **Chart of accounts (`CoaWin`)**: search Enter did nothing and the
   selected tree row used `BackgroundBrush` (invisible against the
   window). Enter now selects the best match, expands ancestors,
   brings the row into view and highlights it with
   `SurfaceSelectedBrush` (picker mode accepts on Enter). Window
   shrunk 1280x780 to 980x620, column minimums reduced so tree+card
   fit the 660 minimum, and forced physical-right positioning
   (ignored RTL and saved geometry) removed in favour of
   CenterOwner + central geometry persistence.
5. **Grids on unselected tabs never got table behavior**: `BaseWin`
   attached Ctrl+F search/layout/Excel cell contract by visual tree
   only, so tabbed tables (tax register/withholding, report Analysis
   tab) missed it. Attachment now walks visual + logical trees and
   attaches each distinct grid once.
6. **Installments search**: Enter in party/status filter now searches
   (was side-button only) and highlights the first matching plan row.
7. **Fixed assets**: Enter in the code field searches the register and
   selects/highlights/loads the matching row (no match keeps the
   typed code for a new asset).
8. **Cost-center tree** showed English names in Arabic UI
   (`NameEn` always preferred); display name is now language-aware.
9. **Tax programs** grid headers were raw English property names
   until a language switch; localized on column generation.
10. **Tax period report**: Refresh sat in the top filter row and Close
    was a lone full-width bottom button; both now sit together in the
    bottom bar, and Enter in either date field runs the report.
11. **AI assistant**: bottom bar now end-aligned (mirrors in RTL),
    window minimum size set, example chips re-localize live.

Guard tests: `tests/Kern.Tests/FinMenuT.cs` (unique+routed finance
ribbon keys, bottom Close on every finance window, report/COA/
installment search-Enter + row highlight wiring).

## Per-entry result

Legend: OK = opens, bottom basic buttons, table/search/RTL/serial as
applicable; FIXED = defect above repaired in this branch.

### Accounts tab

| Entry | Window | Result |
|---|---|---|
| Chart of accounts | CoaWin (+AccCardPanel) | FIXED (4) |
| Account card | AccCard | OK — serial navigator, bottom New/Save/Edit/Disable/Delete/Statement/Close |
| Cost center | CcListWin | FIXED (8); bottom New/New Child/Edit/Toggle/Delete/Print/Refresh/Close |
| Cost center card | CcCard | FIXED (2); serial navigator |
| Link to accounts | CcListWin | OK — same cost-center tree (linking surface) |
| Fixed assets | AssetWin | FIXED (7); save/delete, post/reverse depreciation, acquire/dispose/reverse posting |
| Cost center report | CostCenterRptWin (RptBase) | FIXED (1) |
| Cost center material movement | MatMoveWin (RptBase) | FIXED (1) |
| Cost center trial balance | CostCenterTrialWin (RptBase) | FIXED (1) |
| Tax configuration | TaxSetupWin | OK — bottom New/Save/Refresh/Close, rules grid localized |
| Tax period report | TaxReportWin | FIXED (10) |
| Tax programs | TaxProgWin | FIXED (9); bottom New/Add pack/Save/Refresh/Close |
| Define currency | CurCard | FIXED (2); serial navigator, rates grid |
| Currency rates bulletin | CurCard | OK — same card, rates history grid is the bulletin |
| Average currency rates | AvgRateWin (RptBase) | FIXED (1) |
| Exchange rate differences | ExchangeDiffWin (RptBase) | FIXED (1) |
| General ledger | AccStmtWin (RptBase) | FIXED (1) |
| Customer statement | CustStmtWin (RptBase) | FIXED (1) |
| General journal | JrnListWin (RptBase) | FIXED (1) |
| Daily report | JrnListWin (RptBase) | FIXED (1) — journal register scoped by date filters |
| Account movement chart | AccMoveChartWin (RptBase) | FIXED (1) |
| Account balance | AccBalWin (RptBase) | FIXED (1) |
| Branch account movement | BranchAccMoveWin (RptBase) | FIXED (1) |
| Trial balance | TrialBalanceWin (RptBase) | FIXED (1) |
| Operations | ClosingAccountsWin (RptBase) | FIXED (1) |
| Trading | ClosingAccountsWin (RptBase) | FIXED (1) |
| Profit and loss | IncStmtWin (RptBase) | FIXED (1) |
| Balance sheet | BalSheetWin (RptBase) | FIXED (1) |
| Income statement | IncStmtWin (RptBase) | FIXED (1) |
| Cash flow statement | CashFlowWin (RptBase) | FIXED (1) |
| Inactive accounts | DormantWin (RptBase) | FIXED (1) |
| Receivables aging | CustAgingWin (RptBase) | FIXED (1) |
| Payment reconciliation | PayRecWin | OK — allocate/suggest/unallocate/refund/Refresh/Close bottom |
| Collection ratios | CollectionRatesWin (RptBase) | FIXED (1) |
| Account comparison | AccCompareWin (RptBase) | FIXED (1) |
| Local financial analysis | FinancialAnalysisWin | OK — Refresh/Close bottom, ratio grid |
| AI financial analysis | AiWin | FIXED (3, 11); Enter asks, Approve/Reject/Close bottom |

### Bonds (vouchers/cheques) tab

| Entry | Window | Result |
|---|---|---|
| Journal voucher | JrnWin | FIXED (2); serial search/nav, save/post/reverse/delete-to-bin, account lookup Enter/F9 |
| Receipt voucher | CshWin (Receipt) | FIXED (2); serial, save/post/reverse/delete |
| Payment voucher | CshWin (Payment) | FIXED (2); serial, save/post/reverse/delete |
| Daily voucher | JrnWin | FIXED (3) — own key/label |
| Cash journal | CashJournalWin (RptBase) | FIXED (1) |
| Define voucher patterns | DefManagerWin (VoucherTypes) | OK — New/Save/Delete/Toggle/Refresh/Close bottom |
| Installments | InstallmentsWin | FIXED (6); create/collect/delete persist + party-ledger posting on collect |
| Search installments | InstallmentsWin | FIXED (6) — filter bar is the search mode |
| Incoming check | ChqWin (Incoming) | FIXED (2); serial batch search, deposit/clear/bounce/endorse/cancel lifecycle posting |
| Outgoing check | ChqWin (Outgoing) | FIXED (2); inverse GL via kind |
| Define negotiable instruments | DefManagerWin (SecurityTypes) | OK |
| Search negotiable instruments | ChqListWin | OK — status/direction filters refresh on change; deposit/clear/bounce/endorse/cancel/print/Refresh/Close bottom |
| Payment patterns | DefManagerWin (PaymentTypes) | OK |
| Define payment patterns | DefManagerWin (PaymentTypes) | OK — duplicate entry, same window (see gaps) |
| Monitor and edit vouchers | JrnListWin (RptBase) | FIXED (1) |

### Banks tab

| Entry | Window | Result |
|---|---|---|
| Define banks | BnkCard | FIXED (2); serial navigator |
| Estimated bank statement | BankEstimateWin (RptBase) | FIXED (1) |
| Bank reconciliation | BankRecWin (+BankImportWin) | OK — mark/save/match/close-statement/import/Refresh/Close bottom |
| Bank balances | BankBalancesWin (RptBase) | FIXED (1) |

## Remaining gaps (not fixed here)

- Windows visual/RTL/keyboard proof for every window above is still
  owed on Man's machine; Linux build/tests do not prove WPF layout.
- Duplicate-purpose entries remain by design/one-window policy:
  Define currency = Currency rates bulletin (CurCard), Payment
  patterns = Define payment patterns, Cost center = Link to
  accounts, Installments = Search installments, Profit and loss =
  Income statement. Removing or differentiating them is a menu-design
  decision for Man.
- `AssetWin`, tax windows and definition managers have no central
  serial number bar (list+editor windows; code fields search/select
  where applicable). Adding the full navigator is a larger change.
- Known posting gaps from the 2026-12-16 audit list were not in this
  branch's base and remain open elsewhere: supplier cheque/payment
  three-way-match bypass, cheque transition atomicity follow-ups.
- Report windows are read-only by design: no posting/reversal there;
  drill-through exists only where a report implements it.
