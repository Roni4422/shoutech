using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace ShouTech.App.Services;

public enum GccCapabilityState
{
    InDevelopment,
    NeedsOfficialSpecification,
    NotApplicable
}

public sealed record GccRegime(
    string Code,
    string Name,
    GccCapabilityState State,
    string Applicability);

public sealed record GccCountryPack(
    string CountryCode,
    string CountryName,
    string CurrencyCode,
    string TaxAuthority,
    string LabourAuthority,
    string SocialInsuranceAuthority,
    string CustomsAuthority,
    IReadOnlyList<GccRegime> Regimes,
    string EInvoiceAuthority,
    string EInvoiceModel,
    GccCapabilityState EInvoiceState,
    string FinancialFilingTrack,
    GccCapabilityState FinancialFilingState,
    IReadOnlyList<string> OfficialSources);

public static class GccPackCatalog
{
    private static readonly IReadOnlyDictionary<string, GccCountryPack> Packs =
        new ReadOnlyDictionary<string, GccCountryPack>(
            new Dictionary<string, GccCountryPack>(StringComparer.OrdinalIgnoreCase)
            {
                ["SA"] = Pack(
                    "SA", "Saudi Arabia", "SAR", "ZATCA", "HRSD", "GOSI", "ZATCA Customs",
                    new[]
                    {
                        Regime("VAT", "Value Added Tax", "Registration and transaction applicability must be established."),
                        Regime("ZAKAT", "Zakat", "Entity ownership, legal form and applicable zakat rules must be reviewed."),
                        Regime("CIT", "Income Tax", "Foreign ownership and other statutory scope conditions must be evaluated."),
                        Regime("WHT", "Withholding Tax", "Payment type, recipient residency, treaty and documentation determine treatment."),
                        Regime("EXCISE", "Excise Tax", "Only legally classified excisable goods and tax points are in scope."),
                        Regime("RETT", "Real Estate Transaction Tax", "Transaction type, exemptions and effective legislation determine scope.")
                    },
                    "ZATCA", "FATOORA clearance/reporting", GccCapabilityState.InDevelopment,
                    "ZATCA statutory tax and financial reporting", GccCapabilityState.InDevelopment,
                    "https://zatca.gov.sa/en/E-Invoicing/Pages/default.aspx",
                    "https://zatca.gov.sa/en/RulesRegulations/VAT/Pages/About-VAT.aspx"),

                ["AE"] = Pack(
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
                    "https://tax.gov.ae/en/taxes/Vat/uae.einvoicing.aspx"),

                ["KW"] = Pack(
                    "KW", "Kuwait", "KWD", "Ministry of Finance / competent tax authority", "Public Authority for Manpower", "PIFSS", "Kuwait Customs",
                    new[]
                    {
                        Regime("CIT", "Foreign Entity Income Tax", "Entity structure, ownership, contracts and permanent-establishment facts determine scope."),
                        Regime("NLST", "National Labour Support", "Listed Kuwaiti shareholding-company status and statutory base must be verified."),
                        Regime("ZAKAT", "Zakat", "Legal form and statutory applicability must be verified."),
                        Regime("DAT", "Designated Area Tax", "Only activities and contracts within the designated statutory scope."),
                        Regime("DMTT", "Domestic Minimum Top-up Tax", "Only qualifying multinational groups under the statutory revenue test.")
                    },
                    "Not established for general tax e-invoicing", "Qayd is financial-statement filing, not tax e-invoicing",
                    GccCapabilityState.NeedsOfficialSpecification,
                    "MOCI Qayd/XBRL and CMA IFSAH are separate filing tracks", GccCapabilityState.NeedsOfficialSpecification,
                    "https://www.mof.gov.kw/MOFServices/DMTTIntroduction.aspx",
                    "https://www.mof.gov.kw/MOFServices/DMTTLegislation.aspx"),

                ["QA"] = Pack(
                    "QA", "Qatar", "QAR", "General Tax Authority", "Ministry of Labour", "GRSIA", "General Authority of Customs",
                    new[]
                    {
                        Regime("CIT", "Income Tax", "Entity, ownership, activity, exemptions and permanent-establishment facts determine scope."),
                        Regime("WHT", "Withholding Tax", "Payment type and non-resident recipient conditions determine scope."),
                        Regime("EXCISE", "Excise Tax", "Only listed goods and liable persons are in scope."),
                        Regime("DMTT", "Domestic Minimum Top-up Tax", "Only in-scope multinational groups under Pillar Two rules."),
                        Regime("VAT", "Value Added Tax", "Not enabled unless an enacted domestic law and effective date establish the regime.")
                    },
                    "General Tax Authority", "No production mandate enabled from draft proposals", GccCapabilityState.NeedsOfficialSpecification,
                    "General Tax Authority and MOCI filing requirements", GccCapabilityState.InDevelopment,
                    "https://www.gta.gov.qa/en/laws"),

                ["BH"] = Pack(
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
                    "https://www.nbr.gov.bh/"),

                ["OM"] = Pack(
                    "OM", "Oman", "OMR", "Oman Tax Authority", "Ministry of Labour", "Social Protection Fund", "Royal Oman Police Customs",
                    new[]
                    {
                        Regime("VAT", "Value Added Tax", "Registration, place of supply, groups and special schemes must be evaluated."),
                        Regime("CIT", "Income Tax", "Entity category, taxable income and applicable exemptions must be evaluated."),
                        Regime("WHT", "Withholding Tax", "Payment category, recipient and statutory exclusions determine scope."),
                        Regime("EXCISE", "Excise Tax", "Only classified excisable goods and liable persons are in scope."),
                        Regime("DMTT", "Domestic Minimum Top-up Tax", "Only in-scope multinational groups under Pillar Two rules.")
                    },
                    "Oman Tax Authority", "Fawtara five-corner model", GccCapabilityState.InDevelopment,
                    "Oman Tax Authority and MOCIIP statutory reporting", GccCapabilityState.InDevelopment,
                    "https://tms.taxoman.gov.om/portal/e-invoicing",
                    "https://tms.taxoman.gov.om/portal/fawtara-faqs")
            });

    public static IReadOnlyCollection<GccCountryPack> All =>
        Packs.Values.OrderBy(x => x.CountryName, StringComparer.Ordinal).ToArray();

    public static bool TryGet(string countryCode, out GccCountryPack pack)
    {
        var code = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (Packs.TryGetValue(code, out var found))
        {
            pack = found;
            return true;
        }

        pack = null!;
        return false;
    }

    public static bool IsTaxEnabledByDefault => false;

    public static bool CanActivateRegime(string countryCode, string regimeCode)
    {
        if (!TryGet(countryCode, out var pack)) return false;
        var regime = pack.Regimes.FirstOrDefault(x =>
            string.Equals(x.Code, regimeCode, StringComparison.OrdinalIgnoreCase));
        return regime is not null && regime.State == GccCapabilityState.InDevelopment;
    }

    private static GccCountryPack Pack(
        string code,
        string name,
        string currency,
        string taxAuthority,
        string labourAuthority,
        string socialInsuranceAuthority,
        string customsAuthority,
        IReadOnlyList<GccRegime> regimes,
        string eInvoiceAuthority,
        string eInvoiceModel,
        GccCapabilityState eInvoiceState,
        string filingTrack,
        GccCapabilityState filingState,
        params string[] sources)
        => new(
            code, name, currency, taxAuthority, labourAuthority,
            socialInsuranceAuthority, customsAuthority, Array.AsReadOnly(regimes.ToArray()),
            eInvoiceAuthority, eInvoiceModel, eInvoiceState, filingTrack, filingState,
            Array.AsReadOnly(sources));

    private static GccRegime Regime(string code, string name, string applicability)
        => new(code, name, GccCapabilityState.InDevelopment, applicability);
}
