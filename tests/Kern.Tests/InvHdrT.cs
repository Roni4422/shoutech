using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Man 2026-12-26, from the Al-Ameen sales invoice: power in
/// simplicity — the commercial invoice header shows exactly
/// eight fields, four large and equal (party, warehouse, party
/// account, statement), four small and equal (date, payment,
/// currency, equivalence), the document number on its navigator
/// strip above them. Every other header field folds into a
/// collapsed additional-fields section with its persistence
/// unchanged, opening by itself when a loaded document carries
/// any of them. The search field above the grid header searches
/// the data in the table.
/// </summary>
public sealed class InvHdrT
{
    [Fact]
    public void Header_EightFields_FourLargeFourSmall_RestFolded()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = File.ReadAllText(Path.Combine(
                new[] { dir!.FullName, "app", "Views", "InvoiceWin.cs" }.ToArray()))
            .Replace("\r\n", "\n");

        var start = code.IndexOf("private DockPanel BuildHeaderPanel()", StringComparison.Ordinal);
        var end = code.IndexOf("private Grid BuildDocNoStrip()", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var header = code[start..end];

        // Four rows, large column twice the small column: the
        // four large fields are equal, the four small are equal.
        Assert.Contains("var grid = CreateFormGrid(2.0, 1.0);", header);
        Assert.Contains("for (var i = 0; i < 4; i++)", header);
        Assert.DoesNotContain("AddHeaderCell(grid, 4,", header);

        // The eight fields, large at label column 0, small at 2.
        Assert.Contains("AddHeaderCell(grid, 0, 0, Tf(PartyNameKey()", header);
        Assert.Contains("AddHeaderCell(grid, 0, 2, Tf(\"Invoice.Date\"", header);
        Assert.Contains("AddHeaderCell(grid, 1, 0, Tf(\"Invoice.Warehouse\"", header);
        Assert.Contains("AddHeaderCell(grid, 1, 2, Tf(\"Invoice.PaymentMethod\"", header);
        Assert.Contains("AddHeaderCell(grid, 2, 0, Tf(PartyAccountLabelKey()", header);
        Assert.Contains("AddHeaderCell(grid, 2, 2, Tf(\"Invoice.Currency\"", header);
        Assert.Contains("AddHeaderCell(grid, 3, 0, Tf(\"Invoice.Statement\"", header);
        Assert.Contains("AddHeaderCell(grid, 3, 2, Tf(\"Invoice.Equivalence\"", header);

        // Nothing beyond the eight in the visible header: the
        // rest folds, collapsed, and opens for a loaded document
        // that carries any folded field.
        Assert.DoesNotContain("Invoice.GoodsAccount", header);
        Assert.DoesNotContain("Invoice.SalesRep", header);
        Assert.DoesNotContain("Invoice.Reference", header);
        Assert.DoesNotContain("Invoice.Tax\"", header);
        Assert.Contains("BuildExtraFieldsSection()", header);
        Assert.Contains("IsExpanded = false", code);
        Assert.Contains("_extraFields.IsExpanded =", code);
        Assert.Contains("Invoice.GoodsAccount", code);
        Assert.Contains("Invoice.DueDate", code);
        Assert.Contains("Invoice.ValidTill", code);

        // Search field above the grid header searches the data
        // in the table, find-only, Enter again for the next match.
        Assert.Contains("Tf(\"Invoice.GridSearch\"", code);
        Assert.Contains("GridSearchBehavior.FindInGrid(_grid, text, next)", code);
        Assert.Contains("GridSearchBehavior.ClearSearch(_grid)", code);
    }

    /// <summary>
    /// Man 2026-12-25: cash defaults the party account to the
    /// cash box and the goods account to sales/purchases;
    /// credit requires the party name and the party account is
    /// that party's own account; returns follow the same
    /// situation. Stock entry/exit have no cash/credit field
    /// and no other commercial fields — warehouse and date.
    /// </summary>
    [Fact]
    public void CashCreditDefaults_AndStockDocHeader()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(
            Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()))
            .Replace("\r\n", "\n");

        var doc = Read("app", "InvDoc.cs");
        Assert.Contains("InvDocKind.SalesInvoice => \"Sales Account\"", doc);
        Assert.Contains("InvDocKind.SalesReturn => \"Sales Account\"", doc);
        Assert.Contains("InvDocKind.PurchaseInvoice => \"Purchases Account\"", doc);
        Assert.Contains("InvDocKind.PurchaseReturn => \"Purchases Account\"", doc);
        Assert.DoesNotContain("Sales Returns Account", doc);
        Assert.DoesNotContain("Purchase Returns Account", doc);

        var win = Read("app", "Views", "InvoiceWin.cs");
        // Cash: party account is the cash box by default.
        Assert.Contains("_txtPartyAccount.Text = InvDoc.DefaultCashAccountName();", win);
        // Credit: party account follows the entered party name.
        Assert.Contains("_txtPartyAccount.Text = name;", win);
        // Credit requires the party on all four commercial kinds.
        Assert.Contains(
            "InvDocKind.SalesInvoice or InvDocKind.SalesReturn\n                or InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn",
            win);

        // Stock entry/exit header: warehouse + date + number only.
        var start = win.IndexOf("private DockPanel BuildStockDocHeaderPanel()", StringComparison.Ordinal);
        var end = win.IndexOf("private DockPanel BuildOpeningHeaderPanel()", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var stock = win[start..end];
        Assert.Contains("Invoice.Warehouse", stock);
        Assert.Contains("Invoice.Date", stock);
        Assert.DoesNotContain("_cmbPayment", stock);
        Assert.DoesNotContain("_txtParty", stock);
        Assert.DoesNotContain("_txtReference", stock);
        Assert.DoesNotContain("_txtBranch", stock);
        Assert.DoesNotContain("_txtNotes", stock);
        Assert.DoesNotContain("_txtCurrency", stock);
        Assert.DoesNotContain("_txtGoodsAccount", stock);
    }
}
