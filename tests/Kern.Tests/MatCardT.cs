using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Kern.Tests;

/// <summary>MatCard layout + itemsGroup picker guards (owner live
/// defect 2026-12-17): at the capped opening size (684x384 on a
/// 1366x768 screen) the sections panel, form fields, checkbox row
/// and footer buttons clipped/overlapped, labels ghosted during
/// resize, and the itemsGroup picker opened empty with an
/// unlocalized English 'No group' button. Pins: sidebar inside the
/// layout grid and scrollable, header+panels in a ScrollViewer,
/// record navigation on its own row (not starving the form fields
/// from an Auto side column), checkbox/footer rows wrap, overflow
/// clipped, picker reloads groups fresh and lists item_groups
/// rows, 'No group' localized in all four catalogs, and no
/// hardcoded English Content literals in card XAML without a
/// localization key.</summary>
public sealed class MatCardT
{
    [Fact]
    public void MatCardLayoutFitsCappedOpeningSize()
    {
        var xaml = Read("app", "Views", "MatCard.xaml");

        // Declared minimum stays within the 684x384 screen-fit cap.
        var minW = int.Parse(Regex.Match(xaml, "MinWidth=\"(\\d+)\"").Groups[1].Value);
        var minH = int.Parse(Regex.Match(xaml, "MinHeight=\"(\\d+)\"").Groups[1].Value);
        Assert.True(minW <= 684, $"MinWidth {minW} exceeds cap");
        Assert.True(minH <= 384, $"MinHeight {minH} exceeds cap");

        // Sections sidebar is a grid column (not an overlay) and scrolls.
        Assert.Contains("<ColumnDefinition Width=\"136\"/>", xaml, StringComparison.Ordinal);
        Assert.Contains("<Border Grid.Column=\"0\"", xaml, StringComparison.Ordinal);
        Assert.True(Regex.Matches(xaml, "<ScrollViewer").Count >= 2,
            "sidebar and content must both scroll at capped height");
        Assert.Contains("HorizontalScrollBarVisibility=\"Disabled\"", xaml, StringComparison.Ordinal);

        // Record navigation sits on its own row above the full-width
        // form; the old Auto side column squeezed fields to ~0.
        Assert.Contains("<StackPanel Grid.Row=\"0\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Tag=\"RecordNavigationBar\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Record navigation -->\n\n                        <StackPanel Grid.Column=\"1\"",
            xaml, StringComparison.Ordinal);

        // Checkbox rows and footer actions wrap instead of clipping.
        Assert.True(Regex.Matches(xaml, "<WrapPanel").Count >= 4,
            "checkbox rows + footer actions must wrap");
        Assert.DoesNotContain("Orientation=\"Horizontal\"\n                                        Margin=\"0,5,0,3\"",
            xaml, StringComparison.Ordinal);

        // Overflow is clipped so labels cannot ghost over neighbours
        // during resize (WPF does not clip by default).
        Assert.Contains("ClipToBounds=\"True\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void MatCardFieldsUseCentralCompactHeightUniformly()
    {
        // Owner defect 2026-12-17: the Type combo rendered taller
        // than the neighbouring itemsGroup field. Cause: MatCard's
        // local FieldBox/FieldCombo styles overrode the central
        // dynamic FieldHeight minimum with ControlHeight, and the
        // combo template then outgrew the text field. Both local
        // styles must pin the central FieldHeight, and no form
        // field may carry an explicit deviating Height/MinHeight.
        var xaml = Read("app", "Views", "MatCard.xaml");
        Assert.Equal(2, Regex.Matches(xaml,
            "<Setter Property=\"MinHeight\" Value=\"{DynamicResource FieldHeight}\"/>").Count);
        Assert.DoesNotContain(
            "<Setter Property=\"Height\" Value=\"{DynamicResource ControlHeight}\"/>",
            xaml, StringComparison.Ordinal);
        foreach (Match field in Regex.Matches(xaml,
                     "<(TextBox|ComboBox)[^>]*?(?:/>|>)", RegexOptions.Singleline))
        {
            var chunk = field.Value;
            if (chunk.Contains("TxtNotes", StringComparison.Ordinal)
                || chunk.Contains("TxtItemNo", StringComparison.Ordinal))
                continue; // multiline notes / navigator serial box
            Assert.False(Regex.IsMatch(chunk, "\\b(Height|MinHeight)=\""),
                "explicit field height override: " + chunk[..Math.Min(120, chunk.Length)]);
        }
        // Header margins match the panel fields so label/field
        // pairs share one geometry (Type label adjacency).
        Assert.DoesNotContain("Margin=\"0,3,", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void ItemsGroupPickerReloadsAndListsItemGroups()
    {
        var code = Read("app", "Views", "MatCard.xaml.cs");
        // Fresh reload on picker open (constructor snapshot went stale).
        var picker = code[code.IndexOf("private void GroupSearch_Click", StringComparison.Ordinal)..];
        Assert.Contains("RefreshGroupOptions();", picker, StringComparison.Ordinal);
        Assert.Contains("MatCard.NoGroup", picker, StringComparison.Ordinal);
        Assert.Contains("MatCard.NoGroupsEmpty", picker, StringComparison.Ordinal);
        // Source is the itemsGroup table via MatRepo.LoadGroups,
        // blank legacy status counts as active, nameless groups
        // still list by code.
        Assert.Contains("MatRepo.LoadItemsGroups()", code, StringComparison.Ordinal);
        Assert.Contains("string.IsNullOrWhiteSpace(item.Status)", code, StringComparison.Ordinal);
        Assert.Contains("name = code;", code, StringComparison.Ordinal);
        var inventory = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("FROM item_groups", inventory, StringComparison.Ordinal);
        Assert.Contains("is_deleted IS NULL OR CAST(is_deleted AS TEXT)",
            inventory, StringComparison.Ordinal);
    }

    [Fact]
    public void NoGroupLocalizedInAllFourCatalogs()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"NoGroup\":", json, StringComparison.Ordinal);
            Assert.Contains("\"NoGroupsEmpty\":", json, StringComparison.Ordinal);
        }
        var ar = Read("app", "Resources", "Lang", "Ar.json");
        Assert.DoesNotContain("\"NoGroup\": \"No group\"", ar, StringComparison.Ordinal);
    }

    [Fact]
    public void CardXamlHasNoUnlocalizedEnglishContent()
    {
        var root = FindRepoRoot();
        var cards = Directory.EnumerateFiles(
                Path.Combine(root, "app", "Views"), "*Card.xaml")
            .Concat(new[] { Path.Combine(root, "app", "Views", "ClsWin.xaml") });
        foreach (var file in cards)
        {
            var xaml = File.ReadAllText(file);
            foreach (Match element in Regex.Matches(xaml,
                         "<(Button|CheckBox|RadioButton)[^>]*?(?:/>|>)",
                         RegexOptions.Singleline))
            {
                var chunk = element.Value;
                var content = Regex.Match(chunk, "Content=\"([A-Za-z][A-Za-z ]{1,30})\"");
                if (!content.Success)
                    continue;
                Assert.True(chunk.Contains("LocProps", StringComparison.Ordinal),
                    $"{Path.GetFileName(file)}: unlocalized Content=\"{content.Groups[1].Value}\"");
            }
        }
        // Code-built picker buttons must not hardcode OK/Cancel.
        var bankRec = Read("app", "Views", "BankRecWin.cs");
        Assert.DoesNotContain("Content = \"OK\"", bankRec, StringComparison.Ordinal);
        Assert.DoesNotContain("Content = \"Cancel\"", bankRec, StringComparison.Ordinal);
    }


    [Fact]
    public void ClsWinLayoutFitsCappedOpeningSizeAndIsLocalized()
    {
        // Owner video 2026-12-17: ClsWin at the capped opening
        // size showed English headings/columns in Arabic, labels
        // ghosting over neighbours, and the items table
        // painting over the footer buttons. Causes: the form sat
        // in an Auto row taller than the capped window (starving
        // the table row to zero, no clipping), the heading keys
        // were missing from every catalog, and the grid columns
        // carried no HeaderKey.
        var xaml = Read("app", "Views", "ClsWin.xaml");
        var minW = int.Parse(Regex.Match(xaml, "MinWidth=\"(\\d+)\"").Groups[1].Value);
        var minH = int.Parse(Regex.Match(xaml, "MinHeight=\"(\\d+)\"").Groups[1].Value);
        Assert.True(minW <= 684, $"MinWidth {minW} exceeds cap");
        Assert.True(minH <= 384, $"MinHeight {minH} exceeds cap");

        // Form and table share the height as star rows; the table
        // keeps a minimum visible height and overflow is clipped.
        Assert.Contains("TreeClasses", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("DgItems", xaml, StringComparison.Ordinal);
        Assert.Contains("ClipToBounds=\"True\"", xaml, StringComparison.Ordinal);
        Assert.Contains("<ScrollViewer VerticalScrollBarVisibility=\"Auto\"", xaml, StringComparison.Ordinal);

        // Fields use the central compact FieldHeight uniformly.
        Assert.True(Regex.Matches(xaml,
            "<Setter Property=\"MinHeight\" Value=\"\\{DynamicResource FieldHeight\\}\"/>").Count >= 3,
            "ClsWin field styles must pin the central FieldHeight");

        // Headings and every grid column carry a localization key.
        Assert.Contains("LocProps.Key=\"ClsWin.ClassesDirectory\"", xaml, StringComparison.Ordinal);
        
        foreach (Match column in Regex.Matches(xaml,
                     "<DataGrid\\w*Column(?=[\\s>])[^>]*?(?:/>|>)", RegexOptions.Singleline))
        {
            Assert.True(column.Value.Contains("LocProps.HeaderKey=", StringComparison.Ordinal),
                "unlocalized ClsWin column: " + column.Value[..Math.Min(120, column.Value.Length)]);
        }

        // Every ClsWin key the window references exists in all
        // four catalogs, and the Arabic headings are Arabic.
        var keys = new[]
        {
            "ClassDetailsTitle", "ClassItemsTitle", "ColItemName",
            "ColCode", "ColClass", "ColClassCode", "ModeEdit",
            "CardNumberPreviewFailed", "DiscardChanges",
            "ItemAlreadyLinked", "ItemLinkFailed"
        };
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in keys)
                Assert.Contains($"\"{key}\":", json, StringComparison.Ordinal);
            Assert.Contains("\"New\":", json, StringComparison.Ordinal);
        }
        var ar = Read("app", "Resources", "Lang", "Ar.json");
        Assert.DoesNotContain("\"ClassDetailsTitle\": \"Items group Details\"",
            ar, StringComparison.Ordinal);
        // Identity (owner 2026-12-17): ClsWin is the Class Card
        // (بطاقة صنف), never a item-group window; no ClsWin
        // string may call it a group, in any catalog.
        Assert.DoesNotContain("Items group", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Selected Group", xaml, StringComparison.Ordinal);
        Assert.Contains("Class Card", xaml, StringComparison.Ordinal);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            var start = json.IndexOf("\"ClsWin\"", StringComparison.Ordinal);
            Assert.True(start >= 0, lang + " catalog has no ClsWin section");
            // ClsWin section is ~3k chars; 6k stays inside it and
            // clear of neighbouring itemsGroup strings.
            var section = json[start..Math.Min(json.Length, start + 6000)];
            Assert.DoesNotContain("Items group", section, StringComparison.Ordinal);
            Assert.DoesNotContain("Selected Group", section, StringComparison.Ordinal);
            Assert.DoesNotContain("GroupDetailsTitle", section, StringComparison.Ordinal);
            Assert.DoesNotContain("GroupItemsTitle", section, StringComparison.Ordinal);
        }
        Assert.Contains("\"Title\": \"Class Card\"",
            Read("app", "Resources", "Lang", "En.json"), StringComparison.Ordinal);
    }

    [Fact]
    public void NoUnlocalizedDataGridHeadersInViews()
    {
        // Neighbour audit 2026-12-17: every DataGrid column header
        // in Views XAML is localized through HeaderKey, except the
        // two windows that assign their headers from the catalog
        // in code-behind (verified below, not assumed).
        var root = FindRepoRoot();
        var codeLocalized = new[] { "BinWin.xaml", "BkpWin.xaml" };
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "app", "Views"), "*.xaml"))
        {
            var xaml = File.ReadAllText(file);
            foreach (Match column in Regex.Matches(xaml,
                         "<DataGrid\\w*Column(?=[\\s>])[^>]*?(?:/>|>)", RegexOptions.Singleline))
            {
                var header = Regex.Match(column.Value, "\\bHeader=\"([A-Za-z][^\"]*)\"");
                if (!header.Success
                    || column.Value.Contains("LocProps", StringComparison.Ordinal))
                    continue;
                Assert.True(codeLocalized.Contains(Path.GetFileName(file)),
                    $"{Path.GetFileName(file)}: unlocalized column header " +
                    $"\"{header.Groups[1].Value}\" without HeaderKey");
            }
        }
        // The allowlisted windows really do localize in code.
        var bin = Read("app", "Views", "BinWin.xaml.cs");
        Assert.Contains("DatasetColumn.Header = Loc.Get(\"RecycleBin.Dataset\"",
            bin, StringComparison.Ordinal);
        var bkp = Read("app", "Views", "BkpWin.xaml.cs");
        Assert.Contains("colName.Header = L(\"ColName\"", bkp, StringComparison.Ordinal);
    }

    [Fact]
    public void RibbonAndDayInfoCannotPaintOverNeighbours()
    {
        // Owner video 2026-12-17: ribbon menu captions and ribbon
        // buttons overlapped each other on a small screen, and the
        // daily-information panel mixed Arabic with English
        // sentences on colliding lines.
        var ribbon = Read("app", "Themes", "ShRibn.xaml");
        // Tab headers clip and stretch so a compressed header trims
        // its caption instead of painting over the next caption;
        // the 4px padding (8px text gap, max 9px) is unchanged.
        Assert.Contains("ClipToBounds=\"True\"", ribbon, StringComparison.Ordinal);
        Assert.Contains("HorizontalAlignment=\"Stretch\"", ribbon, StringComparison.Ordinal);
        Assert.Contains("<Setter Property=\"Padding\" Value=\"4,2\"/>",
            ribbon, StringComparison.Ordinal);
        // Ribbon buttons keep a caption-sized minimum so groups
        // collapse to overflow instead of squeezing labels together.
        Assert.Contains("<Setter Property=\"MinWidth\" Value=\"72\"/>",
            ribbon, StringComparison.Ordinal);

        var mwin = Read("app", "Views", "MWin.xaml");
        Assert.Contains("TextTrimming=\"CharacterEllipsis\"", mwin, StringComparison.Ordinal);
        Assert.Contains("TextWrapping=\"NoWrap\"", mwin, StringComparison.Ordinal);

        // Daily information: one stacked paragraph per fact, no
        // fixed LineHeight for Arabic glyphs to outgrow, and the
        // catalog fact prefixes (Financial/Market/Standard) match
        // the keys that exist in every catalog.
        var dash = Read("app", "Views", "DashVw.xaml");
        Assert.DoesNotContain("LineHeight=", dash, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding Display, Mode=OneWay}\"", dash, StringComparison.Ordinal);
        var dashCode = Read("app", "Views", "DashVw.xaml.cs");
        Assert.Contains("\"Financial\"", dashCode, StringComparison.Ordinal);
        Assert.Contains("\"Market\"", dashCode, StringComparison.Ordinal);
        Assert.Contains("\"Standard\"", dashCode, StringComparison.Ordinal);
        Assert.DoesNotContain("MainDashboard.{item.Key}{day}",
            dashCode, StringComparison.Ordinal);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"Financial1\":", json, StringComparison.Ordinal);
            Assert.Contains("\"Market1\":", json, StringComparison.Ordinal);
            Assert.Contains("\"Standard1\":", json, StringComparison.Ordinal);
        }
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
    [Fact]
    public void MatCardGroupFieldSourcesItemsGroupsAndClassFieldSourcesClasses()
    {
        var code = Read("app", "Views", "MatCard.xaml.cs");
        Assert.Contains("MatRepo.LoadItemsGroups()", code, StringComparison.Ordinal);
        Assert.Contains("MatRepo.LoadClasses()", code, StringComparison.Ordinal);
        Assert.DoesNotContain("MatRepo.LoadGroups()", code, StringComparison.Ordinal);
    }

    [Fact]
    public void ClassWindowsSourceClassesAndGroupWindowsSourceItemsGroups()
    {
        Assert.Contains("MatRepo.LoadClasses()",
            Read("app", "Views", "ClsWin.xaml.cs"), StringComparison.Ordinal);
        Assert.Contains("MatRepo.LoadClasses()",
            Read("app", "Views", "MtDrW.xaml.cs"), StringComparison.Ordinal);
        var groups = Read("app", "Views", "MtGrW.xaml.cs");
        Assert.Contains("MatRepo.LoadItemsGroups()", groups, StringComparison.Ordinal);
        Assert.Contains("Kind = \"itemsGroup\"", groups, StringComparison.Ordinal);
        Assert.DoesNotContain("MatRepo.LoadGroups()", groups, StringComparison.Ordinal);
    }

    [Fact]
    public void NoCallerUsesUnfilteredGroupList()
    {
        var root = FindRepoRoot();
        foreach (var dir in new[] { "app", "src" })
        {
            foreach (var file in Directory.EnumerateFiles(
                Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
            {
                if (file.EndsWith("Inventory.cs", StringComparison.Ordinal))
                    continue;
                Assert.DoesNotContain("MatRepo.LoadGroups()",
                    File.ReadAllText(file), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Migration192DiscriminatesKindInBothProviders()
    {
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var bundle = Read("dba", "mig", provider, "inv.sql");
            Assert.Contains("192_item_group_kind.sql", bundle, StringComparison.Ordinal);
            Assert.Contains("ADD COLUMN kind TEXT NOT NULL DEFAULT 'class'",
                bundle, StringComparison.Ordinal);
            Assert.Contains("SET kind = 'itemsGroup'", bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NoCompanyShellHidesAllMenusExceptFileHelpExit()
    {
        // Owner 2026-12-17: deleted all companies, main window stayed
        // fully dressed. No company => only File/Help/Exit visible,
        // File only New active, help/about + exit usable.
        var code = Read("app", "Views", "MWin.xaml.cs");
        Assert.Contains("ApplyCompanyShellState", code, StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(tab, TabFile)", code, StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(tab, TabHelp)", code, StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(tab, TabExit)", code, StringComparison.Ordinal);
        Assert.Contains("Visibility.Collapsed", code, StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(button, RibbonNewCompanyButton)",
            code, StringComparison.Ordinal);
        Assert.Contains("RibbonAboutButton.IsEnabled = true", code, StringComparison.Ordinal);
        Assert.Contains("RibbonExitTabButton.IsEnabled = true", code, StringComparison.Ordinal);
        Assert.Contains("RibbonSwitchCompanyButton.IsEnabled = false",
            code, StringComparison.Ordinal);
        Assert.Contains("RefreshCompanyShellStateAsync", code, StringComparison.Ordinal);
    }

    [Fact]
    public void NoUserVisibleCategoryForClassAndItemsGroupNamed()
    {
        var en = Read("app", "Resources", "Lang", "En.json");
        // No user-visible "Category" anywhere: the financial-ratio
        // grouping column is AcctAn.Group, the item صنف is Class.
        Assert.DoesNotContain("\"Category\"", en, StringComparison.Ordinal);
        Assert.DoesNotContain("Item Group", en, StringComparison.Ordinal);
        Assert.Contains("Items group", en, StringComparison.Ordinal);
        Assert.Contains("Class Card", en, StringComparison.Ordinal);
    }

    [Fact]
    public void CompleteDeleteKeepsDatabaseAndReindexRecoversCompany()
    {
        // Owner 2026-12-17: complete deletion removes company
        // files/users/preferences + list entry, database retained
        // silently for safety; فهرسة rescans retained databases
        // and re-registers the company openable.
        var code = Read("app", "SvcApp", "Company.cs");
        Assert.Contains("DeleteCompletelyAsync", code, StringComparison.Ordinal);
        Assert.Contains("ScanRetainedDatabasesAsync", code, StringComparison.Ordinal);
        Assert.Contains("AppPaths.Data, \"*.db\", SearchOption.AllDirectories",
            code, StringComparison.Ordinal);
        Assert.Contains("UPDATE companies SET is_deleted=0, is_active=1",
            code, StringComparison.Ordinal);
    }

    [Fact]
    public void ButtonColorsCentralAndClassCardRedesigned()
    {
        // Owner 2026-12-17: button colors central file only;
        // Class Card two sections, no items table, five buttons.
        var theme = Read("app", "Themes", "VisuId.xaml");
        // Single definition each: App.xaml copies are the effective
        // ones; duplicate VisuId aliases were removed 2026-12-18
        // (editing them silently did nothing).
        var app = Read("App.xaml");
        Assert.Contains("PrimaryButtonStyle", app, StringComparison.Ordinal);
        Assert.Contains("DangerButtonStyle", app, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Key=\"PrimaryButtonStyle\"", theme, StringComparison.Ordinal);
        Assert.Contains("NeutralButtonStyle", theme, StringComparison.Ordinal);
        var cls = Read("app", "Views", "ClsWin.xaml");
        Assert.DoesNotContain("DgItems", cls, StringComparison.Ordinal);
        Assert.DoesNotContain("BtnPickImage", cls, StringComparison.Ordinal);
        Assert.DoesNotContain("BtnRefresh", cls, StringComparison.Ordinal);
        Assert.Contains("TreeClasses", cls, StringComparison.Ordinal);
        Assert.Contains("MouseLeftButtonUp=\"PickImage_Click\"", cls, StringComparison.Ordinal);
        foreach (var b in new[] { "BtnNew", "BtnEdit", "BtnDelete", "BtnSave", "BtnClose" })
            Assert.Contains(b, cls, StringComparison.Ordinal);
    }
    [Fact]
    public void FooterActionsStyleTargetsPanelNotStackPanel()
    {
        // Owner live defect 2026-12-17: WrapPanel with a
        // StackPanel-targeted style threw on MatCard open.
        var xaml = Read("app", "Views", "MatCard.xaml");
        Assert.Contains("x:Key=\"FooterActions\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("TargetType=\"StackPanel\">\n            <Setter Property=\"local:FlowAlign.AlignEnd\"",
            xaml.Replace("\r\n", "\n"), StringComparison.Ordinal);
    }
    [Fact]
    public void ExportHeadersEnglishOnly()
    {
        var code = Read("app", "SvcApp", "DtExS.cs");
        Assert.DoesNotContain("DataExchange.Columns.", code, StringComparison.Ordinal);
        Assert.Contains("Humanize(c.HeaderTextKey)", code, StringComparison.Ordinal);
    }
    [Fact]
    public void FloatArtifactPriceRoundTrips()
    {
        // Owner 2026-12-18: 2305.72 exported as 2305.7199999999998
        // broke import; export writes decimal, import normalizes.
        var writer = Read("app", "SvcApp", "XlsxWrt.cs");
        Assert.Contains("decimal.Round(Convert.ToDecimal(d", writer, StringComparison.Ordinal);
        var import = Read("app", "SvcApp", "DtExS.cs");
        Assert.Contains("MidpointRounding.AwayFromZero", import, StringComparison.Ordinal);
        Assert.DoesNotContain("values are not rounded", import, StringComparison.Ordinal);
    }
    [Fact]
    public void ExportOmitsAllEmptyColumns()
    {
        var code = Read("app", "SvcApp", "DtExS.cs");
        Assert.Contains("do not export columns empty for every", code, StringComparison.Ordinal);
    }
    [Fact]
    public void MainButtonPassSeesNamedButtonsNoDuplicateBar()
    {
        var code = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("BtnNew -> New", code, StringComparison.Ordinal);
    }
    [Fact]
    public void ReportQueriesUseLiveItemNameColumns()
    {
        // Owner 2026-12-18: End of Period Stock failed to load —
        // query referenced items.name_ar/name_en, dropped from
        // the fresh schema (name/short_name only).
        foreach (var f in new[] { "Rpt.cs", "Inventory.cs" })
        {
            var code = Read("app", "SvcApp", f);
            // The currency report aliases currencies as cur (its
            // live columns are name_ar/name_en), so m.* can only
            // mean items here and must never regress.
            Assert.DoesNotContain("m.name_ar", code, StringComparison.Ordinal);
            Assert.DoesNotContain("m.name_en", code, StringComparison.Ordinal);
        }
        var rptBase = Read("app", "Views", "RptBase.cs");
        Assert.Contains("ShowError(\"Report.LoadFailed\", ex", rptBase, StringComparison.Ordinal);
    }
    [Fact]
    public void PrintBarcodeWindowIsTableOnly()
    {
        // Owner 2026-12-18: whole window is the table — no header
        // fields, no preview; first column searches item names.
        var code = Read("app", "Views", "BarWin.cs");
        Assert.DoesNotContain("splitGrid", code, StringComparison.Ordinal);
        Assert.DoesNotContain("previewContainer", code, StringComparison.Ordinal);
        Assert.Contains("root.Children.Add(_scheduleGrid)", code, StringComparison.Ordinal);
        // Man 2026-12-23: name column is a search cell, not a combo.
        Assert.Contains("var nameColumn = new DataGridTextColumn", code, StringComparison.Ordinal);
        Assert.Contains("SearchRowItem", code, StringComparison.Ordinal);
    }
    [Fact]
    public void ShortageListClassAndDatesNoTabs()
    {
        var win = Read("app", "Views", "MatMoveWin.cs");
        Assert.Contains("RptFltKind.ItemClass", win, StringComparison.Ordinal);
        Assert.Contains("HideAnalysisTab => true", win, StringComparison.Ordinal);
        var q = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("kind = 'class'", q, StringComparison.Ordinal);
        Assert.Contains("m.class_code", q, StringComparison.Ordinal);

        // Man 2026-12-26: simple report — item/class/warehouse
        // beside small from/to dates beside the seven sources,
        // no coloured section cards, no rich common filters.
        // Blank item searches every item below its minimum.
        var start = win.IndexOf("public sealed class ShortListWin",
            StringComparison.Ordinal);
        var segment = win.Substring(start,
            Math.Min(9000, win.Length - start));
        Assert.Contains("PlainSimpleFilters => true", segment,
            StringComparison.Ordinal);
        foreach (var key in new[]
                 {
                     "SrcSales", "SrcPurchases", "SrcSalesReturn",
                     "SrcPurchaseReturn", "SrcStockIn", "SrcStockOut",
                     "SrcOpening"
                 })
            Assert.Contains($"Key = \"{key}\"", segment,
                StringComparison.Ordinal);
        var rptBase = Read("app", "Views", "RptBase.cs");
        Assert.Contains("if (PlainSimpleFilters)", rptBase,
            StringComparison.Ordinal);
        Assert.Contains("MaxHeight = 82", rptBase,
            StringComparison.Ordinal);
        Assert.Contains("CreateFormGrid(3)", rptBase,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Reports.Section.Period", rptBase,
            StringComparison.Ordinal);
        // Sources gate the period in/out columns in the query,
        // from a fixed movement-code whitelist.
        Assert.Contains("sm.movement_type IN (", q,
            StringComparison.Ordinal);
        Assert.Contains("\"SAL\", \"POS\", \"PUR\", \"SRT\", \"PRT\", \"ENT\", \"EXT\", \"OPN\"",
            q, StringComparison.Ordinal);
    }
    [Fact]
    public void OkCancelDialogsGetNoSixButtonBar()
    {
        var code = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("OK/Cancel dialogs", code, StringComparison.Ordinal);
        var whs = Read("app", "Views", "WhsWin.xaml.cs");
        Assert.Contains("ItemHistoryMoveWin", whs, StringComparison.Ordinal);
        Assert.Contains("ButtonMinimumExempt => true", whs, StringComparison.Ordinal);
    }
    [Fact]
    public void UnitsGridEditableAndButtonStatesVisible()
    {
        var xaml = Read("app", "Views", "MatCard.xaml");
        Assert.Contains("RowHeight=\"{DynamicResource FieldHeight}\"", xaml, StringComparison.Ordinal);
        var code = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("ApplyMainButtonStates", code, StringComparison.Ordinal);
        Assert.Contains("StartsWith(\"Edit\"", code, StringComparison.Ordinal);
    }

    [Fact]
    public void UnitsTablePropertiesChooserPersistedAndExportNoEmptyPrices()
    {
        var xaml = Read("app", "Views", "MatCard.xaml");
        Assert.Contains("BtnTableProps", xaml, StringComparison.Ordinal);
        Assert.Contains("PriceHalfWholesale", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PriceCustomer", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("GridUsage", xaml, StringComparison.Ordinal);
        var code = Read("app", "Views", "MatCard.xaml.cs");
        Assert.Contains("ColChsWin", code, StringComparison.Ordinal);
        Assert.Contains("WinPref.SaveReportColumns(UnitColumnScope()", code, StringComparison.Ordinal);
        Assert.Contains("MatCard.ErrNoUnit", code, StringComparison.Ordinal);
        var dt = Read("app", "SvcApp", "DtExS.cs");
        Assert.Contains("all-zero price columns never exported", dt, StringComparison.Ordinal);
        Assert.Contains("price_half_wholesale", dt, StringComparison.Ordinal);
    }

    [Fact]
    public void ServiceItemFreeOrPaidNoStockEverywhere()
    {
        var guard = Read("src", "Infra", "SalesPricing.cs");
        Assert.Contains("isService", guard, StringComparison.Ordinal);
        Assert.Contains("free delivery", guard, StringComparison.Ordinal);
        var stk = Read("app", "SvcApp", "StkPost.cs");
        Assert.Contains("is_service=0", stk, StringComparison.Ordinal);
        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("PriceManual", pos, StringComparison.Ordinal);
        var inv = Read("app", "SvcApp", "InvRepo.cs");
        Assert.Contains("RequirePositiveTotal", inv, StringComparison.Ordinal);
        Assert.Contains("unit price cannot be negative", inv, StringComparison.Ordinal);
    }

    [Fact]
    public void MatCardPictureClicksDeletesAndPersistsBlob()
    {
        var xaml = Read("app", "Views", "MatCard.xaml");
        Assert.Contains("MouseLeftButtonUp=\"BrowseImage_Click\"", xaml);
        Assert.Contains("x:Name=\"BtnClearImage\"", xaml);
        Assert.Contains("MatCard.ClearImage", xaml);
        var code = Read("app", "Views", "MatCard.xaml.cs");
        Assert.Contains("_pendingImageData = bytes;", code);
        Assert.Contains("m.ImageData = _pendingImageData;", code);
        Assert.Contains("LoadImageBytes(_pendingImageData)", code);
    }

    [Fact]
    public void ClassPicturePersistsBlobToo()
    {
        var code = Read("app", "Views", "ClsWin.xaml.cs");
        Assert.Contains("ImageData = AbsorbLegacyImage()", code);
        Assert.Contains("_current.ImageData = AbsorbLegacyImage();", code);
        var xaml = Read("app", "Views", "ClsWin.xaml");
        Assert.Contains("MouseLeftButtonUp=\"PickImage_Click\"", xaml);
        Assert.Contains("x:Name=\"BtnClearImage\"", xaml);
    }

    [Fact]
    public void Migration205AddsBlobBothProvidersAndRepoBindsIt()
    {
        var sqlite = Read("dba", "mig", "sqlite", "inv.sql");
        var pg = Read("dba", "mig", "postgresql", "inv.sql");
        Assert.Contains("205_item_image_blob.sql", sqlite);
        Assert.Contains("205_item_image_blob.sql", pg);
        Assert.Contains("ALTER TABLE items ADD COLUMN image_data BLOB;", sqlite);
        Assert.Contains("ALTER TABLE item_groups ADD COLUMN image_data BLOB;", sqlite);
        Assert.Contains("image_data BYTEA", pg);
        var repo = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("image_data=$image_data", repo);
        Assert.Contains("image_data = $imgd", repo);
        Assert.Contains("m.ImageData = r.IsDBNull(162)", repo);
    }

    [Fact]
    public void ExportImportCarriesPictureAsBase64()
    {
        var code = Read("app", "SvcApp", "DtExS.cs");
        Assert.Contains("\"image_data\", \"image_mime\"", code);
        Assert.Contains("Convert.ToBase64String(blob)", code);
        Assert.Contains("Convert.FromBase64String(imageText.Trim())", code);
    }

}
