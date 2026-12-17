using System;
using System.Linq;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>Gulf e-invoice generation rules (template data only):
/// Saudi subtype selection, credit-note inheritance inputs, QR
/// phase-2 tags, hash stability, UAE 380/480 selection.</summary>
public sealed class EinvXmlTests
{
    private static readonly EinvParty Seller = new(
        "Template Saudi Co", "300000000000003", "1010000001",
        "King Fahd Road", "1234", "Al Olaya", "Riyadh", "12345", "SA");
    private static readonly EinvParty BusinessBuyer = new(
        "Template Buyer Co", "310000000000003", "1010000002",
        "Olaya Street", "1234", "Al Olaya", "Riyadh", "12345", "SA");
    private static readonly EinvParty WalkinBuyer = new(
        "Walk-in Customer", "", "", "", "", "", "", "", "SA");

    private static InvDoc Doc(InvDocKind kind, decimal rate)
    {
        var doc = new InvDoc
        {
            Kind = kind,
            DocNo = "SAL-0001",
            DocDate = new DateTime(2026, 3, 10),
            CurrencyCode = "SAR",
            PaymentMethod = InvPaymentMethod.Credit,
            Lines =
            {
                new InvLine
                {
                    LineNo = 1, MaterialCode = "MAT-42", Description = "Item 42",
                    Unit = "pcs", Qty = 2m, UnitPrice = 1000m, TaxRate = rate
                }
            }
        };
        doc.StoredGrandTotal = doc.GrandTotal;
        doc.StoredTaxAmount = doc.TaxAmount;
        return doc;
    }

    [Fact]
    public void SaudiVatFormat()
    {
        Assert.True(EinvXml.IsValidSaudiVat("300000000000003"));
        Assert.False(EinvXml.IsValidSaudiVat("300000000000004"));
        Assert.False(EinvXml.IsValidSaudiVat("123"));
        Assert.True(EinvXml.IsValidUaeTrn("100000000000003"));
        Assert.False(EinvXml.IsValidUaeTrn("10000000000003"));
    }

    [Fact]
    public void BusinessBuyerIsStandard()
    {
        var doc = EinvXml.BuildSaudi(Doc(InvDocKind.SalesInvoice, 15m), Seller, BusinessBuyer,
            "00000000-0000-0000-0000-000000000001", 1, "", new DateTime(2026, 3, 10, 10, 0, 0));
        Assert.True(doc.IsStandard);
        Assert.True(doc.IsValid, string.Join(";", doc.Issues.Select(i => i.Detail)));
        Assert.Contains("0100000", doc.Xml);
    }

    [Fact]
    public void WalkinBuyerIsSimplifiedWithoutAddress()
    {
        var doc = EinvXml.BuildSaudi(Doc(InvDocKind.SalesInvoice, 15m), Seller, WalkinBuyer,
            "00000000-0000-0000-0000-000000000002", 1, "", new DateTime(2026, 3, 10, 10, 0, 0));
        Assert.False(doc.IsStandard);
        Assert.Contains("0200000", doc.Xml);
        Assert.True(doc.IsValid, string.Join(";", doc.Issues.Select(i => i.Detail)));
    }

    [Fact]
    public void CreditNoteInheritsSubtypeAndNeedsReason()
    {
        var ret = Doc(InvDocKind.SalesReturn, 15m);
        ret.OriginalDocNo = "SAL-0001";
        ret.ReturnReasonCode = "DAMAGED";
        var doc = EinvXml.BuildSaudi(ret, Seller, BusinessBuyer,
            "00000000-0000-0000-0000-000000000003", 2, "prev", new DateTime(2026, 3, 10, 10, 0, 0),
            standardOverride: true);
        Assert.True(doc.IsStandard);
        Assert.Contains(">381<", doc.Xml);
        Assert.Contains("DAMAGED", doc.Xml);
        Assert.True(doc.IsValid, string.Join(";", doc.Issues.Select(i => i.Detail)));
    }

    [Fact]
    public void ZeroRatedSaudiLineIsRefused()
    {
        var doc = EinvXml.BuildSaudi(Doc(InvDocKind.SalesInvoice, 0m), Seller, BusinessBuyer,
            "00000000-0000-0000-0000-000000000004", 1, "", new DateTime(2026, 3, 10, 10, 0, 0));
        Assert.False(doc.IsValid);
        Assert.Contains(doc.Issues, i => i.Detail.Contains("VATEX-SA"));
    }

    [Fact]
    public void HashRecomputesAndFirstPihIsSeed()
    {
        var doc = EinvXml.BuildSaudi(Doc(InvDocKind.SalesInvoice, 15m), Seller, BusinessBuyer,
            "00000000-0000-0000-0000-000000000005", 1, "", new DateTime(2026, 3, 10, 10, 0, 0));
        Assert.Equal(doc.Hash, EinvXml.ComputeHash(doc.Xml));
        Assert.Contains(EinvXml.FirstPih, doc.Xml);
    }

    [Fact]
    public void UaeTaxInvoiceVsCommercial()
    {
        var seller = Seller with { VatNumber = "100000000000003", CountryCode = "AE" };
        var buyer = BusinessBuyer with { VatNumber = "100000000000004", CountryCode = "AE" };
        var tax = EinvXml.BuildUae(Doc(InvDocKind.SalesInvoice, 5m), seller, buyer,
            "00000000-0000-0000-0000-000000000006");
        Assert.Contains(">380<", tax.Xml);
        Assert.True(tax.IsValid, string.Join(";", tax.Issues.Select(i => i.Detail)));
        var commercial = EinvXml.BuildUae(Doc(InvDocKind.SalesInvoice, 0m), seller, buyer,
            "00000000-0000-0000-0000-000000000007");
        Assert.Contains(">480<", commercial.Xml);
    }

    // Country decision is fail-closed: only SA/AE generation exists,
    // and no other Gulf country may fall through to a Saudi document.
    [Theory]
    [InlineData("SA", "KW", null, "KW")] // KW-taxed doc, SA config: refuse, never Saudi
    [InlineData("SA", "QA", null, "QA")]
    [InlineData("AE", "BH", null, "BH")]
    [InlineData("SA", "OM", null, "OM")]
    [InlineData("KW", null, null, "KW")] // configured KW: gate refuses
    [InlineData("", null, "KW", "")] // blank config + KW default: unconfigured, not SA
    [InlineData(null, null, null, "")]
    [InlineData("", null, "SA", "SA")] // SA/AE default program still resolves
    [InlineData("", null, "ae", "AE")]
    [InlineData("AE", null, "SA", "AE")] // configuration governs over default
    [InlineData("SA", "AE", null, "AE")] // document tax choice preserved
    [InlineData("AE", "SA", null, "SA")]
    public void DecideCountry_NeverFallsThroughToSaudi(
        string? config, string? docProgram, string? defaultProgram, string expected)
    {
        Assert.Equal(expected, EinvSvc.DecideCountry(config, docProgram, defaultProgram));
    }
}
