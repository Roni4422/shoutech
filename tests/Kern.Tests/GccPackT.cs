using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class GccPackTests
{
    [Theory]
    [InlineData("SA", "SAR")]
    [InlineData("AE", "AED")]
    [InlineData("KW", "KWD")]
    [InlineData("QA", "QAR")]
    [InlineData("BH", "BHD")]
    [InlineData("OM", "OMR")]
    public void Catalog_ContainsEachGccCountryAndCurrency(string countryCode, string currencyCode)
    {
        Assert.True(TaxCountryPackCatalog.TryGetGccPack(countryCode, out var pack));
        Assert.Equal(countryCode, pack.CountryCode);
        Assert.Equal(currencyCode, pack.CurrencyCode);
        Assert.NotEmpty(pack.Regimes);
        Assert.NotEmpty(pack.OfficialSources);
        Assert.NotEmpty(pack.LegalInstruments);
        Assert.All(pack.LegalInstruments, x => Assert.StartsWith(countryCode + "-", x.InstrumentId));
    }

    [Fact]
    public void TaxIsNeverEnabledByCountrySelection()
    {
        Assert.False(GccPackCatalog.IsTaxEnabledByDefault);
    }

    [Fact]
    public void KuwaitDoesNotExposeVatAsAnActiveRegime()
    {
        Assert.True(GccPackCatalog.TryGet("KW", out var pack));
        Assert.DoesNotContain(pack.Regimes, x => x.Code == "VAT");
    }

    [Fact]
    public void QatarVatRemainsGatedUntilAnEnactedRegimeExists()
    {
        Assert.True(GccPackCatalog.TryGet("QA", out var pack));
        Assert.Equal(GccCapabilityState.NeedsOfficialSpecification, pack.Regimes.Single(x => x.Code == "VAT").State);
    }

    [Fact]
    public void QatarPackDoesNotTreatDraftEInvoicingAsProductionReady()
    {
        Assert.True(GccPackCatalog.TryGet("QA", out var pack));
        Assert.Equal(GccCapabilityState.NeedsOfficialSpecification, pack.EInvoiceState);
    }

    [Fact]
    public void KuwaitKeepsQaydSeparateFromTaxEInvoicing()
    {
        Assert.True(GccPackCatalog.TryGet("KW", out var pack));
        Assert.Contains("Qayd is financial-statement filing", pack.EInvoiceModel);
        Assert.Equal(GccCapabilityState.NeedsOfficialSpecification, pack.FinancialFilingState);
    }

    [Fact]
    public void NationalLegalInstrumentsAreNotSharedAcrossCountries()
    {
        var all = GccPackCatalog.All.SelectMany(x => x.LegalInstruments).ToArray();
        Assert.Equal(all.Length, all.Select(x => x.InstrumentId).Distinct().Count());
        Assert.All(GccPackCatalog.All, pack =>
            Assert.All(pack.LegalInstruments, instrument =>
                Assert.StartsWith(pack.CountryCode + "-", instrument.InstrumentId)));
    }

    [Fact]
    public void SaudiZakatRegulationHasItsOwnEffectiveScope()
    {
        Assert.True(GccPackCatalog.TryGet("SA", out var pack));
        var instrument = Assert.Single(pack.LegalInstruments.Where(x => x.InstrumentId == "SA-ZAKAT-1007-1445"));
        Assert.Equal("Financial years starting after 2024-01-01", instrument.EffectiveDate);
    }

    [Fact]
    public void Uae2026VatAmendmentIsRecordedSeparately()
    {
        Assert.True(GccPackCatalog.TryGet("AE", out var pack));
        Assert.Contains(pack.LegalInstruments, x => x.InstrumentId == "AE-VAT-CD-52-2017" && x.EffectiveDate == "2026-10-01");
    }

    [Fact]
    public void KuwaitQaydIsNotClassifiedAsTaxEInvoicing()
    {
        Assert.True(GccPackCatalog.TryGet("KW", out var pack));
        var qayd = Assert.Single(pack.LegalInstruments.Where(x => x.InstrumentId == "KW-QAYD-XBRL"));
        Assert.Equal(GccLegalSourceState.PrimaryTextReviewRequired, qayd.SourceState);
    }

    [Fact]
    public void QatarDomesticVatRemainsBlocked()
    {
        Assert.True(GccPackCatalog.TryGet("QA", out var pack));
        var vat = Assert.Single(pack.LegalInstruments.Where(x => x.InstrumentId == "QA-VAT-NOT-ENACTED"));
        Assert.Equal(GccLegalSourceState.PrimaryTextReviewRequired, vat.SourceState);
        Assert.Equal(GccCapabilityState.NeedsOfficialSpecification, pack.Regimes.Single(x => x.Code == "VAT").State);
    }

    [Fact]
    public void BahrainDmttHasAnOfficialGazetteSource()
    {
        Assert.True(GccPackCatalog.TryGet("BH", out var pack));
        var dmtt = Assert.Single(pack.LegalInstruments.Where(x => x.InstrumentId == "BH-DMTT-DL11-2024"));
        Assert.Contains("legalaffairs.gov.bh", dmtt.OfficialSourceUrl);
    }

    [Fact]
    public void Oman2026TopUpTaxAmendmentIsRecorded()
    {
        Assert.True(GccPackCatalog.TryGet("OM", out var pack));
        Assert.Contains(pack.LegalInstruments, x => x.InstrumentId == "OM-DMTT-RD101-2026");
    }

}
