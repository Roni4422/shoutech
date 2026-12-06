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
}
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
}
