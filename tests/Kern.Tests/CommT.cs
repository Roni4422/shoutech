using System;
using System.Globalization;
using System.IO;
using System.Linq;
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
/// Sales-commission durability (audit fix): generation is ATOMIC with
/// posting on every path — native invoice/return (InvRepo.Post, the
/// seam InvoiceWin, the sales-return window and POS returns share),
/// chain/recurring auto-post (PostSalesAsync) and order conversion —
/// instead of the old fail-soft post-commit hooks that lost entries
/// on failure and never fired for returns outside InvoiceWin,
/// recurring invoices, or the recycle bin. Returns claw back
/// Sales/Profit AND Collection entries proportionally; binning a
/// posted invoice/return mirrors its commission effects (SBIN) and
/// restoring reinstates them (SBINR), cycle after cycle.
/// </summary>
public sealed class CommAtomicTests
{
    private const string Actor = "comm-atomic-test";
    private const string CompanyCode = "CMT1";

    [Fact]
    public async Task NativeInvoiceAndReturn_CommissionEarnedAndClawedBackAtomically()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "CUST-COMM");
        await SeedRepAndPoliciesAsync(db);

        var invoice = BuildDoc(InvDocKind.SalesInvoice, party, qty: 10m, price: 25m);
        InvRepo.SaveDraft(invoice);
        InvRepo.Post(invoice.DocId, invoice.Kind, Actor);

        // Earned inside the posting transaction: no hook fired.
        var service = Service(db);
        var earned = Assert.Single(await service.GetEntriesAsync(CompanyCode, "REP-1"));
        Assert.Equal(CommSourceKinds.SalesInvoice, earned.SourceDocKind);
        Assert.Equal(250m, earned.BasisAmount);
        Assert.Equal(25m, earned.CommissionAmount);

        // Collection basis on the full amount: 5% of 250 = 12.50.
        Exec(db, $"""
            INSERT INTO payment_allocations
                (allocation_id, company_id, document_company_id, party_kind, party_id, payment_ledger_id,
                 doc_table, doc_id, doc_no, amount, allocated_by, allocated_at)
            VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', '{db.CompanyId:D}', 'C', {party.LedgerId}, 1,
                    'SALES', {invoice.DocId}, '{invoice.DocNo}', 250, '{Actor}', '2026-03-11');
            """);
        Assert.Equal(1, await service.GenerateCollectionForPeriodAsync(
            CompanyCode, "2026-03-01", "2026-03-31", Actor));

        // Half returned through the native return path: both the
        // Sales entry (-12.50) and the Collection entry (-6.25) claw
        // back proportionally in the return's posting transaction.
        var ret = BuildReturn(invoice, party, qty: 5m);
        InvRepo.SaveDraft(ret);
        InvRepo.Post(ret.DocId, InvDocKind.SalesReturn, Actor);

        var entries = await service.GetEntriesAsync(CompanyCode, "REP-1");
        Assert.Equal(4, entries.Count);
        var adjustments = entries.Where(e => e.SourceDocKind == CommSourceKinds.SalesReturn).ToList();
        Assert.Equal(2, adjustments.Count);
        Assert.Equal(-12.5m, adjustments.Single(e => e.Basis == CommBases.Sales).CommissionAmount);
        Assert.Equal(-6.25m, adjustments.Single(e => e.Basis == CommBases.Collection).CommissionAmount);
        Assert.Equal(18.75m, entries.Sum(e => e.CommissionAmount));

        // Manual regeneration afterwards is a no-op (idempotent).
        Assert.Equal(0, await service.GenerateForInvoiceAsync(CompanyCode, invoice.DocId, Actor));
        Assert.Equal(0, await service.GenerateForReturnAsync(CompanyCode, ret.DocId, Actor));
    }

    [Fact]
    public async Task CommissionFailure_RollsBackTheWholePosting()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "CUST-COMM-FAIL");
        await SeedRepAndPoliciesAsync(db);

        var invoice = BuildDoc(InvDocKind.SalesInvoice, party, qty: 10m, price: 25m);
        InvRepo.SaveDraft(invoice);

        // Force generation to fail inside the posting transaction.
        Exec(db, """
            CREATE TRIGGER trg_comm_fail BEFORE INSERT ON sco_commission_entries
            BEGIN SELECT RAISE(ABORT, 'commission boom'); END;
            """);
        Assert.ThrowsAny<Exception>(() => InvRepo.Post(invoice.DocId, invoice.Kind, Actor));

        // Nothing posted: no status flip, no GL, no party ledger, no
        // stock issue — the commission is not silently lost either.
        Assert.Equal("Draft", ScalarText(db,
            $"SELECT status FROM sales_documents WHERE doc_id = {invoice.DocId}"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id = '{invoice.DocId}'"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {invoice.DocId}"));
        Assert.Equal(1000m, Scalar(db,
            $"SELECT available_qty FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = 1 AND item_id = 42"));

        // Cause fixed: the same draft posts and earns.
        Exec(db, "DROP TRIGGER trg_comm_fail;");
        InvRepo.Post(invoice.DocId, invoice.Kind, Actor);
        var earned = Assert.Single(await Service(db).GetEntriesAsync(CompanyCode, "REP-1"));
        Assert.Equal(25m, earned.CommissionAmount);
    }

    [Fact]
    public async Task RecycleBin_CommissionMirrorsNeutralizeAndReinstateEveryCycle()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "CUST-COMM-BIN");
        await SeedRepAndPoliciesAsync(db);

        var invoice = BuildDoc(InvDocKind.SalesInvoice, party, qty: 10m, price: 25m);
        InvRepo.SaveDraft(invoice);
        InvRepo.Post(invoice.DocId, invoice.Kind, Actor);
        var service = Service(db);
        Assert.Equal(25m, (await service.GetEntriesAsync(CompanyCode, "REP-1")).Sum(e => e.CommissionAmount));

        for (var cycle = 0; cycle < 2; cycle++)
        {
            DocBinSvc.SoftDeleteDocument(invoice.DocId, InvDocKind.SalesInvoice, Actor);
            var binned = await service.GetEntriesAsync(CompanyCode, "REP-1");
            Assert.Equal(0m, binned.Sum(e => e.CommissionAmount));
            Assert.Equal(cycle + 1, binned.Count(e => e.SourceDocKind == CommSourceKinds.SalesBin));

            DocBinSvc.RestoreDocument(invoice.DocId, InvDocKind.SalesInvoice, Actor);
            var restored = await service.GetEntriesAsync(CompanyCode, "REP-1");
            Assert.Equal(25m, restored.Sum(e => e.CommissionAmount));
            Assert.Equal(cycle + 1, restored.Count(e => e.SourceDocKind == CommSourceKinds.SalesBinRestore));
        }
    }

    [Fact]
    public async Task ChainInvoiceAndDeliveryDraftsOutsideFiscalCoverage_AreRejected()
    {
        using var db = await SeededAsync();
        var documents = new CommercialDocumentRepository("SQLite", db.ConnectionString);
        var party = await SavePartyAsync(db, "CUST-PERIOD");

        foreach (var kind in new[] { CommercialDocKinds.DeliveryNote, CommercialDocKinds.SalesInvoice })
        {
            var draft = new CommercialDocumentDraft(
                db.CompanyId, kind, $"{kind}-OUTSIDE",
                new DateOnly(2025, 5, 1), party.LedgerId, party.NameEn, 1,
                "SAR", 1m, "Outside configured fiscal coverage",
                new[] { new CommercialLineDraft(42, "MAT-42", "Item", "PCS", 1m, 10m, WarehouseId: 1) },
                PartyCode: party.Code);

            var error = await Assert.ThrowsAsync<AppError>(
                () => documents.CreateSalesDraftAsync(draft, Actor));
            Assert.Equal(ErrorCodes.PeriodClosedPosting, error.Code);
        }

        Assert.Equal(0m, Scalar(db,
            "SELECT COUNT(*) FROM sales_documents WHERE doc_no IN ('DLV-OUTSIDE', 'SAL-OUTSIDE');"));
    }

    [Fact]
    public async Task DeliveryPostingAfterFiscalPeriodCloses_IsBlockedWithoutStockMovement()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "CUST-DLV-PERIOD");
        var documents = new CommercialDocumentRepository("SQLite", db.ConnectionString);
        var draft = new CommercialDocumentDraft(
            db.CompanyId, CommercialDocKinds.DeliveryNote, "DLV-CLOSED",
            new DateOnly(2026, 3, 10), party.LedgerId, party.NameEn, 1,
            "SAR", 1m, "Delivery draft before close",
            new[] { new CommercialLineDraft(42, "MAT-42", "Item", "PCS", 1m, 10m, WarehouseId: 1) },
            PartyCode: party.Code);
        var docId = await documents.CreateSalesDraftAsync(draft, Actor);

        Exec(db, """
            UPDATE fiscal_periods
            SET status = 'CLOSED'
            WHERE fiscal_year_id IN (
                SELECT fiscal_year_id FROM fiscal_years WHERE company_id = $company
            );
            """.Replace("$company", $"'{db.CompanyId:D}'"));

        var error = await Assert.ThrowsAsync<AppError>(() => documents.PostSalesAsync(docId, Actor));
        Assert.Equal(ErrorCodes.PeriodClosedPosting, error.Code);
        Assert.Equal("Draft", ScalarText(db,
            $"SELECT status FROM sales_documents WHERE doc_id = {docId}"));
        Assert.Equal(1000m, Scalar(db,
            $"SELECT available_qty FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = 1 AND item_id = 42"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = 'DLV-CLOSED'"));
    }

    [Fact]
    public async Task ChainDeliveryReversal_UsesCurrentOpenPeriodForStockMovement()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "CUST-DLV-REV-DATE");
        var documents = new CommercialDocumentRepository("SQLite", db.ConnectionString);
        var draft = new CommercialDocumentDraft(
            db.CompanyId, CommercialDocKinds.DeliveryNote, "DLV-REV-DATE",
            new DateOnly(2026, 3, 10), party.LedgerId, party.NameEn, 1,
            "SAR", 1m, "Delivery before fiscal close",
            new[] { new CommercialLineDraft(42, "MAT-42", "Item", "PCS", 1m, 10m, WarehouseId: 1) },
            PartyCode: party.Code);
        var docId = await documents.CreateSalesDraftAsync(draft, Actor);
        await documents.PostSalesAsync(docId, Actor);

        await documents.ReverseChainDocumentAsync(
            db.CompanyId, docId, "Reverse in current period", Actor);

        var expectedDate = DateOnly.FromDateTime(AppClock.Today)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Equal(expectedDate, ScalarText(db,
            "SELECT movement_date FROM item_stock_movements WHERE company_id = 'CMT1' AND document_no = 'DLV-REV-DATE-REV' AND qty_in > 0;"));
        Assert.Equal(1000m, Scalar(db,
            "SELECT available_qty FROM item_stock_balances WHERE company_id = 'CMT1' AND warehouse_id = 1 AND item_id = 42;"));
    }

    [Fact]
    public async Task RecurringAutoPost_InvoiceEarnsCommission()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "CUST-COMM-RECUR");
        await SeedRepAndPoliciesAsync(db);

        var documents = new CommercialDocumentRepository("SQLite", db.ConnectionString);
        var templateId = await documents.CreateSalesDraftAsync(new CommercialDocumentDraft(
            db.CompanyId, CommercialDocKinds.SalesInvoice, "SAL-COMM-TPL",
            new DateOnly(2026, 3, 10), party.LedgerId, party.NameEn, 1, "SAR", 1m, null,
            new[] { new CommercialLineDraft(42, "MAT-42", "Item", "PCS", 10m, 25m, WarehouseId: 1, SourceLineNo: 1) },
            PartyCode: party.Code, SalesRepName: "REP-1"), Actor);

        var recurring = new RecurService(
            new RecurRepository("SQLite", db.ConnectionString),
            documents,
            new OrderDocumentRepository("SQLite", db.ConnectionString));
        await recurring.CreateScheduleAsync(CompanyCode, templateId,
            RecurIntervalTypes.Monthly, 1, new DateOnly(2026, 3, 10), null, null,
            autoPost: true, Actor);

        var sweep = await recurring.GenerateDueAsync(new DateOnly(2026, 3, 10), Actor);
        Assert.Equal(1, sweep.DocumentsCreated);
        Assert.Equal(1, sweep.DocumentsPosted);
        Assert.Equal(0, sweep.Failures);

        var earned = Assert.Single(await Service(db).GetEntriesAsync(CompanyCode, "REP-1"));
        Assert.Equal(CommSourceKinds.SalesInvoice, earned.SourceDocKind);
        Assert.NotEqual(templateId, earned.SourceDocId);
        Assert.Equal(250m, earned.BasisAmount);
        Assert.Equal(25m, earned.CommissionAmount);
    }

    [Fact]
    public async Task NativeReversal_ClawsCommissionBackToZero()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "CUST-COMM-REV");
        await SeedRepAndPoliciesAsync(db);

        var invoice = BuildDoc(InvDocKind.SalesInvoice, party, qty: 10m, price: 25m);
        InvRepo.SaveDraft(invoice);
        InvRepo.Post(invoice.DocId, invoice.Kind, Actor);

        // The generated full-return reversal document claws the whole
        // commission back inside its own posting transaction.
        InvRepo.ReversePostedInvoice(invoice.DocId, InvDocKind.SalesInvoice, "cancelled", Actor);
        var entries = await Service(db).GetEntriesAsync(CompanyCode, "REP-1");
        Assert.Equal(0m, entries.Sum(e => e.CommissionAmount));
        Assert.Contains(entries, e => e.SourceDocKind == CommSourceKinds.SalesReturn
                                      && e.CommissionAmount == -25m);
    }

    // ------------------------------------------------------------------
    // Fixture (InvPcT pattern)
    // ------------------------------------------------------------------
    private static CommService Service(TestDb db)
        => new(new CommRepository("SQLite", db.ConnectionString),
               new JournalRepository("SQLite", db.ConnectionString));

    private static async Task SeedRepAndPoliciesAsync(TestDb db)
    {
        Exec(db, $"INSERT INTO sales_reps (id, company_id, code, name_en) VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'REP-1', 'Rania');");
        var service = Service(db);
        await service.SavePolicyAsync(CompanyCode, new CommPolicy
        {
            Name = "Rep 10%", Basis = CommBases.Sales, RatePct = 10m,
            RepScope = CommRepScopes.SpecificRep, RepCode = "REP-1"
        }, Actor);
        await service.SavePolicyAsync(CompanyCode, new CommPolicy
        {
            Name = "Collections 5%", Basis = CommBases.Collection, RatePct = 5m,
            RepScope = CommRepScopes.SpecificRep, RepCode = "REP-1"
        }, Actor);
    }

    private static InvDoc BuildDoc(InvDocKind kind, Party party, decimal qty, decimal price)
        => new()
        {
            Kind = kind,
            DocNo = InvRepo.NextDocNo(kind),
            DocDate = new DateTime(2026, 3, 10),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            WarehouseId = 1,
            CurrencyCode = "SAR",
            PaymentMethod = InvPaymentMethod.Credit,
            SalesRepName = "REP-1",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1, ItemId = 42, ItemCode = "MAT-42",
                    Qty = qty, UnitPrice = price, WarehouseId = 1
                }
            }
        };

    private static InvDoc BuildReturn(InvDoc original, Party party, decimal qty)
        => new()
        {
            Kind = InvDocKind.SalesReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
            DocDate = new DateTime(2026, 3, 12),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            WarehouseId = 1,
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            PaymentMethod = InvPaymentMethod.Credit,
            SalesRepName = "REP-1",
            OriginalDocId = original.DocId,
            OriginalDocKind = InvDocKind.SalesInvoice,
            OriginalDocNo = original.DocNo,
            Notes = "Customer return",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1, ItemId = 42, ItemCode = "MAT-42",
                    Qty = qty, UnitPrice = original.Lines[0].UnitPrice, WarehouseId = 1
                }
            }
        };

    private static async Task<Party> SavePartyAsync(TestDb db, string code)
    {
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        var party = new Party { Kind = "C", Code = code, NameEn = "Commission Customer", CreditLimit = 100000m };
        await repo.SavePartyAsync(CompanyCode, party, Actor);
        Assert.True(party.LedgerId > 0);
        return party;
    }

    private static void Exec(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static decimal Scalar(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static string ScalarText(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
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
        var root = Path.Combine(Path.GetTempPath(), "comm-atomic-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "comm.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";

        var migration = await TstMig.ApplyAllAsync("SQLite", dbPath);
        Assert.True(migration.Success, migration.Message);
        PointAppAt(dbPath);
        AppState.SetCompany(CompanyCode, "Commission Test Co", "Commission Test Co");

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            void ExecSql(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            ExecSql($"""
                INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code)
                VALUES ('{companyId:D}', '{CompanyCode}', 'Commission Test Co', 'Commission Test Co', 'SAR');
                INSERT INTO company_tax_settings(company_code, country_code, tax_enabled, tax_scheme)
                VALUES ('{CompanyCode}', 'SA', 1, 'VAT');
                INSERT INTO company_tax_rules
                    (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                     rate, calculation_mode, is_recoverable, output_account_code, input_account_code,
                     effective_from, is_default, is_active)
                VALUES ('{CompanyCode}', 'SA', '{CompanyCode}-VAT15', 'Standard VAT', 'VAT', 'Standard',
                        15, 'Exclusive', 1, '2205', '1205', '2026-01-01', 1, 1);
                """);
        }

        var structure = new AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);
        if (DateTime.Today.Year != 2026)
            await structure.CreateFiscalYearAsync(companyId, DateTime.Today.Year, Actor);

        foreach (var (code, name) in new[]
        {
            ("131", "Cash"), ("132", "Bank"), ("1201", "Receivable"), ("1203", "Inventory"),
            ("1205", "Input VAT"), ("2201", "Payable"), ("2205", "Output VAT"), ("301", "Sales"),
            ("302", "Sales Returns"), ("401", "COGS"), ("402", "Purchases"), ("403", "Purchase Returns")
        })
        {
            AccRepo.Save(null, new AccRepo.AccRec(
                string.Empty, code, null, name, name, "Postable", "Active", "Low", "Unspecified",
                false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
                renumberDescendants: false);
        }

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            void ExecSql(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            ExecSql($"INSERT INTO items (item_id, company_id, code, name, is_stocked, avg_cost, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item', 1, 40, 0);");
            ExecSql($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_deleted) VALUES (1, '{CompanyCode}', 1, 'Main', 'Main', 0);");
            ExecSql($"INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, average_cost, last_cost, stock_value) VALUES ('{CompanyCode}', 1, 42, 1000, 40, 40, 40000);");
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
