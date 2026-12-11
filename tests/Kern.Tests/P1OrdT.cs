using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// P1 order/POS interconnect fixes, against a fully migrated SQLite
/// database: a converted (born-Posted) sales invoice passes the
/// unified SAL approval gate, picks bins FEFO and earns commission;
/// chain delivery picks bins and its reversal puts them back;
/// reversing a chain invoice claws its commission back to zero;
/// commission bases are net of tax in base currency (sales and
/// collection); drawer movements gate on POS.EXPENSE.MANAGE at the
/// service entry.
/// </summary>
public sealed class P1OrdT
{
    private const string Actor = "p1-test";
    private const string CO = "P1CO";

    private sealed class Fixture : IDisposable
    {
        public required string Dir { get; init; }
        public required string Cs { get; init; }
        public required Guid CompanyId { get; init; }
        public required OrderService Orders { get; init; }
        public required CommService Commissions { get; init; }
        public long BinId { get; set; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(Dir, recursive: true); } catch { /* temp cleanup */ }
        }
    }

    private static async Task<Fixture> CreateAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p1ord-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "p1.db");
        var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
        Assert.True(migration.Success, migration.Message);
        var again = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
        Assert.True(again.Success && again.AppliedCount == 0, "migration rerun must be a no-op");
        var cs = $"Data Source={dbPath};";
        var companyId = Guid.NewGuid();

        using (var connection = new SqliteConnection(cs))
        {
            connection.Open();
            void Exec(string sql, params (string Name, object Value)[] ps)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
                cmd.ExecuteNonQuery();
            }
            Exec("INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ($id, $code, 'P1 Co', 'P1 Co', 'SAR');",
                ("$id", companyId.ToString("D")), ("$code", CO));
            foreach (var year in new[] { 2026, DateTime.Today.Year }.Distinct())
            {
                Exec("INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed) VALUES ($c, $y, '', $s, $e, 1, 0);",
                    ("$c", companyId.ToString("D")), ("$y", year), ("$s", $"{year}-01-01"), ("$e", $"{year}-12-31"));
                long yearId;
                using (var q = connection.CreateCommand()) { q.CommandText = "SELECT last_insert_rowid();"; yearId = (long)q.ExecuteScalar()!; }
                for (var m = 1; m <= 12; m++)
                    Exec("INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status) VALUES ($id, $c, $y, $n, $name, $s, $e, 'OPEN');",
                        ("$id", Guid.NewGuid().ToString("D")), ("$c", companyId.ToString("D")), ("$y", yearId), ("$n", m),
                        ("$name", $"{year}-{m:D2}"), ("$s", $"{year}-{m:D2}-01"),
                        ("$e", new DateTime(year, m, 1).AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd")));
            }
            foreach (var (code, name, type) in new[]
            {
                ("131", "Cash", "ASSET"), ("132", "Bank", "ASSET"),
                ("1201", "Receivable", "ASSET"), ("1203", "Inventory", "ASSET"),
                ("1215", "Stock Delivered Not Billed", "ASSET"), ("1217", "POS Drawer Clearing", "ASSET"),
                ("2201", "Payable", "LIABILITY"), ("2205", "Output VAT", "LIABILITY"),
                ("301", "Sales", "REVENUE"), ("401", "COGS", "EXPENSE"),
                ("402", "Purchases", "EXPENSE"), ("518", "Miscellaneous Expenses", "EXPENSE")
            })
                Exec("INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ($id, $c, $code, $name, $type, 1, 1, 0);",
                    ("$id", Guid.NewGuid().ToString("D")), ("$c", companyId.ToString("D")), ("$code", code), ("$name", name), ("$type", type));
            Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (1, '{CO}', 1, 'Main', 'Main', 1, 0);");
            Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, is_deleted, allow_negative, unit1, unit1_factor) VALUES (42, '{CO}', 'MAT-42', 'Item', 1, 0, 0, 0, 'PCS', 1);");
            Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, average_cost, last_cost) VALUES ('{CO}', 1, 42, 1000, 40, 40);");
            Exec($"INSERT INTO sales_reps (id, company_id, code, name_en) VALUES ('{Guid.NewGuid():D}', '{CO}', 'REP-1', 'Rania');");
        }

        var commissions = new CommService(new CommRepository("SQLite", cs), new JournalRepository("SQLite", cs));
        var orders = new OrderService(
            new OrderDocumentRepository("SQLite", cs),
            new CommercialDocumentRepository("SQLite", cs), _ => true)
        {
            CommissionHook = async (companyKey, docId, userId, ct) =>
                await commissions.GenerateForInvoiceAsync(companyKey, docId, userId, ct)
        };
        var fixture = new Fixture { Dir = dir, Cs = cs, CompanyId = companyId, Orders = orders, Commissions = commissions };

        // One bin holding 100 units: every pick/putaway below is
        // measured against it.
        fixture.BinId = await Tx(cs, async (c, tx) =>
        {
            var bin = await WarehouseBins.CreateBinAsync(c, tx, "SQLite", CO, 1, "A-01", isDefault: true, actor: Actor);
            await WarehouseBins.PutAwayAsync(c, tx, "SQLite", CO, 1, bin, 42, 100m, "OPENING", Actor);
            return bin;
        });
        return fixture;
    }

    private static Task<T> Tx<T>(string cs, Func<System.Data.Common.DbConnection, System.Data.Common.DbTransaction, Task<T>> work)
        => ApprSvc.InTransactionAsync("SQLite", cs, work);

    private static async Task<decimal> BinQty(Fixture f)
        => await Tx(f.Cs, (c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", CO, f.BinId, 42));

    private static decimal Scalar(string cs, string sql)
    {
        using var connection = new SqliteConnection(cs);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static CommercialDocumentDraft OrderDraft(Guid companyId, string docNo, string currency = "SAR", decimal rate = 1m)
        => new(companyId, CommercialDocKinds.SalesOrder, docNo, new DateOnly(2026, 11, 2),
            7, "Customer One", 1, currency, rate, null,
            new[] { new CommercialLineDraft(42, "MAT-42", "Item", "PCS", 10m, 25m, WarehouseId: 1, SourceLineNo: 1) },
            PartyCode: "CUST-1", SalesRepName: "REP-1");

    private async Task<long> PostedOrderAsync(Fixture f, string docNo, string currency = "SAR", decimal rate = 1m)
    {
        var id = await f.Orders.CreateOrderAsync(OrderDraft(f.CompanyId, docNo, currency, rate), Actor);
        await f.Orders.PostOrderAsync(CommercialDocSide.Sales, id, Actor);
        return id;
    }

    [Fact]
    public async Task Convert_ApprovalGateBlocks_ApprovedKeyPosts_BinPick_CommissionBaseCurrency()
    {
        using var f = await CreateAsync();
        await f.Commissions.SavePolicyAsync(CO, new CommPolicy
        {
            Name = "Rep 10%", Basis = CommBases.Sales, RatePct = 10m,
            RepScope = CommRepScopes.SpecificRep, RepCode = "REP-1"
        }, Actor);
        // SAL approval policy: one named approver from 0.
        await Tx(f.Cs, (c, tx) => ApprSvc.SavePolicyAsync(c, tx, "SQLite", CO, ApprKinds.SalesInvoice,
            true, escalationHours: 0, expiryHours: 0,
            new[] { new ApprStep(1, 0m, null, "boss", null, null) }, "admin", _ => true));

        // Foreign-currency order: 10 x 25 USD at 3.75 = 250 USD,
        // 937.50 base. The gate and the commission judge the base.
        var orderId = await PostedOrderAsync(f, "SO-P1-1", "USD", 3.75m);

        var blocked = await Assert.ThrowsAsync<AppError>(() =>
            f.Orders.ConvertToInvoiceAsync(CommercialDocSide.Sales, orderId, new DateOnly(2026, 11, 3), Actor, _ => true));
        Assert.Equal(ErrorCodes.ApprovalRequired, blocked.Code);
        Assert.Equal(0m, Scalar(f.Cs, "SELECT COUNT(*) FROM sales_documents WHERE doc_kind = 'SAL'"));
        Assert.Equal(100m, await BinQty(f));

        // Approve under the born-Posted key (NO:<invoice number>).
        var invoiceDocNo = await f.Orders.NextDocNoAsync(CommercialDocSide.Sales, f.CompanyId, CommercialDocKinds.SalesInvoice);
        var submitted = await Tx(f.Cs, (c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", CO,
            ApprKinds.SalesInvoice, "NO:" + invoiceDocNo, invoiceDocNo, 937.50m, "SAR", Actor, Actor));
        Assert.Equal(ApprStatus.Pending, submitted.Status);
        await Tx(f.Cs, (c, tx) => ApprSvc.DecideAsync(c, tx, "SQLite", submitted.RequestId!, "boss", true, null, _ => true));

        var (invoiceId, convertedNo) = await f.Orders.ConvertToInvoiceAsync(
            CommercialDocSide.Sales, orderId, new DateOnly(2026, 11, 3), Actor, _ => true);
        Assert.Equal(invoiceDocNo, convertedNo);
        Assert.True(invoiceId > 0);
        // Bin pick: 100 - 10 issued.
        Assert.Equal(90m, await BinQty(f));
        // Commission earned on conversion, net base amount.
        var entry = Assert.Single(await f.Commissions.GetEntriesAsync(CO, "REP-1"));
        Assert.Equal(937.50m, entry.BasisAmount);
        Assert.Equal(93.75m, entry.CommissionAmount);
    }

    [Fact]
    public async Task Convert_RequiresInvoicePostPermission()
    {
        using var f = await CreateAsync();
        var orderId = await PostedOrderAsync(f, "SO-P1-2");
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            f.Orders.ConvertToInvoiceAsync(CommercialDocSide.Sales, orderId, new DateOnly(2026, 11, 3), Actor,
                permission => permission != OrderService.InvoicePostPermission));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        Assert.Equal(0m, Scalar(f.Cs, "SELECT COUNT(*) FROM sales_documents WHERE doc_kind = 'SAL'"));
    }

    [Fact]
    public async Task Delivery_BinPick_InvoiceReversalClawsCommission_DeliveryReversalPutsBinBack()
    {
        using var f = await CreateAsync();
        await f.Commissions.SavePolicyAsync(CO, new CommPolicy
        {
            Name = "Rep 10%", Basis = CommBases.Sales, RatePct = 10m,
            RepScope = CommRepScopes.SpecificRep, RepCode = "REP-1"
        }, Actor);
        var orderId = await PostedOrderAsync(f, "SO-P1-3");
        var (deliveryId, _) = await f.Orders.CreateSalesDeliveryAsync(
            orderId, new DateOnly(2026, 11, 3), Actor, _ => true);
        await f.Orders.PostSalesDeliveryAsync(deliveryId, Actor, _ => true);
        Assert.Equal(90m, await BinQty(f)); // delivery picked the bin

        var (invoiceId, _) = await f.Orders.CreateSalesInvoiceFromDeliveryAsync(
            deliveryId, new DateOnly(2026, 11, 4), Actor, _ => true);
        await f.Orders.PostSalesChainDocumentAsync(invoiceId, Actor, _ => true);
        var earned = Assert.Single(await f.Commissions.GetEntriesAsync(CO, "REP-1"));
        Assert.Equal(250m, earned.BasisAmount);
        Assert.Equal(25m, earned.CommissionAmount);
        Assert.Equal(90m, await BinQty(f)); // invoice issues nothing twice

        // Reversing the invoice claws the commission back to zero.
        await f.Orders.ReverseSalesChainDocumentAsync(invoiceId, "customer cancelled", Actor);
        var entries = await f.Commissions.GetEntriesAsync(CO, "REP-1");
        Assert.Equal(2, entries.Count);
        var clawback = Assert.Single(entries, e => e.SourceDocKind == CommSourceKinds.SalesReversal);
        Assert.Equal(-250m, clawback.BasisAmount);
        Assert.Equal(-25m, clawback.CommissionAmount);
        Assert.Equal(0m, entries.Sum(e => e.CommissionAmount));

        // Reversing the delivery puts the bin quantity back.
        await f.Orders.ReverseSalesChainDocumentAsync(deliveryId, "goods returned", Actor);
        Assert.Equal(100m, await BinQty(f));
    }

    [Fact]
    public async Task Commission_NetOfTax_BaseCurrency_SalesAndCollection()
    {
        using var f = await CreateAsync();
        await f.Commissions.SavePolicyAsync(CO, new CommPolicy
        {
            Name = "Rep 10%", Basis = CommBases.Sales, RatePct = 10m,
            RepScope = CommRepScopes.SpecificRep, RepCode = "REP-1"
        }, Actor);
        await f.Commissions.SavePolicyAsync(CO, new CommPolicy
        {
            Name = "Collections 5%", Basis = CommBases.Collection, RatePct = 5m,
            RepScope = CommRepScopes.SpecificRep, RepCode = "REP-1"
        }, Actor);

        // Posted invoice, direct-seeded: subtotal 1000, header
        // discount 100, tax 135 (15% of net 900), grand 1035 USD at
        // rate 2. Net base = 900 x 2 = 1800; tax never earns.
        long invoiceId;
        using (var connection = new SqliteConnection(f.Cs))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO sales_documents
                    (company_id, doc_kind, doc_no, doc_date, party_id, party_name, currency_code, exchange_rate,
                     subtotal, discount_amount, extra_amount, tax_amount, grand_total, status, sales_rep_name)
                VALUES ('{f.CompanyId:D}', 'SAL', 'SAL-P1-TAX', '2026-11-05', 7, 'Customer One', 'USD', 2,
                        1000, 100, 0, 135, 1035, 'Posted', 'REP-1');
                SELECT last_insert_rowid();
                """;
            invoiceId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            using var line = connection.CreateCommand();
            line.CommandText = $"""
                INSERT INTO sales_document_lines
                    (doc_id, line_no, material_id, material_code, description, unit, qty, unit_price,
                     discount_pct, tax_rate, line_subtotal, line_tax, line_total, warehouse_id)
                VALUES ({invoiceId}, 1, 42, 'MAT-42', 'Item', 'PCS', 10, 100, 0, 15, 1000, 150, 1150, 1);
                INSERT INTO payment_allocations
                    (allocation_id, company_id, document_company_id, party_kind, party_id, payment_ledger_id,
                     doc_table, doc_id, doc_no, amount, allocated_by, allocated_at)
                VALUES ('{Guid.NewGuid():D}', '{CO}', '{f.CompanyId:D}', 'C', 7, 1,
                        'SALES', {invoiceId}, 'SAL-P1-TAX', 1035, '{Actor}', '2026-11-06');
                """;
            line.ExecuteNonQuery();
        }

        Assert.Equal(1, await f.Commissions.GenerateForInvoiceAsync(CO, invoiceId, Actor));
        Assert.Equal(1, await f.Commissions.GenerateCollectionForPeriodAsync(CO, "2026-11-01", "2026-11-30", Actor));
        var entries = await f.Commissions.GetEntriesAsync(CO, "REP-1");
        var sales = Assert.Single(entries, e => e.Basis == CommBases.Sales);
        Assert.Equal(1800m, sales.BasisAmount);
        Assert.Equal(180m, sales.CommissionAmount);
        var collection = Assert.Single(entries, e => e.Basis == CommBases.Collection);
        Assert.Equal(1800m, collection.BasisAmount);
        Assert.Equal(90m, collection.CommissionAmount);
    }

    [Fact]
    public async Task DrawerMovement_ServicePermissionGate()
    {
        using var f = await CreateAsync();
        var denied = new PosService(new PosRepository("SQLite", f.Cs), _ => false);
        var error = await Assert.ThrowsAsync<AppError>(() =>
            denied.RecordSessionDrawerMovementAsync(CO, Guid.NewGuid(), PosDrawerMovementKinds.Out, 10m, "supplies", null, Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, error.Code);
    }
}
