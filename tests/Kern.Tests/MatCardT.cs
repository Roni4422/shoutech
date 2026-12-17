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
