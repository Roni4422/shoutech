# Projects cost / billing / WIP dimension — gap and design (2026-12-17)

## Current state (honest)

- `projects` + tasks exist as master data (`Project.cs`, `PrjSv.cs`,
  `PrjRp.cs`): code, name, customer, status, dates, budget, notes.
- Budget lines can reference a project, but budget actuals match the
  GL `cost_center` text against the project code — a convention, not
  a dimension.
- There is no project dimension where money moves:
  `GlLineRequest` carries only account/debit/credit/cost-center/note,
  `journal_entry_lines` has `cost_center` and no `project_code`,
  `InvDoc` has `CostCenter` and no project field, and no invoice or
  journal window produces a project value.
- Therefore project cost, billed revenue, WIP balance and margin
  cannot be reported truthfully today. A read-only summary over the
  cost_center convention would look like the feature while silently
  missing every posting that did not follow the convention, so it
  was deliberately not built.

## Complete slice required to close (one change, all pillars)

1. Migration (next free number): `journal_entry_lines.project_code`
   + index `(company_id via entry, project_code)`; project_code on
   sales/purchase document headers if invoice producers are included.
2. `GlLineRequest.ProjectCode`; `GlPosting` validates the code
   against `projects` (company-scoped, active), persists it, and
   journal reversal copies it to the compensating lines.
3. Producers: manual journal line project picker; sales/purchase
   invoice header project field (window-family uniformity, 4
   languages, RTL) stamping revenue/cost/payable legs per a stated
   rule; payroll/manufacturing cost legs only if claimed.
4. Budget actuals read `project_code`, not cost_center text.
5. Project financials report: billed revenue, direct cost, WIP
   account movement, budget variance, margin — tied to GL by
   construction, with a tie-out row like AR/AP reconciliation.
6. ProjWin shows the financials; permissions on the report.
7. Tests: posting stamps dimension, reversal carries it, report
   sums tie to GL, unknown/inactive project refused, SQLite +
   PostgreSQL parity.

Until that slice lands, projects remain master data + tasks +
budget reference only. Do not market project costing/WIP.

## Update 2026-12-31 — dimension landed for manufacturing producer

Research first (functional reference only): ERPNext moves material
Store -> WIP warehouse/account on Material Transfer and WIP ->
Finished Goods on Manufacture, job-card time priced into the
manufacture entry; Odoo posts components Dr Cost of Production /
Cr Stock Valuation and finished receipt back, the production
account ending at zero, with analytic accounts carrying project
cost. ShouTech already had the staged WIP account (1211) ending at
zero at Close; the missing piece was the analytic/project
dimension. Sources: agritheory.com/accounting/add-value/manufacturing,
odoo.com forum "Set up Accounting for manufacturing".

Landed (migration 223, both engines): `journal_entry_lines.project_code`
+ index, `mfg_orders.project_code` + index; `GlLineRequest.ProjectCode`
validated in GlPosting against live Planned/Active/OnHold projects
(ACC-5038, 4-language catalog), persisted, mirrored on reversal,
aggregation key includes project; manufacturing order carries the
project (window field, 4 languages) and every staged leg
(issue/return/overhead/finish/close/job-time/one-step) is stamped;
project budget lines now enforce and read actuals from the
dimension (BudgetGuard); `ProjectRepository.GetFinancialsAsync`
reports revenue/cost/WIP/margin/budget-variance from posted
dimension lines, shown in ProjWin status bar. Expected-number test
in MfgBdT: raw 20 + overhead 5 = WIP 25 -> finish 25 -> WIP zero,
unknown project refused ACC-5038.

Still open: invoice/journal-window producers (sales/purchase header
project field, manual journal picker), payroll legs, dedicated
financials report window with tie-out row, Windows/PostgreSQL live
proof. Do not market full project costing until those land.
