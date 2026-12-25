using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Warehouse transfer window (Man 2026-12-25): a service invoice
/// with no amounts. Calm proportional header (source warehouse,
/// destination warehouse, number, date, reference, branch, reason)
/// and default columns item name, unit, quantity, code, barcode;
/// item information and specifications are optional columns added
/// or removed by right-clicking a table header.
/// </summary>
public sealed class TrnWinT
{
    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    [Fact]
    public void TransferHeaderAndColumnsHaveNoAmounts()
    {
        var win = Read("app", "Views", "InvoiceWin.cs");
        Assert.Contains("BuildTransferHeaderPanel", win);
        Assert.Contains("Invoice.SourceWarehouse", win);
        Assert.Contains("Invoice.TargetWarehouse", win);
        Assert.Contains("Invoice.TransferReason", win);
        // Default columns in Man's order, amounts never choosable.
        Assert.Contains("_descColumn.DisplayIndex = 0", win);
        Assert.Contains("_unitColumn.DisplayIndex = 1", win);
        Assert.Contains("_qtyColumn.DisplayIndex = 2", win);
        Assert.Contains("_codeColumn.DisplayIndex = 3", win);
        Assert.Contains("_barcodeColumn.DisplayIndex = 4", win);
        Assert.Contains("SetColumnChoosable(amount, false)", win);
        Assert.Contains("footer.Visibility = Visibility.Collapsed; // no amounts", win);
        // Optional item information / specification columns.
        foreach (var prop in new[]
                 {
                     "ItemClass", "ItemsGroup", "Brand", "Model", "Color",
                     "SizeSpec", "Grade", "Origin", "Manufacturer",
                     "SpecsSummary"
                 })
            Assert.Contains($"nameof(LineVm.{prop})", win);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"ColBarcode\"", json);
            Assert.Contains("\"ColUnitFactor\"", json);
            Assert.Contains("\"TransferReason\"", json);
        }
        Assert.Contains("سبب المناقلة", Read("app", "Resources", "Lang", "Ar.json"));
    }
}
