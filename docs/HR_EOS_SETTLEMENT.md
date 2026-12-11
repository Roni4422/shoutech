# HR end-of-service & final settlement (P1, migration 173)

## What it does

A final settlement (`HrEosWin`, ribbon HR → Final settlement) is a
document with a Draft → Posted → Reversed lifecycle:

- **EOS** from company-configured service tiers in payroll settings
  (`hr_eos_tiers`, edited in Salary structures → settings row). The
  shipped default is a common Arab labour pattern — 15 days of wage
  per service year for the first 5 years, 30 days/year thereafter —
  stored as data and explicitly **not legal advice**; each company
  configures its own law/policy. Service years are anniversary-based
  with part-year pro-rating. An EOS factor percent on the document
  (default 100) lets the operator apply e.g. a resignation fraction
  explicitly; no fraction rule is hidden in code.
- **Wage basis** is a setting: contractual base salary (active
  assignment, else employee card) or last final payslip gross.
  Daily rate = monthly wage / payroll divisor setting.
- **Unused paid leave** of the termination year is encashed per leave
  type at the daily wage (snapshot lines; posting consumes the
  balances, reversal restores them).
- **Unpaid final salary**: days of the termination month up to the
  termination date, less unpaid-leave/absence days, only when no final
  payslip already covers that month (no double pay).
- **Loans/advances** outstanding are deducted in full; posting writes
  Posted `hr_loan_recoveries` linked to the settlement and settles the
  loans. Draft payroll recoveries for the employee block creation so a
  planned recovery can never collect twice.
- **Other earnings/deductions** are explicit document inputs; other
  deductions require the account they credit.
- **GL** (one transaction via `GlPosting`, source `HR-EOS`): Dr EOS
  expense account per earning part, Cr each loan receivable, Cr
  other-deduction account, Cr net to the payable account — or Dr
  payable when the net is negative (employee owes the company).
  Posting also marks the employee Terminated. Reversal reverses the
  journal, marks recoveries Reversed (audit retained), re-opens loans,
  restores leave and the employee's previous status.
- One live (Draft/Posted) settlement per employee (unique index).
  A stale draft (loan/leave balances moved) refuses posting.
- Permissions: `HR.SETTLEMENT.VIEW/EDIT/POST` (edit/post sensitive,
  administrator-seeded). Errors `HR-1017/HR-1018` in all 4 catalogs.

## Known gaps / deliberate limits

- Leave encashment reads the termination-year balance rows only; it
  does not pro-rate-accrue a partial year or carry prior-year balances
  beyond what allocation/carry-forward already recorded.
- EOS wage basis `LastGross` uses the last final payslip gross; it
  does not average several months or include non-payslip allowances.
- No notice-pay, indemnity caps, tax/social withholding on the
  settlement, or country rule packs — the factor percent, tiers and
  other earnings/deductions are the operator's explicit inputs.
- Settlement payment itself (cash/bank) is a normal payment voucher
  against the payable account, like payroll net pay.
- PostgreSQL migration is written to parity but not live-tested here;
  Windows visual check of `HrEosWin` is owed.
