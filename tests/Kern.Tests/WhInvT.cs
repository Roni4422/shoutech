using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Warehouse Inventory (جرد المستودعات) guards, owner
/// 2026-12-18: rich top filters, header filter/sort, full main
/// window bounds, no freeze (off-thread + cancellable + paged),
/// click item opens movement, class filter without an
/// items-group top field (10:14 directive). Source-level guards:
/// the WPF window cannot run on this host, so the wiring that
/// guarantees the behaviour is pinned.</summary>
public sealed class WhInvT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    private static string StkBal()
    {
        var all = Read("app", "Views", "MatMoveWin.cs");
        var start = all.IndexOf("public sealed class StkBalWin", StringComparison.Ordinal);
        var end = all.IndexOf("public sealed class SerialMoveWin", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        return all[start..end];
    }

    [Fact]
    public void RichTopFiltersWithoutItemsGroupField()
    {
        var win = StkBal();
        foreach (var key in new[]
                 {
                     "Item", "Warehouse", "Class", "State", "From", "To"
                 })
            Assert.Contains($"Key = \"{key}\"", win);
        var filterStart = win.IndexOf("Filters = new RptFlt[]", StringComparison.Ordinal);
        var filterEnd = win.IndexOf("\n        }", filterStart, StringComparison.Ordinal);
        Assert.True(filterStart >= 0 && filterEnd > filterStart);
        var filterDefinition = win[filterStart..filterEnd];
        foreach (var removedKey in new[]
                 {
                     "Unit", "Ranking", "Top", "QtyFrom", "QtyTo",
                     "PriceBasis", "PriceFrom", "PriceTo", "PageSize"
                 })
            Assert.DoesNotContain($"Key = \"{removedKey}\"", filterDefinition);
        // Man 2026-12-18 10:14: no items-group top filter; class remains.
        Assert.DoesNotContain("Kind = RptFltKind.ItemGroup", win);
        Assert.Contains("Kind = RptFltKind.ItemClass", win);
        Assert.Contains("\"IN_STOCK\"", win);
        Assert.Contains("\"REORDER\"", win);
        Assert.DoesNotContain("MOST_QTY", filterDefinition);
        Assert.DoesNotContain("STAGNANT", filterDefinition);
        // Fields search themselves: editable combos, no side button.
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("IsEditable = true", rpt);
        Assert.DoesNotContain("Content = \"...\"", rpt);
    }

    [Fact]
    public void HeaderFilterSortAndAddableColumns()
    {
        var win = StkBal();
        Assert.Contains("HeaderFiltersEnabled => true", win);
        // Many addable columns, most hidden until chosen.
        Assert.True(win.Split("VisibleByDefault = false").Length - 1 >= 12);
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("OpenHeaderFilter(col, button)", rpt);
        Assert.Contains("ApplyHeaderFilterPredicate();", rpt);
        Assert.Contains("SortByColumn(col.Key, ListSortDirection.Ascending)", rpt);
        Assert.Contains("CanUserSortColumns = true", rpt);
        Assert.Contains("OnColumnsClick", rpt);
    }

    [Fact]
    public void OpensFullMainWindowBounds()
    {
        Assert.Contains("OpenFullOwnerBounds => true", StkBal());
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("if (OpenFullOwnerBounds)", baseWin);
        Assert.Contains("Width = Math.Max(MinWidth, owner.ActualWidth);", baseWin);
        Assert.Contains("Height = Math.Max(MinHeight, owner.ActualHeight);", baseWin);
    }

    [Fact]
    public void NeverFreezesOffThreadCancellablePaged()
    {
        var win = StkBal();
        // Off-thread load is the RptBase default now; no
        // per-window override needed (simplification 2026-12-31).
        Assert.DoesNotContain("LoadOffUiThread", win);
        Assert.Contains("PrepareFiltersAsync", win);
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("_refreshCts?.Cancel();", rpt);
        Assert.Contains("await _loadGate.WaitAsync(cts.Token);", rpt);
        Assert.Contains("ApplyCommonFilters(", rpt);
        Assert.Contains("EnableRowVirtualization = true", rpt);
        Assert.Contains("EnableColumnVirtualization = true", rpt);
        var query = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("LIMIT $limitPlus", query);
        Assert.Contains("Truncated", query);
    }

    [Fact]
    public void ClickItemOpensMovementAndContextCommands()
    {
        var win = StkBal();
        Assert.Contains("columnKey is \"ItemCode\" or \"ItemName\"", win);
        Assert.Contains("new MatMoveWin(", win);
        Assert.Contains("BuildRowContextActions", win);
        Assert.Contains("Reports.Context.OnlyWarehouse", win);
        Assert.Contains("Reports.Context.OnlyClass", win);
        Assert.Contains("Inventory.ItemCard", win);
    }

    [Fact]
    public void QueryHonoursStockClassAndUnlimitedUnits()
    {
        var query = Read("app", "SvcApp", "Rpt.cs");
        var start = query.IndexOf("WarehouseInventoryAsync", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = query[start..Math.Min(query.Length, start + 16000)];
        // Service/non-stock never stock rows.
        Assert.Contains("StockedOnly()", body);
        // Class and items group are distinct kinds in the query.
        Assert.Contains("g.kind = 'class'", body);
        Assert.Contains("g.kind = 'itemsGroup'", body);
        // Unlimited units: units_json authoritative, equivalent math.
        Assert.Contains("ParseWhInvUnits", body);
        Assert.Contains("Dec(\"OnHand\") / equivalent", body);
        Assert.Contains("Dec(\"AvgCost\") * equivalent", body);
        var inventory = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("units_json", inventory);
        Assert.Contains("LoadUnitNameSuggestions.UnitsJson", inventory);
    }

    [Fact]
    public void NewKeysExistInFourLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", $"{lang}.json");
            foreach (var key in new[]
                     {
                         "\"Available\"", "\"Equivalent\"", "\"SalePrice\"",
                         "\"DaysCover\"", "\"Ranking\"", "\"QtyFrom\"",
                         "\"PriceBasis\"", "\"PageSize\"", "\"HeaderFilter\"",
                         "\"ShowMore\"", "\"TruncatedNote\"", "\"OnlyWarehouse\""
                     })
                Assert.Contains(key, json);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}
