# Kuwait Tax and XBRL Filing Specification

**Scope:** ShouTech ERP v3  
**Research baseline:** 2026-12-17  
**Status:** Requirements and architecture established; no Qayd certification or direct submission integration is claimed.

## 1. Separate Kuwait filing tracks

Kuwait has two distinct XBRL filing tracks. They must not be merged into one portal profile:

| Track | Authority | Scope | Status |
|---|---|---|---|
| Qayd | Ministry of Commerce and Industry (MOCI) | Company financial statements for legal entities | Enablement phase optional during 2026; MOCI announcement reported mandatory XBRL filing from 2027-01-01 |
| IFSAH 2 | Capital Markets Authority (CMA) | Listed companies, CMA-licensed persons, collective investment schemes and other CMA-regulated filers | Mandatory phase began 2025-01-05 for entities within CMA scope |

A CMA-regulated entity may have IFSAH obligations as well as company-law/MOCI obligations. Company profile and regulator scope determine which filing calendars apply.

Sources:
- MOCI Qayd announcement reported 2026-04-15: https://www.aljarida.com/article/129018
- Kuwait Times report: https://kuwaittimes.com/article/42392/kuwait/other-news/kuwait-launches-first-phase-of-qayd-digital-financial-filing-system/
- CMA mandatory IFSAH 2 announcement: https://www.cma.gov.kw/en/web/cma/cma-board-releases/resolutions-and-regulations/-/cmaboardreleases/detail/1611277
- CMA Circular 06/2024: https://cma.gov.kw/web/cma/cma-board-releases/resolutions-and-regulations/-/cmaboardreleases/detail/1528824

**Legal verification gate:** Before production release, obtain and archive the latest official MOCI circular, Qayd filer guide, taxonomy package, filing package specification and validation rules. The 2027 date is based on the Ministry announcement reported by established local media; do not hard-code it without an effective-dated compliance rule and renewed official verification.

## 2. Kuwait tax applicability model

The Kuwait country pack must not be represented as a general VAT pack. The current catalog correctly treats Kuwait as requiring local configuration rather than seeding a universal indirect-tax rate. Obligations depend on legal form, ownership, listing status, activity, contracts/permanent establishment, group membership and current law.

Support these separate regimes:

1. **Kuwaiti income tax — Decree No. 3/1955, as amended:** official law and amendment provide for tax on covered incorporated bodies carrying on business in Kuwait, with a 15% rate on net taxable income. Applicability and exemptions must be determined for the specific entity and facts; do not apply this rate to every Kuwait-incorporated company.
2. **National Labour Support — Law No. 19/2000:** Article 12 provides a 2.5% charge on annual net profit of Kuwaiti companies listed on the Kuwait Stock Exchange. This is distinct from VAT and ordinary corporate income tax.
3. **Zakat / contribution — Law No. 46/2006:** Article 1 provides an annual 1% charge on net profits of Kuwaiti public and closed shareholding companies, subject to the law and executive rules.
4. **Designated area income tax — Law No. 23/1961:** maintain as a separate conditional regime for activities/entities within its legal scope.
5. **DMTT — Decree-Law No. 157/2024:** applies to qualifying multinational enterprise groups meeting the EUR 750 million consolidated global revenue threshold in at least two of the preceding four fiscal years, subject to OECD Pillar Two rules and exceptions. It applies to fiscal years beginning on or after 2025-01-01 and targets a 15% minimum effective tax. It is not a flat 15% tax on every local company's accounting profit. The Ministry states that DMTT replaces the listed existing taxes for qualifying MNE groups; other businesses remain subject to applicable existing taxes.

Official source register:
- MOF DMTT overview: https://www.mof.gov.kw/MOFServices/DMTTIntroduction.aspx
- MOF DMTT FAQs: https://www.mof.gov.kw/MOFServices/DMTTFAQs.aspx
- DMTT law and executive regulation: https://www.mof.gov.kw/MOFServices/DMTTLegislation.aspx
- Income Tax Decree 3/1955 and amendment: https://www.mof.gov.kw/MOFDesicions/mofDesicionsDetails.aspx
- Law 19/2000 and Law 46/2006: https://www.mof.gov.kw/MOFDesicions/mofDesicions1.aspx
- MOF notice listing tax laws requiring registration and declarations: https://www.mof.gov.kw/otherPDF/MOFNotice2026_31.pdf

### Company applicability facts

Store effective-dated, auditable facts:
- Legal form and jurisdiction of incorporation.
- Shareholding type (public/closed/private), ownership facts where relevant.
- Kuwait Stock Exchange listing status and dates.
- Branch/permanent-establishment/agent/contractor status and relevant contract facts.
- Designated-area activity/contract facts.
- MNE group membership, consolidated revenue for each of the previous four fiscal years, group reporting currency and constituent-entity status.
- Tax registrations, tax card numbers, filing status, approved auditor and effective dates.
- Legal determination, reviewer, evidence, effective period and next review date.

Do not infer legal applicability solely from nationality, company name, country code or an unsupported revenue figure. Unresolved applicability remains **Needs review** and must not silently calculate or post a liability.

### Activation and accounting controls

- Country selection only proposes the Kuwait localization pack. Tax remains disabled until an authorized user explicitly opts in.
- Software activation is separate from legal applicability. Each tax regime requires a documented applicability determination.
- Each regime has its own calculation/workpaper, return, filing calendar, GL accounts and settlement reconciliation.
- DMTT requires a dedicated OECD Pillar Two computation model; do not use the generic VAT calculator.
- Rates, thresholds, exclusions, deadlines, penalties and forms are versioned/effective-dated data sourced from official legislation, not hard-coded UI logic.
- Preserve source facts, calculation workpapers, rule version, journal links, amendments and submitted-return evidence.
- Calculating a return must not automatically post an accrual. Require review/approval and a balanced, traceable journal workflow.
- Where a regime is not applicable, store the basis and review date rather than inventing a zero-rate tax code.

## 3. Financial statements before XBRL

XBRL is a reporting format, not an accounting ledger and not a substitute for audited statements. Generate statements from the general ledger and approved reporting snapshot.

Required statement set, subject to framework and entity type:
- Statement of financial position.
- Statement of profit or loss and other comprehensive income, as applicable.
- Statement of changes in equity.
- Statement of cash flows.
- Notes and disclosures.
- Comparative prior-period figures.
- Accounting policies and entity/reporting metadata.
- Independent auditor's report and required attachments.

Pre-export validation:
- Trial balance balances and periods are closed or explicitly approved.
- AR, AP, inventory, fixed assets, payroll, tax, cash and bank subledgers reconcile to control accounts.
- Intercompany balances and eliminations are addressed where consolidation applies.
- Opening balances, comparatives and retained earnings roll forward.
- Cash flow reconciles opening cash + net change = closing cash.
- Statement totals, note totals and cross-statement references reconcile.
- Unmapped accounts, suspense balances and missing disclosures are surfaced.
- Auditor adjustments are separately identified, approved and traceable; source ledger entries are not overwritten.
- Export is tied to a frozen reporting snapshot, taxonomy version and mapping version.

## 4. XBRL architecture

Implement XBRL as a separate reporting subsystem, not tax calculation code or a hard-coded report-window export.

### Versioned taxonomy package

An immutable, versioned package must include:
- Taxonomy identifier, version, publication/effective dates and authority.
- Entry-point schemas and imported schemas.
- Presentation, calculation, definition, label and reference linkbases.
- Currency/unit rules, dimensions, allowed axes/members and period rules.
- Entity-specific extension policy and anchoring rules, if permitted.
- Validation rules, formula linkbases and package dependencies.
- Cryptographic hashes and source/retrieval provenance.

**Do not assume the generic IFRS taxonomy is accepted by Qayd.** Public information located for this research does not establish an official MOCI Qayd taxonomy/version, exact upload package format, validation rules or public filing API. A commercial XBRL generator also explicitly disclaims verified Qayd taxonomy conformance. Therefore:
- Never label output "Qayd-compliant" using an unverified taxonomy.
- Never claim MOCI approval, certification or direct Qayd integration without evidence.
- Keep a standards-based XBRL engine and mapping framework ready, but gate Qayd-specific export on the official taxonomy and conformance tests.
- If a provisional IFRS taxonomy export is offered for auditor review, label it as draft/general IFRS taxonomy output, not a Qayd submission file.

### Account and report mapping

Extend the existing financial statement line and account-map foundation with taxonomy mapping metadata. Map report lines and disclosure facts, not only individual GL accounts.

Support:
- One or more GL accounts to a taxonomy concept.
- Sign/normal-balance transformation.
- Required dimensions (current/non-current, related party, segment, etc.).
- Units and decimals/precision.
- Instant versus duration contexts.
- Current and comparative periods.
- Explicit nil/zero/omitted treatment.
- Notes/disclosures from approved subledgers or controlled manual facts.
- Company-specific extension concepts only where taxonomy rules permit.

Every mapping has owner, approval state, effective dates, source/reference and validation tests. Unmapped facts block final export or require an authorized documented exception.

### Instance generation and validation

1. Select an approved immutable financial statement snapshot.
2. Resolve the exact taxonomy package and entry point required by the receiving authority.
3. Build entity identifier, reporting period contexts, dimensions, units and facts.
4. Apply decimals/precision and preserve nil semantics.
5. Validate schemas, taxonomy references, contexts, units, dimensions, calculation relationships and authority-specific business rules.
6. Reconcile cross-statement/disclosure facts to the source snapshot.
7. Produce human-readable and machine-readable validation reports.
8. Package output exactly as the authority requires, only after its official specification is verified.
9. Hash and archive output bytes, source snapshot ID, mapping version, taxonomy package, validation report, approvals and generation timestamp.

Local validation is not proof of portal acceptance. Acceptance is a separate state backed by a portal receipt/reference.

## 5. Submission workflow and security

Filing lifecycle:
Draft -> Prepared -> Validated -> Approved -> Exported -> Submitted -> Accepted / Rejected -> Amended / Resubmitted.

- Until an official MOCI API is published and authorized, Qayd filing is assisted/manual: prepare the verified package, show the portal destination/checklist, and record submission reference, date, filer and receipt.
- Do not automate login, scrape the portal, store Hawiyti credentials or bypass MFA.
- Export must never mark a report Submitted or Accepted.
- Preserve rejected artifacts and reasons. Corrections create a new revision; never overwrite prior submissions.
- Enforce preparer, reviewer, approver and filer roles, with dual control where required.
- Encrypt taxpayer identifiers and sensitive attachments at rest; restrict by company and role.
- Keep immutable audit records of mappings, overrides, approvals, exports, upload references, rejections and resubmissions.
- Archive receipts and signed/audited statements securely.

## 6. Compliance calendar

Use rules-driven, effective-dated calendar data:
- Tax regime, filing type, period, due-date rule, extension rule, payment due date, attachments and authority.
- Rule source, effective dates, verification date and next review.
- Reminders, escalation and responsible role.
- Filing/payment evidence, acknowledgement, outstanding balance and dispute state.

DMTT, income tax, Zakat, National Labour Support and financial-statement deadlines must be independent. Do not assume a shared due date or portal.

## 7. Verified repository observations and gaps

Repository inspection on branch v3:
- TaxCountryPackCatalog lists Kuwait as LocalConfigurationRequired; no automatic indirect-tax starter rate is seeded. This is the correct safe baseline.
- TaxSvc has company tax opt-in, effective-dated tax rules, tax programs, account mappings and document tax snapshots. This is a general tax foundation, not a completed Kuwait direct-tax compliance module.
- Migration 163 provides financial statement line catalogs and account mapping foundations for SFP, profit/loss, cash flow and changes in equity.
- No Qayd-specific taxonomy package, XBRL instance exporter, MOCI validation suite, Qayd submission connector or filing receipt workflow was found in the inspected v3 tree.
- Existing statement mappings do not prove complete IFRS statements, notes, disclosures or audited outputs.

These are code-inspection observations, not test results. Full build, migration parity and end-to-end testing remain required.

## 8. Acceptance gates

### Kuwait tax
- Verify income tax, NLST, Zakat, designated-area tax and DMTT applicability using official rules and documented company facts.
- Test non-applicable entities; ensure no tax is created.
- Test qualifying/non-qualifying MNE thresholds over rolling four-year windows and effective-date boundaries.
- Test DMTT separately from ordinary income tax and verify replacement/interactions.
- Reconcile workpapers, approved accruals, GL, returns, payments and amended returns.
- Test filing deadlines, extensions, amendments and record retention from current regulations.
- Test SQLite/PostgreSQL, company isolation, permissions, idempotency and reversals.

### XBRL and filing
- Taxonomy package integrity/hash and version selection.
- Mapping completeness and unmapped-account blocking.
- Contexts, units, dimensions, periods, comparatives and decimals.
- Schema, calculation, formula and authority-specific validation.
- Cross-statement arithmetic and ledger reconciliation.
- Reproducible export from frozen reporting snapshot.
- Rejection/amendment/resubmission without overwriting evidence.
- Manual portal filing evidence and correct state transitions.
- Separate Qayd and IFSAH profiles, taxonomies, calendars and attachment requirements.
- No false accepted, certified or integrated status.

## 9. Delivery order

1. Resolve tax roadmap conflicts and retain explicit opt-in.
2. Build Kuwait entity applicability/profile data and official-source rule registry.
3. Implement Kuwait regimes as separate workpapers/returns with approval and GL settlement.
4. Complete GL-based financial statements, reconciliation, notes and comparatives.
5. Implement taxonomy package loader, mappings, validation and standards-based XBRL instance generation.
6. Integrate official Qayd taxonomy/package only after MOCI publishes or supplies it.
7. Implement assisted Qayd filing evidence/archive; direct API only if an official authorized API exists.
8. Add IFSAH 2 profile separately for CMA-regulated entities using CMA manuals/taxonomy and filing rules.

Do not mark Kuwait tax compliance or Qayd/IFSAH filing complete until all applicable gates pass and current authority requirements are verified.
