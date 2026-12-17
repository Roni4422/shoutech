using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.SaudiArabia;

public static class SaudiArabiaPack
{
    public static GccCountryPack Create() => GccPackFactory.Pack(
                    "SA", "Saudi Arabia", "SAR", "ZATCA", "HRSD", "GOSI", "ZATCA Customs",
                    new[]
                    {
                        GccPackFactory.Regime("VAT", "Value Added Tax", "Registration and transaction applicability must be established."),
                        GccPackFactory.Regime("ZAKAT", "Zakat", "Entity ownership, legal form and applicable zakat rules must be reviewed."),
                        GccPackFactory.Regime("CIT", "Income Tax", "Foreign ownership and other statutory scope conditions must be evaluated."),
                        GccPackFactory.Regime("WHT", "Withholding Tax", "Payment type, recipient residency, treaty and documentation determine treatment."),
                        GccPackFactory.Regime("EXCISE", "Excise Tax", "Only legally classified excisable goods and tax points are in scope."),
                        GccPackFactory.Regime("RETT", "Real Estate Transaction Tax", "Transaction type, exemptions and effective legislation determine scope.")
                    },
                    "ZATCA", "FATOORA clearance/reporting", GccCapabilityState.InDevelopment,
                    "ZATCA statutory tax and financial reporting", GccCapabilityState.InDevelopment,
                    "https://zatca.gov.sa/en/E-Invoicing/Pages/default.aspx",
                    "https://zatca.gov.sa/en/RulesRegulations/VAT/Pages/About-VAT.aspx");
}
