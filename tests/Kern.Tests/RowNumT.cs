using System;
using System.IO;
using System.Linq;
using ShouTech.App.Interaction;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>Service row-number column + audit line marks
/// (Man 2026-12-24, docs/ROW_NUMBERS_2026-12-24.md). Source
/// guards in the FamT style: WPF rows cannot instantiate
/// headless here, so the central contracts are pinned in source
/// and proven live on Man's Windows run.</summary>
public sealed class RowNumT
{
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
    public void RowNumbersAreCentralForcedAndWestern()
    {
        var grd = Read("app", "GrdTbB.cs");
        // A window-local Column/0 must not hide the service column.
        Assert.Contains("grid.HeadersVisibility = DataGridHeadersVisibility.All;", grd);
        // Man 2026-12-30: the width is computed from the row
        // count, never the old fixed 38.
        Assert.DoesNotContain("grid.RowHeaderWidth = 38;", grd);
        Assert.Contains("ApplyRowHeaderWidth(grid);", grd);
        Assert.Contains(
            "RowNumberWidth(grid.Items.Count, HasAuditSpace(grid))", grd);
        // Western digits in every language, never CurrentCulture.
        Assert.Contains(
            "(index + 1).ToString(CultureInfo.InvariantCulture)", grd);
        Assert.DoesNotContain(
            "GetIndex() + 1).ToString(CultureInfo.CurrentCulture)", grd);
        // Numbers restamp after insert/delete/move/sort, recycled
        // rows are cleared, selection colour wins over the tint.
        Assert.Contains("Grid_RowNumbersCollectionChanged", grd);
        Assert.Contains("Grid_UnloadingRowNumber", grd);
        Assert.Contains("Grid_RowMarkSelectionChanged", grd);

        var theme = Read("app", "Themes", "VisuId.xaml");
        Assert.Contains("VisuDataGridRowHeaderStyle", theme);
        Assert.Contains(
            "interaction:DataGridTableBehavior.ShowRowNumbers\" Value=\"True\"",
            theme);
        var app = Read("App.xaml");
        Assert.Contains("DataGridRowHeader", app);
    }

    [Fact]
    public void RowNumberWidthFitsLargestNumberOnly()
    {
        // Man 2026-12-30: small enough for the number only,
        // growing by the least amount per extra digit, plus
        // exactly the check space while audited rows exist.
        Assert.Equal(18d, DataGridTableBehavior.RowNumberWidth(0, false));
        Assert.Equal(18d, DataGridTableBehavior.RowNumberWidth(1, false));
        Assert.Equal(18d, DataGridTableBehavior.RowNumberWidth(9, false));
        Assert.Equal(23d, DataGridTableBehavior.RowNumberWidth(10, false));
        Assert.Equal(23d, DataGridTableBehavior.RowNumberWidth(99, false));
        Assert.Equal(30.5d, DataGridTableBehavior.RowNumberWidth(100, false));
        Assert.Equal(38d, DataGridTableBehavior.RowNumberWidth(1000, false));
        Assert.Equal(34d, DataGridTableBehavior.RowNumberWidth(9, true));
        Assert.Equal(46.5d, DataGridTableBehavior.RowNumberWidth(100, true));

        var grd = Read("app", "GrdTbB.cs");
        Assert.Contains(
            "public static double RowNumberWidth(int rowCount, bool auditSpace)",
            grd);
        // Refresh recomputes, so the column shrinks back when
        // the audited rows are gone.
        Assert.Contains("public static void RefreshRowNumbers(DataGrid grid)", grd);
        var theme = Read("app", "Themes", "VisuId.xaml");
        Assert.DoesNotContain("Property=\"RowHeaderWidth\"\n            Value=\"38\"",
            theme.Replace("\r\n", "\n"));
    }

    [Fact]
    public void EveryNumberBetweenItsTopAndBottomBorders()
    {
        // Man 2026-12-30: each number has a top and a bottom
        // border proportioned to its own row. The cell content
        // fills the header cell and carries both; the style
        // keeps only the right border, so nothing doubles.
        var grd = Read("app", "GrdTbB.cs");
        Assert.Contains("BorderThickness = new Thickness(0, 1, 0, 1)", grd);
        Assert.Contains(
            "cell.SetResourceReference(Border.BorderBrushProperty, \"DividerBrush\")",
            grd);
        Assert.Contains("HorizontalAlignment = HorizontalAlignment.Stretch", grd);
        Assert.Contains("VerticalAlignment = VerticalAlignment.Stretch", grd);

        var theme = Read("app", "Themes", "VisuId.xaml");
        var start = theme.IndexOf("x:Key=\"VisuDataGridRowHeaderStyle\"",
            StringComparison.Ordinal);
        var end = theme.IndexOf("x:Key=\"VisuDataGridCellStyle\"", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var style = theme[start..end];
        Assert.Contains("BorderThickness\" Value=\"0,0,1,0\"", style);
        Assert.DoesNotContain("BorderThickness\" Value=\"0,0,1,1\"", style);
        Assert.Contains("HorizontalContentAlignment\" Value=\"Stretch\"", style);
        Assert.Contains("VerticalContentAlignment\" Value=\"Stretch\"", style);
    }

    [Fact]
    public void AuditCheckOnlyOnAuditedRows()
    {
        // Man 2026-12-30: no empty check box on every line; the
        // indicator appears only where the provider reports an
        // audited row, beside the number, with the permanent
        // light-green highlight that selection overrides.
        var grd = Read("app", "GrdTbB.cs");
        Assert.Contains("public sealed record RowAuditInfo(string Tooltip);", grd);
        Assert.Contains("public static void SetRowAuditProvider(DataGrid grid,", grd);
        Assert.Contains("Func<object, RowAuditInfo?>? provider", grd);
        Assert.Contains("Func<bool>? hasAuditedRows", grd);
        // Exactly one check box is ever built in the behavior,
        // and only inside the audited branch.
        Assert.Equal(1, grd.Split("new CheckBox").Length - 1);
        var auditBranch = grd.IndexOf("if (audit != null)",
            StringComparison.Ordinal);
        var check = grd.IndexOf("new CheckBox", StringComparison.Ordinal);
        Assert.True(auditBranch >= 0 && check > auditBranch);
        Assert.Contains("IsChecked = true", grd);
        Assert.Contains("Focusable = false", grd);
        Assert.Contains("IsHitTestVisible = false", grd);
        Assert.Contains("cell.ToolTip = audit.Tooltip;", grd);
        Assert.Contains("MarkBrush(\"green\", strong: false)", grd);
        Assert.Contains("#DCF2E2", grd);
        // Selection colour wins while selected/focused.
        Assert.Contains(
            "if (row.IsSelected || row.IsKeyboardFocusWithin)", grd);
    }

    [Fact]
    public void NoWindowLocallyHidesRowNumbers()
    {
        foreach (var file in Directory.GetFiles(
                     Path.Combine(Root(), "app", "Views"), "*.*",
                     SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                !file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                continue;
            var text = File.ReadAllText(file);
            // Sole exception: Items Groups carries its own first
            // "#" data column at the reading-start side and opts
            // out of the strip (Man 2026-12-26) — pinned in
            // GrpColT. Every other window keeps the strip.
            if (Path.GetFileName(file) == "MtGrW.xaml")
                continue;
            Assert.DoesNotContain(
                "HeadersVisibility = DataGridHeadersVisibility.Column", text);
            Assert.DoesNotContain("HeadersVisibility=\"Column\"", text);
            Assert.DoesNotContain("RowHeaderWidth = 0", text);
        }
        var matCard = Read("app", "Views", "MatCard.xaml.cs");
        Assert.DoesNotContain("showRowNumbers: false", matCard);
    }

    [Fact]
    public void PaintedEmptyRowNumbersReadableInRtlAndGuarded()
    {
        // Man 2026-12-26 (Print Barcode screenshot): empty-row
        // numbers painted in the schedule-fill background arrived
        // mirrored/reversed at the far side, so numbering read
        // as missing, and the real gutter was clipped to a
        // sliver by an over-wide star column. The brush mirror
        // is pre-compensated, the star minimum is capped to the
        // room that fits, and numbering chrome reports numbered
        // instead of surfacing as dispatcher SYS-0002.
        var grd = Read("app", "GrdTbB.cs");
        Assert.Contains("numberGeometry.Transform = new MatrixTransform(", grd);
        Assert.Contains("FlowDirection.RightToLeft", grd);
        Assert.Contains("DataGridTableBehavior.PaintRowNumberAndMark", grd);
        Assert.Contains("DataGridTableBehavior.RefreshRowNumbers", grd);
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("star.MinWidth = Math.Min(designed[star],", baseWin);
        var bar = Read("app", "Views", "BarWin.cs");
        Assert.Contains("GuardedAsync(\"PrintCopies\", PrintCopiesAsync)", bar);
        Assert.Contains("Guarded(\"AddToSchedule\", AddToSchedule)", bar);
        Assert.Contains("Barcode preview render failed", bar);
    }

    [Fact]
    public void RowHeaderMenuAndMarkPaletteAreCentral()
    {
        var grd = Read("app", "GrdTbB.cs");
        Assert.Contains("IsRowHeader(e.OriginalSource", grd);
        Assert.Contains("BuildRowHeaderMenu(menu, grid);", grd);
        Assert.Contains(
            "\"yellow\", \"green\", \"red\", \"blue\", \"orange\", \"purple\"",
            grd);
        Assert.Contains("BuildMarkMenuItem", grd);
        Assert.Contains("SetMarkPersist", grd);
        // Duplicate never copies identity or the audit mark.
        Assert.Contains("or \"MarkColor\"", grd);
        // Insert uses the window blank-line factory defaults.
        Assert.Contains("blank.CreateItem()", grd);
    }

    [Fact]
    public void MarkPersistsOnDocumentAndJournalLines()
    {
        var sqlite = MigrationBundleReader.Load(
                Path.Combine(Root(), "dba", "mig", "sqlite"))
            .Single(m => m.Id == "201_line_audit_mark.sql").Sql;
        var pg = MigrationBundleReader.Load(
                Path.Combine(Root(), "dba", "mig", "postgresql"))
            .Single(m => m.Id == "201_line_audit_mark.sql").Sql;
        foreach (var table in new[]
                 {
                     "sales_document_lines", "purchase_document_lines",
                     "journal_entry_lines"
                 })
        {
            Assert.Contains(table, sqlite);
            Assert.Contains(table, pg);
        }
        Assert.Contains("mark_color", sqlite);
        Assert.Contains("mark_color", pg);

        var invRepo = Read("app", "SvcApp", "InvRepo.cs");
        Assert.Contains("SetLineMark", invRepo);
        Assert.Contains("NormalizeMarkColor(line.MarkColor)", invRepo);
        var invoice = Read("app", "Views", "InvoiceWin.cs");
        Assert.Contains("SetMarkPersist(_grid", invoice);
        Assert.Contains("public string? MarkColor", invoice);
        var journal = Read("app", "Views", "JrnWin.cs");
        Assert.Contains("SetMarkPersist(_grid", journal);
        Assert.Contains("MarkColor: line.MarkColor", journal);
        var accounting = Read("app", "SvcApp", "Accounting.cs");
        Assert.Contains("SetJournalLineMark", accounting);
        var units = Read("app", "Views", "MatCard.xaml.cs");
        Assert.Contains("public string? MarkColor", units);
    }

    [Fact]
    public void MarkMenuStringsExistInFourLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"MarkLine\"", json);
            Assert.Contains("\"ClearMark\"", json);
            foreach (var key in new[]
                     {
                         "yellow", "green", "red", "blue", "orange", "purple"
                     })
                Assert.Contains($"\"{key}\"", json);
        }
    }
}
