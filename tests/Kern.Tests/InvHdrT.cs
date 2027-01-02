using System;
using System.IO;
using System.Linq;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Invoice header layout and payment behavior regression checks:
/// two aligned rows per side for commercial headers, distinct
/// document-family layouts, a flat window-surface header, and
/// exactly three payment situations. Additional fields remain
/// collapsed without losing persistence; table search is find-only
/// and highlights every visible matching cell.
/// </summary>
public sealed class InvHdrT
{
    [Fact]
    public void Header_TwoRows_LeftRightGroups_FlatSurface_AndThreePaymentChoices()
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

        // Sales, purchases and returns share two rows in each of two
        // borderless sections, with the original business fields retained.
        Assert.Contains("var outer = new Grid", header);
        Assert.Contains("var left = CreateFormGrid(1.2, 1.0, 1.0, 1.0)", header);
        Assert.Contains("var right = CreateFormGrid(1.2, 1.0)", header);
        Assert.Contains("Grid.SetColumn(right, 0)", header);
        Assert.Contains("Grid.SetColumn(left, 1)", header);
        Assert.Contains("SharedSizeGroup = sharedRow", header);
        Assert.Contains("for (var row = 0; row < 2; row++)", header);
        Assert.Contains("AddHeaderCell(left, 0, 0, Tf(PartyNameKey()", header);
        Assert.Contains("AddHeaderCell(left, 0, 6, Tf(\"Invoice.Date\"", header);
        Assert.Contains("AddHeaderCell(left, 1, 0, Tf(\"Invoice.Currency\"", header);
        Assert.Contains("AddHeaderCell(left, 1, 2, Tf(\"Invoice.Equivalence\"", header);
        Assert.Contains("AddHeaderCell(left, 1, 4, Tf(\"Invoice.PaymentMethod\"", header);
        Assert.Contains("AddHeaderCell(left, 1, 6, Tf(\"Invoice.Statement\"", header);
        Assert.Contains("AddHeaderCell(right, 0, 0, Tf(\"Invoice.AutoNumber\"", header);
        Assert.Contains("AddHeaderCell(right, 0, 2, Tf(\"Invoice.Warehouse\"", header);
        Assert.Contains("AddHeaderCell(right, 1, 0, Tf(\"Invoice.GoodsAccount\"", header);
        Assert.Contains("AddHeaderCell(right, 1, 2, Tf(PartyAccountLabelKey()", header);

        var extraStart = code.IndexOf("private Expander BuildExtraFieldsSection()", StringComparison.Ordinal);
        var extraEnd = code.IndexOf("private DockPanel BuildTransferHeaderPanel()", StringComparison.Ordinal);
        Assert.True(extraStart >= 0 && extraEnd > extraStart);
        Assert.DoesNotContain("Invoice.GoodsAccount", code[extraStart..extraEnd]);
        Assert.Contains("new GridLength(3, GridUnitType.Star)", code);
        Assert.Contains("headerHost = new Border", code);
        Assert.Contains("BorderThickness = new Thickness(0)", code);
        Assert.Contains("Background = Brushes.Transparent", code);

        var paymentStart = code.IndexOf("private void BuildPaymentCombo()", StringComparison.Ordinal);
        var paymentEnd = code.IndexOf("private Grid BuildFooterPanel()", StringComparison.Ordinal);
        Assert.True(paymentStart >= 0 && paymentEnd > paymentStart);
        var payment = code[paymentStart..paymentEnd];
        Assert.Contains("Tag = \"Cash\"", payment);
        Assert.Contains("Tag = \"Credit\"", payment);
        Assert.Contains("Tag = \"Bank\"", payment);
        Assert.Contains("Invoice.PaymentBank", payment);
        Assert.DoesNotContain("LoadPaymentSituations", payment);

        Assert.Contains("BuildExtraFieldsSection()", header);
        Assert.Contains("IsExpanded = false", code);
        Assert.Contains("Visibility = Visibility.Collapsed", code[extraStart..extraEnd]);
        Assert.Contains("StyleButton(_btnAdditionalFields, \"Invoice.AdditionalFields\")", code);
        Assert.Contains("_btnAdditionalFields.Visibility = _extraFields is null", code);
        Assert.Contains("_extraFields.Visibility = hasAdditionalData", code);
        Assert.Contains("expander.Collapsed +=", code);
        Assert.Contains("_extraFields.IsExpanded =", code);
        Assert.Contains("Invoice.DueDate", code);
        Assert.Contains("Invoice.ValidTill", code);

        // Search field above the grid header searches the data
        // in the table, find-only, Enter again for the next match.
        Assert.Contains("Tf(\"Invoice.GridSearch\"", code);
        Assert.Contains("GridSearchBehavior.FindInGrid(_grid, text, next)", code);
        Assert.Contains("GridSearchBehavior.ClearSearch(_grid)", code);
    }

    [Fact]
    public void Quotation_HasItsOwnTwoSectionHeaderWithoutSettlementFields()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = File.ReadAllText(Path.Combine(
            new[] { dir!.FullName, "app", "Views", "InvoiceWin.cs" }.ToArray()))
            .Replace("\r\n", "\n");

        var start = code.IndexOf("private DockPanel BuildQuotationHeaderPanel()", StringComparison.Ordinal);
        var end = code.IndexOf("private Grid BuildDocNoStrip()", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var header = code[start..end];
        Assert.Contains("for (var row = 0; row < 2; row++)", header);
        Assert.Contains("Invoice.ValidTill", header);
        Assert.Contains("Invoice.Reference", header);
        Assert.Contains("Invoice.Branch", header);
        Assert.Contains("Invoice.Warehouse", header);
        Assert.Contains("Invoice.Statement", header);
        Assert.DoesNotContain("_cmbPayment", header);
        Assert.DoesNotContain("Invoice.GoodsAccount", header);
        Assert.DoesNotContain("PartyAccountLabelKey", header);
        Assert.Contains("if (_doc.Kind == InvDocKind.Quotation)", code);
        var extraStart = code.IndexOf("private Expander BuildExtraFieldsSection()", StringComparison.Ordinal);
        var extraEnd = code.IndexOf("private DockPanel BuildTransferHeaderPanel()", extraStart, StringComparison.Ordinal);
        var extra = code[extraStart..extraEnd];
        Assert.Contains("if (_doc.Kind != InvDocKind.Quotation)", extra);
        Assert.Contains("if (_doc.Kind != InvDocKind.Quotation)\n            AddHeaderCell(grid, 2, 0, Tf(\"Invoice.ReceiptNo\"", extra);
        Assert.Contains("doc.Kind != InvDocKind.Quotation && doc.ValidTill is not null", code);
        Assert.Contains("doc.Kind == InvDocKind.PurchaseInvoice && doc.DueDate is not null", code);
    }

    /// <summary>
    /// Cash and bank default to their eligible settlement accounts;
    /// credit uses the selected party's linked GL account. Stock
    /// entry/exit retain their inventory-only header.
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
        // Credit: party account follows the party's linked GL account.
        Assert.Contains("ResolvePartyAccountDisplay(code, glAccountCode)", win);
        Assert.Contains("ResolvePartyAccountDisplay(_doc.PartyCode)", win);
        Assert.Contains("party.GlAccountCode", win);
        Assert.Contains("accountCode = _doc.IsSalesSide ? \"1201\" : \"2201\"", win);
        Assert.Contains("InvPaymentMethod.Bank", win);
        Assert.Contains("Bank = 4", doc);
        Assert.Contains("_txtPartyAccount.IsReadOnly = _doc.PaymentMethod == InvPaymentMethod.Credit;", win);
        Assert.Contains("InvPaymentMethod.Credit => accounts.Where(account =>", win);
        var accounting = Read("app", "SvcApp", "Accounting.cs");
        Assert.Contains("IsCashAccount", accounting);
        Assert.Contains("IsBankAccount", accounting);
        Assert.Contains("private bool ResolveAccountField", win);
        Assert.Contains("accounts.Where(AccRepo.IsCashAccount)", win);
        Assert.Contains("accounts.Where(AccRepo.IsBankAccount)", win);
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
        Assert.Contains("var left = CreateFormGrid(1.2)", stock);
        Assert.Contains("var right = CreateFormGrid(1.2)", stock);
        Assert.Contains("for (var row = 0; row < 2; row++)", stock);
        Assert.Contains("Grid.SetColumn(right, 0)", stock);
        Assert.Contains("Grid.SetColumn(left, 1)", stock);
        Assert.DoesNotContain("_cmbPayment", stock);
        Assert.DoesNotContain("_txtParty", stock);
        Assert.DoesNotContain("_txtReference", stock);
        Assert.DoesNotContain("_txtBranch", stock);
        Assert.DoesNotContain("_txtNotes", stock);
        Assert.DoesNotContain("_txtCurrency", stock);
        Assert.DoesNotContain("_txtGoodsAccount", stock);
    }

    [Fact]
    public void ReturnSpecificHeaderFields_AreEditableAndRoundTrip()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var code = File.ReadAllText(Path.Combine(
            new[] { dir!.FullName, "app", "Views", "InvoiceWin.cs" }.ToArray()))
            .Replace("\r\n", "\n");

        Assert.Contains("if (_doc.Kind == InvDocKind.SalesReturn)", code);
        Assert.Contains("LoadReturnReasonOptions();", code);
        Assert.Contains("SrtRepo.ListReasons()", code);
        Assert.Contains("reason.DisplayName(language)", code);
        Assert.Contains("SelectReturnReason(doc.ReturnReasonCode);", code);
        Assert.Contains("_doc.ReturnReasonCode = (_cmbReturnReason.SelectedItem as ComboBoxItem)?.Tag?.ToString()", code);
        Assert.Contains("Invoice.ReturnReasonRequired", code);

        Assert.Contains("else if (_doc.Kind == InvDocKind.PurchaseReturn)", code);
        Assert.Contains("Invoice.SupplierCreditNoteRef", code);
        Assert.Contains("_txtSupplierCreditNoteRef.Text = doc.SupplierCreditNoteRef;", code);
        Assert.Contains("_doc.SupplierCreditNoteRef = _txtSupplierCreditNoteRef.Text.Trim();", code);
        Assert.Contains("!string.IsNullOrWhiteSpace(doc.ReturnReasonCode)", code);
        Assert.Contains("!string.IsNullOrWhiteSpace(doc.SupplierCreditNoteRef)", code);
        Assert.Contains("if (_doc.Kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn)", code);
        Assert.Contains("expander.IsExpanded = true;", code);
    }

    [Fact]
    public void OpeningStock_HasOnlySixHeaderFields_BlankGoodsAccount_AndOneTimeGuard()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(
            Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()))
            .Replace("\r\n", "\n");

        var win = Read("app", "Views", "InvoiceWin.cs");
        var docModel = Read("app", "InvDoc.cs");
        Assert.Contains("GoodsAccountName = kind == InvDocKind.OpeningStock", win);
        Assert.Contains("InvDocKind.OpeningStock => string.Empty", docModel);
        Assert.Contains("? string.Empty", win);
        var start = win.IndexOf("private DockPanel BuildOpeningHeaderPanel()", StringComparison.Ordinal);
        var end = win.IndexOf("private StackPanel BuildTaxField()", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var header = win[start..end];
        Assert.Contains("var outer = new Grid", header);
        Assert.Contains("var left = CreateFormGrid", header);
        Assert.Contains("var right = CreateFormGrid", header);
        Assert.Contains("Grid.SetColumn(right, 0)", header);
        Assert.Contains("Grid.SetColumn(left, 1)", header);
        Assert.Contains("for (var i = 0; i < 2; i++)", header);
        Assert.Contains("Invoice.Warehouse", header);
        Assert.Contains("Invoice.Date", header);
        Assert.Contains("Invoice.AutoNumber", header);
        Assert.Contains("Invoice.Currency", header);
        Assert.Contains("Invoice.Equivalence", header);
        Assert.Contains("Invoice.GoodsAccount", header);
        Assert.DoesNotContain("Invoice.Reference", header);
        Assert.DoesNotContain("Invoice.Branch", header);
        Assert.DoesNotContain("Invoice.Statement", header);
        Assert.DoesNotContain("_txtNotes", header);
        Assert.Contains("_doc.GoodsAccountName = IsOpening", win);
        Assert.Contains("_txtGoodsAccount.Text.Trim()", win);
        Assert.Contains("_doc.CurrencyCode = IsServiceDoc", win);

        var repo = Read("app", "SvcApp", "InvRepo.cs");
        Assert.Contains("EnsureSingleOpeningStockDocument(connection, tx, doc.DocId)", repo);
        Assert.Contains("doc.Kind == InvDocKind.OpeningStock", repo);
        Assert.Contains("doc_kind='OPN'", repo);
        Assert.Contains("Only one opening inventory document is allowed for this company.", repo);
        Assert.Contains("pg_advisory_xact_lock", repo);
        Assert.Contains("var notDeleted = DatabaseRuntime.IsPostgreSql() ? \"FALSE\" : \"0\";", repo);
        Assert.True(repo.Split("EnsureSingleOpeningStockDocument(connection, tx, doc.DocId)").Length - 1 >= 2);
        Assert.Contains("InvDocKind.OpeningStock => new Effects(false, false, true, false, false, false, 1)", repo);
    }

    // P0-1/P0-3 (2026-12-30): behavioral types + homed header
    // facts. Hand-computed: 2 x 50 = 100, tax 5% = 5,
    // insurance 7, extra 3, discount 10 => total 105.
    private static InvDoc HomedDoc(InvDocKind kind) => new()
    {
        Kind = kind, InsuranceAmount = 7m, LinesExtraAmount = 3m,
        LinesDiscountAmount = 10m,
        Lines = { new InvLine { ItemCode = "A", Qty = 2m, UnitPrice = 50m, TaxCode = "VAT5", TaxRate = 5m } }
    };

    [Fact]
    public void Insurance_IsPartOfDocumentTotal()
    {
        var doc = HomedDoc(InvDocKind.SalesInvoice);
        Assert.Equal(100m, doc.Subtotal);
        Assert.Equal(5m, doc.TaxAmount);
        Assert.Equal(105m, doc.InvoiceValue);
        Assert.Equal(100m, doc.NetAmount);
    }

    [Theory]
    [InlineData(InvDocKind.SalesInvoice, -1, true, 1)]
    [InlineData(InvDocKind.PosSale, -1, true, 1)]
    [InlineData(InvDocKind.SalesReturn, 1, true, -1)]
    [InlineData(InvDocKind.PurchaseInvoice, 1, true, 1)]
    [InlineData(InvDocKind.PurchaseReturn, -1, true, -1)]
    [InlineData(InvDocKind.StockIn, 1, false, 0)]
    [InlineData(InvDocKind.StockOut, -1, false, 0)]
    [InlineData(InvDocKind.OpeningStock, 1, false, 0)]
    public void BehaviorMatrix_DeclaresStockGlTaxSign(InvDocKind kind, int dir, bool gl, int sign)
    {
        var fx = InvPostingPolicy.For(kind);
        Assert.Equal(dir, fx.StockDirection);
        Assert.Equal(gl, fx.Gl);
        Assert.Equal(gl, fx.PartyLedger);
        Assert.Equal(gl, fx.Tax);
        Assert.Equal(sign, fx.Sign);
        Assert.False(fx.Blocked);
    }

    [Fact]
    public void StockOnly_NoTaxStatementNoSettlement_CommercialPositiveTotal()
    {
        var stock = HomedDoc(InvDocKind.StockIn);
        Assert.Empty(stock.TaxStatement());
        stock.PaymentAllocations.Add(new InvPayAlloc { MethodCode = "CASH", Amount = 105m });
        Assert.Throws<InvalidOperationException>(() => InvPostingPolicy.Validate(stock));
        var ok = HomedDoc(InvDocKind.PurchaseInvoice);
        InvPostingPolicy.Validate(ok);
        ok.InsuranceAmount = -1m;
        Assert.Throws<InvalidOperationException>(() => InvPostingPolicy.Validate(ok));
    }

    [Fact]
    public void HeaderHomes_PersistMigration222BothEngines()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string Read(params string[] parts) => File.ReadAllText(
            Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
        var repo = Read("app", "SvcApp", "InvRepo.cs");
        Assert.Contains("insurance_amount, print_count, doc_uuid", repo);
        Assert.Contains("RegisterPrint", repo);
        Assert.Contains("InvPostingPolicy.Validate(doc)", repo);
        var win = Read("app", "Views", "InvoiceWin.cs");
        Assert.Contains("Invoice.Insurance", win);
        Assert.Contains("Invoice.PrintCount", win);
        foreach (var engine in new[] { "sqlite", "postgresql" })
        {
            var bundle = Read("dba", "mig", engine, "vch.sql");
            Assert.Contains("222_invoice_header_homes.sql", bundle);
            Assert.Contains("doc_uuid", bundle);
        }
    }
}
