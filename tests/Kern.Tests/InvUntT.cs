using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public void UnitsOf_BlankJsonBarcodeFallsBackToMirrorColumn()
    {
        // Owner defect 2026-12-26: barcode generation showed
        // only the first item's barcode. SaveBarcode wrote the
        // unit1_barcode mirror while units_json kept a stale
        // blank that hid it; UnitsOf must merge the mirror.
        var rows = new List<MatUnitRow>
        {
            new() { UnitName = "PCS", Factor = 1m, Barcode = "" },
            new() { UnitName = "BOX", Factor = 24m, Barcode = "" },
            new() { UnitName = "CASE", Factor = 48m, Barcode = "CASE-9" }
        };
        var item = new MatRepo.MatRec
        {
            UnitsJson = JsonSerializer.Serialize(rows),
            Unit1Barcode = "628100000001",
            Unit2Barcode = "628100000002",
            Unit3Barcode = "628100000003"
        };

        var units = MatRepo.UnitsOf(item);

        Assert.Equal("628100000001", units[0].Barcode);
        Assert.Equal("628100000002", units[1].Barcode);
        // A barcode already in units_json wins over the mirror.
        Assert.Equal("CASE-9", units[2].Barcode);
        Assert.Equal("628100000001", MatRepo.FirstUnitBarcode(item));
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
    public void DefaultUse_EmptyByDefault_PieceSaleBoxPurchase()
    {
        // Man 2026-12-24 Phenix model: marker empty unless the
        // user sets it; piece = Sale, box = Purchase.
        var piece = new MatUnitRow { UnitName = "Piece", Factor = 1m };
        var box = new MatUnitRow { UnitName = "Box", Factor = 24m };
        Assert.Equal("", piece.DefaultUse);
        Assert.Null(MatUnitRow.MarkedDefaultUnit(
            new[] { piece, box }, salesSide: true));
        Assert.Null(MatUnitRow.MarkedDefaultUnit(
            new[] { piece, box }, salesSide: false));

        piece.DefaultUse = "بيع";
        box.DefaultUse = "شراء";
        Assert.Equal("Sale", piece.DefaultUse);
        Assert.Equal("Purchase", box.DefaultUse);
        var rows = new[] { piece, box };
        Assert.Equal("Piece",
            MatUnitRow.MarkedDefaultUnit(rows, salesSide: true));
        Assert.Equal("Box",
            MatUnitRow.MarkedDefaultUnit(rows, salesSide: false));
        Assert.Null(MatUnitRow.ValidateUnits(rows));

        // units_json round-trip carries the marker.
        var json = JsonSerializer.Serialize(rows);
        Assert.Contains("\"DefaultUse\":\"Sale\"", json);
        var loaded = JsonSerializer.Deserialize<List<MatUnitRow>>(json)!;
        Assert.Equal("Purchase", loaded[1].DefaultUse);
    }

    [Fact]
    public void DefaultUse_BothAndExactWins_DuplicateSideBlocked()
    {
        var rows = new List<MatUnitRow>
        {
            new() { UnitName = "Piece", Factor = 1m, DefaultUse = "Sale and Purchase" },
            new() { UnitName = "Box", Factor = 24m }
        };
        Assert.Equal("Both", rows[0].DefaultUse);
        Assert.Equal("Piece",
            MatUnitRow.MarkedDefaultUnit(rows, salesSide: true));
        Assert.Equal("Piece",
            MatUnitRow.MarkedDefaultUnit(rows, salesSide: false));
        Assert.Null(MatUnitRow.ValidateUnits(rows));

        // A second sale-side marker is ambiguous: blocked.
        rows[1].DefaultUse = "Sale";
        Assert.Equal("MatCard.ErrDefaultUseDuplicate",
            MatUnitRow.ValidateUnits(rows));
        // Unknown values normalize to empty, never exclusion.
        Assert.Equal("", MatUnitRow.NormalizeDefaultUse("whatever"));
        Assert.Equal("Both", MatUnitRow.NormalizeDefaultUse("بيع وشراء"));
    }

    [Fact]
    public void DefaultUse_Migration202AndColumnAfterBarcode()
    {
        var root = Root();
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            // dba/mig/source duplicates were removed 2026-12-25;
            // the shipped bundle segment is the canonical SQL.
            var sql = ShouTech.Infrastructure.MigrationBundleReader.Load(
                    Path.Combine(root, "dba", "mig", provider))
                .Single(m => m.Id == "202_unit_default_use.sql").Sql;
            for (var n = 1; n <= 5; n++)
                Assert.Contains($"unit{n}_default_use", sql);
            Assert.Contains("'Sale', 'Purchase', 'Both'", sql);
        }
        var xaml = File.ReadAllText(Path.Combine(root, "app",
            "Views", "MatCard.xaml"));
        var barcode = xaml.IndexOf("Binding Barcode", StringComparison.Ordinal);
        var marker = xaml.IndexOf("Binding DefaultUse", StringComparison.Ordinal);
        var half = xaml.IndexOf("Binding PriceHalfWholesale", StringComparison.Ordinal);
        Assert.True(barcode >= 0 && marker > barcode && half > marker,
            "basic-unit marker column must sit after Barcode");
        // Invoice/POS consume the marker; barcode unit kept.
        var invoice = File.ReadAllText(Path.Combine(root, "app",
            "Views", "InvoiceWin.cs"));
        Assert.Contains("MatRepo.MarkedUnit(item, _doc.IsSalesSide)", invoice);
        Assert.Contains("keepCurrentUnit: unitFromBarcode", invoice);
        var pos = File.ReadAllText(Path.Combine(root, "app",
            "Views", "PosWin.cs"));
        Assert.Contains("MatRepo.MarkedUnit(item, salesSide: true)", pos);
    }

    [Fact]
    public void DefaultUse_ExportImportEnglishHeadersAndValues()
    {
        Assert.True(DataExportSvc.IsDynamicUnitField("unit1_default_use"));
        Assert.True(DataExportSvc.IsDynamicUnitField("unit20_default_use"));
        var values = new Dictionary<string, object?>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["unit1"] = "Piece", ["unit1_factor"] = 1m,
            ["unit1_default_use"] = "Sale",
            ["unit2"] = "Box", ["unit2_factor"] = 24m,
            ["unit2_default_use"] = "Purchase",
            ["unit6"] = "Pallet", ["unit6_factor"] = 240m,
            ["unit6_default_use"] = "Sale and Purchase"
        };
        DataExportSvc.ApplyImportedItemUnits(values);
        var json = Assert.IsType<string>(values["units_json"]);
        Assert.Contains("\"DefaultUse\":\"Sale\"", json);
        Assert.Contains("\"DefaultUse\":\"Purchase\"", json);
        Assert.Contains("\"DefaultUse\":\"Both\"", json);
        Assert.Equal("Sale", values["unit1_default_use"]);
        Assert.Equal("Purchase", values["unit2_default_use"]);
        Assert.False(values.ContainsKey("unit6_default_use"));
    }

    [Fact]
    public void DefaultUse_LabelsInFourLanguages()
    {
        var root = Root();
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(
                Path.Combine(root, "app", "Resources", "Lang",
                    lang + ".json")));
            var card = doc.RootElement.GetProperty("MatCard");
            foreach (var key in new[]
                     {
                         "DefaultUse", "GridDefaultUse", "DefaultUseSale",
                         "DefaultUsePurchase", "DefaultUseBoth",
                         "ErrDefaultUseDuplicate"
                     })
                Assert.False(string.IsNullOrWhiteSpace(
                    card.GetProperty(key).GetString()), $"{lang}:{key}");
        }
        using var ar = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root, "app", "Resources", "Lang", "Ar.json")));
        var arCard = ar.RootElement.GetProperty("MatCard");
        Assert.Equal("بيع", arCard.GetProperty("DefaultUseSale").GetString());
        Assert.Equal("شراء", arCard.GetProperty("DefaultUsePurchase").GetString());
        Assert.Equal("بيع وشراء", arCard.GetProperty("DefaultUseBoth").GetString());
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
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
