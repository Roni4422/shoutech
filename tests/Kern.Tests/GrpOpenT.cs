using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Items Groups opening guards (owner defect
/// 2026-12-25: the window did not open, an error window
/// appeared). The WPF window cannot run on this host, so the
/// opening contract is pinned at source level, in the FamT
/// style: narrow schema-adaptive loaders, no modal error
/// while opening, ribbon routing by stable key, and an item
/// mapper that never throws on text-stored numbers.</summary>
public sealed class GrpOpenT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Section(string code, string start, string end)
    {
        var from = code.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        var to = code.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to > from, end);
        return code[from..to];
    }

    [Fact]
    public void GroupsWindowOpensWithNarrowLoadersOnly()
    {
        var code = Read("app", "Views", "MtGrW.xaml.cs");
        // Groups + membership items load through the narrow
        // window loaders, never the full item mapper whose
        // unrelated columns could fail the whole opening.
        Assert.Contains("MatGroupRepo.LoadWindowGroups()", code);
        Assert.Contains("MatGroupRepo.LoadItemChoices()", code);
        Assert.DoesNotContain("MatRepo.LoadAll()", code);
    }

    [Fact]
    public void LoadFailureNeverBlocksOpeningWithModalError()
    {
        var code = Read("app", "Views", "MtGrW.xaml.cs");
        var reload = Section(code, "private void ReloadGroups",
            "private static string ResolveGroupName");
        // FilterRow left with the separate search field (Man
        // 2026-12-26: add by typing in the ItemName column);
        // CreateRow is the next member after LoadGroupItems.
        var items = Section(code, "private void LoadGroupItems",
            "private GroupItemRow CreateRow");
        // Opening failures land in the status line and the
        // catalog log; the window stays open and Refresh
        // retries. User-action errors (save/delete) keep
        // their dialogs outside these sections.
        Assert.DoesNotContain("ShowError", reload);
        Assert.DoesNotContain("ShowError", items);
        Assert.DoesNotContain("ShowWarn", reload);
        Assert.DoesNotContain("ShowWarn", items);
        Assert.DoesNotContain("ShowDialog", reload);
        Assert.DoesNotContain("ShowDialog", items);
        Assert.DoesNotContain("MessageBox", reload);
        Assert.DoesNotContain("MessageBox", items);
        Assert.Contains("TxtStatus.Text = L(\"LoadFailed\"", reload);
        Assert.Contains("TxtStatus.Text = L(\"LoadFailed\"", items);
        Assert.Contains("AppHost.Errors.Report", reload);
        Assert.Contains("AppHost.Errors.Report", items);
    }

    [Fact]
    public void ConstructorFieldHandlersCannotTouchMissingStatus()
    {
        // Owner log UI-7004: MarkFieldsDirty NullReference.
        // ChkActive IsChecked=True fires Checked during
        // InitializeComponent, before TxtStatus (later in the
        // XAML tree) exists. Loading starts true and the
        // handler null-guards the status line.
        var code = Read("app", "Views", "MtGrW.xaml.cs");
        Assert.Contains("private bool _loading = true;", code);
        Assert.Contains("if (_loading || TxtStatus is null) return;", code);
    }

    [Fact]
    public void GroupLoadersAreSchemaAdaptive()
    {
        var repo = Read("app", "SvcApp", "MatGroupRepo.cs");
        // Retained-database drift (missing kind/warehouse/
        // notes columns, pre-rename item name, missing
        // membership table) degrades to defaults, never an
        // error dialog over a window that never opened.
        Assert.Contains("ColumnExists(connection, \"item_groups\", \"kind\")", repo);
        Assert.Contains("ColumnExists(connection, \"items\", \"name_ar\")", repo);
        Assert.Contains("MembershipTableReady", repo);
        Assert.Contains("item_group_items table is missing", repo);
    }

    [Fact]
    public void RibbonButtonsRouteByStableKeyNotIdentityOnly()
    {
        var main = Read("app", "Views", "MWin.xaml.cs");
        // An overflow/quick-access copy is a different object
        // with the same localization key; reference-only
        // routing dropped its click and the window never
        // opened. Every named ribbon button routes by key.
        Assert.Contains("IsRibbonButton(button, RibbonItemGroupsButton, \"Inventory.ItemGroups\")", main);
        Assert.Contains("IsRibbonButton(button, RibbonItemCardButton, \"Inventory.ItemCard\")", main);
        Assert.Contains("IsRibbonButton(button, RibbonClassCardButton, \"Inventory.ClassCard\")", main);
        Assert.Contains("IsRibbonButton(button, RibbonWarehouseCardButton, \"Inventory.WarehouseCard\")", main);
        Assert.Contains("LocProps.GetKey(button)", main);
    }

    [Fact]
    public void ItemMapperNeverThrowsOnTextNumbers()
    {
        var inventory = Read("app", "SvcApp", "Inventory.cs");
        var map = Section(inventory, "private static MatRec Map",
            "private static void Bind");
        // Every window listing items (directory, barcode,
        // serials, price list) shares this mapper; one
        // text-stored numeric cell must not kill opening.
        Assert.Contains("SafeDecimal(r.GetValue(", map);
        Assert.Contains("SafeLong(r.GetValue(", map);
        Assert.DoesNotContain("Convert.ToDecimal(r.GetValue(", map);
        Assert.DoesNotContain("Convert.ToInt32(r.GetValue(", map);
    }
}
