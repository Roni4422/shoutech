# Menu audit — Sales+POS, Manufacturing+HR+CRM/Reports/Tools (2026-12-16)

Base: `origin/reduce-latest-2026-12-04` (53b0ba9b). Branch:
`fix/menu-sales-mfg-crm` (local only, not pushed). Consolidates the
four existing menu branches (`fix/menu-sales-pos`, `fix/menu-mfg-hr`,
`fix/menu-mfg-hr-crm`, `fix/menu-crm-reports-tools`, all based on
4180ffc1) onto the current base, resolving overlaps as unions.
Scope: 137 ribbon entries — Invoices>Sales group (6) + POS tab (13) +
Sales Representative tab (11) + Manufacturing (14) + HR (13) +
Customers-tab CRM/Services (7) + Reports tab (44) + Tools tab (29).
Per window checked: opens/routing, Close/basic buttons at the bottom,
search-field Enter, chosen-row colour/highlight, tables, persistence,
posting/reversal, RTL, serial/code behaviour, family uniformity.
Static audit + Linux build/tests; Windows click-through (Arabic +
English, keyboard, printers, live PostgreSQL) is still owed and is
not claimed here. Nothing below is sale-ready evidence by itself.

## Central defects (fixed once, all menus benefit)

1. Row colour barely changed: schedules select by cell, selected-cell
   style was Transparent, selected-row wash 15% alpha. `VisuId.xaml`:
   stronger `TableSelectedBrush` (#6651708E), whole row colours when it
   holds the current cell, selected cell carries the same colour.
2. Tables opened with no current row. `BaseWin` highlights the first
   real row once per grid (a window's own preselected row wins; New/
   Clear and post-save refreshes are not yanked back).
3. No shared Enter/search or row-select contract. `BaseWin.
   AttachEnterAction` (Enter searches/opens search, PreviewKeyDown,
   combo drop-down keeps Enter-to-commit) and `SelectGridRow`/
   `SelectFirstGridRow`; `F2Ui.OnEnter/JumpToMatch/SelectRow/
   FindNextIndex` for list windows (Enter = next match, wraps).
4. Report family had no Close, filter Enter dead, Ctrl+F never matched
   dictionary-bound report rows ("[Key]" bindings). `RptBase` bottom
   bar: Search (Enter jumps to next matching row) / Refresh / extras /
   Columns / Export / Print / Close, wrapping at <=50% first-open
   width; filter Enter runs the report; material-filter Enter opens
   material search, refreshes and highlights the chosen row; refresh
   keeps/restores the highlighted row. `GridSearchBehavior` strips
   indexer brackets and colours the current match row.
5. Bottom bars overflowed off-screen at <=50% width (non-wrapping
   StackPanels in F2Ui/HrWinUtil/RptBase and Bom/Crm/DefMg/DelDs/
   MfgList/MfgOps/MfgPlan/Rma/Warranty bars). All WrapPanel now.
6. RTL/serial: unchanged central mechanisms (BaseWin whole-window
   mirroring, FlowAlign end-aligned bottom bars, record-number bar at
   reading-direction end); no window-local direction code added, no
   hardcoded LeftToRight in in-scope files.

## Sales documents (Invoices > Sales)
- Sales invoice / Inventory count (InvoiceWin): no New/Close, some
  buttons did not re-localize -> New + Close (discard-edits honoured),
  essentials declared for overflow, all re-localize. Serial arrows +
  typed-number search, posting/reversal already central.
- Sales return (SalRtW): invoice-number Enter dead, no current row,
  reason picker lost selection/started empty -> Enter loads, first
  line highlighted, reason preserved with default.
- RMA (RmaWin): source-doc Enter dead, reason codes only/unselected,
  refresh lost row -> Enter loads + highlights, localized reasons
  with default, refresh reselects acted-on request.
- Warranties (WarrantyWin): invoice/serial Enter dead, refresh lost
  warranty/claim -> Enter searches register + highlights match,
  selection preserved.
- Print barcode (BarWin): no Close, code/name Enter dead, buttons
  frozen in first-open language (localized text used as key) ->
  Close, Enter opens material search, keys fixed.

## POS tab (13)
- Open POS cashier (PosWin): no Close; scan/tap added line without
  highlighting -> Close in bottom status bar (unfinished-sale
  confirmation still runs), added/incremented line selected+scrolled,
  focus back to scan field.
- Session sales (PosSalesWin): no current row -> preselected/first
  highlighted on every load. POS sessions (PosSeW): terminal Enter
  dead, no current row -> Enter refreshes, open session highlighted.
- Z report / cash report / performance / edit price (RptBase): fixed
  centrally. Define POS (PosTermWin): code Enter dead -> Enter loads/
  highlights terminal; fields persist (save atomicity gap below).
- Points (LoyaltyWin): party Enter dead, refresh lost row -> fixed.
  Discounts/handheld/routes/rep targets (DefMgW): refresh lost row,
  code Enter dead -> reselect saved row, Enter loads row.
- POS sync (PosSyncWin): no current row, filter Enter dead, retry
  lost row -> fixed. Edit quantity (WhsWin dialog): Enter fell
  through to default Post -> Enter filters + highlights first match.
- Delete material (MatDirWin/MtDrW): no bottom bar/Close, search
  Enter dead, filter selected first root not first match -> bottom
  Open/Refresh/Close, Enter searches, first match selected/expanded/
  scrolled.

## Sales Representative tab (11)
- Rep card (RepCard): no Close, code Enter dead, bar above metrics
  strip -> Close, Enter loads by code, bar bottommost; central serial
  navigator already present. Rep groups (GrpMgW): code Enter dead,
  refresh lost row -> fixed. Targets/movement/collections reports:
  RptBase central. Commissions (CommWin): rep-filter Enter dead,
  refreshes lost rows -> Enter refreshes, rows preserved. Contracts
  (ContractWin): party-code Enter dead, refresh lost row -> fixed.
  Search customers (PtySrW): Enter left no row highlighted, grid
  Enter did not accept -> first match highlighted, grid Enter accepts.
  Handheld/routes are DefMgW (above).

## Manufacturing (14)
- Templates (BomWin): material Enter dead -> Enter selects matching
  BOM row + loads; explode-qty Enter explodes. Operation (MfgWin):
  no window Close (only Close Order), 13 bottom buttons -> Close
  (discard-confirm), essentials declared; serial bar + Enter fetch
  central; material Enter selects matching line. Planning
  (MfgPlanWin): feasibility Enter dead -> Enter runs feasibility;
  Run/convert persist real documents. Feasibility/cost-variance x4/
  costs/operations reports: RptBase central. Search manufacturing
  (MfgListWin): no search field -> search box, Enter next match
  (wraps), Open/New/Refresh/Close bottom. Work centers (WcWin): code
  Enter dead -> Enter selects row. Job cards (MfgOpsWin): selection
  lost after start/record/complete -> acted-on card reselected.
  Repost (RepostWin): opened on Sales invoice, doc-no Enter dead ->
  opens on Manufacturing order, Enter loads document.

## HR / Payroll (13)
- Employees (HrEmW): opened blank, code Enter dead, currency
  hardcoded SAR, assignment FromDate saved but never shown back ->
  opens as New with next code, Enter fetches/highlights (existing
  code search-only, save never renames), shell currency, FromDate
  reloaded, save reselects+scrolls, Previous from new card goes to
  last record. Departments/designations (HrOrgWins): code Enter
  dead, transitive parent cycle allowed -> Enter selects row,
  existing code immutable, HrService refuses descendant-of-itself
  and reports-to cycles (tested). Attendance (HrAtW): year/month
  Enter dead/unlabeled -> Enter loads month, tooltips localized.
  Leave (HrLeaveWin): no New for types/applications (Save always
  edited selected) -> New buttons, type-code Enter selects.
  Structures (HrStW): no New per section, assignment currency SAR ->
  New buttons, code Enter per section, shell currency. Payroll
  (HrPayrollWin): selection lost after Post/Reverse -> reselected;
  year/month Enter selects period run. Loans (HrLoanWin): SAR,
  loan-no Enter dead, selection lost -> shell currency, Enter
  selects, reselected after disburse/cancel. Final settlement
  (HrEosWin): settlement-no Enter dead, selection lost -> fixed
  (SYS-0002 from Man's run still needs his exact log line).
  Summary/payslip/attendance-summary/leave-balances reports:
  RptBase central; payslip no longer errors on open (type code +
  Enter). Posting/reversal GL paths unchanged, existing tests.

## CRM / Services (7)
- Leads/pipeline/opportunities/activities/campaigns/service
  requests (CrmLeadWin/CrmPlW/CrmOppWin/CrmAcW/CrmCpW/CrmSvcWin):
  routed, bottom New/Save/.../Close, grid+editor persist via
  CrmService (convert one transaction), bars wrap, Ctrl+F + initial
  row central. Service-request number now search-only on existing
  records (Enter fetches/highlights, save never renames). CRM funnel:
  RptBase central, permission-gated. Serial gap G1 below.

## Reports tab (44)
- All RptBase unless noted: bottom Search/Refresh/Columns/Export/
  Print/Close, Enter filters, Ctrl+F row colour, column/sort
  persistence, totals footer, Excel/PDF/encrypted export, print,
  RTL central; sales/purchase families permission-gated in RptNav.
  Statistics opened the trial balance (alias) -> new StatisticsWin
  (monthly posted sales/purchases + party balances). Custom/
  Customize reports = CustomReportsWin designer (gap G3). Scheduled
  reports = RptSchWin (schedules + outbox persist). Missing ribbon
  labels added in en/ar/fr/tr (Statistics, CustomReports,
  CustomizeReports, ReportsFinancial/Inventory/Parties).

## Tools tab (29)
- Tools Center (ToolsWin): search Enter dead -> Enter opens first/
  selected result. Calculator: Close bottom, Enter = equals.
  Keyboard: external osk.exe, failure reported. Options (OptWin):
  settings-search Enter dead -> re-filters, focuses matching rail
  row; preferences have real consumers. Maintenance (MaintWin): no
  Close -> added; backup-before-run, run persisted. Backup (BkpWin),
  change password, activity log, add-ons, AI assistant (proposals
  need approval before posting), Role Center, rollover, period
  close, restore company: bottom Close/basic verified, persist.
  Language x4: persists in UsrPref, live whole-window RTL/LTR.
  Permissions (PrmWin): Cancel/Save bottom (gap G4). Permission
  templates (PermTplWin): grant-search Enter dead -> lands on first
  matching grant. Custom fields/units/payment methods/material
  specs/driver/delivery prices (DefMgW): Enter loads row, refresh
  reselects. Delivery desk: Close-driver-cash opened requests tab
  -> opens settlements tab (Close cash/Refresh/Close).

## Remaining gaps to commercial (named, not fixed here)
1. POS shift close does not post drawer cash / over-short to GL
   (variance recorded only). Needs posting design + tests.
2. Sales commissions: generation failures can lose entries;
   returns/recurring/bin paths incomplete.
3. Raw-ID editor fields with no lookup: RMA party, commission
   material/party, contract party, warranty replacement warehouse +
   repair account, service-request warranty/contract ids. Commercial
   bar is contextual search on each.
4. PosTermWin save not atomic (terminal/password/tasks/touch =
   separate writes).
5. Warranty Replace/Repair does not issue stock for parts;
   replacement serial is free text.
6. No serial-number bar on RMA/Warranty/Comm/Contract/DefMgW list
   windows and CRM entities have Guid ids with no human serial
   (G1: needs per-company sequence + SQLite/PostgreSQL migration
   decision); employee prev/next are bottom buttons, not the central
   serial arrow bar.
7. Custom reports and Customize reports open the identical designer
   (G3); Permissions window has no search over its checklist (G4).
8. Service-layer permission enforcement inside Hr/Crm/Mfg services
   (windows gate; services rely on caller) — known audit item.
9. POS till text partly hard-coded English outside localization;
   Arabic till proof owed.
10. HR final-settlement SYS-0002 needs Man's exact error/log line;
    no cause guessed.
11. Windows proof owed for everything: open each window Arabic +
    English at <=50% first-open size, Enter-search, row colour,
    bottom bars, printers (receipt/barcode), live PostgreSQL.
