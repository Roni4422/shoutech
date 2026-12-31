using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Customer price model (Man 2026-12-24): recorded from the posted
/// invoice when the customer pays a price different from the sale
/// price, never typed; nine price types + stored last purchase;
/// the Information window carries the comprehensive sheet with
/// history-derived last sale / customer average / last customer.
/// </summary>
public sealed class CustPriceT
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void PriceTypes_NinePlusLastPurchase_DeletedTypesNowhere()
    {
        var root = FindRepoRoot();
        // Types: Sale, Purchase, Cost, HalfWholesale, Wholesale,
        // Special, AverageSale (no average purchase), plus
        // history-derived LastCustomerSale / LastSupplierPurchase
        // replacing deleted Distributor/Supplier; Customer is the
        // recorded customer price.
        var invoice = File.ReadAllText(Path.Combine(root, "app", "Views", "InvoiceWin.cs"));
        var optionsStart = invoice.IndexOf("InvoicePriceOptions()", StringComparison.Ordinal);
        var options = invoice.Substring(optionsStart, 1600);
        foreach (var kept in new[] { "\"Sale\"", "\"HalfWholesale\"", "\"Wholesale\"",
                     "\"Special\"", "\"AverageSale\"", "\"LastCustomerSale\"",
                     "\"LastSupplierPurchase\"",
                     "\"Customer\"", "\"Purchase\"", "\"Cost\"" })
            Assert.Contains(kept, options);
        foreach (var trimmed in new[] { "\"Retail\"", "\"Export\"", "\"Online\"",
                     "\"Work\"", "\"Approved\"", "\"Minimum\"",
                     "\"Distributor\"", "\"Supplier\"", "\"AveragePurchase\"" })
            Assert.DoesNotContain(trimmed, options);

        var matCardXaml = File.ReadAllText(Path.Combine(root, "app", "Views", "MatCard.xaml"));
        foreach (var trimmed in new[] { "Binding PriceRetail",
                     "Binding PriceExport", "Binding PriceWork",
                     "Binding PriceApproved", "Binding PriceDistributor",
                     "Binding PriceSupplier" })
            Assert.DoesNotContain(trimmed, matCardXaml);
        foreach (var kept in new[] { "Binding PriceSale", "Binding PricePurchase",
                     "Binding PriceCost", "Binding PriceHalfWholesale",
                     "Binding PriceWholesale", "Binding PriceSpecial" })
            Assert.Contains(kept, matCardXaml);

        var info = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "InfoSvc.cs"));
        foreach (var kept in new[] { "\"SalePrice\"", "\"PurchasePrice\"",
                     "\"HalfWholesalePrice\"", "\"WholesalePrice\"",
                     "\"SpecialPrice\"", "\"CostPrice\"", "\"AverageSalePrice\"",
                     "\"AvgCustomerPrice\"", "\"LastCustomerPrice\"",
                     "\"LastPurchasePrice\"", "\"LastSalePrice\"",
                     "\"LastSalePriceToCustomer\"", "\"PriceHistory\"",
                     "\"WarehouseBalances\"", "\"Units\"", "\"Group\"",
                     "\"RecentMovements\"" })
            Assert.Contains(kept, info);
        foreach (var trimmed in new[] { "\"WorkPrice\"",
                     "\"ApprovedPrice\"", "\"ExportPrice\"",
                     "\"OnlinePrice\"", "\"MinPrice\"", "\"RetailPrice\"",
                     "\"DistributorPrice\"", "\"SupplierPrice\"",
                     "\"AveragePurchasePrice\"" })
            Assert.DoesNotContain(trimmed, info);

        // No manual customer-prices window on the ribbon any more.
        var ribbon = File.ReadAllText(Path.Combine(root, "app", "Views", "MWin.xaml"));
        Assert.DoesNotContain("Customers.CustomerPrices", ribbon);

        // Export carries only the essential set.
        var export = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "DtExS.cs"));
        Assert.DoesNotContain("unit{n}_price_retail", export);
    }

    [Fact]
    public void UnitsTable_DefaultColumnsOnly_RestViaTableProperties()
    {
        // Man 2026-12-24: default units columns are exactly unit,
        // equivalent, sale (consumer), half-wholesale, wholesale,
        // barcode; purchase/special/cost and
        // the line number appear only via Table Properties checks.
        var root = FindRepoRoot();
        var matCard = File.ReadAllText(Path.Combine(root, "app", "Views", "MatCard.xaml.cs"))
            .Replace("\r\n", "\n");
        var start = matCard.IndexOf("private void ApplyDefaultUnitColumnLayout()", StringComparison.Ordinal);
        var layout = matCard.Substring(start, 900);
        Assert.Contains(
            "\"UnitName\", \"Factor\", \"PriceSale\",\n            \"PriceHalfWholesale\", \"PriceWholesale\", \"Barcode\",\n            \"DefaultUse\"",
            layout);
        foreach (var optional in new[] { "\"PricePurchase\"", "\"PriceSpecial\"",
                     "\"PriceCost\"", "\"LineNo\"" })
            Assert.DoesNotContain(optional, layout);
        // The optional columns still exist for the checkboxes.
        var keysStart = matCard.IndexOf("UnitColumnKeys", StringComparison.Ordinal);
        var keys = matCard.Substring(keysStart, 400);
        foreach (var optional in new[] { "\"PricePurchase\"", "\"PriceSpecial\"",
                     "\"PriceCost\"" })
            Assert.Contains(optional, keys);
    }

    [Fact]
    public void RecordedFromInvoice_DifferentPriceOnly_ReturnAndReversalCompensate()
    {
        var root = FindRepoRoot();
        var path = Path.Combine(Path.GetTempPath(), $"shoutech-custprice-{Guid.NewGuid():N}.sqlite3");
        try
        {
            using var connection = new SqliteConnection($"Data Source={path};");
            connection.Open();
            void Exec(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            object? Scalar(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                return cmd.ExecuteScalar();
            }
            Exec("""
                CREATE TABLE companies (company_id TEXT, company_code TEXT);
                INSERT INTO companies VALUES ('guid-1', 'CO1');
                CREATE TABLE parties (id TEXT, company_id TEXT, kind TEXT, code TEXT,
                    name_en TEXT, price_tier TEXT, is_deleted INTEGER DEFAULT 0);
                INSERT INTO parties VALUES ('p1', 'CO1', 'C', 'CUST1', 'Customer', 'Retail', 0);
                CREATE TABLE items (item_id INTEGER PRIMARY KEY, company_id TEXT, code TEXT,
                    price_list NUMERIC, price_retail NUMERIC, price_work NUMERIC,
                    price_export NUMERIC, price_online NUMERIC, price_min NUMERIC,
                    price_approved NUMERIC, units_json TEXT,
                    is_deleted INTEGER DEFAULT 0);
                INSERT INTO items VALUES (42, 'CO1', 'MAT-42', 100, 100, 1, 1, 1, 1, 1,
                    '[{"UnitName":"PCS","Factor":1,"PriceSale":100,"PricePurchase":60,"PriceRetail":100}]', 0);
                CREATE TABLE item_price_list (price_id INTEGER PRIMARY KEY,
                    company_id TEXT, item_id INTEGER, price_level TEXT, price NUMERIC);
                INSERT INTO item_price_list VALUES (1,'CO1',42,'RETAIL',100),(2,'CO1',42,'SPECIAL',95);
                CREATE TABLE sales_documents (doc_id INTEGER PRIMARY KEY, company_id TEXT,
                    doc_kind TEXT, doc_no TEXT, doc_date TEXT, party_id INTEGER,
                    party_code TEXT, status TEXT, is_deleted INTEGER DEFAULT 0);
                CREATE TABLE sales_document_lines (doc_id INTEGER, line_no INTEGER,
                    item_id INTEGER, item_code TEXT, unit TEXT, qty NUMERIC,
                    unit_price NUMERIC, discount_pct NUMERIC DEFAULT 0);
                CREATE TABLE customer_prices (id TEXT PRIMARY KEY, company_id TEXT,
                    party_code TEXT, item_code TEXT, price NUMERIC,
                    is_active INTEGER DEFAULT 1, is_deleted INTEGER DEFAULT 0,
                    created_by TEXT, created_at TEXT DEFAULT (datetime('now')),
                    updated_by TEXT, updated_at TEXT);
                """);
            // Migration 200 itself creates cust_price_hist, maps
            // the deleted Retail tier onto Sale, deletes the six
            // deleted price columns and their price-list rows.
            Exec(MigrationBundleReader.Load(
                    Path.Combine(root, "dba", "mig", "sqlite"))
                .Single(m => m.Id == "200_customer_price_history.sql").Sql);
            Assert.Equal("Sale", Scalar("SELECT price_tier FROM parties WHERE code='CUST1'"));
            Assert.Equal(0L, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM pragma_table_info('items') WHERE name IN " +
                "('price_retail','price_work','price_export','price_online','price_min','price_approved')")));
            Assert.Equal(1L, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM item_price_list")));
            Assert.DoesNotContain("PriceRetail",
                Convert.ToString(Scalar("SELECT units_json FROM items WHERE item_id=42")));

            int Record(long docId)
            {
                using var tx = connection.BeginTransaction();
                var n = CustPriceHist.RecordPostedSalesDoc(
                    connection, tx, "SQLite", docId, "tester");
                tx.Commit();
                return n;
            }

            // Sold at the sale price: nothing recorded.
            Exec("""
                INSERT INTO sales_documents VALUES (1,'CO1','SAL','S-1','2026-12-20',7,'CUST1','Posted',0);
                INSERT INTO sales_document_lines VALUES (1,1,42,'MAT-42','PCS',2,100,0);
                """);
            Assert.Equal(0, Record(1));

            // Sold at 90 instead of 100: recorded + mirrored.
            Exec("""
                INSERT INTO sales_documents VALUES (2,'CO1','POS','P-2','2026-12-21',7,'CUST1','Posted',0);
                INSERT INTO sales_document_lines VALUES (2,1,42,'MAT-42','PCS',3,90,0);
                """);
            Assert.Equal(1, Record(2));
            Assert.Equal(90m, Convert.ToDecimal(Scalar(
                "SELECT price FROM cust_price_hist WHERE doc_id=2")));
            Assert.Equal(100m, Convert.ToDecimal(Scalar(
                "SELECT sale_price FROM cust_price_hist WHERE doc_id=2")));
            Assert.Equal(90m, Convert.ToDecimal(Scalar(
                "SELECT price FROM customer_prices WHERE party_code='CUST1' AND item_code='MAT-42' AND is_active=1")));
            // Idempotent: recording the same document again adds nothing.
            Assert.Equal(0, Record(2));

            // A return writes a compensating entry, history stays.
            Exec("""
                INSERT INTO sales_documents VALUES (3,'CO1','SRT','R-3','2026-12-22',7,'CUST1','Posted',0);
                INSERT INTO sales_document_lines VALUES (3,1,42,'MAT-42','PCS',1,90,0);
                """);
            Assert.Equal(1, Record(3));
            Assert.Equal("Return", Scalar(
                "SELECT entry_kind FROM cust_price_hist WHERE doc_id=3"));

            // Chain reversal of the POS sale: compensating entry and
            // the mirrored customer price is deactivated (no posted
            // sale entry remains), history rows are never deleted.
            Exec("UPDATE sales_documents SET status='Cancelled' WHERE doc_id=2;");
            using (var tx = connection.BeginTransaction())
            {
                Assert.Equal(1, CustPriceHist.RecordReversal(
                    connection, tx, "SQLite", 2, "tester"));
                tx.Commit();
            }
            Assert.Equal(3L, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM cust_price_hist")));
            Assert.Equal(0L, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM customer_prices WHERE is_active=1")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // Bulk reprice engine (Phenix P1 mat_reprice_det, 2026-12-31):
    // expected numbers hand-computed.
    [Fact]
    public void BulkReprice_PercentAmountWinFixed_ExpectedNumbers()
    {
        var rows = new[]
        {
            new RepriceRow("A", "pcs", "sale", 100m, 80m),
            new RepriceRow("B", "pcs", "wholesale", 50m, 40m),
        };
        var pct = BulkReprice.Preview(rows, RepriceMode.Percent, 10m);
        Assert.Equal(110m, pct[0].NewPrice);
        Assert.Equal(55m, pct[1].NewPrice);
        Assert.Equal(10m, pct[0].Delta);
        var amt = BulkReprice.Preview(rows, RepriceMode.Amount, 2.5m);
        Assert.Equal(102.5m, amt[0].NewPrice);
        Assert.Equal(52.5m, amt[1].NewPrice);
        // Win 25% on cost: 80 -> 100, 40 -> 50.
        var win = BulkReprice.Preview(rows, RepriceMode.WinPercentOnCost, 25m);
        Assert.Equal(100m, win[0].NewPrice);
        Assert.Equal(50m, win[1].NewPrice);
        var fix = BulkReprice.Preview(rows, RepriceMode.Fixed, 90m);
        Assert.Equal(90m, fix[0].NewPrice);
        Assert.Equal(90m, fix[1].NewPrice);
    }

    [Fact]
    public void BulkReprice_RoundingAndBelowCostGuard()
    {
        var rows = new[] { new RepriceRow("A", "pcs", "sale", 99.97m, 80m) };
        // +10% = 109.967 -> nearest 0.05 = 109.95.
        var r = BulkReprice.Preview(rows, RepriceMode.Percent, 10m, roundStep: 0.05m);
        Assert.Equal(109.95m, r[0].NewPrice);
        Assert.False(r[0].Blocked);
        // -30% = 69.979 < cost 80: blocked, never applied.
        var down = BulkReprice.Preview(rows, RepriceMode.Percent, -30m);
        Assert.True(down[0].Blocked);
        Assert.Equal("BelowCost", down[0].BlockReason);
        // Guard off is an explicit caller choice.
        var off = BulkReprice.Preview(rows, RepriceMode.Percent, -30m, neverBelowCost: false);
        Assert.False(off[0].Blocked);
        // Negative result always blocked.
        var neg = BulkReprice.Preview(rows, RepriceMode.Amount, -200m, neverBelowCost: false);
        Assert.True(neg[0].Blocked);
        Assert.Equal("NegativePrice", neg[0].BlockReason);
    }

    // Bulk reprice repository (Phenix P1, migration 224): atomic apply
    // writes batch + lines + price history; rollback restores exactly;
    // a manual price change after the batch refuses the rollback.
    [Fact]
    public async System.Threading.Tasks.Task BulkRepriceRepo_ApplyAtomic_RollbackRestores_RefusesAfterManualChange()
    {
        var path = Path.Combine(Path.GetTempPath(), $"shoutech-reprice-{Guid.NewGuid():N}.sqlite3");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={path};"))
            {
                connection.Open();
                void Exec(string sql)
                {
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }
                Exec("""
                    CREATE TABLE companies (company_id TEXT, company_code TEXT);
                    INSERT INTO companies VALUES ('CO1', 'CO1');
                    CREATE TABLE items (item_id INTEGER PRIMARY KEY, company_id TEXT, code TEXT,
                        class_code TEXT, group_code TEXT, price_list NUMERIC, price_wholesale NUMERIC,
                        price_special NUMERIC, price_cost NUMERIC, cost NUMERIC, avg_cost NUMERIC,
                        is_deleted INTEGER DEFAULT 0);
                    INSERT INTO items VALUES (1,'CO1','A','CLS1',NULL,100,90,95,80,80,80,0);
                    INSERT INTO items VALUES (2,'CO1','B','CLS2',NULL,50,45,48,40,40,40,0);
                    CREATE TABLE reprice_batches (id TEXT PRIMARY KEY, company_id TEXT, mode TEXT,
                        value NUMERIC, round_step NUMERIC, price_field TEXT, scope TEXT,
                        status TEXT, applied_by TEXT, applied_at TEXT DEFAULT CURRENT_TIMESTAMP,
                        rolled_back_by TEXT, rolled_back_at TEXT);
                    CREATE TABLE reprice_batch_lines (id TEXT PRIMARY KEY, batch_id TEXT,
                        company_id TEXT, item_id INTEGER, item_code TEXT, price_field TEXT,
                        old_price NUMERIC, new_price NUMERIC);
                    CREATE TABLE spr_price_history (id TEXT, company_id TEXT, source_kind TEXT,
                        source_key TEXT, field_name TEXT, old_value NUMERIC, new_value NUMERIC,
                        actor TEXT, created_at TEXT DEFAULT CURRENT_TIMESTAMP);
                    """);
            }
            var repo = new BulkRepriceRepository("SQLite", $"Data Source={path};");
            // Scope CLS1 only: A 100 -> 110 (+10%); B untouched.
            var preview = await repo.PreviewAsync("CO1", "CLS1", "price_list", RepriceMode.Percent, 10m, 0m);
            Assert.Single(preview);
            Assert.Equal(110m, preview[0].Change.NewPrice);
            var batch = await repo.ApplyAsync("CO1", "CLS1", "price_list", RepriceMode.Percent, 10m, 0m, "tester");
            Assert.NotEqual(Guid.Empty, batch);
            using (var connection = new SqliteConnection($"Data Source={path};"))
            {
                connection.Open();
                object? Scalar(string sql)
                {
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = sql;
                    return cmd.ExecuteScalar();
                }
                Assert.Equal(110m, Convert.ToDecimal(Scalar("SELECT price_list FROM items WHERE item_id=1")));
                Assert.Equal(50m, Convert.ToDecimal(Scalar("SELECT price_list FROM items WHERE item_id=2")));
                Assert.Equal(1L, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM reprice_batches WHERE status='Applied'")));
                Assert.Equal(1L, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM reprice_batch_lines")));
                Assert.Equal(1L, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM spr_price_history WHERE source_key='A' AND old_value=100 AND new_value=110")));
            }
            // Rollback restores 100 and marks the batch.
            Assert.Equal(batch, await repo.RollbackLastAsync("CO1", "tester"));
            // Second apply, then a manual change blocks rollback whole.
            await repo.ApplyAsync("CO1", "CLS1", "price_list", RepriceMode.Percent, 10m, 0m, "tester");
            using (var connection = new SqliteConnection($"Data Source={path};"))
            {
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "UPDATE items SET price_list=999 WHERE item_id=1";
                cmd.ExecuteNonQuery();
            }
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => repo.RollbackLastAsync("CO1", "tester"));
            // Whitelist refuses arbitrary columns.
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => repo.PreviewAsync("CO1", null, "cost", RepriceMode.Percent, 10m, 0m));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // Phenix P1 migration 224 + bulk-reprice ribbon/window guards.
    [Fact]
    public void PhenixP1_Migration224_BothEngines_RibbonWindowPermissionLangs()
    {
        var root = FindRepoRoot();
        foreach (var engine in new[] { "sqlite", "postgresql" })
        {
            var card = File.ReadAllText(Path.Combine(root, "dba", "mig", engine, "card.sql"));
            Assert.Contains("224_phenix_p1_cards.sql", card);
            Assert.Contains("CREATE TABLE IF NOT EXISTS asset_classes", card);
            Assert.Contains("CREATE TABLE IF NOT EXISTS asset_transfers", card);
            Assert.Contains("CREATE TABLE IF NOT EXISTS reprice_batches", card);
            Assert.Contains("sales_rep_id", card);
            Assert.Contains("supervisor_id", card);
        }
        var manifest = File.ReadAllText(Path.Combine(root, "dba", "mig", "checksums.json"));
        Assert.Contains("224_phenix_p1_cards.sql", manifest);
        var ribbon = File.ReadAllText(Path.Combine(root, "app", "Views", "MWin.xaml"));
        Assert.Contains("POS.BulkReprice", ribbon);
        var nav = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "RibbonNav.cs"));
        Assert.Contains("OpenBulkReprice", nav);
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "PriceListWin.cs"));
        Assert.Contains("class BulkRepriceWin", win);
        Assert.Contains("PermCat.Inventory.PriceListUpdate", win);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = File.ReadAllText(Path.Combine(root, "app", "Resources", "Lang", lang + ".json"));
            Assert.Contains("\"BulkReprice\"", json);
            Assert.Contains("\"BulkReprice\":", json);
        }
        // Invoice save resolves the rep FK in both document paths.
        foreach (var file in new[] { "ComDocRepo.cs", "OrdDcR.cs" })
        {
            var src = File.ReadAllText(Path.Combine(root, "src", "Infra", file));
            Assert.Contains("sales_rep_id", src);
            Assert.Contains("SalesRepIdSql", src);
        }
    }
}
