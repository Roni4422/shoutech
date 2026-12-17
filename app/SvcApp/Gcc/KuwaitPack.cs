using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.Kuwait;

public static class KuwaitPack
{
    public static GccCountryPack Create() => GccPackFactory.WithLegalInstruments(
        GccPackFactory.Pack(
            "KW", "Kuwait", "KWD", "Ministry of Finance / competent tax authority", "Public Authority for Manpower", "PIFSS", "Kuwait Customs",
            new[]
            {
                GccPackFactory.Regime("CIT", "Foreign Entity Income Tax", "Kuwait Income Tax Decree applies to foreign corporate bodies carrying on business in Kuwait subject to statutory scope and exemptions."),
                GccPackFactory.Regime("NLST", "National Labour Support Tax", "Law 19 of 2000 applies to covered Kuwaiti shareholding companies under its statutory base and exemptions."),
                GccPackFactory.Regime("ZAKAT", "Zakat", "Law 46 of 2006 applicability depends on the entity class and statutory scope."),
                GccPackFactory.Regime("DAT", "Designated Area Tax", "Apply only where the specific designated-area or divided-neutral-zone legal basis applies."),
                GccPackFactory.Regime("DMTT", "Domestic Minimum Top-up Tax", "Decree-Law 157 of 2024 applies to qualifying multinational groups; check revenue test, exclusions and 2025 regulations.")
            },
            "No general tax e-invoicing regime verified", "Qayd financial-statement filing and CMA IFSAH are separate from tax e-invoicing",
            GccCapabilityState.NeedsOfficialSpecification,
            "MOCI Qayd/XBRL and CMA IFSAH are separate filing tracks", GccCapabilityState.NeedsOfficialSpecification,
            "https://www.mof.gov.kw/MOFDesicions/ArchiveDecreeLaws.aspx",
            "https://www.mof.gov.kw/MOFServices/DMTTIntroduction.aspx"),
        GccPackFactory.Instrument("KW-CIT-D3-1955", "Kuwait Income Tax Decree No. 3 of 1955, as amended by Law No. 2 of 2008", "Decree and amending law", "Ministry of Finance", "https://www.mof.gov.kw/MOFDesicions/MOFDesicionsDetails.aspx", "1955; amended 2008", "", GccLegalSourceState.OfficialLawListed, "Do not apply a general domestic corporate tax rate to all Kuwaiti entities; statutory scope is entity and activity specific."),
        GccPackFactory.Instrument("KW-CIT-EXEC-29-2008", "Executive Bylaw issued by Ministerial Order No. 29 of 2008", "Ministerial executive order", "Ministry of Finance", "https://www.mof.gov.kw/MOFDesicions/MOFDesicionsDetails.aspx", "2008", "", GccLegalSourceState.OfficialRegulationListed, "The current consolidated decree, amendments, executive bylaw and official interpretations must be reviewed together."),
        GccPackFactory.Instrument("KW-NLST-L19-2000", "Law No. 19 of 2000 on National Labour Support", "Law", "Ministry of Finance", "https://www.mof.gov.kw/MOFDesicions/ArchiveDecreeLaws.aspx", "2000", "", GccLegalSourceState.OfficialLawListed, "Separate from corporate income tax; covered-company status and statutory computation base must be verified."),
        GccPackFactory.Instrument("KW-ZAKAT-L46-2006", "Law No. 46 of 2006 on Zakat and Contribution of Public Shareholding Companies", "Law", "Ministry of Finance", "https://www.mof.gov.kw/MOFDesicions/ArchiveDecreeLaws.aspx", "2006", "", GccLegalSourceState.OfficialLawListed, "Maintain its own entity-scope, calculation base, return and payment logic; do not conflate with DMTT."),
        GccPackFactory.Instrument("KW-DMTT-DL157-2024", "Decree-Law No. 157 of 2024 on Taxation of Multinational Entity Groups", "Decree-law", "Ministry of Finance", "https://www.mof.gov.kw/MOFServices/DMTTIntroduction.aspx", "2024", "2025-01-01", GccLegalSourceState.OfficialLawListed, "Applies only to multinational groups meeting the EUR 750 million consolidated revenue threshold in at least two of the preceding four fiscal years, subject to OECD-rule exclusions."),
        GccPackFactory.Instrument("KW-DMTT-MD55-2025", "Ministerial Decision No. 55 of 2025 issuing the DMTT Executive Regulation", "Ministerial decision / executive regulation", "Ministry of Finance", "https://www.mof.gov.kw/MOFNews/NewsDetails.aspx?NewsId=1597", "2025-06-29", "", GccLegalSourceState.OfficialRegulationListed, "Use the regulation's detailed registration, return, payment, safe-harbour and transitional rules."),
        GccPackFactory.Instrument("KW-QAYD-XBRL", "MOCI Qayd financial-statement filing taxonomy and rules", "Financial filing specification", "Ministry of Commerce and Industry", "https://moci.gov.kw/", "", "", GccLegalSourceState.PrimaryTextReviewRequired, "Not a tax law and not tax e-invoicing. Do not claim XBRL conformance until the current official taxonomy, validation rules and filing specification are obtained and tested."),
        GccPackFactory.Instrument("KW-IFSAH-CMA", "CMA IFSAH disclosure and filing requirements", "Capital-market disclosure rules", "Capital Markets Authority", "https://www.cma.gov.kw/", "", "", GccLegalSourceState.PrimaryTextReviewRequired, "A separate listed-entity disclosure track; do not merge with MOCI Qayd.")
    );
}