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
    public void DirectoryParentCode_DoesNotUseOfferGroupAsCategoryParent()
    {
        var item = new MatDirListItem
        {
            Category = " ",
            GroupCode = "GRP-01"
        };

        Assert.Null(item.DirectoryParentCode);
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
    public void MaterialGroupAndStockQueriesUseProviderCompatibleDeletePredicates()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var inventory = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("private static string NotDeletedSql(string column)", inventory);
        Assert.Contains("=> $\"COALESCE({column}, 0) = 0\";", inventory);
        Assert.Contains("private static string ActiveSql(string column)", inventory);
        Assert.Contains("=> $\"{column} = 1\";", inventory);

        var stockCountStart = inventory.IndexOf("public static List<StockRec> LoadStockRows", StringComparison.Ordinal);
        var stockCountEnd = inventory.IndexOf("public static", stockCountStart + 1, StringComparison.Ordinal);
        Assert.True(stockCountStart >= 0 && stockCountEnd > stockCountStart);
        var stockCountQuery = inventory[stockCountStart..stockCountEnd];
        Assert.Contains("COALESCE(m.is_stocked, 1) = 1", stockCountQuery);
        Assert.Contains("COALESCE(m.is_service, 0) = 0", stockCountQuery);
        Assert.Contains("COALESCE(m.is_stocked, TRUE) = TRUE", stockCountQuery);
        Assert.Contains("EnsureStockLedgerSchema(connection);", stockCountQuery);
        Assert.Contains("Inventory stock ledger schema is incomplete", inventory);

        var groups = Read("app", "SvcApp", "ItemsGroupRepo.cs");
        Assert.Contains("var activeGroupPredicate = DatabaseRuntime.IsPostgreSql()", groups);
        Assert.Contains("COALESCE(is_deleted, 0) = 0", groups);
        var promotions = Read("app", "SvcApp", "GroupPromotionRepo.cs");
        Assert.Contains("const string groupNotDeleted = \"COALESCE(is_deleted, 0) = 0\";", promotions);

        var categoryInventory = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("private static string NotDeletedSql(string column)", categoryInventory);
        Assert.Contains("=> $\"COALESCE({column}, 0) = 0\";", categoryInventory);
        Assert.Contains("=> $\"{column} = 1\";", categoryInventory);
        Assert.Contains("DatabaseFlag(record.IsActive)", categoryInventory);

        var pricing = Read("src", "Infra", "SalesPricing.cs");
        Assert.Contains("const string notDeletedMaterialGroup = \"COALESCE(mg.is_deleted, 0) = 0\";", pricing);
        Assert.Contains("r.is_deleted = FALSE", pricing);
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
    public void MaterialCardRecordNavigatorUsesSharedRtlAwareControls()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var xaml = Read("app", "Views", "MatCard.xaml");
        Assert.DoesNotContain("MatCardNavButtonStyle", xaml);
        var navStart = xaml.IndexOf("Tag=\"RecordNavigationBar\"", StringComparison.Ordinal);
        var navEnd = xaml.IndexOf("</StackPanel>", navStart, StringComparison.Ordinal);
        Assert.True(navStart >= 0 && navEnd > navStart);
        var nav = xaml.Substring(navStart, navEnd - navStart);
        Assert.Contains("RecordNavButtonStyle", nav);
        Assert.DoesNotContain("FlowAlign.LtrContent", nav);
        Assert.DoesNotContain("FlowAlign.AlignEnd", nav);

        var theme = Read("app", "Themes", "VisuId.xaml");
        var styleStart = theme.IndexOf("x:Key=\"RecordNavButtonStyle\"", StringComparison.Ordinal);
        var styleEnd = theme.IndexOf("</Style>", styleStart, StringComparison.Ordinal);
        Assert.True(styleStart >= 0 && styleEnd > styleStart);
        var sharedStyle = theme.Substring(styleStart, styleEnd - styleStart);
        Assert.Contains("Value=\"RightToLeft\"", sharedStyle);
        Assert.Contains("Value=\"▶|\"", sharedStyle);
        Assert.Contains("Value=\"|◀\"", sharedStyle);
    }

    [Fact]
    public void MaterialGroupPickerFiltersTheIndependentGroupMasterWithoutChangingMaterialNumber()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MatCard.xaml.cs"));
        Assert.Contains("private bool FilterItemsGroup(object item)", code);
        Assert.Contains("option.Display.Contains(query", code);
        Assert.Contains("option.Key.Contains(query", code);
        Assert.Contains("private void ItemsGroupSearchText_Changed", code);
        Assert.Contains("_itemsGroupView.Refresh()", code);
        var setGroupStart = code.IndexOf("public void SetNewItemsGroup(", StringComparison.Ordinal);
        var setGroupEnd = code.IndexOf("\n    public void SetNewCategory(", setGroupStart, StringComparison.Ordinal);
        Assert.True(setGroupStart >= 0 && setGroupEnd > setGroupStart);
        Assert.DoesNotContain("RefreshNewMaterialCodePreview", code[setGroupStart..setGroupEnd]);
    }

    [Fact]
    public void MaterialCardDefaultViewportShowsTheFullDescriptionForm()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MatCard.xaml"));
        Assert.Contains("Height=\"720\"", xaml);
        Assert.Contains("Padding=\"0,0,0,10\"", xaml);
        Assert.Contains("VerticalScrollBarVisibility=\"Auto\"", xaml);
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
    [InlineData(25, 25, 1, 25)]
    [InlineData(25, 25, 10, 25)]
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
        var code = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MatCard.xaml.cs"));

        Assert.Contains("_index = _cache.Count;", code);
        var normalizedCode = code.Replace("\r\n", "\n", StringComparison.Ordinal);
        var editStart = normalizedCode.IndexOf("SetEditMode(true);", StringComparison.Ordinal);
        var navAfterEdit = editStart < 0
            ? -1
            : normalizedCode.IndexOf("UpdateNav();", editStart, StringComparison.Ordinal);
        Assert.True(editStart >= 0 && navAfterEdit > editStart, "New material setup must enable editing before refreshing navigation.");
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
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("LangDirSv.WesternDigits(numberBox.Text", baseWin);
        Assert.Contains("numberBox.IsReadOnly = false;", baseWin);
        Assert.Contains("numberBox.Text = typed;", baseWin);
        Assert.Contains("numberBox.Text = LangDirSv.WesternDigits(currentNumber()?.Trim());", baseWin);
        Assert.Contains("AttachSerialSearch(numberBox, fetchByNumber, currentNumber);", baseWin);

        var serialWindows = new[]
        {
            "MatCard.xaml.cs", "AccCard.xaml.cs", "CatWin.xaml.cs",
            "WhsWin.xaml.cs", "InvoiceWin.cs", "OrdWin.cs",
            "MfgWin.cs", "PurRqW.cs", "ChqWin.cs"
        };
        foreach (var file in serialWindows)
        {
            var code = Read("app", "Views", file);
            Assert.True(
                code.Contains("AttachSerialSearch(", StringComparison.Ordinal) ||
                code.Contains("CreateRecordNumberBar(", StringComparison.Ordinal),
                $"{file} must use the shared serial-search navigation contract.");
        }
        foreach (var file in new[] { "CshWin.cs", "JrnWin.cs" })
            Assert.Contains("CreateRecordNumberBar(", Read("app", "Views", file));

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
    public void MaterialCardUsesCategoryMasterAndSeparateOfferGroupMaster()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MatCard.xaml"));
        var code = File.ReadAllText(Path.Combine(dir.FullName, "app", "Views", "MatCard.xaml.cs"));
        var categoryStart = code.IndexOf("private void InitCategories(", StringComparison.Ordinal);
        var categoryEnd = code.IndexOf("private static List<MatRepo.ProductCategoryRec> OrderCategoriesAsTree", categoryStart, StringComparison.Ordinal);
        Assert.True(categoryStart >= 0 && categoryEnd > categoryStart);
        var categoryBlock = code[categoryStart..categoryEnd];
        Assert.Contains("MatRepo.LoadProductCategories()", categoryBlock);
        Assert.DoesNotContain("MatRepo.LoadGroups()", categoryBlock);
        Assert.Contains("App.CurrentLanguageCode", categoryBlock);
        Assert.Contains("category.NameEn", categoryBlock);

        var groupStart = code.IndexOf("private void InitItemsGroups(", StringComparison.Ordinal);
        var groupEnd = code.IndexOf("private void SetSelectedItemsGroup(", groupStart, StringComparison.Ordinal);
        Assert.True(groupStart >= 0 && groupEnd > groupStart);
        Assert.Contains("MatRepo.LoadGroups()", code[groupStart..groupEnd]);
        Assert.DoesNotContain("MatRepo.LoadProductCategories()", code[groupStart..groupEnd]);
        Assert.Contains("x:Name=\"CmbItemsGroup\"", xaml);
        Assert.Contains("IsEditable=\"True\"", xaml);
        Assert.Contains("DropDownOpened=\"ItemsGroup_DropDownOpened\"", xaml);
        Assert.DoesNotContain("BtnGroupSearch", xaml);
        Assert.DoesNotContain("GroupSearch_Click", code);
        Assert.Contains("private bool FilterItemsGroup(object item)", code);
        Assert.Contains("option.Display.Contains(query", code);
        Assert.Contains("private void ItemsGroup_SelectionChanged", code);
        var directory = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MtDrW.xaml.cs"));
        Assert.Contains("window.SetNewCategory(parentCategoryCode);", directory);
        Assert.DoesNotContain("window.SetNewItemsGroup(parentGroupCode);", directory);
    }

    [Fact]
    public void MaterialCardGroupClearPreservesIndependentGroupMemberships()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var inventory = File.ReadAllText(Path.Combine(dir!.FullName, "app", "SvcApp", "Inventory.cs"));
        var clearStart = inventory.IndexOf("if (string.IsNullOrWhiteSpace(groupCode))", StringComparison.Ordinal);
        var clearEnd = inventory.IndexOf("// The card owns one primary group. Remove only", clearStart, StringComparison.Ordinal);
        Assert.True(clearStart >= 0 && clearEnd > clearStart);

        var clearBlock = inventory[clearStart..clearEnd];
        Assert.Contains("previousGroupCode", clearBlock);
        Assert.Contains("AND itm_grp_id IN", clearBlock);
        Assert.Contains("itm_grp_code = $previousGroup", clearBlock);
        Assert.DoesNotContain("WHERE company_id = $company AND material_id = $material", clearBlock);
    }

    [Fact]
    public void MaterialGroupSelectionDoesNotDriveMaterialCodeSequence()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var code = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "MatCard.xaml.cs"));
        var setGroupStart = code.IndexOf("public void SetNewItemsGroup(", StringComparison.Ordinal);
        var setGroupEnd = code.IndexOf("\n    public void SetNewCategory(", setGroupStart, StringComparison.Ordinal);
        Assert.True(setGroupStart >= 0 && setGroupEnd > setGroupStart);
        Assert.DoesNotContain("RefreshNewMaterialCodePreview", code[setGroupStart..setGroupEnd]);

        var previewStart = setGroupEnd;
        var previewEnd = code.IndexOf("// ================================================================", previewStart, StringComparison.Ordinal);
        Assert.True(previewEnd > previewStart);
        var previewBlock = code[previewStart..previewEnd];
        Assert.Contains("GetComboKey(CmbCategory)", previewBlock);
        Assert.Contains("MatRepo.PreviewCodeForCategory(categoryCode)", previewBlock);
        Assert.DoesNotContain("GetSelectedGroupCode()", previewBlock);
    }

    [Fact]
    public void MaterialDirectoryAndOfferGroupsUseIndependentMasters()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var directory = Read("app", "Views", "MtDrW.xaml.cs");
        Assert.Contains("MatRepo.LoadProductCategories(includeInactive: true)", directory);
        Assert.DoesNotContain("MatRepo.LoadGroups()", directory);
        Assert.Contains("MatRepo.SoftDeleteProductCategory(record.Id)", directory);

        var groups = Read("app", "Views", "ItemsGroupWin.xaml.cs");
        Assert.DoesNotContain("new CatWin", groups);
        Assert.DoesNotContain("ParentName", groups);
        Assert.Contains("ItemsGroupRepo.SaveMembers", groups);

        var categoryCard = Read("app", "Views", "CatWin.xaml.cs");
        Assert.Contains("MatRepo.SaveProductCategory(record, _isNew)", categoryCard);
        Assert.Contains("MatRepo.SoftDeleteProductCategory(deletedId)", categoryCard);
    }

    [Fact]
    public void CategoryCardLayoutMirrorsDirectoryAndCardAcrossReadingDirections()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "CatWin.xaml.cs"));

        Assert.Contains("Grid.SetColumn(DirectoryPane, 1);", code);
        Assert.Contains("Grid.SetColumn(CardPane, 0);", code);
        Assert.Contains("new GridLength(7, GridUnitType.Star)", code);
        Assert.Contains("new GridLength(3, GridUnitType.Star)", code);
        Assert.Contains("inherited window FlowDirection mirrors", code);
    }

    [Fact]
    public void MaterialsDirectoryIsTreeOnlyAndCategoryCardIsSeparate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var xaml = Read("app", "Views", "MtDrW.xaml");
        var code = Read("app", "Views", "MtDrW.xaml.cs");
        Assert.Contains("TvItems", xaml);
        Assert.Contains("TxtSearch", xaml);
        Assert.DoesNotContain("CategoryPanel", xaml);
        Assert.DoesNotContain("TxtCatCardNo", xaml);
        Assert.DoesNotContain("MaterialPanel", xaml);
        Assert.DoesNotContain("OneWindow", code);
        Assert.Contains("new CatWin", code);
        Assert.Contains("window.OpenCategory(item.CategoryId ?? string.Empty, beginEdit);", code);
        Assert.Contains("window.SetNewParentCategoryId(ParentCategoryIdForNewCategory());", code);
        Assert.Contains("OpenMaterialCard(item);", code);
        Assert.Contains("MatDirWin.CreateDirectory()", Read("app", "Views", "MWin.xaml.cs"));
        Assert.Contains("public bool OpenCategory(string categoryId", Read("app", "Views", "CatWin.xaml.cs"));
    }

    [Fact]
    public void WarehouseWindowImprovementsPreserveCompactAndResponsiveBehavior()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var directoryXaml = Read("app", "Views", "MtDrW.xaml");
        var directoryCode = Read("app", "Views", "MtDrW.xaml.cs");
        Assert.Contains("Width=\"620\" Height=\"860\"", directoryXaml);
        Assert.Contains("Visibility=\"Collapsed\"", directoryXaml);
        Assert.Contains("WorkAreaCapExempt => true", directoryCode);

        var baseWindow = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("protected virtual bool WorkAreaCapExempt => false;", baseWindow);
        Assert.Contains("WorkAreaCapExempt ? 1.0 : WorkAreaSizeCapFraction", baseWindow);
    }

    [Fact]
    public void WarehouseAndMaterialWindowVisualsUseSharedSelectionAndSizing()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var materialCard = Read("app", "Views", "MatCard.xaml");
        Assert.Contains("SelectionUnit=\"CellOrRowHeader\"", materialCard);
        Assert.Contains("RowHeight=\"{DynamicResource TableRowHeight}\"", materialCard);

        var materialPicker = Read("app", "Views", "SerWin.xaml");
        Assert.Contains("BasedOn=\"{StaticResource VisuDataGridRowStyle}\"", materialPicker);
        Assert.Contains("TableSelectedBrush", materialPicker);

        var groups = Read("app", "Views", "ItemsGroupWin.xaml");
        Assert.Contains("Grid.Row=\"0\" Margin=\"0,0,0,4\"", groups);
        Assert.Contains("Grid.Row=\"2\" Margin=\"0,4,0,0\"", groups);
        Assert.DoesNotContain("<ColumnDefinition Width=\"2.1*\"/>", groups);
        Assert.DoesNotContain("<ColumnDefinition Width=\"1.1*\"/>", groups);
    }

    [Fact]
    public void CentralActionButtonsReflectSaveEditAndDeleteState()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = File.ReadAllText(Path.Combine(dir!.FullName, "app", "Views", "BaseWin.cs"));

        Assert.Contains("MainVerbForSegment", code);
        Assert.Contains("StartsWith(\"Edit\"", code);
        Assert.Contains("ApplyMainButtonStates", code);
        Assert.Contains("\"VisuDangerButtonStyle\"", code);
        Assert.Contains("_stateStyledButtons.Add(button)", code);
    }

    [Fact]
    public void MaterialListDefersEmptyUnfilteredLoads()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var reportBase = Read("app", "Views", "RptBase.cs");
        var materialList = Read("app", "Views", "MatMoveWin.cs");
        Assert.Contains("protected virtual bool LoadOnOpen => true;", reportBase);
        Assert.Contains("if (LoadOnOpen)", reportBase);
        Assert.Contains("protected override bool LoadOnOpen => false;", materialList);
        Assert.Contains("if (search.Length == 0)", materialList);
        var listStart = materialList.IndexOf("public sealed class MatListWin", StringComparison.Ordinal);
        var listEnd = materialList.IndexOf("// ---- merged from", listStart, StringComparison.Ordinal);
        Assert.True(listStart >= 0 && listEnd > listStart);
        var materialListBlock = materialList[listStart..listEnd];
        Assert.DoesNotContain("MaterialGroupFilter", materialListBlock);
    }

    [Fact]
    public void InventoryMovementReportsUseLocalizedMaterialNames()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));

        var queries = Read("app", "SvcApp", "Rpt.cs");
        var movementWindow = Read("app", "Views", "MatMoveWin.cs");
        Assert.Contains("COALESCE(NULLIF(m.name_en, ''), m.name, '') AS MaterialNameEn", queries);
        Assert.Contains("? \"COALESCE(m.name, '')\" : \"COALESCE(NULLIF(m.name_en, ''), m.name, '')\"", queries);
        Assert.Contains("r.GetValueOrDefault(\"MaterialNameEn\") ?? r.GetValueOrDefault(\"MaterialName\")", movementWindow);
    }

}
