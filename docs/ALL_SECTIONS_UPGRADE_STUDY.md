# All-sections upgrade study

Date: 2026-12-01 (Asia/Kuwait). Directive (Man): "upgrade" means make the
app better in **all sections and all parts** — code, tests, UI, and
operations for all windows.

Base: `origin/main` at `2f9e92e5` (the approved merge queue had just
landed the recalculate-costs merge when this branch was cut; the queue
continues landing period-close, RTL, permissions, and licensing, so this
branch integrates against a moving main at merge time).

Branch: `feat/all-sections-upgrade`. Nothing here merges into main
without Man's approval for this branch.

## Coordination boundaries

- The main merge queue owns recalc (landed), period-close, RTL,
  permissions, and licensing landings. This study does not re-implement
  them; gaps they close are marked "landing".
- The ribbon window check owns the ribbon census and per-window
  operation defect fixes. This program does not redo its fixes; it owns
  cross-cutting code/test/UI/operations quality.
- The financial-reports rebuild owns trial balance, balance sheet, and
  tax report. The multi-tax branch owns tax programs. Both are out of
  scope here.
- No external code was adopted for Batch 1, so no new licensing or
  dependency decision arises. Later module batches must research
  patterns before adopting any code (repo rule).

## Method and evidence

Starting evidence, verified against the code at the base above:

- `window-comparison-all.md` (2026-12-01): ~126 window surfaces in 15
  families vs Al-Ameen 10, Phenix v10, ERPNext, Odoo; unverifiable
  counterpart claims marked there stay unverified here.
- `reduce-superiority-plan.md` (2026-12-01): gap inventory by module.
- Fresh code scans at the base (this study):
  - 129 window code files in `app/Views`, 57 service files, 46 Kern
    test files, 9 Linux harnesses under `tools/`.
  - Static audits all pass at the base: window-context, schedules,
    button-minimum, screen-fit, English-source, schema.
  - Error-reporting scan (brace-matched catch classification, the
    method of `docs/ERROR_REPORTING_COVERAGE.md`): 34 silent
    (empty/comment-only) catches, of which most are documented
    terminal guards (the logger and error catalog cannot report
    through themselves; startup diagnostics; rollback cleanup that
    must not mask the root error). **106 catches in 32 window files
    show only a raw `MessageBox` with `ex.Message`** — no catalog
    code, no central log line. That contradicts the standing rule
    that every working file reports its errors through the central
    mechanism, and it is the largest cross-cutting code gap found.
  - 690 `MessageBox.Show` call sites overall; the defect is not the
    dialog, it is the missing coded report behind it.

Verdict rule for ranking: user impact = how often the gap bites × how
much damage or friction it causes, judged on power + ease.

## Section inventory

Columns: **Code** (error reporting, transactions, persistence, RBAC,
both-DB), **Tests** (Kern/harness coverage of operations), **UI**
(central Win11 tokens, bottom buttons ≤6 + More, schedules, RTL,
field validation, proportions), **Operations** (buttons do their real
posting/linking/downstream effect; complete pillars).

### 1. Shell and startup
- Code: startup chain reports centrally; two silent catches in
  `App.xaml.cs` are diagnostics-only startup timing (documented).
  Shell-context restamp is central. Gap: none structural.
- Tests: PerfHarness covers startup marks; no Linux proof of real
  startup time (Windows-owed).
- UI: Win11 Explorer shell, slate accent, ≤50% first-open cap,
  window-state persistence. Gap: visual proof owed on Windows.
- Operations: 266 nav entries route through RibbonNav; census owned
  by the ribbon check. Gap: none owned here.

### 2. Master cards and definitions
- Code: cards persist through MasterCardService with audit; units use
  equivalents + autocomplete. Gap: MessageBox-only catches in BnkCard
  (3), CcCard (3), CcListWin (3), CstCard (4), CurCard (4), RepCard
  (3), DefManagerWin (4), GroupManagerWin (2), PartyManagerWin (2);
  CurCard swallows a configuration-load failure silently.
- Tests: MasterCardServiceTests, MaterialCardRoundTripTests,
  DefinitionServiceTests, PartyUnificationTests. Gap: no harness
  proving card save→reload round-trips on Linux.
- UI: shared form grid, per-window tints, MatDirWin/CoaWin trees.
  Gap: ClsWin parent picker removed by PR #18 (owner decision).
- Operations: service-material rule enforced; group/class store
  separation still needs a migration decision (owner).

### 3. Invoices and vouchers
- Code: one invoice window, stock entry/exit no-GL at one enforcement
  point, account-first vouchers, per-cheque GL. Gap: InvoiceWin has
  one MessageBox-only catch (attachments open) — left to the
  multi-tax/ribbon workstreams touching that window.
- Tests: InvPostCorrectnessTests, SalesChainPostingTests,
  JournalReversalGuardTests, GlPostingTests, P2pHarness. Strong.
- UI: header rebuilt to Man's spec; six default columns; column
  chooser. Gap: RTL/LTR visual proof owed.
- Operations: posting, reversal, bin compensation proven headless.
  Gap: invoice-open error reported by Man still lacks evidence.

### 4. Sales
- Code: order→delivery→invoice chain, pricing enforcement,
  commissions, contracts. Gap: MessageBox-only catches in
  DeliveryDeskWin (8), InstallmentsWin (5), CompressInvoicesWin (2).
- Tests: SalesChainTests, OrderChainStep9Tests, W1Harness. Gap: no
  Linux harness for reservation (feature itself missing).
- UI: schedules central; OrdWin overflow menu. Gap: reserved-qty
  visibility at entry (feature missing).
- Operations: stock-reservation order flow missing (schema + error
  code only); 17-class report catalog incomplete (owner branch
  choice pending); e-invoice country/format undecided (owner).

### 5. Purchase
- Code: requisition→RFQ→PO→receipt→invoice→payment, GRNI, landed
  costs, withholding. Gap: MessageBox-only catches in
  PurchaseRequisitionWin (9), PurchaseLandedCostWin (5),
  PurchaseAttachmentsWin (4), PurchaseMatchPolicyWin (3).
- Tests: P2pHarness 50/50, PurchaseMatchServiceTests,
  GrniPayableAgingTests, LandedCostAllocatorTests,
  WithholdingTaxTests. Strong.
- UI: schedules central. Gap: per-line partial conversion UI absent
  (feature missing).
- Operations: cross-currency allocation and partial requisition
  conversion not built; PRT warehouse-lineage edge remains.

### 6. Accounting operations
- Code: one GlPosting engine, catalog-numbered errors, audit-linked
  reversals. Gap: bank statement import absent; FX-parity audit
  absent (no parity-rate engine).
- Tests: GlPostingTests, BaseCurrencyTests, ChequeBankRecStep8Tests,
  BudgetGuardTests. Gap: no import/matching proof (feature missing).
- UI: BankRecWin reports failures centrally (the pattern Batch 1
  generalizes). Gap: audit-as-report surface absent.
- Operations: period close and recalc GL restatement landing via
  the merge queue (recalc landed at this base). Gap: document audit
  is filterable logs, not an investigation report.

### 7. Inventory
- Code: weighted-average valuation, batch/serial + FEFO, transfers,
  counts. Gap: MessageBox-only catches in RepostWin (2).
- Tests: ValuationEngineTests, BatchSerialEngineTests,
  UnitEquivalentPostingTests, ServiceMaterialPostingTests,
  RecalcHarness. Strong.
- UI: MatDirWin tree picker program-wide. Gap: maintenance wizards
  explain/fix/report only partially.
- Operations: recalc GL restatement landed; chemical/spare-part
  properties have no schema (recorded, not faked).

### 8. Reports and designers
- Code: cell-level formulas, encrypted designs (.strd/.stid/.stld),
  uniform report base. Gap: MessageBox-only catches in
  CustomReportsWin (7), InvDesWin (7), BcdDesWin (5); RptRend
  silently drops a corrupt logo (documented: PrintSetSvc reports
  resolution failures upstream). Financial reports owned by the
  finrep workstream.
- Tests: FmtHarness (print/barcode), report proofs in Kern. Gap:
  QR codes absent (no encoder — recorded, not faked).
- UI: Sahli-modelled outputs, per-user persisted columns. Gap:
  automated report dispatch absent (needs email transport).
- Operations: scheduled tasks surface absent; sales report catalog
  incomplete (see Sales).

### 9. POS
- Code: terminal/session/sales family, discount gate, hold/recall.
  Gap: MessageBox-only catches in LoyaltyWin (3).
- Tests: PosBuildTests, OperationsServiceTests. Gap: no Linux
  harness for session close X/Z (feature incomplete).
- UI: touch surface exempt from button minimum by design. Gap:
  per-point task rail not built (OptWin L6).
- Operations: loyalty not wired at the till (OptWin L5); session
  close lacks X report + denomination count; tenders limited
  (OptWin L7); thermal receipt ignores stored designs in part.

### 10. Manufacturing
- Code: versioned BOMs, multi-level explosion, QC, scrap. Gap:
  MessageBox-only catch in MfgListWin (1); MfgWin already reports
  centrally.
- Tests: ManufacturingBuildTests, RouterMfgStep11Tests,
  QualityGateTests. Gap: no job-card tests (feature missing).
- UI: MfgWin schedule tint Green. Gap: job-card execution screen
  absent.
- Operations: largest module gap — no operations/routing, work
  centres, job cards, capacity/MPS, subcontracting, by-products,
  phantom BOM, variance reports.

### 11. HR and payroll
- Code: employees, attendance, leave, monthly payroll with proven
  reference case. Gap: HrOrgWins already centralizes reporting
  (the pattern Batch 1 generalizes); no MessageBox-only catches
  found in HR windows.
- Tests: HrPayrollTests. Gap: no formula/slab tests (feature
  missing).
- UI: HR windows on central tokens. Gap: payslip print absent.
- Operations: no formula engine, tax slabs, statutory packs,
  shifts/devices/import, leave policies/accrual, bank file;
  divisor fixed at 30 (recorded design).

### 12. CRM
- Code: leads/opportunities/pipeline in-core, conversion to
  quotations. Gap: CRM windows report through local Report helpers
  (central behind them); no MessageBox-only catches found.
- Tests: CrmPipelineTests. Gap: no scoring/assignment tests
  (feature missing).
- UI: pipeline windows on central tokens. Gap: drag-and-drop
  kanban deferred; activities detached from cards.
- Operations: no lead scoring/assignment, opportunity items table,
  campaign execution, forecast report.

### 13. Options, tools, maintenance
- Code: OptWin per-section real settings; ToolsWin live status;
  numbering 26 series. Gap: MessageBox-only catches in MaintWin
  (4), SupportWin (2), UpdatesWin (2); MaintWin silently falls
  back when a stored maintenance report's JSON is invalid;
  RolloverWin (3) left to the period-close landing.
- Tests: ToolsHarness, NumHarness, MaintTests. Gap: no harness
  for OptWin L4–L7 consumers (features unfinished).
- UI: class rail + backup section. Gap: four Phenix Options
  sections await Man's screenshots (never guessed).
- Operations: OptWin L4–L7 unfinished (POS behaviours, loyalty,
  task rail, tenders); document audit + task scheduling absent.

### 14. Permissions and security
- Code: RBAC loader, sensitive-action flags, audit logs; Auth
  audit-write guards are documented terminal catches. Gap:
  ChangePasswordWin has one MessageBox-only catch.
- Tests: RbacPermissionTests, Phase4SecurityTests. Gap: template
  tests land with the permissions branch (landing).
- UI: PrmWin on central tokens. Gap: permission templates +
  inspector landing via the merge queue.
- Operations: denied-access logging partial; four-eyes rules and
  record-level restrictions are recorded gaps.

### 15. Platform: licensing, help, language, performance
- Code: licensing build landing via the merge queue (LicenseWin's
  one MessageBox-only catch left to that landing); error catalog
  exact ×4; InvPrn silently falls back on an invalid stored color.
- Tests: ErrorCatalogTests, SchemaMigratorTests, PerfHarness.
  Gap: Kern.Tests cannot execute on Linux (Windows-owed).
- UI: whole-window RTL, popup direction sync landing; Lang gaps
  Ar 12 / Fr-Tr 82 pre-existing (real translations needed, never
  invented). Gap: Arabic visual proof owed.
- Operations: F1 routes everywhere but the encrypted indexed help
  package is commercial-phase work; installer/signing/demo data
  not done; vendor key custody is Man's action.

## Batch ranking

1. **Batch 1 (this branch, now): central error reporting.** The
   106 MessageBox-only catches + 3 non-exempt silent catches.
   Highest impact: every section benefits; failures become
   catalog-coded log lines Man can report by number, matching his
   error-catalog rule; zero behavior change for successful paths.
2. **Batch 2: bank statement import + matching** (Accounting).
   Closes the bank loop; ERPNext/Odoo pattern.
3. **Batch 3: stock-reservation order flow** (Sales/Inventory).
   Prevents overselling; ERPNext pattern.
4. **Batch 4: OptWin L4–L7 + POS X/Z denominations** (Options/POS).
   Loyalty and tenders become real at the till; Phenix pattern.
5. **Batch 5: manufacturing operations** (routings, work centres,
   job cards, subcontracting, variance). Largest module gap.
6. **Batch 6: HR formula engine + statutory packs** (payslip print,
   bank file, shifts, leave policies).
7. **Batch 7: CRM automation** (opportunity items, scoring,
   assignment, drag kanban, forecast).
8. **Batch 8: maintenance wizards + document audit + task
   scheduling** (Al-Ameen explaining wizards; audit-as-report).
9. **Batch 9: F1 encrypted help build** (viewer, index, search,
   signed PDF copy).
10. **Batch 10: commercial packaging** (installer, signing,
    code-protection selection, demo data) — research-first.

Owner decisions that gate later batches (not guessed here): sales
17-class report target branch; e-invoice country/format; SMTP;
group/class store separation; kept grid caps; ClsWin parent
picker; four unphotographed Phenix Options sections; vendor-key
custody.

## Batch 1 scope (implemented on this branch)

- `BaseWin.ReportWindowError(ex, image)`: one central helper —
  reports the catalog code (`AppError.Code`, else
  `WindowOperationFailed`) through `AppHost.Errors.Report`, then
  shows the coded catalog message for `AppError` (message + hint +
  error number, the InvoiceWin pattern) or the exception's message
  otherwise. Same dialog, same title, same severity as before.
- Migrate the MessageBox-only catches in the 28 window files not
  owned by a running workstream (106 total minus InvoiceWin,
  LicenseWin, FinancialAnalysisWin, RolloverWin, which stay with
  their owners and are listed as audit exemptions).
- Report the three non-exempt silent catches: MaintWin invalid
  stored-report JSON, InvPrn invalid stored color, CurCard
  configuration-load fallback.
- `tools/audit_error_reporting.py`: permanent gate classifying
  every catch in the app project; fails on silent or
  MessageBox-only catches outside the documented exemptions
  (logger/catalog terminal guards, startup diagnostics, rollback
  cleanup, preview-typing fallback, owned-workstream files).
- Gates: build 0/0 (.NET 10), all audits exit 0, Errors parity
  exact ×4, no new Lang gaps, harnesses green, Kern.Tests builds.
  No migrations touched.

Windows-owed after Batch 1: error dialogs still appear correctly
(spot-check one migrated window per family, Arabic + English),
Kern.Tests execution, live PostgreSQL.
