using ShouTech.App.Services;

namespace ShouTech.App.Services.Gcc.UnitedArabEmirates;

public static class UnitedArabEmiratesPack
{
    public static GccCountryPack Create() => Pack(
                    "AE", "United Arab Emirates", "AED", "Federal Tax Authority", "MOHRE", "GPSSA", "Federal and Emirate Customs",
                    new[]
                    {
                        Regime("VAT", "Value Added Tax", "Registration, designated zones, groups and supply rules must be evaluated."),
                        Regime("CT", "Corporate Tax", "Taxable-person status, exemptions, free-zone qualification and elections must be evaluated."),
                        Regime("EXCISE", "Excise Tax", "Product classification and importer/producer status determine scope."),
                        Regime("DMTT", "Domestic Minimum Top-up Tax", "Only in-scope multinational groups under Pillar Two rules.")
                    },
                    "UAE Ministry of Finance / Accredited Service Providers", "National eInvoicing system", GccCapabilityState.InDevelopment,
                    "Federal Tax Authority and applicable economic/free-zone reporting", GccCapabilityState.InDevelopment,
                    "https://mof.gov.ae/en/about-us/initiatives/einvoicing/",
                    "https://tax.gov.ae/en/taxes/Vat/uae.einvoicing.aspx");
}
