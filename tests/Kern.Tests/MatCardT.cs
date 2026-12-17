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
/// clipped, picker reloads groups fresh and lists material_groups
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
        // compact FieldHeight (22) with ControlHeight (32), and the
        // combo template then outgrew the text field. Both local
        // styles must pin the central FieldHeight, and no form
        // field may carry an explicit deviating Height/MinHeight.
        var xaml = Read("app", "Views", "MatCard.xaml");
        Assert.Equal(2, Regex.Matches(xaml,
            "<Setter Property=\"Height\" Value=\"{StaticResource FieldHeight}\"/>").Count);
        Assert.DoesNotContain(
            "<Setter Property=\"Height\" Value=\"{StaticResource ControlHeight}\"/>",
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
    public void ItemsGroupPickerReloadsAndListsMaterialGroups()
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
        Assert.Contains("MatRepo.LoadGroups()", code, StringComparison.Ordinal);
        Assert.Contains("string.IsNullOrWhiteSpace(item.Status)", code, StringComparison.Ordinal);
        Assert.Contains("name = code;", code, StringComparison.Ordinal);
        var inventory = Read("app", "SvcApp", "Inventory.cs");
        Assert.Contains("FROM material_groups", inventory, StringComparison.Ordinal);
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
            .Concat(new[] { Path.Combine(root, "app", "Views", "CatWin.xaml") });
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
    public void CatWinLayoutFitsCappedOpeningSizeAndIsLocalized()
    {
        // Owner video 2026-12-17: CatWin at the capped opening
        // size showed English headings/columns in Arabic, labels
        // ghosting over neighbours, and the materials table
        // painting over the footer buttons. Causes: the form sat
        // in an Auto row taller than the capped window (starving
        // the table row to zero, no clipping), the heading keys
        // were missing from every catalog, and the grid columns
        // carried no HeaderKey.
        var xaml = Read("app", "Views", "CatWin.xaml");
        var minW = int.Parse(Regex.Match(xaml, "MinWidth=\"(\\d+)\"").Groups[1].Value);
        var minH = int.Parse(Regex.Match(xaml, "MinHeight=\"(\\d+)\"").Groups[1].Value);
        Assert.True(minW <= 684, $"MinWidth {minW} exceeds cap");
        Assert.True(minH <= 384, $"MinHeight {minH} exceeds cap");

        // Form and table share the height as star rows; the table
        // keeps a minimum visible height and overflow is clipped.
        Assert.Contains("<RowDefinition Height=\"1.15*\"/>", xaml, StringComparison.Ordinal);
        Assert.Contains("<RowDefinition Height=\"*\" MinHeight=\"96\"/>", xaml, StringComparison.Ordinal);
        Assert.Contains("ClipToBounds=\"True\"", xaml, StringComparison.Ordinal);
        Assert.Contains("<ScrollViewer VerticalScrollBarVisibility=\"Auto\"", xaml, StringComparison.Ordinal);

        // Fields use the central compact FieldHeight uniformly.
        Assert.True(Regex.Matches(xaml,
            "<Setter Property=\"Height\" Value=\"\\{StaticResource FieldHeight\\}\"/>").Count >= 3,
            "CatWin field styles must pin the central FieldHeight");

        // Headings and every grid column carry a localization key.
        Assert.Contains("LocProps.Key=\"CatWin.ClassDetailsTitle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("LocProps.Key=\"CatWin.ClassMaterialsTitle\"", xaml, StringComparison.Ordinal);
        foreach (Match column in Regex.Matches(xaml,
                     "<DataGrid\\w*Column(?=[\\s>])[^>]*?(?:/>|>)", RegexOptions.Singleline))
        {
            Assert.True(column.Value.Contains("LocProps.HeaderKey=", StringComparison.Ordinal),
                "unlocalized CatWin column: " + column.Value[..Math.Min(120, column.Value.Length)]);
        }

        // Every CatWin key the window references exists in all
        // four catalogs, and the Arabic headings are Arabic.
        var keys = new[]
        {
            "ClassDetailsTitle", "ClassMaterialsTitle", "ColMaterialName",
            "ColCode", "ColCategory", "ColClassCode", "ModeEdit",
            "CardNumberPreviewFailed", "DiscardChanges",
            "MaterialAlreadyLinked", "MaterialLinkFailed"
        };
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in keys)
                Assert.Contains($"\"{key}\":", json, StringComparison.Ordinal);
            Assert.Contains("\"New\":", json, StringComparison.Ordinal);
        }
        var ar = Read("app", "Resources", "Lang", "Ar.json");
        Assert.DoesNotContain("\"ClassDetailsTitle\": \"Material Group Details\"",
            ar, StringComparison.Ordinal);
        // Identity (owner 2026-12-17): CatWin is the Class Card
        // (بطاقة صنف), never a material-group window; no CatWin
        // string may call it a group, in any catalog.
        Assert.DoesNotContain("Material Group", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Selected Group", xaml, StringComparison.Ordinal);
        Assert.Contains("Class Card", xaml, StringComparison.Ordinal);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            var start = json.IndexOf("\"CatWin\"", StringComparison.Ordinal);
            Assert.True(start >= 0, lang + " catalog has no CatWin section");
            // CatWin section is ~3k chars; 6k stays inside it and
            // clear of neighbouring itemsGroup strings.
            var section = json[start..Math.Min(json.Length, start + 6000)];
            Assert.DoesNotContain("Material Group", section, StringComparison.Ordinal);
            Assert.DoesNotContain("Selected Group", section, StringComparison.Ordinal);
            Assert.DoesNotContain("GroupDetailsTitle", section, StringComparison.Ordinal);
            Assert.DoesNotContain("GroupMaterialsTitle", section, StringComparison.Ordinal);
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
}
