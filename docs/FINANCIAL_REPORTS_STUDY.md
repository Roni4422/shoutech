# Financial Reports Study — Trial Balance, Balance Sheet, Tax Report

Base: `origin/main` 250d5901. Scope: rebuild the three reports so every
figure traces to a real posted journal line for the chosen company and
period, the trial balance balances, and the balance sheet and tax totals
reconcile to the same posted lines. No other module's posting behavior
changes.

## Audit — why the current reports can show empty or conflicting figures

The historical causes (split-brain chart, cached account balances) were
fixed in earlier phases: `RptQuery` already computes the trial balance
and balance sheet from `journal_entry_lines` joined to the canonical
`chart_of_accounts`, in base amounts. The remaining defects are in the
report layer's definition of "posted" and in what each report includes:

1. **Reversals are counted wrong.** A reversal posts a compensating
   entry (status 1) and marks the original Reversed (status 2), same
   entry date (`GlPosting.ReverseInTransaction`). The trial balance and
   balance sheet filter `status = 1` only, so after a reversal they
   count the compensating entry but not the original — the pair shows
   as the negative of the original instead of netting to zero. The
   correct posted-lines basis is status 1 **and** 2 (the reversed
   original was posted; the pair nets to zero), the same basis
   `BudgetGuard` and the GRNI/AR tie-outs already use.
2. **The trial balance has no opening/closing columns.** It sums only
   the selected period and labels the period net "Balance", so for any
   period that does not start at the first posting its balances cannot
   agree with the cumulative balance sheet. Its journal subquery also
   never joins the journal's company, relying on account-id uniqueness
   instead of explicit company isolation.
3. **The balance sheet cannot balance.** It lists only
   ASSET/LIABILITY/EQUITY accounts, so current earnings (revenue minus
   expense, still sitting in P&L accounts before closing) are missing
   and Assets ≠ Liabilities + Equity whenever the period has profit or
   loss. It also drops any account that has a child account
   (`NOT EXISTS child`), so a posting that ever landed on such an
   account vanishes from the balance sheet while remaining in the
   trial balance, and its `HAVING ABS(...) > 0.0001` drops small real
   balances.
4. **The tax report reads snapshots, not posted lines.**
   `TaxReportingSvc` aggregates `tax_transactions` alone. A snapshot
   whose journal was reversed (or whose journal link is missing) still
   counts, and a missing tax-settings row silently returns an empty
   report. The snapshot carries `journal_doc_no` and
   `tax_account_code`, so the report can and must require a matching
   posted journal line on the tax account, and must net journal
   reversals the same way the GL reports do.

## Design

- **One posted-lines basis** for all three reports: journal entries
  with status 1 (Posted) or 2 (Reversed original), company-scoped
  through `companies` + `journal_entries.company_id =
  chart_of_accounts.company_id`, base amounts
  (`COALESCE(base_debit, debit)`), entry date in range.
- **Trial balance**: per account — Opening (net before `from`),
  period Debit, period Credit, Closing (= Opening + Debit − Credit;
  `Balance` keeps the closing value for existing consumers). Period
  debit total equals period credit total whenever the posted lines
  balance; opening and closing nets are zero on the same condition.
- **Balance sheet**: every ASSET/LIABILITY/EQUITY account that
  actually carries posted lines (no child-exclusion, no amount
  threshold), cumulative to the as-of date, plus one **Current
  earnings** row computed from the REVENUE/EXPENSE posted lines to
  the same date. Assets then equal Liabilities + Equity + Current
  earnings exactly when the trial balance balances.
- **Tax report**: period summary, register, and withholding read
  `tax_transactions` **joined to their posted journal**: the journal
  (or the reversal of that journal) must exist for the same company
  with status 1/2 and carry a line on the row's tax account.
  Reversal journals contribute the snapshot negated, so a reversed
  tax posting nets to zero in the tax report exactly as it does in
  the GL. Missing company/settings now surface as an error instead
  of an empty report.

## Comparison

Counterpart evidence: Al-Ameen from the classic help dump
(`al-ameen-help-utf8.txt` — classic generation, proves the line's
logic, not Al-Ameen 10 screens); Phenix from Man's screenshots and
the tools research notes (report-menu existence only — field-level
detail **unverified**); ERPNext from its documentation and report
guides; Odoo core financial reports are Enterprise-only, so Odoo
rows rest on published report-suite descriptions and are marked
**unverified** for core behavior.

### Trial balance

| Aspect | ShouTech (this build) | Al-Ameen | Phenix v10 | ERPNext | Odoo |
|---|---|---|---|---|---|
| Fields | Code, name, opening, debit, credit, closing | Total debit / total credit ordering options, entry-to-entry range, cost-center choice (classic help) | unverified | Opening (Dr/Cr), Debit, Credit, Closing (Dr/Cr), account, currency | Initial, movements, ending per account (unverified for core) |
| Totals | Period debit = period credit; opening/closing nets zero | Trial balance checked before rollover (classic help) | unverified | Total row, equal debits/credits per pair | Footer totals verify debits equal credits (unverified for core) |
| Drill-down | Account statement report on the same posted-lines basis | Report sources added to trial balance (classic help) | unverified | Click account → General Ledger same period | Any figure opens its journal items (unverified for core) |
| Period handling | From/to dates; opening carried from all earlier posted lines | Annual trial balance with cumulative option (classic help) | unverified | Fiscal year + from/to, period-closing-entry toggles | Fiscal periods, comparison periods (unverified for core) |

Verdict: ShouTech matches the opening/movements/closing structure and
the balanced-totals check; it trails on comparison periods and
in-report drill-down (the account statement exists as a separate
report). Power: equal on correctness, behind on analysis depth.
Ease: ahead for Arabic RTL whole-window reporting.

### Balance sheet

| Aspect | ShouTech (this build) | Al-Ameen | Phenix v10 | ERPNext | Odoo |
|---|---|---|---|---|---|
| Fields | Code, name, amount per account + current-earnings row | Final accounts: balance sheet with closing stock account (classic help) | unverified | Assets, liabilities, equity sections as of a date | Current/non-current assets, liabilities, equity, current-year earnings, retained earnings (unverified for core) |
| Totals | Assets = Liabilities + Equity + Current earnings, from the same lines as the trial balance | Balance sheet imbalance treated as a defect (classic help) | unverified | Two totals must match | Built-in balance check (unverified for core) |
| Drill-down | Account statement on the same basis | unverified | unverified | Drill to General Ledger | Sections open into accounts, figures open journal items (unverified for core) |
| Period handling | As-of date, cumulative posted lines | Year-end final accounts (classic help) | unverified | As-of any date, periodicity comparison | As of any date, comparison periods (unverified for core) |

Verdict: ShouTech now balances by construction (current earnings
included) like the benchmarks; it trails on section subtotals and
period comparison. Power: equal on the balancing guarantee, behind
on presentation depth. Ease: ahead on RTL.

### Tax report

| Aspect | ShouTech (this build) | Al-Ameen | Phenix v10 | ERPNext | Odoo |
|---|---|---|---|---|---|
| Fields | Code, type, treatment, rate, direction, recoverable, currency, counts, taxable, tax, base tax; register with journal number; withholding per supplier | VAT report handling branches (classic help) | VAT activation options evidenced; report fields unverified | Tax summary by tax account from GL entries (unverified in detail) | Base and tax per tax, net tax due; return grids open journal items (unverified for core) |
| Totals | Base-tax totals reconcile to posted tax-account journal lines, reversals netted | unverified | unverified | unverified | Net tax due (unverified for core) |
| Drill-down | Register rows carry the journal document number | unverified | unverified | unverified | Each grid opens its journal items (unverified for core) |
| Period handling | Document-date period, company + jurisdiction scoped | unverified | unverified | unverified | Period comparison (unverified for core) |

Verdict: ShouTech leads on traceability — every tax figure must sit
on a posted journal line on its tax account, with reversals netted —
and on the withholding register; it trails on country return-form
layouts. Power: ahead on audit trace, behind on statutory forms.
Ease: ahead on RTL.

## Proof plan

A harness posts real entries through the actual journal service into
a fresh migrated company database (sale, rent, a reversal, a second
period, and tax postings through the invoice posting path), then
asserts: every report figure traces to posted lines, trial-balance
debits equal credits in each period, balance-sheet assets equal
liabilities + equity + current earnings, tax base totals equal the
posted tax-account journal lines, and reversed postings net to zero
in all three reports. Headless proof only — not a Windows run.

## Issue 39 ledger (2026-12-25): classification, gates, ratios

Benchmark pattern (functional reference only, own identity, no copied
windows/text/code): Al-Ameen/Phenix mapped final-statement accounts;
ERPNext/Odoo ratios computed from mapped report rows and shown only
when the mapped source exists; Microsoft Dynamics financial reporting
with explicit account mapping, dimensions (branch/cost center) and
previous-period comparison. ShouTech keeps its own windows and the
fixed Type/SystemRole classification: `account_type` +
`account_role` + `system_role` (own or inherited through the real
parent chain). Code prefixes and account names are never a
classification input — on the shipped templates 21xx is equity, 3xx
revenue and 4xx/5xx expense, so the old prefix rule (1 assets,
2 liabilities, 3 equity, 4 COGS, 5 revenue, 6 expenses) and the
cash/bank/inventory name guesses produced wrong ratios and sections.

Formula-to-account mapping (one place: `FinClass.Aggregate` over
`RptQuery.FinalAccountsAsync`, shared by the final statements and
Financial Analysis; each account contributes its own movement/closing
once, natural signs, equity includes unclosed cumulative earnings so
Assets = Liabilities + Equity exactly when the trial balance
balances, reported as BalanceCheck):

- Assets/Liabilities/Equity: `account_type` ASSET/LIABILITY/EQUITY.
- Current/non-current: `system_role`
  SYSTEM_CLASS_CURRENT_*/NON_CURRENT_* (inherited), with
  FIXED_ASSETS/ACCUMULATED_DEPRECIATION and
  LONG_TERM/LEASE/NON_CURRENT_LIABILITY roles as non-current; if any
  nonzero balance has no split marker the split is null and dependent
  ratios show n/a instead of a guess.
- Cash CASH/BANK, receivables RECEIVABLE, payables PAYABLE,
  inventory INVENTORY/FINISHED_GOODS/WORK_IN_PROGRESS/RAW_INVENTORY.
- Sales SALES_REVENUE/SALES_RETURNS/SALES_DISCOUNTS (fallback when no
  sales roles exist: revenue minus OTHER_INCOME/GAIN_ON_DISPOSAL/
  FX_GAINS); COGS COGS/MANUFACTURING_VARIANCE, else the traditional
  opening finished + purchases/inputs - closing finished; purchases
  PURCHASES/PURCHASE_RETURNS/PURCHASE_DISCOUNTS/
  PURCHASE_PRICE_VARIANCE; direct labor DIRECT_LABOR; industrial
  INDUSTRIAL_EXPENSE/APPLIED_OVERHEAD; finance/tax
  FINANCE_COST/INCOME_TAX/ZAKAT_EXPENSE; operating expenses are the
  residual EXPENSE family, so totals always tie to the GL.

Persistence: new companies seed `account_role`/`system_role` from the
template (`AccRepo.CanonicalAccountRole/SystemRole`, SQLite and
PostgreSQL); migration 216 backfills existing companies, empty roles
only, never overwriting a user-assigned role. Cash-flow sections and
cash/bank balances read the CASH/BANK role, not the account name.

Permissions/read-only/drill/export: Financial Analysis gates on
ACC.FINANCIAL_ANALYSIS.VIEW (open, refresh, preview, print, Excel/CSV
export of exactly the shown scoped rows); final statements and cash
flow on ACC.FINANCIAL_STATEMENTS.VIEW; trial balance and account
balances on ACC.TRIAL_BALANCE.VIEW; general ledger/account statement
on ACC.LEDGER.VIEW. Denied loads return no rows, so preview/print/
filtered export stay empty. Report grids are read-only
(`RptBase`), double-click drills to the source document/account
ledger, and print/export act on the header-filtered shown rows.

Evidence: `tests/Kern.Tests/FinStmtT.cs` hand-computed aggregates on
shipped numbering (fails under the prefix rule by construction),
previous-period aggregates, unmapped split = null, renamed/renumbered
accounts keep classification, no prefix/name guesses remain, gates,
migration 216 on both engines, four-language keys. Migration 216 was
also run twice on a populated SQLite fixture (idempotent, type guard,
user role preserved). Not proven here: WPF click-through, printer,
live PostgreSQL — Windows CI and Man's Windows run decide.
