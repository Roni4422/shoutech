using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.Qatar;

public static class QatarPack
{
    public static GccCountryPack Create() => GccPackFactory.Pack(
                    "QA", "Qatar", "QAR", "General Tax Authority", "Ministry of Labour", "GRSIA", "General Authority of Customs",
                    new[]
                    {
                        GccPackFactory.Regime("CIT", "Income Tax", "Entity, ownership, activity, exemptions and permanent-establishment facts determine scope."),
                        GccPackFactory.Regime("WHT", "Withholding Tax", "Payment type and non-resident recipient conditions determine scope."),
                        GccPackFactory.Regime("EXCISE", "Excise Tax", "Only listed goods and liable persons are in scope."),
                        GccPackFactory.Regime("DMTT", "Domestic Minimum Top-up Tax", "Only in-scope multinational groups under Pillar Two rules."),
                        new GccGccPackFactory.Regime("VAT", "Value Added Tax", GccCapabilityState.NeedsOfficialSpecification, "Not enabled unless an enacted domestic law and effective date establish the regime.")
                    },
                    "General Tax Authority", "No production mandate enabled from draft proposals", GccCapabilityState.NeedsOfficialSpecification,
                    "General Tax Authority and MOCI filing requirements", GccCapabilityState.InDevelopment,
                    "https://www.gta.gov.qa/en/laws");
}
