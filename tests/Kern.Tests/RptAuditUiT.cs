using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Kern.Tests;

/// <summary>Report row audit UI (Man 2026-12-30): right-mouse
/// audit commands in RptBase, checkbox painted centrally by the
/// row-number column, no extra report buttons. Source guards in
/// the RowNumT style: WPF windows cannot instantiate headless
/// here, so the contracts are pinned in source and proven live
/// on Man's Windows run.</summary>
public sealed class RptAuditUiT
{
    private static readonly string[] AuditKeys =
    {
        "AuditRow", "AuditClearRow", "AuditAllShown", "AuditFilter",
        "AuditFilterAll", "AuditFilterAudited", "AuditFilterUnaudited",
        "AuditCounter", "AuditedBy", "AuditColumn", "AuditShowInPrint",
        "AuditDenied", "AuditFailed"
    };

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(Root(), Path.Combine(parts)));

    [Fact]
    public void AuditKeysExistInFourLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            using var doc = JsonDocument.Parse(
                Read("app", "Resources", "Lang", lang + ".json"));
            var reports = doc.RootElement.GetProperty("Reports");
            foreach (var key in AuditKeys)
            {
                Assert.True(
                    reports.TryGetProperty(key, out var value),
                    $"{lang}.json Reports.{key} missing");
                Assert.False(
                    string.IsNullOrWhiteSpace(value.GetString()),
                    $"{lang}.json Reports.{key} empty");
            }
            // Counter and audited-by keep both placeholders so the
            // Western-digit numbers and the auditor name survive.
            Assert.Contains("{0}", reports.GetProperty("AuditCounter").GetString());
            Assert.Contains("{1}", reports.GetProperty("AuditCounter").GetString());
            Assert.Contains("{0}", reports.GetProperty("AuditedBy").GetString());
            Assert.Contains("{1}", reports.GetProperty("AuditedBy").GetString());
        }
    }

    [Fact]
    public void AuditCommandsLiveInRightMouseMenuOnly()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        // Provider into the central row-number column, marks loaded
        // per company after refresh, identity-keyed lookup.
        Assert.Contains("DataGridTableBehavior.SetRowAuditProvider", rpt);
        Assert.Contains("RptAudit.LoadMarks(CurrentCompanyCode)", rpt);
        Assert.Contains("RptAudit.IdentityOf(row)", rpt);
        Assert.Contains("DataGridTableBehavior.RefreshRowNumbers(_grid)", rpt);
        // Menu commands with their permission gates.
        Assert.Contains("\"Reports.AuditRow\"", rpt);
        Assert.Contains("\"Reports.AuditClearRow\"", rpt);
        Assert.Contains("\"Reports.AuditAllShown\"", rpt);
        Assert.Contains("\"Reports.AuditFilter\"", rpt);
        Assert.Contains("\"Reports.AuditShowInPrint\"", rpt);
        Assert.Contains("PermCat.Reporting.AuditMark", rpt);
        Assert.Contains("PermCat.Reporting.AuditClear", rpt);
        Assert.Contains("RptAudit.Mark(", rpt);
        Assert.Contains("RptAudit.Clear(", rpt);
        // Permission/DB failures surface localized, never swallowed.
        Assert.Contains("\"Reports.AuditDenied\"", rpt);
        Assert.Contains("\"Reports.AuditFailed\"", rpt);
        // No audit command on rows without a source identity: the
        // whole section is gated on shown identities existing.
        Assert.Contains("shownIdentities.Count == 0", rpt);
    }

    [Fact]
    public void ReportButtonsStayPreviewPrintClose()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        var match = Regex.Match(
            rpt,
            @"EssentialActionKeys => new\[\]\s*\{([^}]*)\}",
            RegexOptions.Singleline);
        Assert.True(match.Success, "EssentialActionKeys not found");
        var keys = Regex.Matches(match.Groups[1].Value, "\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToArray();
        Assert.Equal(
            new[] { "Common.Preview", "Common.Print", "Common.Close" },
            keys);
    }

    [Fact]
    public void ReportFiltersUseOneSharedCompactHeader()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("var ordered = filters", rpt);
        Assert.Contains("AddFilterFields(_filterBar, ordered)", rpt);
        Assert.Contains("MaxHeight = 82", rpt);
        Assert.Contains("_filterHost.BorderThickness = new Thickness(0)", rpt);
        Assert.Contains("_filterHost.Background = System.Windows.Media.Brushes.Transparent", rpt);
        Assert.Contains("input.MinWidth = 104", rpt);
        Assert.Contains("CreateFormGrid(3)", rpt);
        Assert.DoesNotContain("var dateGroup = new Border", rpt);
        Assert.DoesNotContain("var otherGrid = CreateFormGrid(3)", rpt);
        Assert.DoesNotContain("Reports.Section.Main", rpt);
    }

    [Fact]
    public void GraphAnalysisUsesOneCompactFlatHeader()
    {
        var source = Read("app", "Views", "RptAnV.cs");
        Assert.Contains("var header = new ScrollViewer", source);
        Assert.Contains("MaxHeight = 156", source);
        Assert.Contains("BorderThickness = new Thickness(0)", source);
        Assert.Contains("Background = Brushes.Transparent", source);
        Assert.Contains("AddCompactLabeled(controls, 4, 0, \"Analysis.SavedView\", _savedViews, 180)", source);
        Assert.Contains("for (var i = 0; i < 3; i++)", source);
        Assert.Contains("AddCompactLabeled(controls, 2, 2, \"Analysis.Slicer\", _slicerField, 150)", source);
        Assert.DoesNotContain("var views = new WrapPanel", source);
        Assert.Contains("Grid.SetRow(split, 1)", source);
        Assert.Contains("_rootGrid.RowDefinitions[3].Height", source);
    }

    [Fact]
    public void SpecialReportFiltersShareTheCompactTransparentHeader()
    {
        var financial = Read("app", "Views", "FinAnW.cs");
        var tax = Read("app", "Views", "TaxReportWin.cs");
        foreach (var source in new[] { financial, tax })
        {
            Assert.Contains("MaxHeight = 82", source);
            Assert.Contains("VerticalScrollBarVisibility = ScrollBarVisibility.Auto", source);
            Assert.Contains("BorderThickness = new Thickness(0)", source);
            Assert.Contains("Background = Brushes.Transparent", source);
        }
        Assert.Contains("Content = filter", financial);
        Assert.Contains("Content = filters", tax);
    }

    [Fact]
    public void FinancialAnalysisAddsItsFlatFilterGridOnlyOnce()
    {
        var source = Read("app", "Views", "FinAnW.cs");
        Assert.Single(Regex.Matches(source, @"content\.Children\.Add\(filterHost\);"));
        Assert.Contains("Content = filter", source);
        Assert.Contains("MaxHeight = 82", source);
        Assert.Contains("F2Ui.CreateFormGrid(3)", source);
        Assert.Contains("F2Ui.AddField(_labels, filter, 0, 0, \"FinAnalysis.From\", _from)", source);
        Assert.Contains("F2Ui.AddField(_labels, filter, 0, 1, \"FinAnalysis.To\", _to)", source);
    }

    [Fact]
    public void CounterAndExportColumnAreWired()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        // Status counter over shown identity rows.
        Assert.Contains("\"Reports.AuditCounter\"", rpt);
        Assert.Contains("shownIdentities.Count", rpt);
        // Print/export check column only when a shown row is
        // audited and not hidden; values land in row copies, the
        // loaded rows are never mutated.
        Assert.Contains("\"__RowAudit\"", rpt);
        Assert.Contains("HeaderTextKey = \"Reports.AuditColumn\"", rpt);
        Assert.Contains("_auditShowInPrint", rpt);
        Assert.Contains("new Dictionary<string, object?>(", rpt);
        Assert.Contains("\\u2713", rpt);
        // Audit filter composes with the header filter predicate.
        Assert.Contains("AuditFilterMode.Audited", rpt);
        Assert.Contains("_headerFilters.All(filter =>", rpt);
    }
}
