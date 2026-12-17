using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.Kuwait;

public static class KuwaitPack
{
    public static GccCountryPack Create() => GccPackFactory.Pack(
                    "KW", "Kuwait", "KWD", "Ministry of Finance / competent tax authority", "Public Authority for Manpower", "PIFSS", "Kuwait Customs",
                    new[]
                    {
                        GccPackFactory.Regime("CIT", "Foreign Entity Income Tax", "Entity structure, ownership, contracts and permanent-establishment facts determine scope."),
                        GccPackFactory.Regime("NLST", "National Labour Support", "Listed Kuwaiti shareholding-company status and statutory base must be verified."),
                        GccPackFactory.Regime("ZAKAT", "Zakat", "Legal form and statutory applicability must be verified."),
                        GccPackFactory.Regime("DAT", "Designated Area Tax", "Only activities and contracts within the designated statutory scope."),
                        GccPackFactory.Regime("DMTT", "Domestic Minimum Top-up Tax", "Only qualifying multinational groups under the statutory revenue test.")
                    },
                    "Not established for general tax e-invoicing", "Qayd is financial-statement filing, not tax e-invoicing",
                    GccCapabilityState.NeedsOfficialSpecification,
                    "MOCI Qayd/XBRL and CMA IFSAH are separate filing tracks", GccCapabilityState.NeedsOfficialSpecification,
                    "https://www.mof.gov.kw/MOFServices/DMTTIntroduction.aspx",
                    "https://www.mof.gov.kw/MOFServices/DMTTLegislation.aspx");
}
