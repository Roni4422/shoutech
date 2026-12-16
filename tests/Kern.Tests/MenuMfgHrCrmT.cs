using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>Menu audit 2026-12-16 (Manufacturing + HR + CRM/Services/
/// Reports/Tools): every in-scope window opens through a routed key,
/// carries a bottom Close, wraps its bottom bar at the &lt;=50%
/// first-open width, search fields act on Enter and highlight the
/// chosen row, existing serial/code fields are search-only, and HR
/// windows take the shell currency instead of a hardcoded one.
/// Source guards in the FamT style; runtime behaviour is proven on
/// Windows.</summary>
public sealed class MenuMfgHrCrmT
{
    private static string Read(string file)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), "app", "Views", file));

    [Fact]
    public void ReportFamilyHasBottomCloseAndEnterSearch()
    {
        var rpt = Read("RptBase.cs");
        Assert.Contains("_close.Click += (_, _) => Close();", rpt);
        Assert.Contains("toolbar.Children.Add(_close);", rpt);
        Assert.Contains("_close.Content = T(\"Common.Close\");", rpt);
        Assert.Contains("var toolbar = new WrapPanel", rpt);
        // Enter in a filter searches (refresh) through the central
        // helper; material Enter opens the search window, refreshes
        // and highlights the chosen material row.
        Assert.Contains("AttachFilterEnter(input, flt.Kind == RptFltKind.Material)", rpt);
        Assert.Contains("PickAndShow()", rpt);
        Assert.Contains("_highlightValue = material.Code;", rpt);
        Assert.Contains("OpenGridSearch()", rpt);
        // First row highlighted after load.
        Assert.Contains("_grid.SelectedIndex = 0;", rpt);
    }

    [Fact]
    public void ManufacturingAndMaintenanceHaveWindowClose()
    {
        var mfg = Read("MfgWin.cs");
        // CloseOrder existed; the WINDOW close did not.
        Assert.Contains("_btnCloseWindow", mfg);
        Assert.Contains("StyleButton(_btnCloseWindow, \"Common.Close\");", mfg);
        var maint = Read("MaintWin.cs");
        Assert.Contains("F2Ui.BottomBar(_runButton, _recalcButton, _postButton, _closeButton)", maint);
        Assert.Contains("bottomBar.Child is Panel commands", maint); // WrapPanel bar still hosts progress
    }

    [Fact]
    public void BottomBarsWrapInsteadOfOverflowing()
    {
        Assert.Contains("var bar = new WrapPanel", Read("F2WinUi.cs"));
        Assert.Contains("var bar = new WrapPanel", Read("HrOrgWins.cs"));
        foreach (var file in new[]
        {
            "BomWin.cs", "CrmAcW.cs", "CrmCpW.cs", "CrmLeadWin.cs",
            "CrmOppWin.cs", "CrmPlW.cs", "CrmSvcWin.cs", "DefMgW.cs",
            "DelDsW.cs", "MfgListWin.cs", "MfgOpsWin.cs", "MfgPlanWin.cs",
            "RmaWin.cs", "WarrantyWin.cs"
        })
        {
            var text = Read(file);
            Assert.Contains("var bar = new WrapPanel", text);
            Assert.DoesNotContain(
                "var bar = new StackPanel { Orientation = Orientation.Horizontal };", text);
        }
    }

    [Fact]
    public void SearchFieldsActOnEnter()
    {
        var tools = Read("ToolsWin.cs");
        Assert.Contains("_txtSearch.PreviewKeyDown", tools);
        Assert.Contains("_searchResults.SelectedIndex = 0;", tools);
        Assert.Contains("_settingsSearch.PreviewKeyDown", Read("OptWin.cs"));
        Assert.Contains("_txtSearch.PreviewKeyDown", Read("PermTplWin.cs"));
    }

    [Fact]
    public void ExistingCodesAreSearchOnlyAndImmutable()
    {
        var emp = Read("HrEmW.cs");
        Assert.Contains("_code.PreviewKeyDown", emp);
        Assert.Contains("if (_selectedId is null)\n            e.EmployeeCode = _code.Text.Trim();",
            emp.Replace("\r\n", "\n"));
        var org = Read("HrOrgWins.cs");
        Assert.Equal(2, org.Split("HrWinUtil.AttachCodeSearch(_code").Length - 1); // dept + designation, once each
        Assert.Contains("existing code: search-only, immutable", org);
        var svc = Read("CrmSvcWin.cs");
        Assert.Contains("_requestNo.PreviewKeyDown", svc);
        Assert.Contains("if (_selectedId is null) request.RequestNo", svc);
    }

    [Fact]
    public void HrWindowsUseShellCurrencyNotHardcoded()
    {
        foreach (var file in new[] { "HrEmW.cs", "HrLoanWin.cs", "HrStW.cs" })
        {
            var text = Read(file);
            Assert.Contains("ShellContext.CurrencyCode", text);
            Assert.DoesNotContain("\"SAR\"", text);
        }
        // Assignment from-date is shown back, not only saved.
        Assert.Contains("SetDate(_assignFrom, active.FromDate);", Read("HrEmW.cs"));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
