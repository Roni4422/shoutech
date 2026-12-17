# HR Formula Engine Study — compare first, then choose the best

Owner directives: 2026-12-02 13:39 "Upgrade app to be better";
2026-12-02 13:44 "WHILE YOU UPGRADING COMPARE AND CHOOSE THE BEST";
product formula: POWER like Al-Ameen, COMPLETE like Phenix, FLEXIBLE
like Sahli Soft. For every design choice below, the four benchmarks
were compared first and the best pattern for power + ease was
adapted as ShouTech's own. No familiar/first option without
comparison.

## Evidence base

- **ShouTech before this tranche** (migration 065): components with
  Fixed / PercentOfBase / PercentOfGross only; a fixed 30-day
  divisor constant; no formula, no slab tables, no bank file;
  payslip report existed (RptBase) but was not reachable from the
  payroll window. Source: `docs/BUILD_HR_DESIGN.md`, `src/Dom/Entities/Hr.cs`.
- **Al-Ameen**: payroll evidence in this repo is regional-practice
  level (marked ⚠ in BUILD_HR_DESIGN comparison tables) — component
  lists with rates held as data, simple strong windows. No Al-Ameen
  formula-language evidence exists in repo; none is invented here.
- **Phenix v10**: HR evidence in repo = the comprehensive employee
  administrative-movement document (leave balance/duration, recurring
  + non-recurring financial movements, workplace link, print editor +
  movement report, official numbered document) from the owner's
  2026-12-01 Phenix screenshots. Phenix governs field/tool
  completeness; its payroll formula mechanics are not documented in
  repo evidence and are not claimed.
- **ERPNext / Frappe HR** (docs.frappe.io, support.frappe.io,
  checked 2026-12-02): salary components carry a Python
  condition/formula expression with variables (`base`,
  `payment_days`, component abbreviations, slip fields); income tax
  uses Income Tax Slab tables (From/To/Percent bands, progressive,
  last band open-ended).
- **Odoo Payroll** (Odoo documentation, checked 2026-12-02): salary
  rules are Python expressions executed in sequence order, grouped
  by classes (Basic / Allowance / Gross / Deduction / Net).

## Comparison per design choice

### 1. Formula model

| Benchmark | Pattern |
|---|---|
| Al-Ameen | Rates as data; no formula language in evidence |
| Phenix | Completeness of fields/tools; formula mechanics not in evidence |
| Frappe HR | Per-component Python expression over slip variables |
| Odoo | Per-rule Python expression, sequence-ordered, classifyd |

**Choice:** Frappe's component + formula + variables shape, but with
a **bounded safe evaluator instead of Python execution**. A
commercial desktop program must never execute stored code: the
evaluator accepts only numbers, the named variables (`base`,
`gross`, `paid_days`, `period_days`, `unpaid_days`, `absent_days`,
`overtime_hours`, `daily_rate`), `+ - * / %`, unary minus,
parentheses, and `min/max/round/abs`. Formulas are validated when
saved (unknown names refuse with HR-1011) and again at run time;
division by zero and negative computed amounts refuse the run with
the same catalog code. This keeps Frappe's power, removes its code-
execution risk, and stays simple like Al-Ameen.

Ordering semantics: formula earnings see the running gross (base +
earnings already computed, in structure-line order); deductions and
employer lines see the final gross. PercentOfGross keeps its
existing order-independent behavior — the 065 contract is unchanged.

### 2. Tax slabs / statutory deduction tables

| Benchmark | Pattern |
|---|---|
| Al-Ameen | Rates as data (regional practice) |
| Phenix | Not documented in evidence |
| Frappe HR | Income Tax Slab: From/To/Percent bands, progressive |
| Odoo | Rules encode bands inside expressions |

**Choice:** Frappe's slab-as-data table (`hr_tax_slab_tables` +
`hr_tax_slab_bands`): progressive charge, bands validated (sorted,
non-overlapping, rates 0–100, only the last band open). A slab
component charges on gross for deductions/employer lines and on base
for earnings. Tables are company data — no country's law is
hardcoded, matching the repo rule that rates live in data.

### 3. Pay-period divisor

| Benchmark | Pattern |
|---|---|
| Al-Ameen | Fixed 30-day month is the regional convention |
| Phenix | Not documented in evidence |
| Frappe HR | Payment days drive proration from the actual period |
| Odoo | Worked-days based proration |

**Choice:** governed setting with three modes — `Fixed30` (default,
preserves every existing result), `CalendarDays` (days in the run
month), `Custom` (company value > 0). The divisor used is snapshotted
on the run (`period_divisor`) and on each payslip (`period_days`), so
posted history never changes when the setting changes. Paid days =
divisor − unpaid − absent (clamped at 0); daily rate = base / divisor.

### 4. Payslip print / preview

| Benchmark | Pattern |
|---|---|
| Al-Ameen | Print/preview from the document window |
| Phenix | Print editor + movement report on the employee document |
| Frappe HR | Salary slip print format |
| Odoo | Payslip PDF from the payslip record |

**Choice:** reuse ShouTech's existing central report path — the
payslip report (`HrPayslipWin`, RptBase) already prints through the
central print dialog/preview. The payroll window gains a Print
payslip action that opens that report prefilled with the selected
slip's period + employee. No second print path is created.

### 5. Bank payment file

| Benchmark | Pattern |
|---|---|
| Al-Ameen | Bank transfer lists from payroll data |
| Phenix | Not documented in evidence |
| Frappe HR | Bank remittance from salary slips |
| Odoo | SEPA/bank files per localization |

**Choice:** one generic CSV from employee bank details
(`employee_code,employee_name,bank_name,account_no,iban,amount,
currency,reference`, CRLF, RFC-style quoting). No bank-specific
format is invented. The file reads **posted runs only** (drafts
refuse with HR-1014), includes bank-paid employees only, refuses a
bank-paid employee with no account/IBAN, and is gated by the new
sensitive permission `HR.PAYROLL.BANKFILE`. Employees gained a
`bank_iban` field (migration 148) so the file carries real data.

## What was built (migration 148)

- Domain: `HrCalcTypes.Formula/Slab`, `HrDivisorModes`,
  `HrTaxSlabTable/Band` (progressive charge + validation),
  `HrPayrollSettings`, `PayrollFormula` bounded evaluator,
  `PayrollBankFile.BuildCsv`, calculator overload with divisor +
  overtime; the old signature delegates with 30/0 so every existing
  caller and test keeps its numbers.
- Data (both dialects): widened calc-type CHECKs, component/line
  formula + slab columns, slab tables, payroll settings,
  `period_divisor` on runs, `overtime_hours` on payslips,
  `bank_iban` on employees, `HR.PAYROLL.BANKFILE` permission.
- Payroll GL effect is unchanged except computed amounts: the same
  per-component account split posts the same balanced journal.
- UI: HrStructureWin gains component formula + slab choice, line
  formula + slab choice, a slab-table editor (bands schedule), and
  the divisor settings; HrPayrollWin gains Print payslip + Bank
  file actions (bottom bar; central More-collapse applies).
- Errors HR-1011..1014 in four languages; harness
  `tools/HrFormulaHarness` (29 checks, hand-computed cases) and
  Kern.Tests facts pin the numbers.

## Recorded limits

- Formula variables are the fixed set above; component-to-component
  references (Frappe abbreviations) are deliberately not offered —
  running gross covers the common cases without a dependency graph.
- The bank file is generic CSV only; a specific bank's format is
  added only when a real bank specification is in hand.
- Windows-owed: Kern.Tests execution, visual check (Arabic +
  English) of the new sections, live PostgreSQL through 148.
