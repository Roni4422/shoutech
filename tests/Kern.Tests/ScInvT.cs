using System;
using System.IO;
using System.Linq;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>Shared-critical slice C guards (2026-12-23):
/// C1 posting an edited draft must save current edits first;
/// C2 linked-return line identity must survive the grid and save;
/// C4 Service/NonStock never stock. The WPF window cannot run on
/// this host, so the wiring is pinned at source level (the same
/// pattern as the menu guards); behavior is covered by
/// BatchSerialEngineTests and LinkedReturnLineIdentityTests.</summary>
public sealed class ScInvT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    private static string FindRepoRoot()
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
    public void ItemStockRule_NonStockAndServiceNeverStockable()
    {
        Assert.False(ItemStockRule.IsStockable(true, false, "NonStock"));
        Assert.False(ItemStockRule.IsStockable(true, false, "non-stock"));
        Assert.False(ItemStockRule.IsStockable(true, false, "Service"));
        Assert.False(ItemStockRule.IsStockable(true, true, "Stock"));
        Assert.False(ItemStockRule.IsStockable(false, false, "Stock"));
        Assert.True(ItemStockRule.IsStockable(true, false, "Stock"));
        Assert.True(ItemStockRule.IsStockable(true, false, "Kit"));
        Assert.True(ItemStockRule.IsStockable(true, false, null));

        Assert.Equal(("NonStock", false, false),
            ItemStockRule.Normalize("NonStock", false, true));
        Assert.Equal(("Service", true, false),
            ItemStockRule.Normalize("Stock", true, true));
        Assert.Equal(("Service", true, false),
            ItemStockRule.Normalize("Service", false, true));
        Assert.Equal(("Stock", false, true),
            ItemStockRule.Normalize("Stock", false, true));
    }

    [Fact]
    public void InvoiceWin_PostSavesCurrentEditsFirst()
    {
        var win = Read("app", "Views", "InvoiceWin.cs");
        // The stale-draft defect: save only when never saved.
        Assert.DoesNotContain(
            "if (doc.DocId <= 0) InvRepo.SaveDraft", win);
        var tryPost = win[win.IndexOf("private void TryPost", StringComparison.Ordinal)..];
        var saveAt = tryPost.IndexOf("InvRepo.SaveDraft(doc", StringComparison.Ordinal);
        var warnAt = tryPost.IndexOf("WarnGate.InvoiceRequirements(doc)", StringComparison.Ordinal);
        var postAt = tryPost.IndexOf("InvRepo.Post(doc.DocId", StringComparison.Ordinal);
        Assert.True(saveAt >= 0 && warnAt > saveAt && postAt > warnAt,
            "TryPost must save, then warn-check, then post the same version.");
    }

    [Fact]
    public void InvoiceWin_LineIdentityRidesThroughGrid()
    {
        var win = Read("app", "Views", "InvoiceWin.cs");
        Assert.Contains("LineNo = LineNo,", win);
        Assert.Contains("LineNo = line.LineNo,", win);
        Assert.Contains("copy.LineNo = 0;", win);
        var doc = Read("app", "InvDoc.cs");
        Assert.Contains("IsLinkedReturn", doc);
    }

    [Fact]
    public void StockGates_UseCentralRule()
    {
        foreach (var parts in new[]
                 {
                     new[] { "src", "Infra", "StkVlE.cs" },
                     new[] { "src", "Infra", "ComDocRepo.cs" },
                     new[] { "src", "Infra", "OrdDcR.cs" },
                     new[] { "src", "Infra", "MfgOdR.cs" },
                     new[] { "src", "Infra", "StkResv.cs" },
                     new[] { "src", "Infra", "BinSvc.cs" },
                     new[] { "app", "SvcApp", "StkPost.cs" },
                     new[] { "app", "SvcApp", "InvRepo.cs" },
                     new[] { "app", "SvcApp", "Inventory.cs" },
                     new[] { "app", "Views", "MatCard.xaml.cs" }
                 })
        {
            Assert.Contains("ItemStockRule.", Read(parts));
        }
        // Migration 195 guard exists for both providers.
        foreach (var provider in new[] { "sqlite", "postgresql" })
            Assert.Contains("trg_items_nonstock_guard",
                MigrationBundleReader.Load(Path.Combine(
                        FindRepoRoot(), "dba", "mig", provider))
                    .Single(m => m.Id == "197_nonstock_item_guard.sql").Sql);
    }

    [Fact]
    public void BatchSerial_NetsPriorReturns()
    {
        var allocator = Read("src", "Infra", "BatchSerial.cs");
        Assert.Contains("priorBatchQty", allocator);
        Assert.Contains("priorSerialIds", allocator);
        Assert.Contains("original_source_document_line_id = @origLine", allocator);
        var stkPost = Read("app", "SvcApp", "StkPost.cs");
        Assert.Contains("OriginalSourceDocumentLineId: originalLineId", stkPost);
    }
}
