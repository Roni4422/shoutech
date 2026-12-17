# Schedules study — Al-Ameen V10 / Phenix v10 / Excel vs ShouTech

Owner directive (2026-12-01): "upgrade schedules to match alameen v10,
phenix erp v10 and behave like excel cells." This study is committed
before the build, per the phase-gate rule. Superiority is judged by
POWER + EASE; form stays ShouTech's own (IP rule) — benchmark
functional patterns are adopted, benchmark window layouts are not
copied.

## Evidence

- Al-Ameen: `~/workspace/research/al-ameen-help-utf8.txt` (classic
  help dump). It evidences schedule STRUCTURE — invoice/voucher
  tables with column headers, bottom totals, per-column filtering
  and sorting, row operations inside the table — but keyboard-cell
  semantics are barely documented there. Marked plainly: Al-Ameen
  keyboard behavior below is inferred from its schedule structure,
  not from a key map.
- Phenix v10: vendor material + owner screenshots (evidence notes
  under `~/workspace/research_notes/phenix-tools-tab-inventory-20261124-1335/`):
  numbered grid rows, per-user column show/hide, totals block under
  the grid, lookup-driven cell entry. Key-level behavior is
  medium-strength evidence.
- Excel: the cell contract users already know — arrows move,
  Enter commits and moves, Esc cancels, F2 edits, typing replaces,
  Delete clears, Ctrl+arrows jump to data edges, Home/End,
  PageUp/PageDown, Shift+arrows select a range, Ctrl+C/V move TSV
  blocks, Ctrl+D fills down, frozen panes keep headers visible.
- ShouTech today (read from code, base `4afd1efb`):
  `app/DataGridTableBehavior.cs` + `app/GridCellNavigator.cs`,
  applied centrally by `app/Services/GridEngine.cs`.

## Where ShouTech already matches or leads

- Enter moves HORIZONTALLY across entry grids (wraps to the next
  row's first editable cell; Shift+Enter reverses; RTL mirrors via
  DisplayIndex reading order) — owner rule, already central.
- Row numbers on the start side, zebra banding with a unique tint
  per window, unlimited rows with recycling virtualization,
  sortable/resizable columns, column chooser at the end of the
  header (visibility + position, persisted per user), totals
  pinned at the bottom, print/export from the grid.
- Arrow keys already move between editable cells skipping
  read-only columns; Tab/Shift+Tab advance like Enter; Ctrl+C/V/X/A
  exist; paste is staged and aborted on any conversion error;
  context menu offers Insert Row / Delete / Copy / Paste / Fit.

## Gaps against the Excel cell contract

1. Read-only/report grids: only Enter moves; arrows, Home/End,
   PageUp/PageDown, Ctrl+arrows and Ctrl+C do nothing (the handler
   returns before them). Excel browse grids navigate and copy.
2. No edge jumps: Ctrl+arrow, Home/End, Ctrl+Home/Ctrl+End,
   PageUp/PageDown are unhandled.
3. No range selection by keyboard: Shift+arrows are intercepted as
   plain moves; copy uses whole rows of editable columns instead of
   the selected cell rectangle as TSV.
4. Delete does not clear cells; F2 and type-to-replace are absent;
   Esc relies on the DataGrid default with no central guarantee.
5. No fill-down (Ctrl+D); no keyboard row insert/delete shortcuts
   (context menu only).
6. Paste maps columns by editable-column index, so a read-only
   column inside the block silently shifts the mapping instead of
   being reported; paste validation converts types but does not
   stage per-cell writability against the visible column position.
7. Drag selection fights first-click edit activation.

## Build plan (central behavior only)

All changes land in `GridCellNavigator` (pure, unit-tested logic)
and `DataGridTableBehavior` (WPF adapter), so every schedule
inherits them through `GridEngine.ApplyStandard`:

- Pure logic: edge jump (Ctrl+arrow), row edge (Home/End), grid
  corner (Ctrl+Home/End), page move, selection-rectangle
  normalization + cell enumeration, TSV serialize/parse,
  fill-down planning.
- Adapter: browse-mode navigation + copy for read-only grids;
  Esc cancels the cell edit; F2 begins edit; typing replaces text
  cells; Delete clears editable selected cells; Shift+arrows and
  Ctrl+Shift+arrows extend the selection; drag extends the
  selection (first-click edit yields once a drag starts);
  Ctrl+C copies the selected rectangle as TSV; Ctrl+V pastes a
  TSV block by visible column position, staged and aborted whole
  on any invalid/read-only target (cataloged EXL errors);
  Ctrl+D fills down; Insert / Ctrl+Shift+Plus inserts a row,
  Ctrl+Minus deletes selected rows (same operations as the
  context menu). Combo-open and multi-line-editor guards preserved.
- Frozen panes: the column-header row and the row-number header
  are WPF chrome and already stay visible; the study records this
  rather than adding a parallel freeze mechanism.
- Proof: extend `GridCellNavigatorTests` (navigation, edge jumps,
  selection math, TSV round-trip, fill-down plan) and run the full
  gate set. Windows keyboard-feel confirmation remains owed.

## Verdict target (power + ease)

More powerful: range selection, transactional TSV paste by true
column position, fill-down, and edge navigation work identically
in every schedule, entry or report. Easier: the keyboard contract
is the one users already know from Excel, with Man's horizontal
Enter preserved on top of it.


## Schedules in all windows — census (2026-12-01)

Man's directive: schedules should be in all windows. Every window was censused for tabular surfaces. Central fixes: the keyed grid style now carries the full Excel cell contract and numbered row headers itself; the shared read-only grid helper delegates to the central engine; three XAML grids gained the keyed style; four dialog grids were routed through the central engine; the backup list (a columned table) became a schedule. Selection/navigation lists (company picker, column chooser, rails, checklists) and hierarchy trees keep their native surfaces — they present choices or hierarchy, not tabular records. Windows with no tabular data carry no schedule, recorded below rather than given a fake grid. `tools/audit_schedules.py` asserts every DataGrid resolves the central behavior.

Totals: 156 windows with schedules, 3 tree schedules, 7 selection/navigation lists, 26 without tabular data.

| Window | Surface |
|---|---|
| AccBalWin | Schedule (report base) |
| AccCard | No schedule — no tabular data (form/dialog) |
| AccCompareWin | Schedule (report base) |
| AccMoveChartWin | Schedule (report base) |
| AccStmtWin | Schedule (report base) |
| ActivityLogWin | Schedule (central behavior) |
| AddonsWin | Schedule (central behavior) |
| AssetWin | Schedule (central behavior) |
| AvgRateWin | Schedule (report base) |
| BalSheetWin | Schedule (report base) |
| BankBalancesWin | Schedule (report base) |
| BankEstimateWin | Schedule (report base) |
| BankRecWin | Schedule (central behavior) |
| BarWin | No schedule — no tabular data (form/dialog) |
| BaseWin | Schedule (central behavior) |
| BatchBalWin | Schedule (report base) |
| BatchSerialPickerWin | Schedule (central behavior) |
| BcdDesWin | No schedule — no tabular data (form/dialog) |
| BcdGenWin | Schedule (central behavior) |
| BinWin | Schedule (central behavior) |
| BkpWin | Schedule (central behavior) |
| BnkCard | No schedule — no tabular data (form/dialog) |
| BomWin | Schedule (central behavior) |
| BranchAccMoveWin | Schedule (report base) |
| BranchMatWin | Schedule (report base) |
| BudgetVarWin | Schedule (report base) |
| BudgetWin | Schedule (central behavior) |
| CalculatorWin | No schedule — no tabular data (form/dialog) |
| CashDrawerOptionsWin | No schedule — no tabular data (form/dialog) |
| CashFlowWin | Schedule (report base) |
| CashJournalWin | Schedule (report base) |
| ClsWin | Tree schedule (hierarchy) |
| CcCard | No schedule — no tabular data (form/dialog) |
| CcListWin | Schedule (central behavior) |
| ChangePasswordWin | No schedule — no tabular data (form/dialog) |
| ChqListWin | Schedule (central behavior) |
| ChqWin | Schedule (central behavior) |
| ClosingAccountsWin | Schedule (report base) |
| CoaWin | Tree schedule (hierarchy) |
| ColChsWin | Selection/navigation list (not tabular records) |
| CollectionRatesWin | Schedule (report base) |
| ComWin | Selection/navigation list (not tabular records) |
| CommWin | Schedule (central behavior) |
| CompressInvoicesWin | No schedule — no tabular data (form/dialog) |
| ContractWin | Schedule (central behavior) |
| CostCenterRptWin | Schedule (report base) |
| CostCenterTrialWin | Schedule (report base) |
| CrmActivitiesWin | Schedule (central behavior) |
| CrmCampaignWin | Schedule (central behavior) |
| CrmFunnelWin | Schedule (report base) |
| CrmLeadWin | Schedule (central behavior) |
| CrmOppWin | Schedule (central behavior) |
| CrmPipelineWin | Schedule (central behavior) |
| CshWin | Schedule (central behavior) |
| CstCard | Schedule (central behavior) |
| CurCard | Schedule (central behavior) |
| CustAgingWin | Schedule (report base) |
| CustBalWin | Schedule (report base) |
| CustStmtWin | Schedule (report base) |
| CustomReportsWin | Schedule (central behavior) |
| CustomerDueWin | Schedule (report base) |
| DashVw | No schedule — no tabular data (form/dialog) |
| DatWin | Selection/navigation list (not tabular records) |
| DefManagerWin | Schedule (central behavior) |
| DeliveryDeskWin | Schedule (central behavior) |
| DocSearchWin | Schedule (central behavior) |
| DormantWin | Schedule (report base) |
| EndOfPeriodWin | Schedule (report base) |
| ExchangeDiffWin | Schedule (report base) |
| ExpiredWin | Schedule (report base) |
| FinancialAnalysisWin | Schedule (central behavior) |
| GrniWin | Schedule (report base) |
| GroupManagerWin | Schedule (central behavior) |
| GroupMoveWin | Schedule (report base) |
| HelpWin | Selection/navigation list (not tabular records) |
| HrAttendanceSummaryWin | Schedule (report base) |
| HrAttendanceWin | Schedule (central behavior) |
| HrDeptWin | Schedule (central behavior) |
| HrDesigWin | Schedule (central behavior) |
| HrEmployeeWin | Schedule (central behavior) |
| HrLeaveBalanceWin | Schedule (report base) |
| HrLeaveWin | Schedule (central behavior) |
| HrPayrollSummaryWin | Schedule (report base) |
| HrPayrollWin | Schedule (central behavior) |
| HrPayslipWin | Schedule (report base) |
| HrStructureWin | Schedule (central behavior) |
| IncStmtWin | Schedule (report base) |
| InfoWin | No schedule — no tabular data (form/dialog) |
| InstallmentsWin | Schedule (central behavior) |
| InvCustomersWin | Schedule (report base) |
| InvDesWin | Schedule (central behavior) |
| InvoiceAgeWin | Schedule (report base) |
| InvoiceProfitsWin | Schedule (report base) |
| InvoiceWin | Schedule (central behavior) |
| ItemProfitWin | Schedule (report base) |
| JrnListWin | Schedule (report base) |
| JrnWin | Schedule (central behavior) |
| Lang | No schedule — no tabular data (form/dialog) |
| LicenseWin | Selection/navigation list (not tabular records) |
| LogWin | No schedule — no tabular data (form/dialog) |
| LoyaltyWin | Schedule (central behavior) |
| MWin | No schedule — no tabular data (form/dialog) |
| MaintenanceBackupPromptWin | No schedule — no tabular data (form/dialog) |
| MaintenanceChecksWin | No schedule — no tabular data (form/dialog) |
| MaintenanceHistoryWin | No schedule — no tabular data (form/dialog) |
| MaintenanceWin | No schedule — no tabular data (form/dialog) |
| MatCard | Schedule (central behavior) |
| MatCompareWin | Schedule (report base) |
| MatDirWin | Tree schedule (hierarchy) |
| MatGroupWin | Schedule (central behavior) |
| MatListWin | Schedule (report base) |
| MatMergeWin | Schedule (central behavior) |
| MatMoveChartWin | Schedule (report base) |
| MatMoveWin | Schedule (report base) |
| MatStatsWin | Schedule (report base) |
| MfgCostsWin | Schedule (report base) |
| MfgFeasibilityWin | Schedule (report base) |
| MfgListWin | Schedule (central behavior) |
| MfgPlanWin | Schedule (central behavior) |
| MfgVarianceWin | Schedule (report base) |
| MfgWin | Schedule (central behavior) |
| ModuleWorkspaceView | No schedule — no tabular data (form/dialog) |
| MostActiveWin | Schedule (report base) |
| NegativeStockWin | Schedule (report base) |
| OptWin | Schedule (central behavior) |
| OrdWin | Schedule (central behavior) |
| OrderPaymentsWin | Schedule (report base) |
| OrderTrackWin | Schedule (central behavior) |
| PackingListWin | Schedule (report base) |
| PartyManagerWin | Schedule (central behavior) |
| PartySearchWin | Schedule (central behavior) |
| PayRecWin | Schedule (central behavior) |
| PosCashRptWin | Schedule (report base) |
| PosCheckoutWin | No schedule — no tabular data (form/dialog) |
| PosPerfRptWin | Schedule (report base) |
| PosReturnWin | Schedule (central behavior) |
| PosSalesWin | Schedule (central behavior) |
| PosSessionWin | Schedule (central behavior) |
| PosSyncWin | Schedule (central behavior) |
| PosTermWin | Schedule (central behavior) |
| PosWin | Schedule (central behavior) |
| PosZReportWin | Schedule (report base) |
| PriceHistoryWin | Schedule (report base) |
| PriceListWin | Schedule (report base) |
| PrmWin | No schedule — no tabular data (form/dialog) |
| ProjWin | Schedule (central behavior) |
| PurListWin | Schedule (report base) |
| PurchaseAttachmentsWin | Schedule (central behavior) |
| PurchaseLandedCostWin | Schedule (central behavior) |
| PurchaseMatchPolicyWin | Schedule (central behavior) |
| PurchaseReceiptReturnWin | Schedule (central behavior) |
| PurchaseRequisitionWin | Schedule (central behavior) |
| PurchaseReturnWin | Schedule (central behavior) |
| QcAlertWin | Schedule (central behavior) |
| QcInspectWin | Schedule (central behavior) |
| QcSummaryWin | Schedule (report base) |
| QcTemplateWin | Schedule (central behavior) |
| RecurWin | Schedule (central behavior) |
| RepCard | No schedule — no tabular data (form/dialog) |
| RepCollectionsWin | Schedule (report base) |
| RepMovementWin | Schedule (report base) |
| ReportGridVw | Schedule (central behavior) |
| RepostWin | No schedule — no tabular data (form/dialog) |
| RestoreCoWin | Selection/navigation list (not tabular records) |
| RmaWin | Schedule (central behavior) |
| RolloverWin | Schedule (central behavior) |
| SalExceptWin | Schedule (report base) |
| SalListWin | Schedule (report base) |
| SalesDeliveryWin | Schedule (central behavior) |
| SalesReturnWin | Schedule (central behavior) |
| SerWin | Schedule (central behavior) |
| ServiceMatWin | Schedule (report base) |
| ShortListWin | Schedule (report base) |
| SplWin | No schedule — no tabular data (form/dialog) |
| StagnantWin | Schedule (report base) |
| StkAdjRptWin | Schedule (report base) |
| StkBalWin | Schedule (report base) |
| StpWiz | No schedule — no tabular data (form/dialog) |
| SupAgingWin | Schedule (report base) |
| SupBalWin | Schedule (report base) |
| SupStatementWin | Schedule (report base) |
| SupplierQuotationCompareWin | Schedule (central behavior) |
| SupplierQuotationEntryWin | Schedule (central behavior) |
| SupportWin | Schedule (central behavior) |
| TargetsRptWin | Schedule (report base) |
| TaxReportWin | Schedule (central behavior) |
| TaxSetupWin | Schedule (central behavior) |
| ToolsWin | Selection/navigation list (not tabular records) |
| TrialBalanceWin | Schedule (report base) |
| UpdatesWin | No schedule — no tabular data (form/dialog) |
| WarrantyWin | Schedule (central behavior) |
| WhsWin | Schedule (central behavior) |

### Family coverage (Man's clarification, 2026-12-01)

- **Vouchers/bonds**: JrnWin, CshWin, ChqWin line grids — keyed style + `GridEngine.ApplyStandard`; PayRecWin document/payment grids — central engine via its ConfigureGrid.
- **Invoices**: InvoiceWin line grid inherits centrally — verified in code: `SetResourceReference(StyleProperty, "VisuDataGridStyle")` and `GridEngine.ApplyStandard(_grid, ...)` in its ConfigureGrid (file not edited by this branch; its merge into main is in flight). OrdWin order lines plus its two receipt/supplier-invoice dialog grids — central engine.
- **Reports**: every RptBase-derived report window shares the report schedule (central engine + keyed style); ReportGridVw carries the keyed style.
- **Sales windows**: SalesDeliveryWin lines, SalesReturnWin, PosWin cart + held-bill/unit dialogs, PosSalesWin, PosReturnWin — central schedule behavior.
- **Purchase windows**: PurchaseReturnWin, PurchaseReceiptReturnWin, PurchaseRequisitionWin lines + approvals, SupplierQuotationEntryWin lines, PurchaseLandedCostWin, PurchaseAttachmentsWin, PurchaseMatchPolicyWin history — central schedule behavior.
- **Card-internal schedules**: MatCard units grid (Excel editing preserved with its rules: equivalent-vs-first-unit column, unit autocomplete accepting new units; row numbers carried by its persisted LineNo column, so the shared row header stays off to avoid duplication) and attributes grid (shared row header); CstCard contacts/addresses/branches sub-grids and CurCard rates grid ride the keyed style, which now carries the full cell contract and row numbers. AccCard, BnkCard, RepCard, CcCard carry no tabular sub-grids.
