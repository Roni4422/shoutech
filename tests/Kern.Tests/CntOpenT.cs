using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Stock-count open guard (owner live error 2026-12-25):
/// INV-CNT-002 "Specified element is already the logical child of
/// another element" - costCenterRow was added to the Advanced
/// panel, removed from the wrong parent (information), then added
/// to searchStack. Every header row must be parented exactly
/// once, directly to its final panel, with no reparenting.</summary>
public sealed class CntOpenT
{
    [Fact]
    public void StockCountHeaderRowsAreParentedExactlyOnce()
    {
        var code = Read("app", "Views", "WhsWin.xaml.cs");
        var start = code.IndexOf("public static bool OpenStockCount",
            StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = code.IndexOf("private sealed class StockCountRow",
            start, StringComparison.Ordinal);
        Assert.True(end > start);
        var segment = code.Substring(start, end - start);
        foreach (var row in new[]
                 {
                     "warehouseRow", "itemSearchRow",
                     "classSearchRow", "costCenterRow"
                 })
        {
            var adds = 0;
            var at = 0;
            while ((at = segment.IndexOf(
                       $".Children.Add({row})", at,
                       StringComparison.Ordinal)) >= 0)
            {
                adds++;
                at++;
            }
            Assert.True(adds == 1,
                $"{row} parented {adds} times, expected exactly once");
            Assert.DoesNotContain($".Children.Remove({row})", segment,
                StringComparison.Ordinal);
        }
        Assert.Contains("searchStack.Children.Add(costCenterRow)",
            segment, StringComparison.Ordinal);
        Assert.DoesNotContain("advPanel.Children.Add(costCenterRow)",
            segment, StringComparison.Ordinal);
    }

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
               && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
               ?? throw new InvalidOperationException("repo root not found");
    }
}
