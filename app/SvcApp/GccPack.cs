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

public enum GccLegalSourceState
{
    OfficialLawListed,
    OfficialRegulationListed,
    OfficialGuidance,
    PrimaryTextReviewRequired
}

public sealed record GccLegalInstrument(
    string InstrumentId,
    string Title,
    string InstrumentType,
    string Authority,
    string OfficialSourceUrl,
    string PublicationDate,
    string EffectiveDate,
    GccLegalSourceState SourceState,
    string ScopeNote);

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
    IReadOnlyList<string> OfficialSources)
{
    public IReadOnlyList<GccLegalInstrument> LegalInstruments { get; init; } = Array.Empty<GccLegalInstrument>();
}


internal static class GccPackFactory
{
    internal static GccCountryPack Pack(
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

    internal static GccRegime Regime(string code, string name, string applicability, GccCapabilityState state = GccCapabilityState.InDevelopment)
        => new(code, name, state, applicability);

    internal static GccCountryPack WithLegalInstruments(
        GccCountryPack pack,
        params GccLegalInstrument[] instruments)
        => pack with { LegalInstruments = Array.AsReadOnly(instruments.ToArray()) };

    internal static GccLegalInstrument Instrument(
        string id,
        string title,
        string type,
        string authority,
        string sourceUrl,
        string publicationDate,
        string effectiveDate,
        GccLegalSourceState sourceState,
        string scopeNote)
        => new(id, title, type, authority, sourceUrl, publicationDate, effectiveDate, sourceState, scopeNote);
}

public static class GccPackCatalog
{
    private static readonly IReadOnlyDictionary<string, GccCountryPack> Packs =
        new ReadOnlyDictionary<string, GccCountryPack>(
            new Dictionary<string, GccCountryPack>(StringComparer.OrdinalIgnoreCase)
            {
                ["SA"] = Gcc.SaudiArabia.SaudiArabiaPack.Create(),
                ["AE"] = Gcc.UnitedArabEmirates.UnitedArabEmiratesPack.Create(),
                ["KW"] = Gcc.Kuwait.KuwaitPack.Create(),
                ["QA"] = Gcc.Qatar.QatarPack.Create(),
                ["BH"] = Gcc.Bahrain.BahrainPack.Create(),
                ["OM"] = Gcc.Oman.OmanPack.Create()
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

    private static GccRegime Regime(string code, string name, string applicability, GccCapabilityState state = GccCapabilityState.InDevelopment)
        => new(code, name, state, applicability);
}
