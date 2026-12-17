using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.Oman;

public static class OmanPack
{
    public static GccCountryPack Create() => GccPackFactory.WithLegalInstruments(
        GccPackFactory.Pack(
            "OM", "Oman", "OMR", "Oman Tax Authority", "Ministry of Labour", "Social Protection Fund", "Royal Oman Police Customs",
            new[]
            {
                GccPackFactory.Regime("VAT", "Value Added Tax", "Royal Decree 121 of 2020 and VAT Executive Regulation 53 of 2021, as amended, apply."),
                GccPackFactory.Regime("CIT", "Income Tax", "Oman Income Tax Law and executive regulation apply according to taxpayer and income category."),
                GccPackFactory.Regime("WHT", "Withholding Tax", "Income Tax Law and its executive regulation apply to covered payments to non-residents."),
                GccPackFactory.Regime("EXCISE", "Excise Tax", "Oman Excise Tax Law and its implementing decisions apply to listed goods."),
                GccPackFactory.Regime("DMTT", "Top-up Tax", "Royal Decree 70 of 2024, as amended by Royal Decree 101 of 2026, applies to in-scope multinational groups.")
            },
            "Oman Tax Authority", "Fawtara five-corner model", GccCapabilityState.InDevelopment,
            "Oman Tax Authority and MOCIIP statutory reporting", GccCapabilityState.InDevelopment,
            "https://tms.taxoman.gov.om/portal/fawtara-laws-regulations",
            "https://tms.taxoman.gov.om/portal/income-tax-law-regulations"),
        GccPackFactory.Instrument("OM-VAT-RD121-2020", "Royal Decree 121 of 2020 Issuing the Value Added Tax Law", "Royal decree / tax law", "Oman Tax Authority", "https://tms.taxoman.gov.om/portal/fawtara-laws-regulations", "2020", "2021-04-16", GccLegalSourceState.OfficialLawListed, "Apply the Omani domestic VAT law, not an assumed GCC-wide implementation; maintain Omani registration, place-of-supply, group and return rules."),
        GccPackFactory.Instrument("OM-VAT-ER53-2021", "Decision No. 53 of 2021 Issuing the VAT Executive Regulations, as amended", "Executive regulation", "Oman Tax Authority", "https://tms.taxoman.gov.om/portal/fawtara-laws-regulations", "2021; amended 2022, 2023 and 2025", "", GccLegalSourceState.OfficialRegulationListed, "The portal lists amendments including Decisions 456/2022, 521/2023 and 81/2025; load the consolidated effective text."),
        GccPackFactory.Instrument("OM-CIT-RD28-2009", "Royal Decree 28 of 2009 Issuing the Income Tax Law, as amended", "Royal decree / tax law", "Oman Tax Authority", "https://tms.taxoman.gov.om/portal/income-tax-law-regulations", "2009; amended 2017 and 2020", "", GccLegalSourceState.OfficialLawListed, "Small enterprise, standard business and oil-and-gas categories differ; withholding is a separate part of the same domestic law."),
        GccPackFactory.Instrument("OM-CIT-ER14-2019", "Ministerial Decision 14 of 2019 Issuing the Income Tax Executive Regulation", "Executive regulation", "Oman Tax Authority", "https://tms.taxoman.gov.om/portal/income-tax-law-regulations", "2019", "", GccLegalSourceState.OfficialRegulationListed, "Taxable income adjustments, deductions, WHT, returns, payment and records must follow the current amended regulation."),
        GccPackFactory.Instrument("OM-DMTT-RD70-2024", "Royal Decree 70 of 2024 Issuing the Top-up Tax Law on Entities of Multinational Groups", "Royal decree / top-up tax law", "Oman Tax Authority", "https://tms.taxoman.gov.om/portal/income-tax-law-regulations", "2024", "2025 fiscal year scope subject to law", GccLegalSourceState.OfficialLawListed, "Use the current law, OECD GloBE rules as adopted domestically, registration, return and safe-harbour decisions."),
        GccPackFactory.Instrument("OM-DMTT-RD101-2026", "Royal Decree 101 of 2026 Amending the Top-up Tax Law", "Amending royal decree", "Oman Tax Authority", "https://tms.taxoman.gov.om/portal/income-tax-law-regulations", "2026", "", GccLegalSourceState.OfficialLawListed, "Apply amendments only from their legally specified effective date; retrieve the official Arabic text and transition provisions."),
        GccPackFactory.Instrument("OM-FAWTARA", "Fawtara electronic invoicing laws, regulations and technical specifications", "Electronic invoicing programme", "Oman Tax Authority", "https://tms.taxoman.gov.om/portal/fawtara-laws-regulations", "", "Phased dates subject to taxpayer category and official notification", GccLegalSourceState.OfficialRegulationListed, "Five-corner exchange model; implementation timing and onboarding must follow current OTA decisions, FAQs and accredited service-provider requirements.")
    );
}