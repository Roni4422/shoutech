using System.IO;
using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>Ultimate 6.9: invoice sheet pagination. Exact page
/// splits for the pure packer, plus source guards that print, PDF
/// and designer preview all flow through the multi-page builder
/// (a long invoice must never clip on one fixed-height page).</summary>
public sealed class InvPgT
{
    [Fact]
    public void ShortDocumentIsOnePage()
    {
        var slices = InvPrn.PackLines(new double[] { 20, 20, 20 }, 500, 600, 80);
        Assert.Equal(new[] { (0, 3) }, slices);
    }

    [Fact]
    public void LongDocumentFlowsWithContinuationRoom()
    {
        // 10 rows of 100: first room 350 fits 3, next room 450
        // fits 4, last 3 + footer 50 fit the continuation room.
        var rows = Enumerable.Repeat(100.0, 10).ToArray();
        var slices = InvPrn.PackLines(rows, 350, 450, 50);
        Assert.Equal(new[] { (0, 3), (3, 4), (7, 3) }, slices);
    }

    [Fact]
    public void FooterNeverStrandedAlone()
    {
        // 4 rows of 100 fit room 450 without the footer but not
        // with footer 100: one row is held back for the last page.
        var rows = Enumerable.Repeat(100.0, 4).ToArray();
        var slices = InvPrn.PackLines(rows, 450, 450, 100);
        Assert.Equal(new[] { (0, 3), (3, 1) }, slices);
    }

    [Fact]
    public void OversizedRowSitsAloneAndProgresses()
    {
        var slices = InvPrn.PackLines(new double[] { 900, 10 }, 300, 300, 20);
        Assert.Equal(new[] { (0, 1), (1, 1) }, slices);
    }

    [Fact]
    public void EmptyDocumentIsOneEmptyPage()
    {
        var slices = InvPrn.PackLines(new double[0], 300, 300, 20);
        Assert.Equal(new[] { (0, 0) }, slices);
    }

    [Fact]
    public void PrintPdfAndPreviewShareMultiPageBuilder()
    {
        var root = FindRepoRoot();
        var inv = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "InvPrn.cs")).Replace("\r\n", "\n");
        Assert.Contains("BuildPages(doc, companyName, design, companyAddress,\n            PrintSetSvc.ResolveHeader(), ResolveExtras(doc))", inv);
        Assert.Contains("public override int PageCount => _pages.Count;", inv);
        Assert.DoesNotContain("public override int PageCount => 1;", inv);
        var designer = File.ReadAllText(
            Path.Combine(root, "app", "Views", "InvDesWin.cs"));
        Assert.Contains("BuildPreviewPages(", designer);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
