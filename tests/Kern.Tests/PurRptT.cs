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
using ShouTech.App.Services;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// P1 purchase report catalog + GRNI closing, against a real migrated
/// SQLite database:
///  * by-supplier / by-material / by-period / by-warehouse / by-group
///    all reconcile to the same net (posted PUR minus posted PRT,
///    base currency), across BOTH purchase company-key spellings
///    (manual code key + chain Guid key); drafts and other companies
///    never count;
///  * the shared PurFlt (supplier / currency) actually restricts;
///  * purchase returns list carries the original invoice number;
///  * sales-by-material (the sales gap) nets SRT on the same basis;
///  * GRNI closing: save freezes the tie-out as Draft, re-save
///    refreshes the draft, approve locks it, saving over an approved
///    boundary and re-approving both fail, list/RptRun expose it.
/// Execution requires Windows (net8.0-windows testhost), like the rest
/// of Kern.Tests; compilation is verified headlessly.
/// </summary>
public sealed class PurchaseReportCatalogTests
{
    private const string CompanyCode = "P1-PUR";
    private static readonly DateTime From = new(2026, 1, 1);
    private static readonly DateTime To = new(2026, 3, 31);

    [Fact]
    public async Task PurchaseCatalog_AllViewsReconcileToSameNet()
    {
        using var db = await SeededAsync();

        var bySupplier = await RptQuery.PurchasesBySupplierAsync(From, To, CancellationToken.None);
        var byMaterial = await RptQuery.PurchasesByMaterialAsync(From, To, CancellationToken.None);
        var byPeriod = await RptQuery.PurchasesByPeriodAsync(From, To, "Month", CancellationToken.None);
        var byWarehouse = await RptQuery.PurchasesByWarehouseAsync(From, To, CancellationToken.None);
        var byGroup = await RptQuery.PurchasesByGroupAsync(From, To, CancellationToken.None);

        // Posted: PUR-1 1150 (code key) + PUR-2 2300 (Guid key, rate 2
        // on 1150 face) - PRT-1 230 = 3220 base. Draft PUR-D and the
        // other company's PUR-X are excluded everywhere.
        Assert.Equal(3220m, bySupplier.Sum(r => Dec(r.GetValueOrDefault("Total"))));
        Assert.Equal(3220m, byMaterial.Sum(r => Dec(r.GetValueOrDefault("Total"))));
        Assert.Equal(3220m, byPeriod.Sum(r => Dec(r.GetValueOrDefault("Net"))));
        Assert.Equal(3220m, byWarehouse.Sum(r => Dec(r.GetValueOrDefault("Total"))));
        Assert.Equal(3220m, byGroup.Sum(r => Dec(r.GetValueOrDefault("Total"))));

        var supplier = Assert.Single(bySupplier);
        Assert.Equal("SUP-1", Str(supplier.GetValueOrDefault("PartyCode")));
        Assert.Equal(2L, Convert.ToInt64(supplier.GetValueOrDefault("DocCount"), CultureInfo.InvariantCulture));
        Assert.Equal(1m, Dec(supplier.GetValueOrDefault("SharePct")));
        // Paid 1150 on PUR-1 only; open is PUR-2's full base total.
        Assert.Equal(1150m, Dec(supplier.GetValueOrDefault("PaidBase")));
        Assert.Equal(2300m, Dec(supplier.GetValueOrDefault("OpenBase")));

        var material = Assert.Single(byMaterial);
        Assert.Equal("MAT-1", Str(material.GetValueOrDefault("MaterialCode")));
        Assert.Equal(28m, Dec(material.GetValueOrDefault("Qty"))); // 10 + 20 - 2
        Assert.Equal(2800m, Dec(material.GetValueOrDefault("Subtotal")));
        Assert.Equal(100m, Dec(material.GetValueOrDefault("AvgPrice")));

        Assert.Equal(2, byPeriod.Count); // 2026-01 and 2026-02
        Assert.Equal(920m, Dec(byPeriod[0].GetValueOrDefault("Net"))); // 1150 - 230
        Assert.Equal(2300m, Dec(byPeriod[1].GetValueOrDefault("Net")));
    }

    [Fact]
    public async Task PurchaseCatalog_FiltersRestrict()
    {
        using var db = await SeededAsync();

        var none = await RptQuery.PurchasesBySupplierAsync(
            From, To, new PurFlt(Supplier: "SUP-OTHER"), CancellationToken.None);
        Assert.Empty(none);

        var usd = await RptQuery.PurchasesByPeriodAsync(
            From, To, "Month", new PurFlt(Currency: "USD"), CancellationToken.None);
        var row = Assert.Single(usd);
        Assert.Equal(2300m, Dec(row.GetValueOrDefault("Net")));

        var supplier = await RptQuery.PurchasesByMaterialAsync(
            From, To, new PurFlt(Supplier: "SUP-1"), CancellationToken.None);
        Assert.Single(supplier);
    }

    [Fact]
    public async Task PurchaseReturns_ListedWithOriginalInvoice()
    {
        using var db = await SeededAsync();
        var rows = await RptQuery.PurchaseReturnsAsync(From, To, CancellationToken.None);
        var row = Assert.Single(rows);
        Assert.Equal("PRT-1", Str(row.GetValueOrDefault("DocNo")));
        Assert.Equal("PUR-1", Str(row.GetValueOrDefault("OriginalDocNo")));
        Assert.Equal(230m, Dec(row.GetValueOrDefault("Total")));
    }

    [Fact]
    public async Task SalesByMaterial_NetsReturns()
    {
        using var db = await SeededAsync();
        var rows = await RptQuery.SalesByMaterialAsync(From, To, CancellationToken.None);
        var row = Assert.Single(rows);
        Assert.Equal("MAT-1", Str(row.GetValueOrDefault("MaterialCode")));
        Assert.Equal(4m, Dec(row.GetValueOrDefault("Qty"))); // 5 - 1
        Assert.Equal(600m, Dec(row.GetValueOrDefault("Subtotal")));
        Assert.Equal(150m, Dec(row.GetValueOrDefault("AvgPrice")));
    }

    [Fact]
    public async Task GrniClosing_SaveApproveLockLifecycle()
    {
        using var db = await SeededAsync();
        var asOf = new DateTime(2026, 1, 31);

        // Open receipt RCV-1: 10 x 100 = 1000 base, no GL 2203 entry
        // seeded, so the frozen difference is the full 1000.
        var id = await GrniClose.SaveDraftAsync(null, asOf, "January close", "accountant", CancellationToken.None);
        var listed = await GrniClose.ListAsync(DateTime.MinValue, asOf, CancellationToken.None);
        var draft = Assert.Single(listed);
        Assert.Equal(id, Convert.ToInt64(draft.GetValueOrDefault("ClosingId"), CultureInfo.InvariantCulture));
        Assert.Equal(GrniClose.StatusDraft, Str(draft.GetValueOrDefault("Status")));
        Assert.Equal(1000m, Dec(draft.GetValueOrDefault("OpenReceiptBase")));
        Assert.Equal(0m, Dec(draft.GetValueOrDefault("GlBalanceBase")));
        Assert.Equal(1000m, Dec(draft.GetValueOrDefault("DifferenceBase")));
        Assert.Equal(1L, Convert.ToInt64(draft.GetValueOrDefault("OpenLineCount"), CultureInfo.InvariantCulture));

        // Re-saving the same boundary refreshes the one draft.
        var again = await GrniClose.SaveDraftAsync(null, asOf, "January close v2", "accountant", CancellationToken.None);
        Assert.Equal(id, again);
        Assert.Single(await GrniClose.ListAsync(DateTime.MinValue, asOf, CancellationToken.None));

        await GrniClose.ApproveAsync(id, "supervisor", CancellationToken.None);
        var approved = Assert.Single(await GrniClose.ListAsync(DateTime.MinValue, asOf, CancellationToken.None));
        Assert.Equal(GrniClose.StatusApproved, Str(approved.GetValueOrDefault("Status")));
        Assert.Equal("supervisor", Str(approved.GetValueOrDefault("ApprovedBy")));

        // Approved is locked: no re-save over it, no re-approve.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GrniClose.SaveDraftAsync(null, asOf, "rewrite", "accountant", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GrniClose.ApproveAsync(id, "supervisor", CancellationToken.None));
    }

    [Fact]
    public async Task ReportSources_IncludePurchaseCatalogAndClosings()
    {
        using var db = await SeededAsync();
        foreach (var key in new[]
        {
            "PurchasesBySupplier", "PurchasesByMaterial", "PurchasesByPeriod",
            "PurchasesByWarehouse", "PurchasesByGroup", "PurchaseReturns",
            "SalesByMaterial", "GrniClosings"
        })
        {
            Assert.True(RptRun.IsSource(key), key);
            var rows = await RptRun.ExecuteAsync(key, From, To, CancellationToken.None);
            Assert.NotNull(rows);
        }
    }

    // ------------------------------------------------------------ harness

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public void Dispose()
        {
            AppHost.Permissions.Clear();
            AppState.ClearCompany();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "p1-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "p1.db");
        var companyId = Guid.NewGuid();
        var guid = companyId.ToString("D");
        var connectionString = $"Data Source={dbPath};";

        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = dbPath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
        AppState.SetCompany(CompanyCode, "P1 Test Co", "P1 Test Co");
        // GRNI closing is permission-gated; grant explicitly instead
        // of inheriting another test's leaked session.
        AppHost.Permissions.GrantAllCatalogPermissions("accountant");

        void Exec(string sql)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{guid}', '{CompanyCode}', 'P1 Test Co', 'P1 Test Co', 'SAR');");
        Exec($"INSERT INTO parties (id, company_id, kind, code, name_en, name_ar, is_active, is_deleted, ledger_id) VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'S', 'SUP-1', 'Supplier One', 'Supplier One', 1, 0, 9);");
        Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (1, '{CompanyCode}', 'WH-01', 'Main', 'Main', 1, 0);");
        Exec($"INSERT INTO material_groups (company_id, group_code, group_name, group_name_en, is_deleted) VALUES ('{CompanyCode}', 'GRP-1', 'Group One', 'Group One', 0);");
        Exec($"INSERT INTO materials (material_id, company_id, code, name, group_code, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-1', 'Material One', 'GRP-1', 1, 0, 'WeightedAvg', 0, 0);");

        // Manual-path invoice (company CODE key), fully paid.
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id, warehouse_name, currency_code, exchange_rate, subtotal, tax_amount, grand_total, paid_amount, status, is_deleted) VALUES (201, '{CompanyCode}', 'PUR', 'PUR-1', '2026-01-10', 9, 'SUP-1', 'Supplier One', 1, 'Main', 'SAR', 1, 1000, 150, 1150, 1150, 'Posted', 0);");
        Exec("INSERT INTO purchase_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (2001, 201, 1, 42, 'MAT-1', 'Material One', 'pcs', 10, 100, 1000, 150, 1150);");
        // Chain invoice (company Guid key, no party_code), USD at rate 2.
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_name, warehouse_id, currency_code, exchange_rate, subtotal, tax_amount, grand_total, paid_amount, status, is_deleted) VALUES (202, '{guid}', 'PUR', 'PUR-2', '2026-02-10', 9, 'Supplier One', 1, 'USD', 2, 1000, 150, 1150, 0, 'Posted', 0);");
        Exec("INSERT INTO purchase_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (2002, 202, 1, 42, 'MAT-1', 'Material One', 'pcs', 20, 50, 1000, 150, 1150);");
        // Posted return against PUR-1.
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id, currency_code, exchange_rate, subtotal, tax_amount, grand_total, paid_amount, status, is_deleted, original_doc_no) VALUES (203, '{CompanyCode}', 'PRT', 'PRT-1', '2026-01-20', 9, 'SUP-1', 'Supplier One', 1, 'SAR', 1, 200, 30, 230, 0, 'Posted', 0, 'PUR-1');");
        Exec("INSERT INTO purchase_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (2003, 203, 1, 42, 'MAT-1', 'Material One', 'pcs', 2, 100, 200, 30, 230);");
        // Draft and another company's invoice: never counted.
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, is_deleted) VALUES (204, '{CompanyCode}', 'PUR', 'PUR-D', '2026-01-15', 9, 'SUP-1', 'Supplier One', 'SAR', 1, 9999, 0, 9999, 'Draft', 0);");
        Exec("INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_name, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, is_deleted) VALUES (205, 'OTHER-CO', 'PUR', 'PUR-X', '2026-01-15', 'Other', 'SAR', 1, 7777, 0, 7777, 'Posted', 0);");

        // Open GRNI receipt (chain shape: PO -> RCV link).
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_name, currency_code, exchange_rate, grand_total, status, is_deleted) VALUES (210, '{guid}', 'PO', 'PO-1', '2026-01-05', 9, 'Supplier One', 'SAR', 1, 1000, 'Posted', 0);");
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_name, currency_code, exchange_rate, grand_total, status, is_deleted) VALUES (211, '{guid}', 'RCV', 'RCV-1', '2026-01-06', 9, 'Supplier One', 'SAR', 1, 1000, 'Posted', 0);");
        Exec("INSERT INTO purchase_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (2011, 211, 1, 42, 'MAT-1', 'Material One', 'pcs', 10, 100, 1000, 0, 1000);");
        Exec($"INSERT INTO document_links (company_id, source_doc_kind, source_doc_id, target_doc_kind, target_doc_id, created_by) VALUES ('{guid}', 'PO', 210, 'RCV', 211, 'p1-test');");

        // Sales: one invoice, one return.
        Exec($"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_code, party_name, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, is_deleted) VALUES (301, '{CompanyCode}', 'SAL', 'SAL-1', '2026-01-12', 'CUS-1', 'Customer One', 'SAR', 1, 750, 112.5, 862.5, 'Posted', 0);");
        Exec("INSERT INTO sales_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (3001, 301, 1, 42, 'MAT-1', 'Material One', 'pcs', 5, 150, 750, 112.5, 862.5);");
        Exec($"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_code, party_name, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, is_deleted) VALUES (302, '{CompanyCode}', 'SRT', 'SRT-1', '2026-01-18', 'CUS-1', 'Customer One', 'SAR', 1, 150, 22.5, 172.5, 'Posted', 0);");
        Exec("INSERT INTO sales_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (3002, 302, 1, 42, 'MAT-1', 'Material One', 'pcs', 1, 150, 150, 22.5, 172.5);");

        return new TestDb { Root = root, DbPath = dbPath };
    }

    private static decimal Dec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);

    private static string Str(object? v)
        => Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty;
}
