using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.Qatar;

public static class QatarPack
{
    public static GccCountryPack Create() => GccPackFactory.WithLegalInstruments(
        GccPackFactory.Pack(
            "QA", "Qatar", "QAR", "General Tax Authority", "Ministry of Labour", "GRSIA", "General Authority of Customs",
            new[]
            {
                GccPackFactory.Regime("CIT", "Income Tax", "Law 24 of 2018 applies to Qatar-source taxable income subject to ownership, activity and exemption provisions."),
                GccPackFactory.Regime("WHT", "Withholding Tax", "Income Tax Law Article 9 and Executive Regulation apply to covered payments to non-residents."),
                GccPackFactory.Regime("EXCISE", "Excise Tax", "Law 25 of 2018 applies to listed excise goods and liable persons."),
                GccPackFactory.Regime("DMTT", "Global Minimum Tax", "Cabinet Decision 2 of 2026 applies to in-scope multinational groups for fiscal years beginning on or after 2025-01-01."),
                new GccRegime("VAT", "Value Added Tax", GccCapabilityState.NeedsOfficialSpecification, "Do not activate until Qatar enacts domestic VAT legislation and publishes its effective date and implementing rules.")
            },
            "General Tax Authority", "No production e-invoicing mandate enabled without enacted law and official technical specification", GccCapabilityState.NeedsOfficialSpecification,
            "General Tax Authority and MOCI filing requirements", GccCapabilityState.InDevelopment,
            "https://www.gta.gov.qa/en/laws",
            "https://gta.gov.qa/en/laws"),
        GccPackFactory.Instrument("QA-CIT-L24-2018", "Law No. 24 of 2018 Promulgating the Income Tax Law", "Law and executive regulation", "General Tax Authority", "https://www.gta.gov.qa/en/laws", "2018", "", GccLegalSourceState.OfficialLawListed, "General rate and sector-specific exceptions are not interchangeable; apply exemptions, ownership, source and permanent-establishment tests."),
        GccPackFactory.Instrument("QA-WHT-ART9", "Income Tax Law Article 9(2) and Executive Regulation withholding provisions", "Statutory withholding rules", "General Tax Authority", "https://gta.gov.qa/assets/pdf/Income%20Tax%20Law%20EN%202024.pdf", "2018; consolidated 2024 publication", "", GccLegalSourceState.OfficialRegulationListed, "The 5% final withholding rule applies only to specified royalties, interest, commissions and services under the law, treaty and source/performance rules."),
        GccPackFactory.Instrument("QA-EXCISE-L25-2018", "Law No. 25 of 2018 on Excise Tax", "Law and executive regulation", "General Tax Authority", "https://www.gta.gov.qa/en/laws", "2018", "", GccLegalSourceState.OfficialLawListed, "Maintain the current excise-goods list, tax base, liable person, suspension and refund rules."),
        GccPackFactory.Instrument("QA-DMTT-CD2-2026", "Council of Ministers Decision No. 2 of 2026 issuing Global Minimum Tax and Domestic Minimum Top-up Tax rules", "Council of Ministers decision", "General Tax Authority / Official Gazette", "https://www.gta.gov.qa/ar/laws", "2026", "Fiscal years beginning on or after 2025-01-01", GccLegalSourceState.OfficialLawListed, "Pillar Two scope and calculations require consolidated group data, GloBE adjustments, safe harbours and local filing rules."),
        GccPackFactory.Instrument("QA-VAT-NOT-ENACTED", "Domestic VAT legislation", "Legislative watch item", "State of Qatar", "https://www.gta.gov.qa/en/laws", "", "", GccLegalSourceState.PrimaryTextReviewRequired, "The GTA lists the GCC Unified VAT Agreement, but no enacted domestic Qatar VAT law and effective date are recorded here; no VAT rates or returns may be generated."),
        GccPackFactory.Instrument("QA-EINV-NOT-ENACTED", "Domestic electronic invoicing mandate", "Legislative watch item", "General Tax Authority", "https://www.gta.gov.qa/en/laws", "", "", GccLegalSourceState.PrimaryTextReviewRequired, "Do not treat draft proposals or announcements as an enforceable production mandate without enacted law and official technical specifications.")
    );
}