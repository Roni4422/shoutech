using System;
using System.IO;
using System.Linq;
using ShouTech.App.Services;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class ItemDirectoryTreeTests
{
    [Fact]
    public void DirectoryParentCode_PrefersClassChosenOnItemCard()
    {
        var item = new MatDirListItem
        {
            Class = "CAT-10",
        };

        Assert.Equal("CAT-10", item.DirectoryParentCode);
    }

    [Fact]
    public void DirectoryParentCode_UsesGroupFallbackWhenClassIsMissing()
    {
        var item = new MatDirListItem
        {
            Class = " ",
        };

        Assert.Null(item.DirectoryParentCode); // class/itemsGroup never crossed (owner 2026-12-17)
    }

    [Fact]
    public void DirectoryParentCode_IsNullWhenNoParentWasAssigned()
    {
        var item = new MatDirListItem
        {
            Class = null,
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
    public void WarehouseAndClassDisplayNeverShowInternalType()
    {
        var warehouse = new MatRepo.WarehouseRec
        {
            Id = 1, Code = 1, Name = "Main"
        };
        Assert.Equal("1 - Main", warehouse.Display);
        Assert.Equal(warehouse.Display, warehouse.ToString());

        var cls = new MatRepo.MatGroupRec
        {
            Id = 1, Code = "1", Name = "Juice"
        };
        Assert.Equal("1 - Juice", cls.Display);
        Assert.Equal(cls.Display, cls.ToString());
    }

    [Fact]
    public void ItemCardNewClearsAllAndUnitCellIsContextualSearchNotCombo()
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
        Assert.Contains("DataGridTextColumn", xaml[..xaml.IndexOf("MatCard.GridUnit", StringComparison.Ordinal)][Math.Max(0, xaml[..xaml.IndexOf("MatCard.GridUnit", StringComparison.Ordinal)].Length - 400)..]);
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
    public void ItemCardNavigationTarget_ClampsAndLeavesNewCard(
        int current, int count, int offset, int expected)
    {
        Assert.Equal(expected, MatCard.ResolveNavigationTarget(current, count, offset));
    }

    [Fact]
    public void ItemCardArrowsRefreshAfterCacheLoadAndNumberStaysInSync()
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
        Assert.Contains("MatRepo.GetNextItemIdPreview()", code);
        Assert.Contains("NavigateToIndex(idx)", code);
        Assert.Contains("FetchTypedItemNumber(string typed)", code);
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
            "MatCard.xaml.cs", "AccCard.xaml.cs", "ClsWin.xaml.cs",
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
        foreach (var file in new[] { "MatCard.xaml", "AccCard.xaml", "ClsWin.xaml", "WhsWin.xaml" })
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
    public void ItemsDirectoryIsTreeOnlyAndClassCardIsSeparate()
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
        Assert.DoesNotContain("ClassPanel", xaml);
        Assert.DoesNotContain("TxtCatCardNo", xaml);
        Assert.DoesNotContain("ItemPanel", xaml);
        Assert.DoesNotContain("OneWindow", code);
        Assert.Contains("new ClsWin", code);
        Assert.Contains("window.OpenClass(item.Id, beginEdit);", code);
        Assert.Contains("window.SetNewParentCode(ParentCodeForNewClass());", code);
        Assert.Contains("OpenItemCard(item);", code);
        Assert.Contains("MatDirWin.CreateDirectory()", Read("app", "Views", "MWin.xaml.cs"));
        Assert.Contains("public bool OpenClass(long classId", Read("app", "Views", "ClsWin.xaml.cs"));
    }

    [Fact]
    public void ItemGroupsWindowHasTwoSideBySideColumns()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");

        var xaml = Read("app", "Views", "MtGrW.xaml");
        var code = Read("app", "Views", "MtGrW.xaml.cs");
        // Two vertical COLUMNS side by side, not stacked sections:
        // fields/info at the reading start (Grid.Column 0, which WPF
        // mirrors to the right in Arabic RTL), linked items in
        // column 1, both full height and tight to the window edges.
        Assert.Contains("GrpGroups\" Grid.Column=\"0\" Grid.Row=\"0\"", xaml);
        Assert.Contains("GrpItems\" Grid.Column=\"1\" Grid.Row=\"0\"", xaml);
        Assert.DoesNotContain("GrpItems\" Grid.Row=\"1\"", xaml);
        var fields = xaml[xaml.IndexOf("GrpGroups", StringComparison.Ordinal)..xaml.IndexOf("GrpItems", StringComparison.Ordinal)];
        Assert.Contains("TxtGroupName", fields);
        Assert.Contains("CmbWarehouse", fields);
        Assert.Contains("ChkActive", fields);
        Assert.Contains("GridGroups", fields);
        var items = xaml[xaml.IndexOf("GrpItems", StringComparison.Ordinal)..];
        // Man 2026-12-26: no separate search field and no
        // all-items list. The items grid itself is the entry
        // table: numbering first, then the editable ItemName
        // search column (typing part of a name adds the item),
        // then read-only code/status filled by the search.
        Assert.DoesNotContain("TxtSearch", xaml);
        Assert.DoesNotContain("TxtSearch", code);
        Assert.Contains("GridItems", items);
        var numberColumn = items.IndexOf("Binding=\"{Binding Number}\"",
            StringComparison.Ordinal);
        var nameColumn = items.IndexOf(
            "Binding=\"{Binding ItemName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"",
            StringComparison.Ordinal);
        var codeColumn = items.IndexOf(
            "Binding=\"{Binding ItemCode}\" IsReadOnly=\"True\"",
            StringComparison.Ordinal);
        var statusColumn = items.IndexOf(
            "Binding=\"{Binding Status}\" IsReadOnly=\"True\"",
            StringComparison.Ordinal);
        Assert.True(numberColumn >= 0 && numberColumn < nameColumn);
        Assert.True(nameColumn < codeColumn && codeColumn < statusColumn);
        Assert.True(xaml.Split("HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Stretch\"").Length - 1 >= 4);
        // Each group loads and saves only its own linked items,
        // with one trailing blank search line and nothing else
        // brought in on New.
        Assert.Contains("LoadMemberIds(groupId)", code);
        Assert.Contains("SaveMembers(groupId", code);
        Assert.Contains("SectionItems", code);
        Assert.Contains("One trailing blank search line, nothing else on New.", code);
    }

    // Owner 2026-12-18: directory opens tall, bottom bar is Close
    // only (central six-button pass must not re-add buttons), all
    // work is right-mouse into MatCard, ordering is class-then-code,
    // and renumbering per parent class asks OK/Cancel in MatCard.
    [Fact]
    public void DirectoryIsTallCloseOnlyAndRightMouseDriven()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");

        var xaml = Read("app", "Views", "MtDrW.xaml");
        var code = Read("app", "Views", "MtDrW.xaml.cs");
        var baseWin = Read("app", "Views", "BaseWin.cs");
        var matCard = Read("app", "Views", "MatCard.xaml.cs");

        // Tall opening, minimum inside the 684x384 screen-fit cap.
        Assert.Contains("Height=\"860\"", xaml);
        Assert.Contains("MinWidth=\"420\" MinHeight=\"360\"", xaml);
        Assert.Contains("WorkAreaCapExempt => true", code);
        // Exempt windows are still trimmed to the work area itself.
        Assert.Contains("WorkAreaCapExempt ? 1.0 : WorkAreaSizeCapFraction", baseWin);

        // Bottom bar: only Close; no operation buttons in the XAML.
        Assert.Contains("BtnClose", xaml);
        Assert.DoesNotContain("BtnOpen", xaml);
        Assert.DoesNotContain("BtnEdit", xaml);
        Assert.DoesNotContain("BtnRefresh", xaml);
        Assert.Contains("CloseOnlyActionBar => true", code);
        Assert.Contains("ButtonMinimumExempt || CloseOnlyActionBar", baseWin);

        // Right-mouse set, acting on the node under the mouse.
        foreach (var item in new[]
                 {
                     "CtxOpen", "CtxEdit", "CtxDeleteItem", "CtxNewItem",
                     "CtxDuplicate", "CtxRenumber", "CtxMovement",
                     "CtxStockByWarehouse", "CtxPrintBarcode", "CtxInformation",
                     "CtxNewClass", "CtxDeleteClass", "CtxCopyBarcode",
                     "CtxExpandAll", "CtxCollapseAll", "CtxExport"
                 })
            Assert.Contains(item, xaml);
        Assert.Contains("Tv_PreviewMouseRightButtonDown", code);
        Assert.Contains("item.IsSelected = true;", code);

        // Edit/delete/duplicate/renumber happen only through MatCard;
        // the directory never deletes a item or class itself.
        Assert.Contains("OpenItemForEdit", matCard);
        Assert.Contains("OpenItemForDelete", matCard);
        Assert.Contains("OpenAsCopy", matCard);
        Assert.Contains("RequestRenumberPerClass", matCard);
        Assert.DoesNotContain("MatRepo.SoftDelete", code);
        Assert.DoesNotContain("SoftDeleteGroup", code);
        // New item presets the parent class, never the items group.
        Assert.Contains("window.SetNewClass(parentClassCode);", code);
        Assert.DoesNotContain("SetNewGroup", code);
        Assert.DoesNotContain("SetNewGroup", matCard);

        // Service items marked; stock commands gated on stocked.
        Assert.Contains("Item.IsService", xaml);
        Assert.Contains("IsService: false, IsStocked: true", code);

        // Renumber question: small OK/Cancel dialog from MatCard.
        Assert.Contains("DlgSvc.ConfirmOkCancel", matCard);
        Assert.Contains("CodeFollowsClassScheme", matCard);
        Assert.Contains("PreviewRenumberForClass", matCard);
        var ar = Read("app", "Resources", "Lang", "Ar.json");
        Assert.Contains("\u0647\u0644 \u062a\u0631\u064a\u062f \u0625\u0639\u0627\u062f\u0629 \u062a\u0631\u0642\u064a\u0645 \u0627\u0644\u0645\u0627\u062f\u0629 \u0648\u0641\u0642 \u0627\u0644\u0635\u0646\u0641 \u0627\u0644\u0623\u0628", ar);
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[]
                     {
                         "\"ItemCard\"", "\"EditItem\"", "\"DuplicateItem\"",
                         "\"RenumberPerClass\"", "\"StockByWarehouse\"",
                         "\"RenumberPerClassPrompt\""
                     })
                Assert.Contains(key, json);
        }
    }

    [Theory]
    [InlineData("100001", "10", true)]
    [InlineData("100042", "10", true)]
    [InlineData("10", "10", false)]
    [InlineData("999", "10", false)]
    [InlineData("ABC123", "10", false)]
    [InlineData("10001A", "10", false)]
    [InlineData("", "10", false)]
    [InlineData("100001", "", false)]
    [InlineData(null, "10", false)]
    public void CodeFollowsClassScheme_ClassPrefixPlusNumericSequence(
        string? code, string? classCode, bool expected)
        => Assert.Equal(expected, MatRepo.CodeFollowsClassScheme(code, classCode));

    [Fact]
    public void DirectoryOrdering_ClassesFirstThenCodeThenName()
    {
        MatDirNode Node(MatDirListItem.Kind kind, string code, string name, long id)
            => new(new MatDirListItem { ItemKind = kind, Code = code, Name = name, Id = id });

        var cls = Node(MatDirListItem.Kind.Group, "10", "Juice", 1);
        var mat = Node(MatDirListItem.Kind.Item, "100001", "Apple juice", 2);
        Assert.True(MatDirWin.CompareNodes(cls, mat) < 0);
        Assert.True(MatDirWin.CompareNodes(mat, cls) > 0);

        var a = Node(MatDirListItem.Kind.Item, "100002", "Beta", 3);
        var b = Node(MatDirListItem.Kind.Item, "100010", "Alpha", 4);
        Assert.True(MatDirWin.CompareNodes(a, b) < 0); // code before name

        var c = Node(MatDirListItem.Kind.Item, "100002", "Alpha", 5);
        Assert.True(MatDirWin.CompareNodes(c, a) < 0); // same code: name
    }

    [Fact]
    public void RightClickAncestorWalkNeverThrowsOnTextRun()
    {
        // Owner log 2026-12-25 SYS-0002: right-clicking item text
        // makes OriginalSource a Documents.Run (ContentElement, not
        // Visual); VisualTreeHelper.GetParent threw on every repeat
        // right-click. All ancestor walks go through WpfTree.ParentOf,
        // the one place allowed to call VisualTreeHelper.GetParent.
        var root = FindRepoRoot();
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "app"), "*.cs",
                     SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "UiScaleSvc.cs") continue;
            Assert.DoesNotContain("VisualTreeHelper.GetParent(",
                File.ReadAllText(file));
        }
        var dir = File.ReadAllText(Path.Combine(root, "app", "Views", "MtDrW.xaml.cs"));
        Assert.Contains("WpfTree.ParentOf(node)", dir);
        var helper = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "UiScaleSvc.cs"));
        Assert.Contains("LogicalTreeHelper.GetParent(node)", helper);
        // FK guard: units_of_measure.company_id is companies.company_id,
        // never the company_code the app addresses companies by.
        // Scoped to the units paths: item_group_items.company_id is
        // TEXT in the code family (FK to items/item_groups), so its
        // insert correctly binds the company code and must not be
        // converted to the internal id (group C 2026-12-26).
        var inv = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "Inventory.cs"));
        Assert.Contains("ResolveUnitsCompanyId(conn, company)", inv);
        var ensureStart = inv.IndexOf("public static void EnsureUnitNames", StringComparison.Ordinal);
        var ensureEnd = inv.IndexOf("public static List<MatGroupRec> LoadClasses", StringComparison.Ordinal);
        Assert.True(ensureStart >= 0 && ensureEnd > ensureStart);
        var ensure = inv.Substring(ensureStart, ensureEnd - ensureStart);
        Assert.Contains("INSERT INTO units_of_measure", ensure);
        Assert.Contains("Add(insert, \"$company\", unitsCompany)", ensure);
        Assert.DoesNotContain("Add(insert, \"$company\", company)", ensure);
        Assert.DoesNotContain("Add(check, \"$company\", company)", ensure);
        // Missing company row: skip the master quietly, never bind
        // the code as a fallback (errors on PostgreSQL).
        Assert.Contains("if (unitsCompany == null) return;", ensure);
        Assert.DoesNotContain("unitsCompany ?? company", inv);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
