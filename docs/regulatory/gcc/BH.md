# Bahrain — National Compliance Pack

Authority baseline: National Bureau for Revenue (NBR), Ministry of Industry and Commerce and other competent authorities.

## Tax legislation register

- VAT: Decree-Law No. 48 of 2018 and its Executive Regulation. Bahrain introduced VAT on 1 January 2019 and increased the standard rate to 10% effective 1 January 2022. Registration threshold, zero-rating, exemptions, groups and returns are separate statutory rules.
- Excise: Decree-Law No. 40 of 2017 and current implementing decisions/product classifications.
- DMTT: Decree-Law No. 11 of 2024 on taxation of multinational enterprises, published in Official Gazette issue 3766 dated 29 August 2024. NBR provides DMTT registration/return/payment services; group scope and detailed filing must follow the law and current NBR rules.
- E-invoicing: no general mandatory e-invoicing specification is recorded as verified in this pack. Do not activate a production adapter without official legislation and technical rules.

## Required legal entity facts

Economic activity, VAT registration and annual taxable supplies, VAT group status, excise importer/producer/warehouse status, MNE group revenue and constituent entities, accounting standard, fiscal year and NBR registration.

## Required product behavior

- Separate VAT, excise and DMTT calculations, reconciliations, returns and payments.
- Keep the historical VAT rate transition (5% to 10% effective 2022-01-01) effective-dated; never rewrite prior invoices.
- Support NBR portal-oriented return workpapers and evidence; API submission is not assumed.
- DMTT requires consolidated group data, safe-harbour and top-up tax calculations; do not apply it to ordinary local SMEs.
- Do not claim Bahrain e-invoicing compliance until the final mandate and schema are officially published.

## Official starting sources

- [Bahrain Official Gazette — Decree-Law 11 of 2024, issue 3766](https://www.legalaffairs.gov.bh/OG/3766.pdf)
- [Bahrain Government VAT information](https://www.bahrain.bh/new/en/business-vat_en.html)
- [Bahrain Government NBR services](https://www.bahrain.bh/wps/portal/en/BNP/ServicesCatalogue/GSX-UI-PServicesByEntity?entityID=55)
- [NBR](https://www.nbr.gov.bh/)

Release gate: obtain the consolidated Arabic VAT and excise laws, all current NBR decisions, and the full DMTT implementing regulations before enabling detailed production calculations.
