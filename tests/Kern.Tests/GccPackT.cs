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
    public void EveryRegimeRemainsUnderDevelopmentUntilCountryReleaseGatesPass()
    {
        Assert.All(GccPackCatalog.All.SelectMany(x => x.Regimes),
            regime => Assert.Equal(GccCapabilityState.InDevelopment, regime.State));
    }
}
