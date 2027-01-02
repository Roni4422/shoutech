using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Fix Phase Step 3 — real GL posting for operational documents
/// (sweep J-2 + J-3). Pins, against real migrated SQLite databases:
///   * posting a sales / purchase invoice, sales / purchase return or
///     POS sale through InvRepo creates a REAL, balanced journal entry
///     linked to the document (source_doc_type/id/no, migration 060),
///     and the document's journal_doc_no is that entry's real document
///     number — never the fabricated "JV-"+DocNo of the old code;
///   * order→invoice conversion and manufacturing completion post to GL
///     in the document's own transaction, and manufacturing cancellation
///     reverses the entry symmetrically through the Reverse path;
///   * asset depreciation posts Dr expense / Cr accumulated, and a
///     second run posts only the increment;
///   * posting into a period with no open fiscal period fails and the
///     document stays Draft;
///   * J-3: an unknown cost center fails journal posting with ACC-5009
///     and a cost_required account without a center fails with ACC-5010.
/// Execution requires Windows (net8.0-windows testhost); the same
/// scenarios are verified headlessly by
/// ~/workspace/research/fix-step3/gl_harness.py (see docs/FIX_PHASE_STEP1.md).
/// </summary>
public class GlPostingTests
{
    private const string Actor = "gl-test";
    private const string CompanyCode = "GL1";

    [Fact]
    public async Task SalesInvoice_Post_UsesCountryTaxAccount_AndWritesImmutableTaxSnapshot()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var setup = connection.CreateCommand();
            setup.CommandText = """
                INSERT INTO company_tax_settings
                    (company_code, country_code, tax_enabled, tax_scheme)
                VALUES ('GL1', 'SA', 1, 'VAT');
                INSERT INTO company_tax_rules
                    (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                     rate, calculation_mode, is_recoverable, output_account_code, input_account_code,
                     effective_from, is_default, is_active)
                VALUES ('GL1', 'SA', 'VAT15', 'Standard VAT', 'VAT', 'Standard',
                        15, 'Exclusive', 1, '2205', '1205', '2026-01-01', 1, 1);
                """;
            setup.ExecuteNonQuery();
        }

        var doc = await PostInvoiceAsync(
            db, InvDocKind.SalesInvoice, qty: 1m, price: 100m, taxRate: 15m, taxCode: "VAT15");

        var entry = SingleEntry(db, "SAL", doc.DocId);
        AssertBalanced(entry);
        Assert.Equal(15m, Line(entry, "2205").Credit);

        var purchase = await PostInvoiceAsync(
            db, InvDocKind.PurchaseInvoice, qty: 1m, price: 100m, taxRate: 15m, taxCode: "VAT15");
        var purchaseEntry = SingleEntry(db, "PUR", purchase.DocId);
        AssertBalanced(purchaseEntry);
        Assert.Equal(15m, Line(purchaseEntry, "1205").Debit);

        using var verify = new SqliteConnection(db.ConnectionString);
        verify.Open();
        using var query = verify.CreateCommand();
        query.CommandText = """
            SELECT country_code, tax_code, tax_rate, taxable_amount, tax_amount,
                   tax_direction, tax_account_code, journal_doc_no, document_date
            FROM tax_transactions
            WHERE company_code='GL1' AND source_doc_kind='SAL'
              AND source_doc_id=$doc AND line_no=1;
            """;
        query.Parameters.AddWithValue("$doc", doc.DocId);
        using var reader = query.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("SA", reader.GetString(0));
        Assert.Equal("VAT15", reader.GetString(1));
        Assert.Equal(15m, reader.GetDecimal(2));
        Assert.Equal(100m, reader.GetDecimal(3));
        Assert.Equal(15m, reader.GetDecimal(4));
        Assert.Equal("OUTPUT", reader.GetString(5));
        Assert.Equal("2205", reader.GetString(6));
        Assert.Equal(entry.DocumentNumber, reader.GetString(7));
        Assert.Equal("2026-03-10", reader.GetString(8));
        Assert.False(reader.Read());
        reader.Close();

        using var purchaseQuery = verify.CreateCommand();
        purchaseQuery.CommandText = """
            SELECT tax_direction, tax_account_code, tax_amount
            FROM tax_transactions
            WHERE company_code='GL1' AND source_doc_kind='PUR'
              AND source_doc_id=$doc AND line_no=1;
            """;
        purchaseQuery.Parameters.AddWithValue("$doc", purchase.DocId);
        using var purchaseReader = purchaseQuery.ExecuteReader();
        Assert.True(purchaseReader.Read());
        Assert.Equal("INPUT", purchaseReader.GetString(0));
        Assert.Equal("1205", purchaseReader.GetString(1));
        Assert.Equal(15m, purchaseReader.GetDecimal(2));
        Assert.False(purchaseReader.Read());
        purchaseReader.Close();

        using var mutation = verify.CreateCommand();
        mutation.CommandText = """
            UPDATE tax_transactions SET tax_amount=0
            WHERE company_code='GL1' AND source_doc_kind='SAL' AND source_doc_id=$doc AND line_no=1;
            """;
        mutation.Parameters.AddWithValue("$doc", doc.DocId);
        Assert.Throws<SqliteException>(() => mutation.ExecuteNonQuery());

        mutation.Parameters.Clear();
        mutation.CommandText = """
            DELETE FROM tax_transactions
            WHERE company_code='GL1' AND source_doc_kind='SAL' AND source_doc_id=$doc AND line_no=1;
            """;
        mutation.Parameters.AddWithValue("$doc", doc.DocId);
        Assert.Throws<SqliteException>(() => mutation.ExecuteNonQuery());
    }

    [Fact]
    public async Task PurchaseInvoice_Post_ExpendsNonRecoverableTaxIntoInventoryCost()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var setup = connection.CreateCommand();
            setup.CommandText = """
                INSERT INTO company_tax_settings
                    (company_code, country_code, tax_enabled, tax_scheme)
                VALUES ('GL1', 'SA', 1, 'VAT');
                INSERT INTO company_tax_rules
                    (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                     rate, calculation_mode, is_recoverable, output_account_code, input_account_code,
                     effective_from, is_default, is_active, data_status)
                VALUES ('GL1', 'SA', 'VAT-NR', 'Non-recoverable VAT', 'VAT', 'Exempt',
                        15, 'Exclusive', 0, '2205', '1205', '2026-01-01', 1, 1, 'USER_CONFIGURED');
                """;
            setup.ExecuteNonQuery();
        }

        var doc = await PostInvoiceAsync(
            db, InvDocKind.PurchaseInvoice, qty: 1m, price: 100m, taxRate: 15m, taxCode: "VAT-NR");

        var entry = SingleEntry(db, "PUR", doc.DocId);
        AssertBalanced(entry);
        // Stockable line: cost (incl. non-recoverable tax) debits
        // Inventory, not Purchases.
        Assert.Equal(115m, Line(entry, "1203").Debit);
        Assert.DoesNotContain(entry.Lines, line => line.Code == "402");
        Assert.DoesNotContain(entry.Lines, line => line.Code == "1205");

        using var verify = new SqliteConnection(db.ConnectionString);
        verify.Open();
        using var query = verify.CreateCommand();
        query.CommandText = """
            SELECT is_recoverable, tax_amount, tax_direction
            FROM tax_transactions
            WHERE company_code='GL1' AND source_doc_kind='PUR'
              AND source_doc_id=$doc AND line_no=1;
            """;
        query.Parameters.AddWithValue("$doc", doc.DocId);
        using var reader = query.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(0, reader.GetInt32(0));
        Assert.Equal(15m, reader.GetDecimal(1));
        Assert.Equal("INPUT", reader.GetString(2));
        Assert.False(reader.Read());
        reader.Close();

        // The stock receipt capitalizes the same non-recoverable tax
        // the Inventory debit carries: stock value == GL, 115.
        using var stock = verify.CreateCommand();
        stock.CommandText = """
            SELECT COALESCE(SUM(cost_amount), 0) FROM item_stock_movements
            WHERE document_no = $docNo AND movement_type = 'PUR';
            """;
        stock.Parameters.AddWithValue("$docNo", doc.DocNo);
        Assert.Equal(115m, Convert.ToDecimal(stock.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task SalesInvoice_Post_CreatesBalancedLinkedGlEntry_AndStampsRealJournalNumber()
    {
        using var db = await SeededAsync();
        var doc = await PostInvoiceAsync(db, InvDocKind.SalesInvoice, qty: 2m, price: 100m, taxRate: 0m);

        var entry = SingleEntry(db, "SAL", doc.DocId);
        Assert.Equal("JRN-1", entry.DocumentNumber);
        Assert.Equal(doc.DocNo, entry.SourceNo);
        AssertBalanced(entry);

        var journalStore = new JournalRepository("SQLite", db.ConnectionString);
        var loadedByCentralNumber = await journalStore.FindByDocumentNumberAsync(
            db.CompanyId, "JRN-1", new DateOnly(2026, 3, 10));
        Assert.NotNull(loadedByCentralNumber);
        Assert.Equal("JRN-1", loadedByCentralNumber!.DocumentNumber);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => journalStore.FindByDocumentNumberAsync(db.CompanyId, "JRN-1"));
        Assert.Equal(200m, Line(entry, "1201").Debit);

        var second = await PostInvoiceAsync(db, InvDocKind.PurchaseInvoice, qty: 1m, price: 25m, taxRate: 0m);
        var secondEntry = SingleEntry(db, "PUR", second.DocId);
        Assert.Equal("JRN-2", secondEntry.DocumentNumber);

        var nextYear = Math.Max(2027, DateTime.Today.Year + 1);
        await new AccountingStructureRepository("SQLite", db.ConnectionString)
            .CreateFiscalYearAsync(db.CompanyId, nextYear, Actor);
        var nextPeriod = await journalStore.PostDocumentAsync(
            new GlDocumentRequest(db.CompanyId, new DateOnly(nextYear, 3, 10), "New fiscal year", "MAN", $"FY{nextYear}-1",
                $"MAN-FY{nextYear}-1", "SAR", 1m, new GlLineRequest[]
                {
                    new("131", 10m, 0m), new("301", 0m, 10m)
                }), Actor);
        Assert.Equal("JRN-1", nextPeriod.DocumentNumber);
        var loadedNextPeriod = await journalStore.FindByDocumentNumberAsync(
            db.CompanyId, $"JRN-1", new DateOnly(nextYear, 3, 10));
        Assert.NotNull(loadedNextPeriod);
        Assert.Equal("JRN-1", loadedNextPeriod!.DocumentNumber);
        Assert.Equal(200m, Line(entry, "301").Credit);
        // COGS at the item's current cost (avg 40 x 2).
        Assert.Equal(80m, Line(entry, "401").Debit);
        Assert.Equal(80m, Line(entry, "1203").Credit);

        var loaded = InvRepo.Load(doc.DocId, InvDocKind.SalesInvoice);
        Assert.NotNull(loaded);
        Assert.Equal(entry.DocumentNumber, loaded!.JournalDocNo);
    }

    [Fact]
    public async Task PurchaseInvoice_Post_DebitsInventory_CreditsPayable()
    {
        using var db = await SeededAsync();
        var doc = await PostInvoiceAsync(db, InvDocKind.PurchaseInvoice, qty: 3m, price: 50m, taxRate: 0m);

        var entry = SingleEntry(db, "PUR", doc.DocId);
        AssertBalanced(entry);
        Assert.Equal(150m, Line(entry, "1203").Debit);
        Assert.DoesNotContain(entry.Lines, line => line.Code == "402");
        Assert.Equal(150m, Line(entry, "2201").Credit);
    }

    [Fact]
    public async Task SalesReturn_Post_MirrorsSalesEntry()
    {
        using var db = await SeededAsync();
        var original = await PostInvoiceAsync(db, InvDocKind.SalesInvoice, qty: 1m, price: 100m, taxRate: 0m);
        var doc = await PostInvoiceAsync(
            db, InvDocKind.SalesReturn, qty: 1m, price: 100m, taxRate: 0m,
            originalDocId: original.DocId,
            originalDocKind: InvDocKind.SalesInvoice,
            originalDocNo: original.DocNo);

        var entry = SingleEntry(db, "SRT", doc.DocId);
        AssertBalanced(entry);
        Assert.Equal(100m, Line(entry, "302").Debit);
        Assert.Equal(100m, Line(entry, "1201").Credit);
        Assert.Equal(40m, Line(entry, "1203").Debit);
        Assert.Equal(40m, Line(entry, "401").Credit);
    }

    [Fact]
    public async Task PurchaseReturn_Post_MirrorsPurchaseEntry()
    {
        using var db = await SeededAsync();
        var original = await PostInvoiceAsync(db, InvDocKind.PurchaseInvoice, qty: 1m, price: 50m, taxRate: 0m);
        var doc = await PostInvoiceAsync(
            db, InvDocKind.PurchaseReturn, qty: 1m, price: 50m, taxRate: 0m,
            originalDocId: original.DocId,
            originalDocKind: InvDocKind.PurchaseInvoice,
            originalDocNo: original.DocNo);

        var entry = SingleEntry(db, "PRT", doc.DocId);
        AssertBalanced(entry);
        Assert.Equal(50m, Line(entry, "2201").Debit);
        Assert.Equal(50m, Line(entry, "1203").Credit);
        Assert.DoesNotContain(entry.Lines, line => line.Code == "403");
    }

    [Fact]
    public async Task DuplicateItemLines_SalesAndPos_CogsConsumedOnce()
    {
        using var db = await SeededAsync();
        // Same item on two lines (1 + 2 units at avg cost 40):
        // the grouped movement cost is 120 total. Emitting it per
        // line (the old native SAL/POS path) doubled COGS to 240.
        InvLine[] Lines() => new[]
        {
            new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = 1m, UnitPrice = 100m, WarehouseId = 1 },
            new InvLine { LineNo = 2, ItemId = 42, ItemCode = "MAT-42", Qty = 2m, UnitPrice = 100m, WarehouseId = 1 }
        };

        var sale = PostLines(db, InvDocKind.SalesInvoice, Lines());
        var saleEntry = SingleEntry(db, "SAL", sale.DocId);
        AssertBalanced(saleEntry);
        Assert.Equal(120m, saleEntry.Lines.Where(l => l.Code == "401").Sum(l => l.Debit));
        Assert.Equal(120m, saleEntry.Lines.Where(l => l.Code == "1203").Sum(l => l.Credit));

        var pos = PostLines(db, InvDocKind.PosSale, Lines(), paid: 300m);
        var posEntry = SingleEntry(db, "POS", pos.DocId);
        AssertBalanced(posEntry);
        Assert.Equal(120m, posEntry.Lines.Where(l => l.Code == "401").Sum(l => l.Debit));
        Assert.Equal(120m, posEntry.Lines.Where(l => l.Code == "1203").Sum(l => l.Credit));
    }

    [Fact]
    public async Task PurchaseInvoice_StockableAndServiceLines_SplitInventoryAndPurchases_ReturnMirrors()
    {
        using var db = await SeededAsync();
        AccRepo.Save(null, new AccRepo.AccRec(
            string.Empty, "1213", null, "Inventory Alt", "Inventory Alt", "Postable", "Active", "Low", "Unspecified",
            false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
            renumberDescendants: false);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                UPDATE items SET acc_inventory = '1213' WHERE item_id = 42;
                INSERT INTO items
                    (item_id, company_id, code, name, is_stocked, is_service, item_type, avg_cost, is_deleted)
                VALUES (43, '{CompanyCode}', 'SVC-43', 'Service', 0, 1, 'Service', 0, 0);
                """;
            cmd.ExecuteNonQuery();
        }
        InvLine[] Lines() => new[]
        {
            new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = 2m, UnitPrice = 50m, WarehouseId = 1 },
            new InvLine { LineNo = 2, ItemId = 43, ItemCode = "SVC-43", Qty = 1m, UnitPrice = 30m, WarehouseId = 1 }
        };

        var purchase = PostLines(db, InvDocKind.PurchaseInvoice, Lines());
        var entry = SingleEntry(db, "PUR", purchase.DocId);
        AssertBalanced(entry);
        // Stockable: the item's acc_inventory; service: Purchases.
        Assert.Equal(100m, entry.Lines.Where(l => l.Code == "1213").Sum(l => l.Debit));
        Assert.Equal(30m, entry.Lines.Where(l => l.Code == "402").Sum(l => l.Debit));
        Assert.Equal(130m, Line(entry, "2201").Credit);
        Assert.DoesNotContain(entry.Lines, l => l.Code == "1203");

        var returned = PostLines(db, InvDocKind.PurchaseReturn, Lines(),
            originalDocId: purchase.DocId,
            originalDocKind: InvDocKind.PurchaseInvoice,
            originalDocNo: purchase.DocNo);
        var returnEntry = SingleEntry(db, "PRT", returned.DocId);
        AssertBalanced(returnEntry);
        Assert.Equal(100m, returnEntry.Lines.Where(l => l.Code == "1213").Sum(l => l.Credit));
        Assert.Equal(30m, returnEntry.Lines.Where(l => l.Code == "403").Sum(l => l.Credit));
        Assert.Equal(130m, Line(returnEntry, "2201").Debit);
        Assert.DoesNotContain(returnEntry.Lines, l => l.Code == "402");
    }

    [Fact]
    public async Task PosSale_Post_DebitsCash_NotReceivable()
    {
        using var db = await SeededAsync();
        var doc = await PostInvoiceAsync(db, InvDocKind.PosSale, qty: 1m, price: 100m, taxRate: 0m, paid: 100m);

        var entry = SingleEntry(db, "POS", doc.DocId);
        AssertBalanced(entry);
        Assert.Equal(100m, Line(entry, "131").Debit);
        Assert.Equal(100m, Line(entry, "301").Credit);
    }

    [Fact]
    public async Task InvoiceReversal_ReturnDocument_PostsMirroringGl_SoNetGlIsZero()
    {
        using var db = await SeededAsync();
        var doc = await PostInvoiceAsync(db, InvDocKind.SalesInvoice, qty: 1m, price: 100m, taxRate: 0m);

        var reversalId = InvRepo.ReversePostedInvoice(doc.DocId, InvDocKind.SalesInvoice, "test reversal", Actor);
        var reversalEntry = SingleEntry(db, "SRT", reversalId);
        AssertBalanced(reversalEntry);

        // Net GL effect of invoice + its return across every account is 0.
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM (
              SELECT l.account_id
              FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
              WHERE e.status = 1 GROUP BY l.account_id
              HAVING ABS(COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0)) > 0.0001);
            """;
        var unbalancedAccountCount = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (unbalancedAccountCount != 0)
        {
            using var diagnostic = connection.CreateCommand();
            diagnostic.CommandText = """
                SELECT a.account_code || '=' ||
                       CAST(ROUND(COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0), 4) AS TEXT)
                FROM journal_entry_lines l
                JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
                JOIN chart_of_accounts a ON a.account_id = l.account_id
                WHERE e.status = 1
                GROUP BY a.account_code
                HAVING ABS(COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0)) > 0.0001
                ORDER BY a.account_code;
                """;
            using var reader = diagnostic.ExecuteReader();
            var residuals = new List<string>();
            while (reader.Read()) residuals.Add(reader.GetString(0));
            Assert.Fail($"Invoice reversal left {unbalancedAccountCount} non-zero GL account balances: {string.Join(", ", residuals)}");
        }
    }

    [Fact]
    public async Task SavingDraftOutsideFiscalCoverage_FailsWithoutCreatingDocument()
    {
        using var db = await SeededAsync();
        var doc = new InvDoc
        {
            Kind = InvDocKind.SalesInvoice,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesInvoice),
            DocDate = new DateTime(2025, 5, 1), // fiscal year 2026 only
            PartyId = 7,
            PartyCode = "CUST-1",
            PartyName = "Customer One",
            WarehouseId = 1,
            CurrencyCode = "SAR",
            Lines = { new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = 1m, UnitPrice = 10m, WarehouseId = 1 } }
        };

        var error = Assert.Throws<AppError>(() => InvRepo.SaveDraft(doc));
        Assert.Equal(ErrorCodes.PeriodClosedPosting, error.Code);
        Assert.Equal(0, doc.DocId);

        using var verify = new SqliteConnection(db.ConnectionString);
        verify.Open();
        using var count = verify.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM sales_documents WHERE doc_no = $number;";
        count.Parameters.AddWithValue("$number", doc.DocNo);
        Assert.Equal(0L, Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task EditingDraftAfterFiscalPeriodCloses_FailsAndPreservesStoredDocument()
    {
        using var db = await SeededAsync();
        var doc = new InvDoc
        {
            Kind = InvDocKind.SalesInvoice,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesInvoice),
            DocDate = new DateTime(2026, 3, 10),
            PartyId = 7,
            PartyCode = "CUST-1",
            PartyName = "Customer One",
            WarehouseId = 1,
            CurrencyCode = "SAR",
            Lines = { new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = 1m, UnitPrice = 10m, WarehouseId = 1 } }
        };
        InvRepo.SaveDraft(doc);

        using (var close = new SqliteConnection(db.ConnectionString))
        {
            close.Open();
            using var command = close.CreateCommand();
            command.CommandText = """
                UPDATE fiscal_periods
                SET status = 'CLOSED'
                WHERE fiscal_year_id IN (
                    SELECT fiscal_year_id FROM fiscal_years WHERE company_id = $company
                );
                """;
            command.Parameters.AddWithValue("$company", db.CompanyId.ToString("D"));
            Assert.True(command.ExecuteNonQuery() > 0);
        }

        doc.Lines[0].UnitPrice = 11m;
        var error = Assert.Throws<AppError>(() => InvRepo.SaveDraft(doc));
        Assert.Equal(ErrorCodes.PeriodClosedPosting, error.Code);

        var loaded = InvRepo.Load(doc.DocId, InvDocKind.SalesInvoice);
        Assert.NotNull(loaded);
        Assert.Equal(10m, loaded!.Lines.Single().UnitPrice);
        Assert.Equal(InvDocStatus.Draft, loaded.Status);
    }

    [Fact]
    public async Task JournalPost_DraftCannotPostAfterFiscalPeriodCloses()
    {
        using var db = await SeededAsync();
        var store = new JournalRepository("SQLite", db.ConnectionString);
        var journal = new JournalService(store);
        var cash = await store.ResolveAccountIdAsync(db.CompanyId, "131");
        var sales = await store.ResolveAccountIdAsync(db.CompanyId, "301");
        var entryId = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 10), "Closed period", Actor,
            new[]
            {
                new JournalLineRequest(cash, 25m, 0m),
                new JournalLineRequest(sales, 0m, 25m)
            }, documentNumber: "JV-GL-CLOSED");

        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var close = connection.CreateCommand();
            close.CommandText = """
                UPDATE fiscal_periods
                SET status = 'CLOSED'
                WHERE fiscal_year_id IN (
                    SELECT fiscal_year_id FROM fiscal_years WHERE company_id = $company
                );
                """;
            close.Parameters.AddWithValue("$company", db.CompanyId.ToString("D"));
            Assert.True(close.ExecuteNonQuery() > 0);
        }

        var periodError = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(entryId, Actor));
        Assert.Equal(ErrorCodes.PeriodClosedPosting, periodError.Code);

        using var verify = new SqliteConnection(db.ConnectionString);
        verify.Open();
        using var status = verify.CreateCommand();
        status.CommandText = "SELECT status FROM journal_entries WHERE journal_entry_id = $id;";
        status.Parameters.AddWithValue("$id", entryId.ToString("D"));
        Assert.Equal((long)JournalEntryStatus.Draft,
            Convert.ToInt64(status.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task JournalPost_UnknownCostCenter_FailsWithAcc5009()
    {
        using var db = await SeededAsync();
        var store = new JournalRepository("SQLite", db.ConnectionString);
        var journal = new JournalService(store);
        var cash = await store.ResolveAccountIdAsync(db.CompanyId, "131");
        var sales = await store.ResolveAccountIdAsync(db.CompanyId, "301");
        var entryId = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 10), "Bad CC", Actor,
            new[]
            {
                new JournalLineRequest(cash, 50m, 0m, null, "NOPE"),
                new JournalLineRequest(sales, 0m, 50m, null, "NOPE")
            }, documentNumber: "JV-GL-CC1");
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(entryId, Actor));
        Assert.Equal(ErrorCodes.CostCenterUnknown, error.Code);
    }

    [Fact]
    public async Task JournalPost_CostRequiredAccountWithoutCenter_FailsWithAcc5010()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE chart_of_accounts SET cost_required = 1 WHERE account_code = '301';";
            cmd.ExecuteNonQuery();
        }
        var store = new JournalRepository("SQLite", db.ConnectionString);
        var journal = new JournalService(store);
        var cash = await store.ResolveAccountIdAsync(db.CompanyId, "131");
        var sales = await store.ResolveAccountIdAsync(db.CompanyId, "301");
        var entryId = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 10), "Missing CC", Actor,
            new[]
            {
                new JournalLineRequest(cash, 50m, 0m),
                new JournalLineRequest(sales, 0m, 50m)
            }, documentNumber: "JV-GL-CC2");
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(entryId, Actor));
        Assert.Equal(ErrorCodes.CostCenterRequired, error.Code);
    }

    [Fact]
    public async Task DocumentPosting_DuplicateSource_IsBlockedWithAcc5012()
    {
        using var db = await SeededAsync();
        var store = new JournalRepository("SQLite", db.ConnectionString);
        var request = new GlDocumentRequest(db.CompanyId, new DateOnly(2026, 3, 10), "Doc X", "SAL", "999", "SAL-999",
            "SAR", 1m, new GlLineRequest[]
            {
                new("1201", 10m, 0m), new("301", 0m, 10m)
            });
        var first = await store.PostDocumentAsync(request, Actor);
        Assert.Equal("JRN-1", first.DocumentNumber);
        var error = await Assert.ThrowsAsync<AppError>(() => store.PostDocumentAsync(request, Actor));
        Assert.Equal(ErrorCodes.DocumentAlreadyPostedToGl, error.Code);

        // Origin rule (Man 2026-12-25): the voucher-window Reverse
        // path refuses a SAL voucher; it reverses only in its origin
        // window / document cancellation, i.e. the shared core.
        var origin = await Assert.ThrowsAsync<AppError>(
            () => store.ReverseAsync(first.JournalEntryId, Actor));
        Assert.Equal(ErrorCodes.JournalEntryNotEditable, origin.Code);
        Guid reversalId;
        await using (var connection = new SqliteConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            reversalId = GlPosting.ReverseInTransaction(
                connection, transaction, "SQLite", first.JournalEntryId, Actor);
            await transaction.CommitAsync();
        }
        Assert.NotEqual(Guid.Empty, reversalId);
        var reversal = await store.FindByDocumentNumberAsync(
            db.CompanyId, "JRN-2", new DateOnly(2026, 3, 10));
        Assert.NotNull(reversal);
        Assert.Equal(reversalId, reversal!.Id);
        Assert.Equal(JournalEntryStatus.Posted, reversal!.Status);
        Assert.Equal(10m, reversal.Lines.Single(l => l.AccountCode == "1201").Credit);
    }

    [Fact]
    public async Task Manufacturing_PostAndCancel_PostsAndReversesGl()
    {
        using var db = await SeededAsync();
        SeedMfgFixtures(db);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);
        var service = new MfgOrderService(repo);
        var order = new MfgOrder
        {
            DocDate = new DateOnly(2026, 3, 10),
            ItemCode = "FG-1",
            ItemName = "Finished",
            Qty = 10m,
            UnitCode = "PCS",
            WarehouseCode = "1",
            OverheadAmount = 0m,
            Lines = new List<MfgOrderLine>
            {
                new() { LineKind = MfgLineKinds.Raw, ItemCode = "RM-1", ItemName = "Raw", Qty = 10m, UnitCode = "KG", UnitCost = 2m, StandardUnitCost = 2m }
            }
        };
        await service.SaveDraftAsync(CompanyCode, order, Actor);
        await service.PostAsync(CompanyCode, order.Id, Actor);

        var entry = SingleEntry(db, "MFG", order.Id.ToString("D"));
        AssertBalanced(entry);
        Assert.Equal(20m, entry.Lines.Where(l => l.Code == "1203").Sum(l => l.Debit));
        Assert.Equal(20m, entry.Lines.Where(l => l.Code == "1203").Sum(l => l.Credit));

        await service.CancelAsync(CompanyCode, order.Id, Actor);
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT status FROM journal_entries WHERE journal_entry_id = $id;";
        cmd.Parameters.AddWithValue("$id", entry.Id);
        Assert.Equal(2L, Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)); // Reversed
    }

    [Fact]
    public async Task AssetDepreciation_PostsIncrementOnly()
    {
        using var db = await SeededAsync();
        var repo = new AssetRepository("SQLite", db.ConnectionString);
        var service = new AssetService(repo);
        var asset = new FixedAsset
        {
            Code = "FA-1", Name = "Machine", PurchaseDate = new DateOnly(2026, 1, 1),
            Cost = 1200m, SalvageValue = 0m, UsefulLifeYears = 1,
            DepreciationMethod = DepreciationMethods.StraightLine, Status = AssetStatuses.Active
        };
        await service.SaveAsync(CompanyCode, asset, Actor);

        // 3 whole months elapsed -> accumulated 300 (1200 / 12 x 3).
        var first = await service.PostDepreciationAsync(CompanyCode, asset.Id, new DateOnly(2026, 4, 1), Actor);
        Assert.NotNull(first);
        var entry = SingleEntry(db, "AST-DEP", asset.Id.ToString("D") + "@2026-04-01");
        Assert.Equal(300m, Line(entry, "505").Debit);
        Assert.Equal(300m, Line(entry, "1190").Credit);

        // Same date again -> nothing new.
        Assert.Null(await service.PostDepreciationAsync(CompanyCode, asset.Id, new DateOnly(2026, 4, 1), Actor));
        // 9 months -> accumulated 900, so only the 600 increment posts.
        var second = await service.PostDepreciationAsync(CompanyCode, asset.Id, new DateOnly(2026, 10, 1), Actor);
        Assert.NotNull(second);
        var entry2 = SingleEntry(db, "AST-DEP", asset.Id.ToString("D") + "@2026-10-01");
        Assert.Equal(600m, Line(entry2, "505").Debit);
    }

    [Fact]
    public async Task AssetDepreciationReversal_MirrorsLatestRun_AndRepostRecreatesIncrement()
    {
        using var db = await SeededAsync();
        var repo = new AssetRepository("SQLite", db.ConnectionString);
        var service = new AssetService(repo);
        var asset = new FixedAsset
        {
            Code = "FA-REV", Name = "Machine", PurchaseDate = new DateOnly(2026, 1, 1),
            Cost = 1200m, SalvageValue = 0m, UsefulLifeYears = 1,
            DepreciationMethod = DepreciationMethods.StraightLine, Status = AssetStatuses.Active
        };
        await service.SaveAsync(CompanyCode, asset, Actor);
        await service.PostDepreciationAsync(CompanyCode, asset.Id, new DateOnly(2026, 4, 1), Actor);
        await service.PostDepreciationAsync(CompanyCode, asset.Id, new DateOnly(2026, 10, 1), Actor);
        var first = SingleEntry(db, "AST-DEP", asset.Id.ToString("D") + "@2026-04-01");
        var second = SingleEntry(db, "AST-DEP", asset.Id.ToString("D") + "@2026-10-01");

        decimal Scalar(string sql)
        {
            using var connection = new SqliteConnection(db.ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        decimal AccumulatedNet() => Scalar("""
            SELECT COALESCE(SUM(l.credit - l.debit), 0)
            FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.source_doc_type = 'AST-DEP' AND e.status IN (1, 2) AND a.account_code = '1190';
            """);
        Assert.Equal(900m, AccumulatedNet());

        // Mandatory reason + service-layer permission.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ReverseDepreciationAsync(CompanyCode, asset.Id, "  ", Actor));
        var deniedService = new AssetService(repo, _ => false);
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            deniedService.ReverseDepreciationAsync(CompanyCode, asset.Id, "Wrong life", Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);

        // Downstream guard: the April run cannot reverse while the
        // October increment stands on it.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseDepreciationAsync(
                CompanyCode, asset.Id, Guid.Parse(first.Id), "Wrong life", Actor));
        Assert.Equal(900m, AccumulatedNet());

        var reversalNo = await service.ReverseDepreciationAsync(
            CompanyCode, asset.Id, "Useful life corrected", Actor);
        Assert.False(string.IsNullOrWhiteSpace(reversalNo));

        // Exact mirror: accumulated depreciation nets back to the
        // April figure, the October entry is Reversed, and the
        // reversal entry links back to it with swapped lines.
        Assert.Equal(300m, AccumulatedNet());
        Assert.Equal(2m, Scalar(
            $"SELECT status FROM journal_entries WHERE journal_entry_id = '{second.Id}';"));
        Assert.Equal(1m, Scalar(
            $"SELECT COUNT(*) FROM journal_entries WHERE reversal_of_entry_id = '{second.Id}' AND status = 1 AND document_number = '{reversalNo}';"));
        Assert.Equal(600m, Scalar($"""
            SELECT l.debit FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.reversal_of_entry_id = '{second.Id}' AND a.account_code = '1190';
            """));
        Assert.Equal(1m, Scalar(
            $"SELECT COUNT(*) FROM journal_audit_events WHERE journal_entry_id = '{second.Id}' AND event_type = 3 AND actor = '{Actor}' AND details LIKE '%Useful life corrected%';"));

        // Already-reversed entry is refused by name.
        var already = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseDepreciationAsync(
                CompanyCode, asset.Id, Guid.Parse(second.Id), "Again", Actor));
        Assert.Contains("already been reversed", already.Message);

        // Re-posting to October re-creates exactly the 600 increment
        // (the GL-derived already-posted figure saw the reversal).
        var reposted = await service.PostDepreciationAsync(
            CompanyCode, asset.Id, new DateOnly(2026, 10, 1), Actor);
        Assert.NotNull(reposted);
        Assert.Equal(900m, AccumulatedNet());

        // LIFO all the way down, then nothing live remains.
        await service.ReverseDepreciationAsync(CompanyCode, asset.Id, "Undo October", Actor);
        await service.ReverseDepreciationAsync(CompanyCode, asset.Id, "Undo April", Actor);
        Assert.Equal(0m, AccumulatedNet());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseDepreciationAsync(CompanyCode, asset.Id, "Nothing left", Actor));
    }

    // ------------------------------------------------------------ helpers

    private sealed record EntryRow(string Id, string DocumentNumber, string SourceNo,
        List<(string Code, decimal Debit, decimal Credit)> Lines);

    private static EntryRow SingleEntry(TestDb db, string sourceType, object sourceId)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.journal_entry_id, e.document_number, e.source_doc_no
            FROM journal_entries e
            WHERE e.source_doc_type = $type AND e.source_doc_id = $source AND e.status = 1 AND e.reversal_of_entry_id IS NULL;
            """;
        cmd.Parameters.AddWithValue("$type", sourceType);
        cmd.Parameters.AddWithValue("$source", Convert.ToString(sourceId, CultureInfo.InvariantCulture));
        string id, docNo, sourceNo;
        using (var reader = cmd.ExecuteReader())
        {
            Assert.True(reader.Read(), $"No posted GL entry for {sourceType}/{sourceId}");
            id = reader.GetString(0);
            docNo = reader.GetString(1);
            sourceNo = reader.GetString(2);
            Assert.False(reader.Read(), "More than one live GL entry for the document");
        }
        var lines = new List<(string, decimal, decimal)>();
        using var linesCmd = connection.CreateCommand();
        linesCmd.CommandText = """
            SELECT a.account_code, l.debit, l.credit FROM journal_entry_lines l
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE l.journal_entry_id = $id ORDER BY l.line_number;
            """;
        linesCmd.Parameters.AddWithValue("$id", id);
        using var lr = linesCmd.ExecuteReader();
        while (lr.Read()) lines.Add((lr.GetString(0), lr.GetDecimal(1), lr.GetDecimal(2)));
        return new EntryRow(id, docNo, sourceNo, lines);
    }

    private static (string Code, decimal Debit, decimal Credit) Line(EntryRow entry, string code)
        => entry.Lines.Single(l => l.Code == code);

    private static void AssertBalanced(EntryRow entry)
        => Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));

    private static Task<InvDoc> PostInvoiceAsync(TestDb db, InvDocKind kind, decimal qty, decimal price, decimal taxRate,
        decimal paid = 0m, string taxCode = "", long? originalDocId = null,
        InvDocKind? originalDocKind = null, string? originalDocNo = null)
    {
        var doc = new InvDoc
        {
            Kind = kind,
            DocNo = InvRepo.NextDocNo(kind),
            DocDate = new DateTime(2026, 3, 10),
            PartyId = 7,
            PartyCode = "CUST-1",
            PartyName = "Customer One",
            WarehouseId = 1,
            CurrencyCode = "SAR",
            PaidAmount = paid,
            OriginalDocId = originalDocId,
            OriginalDocKind = originalDocKind,
            OriginalDocNo = originalDocNo ?? string.Empty,
            PaymentMethod = kind == InvDocKind.PosSale ? InvPaymentMethod.Cash : InvPaymentMethod.Credit,
            Lines = { new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = qty, UnitPrice = price, TaxCode = taxCode, TaxRate = taxRate, WarehouseId = 1 } }
        };
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, kind, Actor);
        return Task.FromResult(doc);
    }

    private static InvDoc PostLines(TestDb db, InvDocKind kind, InvLine[] lines,
        decimal paid = 0m, long? originalDocId = null,
        InvDocKind? originalDocKind = null, string? originalDocNo = null)
    {
        var doc = new InvDoc
        {
            Kind = kind,
            DocNo = InvRepo.NextDocNo(kind),
            DocDate = new DateTime(2026, 3, 10),
            PartyId = 7,
            PartyCode = "CUST-1",
            PartyName = "Customer One",
            WarehouseId = 1,
            CurrencyCode = "SAR",
            PaidAmount = paid,
            OriginalDocId = originalDocId,
            OriginalDocKind = originalDocKind,
            OriginalDocNo = originalDocNo ?? string.Empty,
            PaymentMethod = kind == InvDocKind.PosSale ? InvPaymentMethod.Cash : InvPaymentMethod.Credit,
            Lines = lines.ToList()
        };
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, kind, Actor);
        return doc;
    }


    // ---- Invoice payment-method allocations (migration 189) ---------

    private static void ConfigureSplitMethods(TestDb db)
    {
        AccRepo.Save(null, new AccRepo.AccRec(
            string.Empty, "506", null, "Card Commission", "Card Commission", "Postable", "Active", "Low", "Unspecified",
            false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
            renumberDescendants: false);
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO payment_methods
                (id, company_id, code, name_en, kind, gl_account_code,
                 commission_pct, commission_account_code, is_pos_enabled, pos_sort_order, created_by)
            VALUES ('test-pm-cash', 'GL1', 'CASH', 'Cash', 'Cash', '131', 0, NULL, 1, 1, 'test'),
                   ('test-pm-knet', 'GL1', 'KNET', 'K-Net', 'Card', '132', 2.5, '506', 1, 2, 'test');
            """;
        cmd.ExecuteNonQuery();
    }

    private static InvDoc SplitDoc(InvDocKind kind, params InvPayAlloc[] allocs)
        => new()
        {
            Kind = kind,
            DocNo = InvRepo.NextDocNo(kind),
            DocDate = new DateTime(2026, 3, 10),
            PartyId = 7,
            PartyCode = "CUST-1",
            PartyName = "Customer One",
            WarehouseId = 1,
            CurrencyCode = "SAR",
            PaymentAllocations = allocs.ToList(),
            Lines = { new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = 1m, UnitPrice = 100m, WarehouseId = 1 } }
        };

    [Fact]
    public async Task SalesInvoice_SplitPayment_PostsPerMethodLegsNetOfCommission()
    {
        using var db = await SeededAsync();
        ConfigureSplitMethods(db);
        // Owner example shape: 100 = 30 cash + 50 K-Net (2.5% = 1.25
        // commission, bank net 48.75) + 20 on account.
        var doc = SplitDoc(InvDocKind.SalesInvoice,
            new InvPayAlloc { MethodCode = "CASH", Amount = 30m },
            new InvPayAlloc { MethodCode = "KNET", Amount = 50m },
            new InvPayAlloc { MethodCode = "CREDIT", Amount = 20m });
        InvRepo.SaveDraft(doc);
        Assert.Equal(80m, doc.PaidAmount);
        var loaded = InvRepo.Load(doc.DocId, InvDocKind.SalesInvoice);
        Assert.Equal(3, loaded!.PaymentAllocations.Count);

        InvRepo.Post(doc.DocId, InvDocKind.SalesInvoice, Actor);
        var entry = SingleEntry(db, "SAL", doc.DocId);
        AssertBalanced(entry);
        Assert.Equal(30m, Line(entry, "131").Debit);
        Assert.Equal(48.75m, Line(entry, "132").Debit);
        Assert.Equal(1.25m, Line(entry, "506").Debit);
        Assert.Equal(20m, Line(entry, "1201").Debit);
        Assert.Equal(100m, Line(entry, "301").Credit);

        // Snapshots stamped at posting round-trip on the posted doc.
        var posted = InvRepo.Load(doc.DocId, InvDocKind.SalesInvoice);
        var knet = posted!.PaymentAllocations.Single(a => a.MethodCode == "KNET");
        Assert.Equal("132", knet.GlAccountCode);
        Assert.Equal(1.25m, knet.CommissionAmount);
        Assert.Equal("506", knet.CommissionAccountCode);

        // Reversal mirrors every method leg, commission included.
        var reversalId = InvRepo.ReversePostedInvoice(doc.DocId, InvDocKind.SalesInvoice, "split reversal", Actor);
        var reversal = SingleEntry(db, "SRT", reversalId);
        AssertBalanced(reversal);
        Assert.Equal(30m, Line(reversal, "131").Credit);
        Assert.Equal(48.75m, Line(reversal, "132").Credit);
        Assert.Equal(1.25m, Line(reversal, "506").Credit);
        Assert.Equal(20m, Line(reversal, "1201").Credit);
    }

    [Fact]
    public async Task PurchaseInvoice_SplitPayment_CreditsBankGrossPlusCommission()
    {
        using var db = await SeededAsync();
        ConfigureSplitMethods(db);
        // Service item: a paid manual stocked invoice is
        // payment-blocked by the three-way-match rule, by design.
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE items SET is_service = 1, is_stocked = 0 WHERE item_id = 42;";
            cmd.ExecuteNonQuery();
        }
        var doc = SplitDoc(InvDocKind.PurchaseInvoice,
            new InvPayAlloc { MethodCode = "KNET", Amount = 60m },
            new InvPayAlloc { MethodCode = "CREDIT", Amount = 40m });
        InvRepo.SaveDraft(doc);
        Assert.Equal(60m, doc.PaidAmount);
        InvRepo.Post(doc.DocId, InvDocKind.PurchaseInvoice, Actor);
        var entry = SingleEntry(db, "PUR", doc.DocId);
        AssertBalanced(entry);
        // Supplier receives the gross 60; the 1.50 fee is our expense,
        // so the bank is credited 61.50 and Payable keeps the credit 40.
        Assert.Equal(61.50m, Line(entry, "132").Credit);
        Assert.Equal(1.50m, Line(entry, "506").Debit);
        Assert.Equal(40m, Line(entry, "2201").Credit);

        // Reversal (purchase return) mirrors every method leg: bank
        // debited gross + commission back, commission credited,
        // Payable debited for the credit remainder — balanced.
        var reversalId = InvRepo.ReversePostedInvoice(doc.DocId, InvDocKind.PurchaseInvoice, "split reversal", Actor);
        var reversal = SingleEntry(db, "PRT", reversalId);
        AssertBalanced(reversal);
        Assert.Equal(61.50m, Line(reversal, "132").Debit);
        Assert.Equal(1.50m, Line(reversal, "506").Credit);
        Assert.Equal(40m, Line(reversal, "2201").Debit);
    }

    [Fact]
    public async Task SplitPayment_NotSettlingTotalExactly_RefusesSave()
    {
        using var db = await SeededAsync();
        ConfigureSplitMethods(db);
        var doc = SplitDoc(InvDocKind.SalesInvoice,
            new InvPayAlloc { MethodCode = "CASH", Amount = 90m });
        var ex = Assert.Throws<AppError>(() => InvRepo.SaveDraft(doc));
        Assert.Equal(ErrorCodes.InvoicePaymentAllocationInvalid, ex.Code);

        var stock = SplitDoc(InvDocKind.StockIn,
            new InvPayAlloc { MethodCode = "CASH", Amount = 100m });
        var stockEx = Assert.Throws<AppError>(() => InvRepo.SaveDraft(stock));
        Assert.Equal(ErrorCodes.InvoicePaymentAllocationInvalid, stockEx.Code);
    }

    private static void SeedMfgFixtures(TestDb db)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        void Exec(string sql)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        Exec($"INSERT INTO items (item_id, company_id, code, name, is_stocked, is_deleted) VALUES (1, '{CompanyCode}', 'RM-1', 'Raw', 1, 0);");
        Exec($"INSERT INTO items (item_id, company_id, code, name, is_stocked, is_deleted) VALUES (2, '{CompanyCode}', 'FG-1', 'Finished', 1, 0);");
        Exec($"UPDATE warehouses SET company_id = '{CompanyCode}', warehouse_code = 1, warehouse_name_ar = 'Main', warehouse_name_en = 'Main', is_deleted = 0 WHERE warehouse_id = 1;");
        Exec($"INSERT INTO item_stock_movements (company_id, warehouse_id, item_id, movement_date, movement_type, document_no, qty_in, qty_out, unit_cost, note) VALUES ('{CompanyCode}', 1, 1, '2026-03-01', 'OPN', 'OPEN-RM-1', 100, 0, 2, 'Opening stock fixture');");
        Exec($"INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, average_cost, last_cost, stock_value) VALUES ('{CompanyCode}', 1, 1, 100, 2, 2, 200);");
    }

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public required Guid CompanyId { get; init; }
        public string ConnectionString => $"Data Source={DbPath};";
        public void Dispose()
        {
            AppState.ClearCompany();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "gl-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "gl.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";

        var migration = await TstMig.ApplyAllAsync("SQLite", dbPath);
        Assert.True(migration.Success, migration.Message);
        using (var schemaProbe = new SqliteConnection(connectionString))
        {
            schemaProbe.Open();
            using var columnsCommand = schemaProbe.CreateCommand();
            columnsCommand.CommandText = "PRAGMA table_info('party_ledger');";
            using var columnsReader = columnsCommand.ExecuteReader();
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (columnsReader.Read())
                columns.Add(columnsReader.GetString(1));
            Assert.Contains("debit", columns);
            Assert.Contains("credit", columns);
        }
        PointAppAt(dbPath);
        AppState.SetCompany(CompanyCode, "GL Test Co", "GL Test Co");

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ($id, $code, 'GL Test Co', 'GL Test Co', 'KWD');";
            cmd.Parameters.AddWithValue("$id", companyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", CompanyCode);
            cmd.ExecuteNonQuery();
        }

        var structure = new AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);
        if (DateTime.Today.Year != 2026)
            await structure.CreateFiscalYearAsync(companyId, DateTime.Today.Year, Actor);

        foreach (var (code, name) in new[]
        {
            ("131", "Cash"), ("132", "Bank"), ("1201", "Receivable"), ("1203", "Inventory"),
            ("1205", "Input VAT"), ("2201", "Payable"), ("2205", "Output VAT"), ("301", "Sales"), ("302", "Sales Returns"), ("401", "COGS"),
            ("402", "Purchases"), ("403", "Purchase Returns"), ("505", "Depreciation Expense"),
            ("1190", "Accumulated Depreciation"), ("1102", "Buildings")
        })
        {
            AccRepo.Save(null, new AccRepo.AccRec(
                string.Empty, code, null, name, name, "Postable", "Active", "Low", "Unspecified",
                false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
                renumberDescendants: false);
        }

        // Item + warehouse + opening balance (avg cost 40) for invoices.
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            void Exec(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            Exec($"INSERT INTO items (item_id, company_id, code, name, is_stocked, avg_cost, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item', 1, 40, 0);");
            Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_deleted) VALUES (1, '{CompanyCode}', 1, 'Main', 'Main', 0);");
            Exec($"INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, average_cost, last_cost) VALUES ('{CompanyCode}', 1, 42, 1000, 40, 40);");
        }

        return new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
    }

    private static void PointAppAt(string sqlitePath)
    {
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = sqlitePath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
    }
}
