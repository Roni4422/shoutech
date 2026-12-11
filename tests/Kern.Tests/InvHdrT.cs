using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Owner rule (2026-12-11): every invoice kind shares the sales
/// invoice header as the visual reference — same field order,
/// sizes, spacing and header height. Kind-conditional fields use
/// the empty groups of the shared rows; no kind adds a solo row.
/// </summary>
public sealed class InvHdrT
{
    [Fact]
    public void Header_SixSharedRows_ConditionalFieldsInEmptyGroups()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = File.ReadAllText(Path.Combine(
                new[] { dir!.FullName, "app", "Views", "InvoiceWin.cs" }.ToArray()))
            .Replace("\r\n", "\n");

        var start = code.IndexOf("private DockPanel BuildHeaderPanel()", StringComparison.Ordinal);
        var end = code.IndexOf("private StackPanel BuildTaxField()", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var header = code[start..end];

        // Six shared rows for every kind; no seventh solo row.
        Assert.Contains("for (var i = 0; i < 6; i++)", header);
        Assert.DoesNotContain("AddHeaderCell(grid, 6,", header);

        // Purchase due date and quotation valid-till sit beside the
        // invoice date in row 1's middle group.
        Assert.Contains(
            "AddHeaderCell(grid, 0, 2, Tf(\"Invoice.DueDate\", \"Due date\"), _dtDueDate)",
            header);
        Assert.Contains(
            "AddHeaderCell(grid, 0, 2, Tf(\"Invoice.ValidTill\", \"Valid till\"), _dtValidTill)",
            header);

        // Stock-transfer destination uses row 2's empty end group.
        Assert.Contains(
            "AddHeaderCell(grid, 1, 4, Tf(\"Invoice.TargetWarehouse\", \"Destination Warehouse\"), _txtTargetWarehouse)",
            header);

        // Sales reference anchors stay put: date start, number end.
        Assert.Contains(
            "AddHeaderCell(grid, 0, 0, Tf(\"Invoice.Date\", \"Date\"), _dtDate)",
            header);
        Assert.Contains(
            "AddHeaderCell(grid, 0, 4, Tf(\"Invoice.AutoNumber\", \"Auto No.\"), BuildDocNoField())",
            header);
    }
}
