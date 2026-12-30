using System;
using System.IO;
using System.Linq;
using ShouTech.App.Configuration;
using ShouTech.App.Views;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Flexibility rule (owner 2026-12-11): the program is customized
/// through settings, and every setting must persist and govern a
/// real consumer — no dead toggles.
/// </summary>
public sealed class OptCustT
{
    [Theory]
    [InlineData("00123", "00124")]
    [InlineData("999", "1000")]
    [InlineData("ABC123", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void BarcodeIncrement_OnlyNumericWidthPreserved(string? input, string? expected)
    {
        Assert.Equal(expected, MatCard.IncrementNumericBarcode(input));
    }

    [Fact]
    public void BarcodeIncrement_DefaultOffSoNewClearsBarcode()
    {
        Assert.False(new UsrPref().CardBarcodeIncrement);
    }

    [Fact]
    public void CompanyEntryDefaults_BlankKeepsProgramDefaults()
    {
        var defaults = CompanyOptions.Defaults;
        Assert.Null(defaults.DefaultWarehouseName);
        Assert.Null(defaults.DefaultCurrencyCode);
        Assert.Null(defaults.DefaultPaymentKind);
        Assert.Equal(0, defaults.DefaultDueDays);
        Assert.Null(defaults.DefaultSalesRepName);
        Assert.Null(defaults.DefaultCostCenter);
    }

    [Fact]
    public void Settings_HavePersistedConsumers()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(
            Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()))
            .Replace("\r\n", "\n");

        // The formerly dead barcode toggle now governs MatCard.
        Assert.Contains("CardBarcodeIncrement", Read("app", "Views", "MatCard.xaml.cs"));
        Assert.Contains("IncrementNumericBarcode", Read("app", "Views", "MatCard.xaml.cs"));

        // Company entry defaults: Options edits them, CoOptSvc
        // persists them per company, InvoiceWin consumes them.
        var optWin = Read("app", "Views", "OptWin.cs");
        var coOpt = Read("app", "SvcApp", "CoOptSvc.cs");
        var invoice = Read("app", "Views", "InvoiceWin.cs");
        foreach (var field in new[]
        {
            "DefaultWarehouseName", "DefaultPaymentKind",
            "DefaultDueDays", "DefaultSalesRepName", "DefaultCostCenter"
        })
        {
            Assert.Contains(field, optWin);
            Assert.Contains(field, coOpt);
            Assert.Contains(field, invoice);
        }
        // DefaultCurrencyCode is bound to the company currency
        // (2.11): Options shows it, CoOptSvc binds it, the invoice
        // takes CoCcy.Code() — no option overrides the company.
        Assert.Contains("DefaultCurrencyCode", optWin);
        Assert.Contains("BindCurrency", coOpt);
        Assert.Contains("CurrencyCode = CoCcy.Code()", invoice);

        foreach (var provider in new[] { "sqlite", "postgresql" })
            Assert.Contains("162_company_entry_defaults.sql",
                Read("dba", "mig", provider, "sys.sql"));
    }
}
