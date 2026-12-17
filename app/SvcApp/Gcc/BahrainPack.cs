using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.Bahrain;

public static class BahrainPack
{
    public static GccCountryPack Create() => Pack(
                    "BH", "Bahrain", "BHD", "National Bureau for Revenue", "Labour Market Regulatory Authority", "Social Insurance Organization", "Bahrain Customs",
                    new[]
                    {
                        Regime("VAT", "Value Added Tax", "Registration thresholds, supplies, exemptions and groups must be evaluated."),
                        Regime("EXCISE", "Excise Tax", "Product classification and liable-person status determine scope."),
                        Regime("DMTT", "Domestic Minimum Top-up Tax", "Only in-scope multinational groups under Pillar Two rules.")
                    },
                    "National Bureau for Revenue", "No final mandatory e-invoicing specification recorded in this pack",
                    GccCapabilityState.NeedsOfficialSpecification,
                    "Ministry of Industry and Commerce statutory filings", GccCapabilityState.InDevelopment,
                    "https://www.nbr.gov.bh/");
}
