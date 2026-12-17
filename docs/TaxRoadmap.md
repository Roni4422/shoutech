# Multi-Country Tax Engine — Product and Engineering Specification

## Product commitment

ShouTech ERP must support configurable tax compliance for companies operating in multiple jurisdictions. Tax support is a first-class accounting capability, not a single percentage field on an invoice. The engine must be extensible through versioned jurisdiction packs and configuration data; adding a country must not require changing invoice arithmetic or GL posting code.

Initial coverage targets:

- Gulf Cooperation Council: Saudi Arabia, Kuwait, United Arab Emirates, Qatar, Bahrain, Oman.
- Levant and Iraq: Jordan, Syria, Iraq, Lebanon, and Palestine where applicable.
- North Africa: Egypt first, with a country-pack structure for additional markets.
- Europe: EU VAT framework plus country-specific rates, registrations, invoice rules, and reporting; support non-EU European jurisdictions through separate packs.
- United States: federal, state, county, city, district and other applicable sales/use tax layers, sourcing rules, exemptions, nexus and filing periods.
- Other countries: generic jurisdiction-pack contract and reusable tax primitives.

Country coverage is a delivery target, not a claim that every jurisdiction is legally certified at the same time. Each production pack must be verified against current official legislation, tax authority specifications, effective dates and local professional review before it is marked compliant.

## Country-pack selection and explicit company opt-in

Selecting the company's country identifies and proposes the matching tax localization pack. It does not enable tax processing. Tax remains disabled until an authorized company user explicitly opts in and confirms the intended tax programs. This explicit consent is required even when the country pack is available; country selection, UI language, currency, or device location must never activate tax by itself. Pack selection is software configuration only and does not assert legal registration or liability for every tax type.

The activation workflow must:
1. Normalize and validate the selected country using ISO 3166-1 alpha-2 country codes; never infer jurisdiction from UI language, currency, or device location.
2. Resolve the matching country pack and compatible, versioned rule dataset for the company's accounting start date.
3. Present the selected country's pack as a proposed configuration; activate it only after explicit confirmation by an authorized user during company creation or later setup.
4. Persist the company tax profile, pack identity/version, applicable regime, supported tax types, tax-code templates, posting-profile templates, and filing-calendar defaults transactionally.
5. Keep legal registration status separate from software activation. Never invent a VAT/TIN number or mark the company registered merely because a country pack was activated.
6. Ask for jurisdiction-specific details required by the company's activity and registration status. Preserve a pending/unregistered state where legally permitted; block tax-sensitive posting when mandatory registration or determination inputs are missing.
7. Support multiple registrations and jurisdictions for one company where legally applicable, with an explicit primary establishment and effective dates.
8. If the country or legal establishment changes, explain the impact and require confirmation before changing an existing profile. Never rewrite posted documents, historical tax snapshots, or filed returns.
9. If a country pack is unavailable or its rules are not verified for the transaction date, show a clear warning and block unsupported tax posting. Never fall back to another country's rate or silently treat unsupported tax as zero.
10. Record the selected country, pack ID/version, activation timestamp, actor, and subsequent changes in the audit trail.

### Company setup experience

- Selecting a supported country proposes its matching tax pack, but tax remains disabled until the user explicitly opts in. The opt-in control is unchecked by default.
- Show the selected country and activated tax regime as an informational status in the company wizard.
- Collect registration number and other legally required details separately. An empty registration number must remain empty and must not imply registration.
- If the country pack requires additional jurisdictional setup, present the required setup tasks and keep tax-sensitive posting blocked until those tasks are complete.
- Provide an authorized, audited way to change the country, registrations, or tax configuration later. Disabling or changing a pack must not erase posted tax history, returns, or audit records.

### Explicit activation acceptance tests

- Selecting a supported country only proposes its matching pack; it does not enable tax.
- Tax remains disabled unless the user explicitly opts in; the opt-in control is unchecked by default.
- Opt-in is recorded with actor, timestamp, selected programs and company scope.
- Creating a company with no country selected does not invent a jurisdiction or tax rate.
- A selected country with no supported pack is rejected with a clear error rather than creating a company with an unrelated tax configuration.
- Activation is company-isolated and transaction-safe for both SQLite and PostgreSQL.
- A company without a tax registration number is not falsely marked registered.
- Unsupported or out-of-date rules never fall back to another country's rate or silently calculate zero tax.
- Changing the country or tax regime of an existing company requires confirmation and preserves historical posted tax snapshots and returns.
- The activation and every later configuration change are auditable.

## Required tax domain model

Implement a jurisdiction-neutral model with at least these concepts:

1. **Tax jurisdiction** — country, subdivision, locality, tax authority, jurisdiction code, effective period and parent jurisdiction.
2. **Tax registration** — company, jurisdiction, registration/VAT/TIN number, registration status, effective dates, filing frequency, tax scheme and evidence.
3. **Tax category and treatment** — standard, reduced, super-reduced, zero-rated, exempt, out-of-scope, non-taxable, reverse-charge, export, import, domestic acquisition, withholding and special schemes as applicable.
4. **Tax code** — stable code, localized description, jurisdiction, tax type, calculation method, recoverability, posting profile and effective-dated rate components.
5. **Tax rule** — product/service category, customer/supplier status, ship-from/ship-to/place-of-supply, transaction type, exemption evidence, registration and rule priority.
6. **Tax component** — percentage, fixed amount, quantity-based amount, tiered amount, compound/stacking behavior, inclusive/exclusive behavior, rounding precision and calculation order.
7. **Tax determination result** — selected rule, jurisdiction, tax code, component breakdown, taxable base, amount, currency, rounding, exemption/reverse-charge reason and rule-version IDs.
8. **Tax return and settlement** — period, boxes/lines, source transactions, adjustments, payments, credits, filing state and immutable submission evidence.
9. **E-invoice / authority submission** — provider/authority, schema version, document UUID, submission state, signed payload reference, response, QR/hash where required, retries and audit trail.

All effective periods must be date-based and non-overlapping where the jurisdiction rules require it. Store rates and calculation parameters as decimal values with explicit precision; never use floating-point arithmetic for money or tax.

## Calculation and posting requirements

- Determine tax from company registration, transaction date, supply type, item/service tax category, customer/supplier status, ship-from/ship-to and jurisdiction rules.
- Support multiple tax components on one line and on one document, including compound taxes and US layered taxes.
- Support tax-inclusive and tax-exclusive prices, discounts before/after tax as required by local law, freight/fees, deposits, credit notes, returns and cancellations.
- Support line-level and document-level rounding policies; preserve calculated component values and reconciliation deltas.
- Support recoverable and non-recoverable input tax, output tax, import tax, reverse-charge self-assessment, withholding tax and tax suspense/clearing accounts.
- Map each tax component to configurable GL accounts by company, jurisdiction, tax type, tax code and transaction direction.
- Preserve the exact tax determination snapshot on the posted document. Reopening or changing a tax master must not alter historical postings.
- Make posting idempotent and transactional. A retry must not duplicate tax ledger, GL, inventory or authority-submission records.
- Returns and reversals must mirror the original tax treatment and original tax-account mapping, with links to the source document.
- Tax must reconcile between document lines, tax summary, tax ledger, GL, return boxes and settlement.

## Country-pack scope

### Saudi Arabia
- VAT registration and tax groups, standard/zero-rated/exempt/out-of-scope treatments, domestic/export/import scenarios and reverse charge where applicable.
- Tax invoice and simplified tax invoice profiles, required seller/buyer data, sequential numbering constraints where applicable, credit/debit notes and QR requirements.
- ZATCA e-invoicing integration architecture with separately versioned clearance/reporting profiles, cryptographic/security requirements, device/onboarding credentials, signed payloads, QR/hash, UUIDs, offline/retry queue and complete authority responses.
- Support ZATCA schema/profile changes through versioned adapters; never hard-code a single schema into invoice posting.

### Jordan
- Sales tax and applicable special tax treatments, registration and exemption evidence, local invoice requirements, returns and settlement.
- E-invoicing / national platform integration as required by the applicable taxpayer and current official specifications.
- Keep sales-tax concepts distinct from VAT assumptions in the shared engine.

### Egypt
- VAT, schedule tax and other applicable tax components, exemptions, zero-rating, withholding and import scenarios as legally applicable.
- Tax invoice/receipt profiles, taxpayer identifiers, required document fields, credit/debit notes and electronic receipt/invoice integration with the Egyptian Tax Authority.
- Versioned authority API, signing, UUID, status lifecycle, retries and archived request/response evidence.

### GCC beyond Saudi Arabia
- Separate country packs for Kuwait, UAE, Bahrain, Oman and Qatar.
- Do not assume GCC countries share a single VAT implementation or that a common rate applies. Support each country's legislative activation, registration, exemptions, invoice and reporting requirements independently.
- Include UAE corporate-tax support as a separate direct-tax module, not as a VAT component. Add other direct taxes only as jurisdiction-specific modules.

### Syria, Iraq and Lebanon
- Configurable VAT/sales/turnover, customs, excise, withholding and other applicable tax types based on current local rules.
- Country-specific registration, tax invoice, exemptions, returns, currency and rounding rules.
- Local authority/e-invoice integrations only after official technical specifications and operational requirements are verified.

### European Union and Europe
- VAT registrations by member state, standard/reduced/super-reduced/zero/exempt/out-of-scope treatments as applicable.
- Place-of-supply and B2B/B2C rules, VAT ID validation integration, reverse charge, intra-community supplies/acquisitions, imports/exports, distance sales/OSS/IOSS where applicable.
- Country-specific invoice fields, numbering, correction documents, fiscalization/e-reporting/e-invoicing adapters and filing formats.
- Country-specific VAT return mapping; never treat the EU as one rate table or one invoice schema.

### United States
- Sales and use tax by state and local jurisdiction, including layered rates, product/service taxability, sourcing, destination/origin rules, nexus, thresholds, exemption/resale certificates and effective-dated boundaries.
- Tax holidays, special districts, marketplace facilitator treatment and shipping/handling rules where applicable.
- Support federal, state and local tax reporting as separate capabilities. Federal income/payroll taxes must be separate modules from transaction sales tax.
- Provide an adapter contract for trusted tax-rate/jurisdiction providers; offline calculation must use a dated, traceable local dataset.

### Other jurisdictions
- A documented country-pack SDK/contract with validation, deterministic calculation, effective-dated datasets, posting profiles, localization, return mapping and conformance tests.
- Country packs must be independently versioned and upgradeable without changing historical documents.

## Architecture and repository placement

- Keep tax calculation and determination in domain/application services with provider-neutral interfaces.
- Keep all table DDL and migrations under `dba`; runtime services must not create or alter tax tables.
- Use separate repository/data-access code for SQLite and PostgreSQL with identical behavior and migration parity.
- Keep authority integrations in isolated adapters with secret storage outside source control and outside ordinary tax master tables.
- Do not mix tax calculation with `InvoiceWin` UI code or the current monolithic `TaxSvc`. The UI selects/overrides only permitted tax treatments and displays a transparent breakdown.
- Add English resource keys as the default UI language. All labels, validation and errors must resolve through localization resources.
- Enforce company isolation, role permissions, audit logging, period locks and approval controls in services, not only in UI.
- No credentials, private keys, taxpayer secrets or authority tokens may be committed to Git.

## Delivery stages

1. **Tax foundation:** domain model, jurisdiction/registration master, effective-dated tax codes, tax determination API, deterministic calculator and migration parity.
2. **Accounting integration:** line/document tax breakdown, input/output/recoverable/non-recoverable accounts, posting snapshots, returns/reversals and GL reconciliation.
3. **GCC/Saudi pack:** Saudi VAT and ZATCA adapter foundation, then separate UAE, Bahrain, Oman, Kuwait and Qatar packs according to verified legal applicability.
4. **Jordan and Egypt packs:** tax categories, invoice profiles, returns and official e-invoicing integrations.
5. **Syria, Iraq and Lebanon packs:** country-specific tax types and document/return workflows after rule verification.
6. **EU packs:** shared VAT primitives plus country-level rules and reporting/e-invoice adapters.
7. **US pack:** jurisdiction sourcing, layered sales/use tax, nexus, exemptions and taxability datasets.
8. **Additional countries:** country-pack SDK and staged rollout with local validation.

Each stage is independently tested and releasable; a country pack is not marked complete merely because a default rate is populated.

## Mandatory acceptance tests

- Rate/rule effective-date boundaries, retroactive corrections and historical snapshot immutability.
- Standard, reduced, zero, exempt, out-of-scope, reverse-charge, withholding and non-recoverable tax scenarios.
- Inclusive/exclusive prices, multiple components, compound taxes, discounts, freight, deposits, partial returns and credit/debit notes.
- Multi-currency calculations, exchange-rate snapshots, decimal precision and jurisdiction-specific rounding.
- US multi-layer jurisdiction calculations and exemption/nexus/sourcing cases.
- EU domestic, cross-border B2B/B2C, reverse-charge and import/export scenarios.
- Saudi and Egypt e-invoice lifecycle tests using official schemas and sandbox responses where available.
- Tax-to-GL, tax-to-party-ledger, tax-return-box and settlement reconciliation.
- Duplicate-post prevention, concurrency, rollback, retry, cancellation and reversal.
- Company isolation, permissions, audit trail, period lock and secrets handling.
- Identical functional results on SQLite and PostgreSQL.
- Regression tests proving that changing a tax rate never changes an already-posted document.

## Compliance governance

For every jurisdiction pack, retain a source register containing official legislation, tax authority guidance, technical schema versions, effective dates, retrieval/review dates and the reviewer/approval state. Revalidate before each release and after legal or authority updates. Clearly distinguish implemented, tested, authority-certified (where applicable) and legally reviewed status. Never advertise legal compliance or certification without evidence.
