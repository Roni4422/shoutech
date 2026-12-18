# Kuwait — National Compliance Pack

Authority baseline: Ministry of Finance, Ministry of Commerce and Industry, Capital Markets Authority, and other competent authorities. Kuwait is not to be configured as a general VAT jurisdiction unless a domestic VAT law is enacted and effective.

## Tax and filing legislation register

- Foreign corporate income tax: Kuwait Income Tax Decree No. 3 of 1955, amended by Law No. 2 of 2008, and its Executive Bylaw issued by Ministerial Order No. 29 of 2008. Scope is entity/activity-specific; do not apply a generic domestic corporate tax rate to all Kuwaiti companies.
- National Labour Support: Law No. 19 of 2000. Separate tax base, covered company status, return and payment rules.
- Zakat: Law No. 46 of 2006 on Zakat and contribution of public shareholding companies. Maintain its own applicability and calculation logic.
- DMTT: Decree-Law No. 157 of 2024 and Ministerial Decision No. 55 of 2025. MOF states the regime is effective from 1 January 2025 and applies to MNE groups with global annual revenue of at least EUR 750 million in at least two of the previous four years, subject to exclusions and detailed OECD-aligned rules.
- Qayd/XBRL: MOCI financial-statement filing is a financial reporting track, not tax e-invoicing. The exact current official taxonomy and technical validation package must be acquired before claiming conformance.
- CMA IFSAH: separate capital-market disclosure track; never merge its filing schema with MOCI Qayd.
- VAT and tax e-invoicing: no domestic VAT regime or general tax e-invoicing mandate is enabled in this pack without an enacted Kuwait law and official specification.

## Required legal entity facts

Kuwaiti/foreign ownership, legal form, listed status, government ownership, business activity, contracts and permanent-establishment facts, designated-area/neutral-zone facts, MNE consolidated revenue history, group entities, accounting framework, MOCI filing class and CMA listing status.

## Required product behavior

- Separate foreign corporate income tax, NLST, zakat and DMTT computations and filings.
- Do not assume that DMTT simply adds to all other taxes: MOF states it replaces certain existing taxes for qualifying MNEs; model the exact statutory interaction.
- Provide Kuwait-specific tax evidence and workpapers, with legal basis and effective dates.
- Build Qayd and IFSAH as independent export/filing adapters after obtaining their official current schemas. No "Qayd compliant" claim from a generic IFRS/XBRL taxonomy.
- Keep VAT and tax e-invoicing disabled unless domestic law and technical specifications are officially published.

## Official starting sources

- [MOF decree-law archive](https://www.mof.gov.kw/MOFDesicions/ArchiveDecreeLaws.aspx)
- [MOF DMTT introduction](https://www.mof.gov.kw/MOFServices/DMTTIntroduction.aspx)
- [MOF DMTT legislation and FAQs](https://www.mof.gov.kw/MOFServices/TaxMultinationalLegislationQA.aspx)
- [MOF announcement of Ministerial Decision 55/2025](https://www.mof.gov.kw/MOFNews/NewsDetails.aspx?NewsId=1597)
- [MOCI](https://moci.gov.kw/)
- [CMA](https://www.cma.gov.kw/)

Release gate: obtain the current Arabic consolidated texts and official Qayd/IFSAH taxonomies, validate them with the relevant authorities or approved local experts, and do not invent filing APIs.
