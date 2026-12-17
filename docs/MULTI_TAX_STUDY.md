# Multi Tax Programs — Study

Man's directive (2026-12-01): "what about tax my app should have multi tax programs."
The program must support multiple tax programs/regimes side by side, not one fixed
tax setup. A tax program is a named, configurable regime (VAT/sales tax,
withholding/TDS, excise or other levies) with its own codes, rates, effective
dates, calculation basis, compounding order, liability/recoverable accounts, and
reporting. Companies enable the programs they need; documents apply the right
program(s); reports break down per program.

## 1. What exists today (audited in code, base 1f7740a5)

- `company_tax_settings` (migration 067): ONE row per company — one country,
  one scheme, one registration number, one enabled flag. This is the single
  regime anchor everything hangs off.
- `company_tax_rules` (067 + 070 provenance + 114 withholding): effective-dated
  codes with rate, calculation mode (Exclusive/Inclusive), is_compound,
  is_recoverable, output/input account codes, default flag, data status, and
  withholding fields (is_withholding, withholding account, threshold amount/mode).
  Codes are flat: no program grouping, no per-program accounts or ordering.
- `TaxSvc` (app/Services/TaxSvc.cs): SetTaxEnabled (seeds country-pack starter
  rules), SaveRule, LoadSettings, LoadRules, LoadCodes(asOf) — codes are
  filtered by the single settings country and exclude withholding rules.
- Document lines carry one `tax_code` + `tax_rate` + calculation mode
  (migration 068). InvoiceWin's header tax field is DB-sourced from LoadCodes.
- Posting (InvRepo.BuildGlLines): GL tax split groups lines by tax code and
  resolves each rule's output/input account (falling back to the VAT accounts);
  non-recoverable input tax stays in purchase cost. Per-code splits already
  exist — the engine is code-driven, which generalizes cleanly to programs.
- `tax_transactions` register (069 + 072 document_date + 073 immutability):
  one immutable row per (document, line, tax code) with journal number, so
  register rows trace to posted journal entries. Withholding writes its own
  register row (line 0) through WithholdingTax (src/Infra/Withholding.cs).
- Withholding/TDS (purchase cycle W1): invoice-time model, GL 2215, thresholds,
  party default code, reversal mirror rows. It already behaves as a second
  regime beside VAT on purchase documents — but as a special case, not as a
  program.
- `TaxReportingSvc`: period aggregation + register read over tax_transactions,
  grouped by code/type/direction/currency. No program dimension.
- Windows: TaxSetupWin (settings + rules), TaxReportWin (period report).
  Ribbon: Accounts.TaxConfiguration, Accounts.TaxReport.
- Country packs: TaxCountryPackCatalog seeds starter rules marked
  BASELINE_REVIEW_REQUIRED; posting refuses unreviewed starter rules. Rates are
  data, never hard-coded — this stays.

Single-regime limits to remove: one settings row decides the country for every
code; codes have no program, no program accounts, no compounding order across
regimes; the report cannot break down per regime; withholding is a flag, not a
program; a company cannot run e.g. VAT + excise + withholding as named,
separately reported regimes.

## 2. Benchmark comparison (fields, buttons, workflows)

| Aspect | Al-Ameen V10 | Phenix v10 | ERPNext | Odoo | ShouTech today |
|---|---|---|---|---|---|
| Regime model | Tax definitions with accounts (help text evidences tax setup; multi-regime detail unverified) | Tax field on invoice header with lookup (evidenced by Man's header spec); program model unverified | Tax templates + tax classes select account/rate sets per transaction; TDS classes separate | Taxes with tax groups; fiscal positions remap taxes/accounts per partner/region | One settings row + flat codes |
| Multiple levies on one document | unverified | unverified | Template rows stack multiple taxes with row-wise bases | Multiple taxes per line, group subtotals, price-included flags | One code per line; withholding as special case |
| Compounding | unverified | unverified | "On previous row amount/total" bases | Included-in-price + tax groups order | is_compound flag on rules, no cross-regime order |
| Accounts | per-tax accounts (unverified detail) | unverified | per-template-row account heads | per-tax repartition accounts | per-rule output/input accounts |
| Reporting | tax reports by code (unverified detail) | unverified | tax register / TDS reports per class | tax report by tax/group | register by code, no program breakdown |

Adopted pattern (power + ease): ERPNext's class/template separation and
Odoo's named tax groups converge on the same shape — a named regime grouping
codes with its own accounts and order. ShouTech adopts that shape in its own
form: **tax programs** as first-class definitions over the existing rules
table; codes belong to a program; programs carry kind, calculation basis,
compounding order, liability/recoverable accounts; company enablement per
program; documents keep choosing codes (now program-aware); posting splits GL
per program through the existing code-group engine; the register and report
gain the program dimension. Withholding becomes a program kind, keeping its
built behavior. No parallel tax system; no country statutory pack is invented
— packs remain data needing Man's country choice.

## 3. Design

Schema (migration 131, both dialects):
- `tax_programs`: company_code, program_code, program_name, program_kind
  (VAT/SALES/WITHHOLDING/EXCISE/OTHER), is_active, effective_from,
  calculation_basis (Exclusive/Inclusive), compounding_order,
  liability_account_code, recoverable_account_code, is_default, audit columns.
  UNIQUE(company_code, program_code).
- `company_tax_rules.program_code` (default 'DEFAULT') + index. Backfill:
  a DEFAULT program per company that has tax settings; withholding rules move
  to a WHT program created where withholding rules exist. Lossless: no rule
  loses its code/rate/accounts.
- `tax_transactions.program_code` (default 'DEFAULT') + index. Register
  uniqueness already keys on tax_code, and a code belongs to exactly one
  program, so per-program rows stay exact.

Code:
- TaxSvc: TaxProgramRec + LoadPrograms/SaveProgram (ACC.TAX.MANAGE, audited);
  TaxCodeRec/TaxRuleRec/TaxRuleDraft carry ProgramCode; LoadCodes returns the
  program with each code and only codes of active programs; SetTaxEnabled
  seeds the DEFAULT program.
- Posting: BuildGlLines resolves the rule's program and falls back to the
  program's liability/recoverable account when the rule account is empty;
  WriteTaxTransactions stamps program_code; withholding register rows stamp
  the WHT program. Reversal/bin compensation already clone journal lines, so
  per-program splits reverse exactly.
- Reporting: TaxReportingSvc rows carry ProgramCode; period report groups by
  program; register rows trace to journal numbers as today.
- Window: TaxProgWin — programs schedule + selected program's codes schedule,
  bottom buttons, shell context, F1 topic, own tint; ribbon
  Accounts.TaxPrograms. Invoice header tax lookup stays DB-sourced and now
  shows the program with the code.

Proof: TaxProgHarness posts a purchase invoice under VAT + withholding
programs and a sales invoice combining codes from two programs, asserting
per-program GL splits, register rows, reversal exactness, and report
reconciliation to the same posted lines.

## 4. Country tax program packs (Man's scope, 2026-12-01)

Country packs are tax programs carrying that country's structure as editable,
effective-dated data. Starter rules seed as BASELINE_REVIEW_REQUIRED and
posting refuses them until reviewed (existing safeguard). Coverage:

| Country | Pack | Standard rate | Reduced/other | Source status |
|---|---|---|---|---|
| Saudi Arabia | VAT | 15% | zero/exempt classes | ZATCA (existing) |
| Egypt | VAT + schedule | 14% | 5% machinery | ETA law 67/2016 (existing) |
| Jordan | General sales tax | 16% | schedules 10/5/4/2/1 | ISTD (existing) |
| UAE | VAT | 5% | zero/exempt | MoF (existing) |
| Bahrain | VAT | 10% | zero/exempt | Bahrain gov (existing) |
| Oman | VAT | 5% | zero/exempt | Tax Authority (existing) |
| Lebanon | VAT | 11% | zero/exempt | PwC summaries + MoF; catalog's 10% was stale (pre-2018) — corrected |
| Algeria | TVA | 19% | 9% | corroborated rate tables |
| Morocco | TVA | 20% | 14/10/7 | corroborated rate tables |
| Tunisia | TVA | 19% | 13/7 | corroborated rate tables |
| Palestine | VAT | 16% | — | corroborated rate tables |
| Sudan | VAT | 17% | — | corroborated rate tables |
| Mauritania | TVA | 16% | — | corroborated rate tables |
| Djibouti | TVA | 10% | — | corroborated rate tables |
| Comoros | Consumption tax | 10% | turnover-tax character | partial: sources disagree VAT vs turnover tax |
| Yemen | GST | 5% | — | unverified: sources conflict (5% vs stale 15%) |
| Kuwait | structure-only | no VAT | withholding/zakat structures exist | PwC NA; local configuration |
| Qatar | structure-only | no VAT yet | withholding exists | PwC NA; VAT planned, not in force |
| Iraq | structure-only | no VAT | sales tax varies by good/service | PwC: varies; local configuration |
| Libya | structure-only | no VAT | — | PwC NA |
| Syria | structure-only | unverified | sources conflict (0/10/13%) | local legal verification required |
| Somalia | structure-only | unverified | sources conflict (none/5/10%) | local verification required |
| Türkiye | VAT (KDV) | 20% | 10/1 | Revenue Administration (existing) |
| France | TVA | 20% | 10/5.5/2.1 | European Commission rate table |
| Germany | MwSt | 19% | 7 | European Commission rate table |
| USA | structure-only | no federal VAT | state/local sales taxes | state datasets required; no invented rates |

Withholding: several packs note withholding structures (e.g., Egypt, Jordan,
Qatar contractor withholding) — withholding rates vary by payment type and
residency, so packs carry the withholding program structure; specific
withholding rates are company-configured data, marked unverified unless an
official source above states them. Excise/other levies: structure only in
this phase (program kind exists; country excise schedules unverified).

## Implementation (feat/multi-tax-programs)

- Migration 131: `tax_programs` table; `program_code` on tax rules and
  the tax register; existing data backfilled into DEFAULT (and WHT where
  withholding rules exist) losslessly.
- Migration 132: program `country_code`; `tax_program_code` persisted on
  sales/purchase documents.
- Invoice tax-system selector: the invoice tax field offers the tax
  system (database tax programs, defaulting to the company's default
  system) above the existing tax-code lookup; codes are filtered by the
  chosen system and document date; the chosen system persists with the
  invoice, reloads exactly, and posting refuses a line code from another
  system. Switching system re-taxes header and lines with the new
  system's default code.
- Country packs: Tax Programs window adds a country pack as its own
  program (home country targets DEFAULT) with review-required starter
  rules; Tax Configuration assigns each rule its program, and a country
  program's rules carry that country even when the company's home tax
  country differs.
- Posting/register/report: GL tax splits resolve per rule with the
  program's accounts as fallback; register rows stamp the rule's
  program (manual and chain paths; withholding stamps WHT); the tax
  report groups by program across all of the company's countries and
  reconciles to the same register rows.

### Evidence (2026-12-01, .NET 8 SDK, SQLite)

- Build: `dotnet build ShouTech.ERP.csproj -p:EnableWindowsTargeting=true -m:1` — 0 errors, 0 warnings.
- Migrator: fresh apply through 132, second run all SKIP (idempotent); bundle verify SQLite 124 / PostgreSQL 127.
- Audits exit 0: audit_schedules, audit_window_context, schema_audit, verify_english_source, verify_screenfit.
- Errors parity: 636 keys in each of En/Ar/Fr/Tr; no new Lang gaps vs base.
- TaxProgHarness 22/22: per-program code filtering, purchase VAT+withholding GL/register splits, JO-system sales invoice (GL 2206, register JO, persisted/reloaded), cross-system code refused writing nothing, JO reversal exact, per-program report reconciliation.
- Regressions: W1Harness 36/36, BinHarness 22/22, P2pHarness 50/50, NumHarness 27/27, InfoHarness 35/35, FmtHarness 50/50, ToolsHarness 30/30 (1 Linux DPAPI skip), PerfHarness done.
- Owed: Windows visual check (Tax Programs window, invoice tax-system selector in Arabic RTL + English), Kern.Tests on Windows, live PostgreSQL run.
