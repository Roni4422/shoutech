using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.Bahrain;

public static class BahrainPack
{
    public static GccCountryPack Create() => GccPackFactory.WithLegalInstruments(
        GccPackFactory.Pack(
            "BH", "Bahrain", "BHD", "National Bureau for Revenue", "Labour Market Regulatory Authority", "Social Insurance Organization", "Bahrain Customs",
            new[]
            {
                GccPackFactory.Regime("VAT", "Value Added Tax", "Bahrain VAT Decree-Law 48 of 2018 and its current amendments and executive regulation apply."),
                GccPackFactory.Regime("EXCISE", "Excise Tax", "Bahrain Excise Tax Decree-Law 40 of 2017 and its current implementing decisions apply."),
                GccPackFactory.Regime("DMTT", "Domestic Minimum Top-up Tax", "Bahrain Decree-Law 11 of 2024 applies to covered multinational enterprise groups.")
            },
            "National Bureau for Revenue", "No general mandatory e-invoicing specification verified in this pack",
            GccCapabilityState.NeedsOfficialSpecification,
            "Ministry of Industry and Commerce statutory filings", GccCapabilityState.InDevelopment,
            "https://www.nbr.gov.bh/",
            "https://www.legalaffairs.gov.bh/OG/3766.pdf"),
        GccPackFactory.Instrument("BH-VAT-DL48-2018", "Decree-Law No. 48 of 2018 on Value Added Tax", "Decree-law and executive regulation", "National Bureau for Revenue", "https://www.bahrain.bh/new/en/business-vat_en.html", "2018", "2019-01-01", GccLegalSourceState.OfficialLawListed, "The standard rate changed to 10% from 2022-01-01; threshold, zero-rating, exemptions, groups and return rules are separate effective-dated rules."),
        GccPackFactory.Instrument("BH-VAT-ER-12-2018", "Decision No. 12 of 2018 issuing the VAT Executive Regulations", "Executive regulation", "National Bureau for Revenue", "https://www.nbr.gov.bh/", "2018", "", GccLegalSourceState.PrimaryTextReviewRequired, "The official consolidated text and all amendments must be acquired before implementing detailed tax treatment."),
        GccPackFactory.Instrument("BH-EXCISE-DL40-2017", "Decree-Law No. 40 of 2017 on Excise Tax", "Decree-law and implementing decisions", "National Bureau for Revenue", "https://www.nbr.gov.bh/", "2017", "", GccLegalSourceState.PrimaryTextReviewRequired, "Product classification, rates, tax point, warehouse and refunds must be driven by the current official lists and decisions."),
        GccPackFactory.Instrument("BH-DMTT-DL11-2024", "Decree-Law No. 11 of 2024 on Taxation of Multinational Enterprises", "Decree-law", "National Bureau for Revenue / Official Gazette", "https://www.legalaffairs.gov.bh/OG/3766.pdf", "2024-08-29", "", GccLegalSourceState.OfficialLawListed, "Official Gazette issue 3766 contains the law; applicability and detailed returns must follow the law and NBR implementing decisions."),
        GccPackFactory.Instrument("BH-EINV-WATCH", "Domestic electronic invoicing mandate", "Legislative watch item", "National Bureau for Revenue", "https://www.nbr.gov.bh/", "", "", GccLegalSourceState.PrimaryTextReviewRequired, "No final mandatory e-invoicing law and technical specification are recorded; do not enable a production adapter until officially published.")
    );
}