using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Year-end closing integrity (accounting tie-out stage,
/// 2026-12-25): revenue/expense must be cleared CUMULATIVELY to
/// the year end — an unclosed prior year must not slip through a
/// current-year close whose own P&amp;L is zero — and the posted
/// journal balance check runs on BASE amounts and catches a
/// posted entry with no lines. Runs on Linux (DatabaseOnly)
/// against real SQLite through AccountingStructureRepository.
/// </summary>
public class YearCloseTieOutTests : IDisposable
{
    private readonly string _path;
    private readonly Guid _company = Guid.NewGuid();
    private readonly Guid _cash = Guid.NewGuid();
    private readonly Guid _revenue = Guid.NewGuid();
    private readonly Guid _retained = Guid.NewGuid();
    private readonly Guid _expense = Guid.NewGuid();
    private readonly AccountingStructureRepository _repo;

    public YearCloseTieOutTests()
    {
        _path = Path.Combine(Path.GetTempPath(),
            $"shoutech-yrclose-{Guid.NewGuid():N}.db");
        _repo = new AccountingStructureRepository(
            "SQLite", $"Data Source={_path}");
        Exec("""
            CREATE TABLE companies (company_id TEXT PRIMARY KEY,
                company_code TEXT NOT NULL, currency_code TEXT);
            CREATE TABLE fiscal_years (fiscal_year_id INTEGER PRIMARY KEY,
                company_id TEXT NOT NULL, fiscal_year INTEGER NOT NULL,
                start_date TEXT NOT NULL, end_date TEXT NOT NULL,
                is_current INTEGER NOT NULL DEFAULT 0,
                is_closed INTEGER NOT NULL DEFAULT 0,
                closed_by TEXT, closed_at TEXT);
            CREATE TABLE fiscal_periods (fiscal_period_id TEXT PRIMARY KEY,
                company_id TEXT NOT NULL, fiscal_year_id INTEGER NOT NULL,
                period_number INTEGER NOT NULL, period_name TEXT NOT NULL,
                start_date TEXT NOT NULL, end_date TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT 'OPEN',
                closed_by TEXT, closed_at TEXT);
            CREATE TABLE chart_of_accounts (account_id TEXT PRIMARY KEY,
                company_id TEXT NOT NULL, account_code TEXT NOT NULL,
                account_name TEXT NOT NULL, account_type TEXT NOT NULL,
                is_postable INTEGER NOT NULL DEFAULT 1,
                is_active INTEGER NOT NULL DEFAULT 1,
                is_deleted INTEGER NOT NULL DEFAULT 0,
                account_role TEXT,
                cost_required INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE journal_entries (journal_entry_id TEXT PRIMARY KEY,
                company_id TEXT NOT NULL, entry_date TEXT NOT NULL,
                description TEXT NOT NULL, status INTEGER NOT NULL DEFAULT 0,
                document_number TEXT, fiscal_period_id TEXT,
                created_by TEXT NOT NULL DEFAULT 'u1',
                posted_by TEXT, posted_at TEXT, reversal_of_entry_id TEXT,
                reference_number TEXT, currency_code TEXT,
                exchange_rate NUMERIC, source_doc_type TEXT,
                source_doc_id TEXT, source_doc_no TEXT,
                base_currency_code TEXT);
            CREATE TABLE journal_entry_lines (
                journal_entry_line_id INTEGER PRIMARY KEY AUTOINCREMENT,
                journal_entry_id TEXT NOT NULL, line_number INTEGER NOT NULL,
                account_id TEXT NOT NULL,
                debit NUMERIC NOT NULL DEFAULT 0,
                credit NUMERIC NOT NULL DEFAULT 0,
                base_debit NUMERIC, base_credit NUMERIC,
                cost_center TEXT, note TEXT, exchange_rate NUMERIC);
            CREATE TABLE fiscal_period_number_sequences (
                company_id TEXT NOT NULL, series_key TEXT NOT NULL,
                fiscal_period_id TEXT NOT NULL,
                last_value INTEGER NOT NULL,
                PRIMARY KEY (company_id, series_key, fiscal_period_id));
            CREATE TABLE journal_line_cost_splits (id TEXT PRIMARY KEY, company_id TEXT NOT NULL, journal_entry_id TEXT NOT NULL, line_number INTEGER NOT NULL, cost_center_id TEXT NOT NULL, cost_center_code TEXT NOT NULL, percentage REAL NOT NULL, debit_amount NUMERIC NOT NULL DEFAULT 0, credit_amount NUMERIC NOT NULL DEFAULT 0, created_at TEXT);
            CREATE TABLE journal_audit_events (
                journal_audit_event_id INTEGER PRIMARY KEY AUTOINCREMENT,
                journal_entry_id TEXT NOT NULL, event_type INTEGER NOT NULL,
                actor TEXT NOT NULL, details TEXT);
            """);
        Exec($"""
            INSERT INTO companies VALUES ('{_company:D}', 'YC9', 'KWD');
            INSERT INTO fiscal_years VALUES
                (1, '{_company:D}', 2025, '2025-01-01', '2025-12-31', 0, 0, NULL, NULL),
                (2, '{_company:D}', 2026, '2026-01-01', '2026-12-31', 1, 0, NULL, NULL);
            INSERT INTO chart_of_accounts VALUES
                ('{_cash:D}', '{_company:D}', '111', 'Cash', 'ASSET', 1, 1, 0, NULL, 0),
                ('{_revenue:D}', '{_company:D}', '301', 'Sales', 'REVENUE', 1, 1, 0, 'SALES_REVENUE', 0),
                ('{_retained:D}', '{_company:D}', '2104', 'Retained', 'EQUITY', 1, 1, 0, 'RETAINED_EARNINGS', 0),
                ('{_expense:D}', '{_company:D}', '501', 'Rent', 'EXPENSE', 1, 1, 0, NULL, 0);
            """);
        for (var year = 2025; year <= 2026; year++)
            for (var month = 1; month <= 12; month++)
            {
                var start = new DateOnly(year, month, 1);
                Exec($"""
                    INSERT INTO fiscal_periods VALUES
                        ('{Guid.NewGuid():D}', '{_company:D}', {year - 2024},
                         {month}, '{year:D4}-{month:D2}',
                         '{start:yyyy-MM-dd}',
                         '{start.AddMonths(1).AddDays(-1):yyyy-MM-dd}',
                         'CLOSED', 'u1', NULL);
                    """);
            }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_path))
            File.Delete(_path);
    }

    private void Entry(string date, int status,
        params (Guid Account, decimal Debit, decimal Credit,
            decimal? BaseDebit, decimal? BaseCredit)[] lines)
    {
        var id = Guid.NewGuid();
        Exec($"""
            INSERT INTO journal_entries
                (journal_entry_id, company_id, entry_date, description, status)
            VALUES ('{id:D}', '{_company:D}', '{date}', 'Entry', {status});
            """);
        var n = 0;
        foreach (var (account, debit, credit, baseDebit, baseCredit) in lines)
        {
            n++;
            string Num(decimal? v) => v is null
                ? "NULL" : v.Value.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
            Exec($"""
                INSERT INTO journal_entry_lines
                    (journal_entry_id, line_number, account_id,
                     debit, credit, base_debit, base_credit)
                VALUES ('{id:D}', {n}, '{account:D}',
                        {Num(debit)}, {Num(credit)},
                        {Num(baseDebit)}, {Num(baseCredit)});
                """);
        }
    }

    [Fact]
    public async Task PriorYearUnclosedProfit_BlocksCurrentYearClose()
    {
        // 2025 sale never closed; 2026 itself has no P&L movement.
        Entry("2025-06-15", 1,
            (_cash, 700m, 0m, null, null),
            (_revenue, 0m, 700m, null, null));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repo.CloseFiscalYearAsync(2, "u1"));
        Assert.Contains("revenue/expense", ex.Message);

        // Closing entry in 2026 clearing the cumulative balance
        // into retained earnings lets the year close.
        Entry("2026-12-31", 1,
            (_revenue, 700m, 0m, null, null),
            (_retained, 0m, 700m, null, null));
        await _repo.CloseFiscalYearAsync(2, "u1");
    }

    [Fact]
    public async Task GenerateClosingEntry_ClearsCumulativePnlToRetained()
    {
        // 2025 sale 700 unclosed + 2026 rent 200: cumulative profit
        // 500. December 2026 stays OPEN for the closing journal.
        Exec("UPDATE fiscal_periods SET status='OPEN' WHERE period_name='2026-12';");
        Entry("2025-06-15", 1,
            (_cash, 700m, 0m, null, null),
            (_revenue, 0m, 700m, null, null));
        Entry("2026-03-01", 1,
            (_expense, 200m, 0m, null, null),
            (_cash, 0m, 200m, null, null));

        var result = await _repo.GenerateClosingEntryAsync(2, "u1");
        Assert.Equal(500m, result.NetProfit);
        Assert.Equal(3, result.Lines);
        Assert.Equal("2104", result.RetainedEarningsCode);
        Assert.StartsWith("JRN-", result.DocumentNumber);

        // P&L zero, retained credited 500, entry dated year end.
        Assert.Equal(0m, Scalar(
            "SELECT COALESCE(SUM(l.debit-l.credit),0) FROM journal_entry_lines l " +
            "JOIN chart_of_accounts a ON a.account_id=l.account_id " +
            "JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id " +
            "WHERE a.account_type IN ('REVENUE','EXPENSE') AND e.status IN (1,2)"));
        Assert.Equal(-500m, Scalar(
            $"SELECT COALESCE(SUM(debit-credit),0) FROM journal_entry_lines WHERE account_id='{_retained:D}'"));
        Assert.Equal("2026-12-31", ScalarText(
            "SELECT entry_date FROM journal_entries WHERE source_doc_type='CLS'"));

        // Second generation refuses: nothing left to close.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repo.GenerateClosingEntryAsync(2, "u1"));
        Assert.Contains("already zero", ex.Message);

        // Sequence completes: close December, then the year.
        Exec("UPDATE fiscal_periods SET status='CLOSED' WHERE period_name='2026-12';");
        await _repo.CloseFiscalYearAsync(2, "u1");
    }

    [Fact]
    public async Task BaseUnbalancedPostedEntry_BlocksClose()
    {
        // Balanced at face value, unbalanced in base currency.
        Entry("2026-03-10", 1,
            (_cash, 100m, 0m, 300m, 0m),
            (_retained, 0m, 100m, 0m, 290m));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repo.CloseFiscalYearAsync(2, "u1"));
        Assert.Contains("unbalanced", ex.Message);
    }

    [Fact]
    public async Task PostedEntryWithoutLines_BlocksClose()
    {
        Entry("2026-03-10", 1);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repo.CloseFiscalYearAsync(2, "u1"));
        Assert.Contains("unbalanced", ex.Message);
    }

    private decimal Scalar(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToDecimal(cmd.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private string ScalarText(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private void Exec(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
