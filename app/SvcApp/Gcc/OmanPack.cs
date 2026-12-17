using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.Oman;

public static class OmanPack
{
    public static GccCountryPack Create() => GccPackFactory.Pack(
                    "OM", "Oman", "OMR", "Oman Tax Authority", "Ministry of Labour", "Social Protection Fund", "Royal Oman Police Customs",
                    new[]
                    {
                        GccPackFactory.Regime("VAT", "Value Added Tax", "Registration, place of supply, groups and special schemes must be evaluated."),
                        GccPackFactory.Regime("CIT", "Income Tax", "Entity category, taxable income and applicable exemptions must be evaluated."),
                        GccPackFactory.Regime("WHT", "Withholding Tax", "Payment category, recipient and statutory exclusions determine scope."),
                        GccPackFactory.Regime("EXCISE", "Excise Tax", "Only classified excisable goods and liable persons are in scope."),
                        GccPackFactory.Regime("DMTT", "Domestic Minimum Top-up Tax", "Only in-scope multinational groups under Pillar Two rules.")
                    },
                    "Oman Tax Authority", "Fawtara five-corner model", GccCapabilityState.InDevelopment,
                    "Oman Tax Authority and MOCIIP statutory reporting", GccCapabilityState.InDevelopment,
                    "https://tms.taxoman.gov.om/portal/e-invoicing",
                    "https://tms.taxoman.gov.om/portal/fawtara-faqs");
}
