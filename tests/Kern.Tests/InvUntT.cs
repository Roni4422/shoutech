using System.Collections.Generic;
using System.Text.Json;
using ShouTech.App.Services;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class InvoiceUnitOptionsTests
{
    [Fact]
    public void ReadMaterialUnitRows_IncludesUnitsBeyondLegacyFiveAndKeepsMetadata()
    {
        var rows = new List<MatUnitRow>
        {
            new() { UnitName = "BOX", Factor = 1m, Barcode = "BOX-1", PriceSale = 50m },
            new() { UnitName = "PCS", Factor = 0.25m, Barcode = "PCS-1", PriceSale = 12.5m },
            new() { UnitName = "PACK", Factor = 6m, Barcode = "PACK-1", PriceSale = 70m },
            new() { UnitName = "CASE", Factor = 24m, Barcode = "CASE-1", PriceSale = 250m },
            new() { UnitName = "PALLET", Factor = 240m, Barcode = "PALLET-1", PriceSale = 2200m },
            new() { UnitName = "CRATE", Factor = 48m, Barcode = "CRATE-1", PriceSale = 480m }
        };
        var material = new MatRepo.MatRec
        {
            UnitsJson = JsonSerializer.Serialize(rows)
        };

        var loaded = InvoiceWin.ReadMaterialUnitRows(material);

        Assert.Equal(6, loaded.Count);
        var extra = Assert.Single(loaded, row => row.UnitName == "CRATE");
        Assert.Equal(48m, extra.Factor);
        Assert.Equal("CRATE-1", extra.Barcode);
        Assert.Equal(480m, extra.PriceSale);
    }

    [Fact]
    public void UnitUsage_DefaultsToEmpty()
    {
        // Owner: last usage column default empty in the material
        // card units table (empty appears on both sides).
        var row = new MatUnitRow();
        Assert.Equal("", row.Usage);
        Assert.Equal("", row.UsageOptions[0].Key);
        Assert.Equal("", row.UsageOptions[0].Display);
    }

    [Theory]
    [InlineData("", true, true)]
    [InlineData("Sale", true, false)]
    [InlineData("Purchase", false, true)]
    [InlineData("Both", true, true)]
    [InlineData("sale", true, false)]
    [InlineData("junk", true, true)]
    public void UnitUsage_ControlsSalesAndPurchaseAppearance(
        string usage, bool sale, bool purchase)
    {
        Assert.Equal(sale, MatUnitRow.Allows(usage, salesSide: true));
        Assert.Equal(purchase, MatUnitRow.Allows(usage, salesSide: false));
        var row = new MatUnitRow { UnitName = "BOX", Usage = usage };
        Assert.Equal(sale, row.AllowsSale);
        Assert.Equal(purchase, row.AllowsPurchase);
    }

    [Fact]
    public void UnitUsage_RoundTripsThroughUnitsJson()
    {
        var rows = new List<MatUnitRow>
        {
            new() { UnitName = "PIECE", Factor = 1m, Barcode = "P-1", Usage = "Both" },
            new() { UnitName = "BOX", Factor = 24m, Barcode = "B-24", Usage = "Purchase" }
        };
        var loaded = InvoiceWin.ReadMaterialUnitRows(new MatRepo.MatRec
        {
            UnitsJson = JsonSerializer.Serialize(rows)
        });
        Assert.Equal("Both", loaded[0].Usage);
        Assert.Equal("Purchase", loaded[1].Usage);
        Assert.True(loaded[0].AllowsSale);
        Assert.False(loaded[1].AllowsSale);
        Assert.True(loaded[1].AllowsPurchase);
    }
}
