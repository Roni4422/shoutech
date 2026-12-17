# Saudi Arabia — National Compliance Pack

Authority baseline: ZATCA. Legal jurisdiction: Kingdom of Saudi Arabia only.

## Tax legislation register

- VAT: Saudi VAT Law (2017) and Saudi VAT Implementing Regulation. The GCC VAT Agreement is background framework only; transaction logic must use Saudi domestic provisions, ZATCA decisions and effective amendments.
- Income tax: Saudi Income Tax Law and Implementing Regulations. Applicability is not universal to every Saudi-incorporated business; non-Saudi ownership shares and non-resident persons carrying on business through a permanent establishment or deriving Saudi-source income require separate legal analysis.
- Zakat: ZATCA's Executive Regulation for Zakat Collection issued by Ministerial Decision 1007 dated 19-08-1445H. ZATCA states it applies to financial years beginning after 1 January 2024 and replaces the previous 1440H regulation within its stated scope.
- Withholding: Income Tax Law Article 68 and implementing regulations; payment type, source, recipient, treaty entitlement and documentation must be evaluated. ZATCA's May 2026 general guideline is interpretive guidance, not a replacement for legislation.
- Excise: Excise Goods Tax Law and current implementing regulations/product lists.
- Real estate transaction tax: separate RETT Law and Implementing Regulation. Never infer RETT from VAT treatment.
- E-invoicing: ZATCA E-Invoicing Regulation and May 2023 controls/specifications. Phase 1 generation and Phase 2 integration are separate requirements; wave assignment and notified dates are taxpayer-specific.

## Required legal entity facts

Saudi legal form, ownership percentages and nationality, branches, permanent establishments, tax/zakat registrations, VAT group status, accounting year, activity classifications, excise product status, related parties, treaty certificates and ZATCA wave notification.

## Required product behavior

- Separate VAT, zakat, income tax, WHT, excise and RETT ledgers and calculations.
- Arabic tax invoice fields and Saudi FATOORA invoice/credit-note profiles.
- Store clearance/reporting responses, QR/security data, invoice hashes and technical version with immutable audit history.
- Support ZATCA-specific tax return workpapers, reconciliations and evidence retention.
- Do not use one universal corporate tax rate or a single "Saudi tax" switch.

## Official starting sources

- [ZATCA tax and zakat regulations](https://zatca.gov.sa/en/RulesRegulations/Taxes/Pages/default.aspx)
- [VAT Law](https://zatca.gov.sa/en/RulesRegulations/Taxes/Pages/VATLaw.aspx)
- [VAT Implementing Regulation](https://zatca.gov.sa/en/RulesRegulations/Taxes/Pages/VATImplementingRegulations.aspx)
- [Income Tax Regulations](https://zatca.gov.sa/en/Pages/IncomeTax.aspx)
- [Zakat Executive Regulation 1445H](https://zatca.gov.sa/ar/RulesRegulations/Taxes/Pages/ZakatRegulations.aspx)
- [Withholding Tax guideline, May 2026](https://zatca.gov.sa/en/HelpCenter/guidelines/Documents/General-Guideline-for-Withholding-Tax-In-accordance-with-the-provisions-of-the-Income-Tax-Law-and-its-Implementing-Regulations.pdf)
- [E-invoicing laws and regulations](https://zatca.gov.sa/en/E-Invoicing/Introduction/LawsAndRegulations/Pages/default.aspx)

Release gate: verify the current Arabic consolidated laws, every subsequent decision, current ZATCA schemas and taxpayer-specific integration wave before enabling production calculations or submissions.
