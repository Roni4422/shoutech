# GCC-Wide Regulatory Compliance Architecture

**Project:** ShouTech ERP v3  
**Scope:** Saudi Arabia, United Arab Emirates, Kuwait, Qatar, Bahrain and Oman  
**Baseline date:** 2026-12-17  
**Status:** Architecture and regulatory work plan. This document is not a legal opinion or a claim of country certification.

## 1. Product objective

ShouTech must support companies operating in any GCC member state through country-specific regulatory packs. A single codebase and shared accounting engine are acceptable; a single undifferentiated tax configuration is not.

Compliance means the software:
- identifies rules applicable to the legal entity, activity, tax registration, transaction, reporting period and regulator;
- applies the correct effective-dated rule and preserves the rule version used;
- produces calculations, ledgers, returns, financial reports, electronic documents and audit evidence required by that jurisdiction;
- prevents unsupported or non-applicable taxes and filings from being enabled by default;
- maintains evidence of validation, approval, submission, acceptance, rejection and amendment;
- updates safely when laws, tax rates, technical schemas or filing deadlines change.

Do not claim complete legal compliance merely because a country appears in a dropdown or a tax rate exists.

## 2. Six-country regulatory packs

Each country has its own legal implementation boundary and must be versioned and released independently. The country-specific source files are `app/SvcApp/Gcc/SaudiArabiaPack.cs`, `UnitedArabEmiratesPack.cs`, `KuwaitPack.cs`, `QatarPack.cs`, `BahrainPack.cs` and `OmanPack.cs`. Each country's future tax, payroll, labour, customs, e-invoicing and filing rules must remain in that country's module and tests. A common factory may construct data records and shared infrastructure may provide storage, audit, permissions, calculations primitives and transport; neither may contain a shared GCC legal rule or silently inherit another country's law. Every pack requires its own named owner, official-source register, legal applicability rules, effective dates, test fixtures, technical schemas and release approval.

**Non-negotiable separation rule:** no GCC-wide default tax rate, no common legal interpretation, no shared filing schema, no assumed equivalence between national regimes. A rule may be reused only after the same legal basis is independently verified in each country and each country's module records its own source and effective date.

| Country | Key authorities / portals to cover | Initial regulatory domains |
|---|---|---|
| Saudi Arabia | ZATCA, Ministry of Commerce, HRSD, GOSI, Qiwa, Mudad, Customs/FASAH, capital-market and sector regulators | VAT, zakat, income tax, withholding tax, excise, real-estate transaction tax, FATOORA e-invoicing, customs, payroll/social insurance, commercial records and financial reporting |
| UAE | Federal Tax Authority, Ministry of Finance, Ministry of Economy, emirate/free-zone authorities, MOHRE, GPSSA, customs and sector regulators | VAT, corporate tax, qualifying free-zone rules, excise, DMTT/Pillar Two where applicable, e-invoicing via accredited service providers, customs, payroll/WPS, end-of-service benefits, UBO and financial reporting |
| Kuwait | Ministry of Finance, MOCI/Qayd, CMA/IFSAH, Public Authority for Manpower, PIFSS, Customs and sector regulators | Foreign corporate income tax, DMTT for in-scope MNE groups, NLST, zakat, designated-area tax, Qayd/XBRL financial filing, CMA IFSAH where applicable, payroll/social insurance, customs and commercial filings |
| Qatar | General Tax Authority/Dhareeba, MOCI, QFMA/QSE where applicable, Ministry of Labour, GRSIA, Customs and sector regulators | Income tax, withholding tax, excise, Pillar Two/global minimum tax where applicable, VAT only if and when enacted, e-invoicing only according to enacted rules and published specifications, payroll/social insurance, customs and financial reporting |
| Bahrain | National Bureau for Revenue, Ministry of Industry and Commerce, LMRA, SIO, Customs and sector regulators | VAT, excise, corporate tax/DMTT for in-scope MNE groups, e-invoicing when mandated, payroll/WPS and social insurance, customs, commercial and financial reporting |
| Oman | Oman Tax Authority/Fawtara, MOCIIP, Ministry of Labour, Social Protection Fund, Customs and sector regulators | VAT, income tax, withholding tax, excise, DMTT/Pillar Two where applicable, Fawtara e-invoicing, customs, payroll/social protection, commercial and financial reporting |

This matrix is a coverage inventory, not a statement that every regime applies to every entity or that every portal is an available API.

## 3. Tax and legal applicability engine

### 3.1 Explicit company opt-in

- Tax activation is explicit per company and defaults to No.
- Selecting a country only proposes the country pack; it never enables tax automatically.
- Disabling tax prevents new calculations, postings, tax reports and e-invoice tax operations as required by the existing company policy, but never deletes historical tax records or previously submitted returns.
- Activation/deactivation, legal determinations, rate changes, registrations and overrides are audited after commit.
- Tax activation is not proof that a company is legally registered or liable.

### 3.2 Company profile and nexus facts

Maintain an effective-dated compliance profile per legal entity:
- country of incorporation, legal form, branches and permanent establishments;
- ownership, residency, public/private/listed status, free-zone status and group membership;
- licensed activities, industry, regulated activity and relevant contract facts;
- VAT/tax registration numbers, tax group memberships and registration effective dates;
- annual turnover and threshold calculations using legally defined revenue bases and periods;
- cross-border transactions, imports, exports, place-of-supply facts and customer/supplier status;
- employee locations, employment type, payroll/social-insurance registrations;
- regulator, reporting framework, financial year, filing calendar and approved auditor;
- applicability decision, legal basis, evidence, reviewer, approval, effective date and next review.

When applicability cannot be established, state must be NeedsReview; do not silently calculate or post.

### 3.3 Independent tax modules

Do not collapse these into one generic percentage field:
- VAT / input tax / output tax / reverse charge / imports / exports / intra-GCC supplies / VAT groups;
- excise by product and tax point;
- corporate/income tax and deductible/non-deductible adjustments;
- zakat and country-specific contributions;
- withholding tax by payment type, recipient residency, treaty and documentation;
- real-estate transaction taxes and other transaction levies;
- DMTT and OECD Pillar Two computation, including group-wide data, safe harbours and top-up allocation;
- tax groups, branches, permanent establishments, tax losses and amendments.

Every rule is effective-dated, jurisdiction-scoped, source-linked and tested. Preserve historical transaction snapshots; changing a current rate must not recalculate a posted historical document.

## 4. Electronic invoicing and authority connectivity

Use a pluggable e-document gateway with country-specific adapters. A common invoice model may be shared, but each authority adapter owns its schemas, signatures, identifiers, clearance/reporting protocol, QR rules, response codes, retry rules and correction lifecycle.

### Initial known tracks (baseline 2026-12-17)

- **Saudi Arabia:** FATOORA phase 1 generation and phase 2 integration in notified waves. Wave 25 notice identifies 1 February 2027 as the integration date for the notified group. Do not assume all taxpayers share the same wave date.
- **UAE:** e-invoicing pilot/voluntary phase began 1 July 2026; mandatory onboarding is phased by revenue and entity type. Businesses at/above AED 50m have a 1 January 2027 implementation date; smaller in-scope businesses have a 1 July 2027 date under currently published rules. Verify the latest amendment and ASP requirements before each deployment.
- **Oman:** Fawtara uses a five-corner operating model. OTA FAQ identifies 1 April 2027 for entities exceeding OMR 5m annual supplies on the stated measurement rules, and 1 October 2027 for others under current published guidance. Verify final decision and phase-specific scope.
- **Bahrain:** VAT is active. No final mandatory e-invoicing implementation date is recorded in this baseline; monitor NBR publications and do not invent one.
- **Qatar:** do not activate a mandatory e-invoice workflow from draft legislation or media reports. Wait for enacted legislation, official technical specification, onboarding and effective dates.
- **Kuwait:** do not confuse Qayd/XBRL financial-statement filing with electronic tax invoicing. No VAT or mandatory e-invoicing rule is assumed in this baseline; verify current official announcements continuously.

Official reference starting points:
- ZATCA FATOORA: https://zatca.gov.sa/en/E-Invoicing/Pages/default.aspx
- ZATCA Wave 25 notice: https://zatca.gov.sa/en/MediaCenter/News/Pages/Wave25-E-invoicing.aspx
- UAE Ministry of Finance eInvoicing: https://mof.gov.ae/en/about-us/initiatives/einvoicing/
- UAE FTA eInvoicing: https://tax.gov.ae/en/taxes/Vat/uae.einvoicing.aspx
- Oman Tax Authority Fawtara: https://tms.taxoman.gov.om/portal/e-invoicing
- Oman Fawtara FAQs: https://tms.taxoman.gov.om/portal/fawtara-faqs
- Qatar GTA laws: https://www.gta.gov.qa/en/laws
- Kuwait MOCI/Qayd requirements: obtain current official filer guide, taxonomy and package specification from MOCI before claiming conformance.
- Bahrain NBR: https://www.nbr.gov.bh/

### Adapter contract

Each authority adapter must provide:
- schema and taxonomy version, supported document types and legal effective date;
- invoice serialization and canonicalization;
- signing/certificate lifecycle where required;
- validation before transmission;
- submit/clear/report operation and authority response parsing;
- idempotency key, retry/backoff and duplicate prevention;
- correction, credit/debit note, cancellation and rejection handling;
- immutable request/response archive and authority receipt;
- health monitoring, credential rotation and incident recovery.

A PDF or ordinary XML file is not automatically a legally compliant e-invoice. An exported document is not a submitted document; a successful HTTP response is not necessarily legal acceptance.

## 5. Accounting, financial reporting and audit

The shared accounting core must support country-specific statutory books and group reporting:
- local statutory chart/report mappings plus group chart consolidation;
- IFRS reporting and country-specific presentation/disclosure overlays where required;
- local and group currencies, functional currency, exchange rates and revaluation;
- separate and consolidated financial statements, eliminations and non-controlling interests;
- tax-to-accounting reconciliations and deferred tax where applicable;
- local filing formats including Qayd/XBRL and CMA IFSAH where applicable;
- audit adjustments, lead schedules, evidence attachments and signed approval;
- financial period locks, restatements, comparatives and immutable filing snapshots.

XBRL taxonomy packages must be authority-specific and versioned. Do not use a generic IFRS taxonomy and label it as a country's official filing taxonomy without verification.

## 6. Payroll, HR and employment compliance

Each country pack must independently model:
- employment contracts, probation, leave and working time rules;
- payroll components, deductions, overtime, allowances and end-of-service benefits;
- wage protection/payment files and submission acknowledgements where applicable;
- social insurance/pension registration, contributions, ceilings and employee categories;
- localization/nationalization obligations where applicable;
- termination, final settlement and statutory certificates;
- country-specific employee data privacy and retention.

Payroll rules must be effective-dated and tested at employee-level boundaries. Never assume one GCC country's labor rules apply in another.

## 7. Customs, inventory and cross-border trade

Support:
- HS tariff classification, customs duties and excise product classifications;
- country-of-origin and preferential origin evidence;
- import/export declarations, customs broker references and clearance statuses;
- landed cost allocation and customs valuation;
- GCC cross-border VAT treatment, reverse charge and intra-GCC reporting according to current local implementation;
- product restrictions, permits and regulated-goods controls;
- links from customs declarations to purchase, inventory, costing and tax records.

Do not assume GCC customs union or VAT framework means identical national procedures or identical tax treatment.

## 8. Data protection, security and evidence

Country packs must identify applicable privacy, data residency, retention, cybersecurity and sector-specific obligations. The platform must provide:
- tenant/company isolation and least-privilege access;
- encryption in transit and at rest, managed secrets and credential rotation;
- immutable audit events with actor, timestamp, reason, before/after and correlation ID;
- signed/hash-anchored filing artifacts and reproducible calculation snapshots;
- configurable retention/legal hold and controlled deletion workflows;
- secure export, access logs, backup/restore and disaster recovery;
- no storage of government portal passwords or MFA secrets where delegated/authorized integrations are available.

Data residency and cross-border transfer rules must be evaluated per country and customer contract before selecting hosting locations.

## 9. Legal source governance and regulatory update process

Every rule or technical requirement must carry:
- jurisdiction, regulator, instrument number, title and official URL;
- source type (law, executive regulation, official circular, technical manual, official FAQ);
- publication, effective and repeal dates;
- applicability conditions and affected modules;
- reviewer, review date and next review date;
- rule/taxonomy/schema version and migration compatibility;
- tests proving the implementation.

Source precedence: enacted legislation and official gazette; official regulator decisions/circulars; official technical guides/FAQs; then reputable professional analysis as secondary interpretation. Secondary sources may flag a change but must not alone activate a legal rule where primary text is available.

Regulatory changes go through controlled review: detect -> verify primary source -> legal/accounting interpretation -> effective-date impact analysis -> implementation -> regression tests -> approval -> release -> customer notification. Never silently change tax calculations in an existing company.

## 10. Release gates for each country

A country pack cannot be marked Supported until:
1. Current legislation and official technical rules are reviewed and source-registered.
2. Applicability logic covers legal forms, exemptions, registrations, thresholds and special cases.
3. Calculations are reconciled to independently verified examples.
4. Accounting entries, reversals, payments and returns are traceable and balanced.
5. E-document adapter passes official sandbox/conformance tests where such a program exists.
6. Financial and statutory reports reconcile and meet the required format.
7. Payroll/social insurance/customs modules in the declared product scope pass their own country tests.
8. Arabic/English localization, RTL/LTR, currency, dates and timezone are correct.
9. SQLite and PostgreSQL migrations, company isolation, permissions and recovery tests pass.
10. Regression, security, performance and failure/retry tests pass.
11. A local compliance specialist has reviewed the release scope and open limitations.
12. Customer-facing release notes clearly state supported regimes and exclusions.

Use capability states Supported, SupportedWithLimitations, InDevelopment, NeedsOfficialSpecification, and NotApplicable. Never use a single green "GCC compliant" badge for all modules and all legal entities.

## 11. Implementation sequence

1. Build the common jurisdiction, legal-entity and regulatory-source registry.
2. Complete tax engine foundations and company-specific applicability/opt-in across all six GCC packs.
3. Deliver Saudi VAT/zakat/income tax/withholding/excise and FATOORA adapter.
4. Deliver UAE VAT/corporate tax/free-zone/DMTT and accredited-provider e-invoicing adapter.
5. Deliver Oman VAT/income tax/withholding/excise and Fawtara adapter.
6. Deliver Bahrain VAT/excise and tax compliance; keep e-invoicing behind an official-specification gate.
7. Deliver Kuwait direct tax applicability and Qayd/IFSAH financial filing profiles.
8. Deliver Qatar income tax/withholding/excise/Pillar Two and keep VAT/e-invoicing behind enacted-law/specification gates.
9. Complete country-specific payroll, social insurance, customs and statutory reporting in the declared product scope.
10. Run end-to-end acceptance across all six countries and both database engines.

No country or module is commercially released as compliant before its release gates pass.
