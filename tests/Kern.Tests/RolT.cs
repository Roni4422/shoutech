using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Data rollover to a NEW database (Man 2026-12-26) against a real
/// SQLite source: cards travel in full (item prices/units, customer),
/// account cards without balances, one opening journal voucher with
/// every account balance (P&amp;L closed to retained earnings),
/// opening-goods invoices at cost per warehouse, source unchanged,
/// and drafts / negative stock / existing target refused.
/// </summary>
public sealed class RolT : IDisposable
{
    private const string Company = "C1";
    private static readonly Guid CompanyGuid =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly string _source;
    private readonly string _target;

    public RolT()
    {
        _source = Path.Combine(Path.GetTempPath(), $"shoutech-roll-src-{Guid.NewGuid():N}.db");
        _target = Path.Combine(Path.GetTempPath(), $"shoutech-roll-new-{Guid.NewGuid():N}.db");
        Seed();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _source, _target })
            if (File.Exists(path)) File.Delete(path);
    }

    private void Exec(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static decimal Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull
            ? 0m
            : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static string Text(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private void Seed()
    {
        var g = CompanyGuid.ToString("D");
        Exec(_source, $"""
            CREATE TABLE companies (company_id TEXT, company_code TEXT,
                company_name_ar TEXT, currency_code TEXT,
                fiscal_year_start TEXT, fiscal_year_end TEXT);
            INSERT INTO companies VALUES ('{g}', '{Company}', 'Old Co', 'KWD', '2026-01-01', '2026-12-31');
            CREATE TABLE schema_migrations (id TEXT);
            CREATE TABLE chart_of_accounts (account_id TEXT, company_id TEXT,
                account_code TEXT, account_type TEXT, account_role TEXT);
            INSERT INTO chart_of_accounts VALUES
                ('a-cash', '{g}', '1010', 'ASSET', 'CASH'),
                ('a-inv', '{g}', '1203', 'ASSET', 'INVENTORY'),
                ('a-rec', '{g}', '1201', 'ASSET', 'RECEIVABLE'),
                ('a-pay', '{g}', '2010', 'LIABILITY', 'PAYABLE'),
                ('a-ret', '{g}', '2104', 'EQUITY', 'RETAINED_EARNINGS'),
                ('a-sales', '{g}', '4010', 'REVENUE', 'SALES_REVENUE'),
                ('a-rent', '{g}', '5010', 'EXPENSE', 'RENT');
            CREATE TABLE journal_entries (journal_entry_id TEXT, company_id TEXT,
                entry_date TEXT, description TEXT, status INTEGER, created_by TEXT,
                posted_by TEXT, posted_at TEXT, document_number TEXT,
                source_doc_type TEXT, currency_code TEXT, exchange_rate REAL);
            CREATE TABLE journal_entry_lines (line_id INTEGER PRIMARY KEY,
                journal_entry_id TEXT, line_number INTEGER, account_id TEXT,
                debit REAL, credit REAL, base_debit REAL, base_credit REAL,
                currency_code TEXT, exchange_rate REAL, note TEXT);
            INSERT INTO journal_entries VALUES
                ('e1', '{g}', '2026-06-01', 'Year activity', 1, 'u1', 'u1', NULL, 'JV-9', 'JV', 'KWD', 1);
            INSERT INTO journal_entry_lines
                (journal_entry_id, line_number, account_id, debit, credit, base_debit, base_credit)
            VALUES
                ('e1', 1, 'a-cash', 1000, 0, 1000, 0),
                ('e1', 2, 'a-inv', 300, 0, 300, 0),
                ('e1', 3, 'a-rec', 200, 0, 200, 0),
                ('e1', 4, 'a-pay', 0, 400, 0, 400),
                ('e1', 5, 'a-ret', 0, 500, 0, 500),
                ('e1', 6, 'a-sales', 0, 800, 0, 800),
                ('e1', 7, 'a-rent', 200, 0, 200, 0);
            CREATE TABLE sales_documents (doc_id INTEGER PRIMARY KEY,
                company_id TEXT, doc_date TEXT, status TEXT);
            CREATE TABLE purchase_documents (doc_id INTEGER PRIMARY KEY,
                company_id TEXT, doc_kind TEXT, doc_no TEXT, doc_date TEXT,
                warehouse_id INTEGER, currency_code TEXT, exchange_rate REAL,
                subtotal REAL, discount_amount REAL, tax_amount REAL,
                grand_total REAL, paid_amount REAL, status TEXT, notes TEXT,
                created_by TEXT, posted_by TEXT, posted_at TEXT,
                journal_doc_no TEXT, is_deleted INTEGER);
            CREATE TABLE purchase_document_lines (line_id INTEGER PRIMARY KEY,
                doc_id INTEGER, line_no INTEGER, item_id INTEGER, item_code TEXT,
                description TEXT, unit TEXT, qty REAL, unit_price REAL,
                discount_pct REAL, tax_rate REAL, line_subtotal REAL,
                line_tax REAL, line_total REAL, warehouse_id INTEGER);
            CREATE TABLE warehouses (warehouse_id INTEGER PRIMARY KEY,
                company_id TEXT, warehouse_code TEXT, warehouse_name_ar TEXT);
            INSERT INTO warehouses VALUES (1, '{Company}', 'W1', 'Main'), (2, '{Company}', 'W2', 'Second');
            CREATE TABLE items (item_id INTEGER PRIMARY KEY, company_id TEXT,
                code TEXT, name_ar TEXT, name_en TEXT, default_unit TEXT,
                unit1 TEXT, is_service INTEGER, is_stocked INTEGER,
                is_deleted INTEGER, cost_method TEXT, standard_cost REAL,
                last_purchase_cost REAL, avg_cost REAL, allow_negative INTEGER,
                has_batch INTEGER, has_lot INTEGER, has_serial INTEGER,
                has_expiry INTEGER, removal_strategy TEXT, shelf_life_days INTEGER,
                alert_before_expiry_days INTEGER, item_type TEXT,
                price_cost REAL, qty_on_hand REAL, units_json TEXT);
            INSERT INTO items VALUES
                (1, '{Company}', 'IT1', 'Item One', 'Item One', 'Piece', 'Piece',
                 0, 1, 0, 'AVERAGE', 0, 25, 30, 0, 0, 0, 0, 0, '', 0, 0, 'Stock',
                 30, 10, 'Piece|Factor=1|PriceSale=100|PricePurchase=40|PriceCost=30'),
                (2, '{Company}', 'SV1', 'Delivery', 'Delivery', 'Trip', 'Trip',
                 1, 0, 0, 'AVERAGE', 0, 0, 0, 0, 0, 0, 0, 0, '', 0, 0, 'Service',
                 0, 0, '[]');
            CREATE TABLE item_stock_balances (stock_balance_id INTEGER PRIMARY KEY,
                company_id TEXT, warehouse_id INTEGER, item_id INTEGER,
                available_qty REAL, reserved_qty REAL, average_cost REAL,
                last_cost REAL, stock_value REAL, last_updated TEXT, is_deleted INTEGER);
            INSERT INTO item_stock_balances VALUES
                (1, '{Company}', 1, 1, 6, 0, 30, 30, 180, NULL, 0),
                (2, '{Company}', 2, 1, 4, 0, 30, 30, 120, NULL, 0);
            CREATE TABLE item_stock_movements (stock_movement_id INTEGER PRIMARY KEY,
                company_id TEXT, warehouse_id INTEGER, item_id INTEGER,
                movement_date TEXT, movement_type TEXT, document_no TEXT,
                qty_in REAL, qty_out REAL, unit_cost REAL, note TEXT,
                balance_qty_after REAL, valuation_rate REAL, stock_value_after REAL,
                cost_amount REAL, valuation_method TEXT,
                source_document_line_id INTEGER, original_source_document_line_id INTEGER,
                is_deleted INTEGER DEFAULT 0);
            CREATE TABLE stock_cost_layers (layer_id INTEGER PRIMARY KEY,
                company_id TEXT, warehouse_id INTEGER, item_id INTEGER,
                source_movement_id INTEGER, layer_date TEXT, qty_in REAL,
                qty_remaining REAL, unit_cost REAL, is_open INTEGER);
            CREATE TABLE parties (party_id INTEGER PRIMARY KEY, company_id TEXT,
                name_ar TEXT, opening_balance_amount REAL,
                opening_balance_date TEXT, opening_journal_id TEXT);
            INSERT INTO parties VALUES (1, '{Company}', 'Customer X', 200, '2026-01-01', 'e0');
            CREATE TABLE fiscal_years (fiscal_year_id INTEGER PRIMARY KEY,
                company_id TEXT, fiscal_year INTEGER, database_name TEXT,
                start_date TEXT, end_date TEXT, is_current INTEGER, is_closed INTEGER);
            INSERT INTO fiscal_years VALUES (1, '{g}', 2026, '{Company}', '2026-01-01', '2026-12-31', 1, 0);
            CREATE TABLE fiscal_periods (fiscal_period_id TEXT, company_id TEXT,
                fiscal_year_id INTEGER, period_number INTEGER, period_name TEXT,
                start_date TEXT, end_date TEXT, status TEXT);
            CREATE TABLE currencies (id TEXT PRIMARY KEY, company_id TEXT, code TEXT,
                name_en TEXT, name_ar TEXT, symbol TEXT, fraction_name TEXT,
                is_active INTEGER, is_deleted INTEGER DEFAULT 0, created_by TEXT);
            INSERT INTO currencies VALUES ('cur1', '{Company}', 'KWD', 'Kuwaiti Dinar', '', '', '', 1, 0, 'u1');
            CREATE TABLE currency_rates (id TEXT PRIMARY KEY, company_id TEXT,
                currency_code TEXT, rate_date TEXT, rate REAL, created_by TEXT);
            CREATE TABLE company_options (company_id TEXT, default_currency_code TEXT);
            INSERT INTO company_options VALUES ('{Company}', 'SAR');
            CREATE TABLE security_audit_log (security_audit_id INTEGER PRIMARY KEY,
                company_id TEXT, user_id TEXT, username TEXT, event_type TEXT,
                details TEXT, occurred_at TEXT DEFAULT CURRENT_TIMESTAMP);
            """);
    }

    private OperationsRepository Repo() => new("SQLite", $"Data Source={_source}");

    [Fact]
    public async Task Rollover_CardsFull_OpeningJournalAndGoodsAtCost_SourceUnchanged()
    {
        var result = await Repo().RolloverToNewDatabaseAsync(
            Company, "u1", $"Data Source={_target}",
            new DateOnly(2027, 1, 1), "C2", "New Co");

        // Profit 600 (sales 800 - rent 200) closes into retained:
        // 500 + 600 = 1100 credit. Debit cash/inv/rec = 1500,
        // credit pay/retained = 400 + 1100 = 1500.
        Assert.Equal(5, result.OpeningJournalLines);
        Assert.Equal(1500m, result.OpeningDebit);
        Assert.Equal(1500m, result.OpeningCredit);
        Assert.Equal(600m, result.ClosedProfitLoss);
        Assert.Equal(2, result.OpeningStockDocuments);
        Assert.Equal(2, result.OpeningStockLines);
        Assert.Equal(300m, result.StockValue);
        Assert.Equal(300m, result.InventoryAccountBalance);
        Assert.Equal(0m, result.StockGlDifference);

        // New database: one posted opening journal, balanced, no
        // revenue/expense lines, retained carries the closed profit.
        Assert.Equal(1m, Scalar(_target,
            "SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND document_number = 'JV-1'"));
        Assert.Equal(1100m, Scalar(_target, """
            SELECT credit FROM journal_entry_lines l
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE a.account_code = '2104'
            """));
        Assert.Equal(0m, Scalar(_target, """
            SELECT COUNT(*) FROM journal_entry_lines l
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE a.account_type IN ('REVENUE', 'EXPENSE')
            """));

        // Opening goods: one OPN invoice per warehouse at cost 30,
        // no journal number; stock balances recreated.
        Assert.Equal(2m, Scalar(_target,
            "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind = 'OPN' AND status = 'Posted' AND journal_doc_no = ''"));
        Assert.Equal(30m, Scalar(_target,
            "SELECT MIN(unit_price) FROM purchase_document_lines"));
        Assert.Equal(10m, Scalar(_target,
            "SELECT SUM(available_qty) FROM item_stock_balances WHERE company_id = 'C2'"));
        Assert.Equal(300m, Scalar(_target,
            "SELECT SUM(stock_value) FROM item_stock_balances WHERE company_id = 'C2'"));

        // Cards full: item prices/units unchanged, customer kept,
        // party opening balance cleared, company renamed.
        Assert.Equal(30m, Scalar(_target,
            "SELECT price_cost FROM items WHERE code = 'IT1'"));
        Assert.Contains("PriceSale=100", Text(_target,
            "SELECT units_json FROM items WHERE code = 'IT1'"));
        Assert.Equal(1m, Scalar(_target,
            "SELECT COUNT(*) FROM parties WHERE name_ar = 'Customer X' AND opening_balance_amount = 0 AND opening_journal_id IS NULL"));
        Assert.Equal("C2", Text(_target, "SELECT company_code FROM companies"));
        Assert.Equal(2027m, Scalar(_target,
            "SELECT fiscal_year FROM fiscal_years WHERE is_current = 1"));
        Assert.Equal(12m, Scalar(_target, "SELECT COUNT(*) FROM fiscal_periods"));

        // Currency travels complete (Man 2026-12-30, 2.11): company
        // KWD, definition with symbol/fraction filled, rate 1 at
        // opening, opening journal + goods in KWD, the competing
        // SAR company-option bound to KWD, no SAR seed anywhere.
        Assert.Equal("KWD", Text(_target, "SELECT currency_code FROM companies"));
        Assert.Equal(1m, Scalar(_target,
            "SELECT COUNT(*) FROM currencies WHERE company_id = 'C2' AND code = 'KWD' AND symbol <> '' AND fraction_name <> ''"));
        Assert.Equal(1m, Scalar(_target,
            "SELECT COUNT(*) FROM currency_rates WHERE company_id = 'C2' AND currency_code = 'KWD' AND rate = 1 AND rate_date = '2027-01-01'"));
        Assert.Equal("KWD", Text(_target,
            "SELECT currency_code FROM journal_entries WHERE document_number = 'JV-1'"));
        Assert.Equal(0m, Scalar(_target,
            "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind = 'OPN' AND currency_code <> 'KWD'"));
        Assert.Equal("KWD", Text(_target,
            "SELECT default_currency_code FROM company_options"));
        Assert.Equal(0m, Scalar(_target,
            "SELECT COUNT(*) FROM currencies WHERE code = 'SAR'"));

        // Source unchanged: history and balances still there.
        Assert.Equal(7m, Scalar(_source, "SELECT COUNT(*) FROM journal_entry_lines"));
        Assert.Equal(200m, Scalar(_source,
            "SELECT opening_balance_amount FROM parties WHERE party_id = 1"));
        Assert.Equal(Company, Text(_source, "SELECT company_code FROM companies"));
    }

    [Fact]
    public async Task Rollover_BlankCompanyCurrency_FailsClosed_NoTarget()
    {
        Exec(_source, "UPDATE companies SET currency_code = '';");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repo().RolloverToNewDatabaseAsync(Company, "u1",
                $"Data Source={_target}", new DateOnly(2027, 1, 1), "C2", "New Co"));
        Assert.False(File.Exists(_target));
    }

    [Fact]
    public async Task Rollover_RefusesDraftsNegativeStockAndExistingTarget()
    {
        Exec(_source, $"""
            INSERT INTO journal_entries VALUES
                ('e2', '{CompanyGuid:D}', '2026-07-01', 'Draft', 0, 'u1', NULL, NULL, 'JV-10', 'JV', 'KWD', 1);
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repo().RolloverToNewDatabaseAsync(Company, "u1",
                $"Data Source={_target}", new DateOnly(2027, 1, 1), "C2", "New Co"));
        Assert.False(File.Exists(_target));

        Exec(_source, """
            DELETE FROM journal_entries WHERE journal_entry_id = 'e2';
            UPDATE item_stock_balances SET available_qty = -1 WHERE stock_balance_id = 1;
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repo().RolloverToNewDatabaseAsync(Company, "u1",
                $"Data Source={_target}", new DateOnly(2027, 1, 1), "C2", "New Co"));
        Assert.False(File.Exists(_target));

        Exec(_source, "UPDATE item_stock_balances SET available_qty = 6 WHERE stock_balance_id = 1;");
        File.WriteAllText(_target, "occupied");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Repo().RolloverToNewDatabaseAsync(Company, "u1",
                $"Data Source={_target}", new DateOnly(2027, 1, 1), "C2", "New Co"));
        Assert.Equal("occupied", File.ReadAllText(_target));
    }
}
