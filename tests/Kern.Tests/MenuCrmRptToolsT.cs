using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Menu audit (CRM/Services + Reports + Tools/Options tabs,
/// 2026-12-16): every ribbon entry in scope dispatches to a real
/// window/action, report windows carry a bottom Close button and
/// Enter-to-search filters, and grid search reads dictionary-bound
/// report rows ("[Key]" bindings).
/// </summary>
public sealed class MenuCrmRptToolsT
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root() }.Concat(parts).ToArray()));

    [Fact]
    public void EveryScopeRibbonKeyDispatches()
    {
        var xaml = Read("app", "Views", "MWin.xaml");
        var dispatch = Read("app", "SvcApp", "RibbonNav.cs")
            + Read("app", "SvcApp", "RptNav.cs")
            + Read("app", "Views", "MWin.xaml.cs")
            // OnRibbonButtonClickCore falls back to
            // MainShVM.HandleRibbonAction (e.g. Tools.Backup).
            + Read("app", "VwMdl", "MainShVM.cs");

        string Tab(string name)
        {
            var match = Regex.Match(xaml,
                $"<ribbon:RibbonTab x:Name=\"{name}\"[^>]*>(.*?)</ribbon:RibbonTab>",
                RegexOptions.Singleline);
            Assert.True(match.Success, name);
            return match.Groups[1].Value;
        }

        var keys = Regex.Matches(Tab("TabReports") + Tab("TabTools"),
                "LocProps.Key=\"([^\"]+)\" Label=")
            .Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(Tab("TabCustomers"),
                    "LocProps.Key=\"((?:CRM\\.[^\"]+)|Reports\\.CrmFunnel)\" Label=")
                .Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();

        Assert.Equal(86, keys.Count); // +5 standalone tools (stages 14-16, Man 2026-12-30)
        foreach (var key in keys)
            Assert.Contains($"\"{key}\"", dispatch);
    }

    [Fact]
    public void ReportBaseHasBottomCloseAndEnterSearch()
    {
        var rptBase = Read("app", "Views", "RptBase.cs");
        Assert.Contains("_close.Click += (_, _) => Close();", rptBase);
        Assert.Contains("toolbar.Children.Add(_close);", rptBase);
        Assert.Contains("_close.Content = T(\"Common.Close\");", rptBase);
        // Enter in a filter searches; item Enter opens the picker
        // and the chosen item's row is selected/highlighted.
        // Single central filter-Enter wiring (deduplicated merge
        // 2026-12-16): AttachFilterEnter opens the item picker
        // for typed text, refreshes, and SelectFirstRow highlights
        // the picked item's row via _highlightValue.
        Assert.Contains("AttachFilterEnter(input, flt.Kind == RptFltKind.Item)", rptBase);
        Assert.Contains("PickAndShow()", rptBase);
        Assert.Contains("_highlightValue = item.Code;", rptBase);
        Assert.Contains("RefreshAndSelectFirstAsync()", rptBase);
        Assert.Contains("_grid.SelectedItem = match;", rptBase);
        Assert.Contains("_grid.ScrollIntoView(match);", rptBase);
        Assert.Contains("OpenGridSearch()", rptBase);
    }

    [Fact]
    public void GridSearchReadsDictionaryRowsAndColoursCurrentRow()
    {
        var search = Read("app", "SvcApp", "GridSearchBehavior.cs");
        Assert.Contains("GridBindingPath.Parse(path)", search);
        Assert.Contains("segment.IsIndexer", search);
        // Single row-colour implementation (deduplicated merge):
        // the matched row is painted TableSelectedBrush explicitly
        // so it survives focus staying in the search box.
        Assert.Contains("_highlightedRow?.SetResourceReference(", search);
        Assert.Contains("\"TableSelectedBrush\"", search);
        Assert.Contains("SurfaceSelectedBrush", search);
    }

    [Fact]
    public void StatisticsIsItsOwnReportAndDeliveryCloseCashOpensSettlements()
    {
        var rptNav = Read("app", "SvcApp", "RptNav.cs");
        Assert.Contains("Show(new StatisticsWin(), owner)", rptNav);
        Assert.DoesNotContain(
            "case \"Reports.Statistics\":\n                OpenTrialBalance", rptNav);
        Assert.Contains("class StatisticsWin : RptBase", Read("app", "Views", "SalRpt.cs"));

        var ribbonNav = Read("app", "SvcApp", "RibbonNav.cs");
        Assert.Contains("new DeliveryDeskWin(openSettlements: true)", ribbonNav);
        var delivery = Read("app", "Views", "DelDsW.cs");
        Assert.Contains("_settleCloseButton.Click += (_, _) => Close();", delivery);
        Assert.Contains("tabs.SelectedItem = _settlementsTab;", delivery);
    }

    [Fact]
    public void VisibleSearchFieldsActOnEnter()
    {
        Assert.Contains("_txtSearch.PreviewKeyDown", Read("app", "Views", "ToolsWin.cs"));
        Assert.Contains("_settingsSearch.PreviewKeyDown", Read("app", "Views", "OptWin.cs"));
        Assert.Contains("_txtSearch.PreviewKeyDown", Read("app", "Views", "PermTplWin.cs"));
    }

    [Fact]
    public void ScopeRibbonLabelsExistInAllLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[]
                     {
                         "\"Statistics\"", "\"CustomReports\"", "\"CustomizeReports\"",
                         "\"ReportsFinancial\"", "\"ReportsInventory\"", "\"ReportsParties\""
                     })
                Assert.Contains(key, json);
        }
    }
}
