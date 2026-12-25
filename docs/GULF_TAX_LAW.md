# Gulf tax law packs — six independent countries

Date reviewed: 2026-12-17. Branch: `reduce-latest-2026-12-04`.

The six Arabian Gulf states share a GCC framework agreement, not a
unified tax law. ShouTech therefore carries **six independent
country packs** in the existing tax engine
(`app/SvcApp/TaxEngine.cs`, `GulfTaxLawCatalog`), modified in place,
not rebuilt. Each pack is activated **explicitly per company**
(`TaxSvc.SetTaxEnabled`, default off; country selection alone never
enables taxation), and seeded starter rules stay
`BASELINE_REVIEW_REQUIRED` — they cannot post until reviewed and
approved. The law profile for the selected country is shown in
Tax Configuration (`TaxSetupWin`) in all four languages.

This document is the versioned legislation registry summary. The
code profile carries the same facts with official source URLs and
the review date; when a law changes, update the profile, this
document, and the review date together, with the official source.

## Comparison with the previous state

| Area | Before | Now |
|---|---|---|
| SA/AE/BH/OM VAT | Standard rate + zero/exempt starter rules | Same rules, plus thresholds, return periods, e-invoicing system, excise, corporate tax, withholding, retention, law references, official sources |
| KW/QA | "Local tax applicability requires verification", no rules | Explicit: VAT not implemented/not applied, no rate may be charged, no starter rules; income tax, excise (QA), withholding (QA), levies (KW) recorded |
| National systems | ZATCA + UAE Peppol built (see GULF_EINVOICE_STUDY.md) | All six named: SA Fatoora, AE Peppol PINT-AE, BH NBR portal (no e-invoicing mandate), KW Qayd XBRL + MoF e-services, QA Dhareeba, OM Fawtara |
| Kuwait Qayd | Absent | Recorded as commerce financial-statement filing separate from tax; `QaydXbrl` in `app/SvcApp/Rpt.cs` builds a validated IFRS-tagged XBRL instance from the existing balance-sheet/income-statement rows |
| DMTT | Absent | Recorded per country (AE/BH/QA/KW/OM) with scope; computation for in-scope groups is not automated |
| Registration duty | Not computed | `GulfTaxLawCatalog.RegistrationObligation` from 12-month taxable supplies; KW/QA always `NoVatInForce` |

## Per-country law details

### Saudi Arabia (SA, SAR) — ZATCA / Fatoora
- VAT 15% since 2020-07-01. Mandatory registration above
  SAR 375,000 taxable supplies in 12 months; voluntary above
  SAR 187,500. Monthly returns above SAR 40m annual supplies,
  otherwise quarterly; due last day of following month.
- E-invoicing Fatoora: Phase 1 generation, Phase 2 integration in
  waves (Wave 24, revenue above SAR 375,000 in 2022–2024, by
  2026-06-30). Standard invoices cleared; simplified reported
  within 24 hours. Built already: UBL 2.1, QR, stamp, ICV/PIH.
- Excise 100% tobacco/energy drinks/e-smoking devices and liquids;
  50% carbonated and sweetened drinks.
- Income tax 20% on non-Saudi/non-GCC share; oil/hydrocarbons
  50–85%. Zakat 2.5% of zakat base on Saudi/GCC share.
- Withholding: management fees 20%; royalties/other 15%;
  dividends, interest, rent, technical/consulting, insurance,
  freight, telecom 5%.
- Real estate transaction tax 5%. Records: VAT 6 years, movable capital assets 11 years,
  immovable capital assets 15 years.

### United Arab Emirates (AE, AED) — FTA / Peppol PINT-AE
- VAT 5%. Mandatory above AED 375,000; voluntary above
  AED 187,500. Quarterly, monthly from AED 150m supplies; due
  within 28 days.
- E-invoicing mandatory 2027-01-01 (revenue ≥ AED 50m),
  2027-07-01 (below), 2027-10-01 (government); B2C out of scope
  until a ministerial decision. Peppol PINT-AE via accredited
  service providers. Generation built already.
- Excise 100% tobacco/e-smoking/energy drinks; sweetened drinks
  since 2026-01-01 per litre by sugar: AED 1.09 (≥8g/100ml),
  AED 0.79 (5–<8g), AED 0 (<5g). Monthly by the 15th.
- Corporate tax 0% to AED 375,000 taxable income, 9% above;
  qualifying free-zone income 0%; DMTT 15% for large groups
  from 2025. Withholding currently 0%.
- Records: VAT/excise 5 years; corporate tax 7 years.

### Bahrain (BH, BHD) — NBR
- VAT 10% since 2022-01-01. Mandatory above BHD 37,500;
  voluntary above BHD 18,750. Monthly above BHD 3m supplies,
  otherwise quarterly; due last day of following month.
- No mandatory e-invoicing regime, schema, platform or date
  published; electronic invoices allowed without prior NBR
  approval since 2023-11-16. Tax invoice by the 15th of the
  month after supply.
- Excise: 100% tobacco/energy drinks; 50% carbonated drinks.
- No general corporate income tax; oil/gas 46%; DMTT 15% for
  groups ≥ EUR 750m from 2025-01-01 (Decree-Law 11/2024).
  Proposed general corporate tax is not enacted — not applied.
- No general withholding tax. Records 5 years, NBR-extendable by 5 (10-year safe default); real estate 15 years.

### Kuwait (KW, KWD) — MoF tax; MOCI Qayd filing
- **VAT not implemented.** No VAT law, rate, registration or
  return; no VAT may be charged. No official start date.
- **Qayd XBRL** is separate from tax: audited IFRS financial
  statements filed electronically in XBRL at qayd.moci.gov.kw,
  optional during 2026, mandatory for all legal entities from
  2027-01-01. Listed/CMA entities also file through iFSAH.
  ShouTech generates a readiness XBRL instance from its existing
  statements (`QaydXbrl`, IFRS Taxonomy 2024-03-27 entry point);
  validate against the official Qayd taxonomy/template on the
  portal before submission — the portal-published taxonomy
  version governs, and the generated entry point must be updated
  to match it before any filing.
- Excise: no implemented collected regime verified in official
  sources; configurable and off pending MoF implementing rules.
- Income tax 15% on foreign corporate bodies' net taxable
  income. DMTT under Decree-Law 157/2024 (15% minimum per MoF;
  confirm scope from decree text before computing).
- No general withholding regime verified; contract retention
  with clearance release modelled as configurable retention.
- Zakat 1% (Kuwaiti shareholding companies), KFAS 1%, National
  Labour Support Tax 2.5% (listed Kuwaiti companies).
- Record retention not verified officially — no purge rule.

### Qatar (QA, QAR) — GTA / Dhareeba
- **VAT not applied** (GTA statement). No VAT rate, registration
  or return; no official start date.
- E-invoicing: draft law approved by Cabinet 2026-05-06; no
  enacted law, format or go-live date. Readiness only.
- Excise since 2019: 100% tobacco/energy drinks/alcohol/
  special-purpose goods; 50% carbonated drinks; sweetened
  drinks tiered volumetric from 2026-07-06 (Law 2/2026) —
  per-litre amounts from the GTA guide.
- Income tax 10% on foreign share; Qatari/GCC share exempt with
  filing; oil/petrochemicals ≥35%; capital gains 10%.
  Pillar Two IIR/DMTT 15%, groups ≥ EUR 750m, from 2025.
- Withholding 5% on specified non-resident payments; Dhareeba
  e-filing mandatory. Register within 60 days; annual return
  within 4 months of year-end. Records 10 years.

### Oman (OM, OMR) — Tax Authority / Fawtara
- VAT 5% since 2021-04-16. Mandatory above OMR 38,500;
  voluntary above OMR 19,250. Quarterly; due within 30 days.
- Fawtara e-invoicing: pilot August 2026; mandatory
  2027-04-01 (annual supplies above OMR 5m) and 2027-10-01
  (all other taxable persons), Decision 189/2026. Peppol
  five-corner PINT OM via accredited providers.
- Excise: 100% tobacco/energy drinks/alcohol/pork/e-smoking;
  50% carbonated and sugar-sweetened drinks.
- Corporate tax 15%; qualifying small enterprises 3%;
  petroleum 55%. Withholding 10% on specified non-resident
  payments (dividends/interest suspended). DMTT from 2025.
- Tax records 10 years; real-estate records 15 years.

## Honest limits

- Product/supply classification (zero-rated, exempt, excise
  class, sugar tier) remains a per-item/per-supply legal
  classification; starter rules do not classify.
- Filing portals (Fatoora, EmaraTax/ASP, NBR, Dhareeba, Fawtara,
  Qayd) are not auto-submitted except the existing Saudi
  clearance/reporting and UAE document generation; credentials
  stay with the company.
- DMTT/Pillar Two, transfer pricing, zakat-base and corporate
  tax computations are recorded as law details, not automated
  calculations.
- Kuwait excise, retention rate/scope, record retention, and
  DMTT scope details were not verified in official texts and
  are flagged in the profile instead of invented.
- `v3` branch tax claims were verified read-only on 2026-12-17
  against `origin/v3` at 599bc7c5: that branch contains no
  `GccPack.cs`, no per-country pack files, no
  `docs/KUWAIT_TAX_XBRL_SPEC.md`, no GCC architecture document
  and no `GulfTaxLawCatalog`/`QaydXbrl` (its `TaxEngine.cs` is a
  strict subset of this branch's), so there was nothing proven
  better to port. The six independent packs, Qayd readiness
  instance and explicit per-company activation above are this
  branch's own work. Re-verify if `v3` later lands such files;
  port selectively only, never a full merge.

## Pack updates and future VAT (2026-12-25)

Each Gulf pack carries its own version, review date and official
government source links, shown in Tax Configuration as clickable
links. Packs update with the program update after review against
the official law of that country only; company rules stay
effective-dated and posted tax snapshots are never rewritten.

Kuwait and Qatar have no VAT in force: no VAT rate may be charged
there, and Saudi ZATCA/zakat concepts never appear in the Kuwait
pack (Qayd XBRL is a separate Kuwait commerce filing). When a
future VAT law is officially published, a rule may be prepared
with its official source and future effective date, but it charges
nothing until the updated country pack flips VAT to in-force.
No rate is ever invented.
