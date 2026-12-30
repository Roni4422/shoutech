using System;
using System.Collections.Generic;
using System.Globalization;
using System.Collections.ObjectModel;
using System.Linq;

namespace ShouTech.App.Services;

public enum TaxRegimeKind
{
    Vat,
    GeneralSalesTax,
    VatAndScheduleTax,
    SalesAndUseTax,
    EuropeanVat,
    LocalConfigurationRequired
}

public sealed record TaxCountryPack(
    string CountryCode,
    string CountryName,
    TaxRegimeKind Regime,
    string Authority,
    string RuleDataStatus);

public sealed record TaxPackRuleDefinition(
    string Code,
    string Name,
    string TaxType,
    string Treatment,
    decimal Rate,
    string EffectiveFrom,
    string SourceUrl,
    string SourceReference,
    bool IsDefault = false,
    bool IsRecoverable = true,
    string OutputAccountCode = "2205",
    string InputAccountCode = "1205");

public static class TaxCountryPackCatalog
{
    private static readonly Dictionary<string, decimal> StandardRates =
        new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
        {
            ["SA"] = 15m, ["JO"] = 16m, ["EG"] = 14m, ["AE"] = 5m,
            ["BH"] = 10m, ["OM"] = 5m, ["LB"] = 11m, ["GB"] = 20m,
            ["DZ"] = 19m, ["MA"] = 20m, ["TN"] = 19m, ["PS"] = 16m,
            ["SD"] = 17m, ["MR"] = 16m, ["DJ"] = 10m, ["KM"] = 10m, ["YE"] = 5m,
            ["TR"] = 20m,
            ["AT"] = 20m, ["BE"] = 21m, ["BG"] = 20m, ["HR"] = 25m,
            ["CY"] = 19m, ["CZ"] = 21m, ["DK"] = 25m, ["EE"] = 24m,
            ["FI"] = 25.5m, ["FR"] = 20m, ["DE"] = 19m, ["GR"] = 24m,
            ["HU"] = 27m, ["IE"] = 23m, ["IT"] = 22m, ["LV"] = 21m,
            ["LT"] = 21m, ["LU"] = 17m, ["MT"] = 18m, ["NL"] = 21m,
            ["PL"] = 23m, ["PT"] = 23m, ["RO"] = 21m, ["SK"] = 23m,
            ["SI"] = 22m, ["ES"] = 21m, ["SE"] = 25m
        };

    private static readonly ReadOnlyDictionary<string, TaxCountryPack> Packs =
        new ReadOnlyDictionary<string, TaxCountryPack>(Build());

    public static IReadOnlyCollection<TaxCountryPack> All =>
        Packs.Values.OrderBy(x => x.CountryName, StringComparer.Ordinal).ToArray();

    public static bool TryGet(string countryCode, out TaxCountryPack pack)
    {
        if (Packs.TryGetValue((countryCode ?? string.Empty).Trim().ToUpperInvariant(), out var found))
        {
            pack = found;
            return true;
        }

        pack = null!;
        return false;
    }

    /// <summary>
    /// Returns the jurisdiction's safe starter rules. These are baseline
    /// standard-rate rules only; they do not classify products or replace
    /// reduced-rate, exemption, place-of-supply, or filing rules.
    /// Jurisdictions without a single general indirect-tax rate deliberately
    /// return no automatic rate and require local configuration.
    /// </summary>
    public static IReadOnlyList<TaxPackRuleDefinition> GetInitialRules(string countryCode)
    {
        var code = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (!StandardRates.TryGetValue(code, out var rate))
            return Array.Empty<TaxPackRuleDefinition>();

        var (taxType, taxCode, sourceUrl, sourceReference, effectiveFrom) = code switch
        {
            "SA" => ("VAT", "SA-VAT15", "https://zatca.gov.sa/en/RulesRegulations/VAT/Pages/About-VAT.aspx",
                "ZATCA standard VAT rate: 15%; rate increased effective 2020-07-01.", "2020-07-01"),
            "JO" => ("GST", "JO-GST16", "https://www.istd.gov.jo/EN/Modules/faq",
                "ISTD General Sales Tax standard rate: 16%; special schedule rates require item classification.", "2009-01-01"),
            "EG" => ("VAT", "EG-VAT14", "https://www.eta.gov.eg/ar/content/qwanyn-aldrybt-ly-alqymt-almdaft",
                "VAT Law 67/2016 Article 3 establishes the 14% standard rate; the official ETA register lists subsequent amendments including Laws 157/2025 and 149/2026. Starter rule remains review-required pending verification of the current consolidated law, schedules, and effective dates.", "2017-07-01"),
            "AE" => ("VAT", "AE-VAT5", "https://mof.gov.ae/en/public-finance/tax/value-added-tax-vat/",
                "UAE Ministry of Finance: standard VAT rate 5%, effective 2018-01-01.", "2018-01-01"),
            "BH" => ("VAT", "BH-VAT10", "https://www.bahrain.bh/new/en/business-vat_en.html",
                "Bahrain Government: standard VAT rate 10%, effective 2022-01-01.", "2022-01-01"),
            "OM" => ("VAT", "OM-VAT5", "https://tms.taxoman.gov.om/portal/tax-rate",
                "Oman Tax Authority: standard VAT rate 5%, effective 2021-04-16.", "2021-04-16"),
            "LB" => ("VAT", "LB-VAT11", "https://taxsummaries.pwc.com/lebanon/corporate/other-taxes",
                "Lebanon standard VAT rate 11% (raised from 10% by Law 64/2017, effective 2018-01-01).", "2018-01-01"),
            "DZ" => ("VAT", "DZ-VAT19", "https://www.mfdgi.gov.dz/",
                "Algeria TVA standard rate 19%, reduced 9%; verify current classification with the DGI.", "2017-01-01"),
            "MA" => ("VAT", "MA-VAT20", "https://www.tax.gov.ma/",
                "Morocco TVA standard rate 20%, reduced 14/10/7 by class; verify classification with the DGI.", "2024-01-01"),
            "TN" => ("VAT", "TN-VAT19", "https://www.impots.finances.gov.tn/",
                "Tunisia TVA standard rate 19%, reduced 13/7 by class; verify classification.", "2024-01-01"),
            "PS" => ("VAT", "PS-VAT16", "https://www.pmf.ps/",
                "Palestine VAT standard rate 16%; verify current law and schedules.", "2005-01-01"),
            "SD" => ("VAT", "SD-VAT17", "https://tax.gov.sd/",
                "Sudan VAT standard rate 17%; verify current law.", "2000-01-01"),
            "MR" => ("VAT", "MR-VAT16", "https://www.impots.gov.mr/",
                "Mauritania TVA standard rate 16%; verify current law.", "1995-01-01"),
            "DJ" => ("VAT", "DJ-VAT10", "https://www.impots.dj/",
                "Djibouti TVA standard rate 10%; verify current law.", "2009-01-01"),
            "KM" => ("CONSUMPTION", "KM-CON10", "https://www.finances.gouv.km/",
                "Comoros consumption tax 10%; sources disagree on VAT vs turnover-tax character — review required.", "2013-01-01"),
            "YE" => ("GST", "YE-GST5", "https://www.tax.gov.ye/",
                "Yemen general sales tax 5% (unverified: sources conflict); confirm with the Tax Authority before use.", "2005-01-01"),
            "GB" => ("VAT", "GB-VAT20", "https://www.gov.uk/vat-rates",
                "HMRC standard VAT rate: 20%; reduced and zero rates depend on supply classification.", "2011-01-04"),
            "TR" => ("VAT", "TR-VAT20", "https://www.gib.gov.tr/",
                "Turkish Revenue Administration: standard VAT rate baseline; reduced rates depend on supply classification.", "2023-07-10"),
            _ => ("VAT", $"{code}-VAT-STD", "https://ec.europa.eu/taxation_customs/tedb/",
                "EU member-state standard-rate snapshot as of 2026-11-20; verify national authority, territory, and supply classification.", "2026-01-01")
        };

        var rules = new List<TaxPackRuleDefinition>
        {
            new(taxCode, $"Standard {taxType} ({rate.ToString(CultureInfo.InvariantCulture)}%)",
                taxType, "Standard", rate, effectiveFrom, sourceUrl, sourceReference,
                IsDefault: true),
            new($"{code}-ZERO", "Zero-rated supply (eligibility required)", taxType, "ZeroRated", 0m,
                effectiveFrom, sourceUrl, "Use only for supplies legally eligible for zero rating; retain input-tax recovery only where permitted.",
                IsRecoverable: true),
            new($"{code}-EXEMPT", "Exempt supply (eligibility required)", taxType, "Exempt", 0m,
                effectiveFrom, sourceUrl, "Use only for supplies legally exempt; input-tax recovery may be restricted.",
                IsRecoverable: false)
        };

        if (code == "JO")
        {
            foreach (var reducedRate in new[] { 10m, 5m, 4m, 2m, 1m })
                rules.Add(new TaxPackRuleDefinition(
                    $"JO-GST{reducedRate.ToString("0", CultureInfo.InvariantCulture)}",
                    $"Special schedule GST ({reducedRate.ToString("0", CultureInfo.InvariantCulture)}%)",
                    "GST", "Schedule", reducedRate, effectiveFrom,
                    "https://www.istd.gov.jo/EN/List/General__Sales_Tax_Tables",
                    "Jordan ISTD schedule rates; apply only to the goods/services identified by the official tax tables."));
        }
        else if (code == "EG")
        {
            rules.Add(new TaxPackRuleDefinition(
                "EG-VAT5-MACH", "Manufacturing machinery and equipment (5%)",
                "VAT", "Special", 5m, effectiveFrom, sourceUrl,
                "Egypt VAT Law 67/2016 Article 3: machinery/equipment used in manufacturing or service provision, subject to statutory exclusions."));
        }
        else if (code == "GB")
        {
            rules.Add(new TaxPackRuleDefinition(
                "GB-VAT5", "Reduced VAT (5%)", "VAT", "Reduced", 5m,
                effectiveFrom, sourceUrl, "HMRC reduced rate; use only for eligible supplies."));
        }
        else if (code == "FR")
        {
            foreach (var reducedRate in new[] { 10m, 5.5m, 2.1m })
                rules.Add(new TaxPackRuleDefinition(
                    $"FR-VAT{reducedRate.ToString("0.0", CultureInfo.InvariantCulture).Replace(".", "")}",
                    $"Reduced TVA ({reducedRate.ToString(CultureInfo.InvariantCulture)}%)",
                    "VAT", "Reduced", reducedRate, effectiveFrom,
                    "https://europa.eu/youreurope/business/finance-and-tax/vat/vat-rules-rates/index_en.htm",
                    "France TVA reduced/super-reduced rates (European Commission table); apply only to eligible supplies."));
        }
        else if (code == "DE")
        {
            rules.Add(new TaxPackRuleDefinition(
                "DE-VAT7", "Reduced MwSt (7%)", "VAT", "Reduced", 7m,
                effectiveFrom, "https://europa.eu/youreurope/business/finance-and-tax/vat/vat-rules-rates/index_en.htm",
                "Germany reduced VAT rate 7% (European Commission table); apply only to eligible supplies."));
        }
        else if (code == "DZ")
        {
            rules.Add(new TaxPackRuleDefinition(
                "DZ-VAT9", "Reduced TVA (9%)", "VAT", "Reduced", 9m,
                effectiveFrom, sourceUrl, "Algeria reduced TVA rate 9%; apply only to eligible supplies."));
        }
        else if (code == "MA")
        {
            foreach (var reducedRate in new[] { 14m, 10m, 7m })
                rules.Add(new TaxPackRuleDefinition(
                    $"MA-VAT{reducedRate.ToString("0", CultureInfo.InvariantCulture)}",
                    $"Reduced TVA ({reducedRate.ToString("0", CultureInfo.InvariantCulture)}%)",
                    "VAT", "Reduced", reducedRate, effectiveFrom, sourceUrl,
                    "Morocco reduced TVA rates by class; apply only to eligible supplies."));
        }
        else if (code == "TN")
        {
            foreach (var reducedRate in new[] { 13m, 7m })
                rules.Add(new TaxPackRuleDefinition(
                    $"TN-VAT{reducedRate.ToString("0", CultureInfo.InvariantCulture)}",
                    $"Reduced TVA ({reducedRate.ToString("0", CultureInfo.InvariantCulture)}%)",
                    "VAT", "Reduced", reducedRate, effectiveFrom, sourceUrl,
                    "Tunisia reduced TVA rates by class; apply only to eligible supplies."));
        }
        else if (code == "TR")
        {
            rules.Add(new TaxPackRuleDefinition(
                "TR-VAT10", "Reduced VAT (10%)", "VAT", "Reduced", 10m,
                effectiveFrom, sourceUrl, "Turkish reduced VAT class; confirm current classification."));
            rules.Add(new TaxPackRuleDefinition(
                "TR-VAT1", "Reduced VAT (1%)", "VAT", "Reduced", 1m,
                effectiveFrom, sourceUrl, "Turkish reduced VAT class; confirm current classification."));
        }

        return rules.AsReadOnly();
    }

    public static TaxCountryPack? FindByNameOrCode(string value)
    {
        var key = (value ?? string.Empty).Trim();
        if (key.Length == 0) return null;
        if (TryGet(key, out var byCode)) return byCode;

        return Packs.Values.FirstOrDefault(x =>
            string.Equals(x.CountryName, key, StringComparison.OrdinalIgnoreCase));
    }

    private static Dictionary<string, TaxCountryPack> Build()
    {
        var result = new Dictionary<string, TaxCountryPack>(StringComparer.OrdinalIgnoreCase);

        void Add(string code, string name, TaxRegimeKind regime, string authority, string status)
        {
            result.Add(code, new TaxCountryPack(code, name, regime, authority, status));
        }

        Add("SA", "Saudi Arabia", TaxRegimeKind.Vat, "Zakat, Tax and Customs Authority (ZATCA)", "Framework identified; detailed rule and e-invoice validation required");
        Add("JO", "Jordan", TaxRegimeKind.GeneralSalesTax, "Income and Sales Tax Department", "Framework identified; detailed rule validation required");
        Add("EG", "Egypt", TaxRegimeKind.VatAndScheduleTax, "Egyptian Tax Authority", "Framework identified; detailed rule and e-invoice validation required");
        Add("KW", "Kuwait", TaxRegimeKind.LocalConfigurationRequired, "Kuwait Ministry of Finance", "VAT not implemented - no VAT rate may be charged; future VAT is configurable only from an official law and effective date; Qayd XBRL is a separate commerce filing");
        Add("AE", "United Arab Emirates", TaxRegimeKind.Vat, "Federal Tax Authority", "Framework identified; VAT and corporate tax are separate modules");
        Add("QA", "Qatar", TaxRegimeKind.LocalConfigurationRequired, "General Tax Authority", "VAT not applied (GTA); excise, income tax and withholding in the Gulf law profile");
        Add("BH", "Bahrain", TaxRegimeKind.Vat, "National Bureau for Revenue", "Framework identified; detailed rule validation required");
        Add("OM", "Oman", TaxRegimeKind.Vat, "Oman Tax Authority", "Framework identified; detailed rule validation required");
        Add("SY", "Syria", TaxRegimeKind.LocalConfigurationRequired, "Competent Syrian tax authorities", "Current tax rules require local legal verification");
        Add("IQ", "Iraq", TaxRegimeKind.LocalConfigurationRequired, "General Commission for Taxes", "Current tax rules require local legal verification");
        Add("LB", "Lebanon", TaxRegimeKind.Vat, "Ministry of Finance - Directorate of VAT", "Framework identified; detailed rule validation required");
        Add("DZ", "Algeria", TaxRegimeKind.Vat, "Direction Générale des Impôts", "Framework identified; detailed rule validation required");
        Add("MA", "Morocco", TaxRegimeKind.Vat, "Direction Générale des Impôts", "Framework identified; detailed rule validation required");
        Add("TN", "Tunisia", TaxRegimeKind.Vat, "Direction Générale des Impôts", "Framework identified; detailed rule validation required");
        Add("PS", "Palestine", TaxRegimeKind.Vat, "Ministry of Finance - Tax Department", "Framework identified; detailed rule validation required");
        Add("SD", "Sudan", TaxRegimeKind.Vat, "Sudan Taxation Chamber", "Framework identified; detailed rule validation required");
        Add("MR", "Mauritania", TaxRegimeKind.Vat, "Direction Générale des Impôts", "Framework identified; detailed rule validation required");
        Add("DJ", "Djibouti", TaxRegimeKind.Vat, "Direction des Impôts", "Framework identified; detailed rule validation required");
        Add("KM", "Comoros", TaxRegimeKind.LocalConfigurationRequired, "Tax Administration", "Consumption tax character requires verification");
        Add("YE", "Yemen", TaxRegimeKind.LocalConfigurationRequired, "Taxes and Customs Authority", "General sales tax rate unverified; local verification required");
        Add("LY", "Libya", TaxRegimeKind.LocalConfigurationRequired, "Libyan Tax Authority", "No VAT identified; local tax applicability requires verification");
        Add("SO", "Somalia", TaxRegimeKind.LocalConfigurationRequired, "Ministry of Finance - Revenue Directorate", "Consumption tax rate unverified; local verification required");
        Add("US", "United States", TaxRegimeKind.SalesAndUseTax, "State and local tax authorities", "State, local, sourcing and nexus datasets required");

        Add("AT", "Austria", TaxRegimeKind.EuropeanVat, "Austrian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("BE", "Belgium", TaxRegimeKind.EuropeanVat, "Belgian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("BG", "Bulgaria", TaxRegimeKind.EuropeanVat, "Bulgarian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("HR", "Croatia", TaxRegimeKind.EuropeanVat, "Croatian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("CY", "Cyprus", TaxRegimeKind.EuropeanVat, "Cyprus Tax Department", "EU VAT framework; national rules and rates require verification");
        Add("CZ", "Czechia", TaxRegimeKind.EuropeanVat, "Czech tax authority", "EU VAT framework; national rules and rates require verification");
        Add("DK", "Denmark", TaxRegimeKind.EuropeanVat, "Danish Tax Agency", "EU VAT framework; national rules and rates require verification");
        Add("EE", "Estonia", TaxRegimeKind.EuropeanVat, "Estonian Tax and Customs Board", "EU VAT framework; national rules and rates require verification");
        Add("FI", "Finland", TaxRegimeKind.EuropeanVat, "Finnish Tax Administration", "EU VAT framework; national rules and rates require verification");
        Add("FR", "France", TaxRegimeKind.EuropeanVat, "French tax authority", "EU VAT framework; national rules and rates require verification");
        Add("DE", "Germany", TaxRegimeKind.EuropeanVat, "German tax authority", "EU VAT framework; national rules and rates require verification");
        Add("GR", "Greece", TaxRegimeKind.EuropeanVat, "Greek tax authority", "EU VAT framework; national rules and rates require verification");
        Add("HU", "Hungary", TaxRegimeKind.EuropeanVat, "Hungarian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("IE", "Ireland", TaxRegimeKind.EuropeanVat, "Revenue Commissioners", "EU VAT framework; national rules and rates require verification");
        Add("IT", "Italy", TaxRegimeKind.EuropeanVat, "Italian Revenue Agency", "EU VAT framework; national rules and rates require verification");
        Add("LV", "Latvia", TaxRegimeKind.EuropeanVat, "Latvian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("LT", "Lithuania", TaxRegimeKind.EuropeanVat, "Lithuanian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("LU", "Luxembourg", TaxRegimeKind.EuropeanVat, "Luxembourg tax authority", "EU VAT framework; national rules and rates require verification");
        Add("MT", "Malta", TaxRegimeKind.EuropeanVat, "Malta tax authority", "EU VAT framework; national rules and rates require verification");
        Add("NL", "Netherlands", TaxRegimeKind.EuropeanVat, "Dutch Tax Administration", "EU VAT framework; national rules and rates require verification");
        Add("PL", "Poland", TaxRegimeKind.EuropeanVat, "Polish tax authority", "EU VAT framework; national rules and rates require verification");
        Add("PT", "Portugal", TaxRegimeKind.EuropeanVat, "Portuguese Tax and Customs Authority", "EU VAT framework; national rules and rates require verification");
        Add("RO", "Romania", TaxRegimeKind.EuropeanVat, "Romanian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("SK", "Slovakia", TaxRegimeKind.EuropeanVat, "Slovak tax authority", "EU VAT framework; national rules and rates require verification");
        Add("SI", "Slovenia", TaxRegimeKind.EuropeanVat, "Slovenian tax authority", "EU VAT framework; national rules and rates require verification");
        Add("ES", "Spain", TaxRegimeKind.EuropeanVat, "Spanish Tax Agency", "EU VAT framework; national rules and rates require verification");
        Add("SE", "Sweden", TaxRegimeKind.EuropeanVat, "Swedish Tax Agency", "EU VAT framework; national rules and rates require verification");

        Add("GB", "United Kingdom", TaxRegimeKind.Vat, "HM Revenue and Customs", "Post-EU national VAT rules require verification");
        Add("TR", "Türkiye", TaxRegimeKind.Vat, "Revenue Administration", "National VAT rules require verification");
        Add("CA", "Canada", TaxRegimeKind.LocalConfigurationRequired, "Canada Revenue Agency and provincial tax authorities", "Federal GST/HST and provincial PST rules require province-specific setup");
        Add("AU", "Australia", TaxRegimeKind.LocalConfigurationRequired, "Australian Taxation Office", "GST registration, taxable supply, and input credit rules require local setup");
        Add("NZ", "New Zealand", TaxRegimeKind.LocalConfigurationRequired, "Inland Revenue", "GST registration and supply classification require local setup");
        Add("JP", "Japan", TaxRegimeKind.LocalConfigurationRequired, "National Tax Agency", "Consumption tax, reduced rates, and qualified invoice rules require local setup");
        Add("KR", "South Korea", TaxRegimeKind.LocalConfigurationRequired, "National Tax Service", "VAT and electronic tax invoice rules require local setup");
        Add("SG", "Singapore", TaxRegimeKind.LocalConfigurationRequired, "Inland Revenue Authority of Singapore", "GST registration and reverse-charge rules require local setup");
        Add("CH", "Switzerland", TaxRegimeKind.LocalConfigurationRequired, "Federal Tax Administration", "VAT rates and place-of-supply rules require local setup");
        Add("NO", "Norway", TaxRegimeKind.LocalConfigurationRequired, "Norwegian Tax Administration", "VAT rates and sector-specific rules require local setup");
        Add("IS", "Iceland", TaxRegimeKind.LocalConfigurationRequired, "Directorate of Internal Revenue", "VAT and reduced-rate rules require local setup");
        Add("IN", "India", TaxRegimeKind.LocalConfigurationRequired, "Goods and Services Tax Network / CBIC", "CGST, SGST, IGST, cess, and place-of-supply rules require local setup");
        Add("ZA", "South Africa", TaxRegimeKind.LocalConfigurationRequired, "South African Revenue Service", "VAT, zero-rated, and exempt supply rules require local setup");
        Add("MX", "Mexico", TaxRegimeKind.LocalConfigurationRequired, "Servicio de Administración Tributaria", "IVA, IEPS, withholding, and CFDI rules require local setup");
        Add("ID", "Indonesia", TaxRegimeKind.LocalConfigurationRequired, "Directorate General of Taxes", "VAT, luxury sales tax, and e-Faktur rules require local setup");
        Add("MY", "Malaysia", TaxRegimeKind.LocalConfigurationRequired, "Royal Malaysian Customs Department", "Sales tax and service tax rules require local setup");
        Add("TH", "Thailand", TaxRegimeKind.LocalConfigurationRequired, "Revenue Department", "VAT and specific business tax rules require local setup");
        Add("PH", "Philippines", TaxRegimeKind.LocalConfigurationRequired, "Bureau of Internal Revenue", "VAT, percentage tax, and withholding rules require local setup");
        Add("BR", "Brazil", TaxRegimeKind.LocalConfigurationRequired, "Receita Federal and state tax authorities", "ICMS, ISS, IPI, PIS/COFINS, and reform transition rules require local setup");
        Add("AR", "Argentina", TaxRegimeKind.LocalConfigurationRequired, "AFIP / ARCA", "IVA, perceptions, retentions, and regional rules require local setup");
        Add("CL", "Chile", TaxRegimeKind.LocalConfigurationRequired, "Servicio de Impuestos Internos", "IVA and electronic tax document rules require local setup");
        Add("CO", "Colombia", TaxRegimeKind.LocalConfigurationRequired, "Dirección de Impuestos y Aduanas Nacionales", "IVA, consumption tax, withholding, and electronic invoicing require local setup");
        Add("NG", "Nigeria", TaxRegimeKind.LocalConfigurationRequired, "Federal Inland Revenue Service", "VAT, withholding, and state levies require local setup");
        Add("KE", "Kenya", TaxRegimeKind.LocalConfigurationRequired, "Kenya Revenue Authority", "VAT, excise, and eTIMS rules require local setup");
        Add("GH", "Ghana", TaxRegimeKind.LocalConfigurationRequired, "Ghana Revenue Authority", "VAT, levies, and electronic invoicing require local setup");
        Add("PK", "Pakistan", TaxRegimeKind.LocalConfigurationRequired, "Federal Board of Revenue and provincial authorities", "Sales tax on goods and services requires federal/provincial setup");
        Add("BD", "Bangladesh", TaxRegimeKind.LocalConfigurationRequired, "National Board of Revenue", "VAT, supplementary duty, and Mushak rules require local setup");
        Add("VN", "Vietnam", TaxRegimeKind.LocalConfigurationRequired, "General Department of Taxation", "VAT rates and electronic invoice rules require local setup");
        Add("IL", "Israel", TaxRegimeKind.LocalConfigurationRequired, "Israel Tax Authority", "VAT, withholding, and invoice allocation rules require local setup");

        Add("ZZ", "Other / Custom jurisdiction", TaxRegimeKind.LocalConfigurationRequired, "User-configured competent authority", "Custom tax rules require manual legal validation");
        return result;
    }
}

/// <summary>
/// One Arabian Gulf country's own tax law profile. The six Gulf
/// states share a GCC framework agreement, not a unified tax law:
/// each pack stands alone, is activated explicitly per company
/// (default off, see TaxSvc.SetTaxEnabled), and carries the law
/// details and official sources it was reviewed against. Kuwait's
/// Qayd XBRL financial-statement filing is a commerce filing duty,
/// separate from taxation, and is recorded as such.
/// </summary>
public sealed record GulfTaxLawProfile(
    string CountryCode,
    string CurrencyCode,
    string Authority,
    string NationalSystem,
    bool VatInForce,
    decimal? VatStandardRate,
    decimal? VatMandatoryThreshold,
    decimal? VatVoluntaryThreshold,
    string VatReturnPeriod,
    string EInvoicing,
    string Excise,
    string CorporateTax,
    string Withholding,
    string OtherLevies,
    string RecordRetention,
    string LawReferences,
    string OfficialSources,
    string ReviewedOn,
    string PackVersion = "2026.12.17")
{
    /// <summary>Official government source URLs of this country's own
    /// pack, split for display as clickable links. A pack update ships
    /// with the program update and replaces these values wholesale;
    /// company rules stay effective-dated and are never rewritten.</summary>
    public IReadOnlyList<string> OfficialSourceUrls =>
        OfficialSources.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public enum VatRegistrationObligation
{
    NoVatInForce,
    NotRequired,
    VoluntaryEligible,
    Mandatory
}

public static class GulfTaxLawCatalog
{
    public const string ReviewedOn = "2026-12-17";

    private static readonly ReadOnlyDictionary<string, GulfTaxLawProfile> Profiles =
        new ReadOnlyDictionary<string, GulfTaxLawProfile>(Build());

    public static IReadOnlyCollection<GulfTaxLawProfile> All =>
        Profiles.Values.OrderBy(x => x.CountryCode, StringComparer.Ordinal).ToArray();

    public static bool TryGet(string countryCode, out GulfTaxLawProfile profile)
    {
        if (Profiles.TryGetValue((countryCode ?? string.Empty).Trim().ToUpperInvariant(), out var found))
        {
            profile = found;
            return true;
        }

        profile = null!;
        return false;
    }

    /// <summary>
    /// Registration obligation from 12-month taxable supplies in the
    /// country's own currency. Kuwait and Qatar have no VAT in
    /// force, so no supplies value creates a VAT obligation there.
    /// Non-resident rules and expected-supplies tests still apply
    /// under each country's law and are not decided here.
    /// </summary>
    public static VatRegistrationObligation RegistrationObligation(
        string countryCode, decimal taxableSupplies12Months)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(taxableSupplies12Months, 0m);
        if (!TryGet(countryCode, out var profile) || !profile.VatInForce)
            return VatRegistrationObligation.NoVatInForce;
        if (profile.VatMandatoryThreshold is { } mandatory && taxableSupplies12Months > mandatory)
            return VatRegistrationObligation.Mandatory;
        if (profile.VatVoluntaryThreshold is { } voluntary && taxableSupplies12Months > voluntary)
            return VatRegistrationObligation.VoluntaryEligible;
        return VatRegistrationObligation.NotRequired;
    }

    /// <summary>
    /// True only when this country's own pack says VAT is in force.
    /// Kuwait and Qatar: false, so no VAT rule - however dated or
    /// named - may charge VAT there until an updated pack, reviewed
    /// against the official law, flips VatInForce. Saudi ZATCA/zakat
    /// concepts therefore can never leak into Kuwait.
    /// </summary>
    public static bool VatChargeable(string countryCode) =>
        !TryGet(countryCode, out var profile) || profile.VatInForce;

    private static Dictionary<string, GulfTaxLawProfile> Build()
    {
        var result = new Dictionary<string, GulfTaxLawProfile>(StringComparer.OrdinalIgnoreCase);

        void Add(GulfTaxLawProfile profile) => result.Add(profile.CountryCode, profile);

        Add(new GulfTaxLawProfile(
            "SA", "SAR",
            "Zakat, Tax and Customs Authority (ZATCA)",
            "Fatoora e-invoicing (Phase 1 generation, Phase 2 integration in waves)",
            true, 15m, 375000m, 187500m,
            "Monthly when annual taxable supplies exceed SAR 40,000,000; otherwise quarterly. Return and payment by the last day of the month following the tax period.",
            "ZATCA Fatoora: standard (B2B/B2G) invoices cleared, simplified (B2C) reported within 24 hours; UBL 2.1 XML, QR code, cryptographic stamp, ICV/PIH chain. Phase 2 waves by VAT revenue; Wave 24 (revenue above SAR 375,000 in 2022-2024) integrated by 2026-06-30; Wave 25 (above SAR 187,500 in 2022-2025) by 2027-02-01.",
            "Excise: 100% tobacco, energy drinks, electronic smoking devices and liquids; 50% carbonated and sweetened drinks, on the higher of retail price excl. VAT or the ZATCA standard price.",
            "Income tax 20% on the non-Saudi/non-GCC share of profit and on permanent establishments; 50-85% for oil and hydrocarbon production by capital invested. Zakat 2.5% of the zakat base on the Saudi/GCC share.",
            "Withholding on payments to non-residents: management fees 20%; royalties and other payments 15%; dividends, interest, rent, technical/consulting services, insurance and reinsurance premiums, air/sea freight and international telecom 5%. Treaty relief may reduce.",
            "Real estate transaction tax 5% on real-estate disposals (replaced VAT on real estate). Transfer pricing documentation for related-party transactions. Domestic minimum top-up tax announced from 2027-01-01 for groups with consolidated revenue of EUR 750,000,000 or more.",
            "VAT records at least 6 years; movable capital-asset records 11 years; immovable capital-asset records 15 years.",
            "VAT Law (Royal Decree M/113) and Implementing Regulation; Excise Tax Law (M/86); Income Tax Law (M/1); Zakat collection regulation; E-Invoicing Regulation and Fatoora specifications.",
            "https://zatca.gov.sa/en/RulesRegulations/VAT/Pages/About-VAT.aspx ; https://zatca.gov.sa/en/E-Invoicing/Pages/default.aspx",
            ReviewedOn));

        Add(new GulfTaxLawProfile(
            "AE", "AED",
            "Federal Tax Authority (FTA)",
            "Peppol PINT-AE e-invoicing through accredited service providers (5-corner model)",
            true, 5m, 375000m, 187500m,
            "Quarterly, or monthly when annual taxable supplies reach AED 150,000,000. Return and payment within 28 days after the tax period.",
            "Mandatory e-invoicing: revenue AED 50,000,000 or more from 2027-01-01; below that from 2027-07-01; government from 2027-10-01. B2C out of scope until a ministerial decision. Structured Peppol PINT-AE XML via accredited service providers; no direct FTA submission, QR or signature.",
            "Excise: 100% tobacco, electronic smoking devices and liquids, energy drinks. Sweetened drinks since 2026-01-01 by sugar tier per litre: AED 1.09 at 8g/100ml or more, AED 0.79 from 5g to under 8g, AED 0 below 5g or artificial sweeteners only (Cabinet Decision 197/2025). Monthly return by the 15th.",
            "Corporate tax 0% on taxable income up to AED 375,000 and 9% above (Federal Decree-Law 47/2022, for financial years starting on or after 2023-06-01); 0% on qualifying free-zone income; 15% domestic minimum top-up tax for large multinational groups from 2025.",
            "Withholding tax rate currently 0% on the classes listed in Article 45 of the Corporate Tax Law, subject to cabinet decision.",
            "Small business relief election where revenue does not exceed AED 3,000,000 (periods ending on or before 2026-12-31). Transfer pricing documentation where thresholds are met.",
            "VAT and excise records at least 5 years; corporate tax records 7 years.",
            "VAT Federal Decree-Law 8/2017; Excise Federal Decree-Law 7/2017 and Cabinet Decision 197/2025; Corporate Tax Federal Decree-Law 47/2022; Tax Procedures Federal Decree-Law 28/2022; e-invoicing Ministerial Decisions 243/2025 and 244/2025.",
            "https://tax.gov.ae/en/content/registration.for.vat.aspx ; https://mof.gov.ae/en/public-finance/tax/value-added-tax-vat/",
            ReviewedOn));

        Add(new GulfTaxLawProfile(
            "BH", "BHD",
            "National Bureau for Revenue (NBR)",
            "NBR portal filing; no mandatory structured e-invoicing regime published",
            true, 10m, 37500m, 18750m,
            "Monthly when annual taxable supplies exceed BHD 3,000,000; otherwise quarterly. Return and payment by the last day of the month following the tax period.",
            "No e-invoicing mandate, schema, platform or go-live date published as of the review date. Electronic invoices permitted without prior NBR approval since 2023-11-16; tax invoice content rules still apply and the invoice is due by the 15th day of the month after supply.",
            "Excise (Law 40/2017): 100% tobacco and energy drinks; 50% carbonated drinks, on the retail selling price excluding VAT and excise.",
            "No general corporate income tax. Oil and gas companies 46% of net profit. Domestic minimum top-up tax 15% for Bahraini entities of multinational groups with consolidated revenue of EUR 750,000,000 or more, financial years starting on or after 2025-01-01 (Decree-Law 11/2024). A proposed general corporate tax is not enacted law and is not applied.",
            "No general withholding tax on cross-border payments.",
            "No personal income tax.",
            "VAT records 5 years from the end of the tax period, extendable by the NBR by up to 5 more years (10-year retention is the safe default); real-estate records 15 years.",
            "VAT Decree-Law 48/2018 and Executive Regulations; Excise Law 40/2017; DMTT Decree-Law 11/2024.",
            "https://www.nbr.gov.bh/ ; https://www.bahrain.bh/new/en/business-vat_en.html",
            ReviewedOn));

        Add(new GulfTaxLawProfile(
            "KW", "KWD",
            "Ministry of Finance (tax); Ministry of Commerce and Industry (Qayd filing)",
            "Qayd XBRL financial-statement filing (commerce filing, separate from tax); MoF tax e-services",
            false, null, null, null,
            "No VAT return: VAT is not implemented in Kuwait and no VAT rate may be charged. No official VAT start date or rate is in force.",
            "No e-invoicing mandate, format or go-live date located. Separately, Qayd: electronic filing of audited IFRS financial statements in XBRL through qayd.moci.gov.kw, optional during 2026 and mandatory for all legal entities from 2027-01-01; listed/CMA entities also file XBRL disclosures through iFSAH. Qayd is a financial-statement filing duty, not a tax.",
            "No excise tax collected under an implemented Kuwaiti regime was verified in official sources; keep excise configurable and off pending Ministry of Finance implementing rules. Do not activate GCC 100%/50% rates for Kuwait.",
            "Income tax 15% on the net taxable income of foreign corporate bodies (Decree 3/1955 as amended by Law 2/2008). Domestic minimum top-up tax for large multinational groups under Decree-Law 157/2024 (15% minimum per Ministry of Finance budget presentation; scope details to confirm from the decree text).",
            "No general withholding-tax regime verified in official sources. A contract payment retention with a tax-clearance release process exists in MoF e-services; model it as configurable retention, not withholding tax, pending official rate/scope confirmation.",
            "KFAS contribution 1% of shareholding-company profits; National Labour Support Tax 2.5% of annual net profit for Kuwaiti companies listed on the stock exchange (Law 19/2000). No personal income tax.",
            "Record-retention period not verified in an official Kuwaiti text; confirm with the Ministry of Finance before applying a purge rule.",
            "Income Tax Decree 3/1955 as amended; Law 19/2000; Law 46/2006; Decree-Law 157/2024 (MNE/DMTT); Companies Law 1/2016 for Qayd filing penalties.",
            "https://www.mof.gov.kw/ ; https://qayd.moci.gov.kw/",
            ReviewedOn));

        Add(new GulfTaxLawProfile(
            "QA", "QAR",
            "General Tax Authority (GTA)",
            "Dhareeba portal for registration, returns and payment",
            false, null, null, null,
            "No VAT return: the GTA states Qatar has not applied VAT. No VAT rate may be charged and no official VAT start date is in force.",
            "Draft e-invoicing law and executive regulations approved by the Cabinet on 2026-05-06; no enacted law, format, scope or go-live date in official sources. Build invoice-data readiness only; no clearance or reporting connector yet.",
            "Excise in force since 2019-01-01 (Law 25/2018): 100% tobacco, energy drinks, alcohol and special-purpose goods; 50% carbonated drinks. Sweetened drinks moved to a tiered volumetric model on 2026-07-06 (Law 2/2026): low under 5g sugar/100ml, medium 5-7.99g, high 8g or more, taxed per litre on the medium/high tiers; take per-litre amounts from the GTA guide, not the old 50% rate.",
            "Income tax 10% on net income generated in Qatar on the foreign (non-Qatari/non-GCC) share; Qatari/GCC share exempt but filing still required. Oil and petrochemical activities at least 35%. Capital gains 10% (35% oil/petrochemical-linked). Pillar Two IIR and DMTT 15% for groups with consolidated revenue of EUR 750,000,000 or more, fiscal years from 2025-01-01 (Law 22/2024).",
            "Withholding 5% on payments to non-residents without a permanent establishment for services or rights used in Qatar, royalties, technical fees and interest (exemptions apply). Withholding forms filed online through Dhareeba (Circular 5/2021).",
            "Register through Dhareeba within 60 days of commercial registration or first income; annual return within 4 months after fiscal year-end. No personal income tax on salaries.",
            "Accounting records 10 years following the year they relate to (Executive Regulations, Cabinet Decision 39/2019, Article 36).",
            "Income Tax Law 24/2018 and Executive Regulations (Cabinet Decision 39/2019); Excise Tax Law 25/2018 as amended by Law 2/2026; Law 22/2024 (global minimum tax).",
            "https://gta.gov.qa/en/investors-guide ; https://gta.gov.qa/en/global-minimum",
            ReviewedOn));

        Add(new GulfTaxLawProfile(
            "OM", "OMR",
            "Oman Tax Authority",
            "Fawtara e-invoicing (Peppol five-corner, PINT OM) through accredited service providers",
            true, 5m, 38500m, 19250m,
            "Quarterly tax periods; return and payment within 30 days after the period ends.",
            "Fawtara: pilot with selected large taxpayers from August 2026; mandatory 2027-04-01 for taxable persons with annual supplies above OMR 5,000,000 and 2027-10-01 for all other taxable persons (Decision 189/2026 amending the VAT Executive Regulations). Peppol five-corner model with tax-data reporting to the Tax Authority; no direct submission.",
            "Excise since 2019-06-15: 100% tobacco, energy drinks, alcohol, pork products, electronic smoking devices and liquids; 50% carbonated and sugar-sweetened drinks.",
            "Corporate income tax 15% of taxable income; 3% for qualifying small enterprises meeting capital, income, employee and ownership conditions; 55% on petroleum income. Personal income tax on high individual income starts 2028-01-01 and is not a company tax.",
            "Withholding 10% of gross on royalties, research and development, software, management fees and service fees paid to non-residents without a permanent establishment; dividends and interest withholding suspended. Treaty relief may apply.",
            "Domestic minimum top-up tax for large multinational groups from 2025.",
            "Tax records 10 years following the end of the tax year of filing; real-estate records 15 years.",
            "VAT Law Royal Decree 121/2020 and Executive Regulations (Decision 53/2021, e-invoicing amendment Decision 189/2026); Income Tax Law Royal Decree 28/2009 as amended; Excise Tax Law Royal Decree 23/2019.",
            "https://tms.taxoman.gov.om/portal/tax-rate ; https://www.taxoman.gov.om/",
            ReviewedOn));

        return result;
    }
}

/// <summary>Distinct VAT treatments (Ultimate 11.20): zero-rated is
/// inside the taxable base at amount zero; exempt and out-of-scope
/// are outside it. They are never collapsed into one "0%" because
/// returns and input-tax recovery treat them differently.</summary>
public enum TaxTreatment
{
    Standard,
    ZeroRated,
    Exempt,
    OutOfScope
}

public enum TaxRoundingLevel
{
    Line,
    Document
}

public sealed record TaxComponentDefinition(
    string Code,
    decimal Rate,
    bool IsCompound = false,
    bool IsRecoverable = true,
    string Name = "",
    TaxTreatment Treatment = TaxTreatment.Standard);

/// <summary>One document line for the central calculator: entered
/// amount before discount, absolute discount, and every tax applied
/// to the line in declared order (Ultimate 11.19/11.20).</summary>
public sealed record TaxLineInput(
    decimal Amount,
    decimal Discount,
    IReadOnlyList<TaxComponentDefinition> Components);

/// <summary>Statement row naming one tax: name, code, rate,
/// treatment, taxable base and amount (Ultimate 11.21).</summary>
public sealed record TaxStatementEntry(
    string Code,
    string Name,
    decimal Rate,
    TaxTreatment Treatment,
    decimal TaxableBase,
    decimal Amount,
    bool IsRecoverable);

public sealed record TaxDocumentResult(
    decimal SubtotalBeforeTax,
    decimal DiscountTotal,
    decimal TaxTotal,
    decimal GrandTotal,
    decimal RoundingDifference,
    IReadOnlyList<TaxStatementEntry> Statement);

public sealed record TaxComponentAmount(
    string Code,
    decimal Rate,
    decimal TaxableBase,
    decimal Amount,
    bool IsRecoverable);

public sealed record TaxCalculationResult(
    decimal TaxableBase,
    decimal TotalTax,
    decimal GrossTotal,
    IReadOnlyList<TaxComponentAmount> Components);

public static class TaxCalculator
{
    public static TaxCalculationResult Calculate(
        decimal amount,
        IReadOnlyList<TaxComponentDefinition> components,
        bool taxInclusive,
        int currencyPrecision = 2)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(amount, 0m);
        ArgumentNullException.ThrowIfNull(components);
        if (currencyPrecision is < 0 or > 6) throw new ArgumentOutOfRangeException(nameof(currencyPrecision));
        if (components.Any(x => string.IsNullOrWhiteSpace(x.Code) || x.Rate < 0m || x.Rate > 100000m))
            throw new ArgumentException("Tax components require a code and a valid non-negative rate.", nameof(components));

        var factor = 1m;
        var accumulatedFactorTax = 0m;
        foreach (var component in components)
        {
            var componentBaseFactor = component.IsCompound ? 1m + accumulatedFactorTax : 1m;
            var taxFactor = componentBaseFactor * component.Rate / 100m;
            accumulatedFactorTax += taxFactor;
        }
        factor += accumulatedFactorTax;

        var taxableBase = taxInclusive && components.Count > 0 ? amount / factor : amount;
        var componentResults = new List<TaxComponentAmount>(components.Count);
        var accumulatedTax = 0m;

        foreach (var component in components)
        {
            var componentBase = component.IsCompound ? taxableBase + accumulatedTax : taxableBase;
            var rawTax = componentBase * component.Rate / 100m;
            var roundedTax = decimal.Round(rawTax, currencyPrecision, MidpointRounding.AwayFromZero);
            componentResults.Add(new TaxComponentAmount(
                component.Code,
                component.Rate,
                decimal.Round(componentBase, currencyPrecision, MidpointRounding.AwayFromZero),
                roundedTax,
                component.IsRecoverable));
            accumulatedTax += roundedTax;
        }

        var totalTax = componentResults.Sum(x => x.Amount);
        var roundedBase = decimal.Round(taxableBase, currencyPrecision, MidpointRounding.AwayFromZero);
        var gross = taxInclusive
            ? decimal.Round(amount, currencyPrecision, MidpointRounding.AwayFromZero)
            : decimal.Round(roundedBase + totalTax, currencyPrecision, MidpointRounding.AwayFromZero);

        return new TaxCalculationResult(roundedBase, totalTax, gross, componentResults.AsReadOnly());
    }

    /// <summary>
    /// Central document calculation (Ultimate 11.20): every tax on
    /// every line, inclusive or exclusive, discount before or after
    /// tax, rounding per line or per document. The statement names
    /// each tax with its rate, treatment, base and amount, and any
    /// line-vs-document rounding difference is declared, never
    /// silently absorbed. Invoice, POS and returns share this one
    /// engine; no parallel calculation may restate it.
    /// </summary>
    public static TaxDocumentResult CalculateDocument(
        IReadOnlyList<TaxLineInput> lines,
        bool taxInclusive,
        bool discountBeforeTax,
        TaxRoundingLevel rounding,
        int currencyPrecision = 2)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (currencyPrecision is < 0 or > 6) throw new ArgumentOutOfRangeException(nameof(currencyPrecision));

        decimal Round(decimal value) =>
            decimal.Round(value, currencyPrecision, MidpointRounding.AwayFromZero);

        var rawByKey = new Dictionary<string, (TaxComponentDefinition Def, decimal Base, decimal Raw, decimal LineRounded)>();
        var order = new List<string>();
        var subtotal = 0m;
        var discountTotal = 0m;
        var enteredTotal = 0m;

        foreach (var line in lines)
        {
            ArgumentNullException.ThrowIfNull(line.Components);
            if (line.Amount < 0m || line.Discount < 0m || line.Discount > line.Amount)
                throw new ArgumentException("Tax line amount/discount out of range.", nameof(lines));
            foreach (var component in line.Components)
            {
                if (string.IsNullOrWhiteSpace(component.Code) || component.Rate < 0m)
                    throw new ArgumentException("Tax components require a code and a non-negative rate.", nameof(lines));
                if (component.Treatment != TaxTreatment.Standard && component.Rate != 0m)
                    throw new ArgumentException(
                        "Zero-rated, exempt and out-of-scope taxes must carry rate 0.", nameof(lines));
            }

            discountTotal += line.Discount;
            var entered = discountBeforeTax ? line.Amount - line.Discount : line.Amount;
            enteredTotal += entered;

            // Inclusive extraction uses standard components only;
            // exempt/out-of-scope never enter the factor.
            var accumulatedFactorTax = 0m;
            foreach (var component in line.Components)
            {
                if (component.Treatment != TaxTreatment.Standard) continue;
                var baseFactor = component.IsCompound ? 1m + accumulatedFactorTax : 1m;
                accumulatedFactorTax += baseFactor * component.Rate / 100m;
            }
            var netBase = taxInclusive && accumulatedFactorTax > 0m
                ? entered / (1m + accumulatedFactorTax)
                : entered;
            subtotal += netBase;

            var accumulatedTax = 0m;
            foreach (var component in line.Components)
            {
                var componentBase = component.Treatment == TaxTreatment.Standard && component.IsCompound
                    ? netBase + accumulatedTax
                    : netBase;
                var raw = component.Treatment == TaxTreatment.Standard
                    ? componentBase * component.Rate / 100m
                    : 0m;
                accumulatedTax += raw;

                var key = string.Join("|", component.Code, component.Name,
                    component.Rate.ToString(CultureInfo.InvariantCulture),
                    component.Treatment, component.IsRecoverable);
                if (!rawByKey.TryGetValue(key, out var entry))
                {
                    entry = (component, 0m, 0m, 0m);
                    order.Add(key);
                }
                rawByKey[key] = (entry.Def, entry.Base + componentBase,
                    entry.Raw + raw, entry.LineRounded + Round(raw));
            }
        }

        var statement = new List<TaxStatementEntry>(order.Count);
        var taxTotal = 0m;
        var lineRoundedTotal = 0m;
        var documentRoundedTotal = 0m;
        foreach (var key in order)
        {
            var entry = rawByKey[key];
            var documentAmount = Round(entry.Raw);
            var amount = rounding == TaxRoundingLevel.Document ? documentAmount : entry.LineRounded;
            taxTotal += amount;
            lineRoundedTotal += entry.LineRounded;
            documentRoundedTotal += documentAmount;
            statement.Add(new TaxStatementEntry(
                entry.Def.Code,
                string.IsNullOrWhiteSpace(entry.Def.Name) ? entry.Def.Code : entry.Def.Name,
                entry.Def.Rate,
                entry.Def.Treatment,
                Round(entry.Base),
                amount,
                entry.Def.IsRecoverable));
        }

        var grand = (taxInclusive ? enteredTotal : enteredTotal + taxTotal)
            - (discountBeforeTax ? 0m : discountTotal);
        return new TaxDocumentResult(
            Round(subtotal),
            Round(discountTotal),
            taxTotal,
            Round(grand),
            documentRoundedTotal - lineRoundedTotal,
            statement.AsReadOnly());
    }
}
