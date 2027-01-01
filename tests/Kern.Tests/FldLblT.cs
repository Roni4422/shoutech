using System;
using System.IO;
using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Field/label density guards (Man 2026-12-30): exactly 2px
/// vertically between field rows, the field name beside its field
/// with one small fixed horizontal gap and one colon at the end
/// of the text in all four languages, label columns measured from
/// the longest actually visible label with no wasted floor, and
/// top/bottom field sections shrunk so the table is the largest
/// section. Central in BaseWin/FldLbl — a per-window copy
/// or a return of the old margins/clamps fails here.
/// </summary>
public sealed class FldLblT
{
    [Fact]
    public void DensityNumbersAreTheCentralContract()
    {
        Assert.Equal(2, FldLbl.FormRowGap);
        Assert.Equal(4, FldLbl.FormLabelGap);
        // Column = longest visible label + the 4px gap, no floor.
        Assert.Equal(34, FldLbl.LabelColumnWidth(30));
        Assert.Equal(104, FldLbl.LabelColumnWidth(99.2));
        Assert.Equal(200, FldLbl.LabelColumnWidth(500));
    }

    [Theory]
    [InlineData("Name", "en", "Name:")]
    [InlineData("Name:", "en", "Name:")]
    [InlineData("Name::  ", "en", "Name:")]
    [InlineData("الاسم", "ar", "الاسم:")]
    [InlineData("الاسم:", "ar", "الاسم:")]
    [InlineData("Nom", "fr", "Nom :")]
    [InlineData("Nom :", "fr", "Nom :")]
    [InlineData("Ad", "tr", "Ad:")]
    [InlineData("Unit 1", "en", "Unit 1:")]
    public void ColonEndsTheLabelOnceInEveryLanguage(
        string text, string language, string expected)
    {
        Assert.Equal(expected, FldLbl.WithColon(text, language));
        // Idempotent: a second central pass never doubles it.
        Assert.Equal(expected,
            FldLbl.WithColon(expected, language));
    }

    [Theory]
    [InlineData("Are you sure?")]
    [InlineData("Saved successfully.")]
    [InlineData("Total: 1,250.00")]
    [InlineData("Ratio 1:2")]
    [InlineData("")]
    [InlineData(null)]
    public void NonFieldTextsNeverGainAColon(string? text)
    {
        Assert.False(FldLbl.IsFieldLabelText(text));
        Assert.Equal(text ?? string.Empty,
            FldLbl.WithColon(text, "en"));
    }

    [Fact]
    public void MixedTreeTraversalGuardsLogicalOnlyNodesBeforeVisualAccess()
    {
        var root = FindRepoRoot();
        var baseWin = Read(root, "app", "Views", "BaseWin.cs");
        var traversalStart = baseWin.IndexOf(
            "private static IEnumerable<DependencyObject> FormTreeChildren",
            StringComparison.Ordinal);
        Assert.True(traversalStart >= 0);
        var traversalEnd = baseWin.IndexOf(
            "private void ApplyFormLabelStyles()",
            traversalStart,
            StringComparison.Ordinal);
        Assert.True(traversalEnd > traversalStart);
        var traversal = baseWin.Substring(
            traversalStart, traversalEnd - traversalStart);

        Assert.Contains("current is FrameworkElement or FrameworkContentElement", traversal);
        Assert.Contains("LogicalTreeHelper.GetChildren(current)", traversal);
        Assert.Contains("current is not Visual", traversal);
        Assert.Contains("current is not System.Windows.Media.Media3D.Visual3D", traversal);
        Assert.True(
            traversal.IndexOf("current is not Visual", StringComparison.Ordinal) <
            traversal.IndexOf("VisualTreeHelper.GetChildrenCount(current)", StringComparison.Ordinal),
            "VisualTreeHelper must only run after confirming a Visual or Visual3D node.");
    }

    [Fact]
    public void CentralPassOwnsSpacingColonAndSections()
    {
        var root = FindRepoRoot();
        var baseWin = Read(root, "app", "Views", "BaseWin.cs");
        // One pass, wired on load slice, language switch and tab.
        Assert.Contains("ApplyFieldLabelContract", baseWin);
        Assert.True(
            CountOccurrences(baseWin, "ApplyFieldLabelContract();") >= 3,
            "contract pass must run on load, language and tab");
        Assert.Contains("FldLbl.WithColon", baseWin);
        Assert.Contains("FldLbl.LabelColumnWidth", baseWin);
        // Old causes must not return: 1px field margin, symmetric
        // label margin wiped to touching, 64/72px label floors,
        // whole-grid bail-out when a card holds a sub-table.
        Assert.DoesNotContain("new(0, 0, 0, 1)", baseWin);
        Assert.DoesNotContain("72, 152", baseWin);
        Assert.DoesNotContain("64, 152", baseWin);
        Assert.DoesNotContain(
            "grid.Children.Cast<UIElement>().Any(ContainsTable)",
            baseWin);
        // Visible labels only in the measurement.
        Assert.Contains("label.Visibility == Visibility.Visible", baseWin);
        // Section framing caps.
        Assert.Contains("CapSectionPadding", baseWin);

        var f2 = Read(root, "app", "Views", "F2WinUi.cs");
        Assert.Contains("FldLbl.FormRowGap", f2);
        Assert.DoesNotContain("Thickness(0, 0, 0, 1)", f2);

        // Reports keep purpose buttons only: Preview/Print/Close,
        // never New/Edit/Delete (Man quality gate).
        Assert.Contains("{ \"Preview\", \"Print\", \"Close\" }", baseWin);
        var rpt = Read(root, "app", "Views", "RptBase.cs");
        Assert.DoesNotContain(
            "_filterHost.Padding = new Thickness(8, 4, 8, 4)", rpt);
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(
                   needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string Read(string root, params string[] parts)
        => File.ReadAllText(
            Path.Combine(new[] { root }.Concat(parts).ToArray()));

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
