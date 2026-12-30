using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Year-end closing-entry generator (Ultimate family 2 A9,
/// docs/ULTIMATE2_ACCOUNTING_PLAN_2026-12-30.md) on a real migrated
/// SQLite database. Hand-computed seed:
///   Sales 301 credit 7000, COGS 401 debit 2800 (no cost center),
///   Rent 501 debit 600 (CC1) + 400 (CC2).
///   Net profit 7000 - 2800 - 1000 = 3200.
///   Closing lines: Dr 301 7000; Cr 401 2800; Cr 501/CC1 600;
///   Cr 501/CC2 400; retained 2104 Cr 4200 (no center),
///   Dr 600/CC1, Dr 400/CC2. Debit = credit = 8000.
/// A second run is a no-op; a late sale then transfers only the
/// pending 500; after that the year closes through the checked
/// engine. Execution requires Windows (net10.0-windows testhost)
/// like the other migrated-database suites; CI runs it there.
/// </summary>
public class ClosingEntryTests
{
    private const string CompanyCode = "CE1";

    [Fact]
    public async Task PreviewGeneratePendingOnly_ThenYearCloses()
    {
        using var db = await SeededAsync(profit: true);
        var repo = new AccountingStructureRepository("SQLite", db.ConnectionString);
        var yearId = db.ScalarLong("SELECT fiscal_year_id FROM fiscal_years WHERE fiscal_year=2026");

        var preview = await repo.PreviewClosingEntryAsync(yearId);
        Assert.Equal("2104", preview.ClosingAccountCode);
        Assert.Equal(3200m, preview.NetProfit);
        Assert.Equal(7, preview.Lines.Count);
        Assert.Equal(8000m, preview.Lines.Sum(l => l.Debit));
        Assert.Equal(8000m, preview.Lines.Sum(l => l.Credit));
        Assert.Equal(7000m, preview.Lines.Single(l => l.AccountCode == "301").Debit);
        Assert.Equal(600m, preview.Lines.Single(
            l => l.AccountCode == "2104" && l.CostCenter == "CC1").Debit);
        Assert.Equal(4200m, preview.Lines.Single(
            l => l.AccountCode == "2104" && l.CostCenter is null).Credit);
        // Preview posts nothing.
        Assert.Equal(0m, db.ScalarDecimal(
            "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type='YEC'"));

        var result = await repo.GenerateClosingEntryAsync(yearId, "ce-test");
        Assert.True(result.Posted);
        Assert.False(string.IsNullOrWhiteSpace(result.DocumentNumber));
        Assert.Equal(3200m, result.NetProfit);
        Assert.Equal(0m, db.PnlBalance());
        // Retained earnings carries exactly the net profit (credit).
        Assert.Equal(-3200m, db.AccountBalance("2104"));

        // Second run: nothing pending, no zero journal.
        var again = await repo.GenerateClosingEntryAsync(yearId, "ce-test");
        Assert.False(again.Posted);
        Assert.Equal(1m, db.ScalarDecimal(
            "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type='YEC' AND status=1"));

        // Late sale after closing: only the pending balance moves.
        db.Entry("2026-12-30", "SAL",
            ("111", 500m, 0m, null), ("301", 0m, 500m, null));
        var pending = await repo.GenerateClosingEntryAsync(yearId, "ce-test");
        Assert.True(pending.Posted);
        Assert.Equal(500m, pending.NetProfit);
        Assert.Equal(0m, db.PnlBalance());
        Assert.Equal(-3700m, db.AccountBalance("2104"));
        Assert.Equal("YEC-2026-2", db.ScalarText(
            "SELECT MAX(source_doc_no) FROM journal_entries WHERE source_doc_type='YEC'"));

        // Close every period through the checked engine, then the
        // year itself closes (P&L already cleared by the generator).
        foreach (var periodId in db.PeriodIds())
            await repo.ClosePeriodAsync(periodId, "ce-test");
        await repo.CloseFiscalYearAsync(yearId, "ce-test");

        var ex = await Assert.ThrowsAsync<AppError>(
            () => repo.PreviewClosingEntryAsync(yearId));
        Assert.Equal(ErrorCodes.ClosingYearNotOpen, ex.Code);
    }

    [Fact]
    public async Task LossYear_DebitsRetainedEarnings()
    {
        using var db = await SeededAsync(profit: false);
        var repo = new AccountingStructureRepository("SQLite", db.ConnectionString);
        var yearId = db.ScalarLong("SELECT fiscal_year_id FROM fiscal_years WHERE fiscal_year=2026");

        // Sales 1000, rent 1600: net loss 600.
        var preview = await repo.PreviewClosingEntryAsync(yearId);
        Assert.Equal(-600m, preview.NetProfit);
        var result = await repo.GenerateClosingEntryAsync(yearId, "ce-test");
        Assert.True(result.Posted);
        Assert.Equal(0m, db.PnlBalance());
        Assert.Equal(600m, db.AccountBalance("2104"));
    }

    [Fact]
    public async Task InvalidClosingAccount_AndWrongCompany_Refused()
    {
        using var db = await SeededAsync(profit: true);
        var repo = new AccountingStructureRepository("SQLite", db.ConnectionString);
        var yearId = db.ScalarLong("SELECT fiscal_year_id FROM fiscal_years WHERE fiscal_year=2026");

        // A revenue account can never be the closing account.
        var ex = await Assert.ThrowsAsync<AppError>(
            () => repo.GenerateClosingEntryAsync(yearId, "ce-test", "301"));
        Assert.Equal(ErrorCodes.ClosingAccountInvalid, ex.Code);
        Assert.Equal(0m, db.ScalarDecimal(
            "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type='YEC'"));

        var ops = new OperationsRepository("SQLite", db.ConnectionString);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ops.GenerateClosingEntryAsync("OTHER", yearId, "ce-test"));
        var viaOps = await ops.GenerateClosingEntryAsync(CompanyCode, yearId, "ce-test");
        Assert.True(viaOps.Posted);
        Assert.Equal(3200m, viaOps.NetProfit);
    }

    // ------------------------------------------------------------ seed

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public required Guid CompanyId { get; init; }
        public Dictionary<string, Guid> Accounts { get; } = new();
        public string ConnectionString => $"Data Source={DbPath};";
        private int _docNo;

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }

        public void Exec(string sql)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public long ScalarLong(string sql) => (long)ScalarDecimal(sql);

        public decimal ScalarDecimal(string sql)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            var value = cmd.ExecuteScalar();
            return value is null or DBNull
                ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }

        public string ScalarText(string sql)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)
                ?? string.Empty;
        }

        public decimal PnlBalance() => ScalarDecimal("""
            SELECT COALESCE(SUM(COALESCE(l.base_debit,l.debit)
                - COALESCE(l.base_credit,l.credit)),0)
            FROM journal_entries e
            JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id=l.account_id
            WHERE e.status IN (1,2)
              AND a.account_type IN ('REVENUE','EXPENSE')
            """);

        public decimal AccountBalance(string code) => ScalarDecimal($"""
            SELECT COALESCE(SUM(COALESCE(l.base_debit,l.debit)
                - COALESCE(l.base_credit,l.credit)),0)
            FROM journal_entries e
            JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id=l.account_id
            WHERE e.status IN (1,2) AND a.account_code='{code}'
            """);

        public List<Guid> PeriodIds()
        {
            var ids = new List<Guid>();
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT fiscal_period_id FROM fiscal_periods
                ORDER BY start_date
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                ids.Add(Guid.Parse(reader.GetString(0)));
            return ids;
        }

        public void Entry(string date, string kind,
            params (string Code, decimal Debit, decimal Credit, string? Center)[] lines)
        {
            _docNo++;
            var id = Guid.NewGuid();
            Exec($"""
                INSERT INTO journal_entries
                    (journal_entry_id, company_id, entry_date, description,
                     status, document_number, source_doc_type,
                     source_doc_no, currency_code, exchange_rate,
                     created_by, posted_by, fiscal_period_id)
                VALUES ('{id:D}', '{CompanyId:D}', '{date}', 'Seed {kind}',
                        0, 'JRN-{_docNo}', '{kind}', '{kind}-{_docNo}',
                        'KWD', 1, 'ce-test', 'ce-test',
                        (SELECT fp.fiscal_period_id FROM fiscal_periods fp
                         WHERE fp.company_id = '{CompanyId:D}'
                           AND '{date}' BETWEEN fp.start_date AND fp.end_date
                         ORDER BY fp.start_date LIMIT 1));
                """);
            var n = 0;
            foreach (var (code, debit, credit, center) in lines)
            {
                n++;
                var centerSql = center is null ? "NULL" : $"'{center}'";
                Exec($"""
                    INSERT INTO journal_entry_lines
                        (journal_entry_id, line_number, account_id,
                         debit, credit, base_debit, base_credit, cost_center)
                    VALUES ('{id:D}', {n}, '{Accounts[code]:D}',
                            {debit.ToString(CultureInfo.InvariantCulture)},
                            {credit.ToString(CultureInfo.InvariantCulture)},
                            {debit.ToString(CultureInfo.InvariantCulture)},
                            {credit.ToString(CultureInfo.InvariantCulture)},
                            {centerSql});
                    """);
            }
            Exec($"UPDATE journal_entries SET status = 1 WHERE journal_entry_id = '{id:D}';");
        }
    }

    private static async Task<TestDb> SeededAsync(bool profit)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "closing-entry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "ce.db");
        var companyId = Guid.NewGuid();
        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        var db = new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };

        db.Exec($"""
            INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code)
            VALUES ('{companyId:D}', '{CompanyCode}', 'CE Co', 'CE Co', 'KWD');
            """);
        var structure = new AccountingStructureRepository(
            "SQLite", db.ConnectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, "ce-test");

        void Account(string code, string name, string type, string role = "")
        {
            var id = Guid.NewGuid();
            db.Accounts[code] = id;
            db.Exec($"""
                INSERT INTO chart_of_accounts
                    (account_id, company_id, account_code, account_name,
                     name_ar, account_type, parent_account_id,
                     is_postable, is_active, is_deleted, account_role)
                VALUES ('{id:D}', '{companyId:D}', '{code}', '{name}',
                        '{name}', '{type}', NULL, 1, 1, 0, '{role}');
                """);
        }

        Account("111", "Cash", "ASSET");
        Account("2104", "Retained Earnings", "EQUITY", "RETAINED_EARNINGS");
        Account("301", "Sales", "REVENUE", "SALES_REVENUE");
        Account("401", "Cost of Goods Sold", "EXPENSE", "COGS");
        Account("501", "Rent", "EXPENSE");

        foreach (var center in new[] { "CC1", "CC2" })
            db.Exec($"""
                INSERT INTO cost_centers (id, company_id, code, name_en, name_ar)
                VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', '{center}', '{center}', '{center}');
                """);

        if (profit)
        {
            db.Entry("2026-01-10", "SAL",
                ("111", 7000m, 0m, null), ("301", 0m, 7000m, null));
            db.Entry("2026-01-15", "JV",
                ("401", 2800m, 0m, null), ("111", 0m, 2800m, null));
            db.Entry("2026-02-01", "PAY",
                ("501", 600m, 0m, "CC1"), ("111", 0m, 600m, "CC1"));
            db.Entry("2026-02-02", "PAY",
                ("501", 400m, 0m, "CC2"), ("111", 0m, 400m, "CC2"));
        }
        else
        {
            db.Entry("2026-01-10", "SAL",
                ("111", 1000m, 0m, null), ("301", 0m, 1000m, null));
            db.Entry("2026-02-01", "PAY",
                ("501", 1600m, 0m, null), ("111", 0m, 1600m, null));
        }
        return db;
    }
}
