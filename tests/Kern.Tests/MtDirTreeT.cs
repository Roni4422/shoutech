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

    [Theory]
    [InlineData(25, 25, int.MinValue, 0)]
    [InlineData(25, 25, -1, 24)]
    [InlineData(25, 25, -10, 15)]
    [InlineData(25, 25, int.MaxValue, 24)]
    [InlineData(0, 25, 1, 1)]
    [InlineData(0, 25, 10, 10)]
    [InlineData(24, 25, 1, 24)]
    [InlineData(24, 25, 10, 24)]
    [InlineData(0, 0, 1, -1)]
    public void MaterialCardNavigationTarget_ClampsAndLeavesNewCard(
        int current, int count, int offset, int expected)
    {
        Assert.Equal(expected, MatCard.ResolveNavigationTarget(current, count, offset));
    }

    [Fact]
    public void MaterialCardArrowsRefreshAfterCacheLoadAndNumberStaysInSync()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MatCard.xaml.cs")).Replace("\r\n", "\n");

        Assert.Contains("_index = _cache.Count;", code);
        Assert.Contains("SetEditMode(true);\n            UpdateNav();", code);
        Assert.Contains("BtnNavPrev.IsEnabled = canPrevious;", code);
        Assert.Contains("BtnNavNext.IsEnabled = canNext;", code);
        Assert.Contains("AttachSerialSearch(", code);
        Assert.Contains("TxtItemNo.Text = CurrentSerialNumber();", code);
        Assert.Contains("MatRepo.GetNextMaterialIdPreview()", code);
        Assert.Contains("NavigateToIndex(idx)", code);
        Assert.Contains("FetchTypedMaterialNumber(string typed)", code);
        Assert.Contains("m.Id = _currentId;", code);
        Assert.Contains("RefreshNavigationCache();", code);
        Assert.Contains("x.Id == number", code);
        Assert.Contains("_editSnapshot", code);
    }

    [Fact]
    public void SerialNextNumber_IsLastSavedPlusOne()
    {
        Assert.Equal(1, BaseWin.ResolveNextSerialNumber(Array.Empty<long>()));
        Assert.Equal(26, BaseWin.ResolveNextSerialNumber(new long[] { 3, 25, 9 }));
        Assert.Equal(long.MaxValue, BaseWin.ResolveNextSerialNumber(new[] { long.MaxValue }));
    }

    [Theory]
    [InlineData(25, 25, int.MinValue, 0)]
    [InlineData(25, 25, -1, 24)]
    [InlineData(25, 25, -10, 15)]
    [InlineData(25, 25, 1, 25)]
    [InlineData(25, 25, int.MaxValue, 24)]
    [InlineData(0, 0, -1, -1)]
    public void SerialNavigation_FromNewLastPlusOneFetchesExisting(
        int current, int count, int offset, int expected)
    {
        Assert.Equal(expected, BaseWin.ResolveSerialNavigationTarget(current, count, offset));
    }

    [Fact]
    public void SerialFieldsEverywhereAreSearchOnlyAndOpeningIsNew()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");

        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("LangDirSv.WesternDigits(numberBox.Text", baseWin);
        Assert.Contains("numberBox.IsReadOnly = false;", baseWin);
        Assert.Contains("numberBox.Text = LangDirSv.WesternDigits(currentNumber()?.Trim());", baseWin);
        Assert.Contains("AttachSerialSearch(numberBox, fetchByNumber, currentNumber);", baseWin);

        var serialWindows = new[]
        {
            "MatCard.xaml.cs", "AccCard.xaml.cs", "CatWin.xaml.cs",
            "WhsWin.xaml.cs", "InvoiceWin.cs", "OrdWin.cs",
            "MfgWin.cs", "PurRqW.cs", "ChqWin.cs"
        };
        foreach (var file in serialWindows)
            Assert.Contains("AttachSerialSearch(", Read("app", "Views", file));
        foreach (var file in new[] { "CshWin.cs", "JrnWin.cs" })
            Assert.Contains("CreateRecordNumberBar(", Read("app", "Views", file));

        // Owner 2026-12-11: serial group at END of reading direction
        // (right LTR, left RTL), pinned centrally in BaseWin.
        Assert.Contains("FlowAlign.End(bar);", baseWin);
        Assert.Contains("FlowAlign.End(panel);", baseWin);
        Assert.DoesNotContain("FlowAlign.Start(bar)", baseWin);
        Assert.DoesNotContain("FlowAlign.Start(panel)", baseWin);
        Assert.Contains("FlowAlign.End(_docNoHost);", Read("app", "Views", "InvoiceWin.cs"));
        foreach (var file in new[] { "OrdWin.cs", "MfgWin.cs", "ChqWin.cs" })
            Assert.Contains("headerForm, 0, 2,", Read("app", "Views", file));
        Assert.Contains("AddField(header,2,0,", Read("app", "Views", "PurRqW.cs"));
        foreach (var file in new[] { "MatCard.xaml", "AccCard.xaml", "CatWin.xaml", "WhsWin.xaml" })
        {
            var xaml = Read("app", "Views", file);
            var bar = xaml.Substring(xaml.IndexOf("RecordNavigationBar", StringComparison.Ordinal) - 400, 400);
            Assert.Contains("AlignEnd", bar);
        }

        // Typed search text is never the stored identity.
        Assert.DoesNotContain("DocNo = _txtDocNo.Text", Read("app", "Views", "InvoiceWin.cs"));
        Assert.DoesNotContain("DocNo = _txtDocNo.Text", Read("app", "Views", "OrdWin.cs"));
        Assert.DoesNotContain("BatchDocNo = string.IsNullOrWhiteSpace(_txtDocNo.Text)", Read("app", "Views", "ChqWin.cs"));
        Assert.DoesNotContain("PurchaseRequisition,_number.Text", Read("app", "Views", "PurRqW.cs"));
        Assert.Contains("_doc.DocNo = _doc.DocId > 0 ? _doc.DocNo : string.Empty;", Read("app", "Views", "InvoiceWin.cs"));
        Assert.Contains("BatchDocNo = string.IsNullOrWhiteSpace(_storedDocNo)", Read("app", "Views", "ChqWin.cs"));

        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            var section = json.Substring(json.IndexOf("\"RecordNavigation\"", StringComparison.Ordinal));
            Assert.Contains("\"NotFound\"", section[..Math.Min(500, section.Length)]);
        }
    }

    [Fact]
    public void MaterialsDirectoryIsTreeOnlyAndCategoryCardIsSeparate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");

        var xaml = Read("app", "Views", "MtDrW.xaml");
        var code = Read("app", "Views", "MtDrW.xaml.cs");
        Assert.Contains("TvItems", xaml);
        Assert.Contains("TxtSearch", xaml);
        Assert.DoesNotContain("CategoryPanel", xaml);
        Assert.DoesNotContain("TxtCatCardNo", xaml);
        Assert.DoesNotContain("MaterialPanel", xaml);
        Assert.DoesNotContain("OneWindow", code);
        Assert.Contains("new CatWin", code);
        Assert.Contains("window.OpenCategory(item.Id, beginEdit);", code);
        Assert.Contains("window.SetNewParentCode(ParentCodeForNewCategory());", code);
        Assert.Contains("OpenMaterialCard(item);", code);
        Assert.Contains("MatDirWin.CreateDirectory()", Read("app", "Views", "MWin.xaml.cs"));
        Assert.Contains("public bool OpenCategory(long categoryId", Read("app", "Views", "CatWin.xaml.cs"));
    }

    [Fact]
    public void MaterialGroupsWindowHasTwoVerticalEdgeTightSections()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");

        var xaml = Read("app", "Views", "MtGrW.xaml");
        var code = Read("app", "Views", "MtGrW.xaml.cs");
        // Section 1 (groups) above section 2 (linked materials): vertical, not side by side.
        Assert.True(xaml.IndexOf("GrpGroups", StringComparison.Ordinal)
            < xaml.IndexOf("GrpMaterials", StringComparison.Ordinal));
        Assert.Contains("GrpGroups\" Grid.Row=\"0\"", xaml);
        Assert.Contains("GrpMaterials\" Grid.Row=\"1\"", xaml);
        // Group fields and table live in section 1; search and materials table in section 2.
        var section1 = xaml[xaml.IndexOf("GrpGroups", StringComparison.Ordinal)..xaml.IndexOf("GrpMaterials", StringComparison.Ordinal)];
        Assert.Contains("TxtGroupName", section1);
        Assert.Contains("GridGroups", section1);
        var section2 = xaml[xaml.IndexOf("GrpMaterials", StringComparison.Ordinal)..];
        Assert.Contains("TxtSearch", section2);
        Assert.Contains("GridMaterials", section2);
        // Tables start at the window edge and stretch full width, never centered.
        Assert.Contains("GridGroups\" Grid.Row=\"1\"", xaml);
        Assert.True(xaml.Split("HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Stretch\"").Length - 1 >= 4);
        // Each group loads and saves only its own linked materials.
        Assert.Contains("LoadMemberIds(groupId)", code);
        Assert.Contains("SaveMembers(groupId", code);
        Assert.Contains("SectionMaterials", code);
    }
}
