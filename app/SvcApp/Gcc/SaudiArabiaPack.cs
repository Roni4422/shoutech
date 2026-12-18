using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.SaudiArabia;

public static class SaudiArabiaPack
{
    public static GccCountryPack Create() => GccPackFactory.WithLegalInstruments(
        GccPackFactory.Pack(
            "SA", "Saudi Arabia", "SAR", "ZATCA", "HRSD", "GOSI", "ZATCA Customs",
            new[]
            {
                GccPackFactory.Regime("VAT", "Value Added Tax", "Saudi VAT law, implementing regulation, taxpayer registration and supply classification apply."),
                GccPackFactory.Regime("ZAKAT", "Zakat", "Saudi Zakat collection regulation applies according to entity form, ownership and activity."),
                GccPackFactory.Regime("CIT", "Income Tax", "Saudi income tax law applies to the statutory non-Saudi ownership and non-resident/permanent-establishment scope."),
                GccPackFactory.Regime("WHT", "Withholding Tax", "Saudi Income Tax Law Article 68 and implementing rules apply to covered Saudi-source payments."),
                GccPackFactory.Regime("EXCISE", "Excise Tax", "Saudi excise-goods law applies only to classified excise goods and liable persons."),
                GccPackFactory.Regime("RETT", "Real Estate Transaction Tax", "Saudi RETT law and implementing regulation apply subject to transaction classification and exemptions.")
            },
            "ZATCA", "FATOORA generation and integration tracks", GccCapabilityState.InDevelopment,
            "ZATCA statutory tax and financial reporting", GccCapabilityState.InDevelopment,
            "https://zatca.gov.sa/en/RulesRegulations/Taxes/Pages/default.aspx",
            "https://zatca.gov.sa/en/E-Invoicing/Introduction/LawsAndRegulations/Pages/default.aspx"),
        GccPackFactory.Instrument("SA-VAT-LAW-2017", "Value Added Tax Law", "Royal Decree / Tax law", "ZATCA", "https://zatca.gov.sa/en/RulesRegulations/Taxes/Pages/VATLaw.aspx", "2017", "2018-01-01", GccLegalSourceState.OfficialLawListed, "Use the current consolidated law and Saudi implementing regulation; the GCC VAT Agreement is not a substitute for Saudi domestic legislation."),
        GccPackFactory.Instrument("SA-VAT-IR", "VAT Implementing Regulation", "Implementing regulation", "ZATCA", "https://zatca.gov.sa/en/RulesRegulations/Taxes/Pages/VATImplementingRegulations.aspx", "", "", GccLegalSourceState.OfficialRegulationListed, "Rates, place of supply, tax invoices, input recovery, exemptions, zero-rating, groups and return rules must be separately versioned."),
        GccPackFactory.Instrument("SA-INCOME-TAX", "Income Tax Law and Implementing Regulations", "Income tax law and regulation", "ZATCA", "https://zatca.gov.sa/en/Pages/IncomeTax.aspx", "2004", "", GccLegalSourceState.OfficialLawListed, "Scope depends on non-Saudi ownership, non-resident Saudi-source income and permanent-establishment facts; do not tax every Saudi company at one generic rate."),
        GccPackFactory.Instrument("SA-ZAKAT-1007-1445", "Executive Regulation for Zakat Collection, Ministerial Decision 1007 dated 19-08-1445H", "Ministerial regulation", "Ministry of Finance / ZATCA", "https://zatca.gov.sa/ar/RulesRegulations/Taxes/Pages/ZakatRegulations.aspx", "2024", "Financial years starting after 2024-01-01", GccLegalSourceState.OfficialRegulationListed, "Replaces the prior 1440H regulation for the stated financial-year scope; special financing rules and subsequent decisions require separate rules."),
        GccPackFactory.Instrument("SA-WHT-GUIDE-2026", "General Guideline for Withholding Tax, second version", "Official tax guideline", "ZATCA", "https://zatca.gov.sa/en/HelpCenter/guidelines/Documents/General-Guideline-for-Withholding-Tax-In-accordance-with-the-provisions-of-the-Income-Tax-Law-and-its-Implementing-Regulations.pdf", "2026-05", "", GccLegalSourceState.OfficialGuidance, "Guidance is interpretive; withholding treatment must be sourced to the Income Tax Law, its regulation, treaties and applicable ZATCA decisions."),
        GccPackFactory.Instrument("SA-EXCISE-LAW", "Excise Goods Tax Law and Implementing Regulations", "Tax law and regulation", "ZATCA", "https://zatca.gov.sa/en/RulesRegulations/Taxes/Pages/default.aspx", "2017", "", GccLegalSourceState.OfficialLawListed, "Maintain the official product list, tax base, liability point, warehouse and refund rules as effective-dated data."),
        GccPackFactory.Instrument("SA-RETT", "Real Estate Transaction Tax Law and Implementing Regulation", "Tax law and regulation", "ZATCA", "https://zatca.gov.sa/en/RulesRegulations/Taxes/Pages/default.aspx", "2020", "", GccLegalSourceState.OfficialLawListed, "Do not infer RETT from VAT treatment; transfer type, exemptions and statutory conditions require a separate decision tree."),
        GccPackFactory.Instrument("SA-EINVOICE-REG", "Electronic Invoicing Regulation and Implementation Controls", "E-invoicing regulation and technical resolution", "ZATCA", "https://zatca.gov.sa/en/E-Invoicing/Introduction/LawsAndRegulations/Pages/default.aspx", "2020-12-04", "2021-12-04", GccLegalSourceState.OfficialRegulationListed, "Phase 1 generation and Phase 2 integration have separate technical obligations and onboarding waves; use current technical specifications and notified taxpayer dates.")
    );
}