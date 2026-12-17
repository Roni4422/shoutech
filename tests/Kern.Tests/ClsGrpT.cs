using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Class vs itemsGroup separation guards (owner live defect
/// 2026-12-17: MatCard's material-group field listed classes
/// "عصير ودبس"/"أجبان وألبان"). صنف = class (CatWin/Class Card),
/// مجموعات المواد = itemsGroup (MatGroupWin); both historically
/// shared material_groups, now discriminated by kind (migration
/// 192). Every presenting caller must use the kind-filtered loader
/// for its entity, never the unfiltered list.</summary>
public sealed class ClsGrpT
{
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
            Read("app", "Views", "CatWin.xaml.cs"), StringComparison.Ordinal);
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
            Assert.Contains("192_material_group_kind.sql", bundle, StringComparison.Ordinal);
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
        Assert.DoesNotContain("\"Category\"", en, StringComparison.Ordinal);
        Assert.DoesNotContain("Material Group", en, StringComparison.Ordinal);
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
        Assert.Contains("EnumerateFiles(\n                    AppPaths.Database, \"*.db\")",
            code.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains("UPDATE companies SET is_deleted=0, is_active=1",
            code, StringComparison.Ordinal);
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
