# Ultimate family 2 — Accounting, vouchers, reports, tax (2026-12-30)

Man's directive: research and compare against Microsoft and the strong
global/local programs, choose the best, and treat — not only report.
Governing additions: linkage/cycles are their own axis (family 7);
every financial/accounting cycle closes cycle by cycle with its own
acceptance file (coordinated with the cycles family); issues 37–42 and
every open issue are binding by their acceptance criteria (coordinated
with the issues family); this plan comes first in `docs`, each item
with status, evidence and acceptance criterion for the plan engineer;
no scattered implementation before it; documented research/comparison
with alternatives, rejections and the chosen best gates every stage.

Base inspected: `reduce-latest-2026-12-04` content at `07d9778e3`
(index over `aeac83695`, all three CI green there). Work happens on a
separate branch; development push only; never `reduce`, never `v3`/`work`
as a whole. Windows run and live PostgreSQL remain Man's proof — CI
green is never claimed as either.

## Sources (consulted 2026-12-30, functional reference only)

- Microsoft Dynamics 365 Finance — general journal processing (journal
  names as templates with defaults, voucher templates, periodic
  journals, account structures enforcing required dimensions, posted
  transactions cannot be deleted):
  https://learn.microsoft.com/en-us/dynamics365/finance/general-ledger/general-journal-processing
- Microsoft Dynamics 365 Finance — year-end close (opening transaction
  always, closing transaction optional, retained-earnings transfer,
  validation feature, permanently-closed option):
  https://learn.microsoft.com/en-us/dynamics365/finance/general-ledger/year-end-close
- Microsoft Dynamics 365 — financial reporting (row/column/reporting
  tree definitions, dimension filters, drill to voucher transactions,
  report currency):
  https://learn.microsoft.com/en-us/dynamics365/fin-ops-core/fin-ops/analytics/design-financial-reports
- Odoo 20 Accounting (double entry from every document, journals,
  analytic accounting, bank reconciliation models, outstanding
  accounts, tax grids/return with period lock, withholding as negative
  tax, check register, unrealized currency gains/losses report,
  year-end):
  https://www.odoo.com/documentation/20.0/applications/finance/accounting.html
- ERPNext accounting introduction (source document → GL Entry with
  party/cost center/project dimensions, tax withholding on supplier
  payment, Period Closing Voucher, Accounting Period lock):
  https://docs.frappe.io/erpnext/accounting-introduction
- ERPNext accounting entries / period close (closing voucher transfers
  income/expense to a non-group equity account, cost-center-wise
  option, later voucher transfers only the pending balance, never use
  closing to hide an imbalance):
  https://docs.frappe.io/erpnext/accounting-entries
- Al-Ameen ERP 10 vouchers (journal voucher, receipt/payment with the
  main account added by the program, multi-payment-method voucher,
  commercial paper card tracked to collection/return, cash movement;
  automatic journal generation, ledger, trial balance ready at any
  moment, instant final accounts):
  https://docs.alameensoft.com/amn10/entries/
- Phenix (completeness benchmark: final accounts incl. trading/P&L/
  income, customer statement multi-currency, cash summary, approvals;
  vendor material, marketing claims treated as claims):
  https://phenixsoft.com/ar/blog/building-advanced-financial-and-accounting-reports
- Sahli Soft accounting/warehouses (flexibility benchmark: report
  designer with formulas and multiple print styles per report, year
  rollover with FX differences and opening entries, profit/loss
  distribution to partners, cheque/bill/installment tracking with due
  alerts, operating accounts = production line/cost center/branch with
  percentage overhead distribution, CSV/Excel voucher import):
  https://sahlisoft-sa.com/accounting.php
- Kuwait Qayd/XBRL (optional 2026, mandatory 2027-01-01 for legal
  entities; MOCI system, separate from tax):
  https://kuwaittimes.com/article/42392/kuwait/other-news/kuwait-launches-first-phase-of-qayd-digital-financial-filing-system/
- Kuwait tax (no VAT in force, no withholding tax, 5% contract
  retention until tax clearance, 15% foreign-entity income tax):
  https://www.deloitte.com/content/dam/assets-shared/docs/services/tax/2026/dttl-tax-kuwaithighlights-2026.pdf

No rate is invented anywhere in this plan. Kuwait has no Saudi
zakat/ZATCA; Qayd is a separate filing axis. GCC packs stay
independent per country with explicit per-company activation.

## Comparison and decision table

Status key: **Present** = verified in code at base; **Partial** =
exists with a named break; **Gap** = absent. "Treatment" is what this
family builds now, or the exact staged item handed to the plan
engineer with its acceptance criterion. Nothing is claimed closed
beyond its criterion.

| # | Area | ShouTech now (evidence) | Best at benchmarks | Decision / treatment | Proof required |
|---|---|---|---|---|---|
| A1 | Chart of accounts, account card beside chart | Present: `CoaWin`, `AccCard`, account_type/account_role/system_role classification (issue 39 migration 216), parent never double-counted | Dynamics account structures enforce dimension rules per account; Al-Ameen unlimited levels, account kinds (normal/final/grouping/distribution) | Keep ours; dimension-requirement rules per account already via cost-center-required flag — extend only with the cycles family | Issue 39 criteria: statements by role only, no prefix/name classification; Windows + PG |
| A2 | General journal voucher (JV) | Present: `JrnWin`, balanced-only posting, period lock, reversal = compensating linked entry, origin vouchers view-only elsewhere, central JRN series allocated inside posting transaction (`docs/VOUCHER_STANDARDS.md`, `JrnRp`, `GlPosting`) | Dynamics journal names (template defaults + approval), voucher templates, periodic journals; ERPNext Journal Entry Template | Partial: no journal-name templates/periodic journals. Stage after closing generator: template = saved JV lines + defaults, periodic = schedule generating draft JV (never auto-post) | Template round-trip test; generated draft balanced, unposted until user posts |
| A3 | Receipt/payment vouchers, cash journal | Present: `CshWin` RCV/PAY series, `CashJrn` day-book, party allocation, advances (1216/2206), tafqeet with debtor/creditor prefix incl. fr/tr (dev `c86c59178`) | Al-Ameen multi-payment-method voucher (cash + papers in one operation); Odoo outstanding accounts until bank reconciliation | Keep; multi-tender already in POS/invoice split — voucher-level mixed cash+cheque stays via cheque card link; do not duplicate | Allocation tie-out tests `AcctTieT`; Windows click-through |
| A4 | Behavioral voucher types (Phenix P1) | Partial: types are labels only — `doc_type_definitions` code/name/gl_account_code, nothing consumes behavior (`Definitions.DocTypes`, migration 210 seeds JV/DJV/RCV/PAY/CHQ/CSH/AST-DEP) | Phenix behavioral types; Dynamics journal names carry series/defaults/approval | **Gap staged**: behavior columns (default offset account consumed at entry, approval required flag, series prefix) + consumption in JrnWin/CshWin; migration 219+ both engines. Not built in this slice — schema + two windows + permissions is its own stage | Type with default account prefills; approval-required type cannot post without approval; PG parity |
| A5 | Cheques / commercial papers | Present: `ChqWin`/`ChqListWin`/`ChqRp`, CAS lifecycle transitions, atomic bounce with reversal, portfolio/deposit/clearance/endorsement, due tracking | Al-Ameen paper card to collection/return + due alerts on desktop; Sahli due alerts | Keep; cheque-register-for-allocations named gap stays with allocations owner | Lifecycle tests `ChqWinT`; bounce reversal tie-out |
| A6 | General ledger, statement, general journal report | Present: ledger = deferred/financial movements; statement = all cash+deferred; general journal = all vouchers; FX-differences-only ledger filter (Man deleted the separate FX window 2026-12-25, `FxDiffT`) | Odoo GL/trial/journal audit/partner ledger; Dynamics drill report → voucher transactions | Keep Man's shape; report rows double-click to source (grid family rule) | Report–GL tie-outs `AcctTieT` hand-computed; Windows |
| A7 | Trial balance, final statements, cash flow, ratios | Present: `CloAcW` operations/trading/P&L/balance sheet/financial position, level 1–4 roll-up without parent double-count, previous-period comparison, T/list, balance check zero; start window with presets/validation (dev `60151941f`) | Dynamics row/column/tree report definitions; Odoo dynamic reports unfold/compare/drill | Keep; designer-defined statement layouts are the designer family's axis | Issue 39 criteria + `FinStmtT`, `AcctTieT`; printing on Windows |
| A8 | Period close / reopen | Present: sequential close, unposted-item block (ACC-5022), unbalanced block, reopen with reason + event ledger + audit (migration 127), `PerClW` gated ACC.PERIOD.CLOSE/REOPEN | ERPNext Accounting Period; Dynamics ledger calendar on-hold | Keep | `YrCloseT`; Windows |
| A9 | **Closing-entry generator** | **Gap (named)**: `CloseFiscalYearAsync` refuses while revenue/expense balances remain and demands a manual closing journal; no generator exists | ERPNext Period Closing Voucher (non-group equity closing account, cost-center-wise option, later voucher = pending only); Dynamics opening always + closing optional | **Build now (this slice)** — see alternatives below | New tests: profit, loss, cost-center split, second run no-op/pending-only, then `CloseFiscalYearAsync` succeeds; build 0/0; CI |
| A10 | Cost centers | Present: one entry/card, linked CCEXP/CCREV accounts (migration 206), report + trial balance + item movement; journal lines carry cost_center with validation/split in `GlPosting.ApplyCostCenters` | ERPNext dated Cost Center Allocation totalling 100%; Dynamics allocation rules; Sahli percentage overhead distribution | Partial: no allocation rules. Stage: dated allocation rule (source center → targets %, sum=100 enforced) generating a balanced JV draft | Allocation JV balances, percentages validated, effective dating |
| A11 | Currencies / FX | Present: dated rate bulletin, base amounts on every line (migration 062), realized FX at allocation (509/other income), fail-closed missing rate ACC-5015 | Odoo unrealized gains/losses report + automatic realized on reconciliation; Dynamics currency revaluation | Partial: no period-end unrealized revaluation of open foreign balances. Stage: revaluation preview + reversing JV (never silent), rates from bulletin only | Revaluation JV + reversal next period; tie to open items |
| A12 | Withholding / TDS | Partial: W1 engine (migration 114) at purchase-invoice posting, determination invoice→supplier→company default, thresholds per-document/cumulative, register + report tab, reversal mirrors stored outcome (`Withholding.cs`, `WthTxT`) | ERPNext Tax Withholding Category deducted at payment; Odoo negative tax | Named gap "complete withholding/TDS cycle": payment-time deduction path, certificate/remittance tracking, Kuwait 5% retention as its own retention (not WHT) with clearance release. Stage with purchase cycle (§12), no invented rates — user-configured rules only | Invoice-time and payment-time never double-deduct; retention release on clearance; register ties to GL 2215 |
| A13 | Gulf tax packs | Present: six independent packs, explicit activation, Tax Settings one window, starter rates locked until reviewed, fail-closed zero, provenance fields; Kuwait: no VAT/zakat/ZATCA shown | Odoo fiscal positions/localizations; Dynamics tax codes/groups | Keep; daily official-source check + day-information notice stays as designed; rates never auto-changed | Pack isolation tests; Kuwait company shows no Saudi items (Windows) |
| A14 | Tax Period Report deletion | Partial: Man ordered deletion (2026-12-25); `TaxReportWin` + ribbon `Accounts.TaxReport` + `TxRpS` still present at base; withholding register tab lives inside it | — (Man's decision governs over research) | **Decision needed from Man before deletion**: withholding register (A12) currently only surfaces there. Delete window/ribbon but re-home withholding register into Tax Settings or keep a withholding-only report? Deleting blindly would orphan A12 evidence | Man's choice recorded; then deletion + guards both engines |
| A15 | Qayd / XBRL (Kuwait) | Gap: taxonomy/portal named gap; final statements exist (A7) as the data source | MOCI Qayd mandatory 2027-01-01 | Stage: account→taxonomy mapping table + XBRL instance export from final statements; portal submission only when MOCI specs/credentials exist — no invented taxonomy | Export validates against published taxonomy when available; mapping completeness report |
| A16 | Voucher audit / monitor | Present: `VchMon` admin monitor, hash-chained document events (migration 103/179), activity log with chain verification; report-row audit implementation in progress by its owner (dev `07d9778e3` confirmation) | Phenix document audit; Odoo audit trail + inalterability check | Keep; coordinate, do not duplicate row-audit work | Issue 41 criteria (internal side); external side stays open |
| A17 | Budgets | Present: `BudgetWin`, budget guard in posting core (ACC-5018/5019) | Dynamics budget control; ERPNext budget by account/center/project/dimension | Keep; project dimension gap (A18) limits budget scope | Budget stop/warn tests |
| A18 | Project dimension on journal lines | Gap (named): lines carry cost_center only; projects WIP | ERPNext project dimension on every GL entry; Dynamics project dimension | Stage with projects family: nullable project column both engines + posting carry-through + reports; migration coordinated (219+ numbering shared) | Project P&L ties to GL |
| A19 | Record-level permissions / account limits (Phenix P1) | Partial: RBAC + permission templates + audited denials; no per-account user limits | Phenix record-level permissions | Stage with security family (issue 41 external side separate) | Denied posting audited; limit enforced in service, not UI only |
| A20 | Multi-account party cards (Phenix P1) | Partial: party linked account + advances; one control account per party kind | Phenix multi-account cards | Stage with parties owner; accounting consumes, does not fork party model | Party statement across accounts ties to GL |

## Alternatives considered for this slice (A9) and rejections

1. **Manual closing journal only (status quo)** — rejected: it is the
   named gap; every benchmark generates it; hand-typed closing is the
   classic year-end error source and blocks `CloseFiscalYearAsync`.
2. **Dynamics-style opening transaction into a new database** —
   rejected for this slice: rollover-to-new-DB already exists
   (`bad92c9b8`, open-item detail gap named); same-database closing
   must work first, and Man's rollover spec keeps account cards
   without amounts plus an opening journal.
3. **Auto-close inside `CloseFiscalYearAsync` without preview** —
   rejected: ERPNext/Dynamics both make closing an explicit,
   reviewable voucher; silent posting violates the audit rule.
4. **Chosen: ERPNext-shaped Period Closing Voucher** — preview of
   every revenue/expense balance (account + cost center) to clear,
   explicit generate action posting one balanced JV through the one
   GL path (`GlPosting.PostInTransaction`, source type `YEC`) dated
   the fiscal year end, retained-earnings account resolved by role
   (`RETAINED_EARNINGS`, canonical 2104) or an explicitly chosen
   postable equity account, cost-center-wise lines preserved, second
   run transfers only the pending balance (no-op when already zero),
   reversal through the normal journal-reversal path. Then period
   close + year close proceed under existing checks. Permission:
   existing ACC.PERIOD.CLOSE gate (no new permission invented);
   audited via journal audit + document events.

## Linkage: accounting against every source cycle

Accounting is not complete if any source cycle's posting breaks. Each
row is verified cross-wise; the cycles family owns the per-cycle
acceptance files, this family owns the GL side of each seam.

| Source cycle | GL seam | Cross-check |
|---|---|---|
| Sales / POS / returns | Dr receivable/cashbox, Cr sales (301), tax, COGS/inventory; split tender + commission; loyalty tender | Invoice total = journal total; POS Z-report ties to journals; returns mirror |
| Purchases / GRNI / landed cost | Dr inventory/GRNI clearing (2203), Cr AP gross, withholding deduction leg to 2215 | GRNI rounding true-up still named gap (purchase §12) |
| Inventory / transfers / count | Stock entry/exit = **no journal** (Man's rule); settlement posts variance | Stock value report ties to inventory account; service items never stock |
| Manufacturing | WIP (1211) / finished (1212) / variance (406) / applied overhead (409) with fallbacks | Order cost report ties to WIP movement |
| Fixed assets | Depreciation voucher AST-DEP, disposal gain/loss | Accumulated depreciation ties to asset register |
| HR / payroll | Payroll journal, EOS settlement | Payroll register ties to expense/liability accounts; HR proof still owed |
| Cheques / bank | Portfolio → deposit → clearance/bounce reversal; bank reconciliation marks | Cheque register ties to portfolio account; bank rec ties to bank account |
| Installments | Advanced mode receipt/payment voucher linked both ways; tracking-only = no journal | Plan paid total = allocations; reversal guard gap named (2026-12-30) |
| Branches / sync | Consolidated report by branch/day/type; no direct remote DB | Branch totals tie to central journals after sync |
| Tax | Tax snapshots + control accounts, withholding register | Tax report ties to control accounts per currency |
| Opening / rollover | Opening journal holds every owed account; cards without amounts | Opening trial balance balances; open-item detail gap named |
| Period / year close | Closing voucher (A9) → periods → year lock | P&L zero after closing; balance sheet balances; reopen audited |

## Issues 37–42 (binding, coordinated with the issues family)

- 37 installments: merged dev; Windows/live-PG/Man check owed; 2026-12-30
  advanced/tracking modes added gaps (source-reversal guard, excessive
  voucher rejection) — not closed.
- 38 migrations/parity: workflow-file changes still need workflow
  permission; PG restore + SQLite→PG conversion + clean install owed.
- 39 statements: classification by role only (A1/A7); test execution,
  PG, printing, Windows owed — this family's A9 must not regress it.
- 40 grids: weakest proof; Man's Windows verdict decides.
- 41 security: internal side merged; signing/obfuscator/license
  server/penetration test/clean restore/MFA external — open.
- 42 release gate: FAIL until criteria proven; nothing here closes it.

Phenix P0 (behavioral invoice types, invoice-line dimensions, homeless
header fields) belongs to the invoice family; P1 items touching this
family are A4, A19, A20 and unified transaction log (A16 adjacent).
None is claimed closed by this plan.

## This slice: treatment and acceptance

Build A9 only, completely: engine preview + generate in
`AccountingStructureRepository` (both engines, no new migration —
journal tables already carry source linkage), service surface in
`OperationsService`/`OperationsRepository` with company-ownership
validation, `PeriodCloseWin` generate-closing-entry action gated by
ACC.PERIOD.CLOSE with confirm + result (document number, net profit),
four-language catalogs, error catalog entries, tests
(`YrCloseT` extension: profit, loss, cost-center-wise, pending-only
second run, no-op when zero, year close then succeeds, closed-period
refusal), build 0/0, push development branch only, CI.

Acceptance: hand-computed balances clear to zero per account and cost
center; retained earnings moves by exactly net profit (credit) or net
loss (debit); entry balanced, dated year-end, source `YEC` linked;
`CloseFiscalYearAsync` then succeeds; Man's Windows click-through and
live PostgreSQL still owed and stated, never claimed.

## Stage G — Gulf tax, country by country (explicit stage, Man 2026-12-30)

Answer to Man's question: yes, the new Gulf taxes are in the plan as
their own stage, researched per country from official authorities
first (ZATCA, FTA/EmaraTax, NBR, Oman Tax Authority, Qatar GTA,
Kuwait MOF/MOCI), adviser summaries only as cross-checks. No rate,
threshold or date enters a pack without its official source and
effective date recorded in the rule provenance; future preparation
only with an official legal source; rates never auto-change; the
program checks official sources daily and notices the user in the
main-window day information. Each country pack activates explicitly
per company; packs never leak into each other (a Kuwait company
never sees Saudi zakat/ZATCA).

| Country | In force (verify at build) | Stage items |
|---|---|---|
| Kuwait | No VAT, no withholding tax; 15% foreign-entity income tax; 5% contract retention until tax clearance; DMTT 15% from 2025 for EUR 750m groups (Decree-Law 157/2024, ER 55/2025) with transfer-pricing documentation; zakat 1% / NLST 2.5% for Kuwaiti shareholding/listed as applicable; **Qayd XBRL separate from tax**, optional 2026, mandatory 2027-01-01 | Retention register + clearance release (A12); DMTT scope flag + ETR worksheet + TP disclosure data (not a filing engine for EUR 750m groups until Man orders); Qayd mapping/export (A15) |
| Saudi Arabia | VAT 15%, registration SAR 375k; ZATCA Fatoora phase 2 waves (wave 25 by 2027-02-01), B2B clearance / B2C 24h reporting, UBL 2.1; zakat 2.5% Saudi/GCC share, CIT 20% foreign share; WHT 5/15/20% by payment type | Fatoora adapter (clearance/reporting, hash chain, QR, offline queue); zakat/CIT worksheets; WHT categories in A12 engine |
| UAE | VAT 5% (AED 375k), corporate tax 0%/9% above AED 375k, e-invoicing via accredited provider 2027-01-01 (>=AED 50m) / 2027-07-01 (rest), EmaraTax portal | CT worksheet + registration data; e-invoice export through provider interface (no direct portal claim) |
| Bahrain | VAT 10% (BHD 37,500), NBR; DMTT for large groups; corporate tax draft only — not law, structure-only | VAT pack verified; draft CIT stays structure-only until enacted |
| Oman | VAT 5% (OMR 38,500), CIT 15% (3% small), WHT 10% listed payments, Fawtara e-invoicing 2027 | VAT/CIT/WHT pack; Fawtara readiness when specs publish |
| Qatar | No VAT; CIT 10% foreign share; WHT 5%/7% by type via Dhareeba by the 16th; DMTT/IIR 15% from 2025; e-invoicing draft 2026 | WHT remittance register; VAT structure-only; DMTT flag |

Acceptance per country: official source + date on every rule,
pack isolation test (other countries' items absent), tax report
ties to control accounts, e-invoice adapter proven against the
authority sandbox or explicitly not claimed. Sources consulted
2026-12-30 include ZATCA wave reporting, FTA/MOF UAE summaries,
NBR/Oman TA/Qatar GTA rate pages, Kuwait DMTT analyses
(https://www.middleeastbriefing.com/news/kuwaits-domestic-minimum-top-up-tax-scope-compliance/)
and the Kuwait highlights in the source list above; the stage
re-verifies each figure on the authority's own page before coding.

## Stage P — Phenix CSV comparison (explicit stage, Man 2026-12-30)

Answer to Man's question: yes, we benefited — as comparison, never
as import. The 2026-12-29 Phenix CSV export (375 tables) was
inspected read-only on 2026-12-30: 33 covered, 125 partial,
48 missing, 10 internal, 159 empty/insufficient; P0 3, P1 54,
P2 131, P3 129. Those items are binding plan items tracked
against the same names (this family's share: A4 behavioral voucher
types, A16 unified transaction log/audit, A19 record-level
permissions/account limits, A20 multi-account party cards; P0
invoice-type behavior, invoice-line dimensions and homeless
header fields belong to the invoice family). Empty tables are
never built from a name alone. **No Phenix data is imported,
converted or quoted (the export contains credential material)
except by Man's explicit decision** naming the file, scope and
destination; the comparison report and mapping live in the goal
workspace, not in shipped text, and no Phenix window/text is
copied — functional reference with ShouTech's own identity.
Acceptance: each P0/P1 item closed only by its own criterion in
the comparison ledger, re-verified against current code.

## Stage T — Tax options, invoice/POS tax display, UBL/PINT (Man 2026-12-30)

Verified in current code, not claimed complete before number
tests and Man's Windows run:

- **Options/activation/rates**: Tax Settings is one window
  (`TaxSetupWin`, 974 lines) with country, activation, rules grid
  and rule editor incl. withholding class/account/threshold/mode;
  activation is explicit opt-in, fail-closed zero rate, starter
  rates locked until reviewed, provenance (source URL/reference/
  verification date/data status) on rules. Gap: this is the Tax
  Settings window, not an Options (OptWin) section — OptWin only
  carries "print header tax number". Stage item: an Options tax
  section that opens/embeds the same settings (one engine, no
  parallel store), or Man accepts Tax Settings as the باب.
- **Invoice calculation/display**: invoice carries tax program +
  per-line tax code/rate (`InvoiceWin`, `TaxSvc.ResolveRateForItem`),
  tax snapshots persisted per line with direction/recoverability/
  account/currency/rate/journal (migrations 069/072), print
  variables expose TaxRate/LineTax/TaxTotal. Gap: no per-tax
  breakdown panel naming each tax with its rate, taxable base and
  amount on the invoice window/print — totals only.
- **POS calculation/display**: POS resolves item tax rate/code/
  calculation mode per line, shows line TaxAmount column and tax
  total, status line shows the rate %. Gap: same breakdown gap —
  name/base/amount per tax not shown; receipt variables carry
  TaxTotal only.
- **UBL/PINT**: `EinvXml` (815 lines) builds Saudi ZATCA UBL 2.1
  (standard/simplified, hash chain, QR TLV, VAT validation) and
  UAE Peppol PINT-AE (`urn:peppol:pint:billing-1@ae-1`, TRN
  validation), pure functions over posted documents with local
  validation issues; `EinvT` covers generation. Gap: authority
  submission/clearance (Fatoora API, accredited provider) is not
  proven live; Oman Fawtara/Qatar draft not built; Kuwait has no
  e-invoicing mandate to build against (Qayd is Stage G/A15).

Stage treatment: shared tax-breakdown model (tax code, name,
rate, base, amount, inclusive/exclusive) computed once in TaxSvc
from the same snapshots posting uses, shown on InvoiceWin and
PosWin totals area and in print/receipt variables; Options tax
section per Man's choice above; UBL/PINT submission adapters
behind explicit per-country activation with sandbox proof.
Acceptance: hand-computed multi-rate invoice + POS sale (mixed
15%/5%/0% lines, inclusive and exclusive) where breakdown base x
rate = amount per tax and sums to TaxTotal and to the GL tax
legs; Windows visual check in Arabic/English; no completeness
claim before both.

## Live defect — company currency KWD shows SAR (Man 2026-12-30)

Root cause verified in code: windows initialize currency from the
user preference, not the company. `UsrPref.CurrencyCode` defaults
to "SAR" and resets to "SAR" when invalid (`app/UsrPref.cs:154,720`);
`ShellContext.CurrencyCode` returns that preference
(`app/SvcApp/ShellContext.cs:223`); journal, cash voucher, cheque,
bank card, account card, cash journal, order, POS fallback and
others read `UsrPref.Load().CurrencyCode` directly (30+ sites).
`InvoiceWin` alone resolves `companies.currency_code` first
(`CompanyCurrencyCode()`), which is why only some windows show SAR
for a KWD company. Further hardcoded fallbacks: `InvDoc.CurrencyCode
= "SAR"`, `PosDraft`, `PtyLgS`, `ContractWin`, `InvPrn` sample,
`NumWords` empty-code fallback, `AppConfig` base currency default
"SYP", `FxRates` empty-currency SAR default (accounting slice:
closing entry already refuses with ACC-5040 instead of inventing a
label). Saudi e-invoice SAR literals are correct by country and
stay.

Treatment (whole family, coordinated with the currency agent —
this family does not fork it): one central live source,
`ShellContext.CurrencyCode` resolving `companies.currency_code`
for `AppState.CurrentCompanyCode` (cached per company/connection,
invalidated on company switch), user preference only as pre-company
fallback; migrate every `UsrPref.Load().CurrencyCode` window site
to it; delete SAR/SYP defaults in document models and fallbacks
(empty currency = validation error, never a guessed label);
company creation/opening syncs the preference so legacy readers
cannot drift. Guard: source test forbidding `"SAR"`/`"SYP"`
literals outside country packs, e-invoice profiles, currency
catalogs and tests, plus a KWD-company test asserting journal/
cash/cheque/invoice/POS defaults read KWD. Acceptance is Man's
Windows run with a KWD company; not claimed fixed by this slice.

Currency rollover (Man 2026-12-30): the company currency travels
with data rollover and stays the default with its symbol, fraction
name and rate 1. Verified: rollover keep-list already carries
`companies` (so `currency_code` + `decimal_places` travel),
`currencies` (code, name_en/name_ar, symbol, fraction_name) and
`currency_rates` (`src/Infra/OpsRp.cs` RolloverKeepTables);
KWD fraction is fils with 3 decimals (`NumWords`, `CurCard`
د.ك/فلس). Gaps to prove/fix with the currency agent: no explicit
is-default/is-base flag on `currencies` (default is only
`companies.currency_code`, so a missing KWD currency row or a
stale rate row can still surface SAR through the preference
fallback above); base-currency rate row = 1 is not asserted after
rollover. Acceptance: KWD rollover test — roll a KWD company to a
new database, assert companies.currency_code=KWD,
decimal_places=3, KWD currency row present with symbol/fraction,
base rate resolves 1 on the rollover date, opening journal labelled
KWD — then Man's Windows window check (journal/cash/cheque/
invoice/POS default KWD). Not claimed proven here.

## Slice evidence (2026-12-30, base 07d9778e3)

A9 implemented on branch `ultimate2-accounting-20261230`:
engine preview/generate in `AccStR`, company-ownership proof in
`OpsRp`, service surface in `OpsSv`, Period Close window button +
optional closing account gated ACC.PERIOD.CLOSE, catalog errors
ACC-5038/5039/5040 in four languages, `ClosingEntryTests` on a
real migrated SQLite database (profit 3200 with cost-center split,
loss, no-op second run, pending-only late entry, invalid closing
account, wrong-company refusal, close-year after closing).
Local evidence: Infra and App builds 0 warnings/0 errors; full
WPF app build Release `-warnaserror` with EnableWindowsTargeting
succeeded 0/0 (6m22s). Local testhost could not connect on this
Linux machine (three attempts, 90s/180s/300s timeouts, run
aborted before any test executed) — test execution proof is CI's
and Man's Windows run's, not claimed here. No migration was
needed. Windows click-through and live PostgreSQL remain owed.
