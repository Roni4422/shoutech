using System;
using System.Collections.Generic;
using System.Text.Json;
using ShouTech.App.Services;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class InvoiceUnitOptionsTests
{
    [Fact]
    public void ReadItemUnitRows_IncludesUnitsBeyondLegacyFiveAndKeepsMetadata()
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
        var item = new MatRepo.MatRec
        {
            UnitsJson = JsonSerializer.Serialize(rows)
        };

        var loaded = InvoiceWin.ReadItemUnitRows(item);

        Assert.Equal(6, loaded.Count);
        var extra = Assert.Single(loaded, row => row.UnitName == "CRATE");
        Assert.Equal(48m, extra.Factor);
        Assert.Equal("CRATE-1", extra.Barcode);
        Assert.Equal(480m, extra.PriceSale);
    }

    [Fact]
    public void UnitsTable_HasNoUsageOrCustomerPriceColumn()
    {
        // Man 2026-12-24: both columns deleted from the units
        // table and the databases.
        Assert.Null(typeof(MatUnitRow).GetProperty("Usage"));
        Assert.Null(typeof(MatUnitRow).GetProperty("PriceCustomer"));
        var json = JsonSerializer.Serialize(new MatUnitRow { UnitName = "PCS", Factor = 1m });
        Assert.DoesNotContain("Usage", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PriceCustomer", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateUnits_NoUnitBlocked_FirstEquivalentDefaultsOne()
    {
        Assert.Equal("MatCard.ErrNoUnit",
            MatUnitRow.ValidateUnits(new List<MatUnitRow>()));
        Assert.Equal("MatCard.ErrNoUnit",
            MatUnitRow.ValidateUnits(new List<MatUnitRow> { new() }));
        var first = new MatUnitRow { UnitName = "Piece" };
        Assert.Null(MatUnitRow.ValidateUnits(new List<MatUnitRow> { first }));
        Assert.Equal(1m, first.Factor);
    }

    [Fact]
    public void ValidateUnits_SecondWithoutEquivalentBlocked_TwentyUnitsOk()
    {
        var rows = new List<MatUnitRow>
        {
            new() { UnitName = "Piece", Factor = 1m },
            new() { UnitName = "Box" }
        };
        Assert.Equal("MatCard.ErrUnitEquivalent", MatUnitRow.ValidateUnits(rows));
        rows[1].Factor = 24m;
        for (var i = 3; i <= 20; i++)
            rows.Add(new MatUnitRow { UnitName = "U" + i, Factor = i });
        Assert.Null(MatUnitRow.ValidateUnits(rows));
        Assert.Equal(20, rows.Count);
    }
}
