# GCC Compliance Implementation Status

Baseline: 2026-12-17  
Working branch: `v3`

## Implemented in this increment

- Added a six-country GCC catalog whose entries are now composed from six separate national source files under `app/SvcApp/Gcc/`.
- Kept national legal data isolated: only record construction and catalog lookup are shared. No GCC-wide law or default tax treatment is introduced.
- Exposed the GCC catalog through the existing `TaxCountryPackCatalog`; this extends the existing tax-country registry instead of introducing a second tax engine.
- Added a typed legal-instrument register to each national pack, including instrument ID, title, type, issuing authority, official source, publication/effective dates, source-verification state and legal-scope note.
- Added separate legal dossiers under `docs/regulatory/gcc/` for Saudi Arabia, UAE, Kuwait, Qatar, Bahrain and Oman.
- Recorded 40 country-scoped law, regulation, official-guidance and filing-specification entries. Each instrument ID is namespaced to its own country pack.
- Included recently relevant changes in the source register: Saudi Zakat Executive Regulation 1007/1445H; UAE VAT Cabinet Decision 149/2026 and e-invoicing amendment register; Kuwait DMTT Decree-Law 157/2024 and Ministerial Decision 55/2025; Qatar Council of Ministers Decision 2/2026; Bahrain DMTT Decree-Law 11/2024; Oman Royal Decree 101/2026 amending the top-up tax law.
- Kept tax activation disabled by default. The catalog does not activate a company tax program or infer that a company is legally liable.
- Kept Kuwait Qayd/XBRL and CMA IFSAH distinct from tax e-invoicing.
- Gated Qatar VAT and unverified Qatar e-invoicing behind `NeedsOfficialSpecification`; draft proposals do not activate a production workflow.
- Added tests for six country records, legal-instrument ownership, instrument ID isolation, country-specific amendment entries, Kuwait VAT exclusion, Qatar VAT/e-invoicing gates and Qayd/e-invoicing separation.

## Current limitation

This increment adds country-scoped legal metadata and working dossiers, but it is not a legal rules engine or a tax calculator. It is not a statutory payroll engine, customs engine, government connector, XBRL exporter, or certification. The legal instrument register is currently source code metadata, not yet persisted as company-specific law snapshots or effective-dated company registrations. The documents identify official source starting points and explicitly flag matters that still require consolidated primary-text verification.

All six country packs remain in development. No country should be advertised as GCC-compliant based on this registry.

## Next implementation increments

1. Add company-scoped, effective-dated legal-entity facts and regulator registrations with reviewer/evidence/audit history.
2. Add an official-source register with instrument identifiers, publication/effective/repeal dates, verification owner and review schedule.
3. Add a country/regime applicability decision workflow. Unresolved cases must remain `NeedsReview` and must block unsupported tax calculations and filings.
4. Add separate country modules for direct taxes, VAT, excise, withholding and DMTT/Pillar Two; do not collapse them into a single percentage.
5. Add the authority adapter framework and country-specific e-invoicing and financial-filing profiles.
6. Add statutory payroll, social insurance, labour, customs, privacy and data-residency workflows in declared product scope.
7. Integrate the setup and review screens with the existing main-window company, database, language, direction and theme context.
8. Add SQLite/PostgreSQL forward-only migrations, permissions, audit events, persistence tests, upgrade tests and country acceptance fixtures.
9. Benchmark workflows and user experience against Microsoft Dynamics 365, Business Central, Excel/Power BI security and reporting patterns, Al-Ameen ERP v10, Phenix ERP v10, ERPNext and Odoo.
10. Mark a country/module supported only after official-source review, independently verified calculations, authority conformance where available, security/performance checks and end-to-end regression tests.

## Verification

The source, six country modules, six country dossiers and test source were inspected after the legal-register changes. GitHub Actions was triggered for the current branch head, but the Windows CI and Repository Engineering Index runs were still pending at the last check. A local build/test run was not available in this execution environment. Therefore the added tests are **not yet verified as passing**. Do not treat any country as release-approved until Windows CI, SQLite/PostgreSQL migration tests, official primary-text review and country-specific end-to-end acceptance tests pass.
