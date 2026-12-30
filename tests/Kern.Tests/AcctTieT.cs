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
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Accounting tie-outs on a realistic seeded database (stage:
/// accounting &amp; reports, 2026-12-25). One chart with parents,
/// postable parents carrying direct postings, opening balances,
/// credit/cash sales, COGS, purchases, vouchers (RCV/PAY series),
/// a draft and a reversed pair. Every number below is computed
/// by hand from the seed and asserted against the real report
/// queries:
///   Cash 111: opening 10000 +2000 cash sale -600 rent (PAY)
///             +3000 receipt (RCV) -100 operating = 14300.
///             Gross period debit 5400 (2000+3000+400 reversed
///             original), credit 1100 (600+100+400 reversal):
///             posted basis is status 1+2, so the reversed pair
///             shows gross on both sides and nets to zero.
///   Receivables 113: 5000 credit sale -3000 receipt = 2000.
///   Inventory 121: 4000 purchase -2800 COGS = 1200.
///   Current Assets 11 (postable parent, own 500) rolled:
///             500 + 14300 + 0 bank + 2000 = 16800.
///   Assets own total 18000 = payables 4000 + capital 10500
///             + earnings (7000-2800-600-100=3500).
/// Execution requires Windows (net10.0-windows testhost); the
/// year-close half runs on Linux in YrCloseT (DatabaseOnly).
/// </summary>
public class AccountingTieOutTests
{
    private const string CompanyCode = "AT1";
    private static readonly DateTime From = new(2026, 1, 1);
    private static readonly DateTime To = new(2026, 2, 28);

    [Fact]
    public async Task Ledger_ExactAccount_OpeningMovementClosing_TiesToTrialBalance()
    {
        using var db = await SeededAsync();

        // Exact code 111: never 11/112 by substring.
        var ledger = await RptQuery.GeneralLedgerAsync(From, To,
            new GlFlt(Account: "111", IncludeChildren: false, Limit: 0),
            CancellationToken.None);
        var lines = ledger
            .Where(r => ((string)r["EntryId"]!).Length > 0).ToList();
        Assert.All(lines, r => Assert.Equal("111", (string)r["AccountCode"]!));
        // Cash sale, PAY, RCV, operating, reversed original and
        // its compensating reversal; the 999 draft is excluded.
        Assert.Equal(6, lines.Count);
        Assert.Equal(10000m, Dec(lines[0]["Opening"]));
        // Gross includes BOTH legs of the reversed 400 pair
        // (status 1 Posted + 2 Reversed original): debit
        // 2000+3000+400, credit 600+100+400, net +4300.
        Assert.Equal(5400m, lines.Sum(r => Dec(r["Debit"])));
        Assert.Equal(1100m, lines.Sum(r => Dec(r["Credit"])));
        var closing = Dec(lines[0]["Opening"])
            + lines.Sum(r => Dec(r["Debit"]) - Dec(r["Credit"]));
        Assert.Equal(14300m, closing);

        var tb = await RptQuery.TrialBalanceAsync(From, To,
            new TbFlt(), CancellationToken.None);
        var cash = tb.Single(r => (string)r["Code"]! == "111");
        Assert.Equal(10000m, Dec(cash["Opening"]));
        Assert.Equal(5400m, Dec(cash["Debit"]));
        Assert.Equal(1100m, Dec(cash["Credit"]));
        Assert.Equal(closing, Dec(cash["Balance"]));
        Assert.Equal(3m, Dec(cash["AccountLevel"]));

        // Leaf split balances: own debit balances = own credit.
        var own = tb.Select(r => Dec(r["Balance"])).ToList();
        Assert.Equal(own.Where(b => b > 0m).Sum(),
            -own.Where(b => b < 0m).Sum());
        // Postable parent carries its OWN posting in the query.
        var parent = tb.Single(r => (string)r["Code"]! == "11");
        Assert.Equal(500m, Dec(parent["Debit"]));
        Assert.Equal(1m, Dec(parent["HasChildren"]));
    }

    [Fact]
    public async Task AccountBalances_RollUpRootAndLeafSplit()
    {
        using var db = await SeededAsync();

        var all = await RptQuery.AccountBalancesAsync(From, To,
            new AccBalFlt(), CancellationToken.None);
        var current = all.Single(r => (string)r["Code"]! == "11");
        Assert.Equal(16800m, Dec(current["Balance"]));
        Assert.Equal(500m, Dec(current["OwnBalance"]));

        // Level-3 display hides the parent: children become
        // roots and their Tot* split still ties (cash 14300).
        var level3 = await RptQuery.AccountBalancesAsync(From, To,
            new AccBalFlt(Level: 3), CancellationToken.None);
        var cash = level3.Single(r => (string)r["Code"]! == "111");
        Assert.Equal(1m, Dec(cash["IsRoot"]));
        Assert.Equal(14300m, Dec(cash["TotDebitBalance"]));
        Assert.Equal(0m, Dec(cash["TotCreditBalance"]));
        var roots = level3.Where(r => Dec(r["IsRoot"]) == 1m).ToList();
        Assert.Equal(
            roots.Sum(r => Dec(r["Balance"])),
            roots.Sum(r => Dec(r["TotDebitBalance"])
                           - Dec(r["TotCreditBalance"])));
    }

    [Fact]
    public async Task FinalAccounts_PreviousPeriod_AndBranchScope()
    {
        using var db = await SeededAsync();

        var q1 = await RptQuery.FinalAccountsAsync(
            new DateTime(2026, 1, 1), new DateTime(2026, 3, 31),
            new FinalFlt(), CancellationToken.None);
        var sales = q1.Single(r => (string)r["Code"]! == "301");
        // Reversed pair nets to zero; draft excluded.
        Assert.Equal(-7000m, Dec(sales["Debit"]) - Dec(sales["Credit"]));
        var cash = q1.Single(r => (string)r["Code"]! == "111");
        Assert.Equal(10000m, Dec(cash["Opening"]));
        Assert.Equal(14300m, Dec(cash["Closing"]));
        // Previous equal-length period carries the opening entry.
        Assert.Equal(10000m, Dec(cash["PrevDebit"]));
        Assert.Equal(10000m, Dec(cash["PrevClosing"]));
        Assert.Equal(14300m, Dec(cash["CumBalance"]));

        // Branch BR1 resolves through cost center CC1 (rent
        // only); unassigned lines must not leak into the branch.
        var branch = await RptQuery.FinalAccountsAsync(
            new DateTime(2026, 1, 1), new DateTime(2026, 3, 31),
            new FinalFlt(Branch: "BR1"), CancellationToken.None);
        var rent = branch.Single(r => (string)r["Code"]! == "501");
        Assert.Equal(600m, Dec(rent["Debit"]) - Dec(rent["Credit"]));
        var branchCash = branch.Single(r => (string)r["Code"]! == "111");
        Assert.Equal(-600m,
            Dec(branchCash["Debit"]) - Dec(branchCash["Credit"]));
        var branchSales = branch.Single(r => (string)r["Code"]! == "301");
        Assert.Equal(0m,
            Dec(branchSales["Debit"]) - Dec(branchSales["Credit"]));
    }

    [Fact]
    public async Task IncomeStatement_AndBalanceSheet_TieOut()
    {
        using var db = await SeededAsync();

        var pl = await RptQuery.IncomeStatementAsync(From, To,
            CancellationToken.None);
        Assert.Equal(7000m,
            Dec(pl.Single(r => (string)r["Code"]! == "301")["Amount"]));
        Assert.Equal(2800m,
            Dec(pl.Single(r => (string)r["Code"]! == "401")["Amount"]));
        // Postable parent 50 direct posting is not dropped.
        Assert.Equal(100m,
            Dec(pl.Single(r => (string)r["Code"]! == "50")["Amount"]));
        Assert.Equal(600m,
            Dec(pl.Single(r => (string)r["Code"]! == "501")["Amount"]));

        var bs = await RptQuery.BalanceSheetAsync(To,
            CancellationToken.None);
        decimal SumType(string type) => bs
            .Where(r => (string)r["Type"]! == type)
            .Sum(r => Dec(r["Amount"]));
        Assert.Equal(18000m, SumType("ASSET"));
        Assert.Equal(4000m, SumType("LIABILITY"));
        // Equity incl. current earnings row.
        Assert.Equal(14000m, SumType("EQUITY"));
        Assert.Equal(SumType("ASSET"),
            SumType("LIABILITY") + SumType("EQUITY"));
    }

    [Fact]
    public async Task Ledger_SourceFamilies_VouchersAreRcvPay()
    {
        using var db = await SeededAsync();

        var vouchers = await RptQuery.GeneralLedgerAsync(From, To,
            new GlFlt(Account: "111", IncludeChildren: false, Limit: 0,
                SrcSales: false, SrcPurchases: false, SrcCheques: false,
                SrcManual: false),
            CancellationToken.None);
        var vLines = vouchers
            .Where(r => ((string)r["EntryId"]!).Length > 0).ToList();
        Assert.Equal(2, vLines.Count);
        Assert.Equal(3000m, vLines.Sum(r => Dec(r["Debit"])));
        Assert.Equal(600m, vLines.Sum(r => Dec(r["Credit"])));

        var manual = await RptQuery.GeneralLedgerAsync(From, To,
            new GlFlt(Account: "111", IncludeChildren: false, Limit: 0,
                SrcSales: false, SrcPurchases: false, SrcVouchers: false,
                SrcCheques: false),
            CancellationToken.None);
        var mLines = manual
            .Where(r => ((string)r["EntryId"]!).Length > 0).ToList();
        Assert.Single(mLines);
        Assert.Equal(100m, Dec(mLines[0]["Credit"]));
    }

    [Fact]
    public async Task GeneralJournal_EveryVoucher_BalancedEntries()
    {
        using var db = await SeededAsync();

        var journal = await RptQuery.GeneralJournalAsync(From, To,
            new JrFlt(Limit: 0), CancellationToken.None);
        Assert.NotEmpty(journal);
        Assert.All(journal, r => Assert.Equal(0m, Dec(r["EntryDiff"])));
        // Default status All: the draft voucher is visible.
        Assert.Contains(journal,
            r => (string)r["Status"]! == "Draft");
        // Posted debit = posted credit across the register.
        var posted = journal
            .Where(r => (string)r["Status"]! != "Draft").ToList();
        Assert.Equal(posted.Sum(r => Dec(r["Debit"])),
            posted.Sum(r => Dec(r["Credit"])));
    }

    [Fact]
    public async Task AccountStatementAll_CashAndDeferredOnce()
    {
        using var db = await SeededAsync();

        var rows = await RptQuery.AccountStatementAllAsync(
            From, To, "C", "CUST-1", null, CancellationToken.None);
        // Deferred credit sale from party_ledger (5000) plus the
        // cash sale document never in the ledger (2000, stored
        // rate 0 = base currency, never a zero movement).
        Assert.Equal(2, rows.Count);
        Assert.Equal(7000m, rows.Sum(r => Dec(r["DebitBase"])));
        Assert.Contains(rows, r => Dec(r["IsDeferred"]) == 1m
            && Dec(r["DebitBase"]) == 5000m);
        Assert.Contains(rows, r => Dec(r["IsDeferred"]) == 0m
            && Dec(r["DebitBase"]) == 2000m);
    }

    // ------------------------------------------------------------ seed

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
        var root = Path.Combine(Path.GetTempPath(),
            "acct-tie-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "tie.db");
        var companyId = Guid.NewGuid();
        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = dbPath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
        AppState.SetCompany(CompanyCode, "Tie Co", "Tie Co");

        var ids = new Dictionary<string, Guid>();
        void Exec(string sql)
        {
            using var connection = new SqliteConnection(
                $"Data Source={dbPath};");
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        Exec($"""
            INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en)
            VALUES ('{companyId:D}', '{CompanyCode}', 'Tie Co', 'Tie Co');
            """);
        var structure = new ShouTech.Infrastructure
            .AccountingStructureRepository("SQLite", $"Data Source={dbPath};");
        await structure.CreateFiscalYearAsync(companyId, 2025, "tie");
        await structure.CreateFiscalYearAsync(companyId, 2026, "tie");

        void Account(string code, string? parent, string name,
            string type, bool postable, string role = "")
        {
            var id = Guid.NewGuid();
            ids[code] = id;
            var parentSql = parent is null
                ? "NULL" : $"'{ids[parent]:D}'";
            Exec($"""
                INSERT INTO chart_of_accounts
                    (account_id, company_id, account_code, account_name,
                     name_ar, account_type, parent_account_id,
                     is_postable, is_active, is_deleted, account_role)
                VALUES ('{id:D}', '{companyId:D}', '{code}', '{name}',
                        '{name}', '{type}', {parentSql},
                        {(postable ? 1 : 0)}, 1, 0, '{role}');
                """);
        }

        Account("1", null, "Assets", "ASSET", false);
        Account("11", "1", "Current Assets", "ASSET", true);
        Account("111", "11", "Cash", "ASSET", true);
        Account("112", "11", "Bank Account", "ASSET", true);
        Account("113", "11", "Receivables", "ASSET", true);
        Account("12", "1", "Inventory Group", "ASSET", false);
        Account("121", "12", "Inventory", "ASSET", true, "INVENTORY");
        Account("2", null, "Liabilities", "LIABILITY", false);
        Account("21", "2", "Payables", "LIABILITY", true);
        Account("3", null, "Equity", "EQUITY", false);
        Account("31", "3", "Capital", "EQUITY", true);
        Account("32", "3", "Retained Earnings", "EQUITY", true,
            "RETAINED_EARNINGS");
        Account("301", null, "Sales", "REVENUE", true, "SALES_REVENUE");
        Account("401", null, "Cost of Goods Sold", "EXPENSE", true, "COGS");
        Account("50", null, "Operating Expenses", "EXPENSE", true);
        Account("501", "50", "Rent", "EXPENSE", true);

        Exec($"""
            INSERT INTO cost_centers (id, company_id, code, name_en, name_ar)
            VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'CC1', 'Branch One', 'Branch One');
            INSERT INTO branches (id, company_id, code, name_en, name_ar, cost_center_code)
            VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'BR1', 'Branch One', 'Branch One', 'CC1');
            """);

        var docNo = 0;
        Guid Entry(string date, string kind, int status,
            params (string Code, decimal Debit, decimal Credit,
                string? Center)[] lines)
        {
            docNo++;
            var id = Guid.NewGuid();
            // Draft first, lines, then post: the journal trigger
            // refuses a directly-inserted posted entry, and posting
            // requires the fiscal period matching the entry date.
            Exec($"""
                INSERT INTO journal_entries
                    (journal_entry_id, company_id, entry_date, description,
                     status, document_number, source_doc_type,
                     source_doc_no, currency_code, exchange_rate,
                     created_by, posted_by, fiscal_period_id)
                VALUES ('{id:D}', '{companyId:D}', '{date}', 'Seed {kind}',
                        0, 'JRN-{docNo}', '{kind}', '{kind}-{docNo}',
                        'SAR', 1, 'tie', 'tie',
                        (SELECT fp.fiscal_period_id FROM fiscal_periods fp
                         WHERE fp.company_id = '{companyId:D}'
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
                    VALUES ('{id:D}', {n}, '{ids[code]:D}',
                            {debit.ToString(CultureInfo.InvariantCulture)},
                            {credit.ToString(CultureInfo.InvariantCulture)},
                            {debit.ToString(CultureInfo.InvariantCulture)},
                            {credit.ToString(CultureInfo.InvariantCulture)},
                            {centerSql});
                    """);
            }
            if (status != 0)
                Exec($"""
                    UPDATE journal_entries SET status = {status}
                    WHERE journal_entry_id = '{id:D}';
                    """);
            return id;
        }

        Entry("2025-12-15", "JV", 1,
            ("111", 10000m, 0m, null), ("31", 0m, 10000m, null));
        Entry("2026-01-10", "SAL", 1,
            ("113", 5000m, 0m, null), ("301", 0m, 5000m, null));
        Entry("2026-01-12", "SAL", 1,
            ("111", 2000m, 0m, null), ("301", 0m, 2000m, null));
        Entry("2026-01-15", "JV", 1,
            ("401", 2800m, 0m, null), ("121", 0m, 2800m, null));
        Entry("2026-01-20", "PUR", 1,
            ("121", 4000m, 0m, null), ("21", 0m, 4000m, null));
        Entry("2026-02-01", "PAY", 1,
            ("501", 600m, 0m, "CC1"), ("111", 0m, 600m, "CC1"));
        Entry("2026-02-05", "RCV", 1,
            ("111", 3000m, 0m, null), ("113", 0m, 3000m, null));
        Entry("2026-02-10", "JV", 1,
            ("11", 500m, 0m, null), ("31", 0m, 500m, null));
        Entry("2026-02-11", "JV", 1,
            ("50", 100m, 0m, null), ("111", 0m, 100m, null));
        Entry("2026-02-12", "SAL", 0,
            ("111", 999m, 0m, null), ("301", 0m, 999m, null));
        var reversed = Entry("2026-02-13", "SAL", 2,
            ("111", 400m, 0m, null), ("301", 0m, 400m, null));
        var reversal = Entry("2026-02-13", "SAL", 1,
            ("301", 400m, 0m, null), ("111", 0m, 400m, null));
        Exec($"""
            UPDATE journal_entries SET reversal_of_entry_id = '{reversed:D}'
            WHERE journal_entry_id = '{reversal:D}';
            """);

        // Party statement seed: deferred sale in party_ledger,
        // cash sale document outside it (rate stored 0).
        Exec($"""
            INSERT INTO parties (id, company_id, kind, code, name_en, name_ar,
                                 is_active, is_deleted, ledger_id)
            VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'C', 'CUST-1',
                    'Customer One', 'Customer One', 1, 0, 7001);
            INSERT INTO party_ledger
                (company_id, party_kind, party_id, doc_kind, doc_id,
                 doc_no, entry_date, debit, credit, currency_code)
            VALUES ('{CompanyCode}', 'C', 7001, 'SAL', 9001,
                    'SAL-9001', '2026-01-10', 5000, 0, 'SAR');
            INSERT INTO sales_documents
                (doc_id, company_id, doc_kind, doc_no, doc_date, party_id,
                 party_code, currency_code, exchange_rate, grand_total,
                 paid_amount, status, is_deleted)
            VALUES (9001, '{CompanyCode}', 'SAL', 'SAL-9001', '2026-01-10',
                    7001, 'CUST-1', 'SAR', 1, 5000, 0, 'Posted', 0),
                   (9002, '{CompanyCode}', 'SAL', 'SAL-9002', '2026-01-12',
                    7001, 'CUST-1', 'SAR', 0, 2000, 2000, 'Posted', 0);
            """);

        return new TestDb { Root = root };
    }

    private static decimal Dec(object? value)
        => value is null ? 0m
            : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
}
