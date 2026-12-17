using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.UnitedArabEmirates;

public static class UnitedArabEmiratesPack
{
    public static GccCountryPack Create() => GccPackFactory.WithLegalInstruments(
        GccPackFactory.Pack(
            "AE", "United Arab Emirates", "AED", "Federal Tax Authority", "MOHRE", "GPSSA", "Federal and Emirate Customs",
            new[]
            {
                GccPackFactory.Regime("VAT", "Value Added Tax", "Federal VAT law, executive regulation, designated-zone and group rules apply."),
                GccPackFactory.Regime("CT", "Corporate Tax", "Federal corporate tax law applies according to taxable-person status, exemptions, free-zone qualification and elections."),
                GccPackFactory.Regime("EXCISE", "Excise Tax", "Federal excise law applies to listed goods and liable persons."),
                GccPackFactory.Regime("DMTT", "Domestic Minimum Top-up Tax", "Pillar Two scope, accounting standard, group revenue and UAE implementing decisions determine applicability.")
            },
            "UAE Ministry of Finance / Accredited Service Providers", "National eInvoicing system", GccCapabilityState.InDevelopment,
            "Federal Tax Authority and applicable economic/free-zone reporting", GccCapabilityState.InDevelopment,
            "https://mof.gov.ae/en/financial-legislation/",
            "https://mof.gov.ae/en/about-us/initiatives/einvoicing/"),
        GccPackFactory.Instrument("AE-VAT-FDL-8-2017", "Federal Decree-Law No. 8 of 2017 on Value Added Tax", "Federal decree-law", "Ministry of Finance / FTA", "https://mof.gov.ae/en/financial-legislation/", "2017", "2018-01-01", GccLegalSourceState.OfficialLawListed, "Apply the current amended text and Executive Regulation; supply classification, place of supply, designated zones, groups and recovery are distinct rule sets."),
        GccPackFactory.Instrument("AE-VAT-CD-52-2017", "Cabinet Decision No. 52 of 2017, Executive Regulation of VAT, as amended including Cabinet Decision 149 of 2026", "Cabinet decision / executive regulation", "UAE Cabinet / Ministry of Finance", "https://mof.gov.ae/en/news/ministry-of-finance-announces-amendments-to-the-vat-executive-regulation/", "2017; amended 2026-09-01", "2026-10-01 for 2026 amendment", GccLegalSourceState.OfficialRegulationListed, "The 2026 amendment is effective 1 October 2026; do not rely on an older static copy for post-effective transactions."),
        GccPackFactory.Instrument("AE-CT-FDL-47-2022", "Federal Decree-Law No. 47 of 2022 on the Taxation of Corporations and Businesses", "Federal decree-law", "Ministry of Finance / FTA", "https://mof.gov.ae/en/public-finance/tax/corporate-tax-in-the-uae/", "2022-12-09", "Financial years beginning on or after 2023-06-01", GccLegalSourceState.OfficialLawListed, "Separate taxable person, exempt person, qualifying free-zone person, small business relief, tax group, transfer pricing and return rules."),
        GccPackFactory.Instrument("AE-EXCISE-FDL-7-2017", "Federal Decree-Law No. 7 of 2017 on Excise Tax", "Federal decree-law", "FTA / Ministry of Finance", "https://mof.gov.ae/en/financial-legislation/", "2017", "2017", GccLegalSourceState.OfficialLawListed, "Maintain the current designated goods, tax base, importer/producer/stockpiler liability and refund rules."),
        GccPackFactory.Instrument("AE-DMTT-CD-142-2024", "Cabinet Decision No. 142 of 2024 on Top-up Tax for Multinational Enterprises", "Cabinet decision", "UAE Ministry of Finance", "https://mof.gov.ae/en/financial-legislation/", "2024", "Fiscal years beginning on or after 2025-01-01", GccLegalSourceState.OfficialLawListed, "Applicability is limited to in-scope multinational groups; use current Ministerial Decisions including 133/2026 information-return requirements."),
        GccPackFactory.Instrument("AE-EINV-MD-243-2025", "Ministerial Decision No. 243 of 2025 on the Electronic Invoicing System, as amended by Ministerial Decision 197 of 2026", "Ministerial decision / technical framework", "UAE Ministry of Finance", "https://mof.gov.ae/en/financial-legislation/", "2025; amended 2026", "Phased dates by entity category and notified implementation schedule", GccLegalSourceState.OfficialRegulationListed, "The UAE national e-invoicing framework is separate from VAT calculation; accredited service provider and phased go-live obligations must be versioned.")
    );
}