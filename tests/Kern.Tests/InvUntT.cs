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
    public void UnitUsage_DefaultsToEmpty()
    {
        // Owner: last usage column default empty in the item
        // card units table (empty = both sides, no priority).
        var row = new MatUnitRow();
        Assert.Equal("", row.Usage);
        Assert.Equal("", row.UsageOptions[0].Key);
        Assert.Equal("", row.UsageOptions[0].Display);
    }

    // Owner clarification 2026-12-17: usage is PRIORITY, not
    // exclusion. The side-marked unit is the default; every unit
    // remains choosable on both sides.
    [Theory]
    [InlineData("", 2, 2)]
    [InlineData("Sale", 0, 3)]
    [InlineData("Purchase", 3, 0)]
    [InlineData("Both", 1, 1)]
    [InlineData("sale", 0, 3)]
    [InlineData("junk", 2, 2)]
    public void UnitUsage_IsPriorityRankNotExclusion(
        string usage, int saleRank, int purchaseRank)
    {
        Assert.Equal(saleRank, MatUnitRow.PriorityRank(usage, salesSide: true));
        Assert.Equal(purchaseRank, MatUnitRow.PriorityRank(usage, salesSide: false));
        var row = new MatUnitRow { UnitName = "BOX", Usage = usage };
        Assert.Equal(saleRank, row.SalePriority);
        Assert.Equal(purchaseRank, row.PurchasePriority);
    }

    [Fact]
    public void UnitUsage_PreferredIsSideMarkedUnit_AndNothingIsFiltered()
    {
        // Lenovo example: piece marked Sale, box of 24 marked
        // Purchase. Sales/POS/barcode default to piece, purchase
        // defaults to box — and both units stay in the list so
        // the user can change either default.
        var rows = new List<MatUnitRow>
        {
            new() { UnitName = "PIECE", Factor = 1m, Usage = "Sale" },
            new() { UnitName = "BOX", Factor = 24m, Usage = "Purchase" }
        };
        Assert.Equal("PIECE",
            MatUnitRow.Preferred(rows, salesSide: true)?.UnitName);
        Assert.Equal("BOX",
            MatUnitRow.Preferred(rows, salesSide: false)?.UnitName);
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void UnitUsage_PreferredFallsBackWhenNoExplicitMark()
    {
        var rows = new List<MatUnitRow>
        {
            new() { UnitName = "PIECE", Usage = "" },
            new() { UnitName = "BOX", Usage = "" }
        };
        // No mark: caller keeps its SalesUnit/default fallback.
        Assert.Null(MatUnitRow.Preferred(rows, salesSide: true));
        Assert.Null(MatUnitRow.Preferred(rows, salesSide: false));

        // Both outranks empty; empty outranks the opposite mark.
        rows[1].Usage = "Both";
        Assert.Equal("BOX",
            MatUnitRow.Preferred(rows, salesSide: true)?.UnitName);
        rows[1].Usage = "Purchase";
        Assert.Equal("PIECE",
            MatUnitRow.Preferred(rows, salesSide: true)?.UnitName);
        Assert.Equal("BOX",
            MatUnitRow.Preferred(rows, salesSide: false)?.UnitName);
    }

    [Fact]
    public void UnitUsage_RoundTripsThroughUnitsJson()
    {
        var rows = new List<MatUnitRow>
        {
            new() { UnitName = "PIECE", Factor = 1m, Barcode = "P-1", Usage = "Both" },
            new() { UnitName = "BOX", Factor = 24m, Barcode = "B-24", Usage = "Purchase" }
        };
        var loaded = InvoiceWin.ReadItemUnitRows(new MatRepo.MatRec
        {
            UnitsJson = JsonSerializer.Serialize(rows)
        });
        Assert.Equal("Both", loaded[0].Usage);
        Assert.Equal("Purchase", loaded[1].Usage);
        Assert.Equal(1, loaded[0].SalePriority);
        Assert.Equal(3, loaded[1].SalePriority);
        Assert.Equal(0, loaded[1].PurchasePriority);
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
