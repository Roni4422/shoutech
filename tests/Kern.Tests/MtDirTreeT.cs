using System;
using System.IO;
using System.Linq;
using ShouTech.App.Services;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class MaterialDirectoryTreeTests
{
    [Fact]
    public void DirectoryParentCode_PrefersCategoryChosenOnMaterialCard()
    {
        var item = new MatDirListItem
        {
            Category = "CAT-10",
            GroupCode = "GRP-01"
        };

        Assert.Equal("CAT-10", item.DirectoryParentCode);
    }

    [Fact]
    public void DirectoryParentCode_UsesGroupFallbackWhenCategoryIsMissing()
    {
        var item = new MatDirListItem
        {
            Category = " ",
            GroupCode = "GRP-01"
        };

        Assert.Equal("GRP-01", item.DirectoryParentCode);
    }

    [Fact]
    public void DirectoryParentCode_IsNullWhenNoParentWasAssigned()
    {
        var item = new MatDirListItem
        {
            Category = null,
            GroupCode = null
        };

        Assert.Null(item.DirectoryParentCode);
    }

    [Fact]
    public void MatchesSearch_UsesCodeAndLocalizedNamesWithArabicNormalization()
    {
        var item = new MatDirListItem
        {
            Code = "CAT-20",
            Name = "\u0623\u062D\u0645\u062F",
            NameEn = "Ahmed Trading"
        };

        Assert.True(item.MatchesSearch("CAT-20"));
        Assert.True(item.MatchesSearch("\u0627\u062D\u0645\u062F"));
        Assert.True(item.MatchesSearch("ahmed"));
        Assert.False(item.MatchesSearch("not-present"));
    }

    [Fact]
    public void WarehouseAndCategoryDisplayNeverShowInternalType()
    {
        var warehouse = new MatRepo.WarehouseRec
        {
            Id = 1, Code = 1, Name = "Main"
        };
        Assert.Equal("1 - Main", warehouse.Display);
        Assert.Equal(warehouse.Display, warehouse.ToString());

        var category = new MatRepo.MatGroupRec
        {
            Id = 1, Code = "1", Name = "Juice"
        };
        Assert.Equal("1 - Juice", category.Display);
        Assert.Equal(category.Display, category.ToString());
    }

    [Fact]
    public void MaterialCardNewClearsAllAndUnitCellIsContextualSearchNotCombo()
    {
        // Owner 2026-12-10: New/Add clears ALL fields and grid cells
        // including barcode; the units-grid unit column is not a combo
        // but a contextual-search text cell (new unit typed as-is,
        // partial existing unit shows matches), persisted on save.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MatCard.xaml"));
        var code = File.ReadAllText(Path.Combine(dir.FullName, "app", "Views", "MatCard.xaml.cs"));

        var unitColumn = xaml.Substring(xaml.IndexOf("MatCard.GridUnit", StringComparison.Ordinal));
        unitColumn = unitColumn[..unitColumn.IndexOf("MatCard.GridFactor", StringComparison.Ordinal)];
        Assert.DoesNotContain("<ComboBox", unitColumn);
        Assert.Contains("<TextBox", unitColumn);
        Assert.Contains("LookupSuggest<string>", code);
        Assert.Contains("typedWinsOnEnter: true", code);
        Assert.Contains("EnsureUnitNames", code);
        Assert.DoesNotContain("NextNumericBarcode", code);
        Assert.Contains("_units.Clear();", code);
        Assert.Contains("_attrs.Clear();", code);
        Assert.Contains("TxtGtin.Clear();", code);
    }
}
