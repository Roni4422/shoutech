using System.Collections.Generic;
using System.Linq;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class TaxEngineTests
{
    [Theory]
    [InlineData("SA")]
    [InlineData("JO")]
    [InlineData("EG")]
    [InlineData("KW")]
    [InlineData("AE")]
    [InlineData("QA")]
    [InlineData("BH")]
    [InlineData("OM")]
    [InlineData("SY")]
    [InlineData("IQ")]
    [InlineData("LB")]
    [InlineData("US")]
    [InlineData("DE")]
    [InlineData("FR")]
    [InlineData("GB")]
    [InlineData("TR")]
    [InlineData("ZZ")]
    public void CountryCatalog_ContainsRequestedJurisdictions(string code)
    {
        Assert.True(TaxCountryPackCatalog.TryGet(code, out var pack));
        Assert.Equal(code, pack.CountryCode);
    }

    [Fact]
    public void CountryCatalog_ContainsAllEuMemberStates()
    {
        string[] euCodes =
        {
            "AT", "BE", "BG", "HR", "CY", "CZ", "DK", "EE", "FI",
            "FR", "DE", "GR", "HU", "IE", "IT", "LV", "LT", "LU",
            "MT", "NL", "PL", "PT", "RO", "SK", "SI", "ES", "SE"
        };

        foreach (var code in euCodes)
            Assert.True(TaxCountryPackCatalog.TryGet(code, out _), $"Missing EU jurisdiction {code}.");
    }

    [Theory]
    [InlineData("SA")]
    [InlineData("JO")]
    [InlineData("EG")]
    [InlineData("KW")]
    [InlineData("AE")]
    [InlineData("QA")]
    [InlineData("BH")]
    [InlineData("OM")]
    [InlineData("SY")]
    [InlineData("IQ")]
    [InlineData("LB")]
    [InlineData("US")]
    [InlineData("DE")]
    [InlineData("FR")]
    [InlineData("GB")]
    [InlineData("TR")]
    [InlineData("CA")]
    [InlineData("AU")]
    [InlineData("IN")]
    [InlineData("BR")]
    [InlineData("ZZ")]
    public void CountryPackCatalog_IncludesRequestedAndAdditionalJurisdictions(string countryCode)
    {
        Assert.True(TaxCountryPackCatalog.TryGet(countryCode, out var pack));
        Assert.Equal(countryCode, pack.CountryCode);
    }

    [Theory]
    [InlineData("SA", 15d)]
    [InlineData("JO", 16d)]
    [InlineData("EG", 14d)]
    [InlineData("AE", 5d)]
    [InlineData("BH", 10d)]
    [InlineData("OM", 5d)]
    [InlineData("LB", 11d)]
    [InlineData("GB", 20d)]
    [InlineData("TR", 20d)]
    [InlineData("DE", 19d)]
    [InlineData("FR", 20d)]
    [InlineData("HU", 27d)]
    [InlineData("FI", 25.5d)]
    public void CountryTaxPack_SeedsSourcedStandardRate(string countryCode, double expectedRate)
    {
        var rules = TaxCountryPackCatalog.GetInitialRules(countryCode);
        var standard = rules.Single(x => x.IsDefault);

        Assert.Equal((decimal)expectedRate, standard.Rate);
        Assert.False(string.IsNullOrWhiteSpace(standard.SourceUrl));
        Assert.Contains(rules, x => x.Treatment == "ZeroRated" && x.Rate == 0m);
        Assert.Contains(rules, x => x.Treatment == "Exempt" && x.Rate == 0m);
    }

    [Theory]
    [InlineData("US")]
    [InlineData("KW")]
    [InlineData("QA")]
    [InlineData("SY")]
    [InlineData("IQ")]
    [InlineData("ZZ")]
    public void CountryTaxPack_DoesNotInventUniversalRateForLocalSystems(string countryCode)
    {
        Assert.Empty(TaxCountryPackCatalog.GetInitialRules(countryCode));
    }

    [Fact]
    public void TaxCalculator_ExclusiveTax_ComputesTaxAndGross()
    {
        var result = TaxCalculator.Calculate(
            100m,
            new List<TaxComponentDefinition> { new("VAT", 15m) },
            taxInclusive: false);

        Assert.Equal(100m, result.TaxableBase);
        Assert.Equal(15m, result.TotalTax);
        Assert.Equal(115m, result.GrossTotal);
        Assert.Equal(15m, result.Components[0].Amount);
    }

    [Fact]
    public void TaxCalculator_InclusiveTax_ExtractsTaxFromGross()
    {
        var result = TaxCalculator.Calculate(
            115m,
            new List<TaxComponentDefinition> { new("VAT", 15m) },
            taxInclusive: true);

        Assert.Equal(100m, result.TaxableBase);
        Assert.Equal(15m, result.TotalTax);
        Assert.Equal(115m, result.GrossTotal);
    }

    [Fact]
    public void TaxCalculator_CompoundTax_UsesPriorTaxInNextBase()
    {
        var result = TaxCalculator.Calculate(
            100m,
            new List<TaxComponentDefinition>
            {
                new("A", 10m),
                new("B", 5m, IsCompound: true)
            },
            taxInclusive: false);

        Assert.Equal(10m, result.Components[0].Amount);
        Assert.Equal(5.5m, result.Components[1].Amount);
        Assert.Equal(15.5m, result.TotalTax);
        Assert.Equal(115.5m, result.GrossTotal);
    }

    [Fact]
    public void TaxCalculator_ZeroRate_ProducesNoTax()
    {
        var result = TaxCalculator.Calculate(
            125m,
            new List<TaxComponentDefinition> { new("ZERO", 0m) },
            taxInclusive: false);

        Assert.Equal(0m, result.TotalTax);
        Assert.Equal(125m, result.GrossTotal);
    }

    [Fact]
    public void TaxCalculator_RejectsNegativeRates()
    {
        Assert.Throws<System.ArgumentException>(() =>
            TaxCalculator.Calculate(
                100m,
                new List<TaxComponentDefinition> { new("INVALID", -1m) },
                taxInclusive: false));
    }
    [Fact]
    public void TaxCalculator_RejectsNegativeAmounts()
    {
        Assert.Throws<System.ArgumentOutOfRangeException>(() =>
            TaxCalculator.Calculate(
                -0.01m,
                new List<TaxComponentDefinition> { new("VAT", 15m) },
                taxInclusive: false));
    }

    [Fact]
    public void TaxCalculator_RejectsNullComponents()
    {
        Assert.Throws<System.ArgumentNullException>(() =>
            TaxCalculator.Calculate(100m, null!, taxInclusive: false));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(7)]
    public void TaxCalculator_RejectsUnsupportedCurrencyPrecision(int precision)
    {
        Assert.Throws<System.ArgumentOutOfRangeException>(() =>
            TaxCalculator.Calculate(
                100m,
                new List<TaxComponentDefinition> { new("VAT", 15m) },
                taxInclusive: false,
                currencyPrecision: precision));
    }

    [Theory]
    [InlineData("SA", 15d, 375000d)]
    [InlineData("AE", 5d, 375000d)]
    [InlineData("BH", 10d, 37500d)]
    [InlineData("OM", 5d, 38500d)]
    public void GulfLawProfile_VatCountriesCarryRateAndThreshold(string code, double rate, double threshold)
    {
        Assert.True(GulfTaxLawCatalog.TryGet(code, out var law));
        Assert.True(law.VatInForce);
        Assert.Equal((decimal)rate, law.VatStandardRate);
        Assert.Equal((decimal)threshold, law.VatMandatoryThreshold);
        Assert.False(string.IsNullOrWhiteSpace(law.OfficialSources));
        Assert.Equal(VatRegistrationObligation.Mandatory,
            GulfTaxLawCatalog.RegistrationObligation(code, (decimal)threshold + 1m));
    }

    [Theory]
    [InlineData("KW")]
    [InlineData("QA")]
    public void GulfLawProfile_NoVatCountriesChargeNoVat(string code)
    {
        Assert.True(GulfTaxLawCatalog.TryGet(code, out var law));
        Assert.False(law.VatInForce);
        Assert.Null(law.VatStandardRate);
        Assert.Empty(TaxCountryPackCatalog.GetInitialRules(code));
        Assert.Equal(VatRegistrationObligation.NoVatInForce,
            GulfTaxLawCatalog.RegistrationObligation(code, 100000000m));
    }

    [Fact]
    public void GulfLawCatalog_HasSixIndependentCountryPacks()
    {
        Assert.Equal(6, GulfTaxLawCatalog.All.Count);
        Assert.True(GulfTaxLawCatalog.TryGet("KW", out var kw));
        Assert.Contains("Qayd", kw.NationalSystem);
        Assert.Contains("separate from tax", kw.NationalSystem);
        Assert.Contains("Qayd", kw.EInvoicing);
        Assert.True(GulfTaxLawCatalog.TryGet("SA", out var sa));
        Assert.Contains("Fatoora", sa.NationalSystem);
    }

    [Fact]
    public void KuwaitPack_HasNoSaudiZakatOrZatca_AndCarriesOfficialSources()
    {
        Assert.True(GulfTaxLawCatalog.TryGet("KW", out var kw));
        Assert.False(GulfTaxLawCatalog.VatChargeable("KW"));
        Assert.False(GulfTaxLawCatalog.VatChargeable("QA"));
        Assert.True(GulfTaxLawCatalog.VatChargeable("SA"));
        var kwText = string.Join(" ", kw.Authority, kw.NationalSystem, kw.EInvoicing,
            kw.CorporateTax, kw.Withholding, kw.OtherLevies);
        Assert.DoesNotContain("ZATCA", kwText);
        Assert.DoesNotContain("zakat", kwText, System.StringComparison.OrdinalIgnoreCase);
        Assert.True(TaxCountryPackCatalog.TryGet("KW", out var pack));
        Assert.DoesNotContain("zakat", pack.RuleDataStatus, System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains(kw.OfficialSourceUrls, url => url.Contains("mof.gov.kw"));
        Assert.Contains(kw.OfficialSourceUrls, url => url.Contains("qayd.moci.gov.kw"));
        Assert.False(string.IsNullOrWhiteSpace(kw.PackVersion));
        Assert.False(string.IsNullOrWhiteSpace(kw.ReviewedOn));
        foreach (var law in GulfTaxLawCatalog.All)
            Assert.All(law.OfficialSourceUrls, url =>
                Assert.StartsWith("https://", url));
    }

    [Fact]
    public void QaydXbrl_BalancedStatementsProduceTaggedInstance()
    {
        var bs = new List<IReadOnlyDictionary<string, object?>>
        {
            new Dictionary<string, object?> { ["Type"] = "ASSET", ["Amount"] = 1000m },
            new Dictionary<string, object?> { ["Type"] = "LIABILITY", ["Amount"] = 400m },
            new Dictionary<string, object?> { ["Type"] = "EQUITY", ["Amount"] = 600m }
        };
        var income = new List<IReadOnlyDictionary<string, object?>>
        {
            new Dictionary<string, object?> { ["Type"] = "REVENUE", ["Amount"] = 500m },
            new Dictionary<string, object?> { ["Type"] = "EXPENSE", ["Amount"] = 300m }
        };
        var result = QaydXbrl.Build("123456", "KWD",
            new System.DateTime(2026, 1, 1), new System.DateTime(2026, 12, 31), bs, income);
        Assert.Empty(result.Issues);
        Assert.Contains("ifrs-full:Assets", result.Xml);
        Assert.Contains("iso4217:KWD", result.Xml);
        Assert.Contains(">200.000</ifrs-full:ProfitLoss>", result.Xml);
        Assert.Contains(">300.000</ifrs-full:Expenses>", result.Xml);
        System.Xml.Linq.XDocument.Parse(result.Xml);
    }

    [Fact]
    public void QaydXbrl_UnbalancedStatementsAreFlagged()
    {
        var bs = new List<IReadOnlyDictionary<string, object?>>
        {
            new Dictionary<string, object?> { ["Type"] = "ASSET", ["Amount"] = 1000m },
            new Dictionary<string, object?> { ["Type"] = "EQUITY", ["Amount"] = 600m }
        };
        var result = QaydXbrl.Build("123456", "KWD",
            new System.DateTime(2026, 1, 1), new System.DateTime(2026, 12, 31),
            bs, new List<IReadOnlyDictionary<string, object?>>());
        Assert.NotEmpty(result.Issues);
    }

    // ---- Ultimate 11.19-11.21: central document calculator ----

    [Fact]
    public void CalculateDocument_TwoTaxesOneLine_NamesEachWithBaseAndAmount()
    {
        var result = TaxCalculator.CalculateDocument(
            new List<TaxLineInput>
            {
                new(1000m, 100m, new List<TaxComponentDefinition>
                {
                    new("VAT15", 15m, Name: "Value Added Tax"),
                    new("EXC5", 5m, IsCompound: true, Name: "Excise")
                })
            },
            taxInclusive: false, discountBeforeTax: true, TaxRoundingLevel.Line);

        Assert.Equal(900m, result.SubtotalBeforeTax);
        Assert.Equal(186.75m, result.TaxTotal);
        Assert.Equal(1086.75m, result.GrandTotal);
        Assert.Equal(2, result.Statement.Count);
        Assert.Equal("Value Added Tax", result.Statement[0].Name);
        Assert.Equal(900m, result.Statement[0].TaxableBase);
        Assert.Equal(135m, result.Statement[0].Amount);
        Assert.Equal("Excise", result.Statement[1].Name);
        Assert.Equal(1035m, result.Statement[1].TaxableBase);
        Assert.Equal(51.75m, result.Statement[1].Amount);
    }

    [Fact]
    public void CalculateDocument_Inclusive_ExtractsTaxFromEnteredPrice()
    {
        var result = TaxCalculator.CalculateDocument(
            new List<TaxLineInput>
            {
                new(1150m, 0m, new List<TaxComponentDefinition> { new("VAT15", 15m, Name: "VAT") })
            },
            taxInclusive: true, discountBeforeTax: true, TaxRoundingLevel.Line);

        Assert.Equal(1000m, result.SubtotalBeforeTax);
        Assert.Equal(150m, result.TaxTotal);
        Assert.Equal(1150m, result.GrandTotal);
    }

    [Fact]
    public void CalculateDocument_DiscountAfterTax_TaxesPreDiscountBase()
    {
        var lines = new List<TaxLineInput>
        {
            new(1000m, 100m, new List<TaxComponentDefinition> { new("VAT15", 15m, Name: "VAT") })
        };
        var after = TaxCalculator.CalculateDocument(lines, false, false, TaxRoundingLevel.Line);
        var before = TaxCalculator.CalculateDocument(lines, false, true, TaxRoundingLevel.Line);

        Assert.Equal(150m, after.TaxTotal);
        Assert.Equal(1050m, after.GrandTotal);
        Assert.Equal(135m, before.TaxTotal);
        Assert.Equal(1035m, before.GrandTotal);
    }

    [Fact]
    public void CalculateDocument_ExemptZeroOutOfScope_StayDistinct()
    {
        var result = TaxCalculator.CalculateDocument(
            new List<TaxLineInput>
            {
                new(500m, 0m, new List<TaxComponentDefinition>
                    { new("EXM", 0m, Name: "Exempt", Treatment: TaxTreatment.Exempt) }),
                new(300m, 0m, new List<TaxComponentDefinition>
                    { new("ZRO", 0m, Name: "Zero rated", Treatment: TaxTreatment.ZeroRated) }),
                new(200m, 0m, new List<TaxComponentDefinition>
                    { new("OUT", 0m, Name: "Out of scope", Treatment: TaxTreatment.OutOfScope) }),
                new(1000m, 0m, new List<TaxComponentDefinition> { new("VAT10", 10m, Name: "VAT") })
            },
            taxInclusive: false, discountBeforeTax: true, TaxRoundingLevel.Line);

        Assert.Equal(100m, result.TaxTotal);
        Assert.Equal(2100m, result.GrandTotal);
        Assert.Equal(4, result.Statement.Count);
        Assert.Contains(result.Statement, e => e.Treatment == TaxTreatment.Exempt && e.TaxableBase == 500m && e.Amount == 0m);
        Assert.Contains(result.Statement, e => e.Treatment == TaxTreatment.ZeroRated && e.TaxableBase == 300m && e.Amount == 0m);
        Assert.Contains(result.Statement, e => e.Treatment == TaxTreatment.OutOfScope && e.TaxableBase == 200m && e.Amount == 0m);
        Assert.Contains(result.Statement, e => e.Treatment == TaxTreatment.Standard && e.Amount == 100m);
    }

    [Fact]
    public void CalculateDocument_DocumentRounding_DeclaresDifferenceFromLineRounding()
    {
        var lines = new List<TaxLineInput>
        {
            new(0.15m, 0m, new List<TaxComponentDefinition> { new("VAT10", 10m, Name: "VAT") }),
            new(0.15m, 0m, new List<TaxComponentDefinition> { new("VAT10", 10m, Name: "VAT") }),
            new(0.15m, 0m, new List<TaxComponentDefinition> { new("VAT10", 10m, Name: "VAT") })
        };
        var byLine = TaxCalculator.CalculateDocument(lines, false, true, TaxRoundingLevel.Line);
        var byDocument = TaxCalculator.CalculateDocument(lines, false, true, TaxRoundingLevel.Document);

        Assert.Equal(0.06m, byLine.TaxTotal);
        Assert.Equal(0.05m, byDocument.TaxTotal);
        Assert.Equal(-0.01m, byDocument.RoundingDifference);
        Assert.Single(byDocument.Statement);
        Assert.Equal(0.45m, byDocument.Statement[0].TaxableBase);
    }

    [Fact]
    public void CalculateDocument_NonStandardTreatmentWithRate_IsRejected()
    {
        Assert.Throws<System.ArgumentException>(() => TaxCalculator.CalculateDocument(
            new List<TaxLineInput>
            {
                new(100m, 0m, new List<TaxComponentDefinition>
                    { new("EXM", 5m, Treatment: TaxTreatment.Exempt) })
            },
            taxInclusive: false, discountBeforeTax: true, TaxRoundingLevel.Line));
    }

    [Fact]
    public void InvDocTaxStatement_GroupsByTaxAndNamesIt_StockDocHasNone()
    {
        var doc = new InvDoc
        {
            Kind = InvDocKind.SalesInvoice,
            Lines =
            {
                new InvLine { LineNo = 1, Qty = 2m, UnitPrice = 100m, TaxCode = "VAT15", TaxRate = 15m },
                new InvLine { LineNo = 2, Qty = 1m, UnitPrice = 50m, TaxCode = "VAT15", TaxRate = 15m },
                new InvLine { LineNo = 3, Qty = 1m, UnitPrice = 80m, TaxCode = "ZRO", TaxRate = 0m }
            }
        };
        var rows = doc.TaxStatement(code => code == "VAT15" ? "Value Added Tax" : "Zero rated");

        Assert.Equal(2, rows.Count);
        var vat = rows.Single(r => r.Code == "VAT15");
        Assert.Equal("Value Added Tax", vat.Name);
        Assert.Equal(250m, vat.TaxableBase);
        Assert.Equal(37.5m, vat.Amount);
        var zero = rows.Single(r => r.Code == "ZRO");
        Assert.Equal(TaxTreatment.ZeroRated, zero.Treatment);
        Assert.Equal(0m, zero.Amount);
        Assert.Equal(doc.TaxAmount, rows.Sum(r => r.Amount));

        doc.Kind = InvDocKind.StockIn;
        Assert.Empty(doc.TaxStatement());
    }

}
