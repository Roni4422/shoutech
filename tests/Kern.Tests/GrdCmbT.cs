using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Table combo rule (Man 2026-12-25): no combo in any table in
/// the program, without exception. Entry tables use search
/// cells (GridSrchCell); report tables are fixed display only
/// and double-click opens the source operation (DocOpen via
/// RptBase default drill). Source guards, no WPF.
/// </summary>
public sealed class GrdCmbT
{
    [Fact]
    public void NoComboColumnAnywhereInApp()
    {
        var root = FindRepoRoot();
        var offenders = Directory
            .EnumerateFiles(Path.Combine(root, "app"), "*.*",
                SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal)
                || f.EndsWith(".xaml", StringComparison.Ordinal))
            .Where(f => !f.Contains(
                $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains(
                "DataGridComboBoxColumn", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f))
            .ToArray();
        Assert.True(offenders.Length == 0,
            "Combo columns are forbidden in tables: "
            + string.Join(", ", offenders));
    }

    [Fact]
    public void NoComboInsideGridCellTemplates()
    {
        var root = FindRepoRoot();
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "app"), "*.xaml",
                     SearchOption.AllDirectories))
        {
            var xaml = File.ReadAllText(file);
            var index = 0;
            while ((index = xaml.IndexOf(
                        "CellTemplate", index, StringComparison.Ordinal)) >= 0)
            {
                var slice = xaml.Substring(index,
                    Math.Min(1200, xaml.Length - index));
                Assert.False(slice.Contains("<ComboBox", StringComparison.Ordinal),
                    $"ComboBox inside a grid cell template in {file}");
                index += "CellTemplate".Length;
            }
        }
    }

    [Theory]
    [InlineData("PrnDesWin.cs")]
    [InlineData("InvDesWin.cs")]
    [InlineData("PurLdW.cs")]
    [InlineData("InvoiceWin.cs")]
    [InlineData("MatCard.xaml.cs")]
    public void FormerComboGridsUseSearchCells(string file)
        => Assert.Contains("GridSrchCell.Attach",
            Read("app", "Views", file), StringComparison.Ordinal);

    [Fact]
    public void ReportGridIsFixedDisplayAndDoubleClickOpensSource()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("_grid.IsReadOnly = true;", rpt, StringComparison.Ordinal);
        Assert.Contains("_grid.CanUserAddRows = false;", rpt, StringComparison.Ordinal);
        Assert.Contains("_grid.CanUserDeleteRows = false;", rpt, StringComparison.Ordinal);
        Assert.Contains("DocOpen.TryOpenRowAsync", rpt, StringComparison.Ordinal);
        Assert.Contains("_grid.MouseDoubleClick", rpt, StringComparison.Ordinal);

        var opener = Read("app", "Views", "DocOpen.cs");
        Assert.Contains("new InvoiceWin(docId", opener, StringComparison.Ordinal);
        Assert.Contains("new JrnWin(", opener, StringComparison.Ordinal);
        Assert.Contains("new CshWin(", opener, StringComparison.Ordinal);
        Assert.Contains("new OrdWin(", opener, StringComparison.Ordinal);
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
