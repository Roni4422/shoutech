using System;
using System.Collections.Generic;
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
/// POS invoice search/edit authority (migration 188): an ordinary
/// cashier searches/views own POS bills, sells and processes
/// customer returns, but editing a searched POS invoice and
/// correcting a posted one are manager actions
/// (POS.INVOICE.CORRECT) enforced in the service layer
/// (InvRepo.SaveDraft / PosPosting.CreatePosReturn), with a
/// mandatory reason and audit rows. A posted bill is never silently
/// edited or generically reversed: correction is a linked
/// return/exchange that keeps tenders/session settlement consistent.
/// </summary>
public class PosInvoicePermissionTests
{
    private const string Actor = "pos-perm-test";
    private const string CompanyCode = "POSP";
    private static readonly Func<InvDoc, IReadOnlyDictionary<int, LineBatchSerialCapture>?> NoCapture =
        _ => new Dictionary<int, LineBatchSerialCapture>();

    // Ordinary cashier: sells, returns, views reports and even holds
    // the legacy DOC.POS.UPDATE grant — none of that may edit or
    // correct a searched POS invoice.
    private static bool Ordinary(string key) => key is
        PermCat.Pos.InvoiceCreate or PermCat.Pos.InvoiceRefund
        or PermCat.Pos.ReportsView or PermCat.Documents.PosUpdate
        or PermCat.Documents.PosView;
    private static bool Manager(string key) =>
        Ordinary(key) || key == PermCat.Pos.InvoiceCorrect;

    [Fact]
    public async Task DraftEdit_OrdinaryDeniedAndAudited_ManagerAllowedAndAudited()
    {
        using var db = await SeededAsync();
        var doc = BuildSale(qty: 1m, price: 100m);
        InvRepo.SaveDraft(doc); // creation is the cashier's work
        Assert.True(doc.DocId > 0);

        var edit = InvRepo.Load(doc.DocId, InvDocKind.PosSale)!;
        edit.Lines[0].UnitPrice = 80m;
        var denied = Assert.Throws<AppError>(() =>
            InvRepo.SaveDraft(edit, Ordinary, "cashier1"));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        Assert.Equal(100m, InvRepo.Load(doc.DocId, InvDocKind.PosSale)!.GrandTotal);
        Assert.Equal(1m, ScalarDecimal(db,
            $"SELECT COUNT(*) FROM sau_document_events WHERE doc_kind='POS' AND doc_id={doc.DocId} AND event_type='AccessDenied' AND actor='cashier1'"));

        InvRepo.SaveDraft(edit, Manager, "manager1");
        Assert.Equal(80m, InvRepo.Load(doc.DocId, InvDocKind.PosSale)!.GrandTotal);
        var audit = ScalarString(db,
            $"SELECT details FROM sau_document_events WHERE doc_kind='POS' AND doc_id={doc.DocId} AND event_type='Modified' AND actor='manager1'");
        Assert.Contains("100.00 -> 80.00", audit!);
    }

    [Fact]
    public async Task PostedBill_SilentEditAndGenericReversalImpossibleForEveryone()
    {
        using var db = await SeededAsync();
        var posted = await PostSaleAsync(db, qty: 1m, price: 100m);

        // Even a manager cannot overwrite a posted bill, whatever
        // status the in-memory document claims.
        var edit = InvRepo.Load(posted.DocId, InvDocKind.PosSale)!;
        edit.Status = InvDocStatus.Draft;
        edit.Lines[0].UnitPrice = 1m;
        Assert.Throws<InvalidOperationException>(() =>
            InvRepo.SaveDraft(edit, Manager, "manager1"));
        Assert.Equal(100m, InvRepo.Load(posted.DocId, InvDocKind.PosSale)!.GrandTotal);

        // Generic reversal would orphan the session tenders; the
        // correction route is the POS return/exchange flow.
        Assert.Throws<InvalidOperationException>(() =>
            InvRepo.ReversePostedInvoice(posted.DocId, InvDocKind.PosSale,
                "wrong price", "manager1", Manager));
        Assert.Equal("Posted", ScalarString(db,
            $"SELECT status FROM sales_documents WHERE doc_id={posted.DocId}"));
    }

    [Fact]
    public async Task PostedCorrection_OrdinaryDenied_ManagerNeedsReasonThenAudited()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);
        var doc = BuildSale(qty: 2m, price: 50m);
        var posted = PosPosting.CompleteSale(doc, session.Id,
            new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } },
            Actor, NoCapture);
        var original = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        Assert.NotNull(original);
        var qty = new Dictionary<int, decimal> { [1] = 2m };

        var denied = Assert.Throws<AppError>(() => PosPosting.CreatePosReturn(
            original!, qty, 100m, 0m, session.Id, "wrong bill", "cashier1",
            NoCapture, 0m, null, Ordinary, managerCorrection: true));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);

        var noReason = Assert.Throws<AppError>(() => PosPosting.CreatePosReturn(
            original!, qty, 100m, 0m, session.Id, "  ", "manager1",
            NoCapture, 0m, null, Manager, managerCorrection: true));
        Assert.Equal(ErrorCodes.PosReturnOriginalInvalid, noReason.Code);

        var corrected = PosPosting.CreatePosReturn(
            original!, qty, 100m, 0m, session.Id, "wrong bill, re-rung", "manager1",
            NoCapture, 0m, null, Manager, managerCorrection: true);
        Assert.Equal(InvDocStatus.Posted, corrected.Status);
        Assert.Equal(InvDocKind.SalesReturn, corrected.Kind);
        // Original bill untouched; correction is the linked document.
        var after = InvRepo.Load(posted.DocId, InvDocKind.PosSale)!;
        Assert.Equal(InvDocStatus.Posted, after.Status);
        Assert.Equal(100m, after.GrandTotal);
        var audit = ScalarString(db,
            $"SELECT details FROM sau_document_events WHERE doc_kind='POS' AND doc_id={posted.DocId} AND event_type='Reversed' AND actor='manager1'");
        Assert.Contains("Manager correction", audit!);
        Assert.Contains("wrong bill, re-rung", audit!);
        Assert.Equal(1m, ScalarDecimal(db,
            $"SELECT COUNT(*) FROM sau_document_events WHERE doc_kind='POS' AND doc_id={posted.DocId} AND event_type='AccessDenied' AND actor='cashier1'"));
    }

    [Fact]
    public async Task CustomerReturn_RefundHolderAllowed_WithoutRefundDenied()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);
        var posted = PosPosting.CompleteSale(BuildSale(qty: 1m, price: 100m), session.Id,
            new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } },
            Actor, NoCapture);
        var original = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        var qty = new Dictionary<int, decimal> { [1] = 1m };

        var denied = Assert.Throws<AppError>(() => PosPosting.CreatePosReturn(
            original!, qty, 100m, 0m, session.Id, "customer return", "cashier2",
            NoCapture, 0m, null, _ => false));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);

        var returned = PosPosting.CreatePosReturn(
            original!, qty, 100m, 0m, session.Id, "customer return", "cashier1",
            NoCapture, 0m, null, Ordinary);
        Assert.Equal(InvDocStatus.Posted, returned.Status);
    }

    [Fact]
    public async Task RecycleBin_PosBillExcludedFromEveryBinPath()
    {
        using var db = await SeededAsync();
        var posted = await PostSaleAsync(db, qty: 1m, price: 100m);
        foreach (var act in new Action[]
        {
            () => DocBinSvc.SoftDeleteDocument(posted.DocId, InvDocKind.PosSale, Actor),
            () => DocBinSvc.RestoreDocument(posted.DocId, InvDocKind.PosSale, Actor),
            () => DocBinSvc.PurgeDocument(posted.DocId, InvDocKind.PosSale, Actor)
        })
        {
            var error = Assert.Throws<AppError>(act);
            Assert.Equal(ErrorCodes.BinKindExcluded, error.Code);
        }
        Assert.Equal("Posted", ScalarString(db,
            $"SELECT status FROM sales_documents WHERE doc_id={posted.DocId} AND COALESCE(is_deleted,0)=0"));
    }

    [Fact]
    public async Task SearchScope_OrdinarySeesOwnBillsOnly_ManagerSeesAll()
    {
        using var db = await SeededAsync();
        var mine = await PostSaleAsync(db, qty: 1m, price: 100m);
        var theirs = await PostSaleAsync(db, qty: 1m, price: 50m);
        Exec(db, $"UPDATE sales_documents SET created_by='cashier1' WHERE doc_id={mine.DocId}");
        Exec(db, $"UPDATE sales_documents SET created_by='cashier2' WHERE doc_id={theirs.DocId}");

        var service = new DocSearchService("SQLite", db.ConnectionString);
        var kinds = new HashSet<string> { DocSearchService.Kinds.PosSale };
        var own = await service.SearchAsync(new DocSearchService.Request(
            db.CompanyId, kinds, PosOwnerScope: "cashier1"));
        Assert.Equal(new[] { mine.DocNo }, own.Rows.Select(r => r.DocNo).ToArray());
        var all = await service.SearchAsync(new DocSearchService.Request(
            db.CompanyId, kinds, PosOwnerScope: null));
        Assert.Equal(2, all.Rows.Count);
    }

    [Fact]
    public async Task Migration188_SeedsManagerPermissionAndTrimsCashierTemplate()
    {
        using var db = await SeededAsync();
        Assert.Equal(1m, ScalarDecimal(db,
            "SELECT is_sensitive FROM permissions WHERE permission_code='POS.INVOICE.CORRECT'"));
        // No system template grants the manager right; roles are
        // created at company setup and ROLE_ADMINISTRATOR receives
        // every active permission through the loader, while a
        // manager role is granted CORRECT explicitly.
        Assert.Equal(0m, ScalarDecimal(db, """
            SELECT COUNT(*) FROM permission_template_grants g
            JOIN permissions p ON p.permission_id=g.permission_id
            WHERE p.permission_code='POS.INVOICE.CORRECT'
            """));
        Assert.Equal(0m, ScalarDecimal(db, """
            SELECT COUNT(*) FROM permission_template_grants g
            JOIN permission_templates t ON t.template_id=g.template_id
                 AND t.company_id IS NULL AND t.template_code='SYS_CASHIER'
            JOIN permissions p ON p.permission_id=g.permission_id
            WHERE p.permission_code IN ('POS.INVOICE.CORRECT','POS.INVOICE.DELETE',
                  'DOC.POS.UPDATE','DOC.POS.DELETE','DOC.POS.ACCOUNT','DOC.POS.FIELDS')
            """));
        // The cashier template still sells and returns.
        Assert.True(ScalarDecimal(db, """
            SELECT COUNT(*) FROM permission_template_grants g
            JOIN permission_templates t ON t.template_id=g.template_id
                 AND t.company_id IS NULL AND t.template_code='SYS_CASHIER'
            JOIN permissions p ON p.permission_id=g.permission_id
            WHERE p.permission_code IN ('POS.INVOICE.CREATE','POS.INVOICE.REFUND')
            """) >= 1m);
    }

    // ------------------------------------------------------------------

    private static async Task<InvDoc> PostSaleAsync(TestDb db, decimal qty, decimal price)
    {
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var sessions = await service.GetSessionsAsync(CompanyCode);
        var session = sessions.FirstOrDefault(s => s.Status == PosSessionStatuses.Open)
            ?? await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);
        var total = qty * price;
        return PosPosting.CompleteSale(BuildSale(qty, price), session.Id,
            new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = total, TenderedAmount = total } },
            Actor, NoCapture);
    }

    private static InvDoc BuildSale(decimal qty, decimal price) => new()
    {
        Kind = InvDocKind.PosSale,
        DocNo = InvRepo.NextDocNo(InvDocKind.PosSale),
        DocDate = DateTime.Today,
        WarehouseId = 1,
        CurrencyCode = "SAR",
        Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item", Unit = "pcs", Qty = qty, UnitPrice = price, TaxRate = 0m, WarehouseId = 1 } }
    };

    private static void Exec(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static decimal ScalarDecimal(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static string? ScalarString(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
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
        var root = Path.Combine(Path.GetTempPath(), "pos-perm-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "pos.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";
        var migration = await TstMig.ApplyAllAsync("SQLite", dbPath);
        Assert.True(migration.Success, migration.Message);
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = dbPath
        };
        AppState.SetCompany(CompanyCode, "POS Perm Co", "POS Perm Co");
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ($id, $code, 'POS Perm Co', 'POS Perm Co', 'SAR');";
            cmd.Parameters.AddWithValue("$id", companyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", CompanyCode);
            cmd.ExecuteNonQuery();
        }
        var structure = new AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, DateTime.Today.Year, Actor);
        foreach (var (code, name) in new[]
        {
            ("131", "Cash"), ("132", "Bank"), ("1201", "Receivable"), ("1203", "Inventory"),
            ("1205", "Input VAT"), ("2201", "Payable"), ("2205", "Output VAT"), ("301", "Sales"),
            ("302", "Sales Returns"), ("401", "COGS"), ("402", "Purchases"),
            ("403", "Purchase Returns"), ("306", "Other Income"), ("518", "Miscellaneous Expenses"),
            ("1217", "POS Drawer Clearing")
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
            ExecSql($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, avg_cost, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item', 1, 40, 0);");
            ExecSql($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_deleted) VALUES (1, '{CompanyCode}', 1, 'Main', 'Main', 0);");
            ExecSql($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, average_cost, last_cost) VALUES ('{CompanyCode}', 1, 42, 1000, 40, 40);");
        }
        return new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
    }
}
