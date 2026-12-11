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
/// Reports catalog completion (17 sales categories + purchase
/// mirror) against a real migrated SQLite database:
///  * by-rep total reconciles with the period net (posted SAL/POS
///    minus SRT, base currency; orders/deliveries never double-count);
///  * pricing/discount analysis nets returns and derives the line
///    discount actually given;
///  * open sales orders / deliveries / purchase orders carry
///    ordered-delivered/received-remaining from document links;
///  * collections / supplier payments read the party ledger with
///    period movement + balance as of period end;
///  * the warehouse/material/group filter matrix restricts every
///    catalog view consistently;
///  * the RptRun registry has no duplicate keys and every new source
///    executes through the designer/scheduled path.
/// Execution requires Windows (net10.0-windows testhost), like the
/// rest of Kern.Tests; compilation is verified headlessly.
/// </summary>
public sealed class ReportCatalogCompletionTests
{
    private const string CompanyCode = "RC-CAT";
    private static readonly DateTime From = new(2026, 1, 1);
    private static readonly DateTime To = new(2026, 3, 31);

    [Fact]
    public async Task SalesByRep_ReconcilesWithPeriodNet()
    {
        using var db = await SeededAsync();
        var period = await RptQuery.SalesByPeriodAsync(From, To, "Month", CancellationToken.None);
        var byRep = await RptQuery.SalesRepMovementAsync(From, To, CancellationToken.None);
        var byCustomer = await RptQuery.SalesByPartyAsync(From, To, CancellationToken.None);
        var byWarehouse = await RptQuery.SalesByWarehouseAsync(From, To, CancellationToken.None);

        // SAL-1 1035 + SAL-2 207 - SRT-1 103.5 = 1138.5. The posted
        // SO/DLV in the same period must not inflate any view.
        Assert.Equal(1138.5m, period.Sum(r => Dec(r.GetValueOrDefault("Net"))));
        Assert.Equal(1138.5m, byRep.Sum(r => Dec(r.GetValueOrDefault("Total"))));
        Assert.Equal(1138.5m, byCustomer.Sum(r => Dec(r.GetValueOrDefault("Actual"))));
        Assert.Equal(1138.5m, byWarehouse.Sum(r => Dec(r.GetValueOrDefault("Total"))));
        var rep = Assert.Single(byRep);
        Assert.Equal("Rep One", Str(rep.GetValueOrDefault("Rep")));
        Assert.Equal(2L, Convert.ToInt64(rep.GetValueOrDefault("DocCount"), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task PricingAnalysis_DerivesLineDiscountNetOfReturns()
    {
        using var db = await SeededAsync();
        var sales = Assert.Single(await RptQuery.SalesPricingAsync(From, To, CancellationToken.None));
        // Qty 10 + 2 - 1 = 11; gross 1100; subtotal 990; discount 110.
        Assert.Equal(11m, Dec(sales.GetValueOrDefault("Qty")));
        Assert.Equal(1100m, Dec(sales.GetValueOrDefault("Gross")));
        Assert.Equal(110m, Dec(sales.GetValueOrDefault("Discount")));
        Assert.Equal(990m, Dec(sales.GetValueOrDefault("Subtotal")));
        Assert.Equal(90m, Dec(sales.GetValueOrDefault("AvgPrice")));
        Assert.Equal(100m, Dec(sales.GetValueOrDefault("MinPrice")));
        Assert.Equal(100m, Dec(sales.GetValueOrDefault("MaxPrice")));

        var purchases = Assert.Single(await RptQuery.PurchasePricingAsync(From, To, CancellationToken.None));
        Assert.Equal(500m, Dec(purchases.GetValueOrDefault("Gross")));
        Assert.Equal(50m, Dec(purchases.GetValueOrDefault("Discount")));
        Assert.Equal(450m, Dec(purchases.GetValueOrDefault("Subtotal")));
    }

    [Fact]
    public async Task OpenOrdersDeliveries_CarryRemainingFromLinks()
    {
        using var db = await SeededAsync();
        var orders = await RptQuery.SalesOrdersOpenAsync(From, To, "Open", null, CancellationToken.None);
        var order = Assert.Single(orders);
        Assert.Equal("SO-1", Str(order.GetValueOrDefault("DocNo")));
        Assert.Equal(10m, Dec(order.GetValueOrDefault("OrderedQty")));
        Assert.Equal(4m, Dec(order.GetValueOrDefault("DeliveredQty")));
        Assert.Equal(6m, Dec(order.GetValueOrDefault("RemainingQty")));
        Assert.Equal(600m, Dec(order.GetValueOrDefault("RemainingValue")));

        // Delivery date is in the past and quantity remains: overdue.
        Assert.Single(await RptQuery.SalesOrdersOpenAsync(From, To, "Overdue", null, CancellationToken.None));
        Assert.Empty(await RptQuery.SalesOrdersOpenAsync(From, To, "Completed", null, CancellationToken.None));

        var deliveries = await RptQuery.SalesDeliveriesOpenAsync(From, To, "Open", null, CancellationToken.None);
        var delivery = Assert.Single(deliveries);
        Assert.Equal(400m, Dec(delivery.GetValueOrDefault("DeliveredValue")));
        Assert.Equal(207m, Dec(delivery.GetValueOrDefault("InvoicedValue")));
        Assert.Equal(193m, Dec(delivery.GetValueOrDefault("RemainingValue")));

        var purchaseOrders = await RptQuery.PurchaseOrdersOpenAsync(From, To, "Open", null, CancellationToken.None);
        var po = Assert.Single(purchaseOrders);
        Assert.Equal("PO-1", Str(po.GetValueOrDefault("DocNo")));
        Assert.Equal(6m, Dec(po.GetValueOrDefault("ReceivedQty")));
        Assert.Equal(4m, Dec(po.GetValueOrDefault("RemainingQty")));
        Assert.Equal(200m, Dec(po.GetValueOrDefault("RemainingValue")));
    }

    [Fact]
    public async Task CollectionsAndPayments_ReadPartyLedger()
    {
        using var db = await SeededAsync();
        var collections = Assert.Single(await RptQuery.CustomerCollectionsAsync(From, To, CancellationToken.None));
        Assert.Equal("CUS-1", Str(collections.GetValueOrDefault("PartyCode")));
        Assert.Equal(1242m, Dec(collections.GetValueOrDefault("Invoiced")));
        Assert.Equal(500m, Dec(collections.GetValueOrDefault("Collected")));
        Assert.Equal(742m, Dec(collections.GetValueOrDefault("Balance")));

        var payments = Assert.Single(await RptQuery.SupplierPaymentsAsync(From, To, CancellationToken.None));
        Assert.Equal("SUP-1", Str(payments.GetValueOrDefault("PartyCode")));
        Assert.Equal(517.5m, Dec(payments.GetValueOrDefault("Invoiced")));
        Assert.Equal(200m, Dec(payments.GetValueOrDefault("Paid")));
        Assert.Equal(317.5m, Dec(payments.GetValueOrDefault("Balance")));
    }

    [Fact]
    public async Task FilterMatrix_WarehouseMaterialGroupRestrict()
    {
        using var db = await SeededAsync();
        // Warehouse 2 has no documents; warehouse 1 keeps the net.
        Assert.Empty(await RptQuery.SalesByPeriodAsync(From, To, "Month",
            new SalFlt(Warehouse: "2"), CancellationToken.None));
        var wh1 = await RptQuery.SalesRepMovementAsync(From, To,
            new SalFlt(Warehouse: "1"), CancellationToken.None);
        Assert.Equal(1138.5m, wh1.Sum(r => Dec(r.GetValueOrDefault("Total"))));

        // Material/group select documents on header views and sum
        // matching lines on line views; a non-matching value empties both.
        Assert.Empty(await RptQuery.SalesPricingAsync(From, To,
            new SalFlt(Material: "MAT-2"), CancellationToken.None));
        Assert.Single(await RptQuery.SalesPricingAsync(From, To,
            new SalFlt(MaterialGroup: "GRP-1"), CancellationToken.None));
        Assert.Empty(await RptQuery.SalesByPartyAsync(From, To,
            new SalFlt(MaterialGroup: "GRP-2"), CancellationToken.None));
        Assert.Empty(await RptQuery.PurchasesBySupplierAsync(From, To,
            new PurFlt(Warehouse: "2"), CancellationToken.None));
        Assert.Single(await RptQuery.PurchasePricingAsync(From, To,
            new PurFlt(Material: "MAT-1", MaterialGroup: "GRP-1"), CancellationToken.None));
    }

    [Fact]
    public async Task ReportSources_RegisteredOnceAndExecute()
    {
        using var db = await SeededAsync();
        Assert.Equal(RptRun.SourceKeys.Length,
            RptRun.SourceKeys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(48, RptRun.SourceKeys.Length);
        foreach (var key in new[]
        {
            "SalesByPeriod", "SalesByRep", "SalesRepCollections",
            "ContractFulfillment", "PosPerformance", "SalesPricing",
            "SalesOrdersOpen", "SalesDeliveriesOpen", "CustomerCollections",
            "PurchasePricing", "PurchaseOrdersOpen", "SupplierPayments"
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
        public void Dispose()
        {
            AppState.ClearCompany();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "rc-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "rc.db");
        var guid = Guid.NewGuid().ToString("D");
        var connectionString = $"Data Source={dbPath};";

        Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", dbPath)).Success);
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = dbPath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
        AppState.SetCompany(CompanyCode, "RC Test Co", "RC Test Co");

        void Exec(string sql)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{guid}', '{CompanyCode}', 'RC Test Co', 'RC Test Co', 'SAR');");
        Exec($"INSERT INTO parties (id, company_id, kind, code, name_en, name_ar, is_active, is_deleted, ledger_id) VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'C', 'CUS-1', 'Customer One', 'Customer One', 1, 0, 7);");
        Exec($"INSERT INTO parties (id, company_id, kind, code, name_en, name_ar, is_active, is_deleted, ledger_id) VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'S', 'SUP-1', 'Supplier One', 'Supplier One', 1, 0, 9);");
        Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (1, '{CompanyCode}', 'WH-01', 'Main', 'Main', 1, 0), (2, '{CompanyCode}', 'WH-02', 'Other', 'Other', 1, 0);");
        Exec($"INSERT INTO material_groups (company_id, group_code, group_name, group_name_en, is_deleted) VALUES ('{CompanyCode}', 'GRP-1', 'Group One', 'Group One', 0), ('{CompanyCode}', 'GRP-2', 'Group Two', 'Group Two', 0);");
        Exec($"INSERT INTO materials (material_id, company_id, code, name, group_code, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-1', 'Material One', 'GRP-1', 1, 0, 'WeightedAvg', 0, 0), (43, '{CompanyCode}', 'MAT-2', 'Material Two', 'GRP-2', 1, 0, 'WeightedAvg', 0, 0);");

        // Sales invoices + return (manual path, company CODE key).
        Exec($"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id, warehouse_name, sales_rep_name, currency_code, exchange_rate, subtotal, discount_amount, tax_amount, grand_total, status, is_deleted) VALUES (301, '{CompanyCode}', 'SAL', 'SAL-1', '2026-01-12', 7, 'CUS-1', 'Customer One', 1, 'Main', 'Rep One', 'SAR', 1, 900, 100, 135, 1035, 'Posted', 0);");
        Exec("INSERT INTO sales_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, discount_pct, line_subtotal, line_tax, line_total) VALUES (3001, 301, 1, 42, 'MAT-1', 'Material One', 'pcs', 10, 100, 10, 900, 135, 1035);");
        Exec($"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id, warehouse_name, sales_rep_name, currency_code, exchange_rate, subtotal, discount_amount, tax_amount, grand_total, status, is_deleted) VALUES (303, '{CompanyCode}', 'SAL', 'SAL-2', '2026-01-15', 7, 'CUS-1', 'Customer One', 1, 'Main', 'Rep One', 'SAR', 1, 180, 20, 27, 207, 'Posted', 0);");
        Exec("INSERT INTO sales_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, discount_pct, line_subtotal, line_tax, line_total) VALUES (3003, 303, 1, 42, 'MAT-1', 'Material One', 'pcs', 2, 100, 10, 180, 27, 207);");
        Exec($"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id, warehouse_name, sales_rep_name, currency_code, exchange_rate, subtotal, discount_amount, tax_amount, grand_total, status, is_deleted) VALUES (302, '{CompanyCode}', 'SRT', 'SRT-1', '2026-01-18', 7, 'CUS-1', 'Customer One', 1, 'Main', 'Rep One', 'SAR', 1, 90, 10, 13.5, 103.5, 'Posted', 0);");
        Exec("INSERT INTO sales_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, discount_pct, line_subtotal, line_tax, line_total) VALUES (3002, 302, 1, 42, 'MAT-1', 'Material One', 'pcs', 1, 100, 10, 90, 13.5, 103.5);");
        // Another company's invoice: never counted.
        Exec("INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_name, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, is_deleted) VALUES (309, 'OTHER-CO', 'SAL', 'SAL-X', '2026-01-12', 'Other', 'SAR', 1, 7777, 0, 7777, 'Posted', 0);");

        // Order chain (company Guid key): SO 10 -> DLV 4 -> SAL-2.
        Exec($"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, delivery_date, party_id, party_code, party_name, warehouse_id, sales_rep_name, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, is_deleted) VALUES (310, '{guid}', 'SO', 'SO-1', '2026-01-05', '2020-01-20', 7, 'CUS-1', 'Customer One', 1, 'Rep One', 'SAR', 1, 1000, 0, 1000, 'Posted', 0);");
        Exec("INSERT INTO sales_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (3010, 310, 1, 42, 'MAT-1', 'Material One', 'pcs', 10, 100, 1000, 0, 1000);");
        Exec($"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id, sales_rep_name, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, is_deleted) VALUES (311, '{guid}', 'DLV', 'DLV-1', '2026-01-10', 7, 'CUS-1', 'Customer One', 1, 'Rep One', 'SAR', 1, 400, 0, 400, 'Posted', 0);");
        Exec("INSERT INTO sales_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (3011, 311, 1, 42, 'MAT-1', 'Material One', 'pcs', 4, 100, 400, 0, 400);");
        Exec($"INSERT INTO document_links (company_id, source_doc_kind, source_doc_id, target_doc_kind, target_doc_id, created_by) VALUES ('{guid}', 'SO', 310, 'DLV', 311, 'rc-test'), ('{guid}', 'DLV', 311, 'SAL', 303, 'rc-test');");
        // Draft order: never counted.
        Exec($"INSERT INTO sales_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_name, currency_code, exchange_rate, grand_total, status, is_deleted) VALUES (312, '{guid}', 'SO', 'SO-D', '2026-01-06', 'Customer One', 'SAR', 1, 9999, 'Draft', 0);");
        Exec("INSERT INTO sales_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (3012, 312, 1, 42, 'MAT-1', 'Material One', 'pcs', 99, 100, 9900, 0, 9900);");

        // Purchase invoice + order chain PO 10 -> RCV 6.
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id, warehouse_name, currency_code, exchange_rate, subtotal, discount_amount, tax_amount, grand_total, paid_amount, status, is_deleted) VALUES (201, '{CompanyCode}', 'PUR', 'PUR-1', '2026-01-12', 9, 'SUP-1', 'Supplier One', 1, 'Main', 'SAR', 1, 450, 50, 67.5, 517.5, 200, 'Posted', 0);");
        Exec("INSERT INTO purchase_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, discount_pct, line_subtotal, line_tax, line_total) VALUES (2001, 201, 1, 42, 'MAT-1', 'Material One', 'pcs', 10, 50, 10, 450, 67.5, 517.5);");
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, required_by_date, party_id, party_name, warehouse_id, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, is_deleted) VALUES (210, '{guid}', 'PO', 'PO-1', '2026-01-05', '2020-02-01', 9, 'Supplier One', 1, 'SAR', 1, 500, 0, 500, 'Posted', 0);");
        Exec("INSERT INTO purchase_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (2010, 210, 1, 42, 'MAT-1', 'Material One', 'pcs', 10, 50, 500, 0, 500);");
        Exec($"INSERT INTO purchase_documents (doc_id, company_id, doc_kind, doc_no, doc_date, party_id, party_name, warehouse_id, currency_code, exchange_rate, grand_total, status, is_deleted) VALUES (211, '{guid}', 'RCV', 'RCV-1', '2026-01-08', 9, 'Supplier One', 1, 'SAR', 1, 300, 'Posted', 0);");
        Exec("INSERT INTO purchase_document_lines (line_id, doc_id, line_no, material_id, material_code, description, unit, qty, unit_price, line_subtotal, line_tax, line_total) VALUES (2011, 211, 1, 42, 'MAT-1', 'Material One', 'pcs', 6, 50, 300, 0, 300);");
        Exec($"INSERT INTO document_links (company_id, source_doc_kind, source_doc_id, target_doc_kind, target_doc_id, created_by) VALUES ('{guid}', 'PO', 210, 'RCV', 211, 'rc-test');");

        // Party ledger: customer invoiced/collected, supplier invoiced/paid.
        Exec($"INSERT INTO party_ledger (company_id, party_kind, party_id, doc_kind, doc_no, entry_date, debit, credit, currency_code) VALUES ('{CompanyCode}', 'C', 7, 'SAL', 'SAL-1', '2026-01-12', 1242, 0, 'SAR'), ('{CompanyCode}', 'C', 7, 'RCV', 'RCV-9', '2026-01-25', 0, 500, 'SAR'), ('{CompanyCode}', 'S', 9, 'PUR', 'PUR-1', '2026-01-12', 0, 517.5, 'SAR'), ('{CompanyCode}', 'S', 9, 'PAY', 'PAY-9', '2026-01-26', 200, 0, 'SAR');");

        return new TestDb { Root = root };
    }

    private static decimal Dec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);

    private static string Str(object? v)
        => Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty;
}
