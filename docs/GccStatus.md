# GCC Compliance Implementation Status

Baseline: 2026-12-17  
Working branch: `v3`

## Implemented in this increment

- Added a six-country GCC catalog whose entries are now composed from six separate national source files under `app/SvcApp/Gcc/`.
- Kept national legal data isolated: only record construction and catalog lookup are shared. No GCC-wide law or default tax treatment is introduced.
- Exposed the GCC catalog through the existing `TaxCountryPackCatalog`; this extends the existing tax-country registry instead of introducing a second tax engine.
- Recorded the local currency, tax authority, labour authority, social-insurance authority, customs authority, known tax-regime families, e-invoicing track, financial-filing track and official starting sources for each country.
- Kept tax activation disabled by default. The catalog does not activate a company tax program or infer that a company is legally liable.
- Kept Kuwait Qayd/XBRL and CMA IFSAH distinct from tax e-invoicing.
- Gated Qatar VAT and unverified Qatar e-invoicing behind `NeedsOfficialSpecification`; draft proposals do not activate a production workflow.
- Added focused tests for the six country records, currency metadata, Kuwait VAT exclusion, Qatar legal/specification gates, and Qayd/e-invoicing separation.

## Current limitation

This increment is a country capability registry only. It is not a tax calculator, statutory payroll engine, customs engine, government connector, XBRL exporter, or certification. It is not yet persisted as company-specific legal-entity facts and does not yet drive a compliance setup screen.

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

The source and test files were inspected after the final catalog integration commit. A local build/test run was not available in this execution environment, and GitHub Actions did not report a workflow run for the generated commit. Therefore the new tests are added but are **not yet verified as passing**. Do not treat this increment as release-approved until Windows CI and database migration checks pass.
