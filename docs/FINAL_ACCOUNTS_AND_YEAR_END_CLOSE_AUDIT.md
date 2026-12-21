# Final Accounts and Year-End Closing — Research and V3 Audit

Branch reviewed: `v3`  
Review baseline: `811a85445f7e0580ce7730a74bdc80ea5a6f972e`  
Scope: final-account reports, period close, fiscal-year close, carry-forward, depreciation references, and accounting presentation.

## 1. Keep two different workflows separate

"Final accounts" and "closing the books" are related, but they are not the same operation.

### Final-account reports (read-only)

The final-account report family should include:

1. Trading account — net sales, cost of goods sold, gross profit/loss, and direct trading costs.
2. Profit and loss / statement of profit or loss — gross result, other income, operating expenses, finance items, income tax, and net result.
3. Operating / manufacturing statement — production cost, work in progress, manufacturing overhead and production variances where applicable.
4. Statement of financial position — assets, liabilities and equity at a selected date.
5. Statement of changes in equity — opening equity, profit/loss, OCI where applicable, owner contributions/distributions and closing equity.
6. Statement of cash flows — operating, investing and financing activities, with opening-to-closing cash reconciliation.
7. Supporting schedules — trial balance, general ledger, stock valuation, fixed assets/depreciation, receivables/payables ageing, tax, bank reconciliations and audit exceptions.

These reports must not post, mutate stock, or close accounts. A report row must retain source lineage and open its originating document or journal in read-only mode. Aggregate rows should expose the underlying contributing entries.

### Period/year close (controlled accounting operation)

Closing is a workflow with prerequisites, approvals, journals, locks and audit history. It must not be triggered merely by opening a final-account report.

## 2. Research findings and benchmark implications

### Microsoft Dynamics 365 Finance

- The financial-period-close workspace tracks tasks, owners, due dates, dependencies and completion state across a close schedule.
- Period-end preparation includes completing subledgers, posting journals, foreign-currency revaluation, settlements, allocations, adjustments, review of journals and financial statements, and then placing periods on hold or restricting them.
- Year-end close validates account types and mappings, transfers balance-sheet balances forward, and transfers profit/loss balances to retained earnings. It can create an optional closing transaction and supports reruns after later adjustment entries.

ShouTech implication: build a close checklist/workspace with dependencies and evidence, not only a Close Period button. Make the year-end run repeatable and revision-aware without duplicating or deleting posted history.

### ERPNext

- Its Period Closing Voucher transfers income and expense balances to a selected equity account through balanced GL entries.
- Its documented pre-close checklist includes bank/payment, stock, tax, depreciation, deferred accounting, accruals, corrections, and review of P&L, balance sheet, trial balance, receivables and payables.
- Period Closing Voucher itself does not protect against backdated postings; accounting-period/frozen-date controls are separate.

ShouTech implication: keep the closing journal and the period lock as separate but coordinated operations. Never assume a closing journal alone prevents later changes.

### Odoo

- The year-end guidance emphasizes reconciliations, draft-entry review, depreciation, deferred revenue, tax, loans, suspense accounts, receivables/payables, and balance-sheet account review.
- Odoo's model differs from systems that require a full P&L closing voucher: reports can remain dynamically computed, while current-year earnings are allocated and lock dates protect the books.

ShouTech implication: make the close policy explicit per company. The report engine must remain correct whether the company uses explicit income-statement closing entries or a report-time current-year-earnings presentation. Do not mix both methods for the same year.

### Al-Ameen ERP 10

- The documented final-account flow separates Trading, Profit and Loss, Balance Sheet and (where licensed/needed) Operating reports.
- Final-account hierarchy/classification determines which normal accounts contribute to each report. Final-account reports are read-only.
- Its year-end carry-forward wizard lets the accountant choose which final accounts close and which balances carry forward; it preserves the old-year file, writes opening balances in the new-year file, and carries open commercial documents and stock data according to separate rules.
- Its documentation also supports reviewing account balances across years and drilling from movements into their source entries/documents.

ShouTech implication: preserve distinct Trading, P&L, Operating and Balance Sheet report identities, even if they share a statement engine. The carry-forward wizard must expose a preview of what carries, what closes, and what open operational documents move.

### Phenix

Public Phenix/Tech Hub documentation describes accounting closures by office/branch and a closing date. Once closed, transactions dated before the closure are refused; backdated work requires an authorized removal of the closure. Public documentation located for Phenix does not establish a complete, detailed IFRS final-account or year-end carry-forward design, so no unsupported feature parity is assumed.

ShouTech implication: retain the branch/company scope and dated posting barrier, but use audited, permission-gated reopen with a mandatory reason rather than an untracked delete.

## 3. V3 as-built findings

### Existing foundations

- `app/SvcApp/FinStmtRepo.cs` contains statement definitions and account mapping for SFP, PL, CF and SOCE, plus cash-flow and closing-account mappings.
- Closing roles currently include `REVENUE`, `EXPENSE`, `INCOME_SUMMARY`, `RETAINED_EARNINGS` and `OWNER_DISTRIBUTION`.
- `app/Views/FinStmtWin.xaml.cs` lets the accountant map individual accounts to financial statement lines and closing roles.
- `app/SvcApp/ClsSrv.cs` creates and posts the year-end income-statement closing journal. It validates company/year ownership, twelve contiguous periods, earlier-period closure, an open final period, absence of unposted items, account mappings, equity closing targets and duplicate closing references.
- `app/Views/PeriodCloseWin.cs` provides a period list, unposted-items list, close/reopen actions and localized labels. Reopen requires permission and a reason.
- `docs/ACCOUNTING_CHART_PERIODS_YEAR_CLOSE.md` describes the intended sequence: close earlier periods, post the closing journal in the final open period, close the final period/year, then create the next fiscal year.
- `tools/Period/Program.cs` is a SQLite period-control harness covering period closure, posting guards, company isolation, permissions, reopen reasons, and fiscal roll-forward activation. This is not by itself proof of the full `ClsSrv` year-end journal or a live PostgreSQL year-end run.
- `app/Views/AssetWin.cs` contains a configurable depreciation workspace with profiles, draft/approve/archive/post/reverse, correction, and prior-year reference actions. `src/App/SvcApp/AssetDepreciationWorkspace.cs` contains the depreciation calculation policies and conventions.

### Gaps and risks to resolve

1. **Report surface and routing:** `app/SvcApp/RibbonNav.cs` routes `Accounts.Trading` and `Accounts.Operations` to `ClosingAccountsWin`. A matching declaration/file was not located in the inspected v3 tree paths or code-search results. Confirm the type resolves in the actual solution build and that both routes open the correct distinct reports. Do not leave a placeholder or a missing type behind.
2. **Trading vs P&L semantics:** the financial statement seeds include cost of sales, purchases and gross profit in PL, while the ribbon also exposes a separate Trading route. Define one canonical calculation model and reuse it so Trading and P&L cannot disagree or double-count purchases, stock movements, direct costs, returns or discounts.
3. **Closing journal retry safety:** `ClsSrv.CreateClosingEntryAsync` checks for an existing non-reversed closing reference, then calls draft creation and posting as separate service operations. Review failure recovery and concurrency: a failed post after draft creation must not permanently block a safe retry, and two simultaneous close requests must not create duplicate closing journals. Prefer one transactional/idempotent close operation with a persisted run identity and explicit retry state.
4. **Closing journal coverage:** the service currently closes revenue/expense posting accounts and transfers net profit/loss to retained earnings through the income-summary account. The `OWNER_DISTRIBUTION` mapping is configurable but is not consumed by this service. Define owner distributions as separately approved equity movements; never silently treat them as an expense or automatically distribute profit.
5. **No-activity year:** the service returns `Created=false` when no non-zero P&L account balances exist. The year-close workflow must still permit a validated zero-activity close, with a clear audit record and no artificial journal.
6. **Period model:** the current year-close service requires exactly twelve contiguous periods. Decide whether the product must support special adjustment/closing periods (for example, a 13th audit-adjustment period) and non-monthly fiscal calendars before locking the schema/UI contract.
7. **Carry-forward proof:** verify the actual new-year opening trial balance account-by-account, including foreign-currency amounts/rates, customer/supplier subledger open items and due dates, cost centres, branches, inventory quantities/valuation, WIP, fixed assets, loans and tax balances. Do not duplicate balance-sheet opening balances if the chosen model carries them implicitly.
8. **Rerun after audit adjustments:** define how a year-end run is superseded/reversed/rebuilt after approved adjusting entries. Preserve every prior run and journal in audit history; never overwrite or delete posted history.
9. **Financial statement completeness:** verify the IFRS 18 operating-profit and profit-before-financing-and-income-tax subtotals, expense analysis by nature/function, management-defined performance measures and comparative periods. Keep local statutory/tax reports separate from IFRS presentation.
10. **Cash-flow classification:** current seeds support operating/investing/financing mapping, but verify both direct and indirect methods, non-cash investing/financing disclosures, financing-liability movement reconciliation and opening/closing cash tie-out.
11. **Depreciation close integration:** the final close checklist must require review of useful life/residual value and posting of approved depreciation runs. Archived depreciation runs are immutable historical references, not postings in the next year.
12. **Permissions and audit:** separate permissions for prepare, review, approve, post closing journal, close period, close year, carry forward, reopen and publish statements. Record actor, UTC timestamp, company, fiscal year, run/version, source data cut-off, report parameters, approvals, journal IDs, and reason for every reopen/rerun.

## 4. Recommended ShouTech close workflow

1. Open a company-scoped Close Workspace and select the fiscal year.
2. Show status tiles and a dependency-aware checklist: sales/purchases, inventory valuation, manufacturing/WIP, payroll, bank reconciliation, AR/AP, tax, foreign currency, fixed assets/depreciation, accruals/prepayments, provisions/impairment, loans/leases, suspense and intercompany.
3. Run pre-close diagnostics. Each exception opens the relevant source/report; unresolved blocking exceptions prevent approval.
4. Generate draft Trading, P&L, Operating, SFP, SOCE and Cash Flow statements. Each total drills into its account mappings and source transactions.
5. Let the accountant record and approve adjusting journals, with attachments/evidence and a separate reviewer.
6. Freeze normal posting for the final period or apply controlled close mode. Keep the final adjustment/closing period open only for authorized closing work.
7. Create a preview of the closing journal: each P&L account, balance, debit/credit close line, income-summary total, net profit/loss, and retained-earnings destination.
8. Require approval and post the closing journal idempotently. Validate that all P&L balances are zero after posting and the journal is balanced in base and reporting currencies.
9. Close the final period and fiscal year only after all gates pass. Reopening requires elevated permission, a reason and a full audit event.
10. Run a carry-forward preview, then create the new fiscal year. Reconcile opening balances and open subledger/inventory/asset details before activating normal posting.
11. Preserve immutable close snapshots and all previous run versions. Late audit adjustments create a new run/reversal chain, not destructive edits.

## 5. IFRS and Kuwait readiness

- IFRS 18 replaces IAS 1 for annual periods beginning on or after 1 January 2027 (early application permitted). It adds defined profit-or-loss subtotals and disclosures for management-defined performance measures. The statement model should be versioned by effective date and allow comparative restatement/presentation without rewriting historical journals.
- The IFRS 18 amendments also affect IAS 7 presentation, including the indirect-method starting point and interest/dividend cash-flow classification.
- IAS 10 requires distinguishing adjusting events (evidence of conditions existing at reporting date) from non-adjusting events (conditions arising after it); material non-adjusting events require disclosure rather than changing year-end amounts.
- IAS 16 requires systematic depreciation over useful life and annual review of useful life and residual value. The review can change estimates prospectively; it must not rewrite prior posted depreciation.
- Kuwait CMA Circular 09/2026, published 8 June 2026, addresses preparation for IFRS 18 implementation for periods beginning on or after 1 January 2027. The company-specific statutory applicability and any sector-specific directions must be configurable and confirmed by the accountant.

## 6. Acceptance tests before commercial sign-off

- Profit, loss, zero activity, contra revenue, contra expense and mixed-balance P&L accounts.
- Parent-level closing role inheritance, missing mappings, duplicate income-summary/retained-earnings mappings, inactive accounts and wrong account types.
- Balanced close journal and post-close zero P&L balances; balance-sheet balances unchanged.
- Draft failure, post failure, retry, duplicate click, two concurrent close requests, process crash/restart and reversed closing journal.
- Twelve-month year, non-calendar year, leap year, missing/overlapping period, optional adjustment period and year with no transactions.
- Re-run after approved late adjustments; preserve old snapshots and journal lineage.
- Opening balances tie to prior closing balances; foreign currency, cost-centre, branch, subledger, inventory and fixed-asset details reconcile.
- SQLite and PostgreSQL integration tests, including transaction isolation and unique/idempotency constraints.
- UI click-through through the actual ribbon/menu routes; theme, company context, language and RTL/LTR follow the main window.

## 7. Public references

- Microsoft Dynamics 365 year-end close: https://learn.microsoft.com/dynamics365/finance/general-ledger/year-end-close
- Microsoft Dynamics 365 period close: https://learn.microsoft.com/en-us/dynamics365/finance/general-ledger/close-general-ledger-at-period-end
- Microsoft Dynamics 365 financial period close workspace: https://learn.microsoft.com/en-us/dynamics365/finance/general-ledger/financial-period-close-workspace
- ERPNext Period Closing Voucher: https://docs.frappe.io/erpnext/period-closing-voucher
- Odoo year-end closing: https://www.odoo.com/documentation/20.0/applications/finance/accounting/taxation/fiscal_year/close_fiscal_year.html
- Al-Ameen ERP 10 final accounts: https://docs.alameensoft.com/en/amn10/accounts/view-final-accounts/
- Al-Ameen ERP 10 carry-forward: https://docs.alameensoft.com/en/amn10/year-end/
- Phenix closing entries: https://techhub.saworks.io/docs/accounting/closing-entries/closing-entries/
- IFRS 18: https://www.ifrs.org/issued-standards/list-of-standards/ifrs-18-presentation-and-disclosure-in-financial-statements/
- IAS 7: https://www.ifrs.org/issued-standards/list-of-standards/ias-7-statement-of-cash-flows.html
- IAS 10: https://www.ifrs.org/issued-standards/list-of-standards/ias-10-events-after-the-reporting-period/
- IAS 16: https://www.ifrs.org/content/dam/ifrs/publications/pdf-standards/english/2021/issued/part-a/ias-16-property-plant-and-equipment.pdf
- Kuwait CMA Circular 09/2026: https://www.cma.gov.kw/en/web/cma/cma-board-releases/announcements-and-circulars/-/cmaboardreleases/detail/1944817
