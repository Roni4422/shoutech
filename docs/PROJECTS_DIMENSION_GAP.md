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
