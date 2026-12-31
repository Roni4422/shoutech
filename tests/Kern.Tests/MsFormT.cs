using System;
using System.IO;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

/// <summary>Microsoft-form / all-menus central guards (2026-12-16):
/// every BaseWin window gets a bottom Close, report windows carry
/// action keys + item-filter Enter, grid search row-colors its
/// match, dialogs mirror RTL and announce to UI Automation, and
/// grid cells keep a visible keyboard focus ring. Source guards in
/// the FamT style: WPF windows cannot instantiate headless here.</summary>
public sealed class MsFormT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    [Theory]
    [InlineData("Common.Close", true)]
    [InlineData("Common.Cancel", true)]
    [InlineData("Close", true)]
    [InlineData("Common.Save", false)]
    [InlineData("Common.CloseAll", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void CloseActionKey_OnlyCloseAndCancel(string? key, bool expected)
        => Assert.Equal(expected, BaseWin.IsCloseActionKey(key));

    [Fact]
    public void BaseWin_GuaranteesBottomCloseAndInitialFocus()
    {
        var text = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("EnsureBottomCloseBar();", text);
        Assert.Contains("FocusFirstFieldIfUnfocused();", text);
        Assert.Contains("IsCancel = true", text);
        Assert.Contains("ctrl && key == Key.W", text);
        // Automation names cover toggle-family controls too.
        Assert.Contains("or CheckBox or RadioButton", text);
    }

    [Fact]
    public void RptBase_HasCloseActionKeysAndFilterEnter()
    {
        var text = Read("app", "Views", "RptBase.cs");
        Assert.Contains("_close.Tag = \"Common.Close\";", text);
        Assert.Contains("_refresh.Tag = \"Common.Refresh\";", text);
        Assert.Contains("toolbar.Children.Add(_close);", text);
        Assert.Contains("_close.Content = T(\"Common.Close\");", text);
        // Item search Enter opens the picker; choosing moves to
        // and colors the matching row.
        Assert.Contains("AttachFilterEnter(input, flt.Kind == RptFltKind.Item);", text);
        Assert.Contains("input.PreviewKeyDown", text);
        Assert.Contains("SerWin.PickItem(this, itemBox.Text)", text);
        Assert.Contains("_highlightValue = item.Code;", text);
        Assert.Contains("_grid.SelectedItem = match;", text);
    }

    [Fact]
    public void GridSearch_EnterSelectsAndRowColorsMatch()
    {
        var text = Read("app", "SvcApp", "GridSearchBehavior.cs");
        Assert.Contains("public static bool SearchAndSelect(DataGrid grid, string query)", text);
        Assert.Contains("\"TableSelectedBrush\"", text);
        Assert.Contains("_highlightedRow", text);
    }

    [Fact]
    public void Dialog_MirrorsDirectionAndAnnounces()
    {
        var text = Read("app", "SvcApp", "DlgSvc.cs");
        Assert.Contains("FlowDirection = resolvedOwner?.FlowDirection", text);
        Assert.Contains("AutomationLiveSetting.Assertive", text);
        Assert.Contains("AutomationProperties.SetName(glyph, string.Empty)", text);
    }

    [Fact]
    public void GridCell_NoFocusBorderAndInactiveSelectionColor()
    {
        var text = Read("app", "Themes", "VisuId.xaml");
        // Man 2026-12-25: no focus rectangle/border inside a table
        // (cell grid borders only); row/cell styles null the focus
        // visual instead of drawing a ring around the cell.
        Assert.Contains(
            "<Setter Property=\"FocusVisualStyle\" Value=\"{x:Null}\"/>", text);
        // Selected-row paint has no focus condition, so the row
        // stays colored while focus is in the search field.
        Assert.Contains("VisuDataGridRowStyle", text);
        Assert.Contains(
            "<Trigger Property=\"IsSelected\" Value=\"True\">\n" +
            "                <Setter Property=\"Background\" " +
            "Value=\"{DynamicResource TableSelectedBrush}\"/>", text);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }
}
