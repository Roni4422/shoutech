# United Arab Emirates — National Compliance Pack

Authority baseline: UAE Ministry of Finance and Federal Tax Authority. Federal and Emirate/free-zone rules must be represented separately where competent authorities or special regimes differ.

## Tax legislation register

- VAT: Federal Decree-Law 8 of 2017 and Cabinet Decision 52 of 2017 (Executive Regulation), as amended. Cabinet Decision 149 of 2026 is effective 1 October 2026 and updates the VAT Executive Regulation; historical transactions must use the rule version effective on their tax point.
- Corporate tax: Federal Decree-Law 47 of 2022, applying to financial years beginning on or after 1 June 2023, plus Cabinet and Ministerial Decisions. Distinguish taxable persons, exempt persons, tax groups, qualifying free-zone persons, small business relief, elections and transfer pricing.
- Excise: Federal Decree-Law 7 of 2017 and current decisions on excise goods, tax base and liable persons.
- Domestic minimum top-up tax: Cabinet Decision 142 of 2024 and implementing Ministerial Decisions. Apply only to in-scope multinational groups; include information-return obligations and current amendments.
- E-invoicing: Ministerial Decision 243 of 2025, as amended by Ministerial Decision 197 of 2026, and official UAE e-invoicing technical/ASP rules. It is a national structured-invoice exchange system and is not the same as FTA VAT return filing.

## Required legal entity facts

Emirate, mainland/free-zone status and free-zone authority, legal form, tax group membership, exempt-person status, qualifying free-zone conditions, elections, financial year, revenue thresholds, VAT registrations, designated-zone facts, excise registrations, and Pillar Two consolidated group facts.

## Required product behavior

- Separate VAT and corporate tax engines, reconciliations and filing calendars.
- Model qualifying free-zone income and de-minimis/other qualification tests from effective-dated decisions, not a free-zone checkbox.
- Keep VAT designated zones distinct from corporate-tax free zones.
- Support UAE CT return, transfer pricing and related-party documentation workflows.
- Support the national e-invoicing network, accredited service-provider selection and phased implementation; never equate PDF generation with structured e-invoicing compliance.

## Official starting sources

- [MOF financial legislation register](https://mof.gov.ae/en/financial-legislation/)
- [Corporate Tax — MOF](https://mof.gov.ae/en/public-finance/tax/corporate-tax-in-the-uae/)
- [VAT Executive Regulation amendment, Cabinet Decision 149 of 2026](https://mof.gov.ae/en/news/ministry-of-finance-announces-amendments-to-the-vat-executive-regulation/)
- [MOF e-invoicing initiative](https://mof.gov.ae/en/about-us/initiatives/einvoicing/)
- [FTA e-invoicing information](https://tax.gov.ae/en/taxes/Vat/uae.einvoicing.aspx)

Release gate: verify official Arabic legislation and the current consolidated decisions, especially 2026 VAT and e-invoicing amendments, before calculating or transmitting a return/invoice.
