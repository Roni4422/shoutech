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
/// Report audit fixes (RptQuery):
///   * sales reports scope DUAL-KEY -- chain documents carry the
///     company Guid, manual documents the company code, and both must
///     appear (the SalWhere rep subquery keys on the code-keyed
///     sales_reps master);
///   * AR reconciliation splits the receivable side (1201 plus each
///     customer's configured settlement account) from customer
///     advances (2206), with allocated advances moving sides;
///   * inventory reconciliation binds its as-of date, values stock
///     from the signed movement cost_amount (landed cost counts) and
///     reconciles 1215 delivered-not-billed separately instead of
///     pooling it into the inventory control total.
/// All facts run the REAL queries against real migrated SQLite
/// databases.
/// </summary>
public class ReportAuditFixTests
{
    private const string Company = "RPT";
    private static readonly Guid CompanyId = Guid.Parse("52100000-0000-4000-8000-000000000021");

    [Fact]
    public async Task SalesReports_IncludeGuidKeyedChainDocuments()
    {
        using var db = await NewDbAsync();
        var otherId = Guid.Parse("52100000-0000-4000-8000-000000000099");
        Exec(db, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ($id, 'OTH', 'Other', 'Other');",
            ("$id", otherId.ToString("D")));
        Exec(db, $"INSERT INTO sales_reps (id, company_id, code, name_en) VALUES ('{Guid.NewGuid():D}', '{Company}', 'REP-1', 'Rania Saleh');");
        Exec(db, $"""
            INSERT INTO sales_documents
                (company_id, doc_kind, doc_no, doc_date, status, party_code, party_name,
                 sales_rep_name, subtotal, tax_amount, grand_total, currency_code, exchange_rate, is_deleted)
            VALUES
                ('{Company}', 'SAL', 'SAL-CODE', '2026-06-05', 'Posted', 'CUST-8', 'Customer Eight',
                 '', 100, 0, 100, 'SAR', 1, 0),
                ('{CompanyId:D}', 'SAL', 'SAL-GUID', '2026-06-06', 'Posted', 'CUST-8', 'Customer Eight',
                 'Rania Saleh', 250, 0, 250, 'SAR', 1, 0),
                ('{otherId:D}', 'SAL', 'SAL-OTHER', '2026-06-06', 'Posted', 'CUST-8', 'Customer Eight',
                 '', 999, 0, 999, 'SAR', 1, 0);
            """);

        var from = new DateTime(2026, 6, 1);
        var to = new DateTime(2026, 6, 30);
        var byParty = await RptQuery.SalesByPartyAsync(from, to, null, CancellationToken.None);
        var row = Assert.Single(byParty);
        Assert.Equal(350m, Dec(row, "Actual"));   // 100 code-keyed + 250 Guid-keyed, never 999

        var list = await RptQuery.SalesInvoiceListAsync(from, to, null, null, CancellationToken.None);
        Assert.Equal(2, list.Count);

        // The rep filter resolves through the CODE-keyed sales_reps
        // master even for the Guid-keyed document.
        var byRep = await RptQuery.SalesByPartyAsync(from, to,
            new SalFlt(Rep: "REP-1"), CancellationToken.None);
        Assert.Equal(250m, Dec(Assert.Single(byRep), "Actual"));

        // The purchase halves of the UNION reports are dual-key too:
        // a Guid-keyed chain purchase must not vanish beside its
        // dual-keyed sales half.
        Exec(db, $"""
            INSERT INTO purchase_documents
                (company_id, doc_kind, doc_no, doc_date, status, party_name,
                 grand_total, paid_amount, currency_code, exchange_rate, is_deleted)
            VALUES
                ('{CompanyId:D}', 'PUR', 'PUR-GUID', '2026-06-07', 'Posted', 'Supplier',
                 70, 0, 'SAR', 1, 0),
                ('{CompanyId:D}', 'PO', 'PO-GUID', '2026-06-07', 'Posted', 'Supplier',
                 70, 0, 'SAR', 1, 0),
                ('{otherId:D}', 'PUR', 'PUR-OTHER', '2026-06-07', 'Posted', 'Supplier',
                 999, 0, 'SAR', 1, 0);
            """);
        var branch = await RptQuery.BranchAccountMovementAsync(from, to, CancellationToken.None);
        Assert.Equal(70m, Dec(branch.Single(r => (string)r["Kind"]! == "PUR"), "Total"));
        var orders = await RptQuery.OrderPaymentsAsync(from, to, CancellationToken.None);
        Assert.Equal(70m, Dec(Assert.Single(orders), "Total"));   // the Guid PO only
    }

    [Fact]
    public async Task BranchMovement_KnowsCardsLinkedAccountsAndUnregisteredBranches()
    {
        using var db = await NewDbAsync();
        SeedAccounts(db, "1151", "4101");
        SeedGl(db, ("1151", 500m, 200m), ("4101", 0m, 300m));
        await RptQuery.SaveBranchCardAsync(new BranchCard(
            "", "BR1", "فرع الشعب", "Shaab Branch", false, "WH1", "CC1",
            "1151", null, null, null, null, "4101", null,
            "Kuwait City", "KW", null, true, null), "rpt-test", CancellationToken.None);
        Exec(db, $"""
            INSERT INTO sales_documents
                (company_id, doc_kind, doc_no, doc_date, status, party_name, branch_name,
                 subtotal, tax_amount, grand_total, currency_code, exchange_rate, is_deleted)
            VALUES
                ('{Company}', 'SAL', 'SAL-BR1', '2026-06-05', 'Posted', 'Cust', 'BR1',
                 1000, 0, 1000, 'SAR', 1, 0),
                ('{Company}', 'SAL', 'SAL-UNK', '2026-06-06', 'Posted', 'Cust', 'Ghost Branch',
                 70, 0, 70, 'SAR', 1, 0);
            """);
        var rows = await RptQuery.BranchMovementAsync(
            new DateTime(2026, 6, 1), new DateTime(2026, 6, 30), null, CancellationToken.None);
        var current = rows.Single(r => (string)r["BranchCode"]! == "BR1"
            && (string)r["AccountRole"]! == "Current");
        Assert.Equal("Card", (string)current["CardState"]!);
        Assert.Equal(500m, Dec(current, "Debit"));
        Assert.Equal(200m, Dec(current, "Credit"));
        Assert.Equal(300m, Dec(current, "Balance"));
        Assert.Equal(1000m, Dec(current, "Sales"));
        var ghost = rows.Single(r => (string)r["BranchCode"]! == "Ghost Branch");
        Assert.Equal("Unregistered", (string)ghost["CardState"]!);
        Assert.Equal(70m, Dec(ghost, "Sales"));
        var cards = await RptQuery.BranchCardsAsync(CancellationToken.None);
        Assert.Equal("1151", Assert.Single(cards).CurrentAccount);
    }

    [Fact]
    public async Task ArReconciliation_SplitsAdvancesAndCustomSettlementAccounts()
    {
        using var db = await NewDbAsync();
        SeedAccounts(db, "1201", "1209", "2206");
        // Customer 7 settles on its own account 1209; customer 8 on 1201.
        Exec(db, $"""
            INSERT INTO parties (id, company_id, kind, code, name_en, is_active, is_deleted, ledger_id, gl_account_code)
            VALUES ('{Guid.NewGuid():D}', '{Company}', 'C', 'CUST-7', 'Customer Seven', 1, 0, 7, '1209'),
                   ('{Guid.NewGuid():D}', '{Company}', 'C', 'CUST-8', 'Customer Eight', 1, 0, 8, NULL);
            INSERT INTO party_ledger
                (company_id, party_kind, party_id, doc_kind, doc_no, entry_date,
                 debit, credit, base_debit, base_credit, currency_code)
            VALUES
                ('{Company}', 'C', 8, 'SAL', 'SAL-1', '2026-06-01', 500, 0, 500, 0, 'SAR'),
                ('{Company}', 'C', 7, 'SAL', 'SAL-2', '2026-06-01', 300, 0, 300, 0, 'SAR'),
                ('{Company}', 'C', 8, 'ADR', 'RCV-ADV', '2026-06-03', 100, 0, 100, 0, 'SAR');
            """);
        long advanceLedgerId;
        using (var con = new SqliteConnection(db.ConnectionString))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO party_ledger
                    (company_id, party_kind, party_id, doc_kind, doc_no, entry_date,
                     debit, credit, base_debit, base_credit, currency_code)
                VALUES ('{Company}', 'C', 8, 'ADV', 'RCV-ADV', '2026-06-02',
                        0, 1000, 0, 1000, 'SAR')
                RETURNING ledger_id;
                """;
            advanceLedgerId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        // 400 of the advance allocated to SAL-1; 100 refunded (ADR above).
        Exec(db, $"""
            INSERT INTO payment_allocations
                (allocation_id, company_id, party_kind, party_id, payment_ledger_id,
                 doc_table, doc_id, doc_no, amount, allocated_by, source_kind, allocated_at)
            VALUES ('{Guid.NewGuid():D}', '{Company}', 'C', 8, {advanceLedgerId},
                    'SALES', 1, 'SAL-1', 400, 'test', 'ADVANCE', '2026-06-02 10:00:00');
            """);
        // GL: invoices Dr 1201 500 / Dr 1209 300; advance Cr 2206 1000;
        // allocation Dr 2206 / Cr 1201 400; refund Dr 2206 100.
        SeedGl(db, ("1201", 500m, 400m), ("1209", 300m, 0m), ("2206", 500m, 1000m));

        var rows = await RptQuery.AccountsReceivableReconciliationAsync(
            new DateTime(2026, 6, 30), CancellationToken.None);
        var row = Assert.Single(rows);
        Assert.Equal(400m, Dec(row, "SubledgerBase"));        // 800 invoiced - 400 allocated
        Assert.Equal(400m, Dec(row, "GlBalanceBase"));        // 1201 (100) + 1209 (300)
        Assert.Equal(0m, Dec(row, "DifferenceBase"));
        Assert.Equal(-500m, Dec(row, "AdvanceSubledgerBase")); // -1000 + 100 refund + 400 allocated
        Assert.Equal(-500m, Dec(row, "AdvanceGlBase"));        // 2206 credit balance
        Assert.Equal(0m, Dec(row, "AdvanceDifferenceBase"));
    }

    [Fact]
    public async Task ApReconciliation_SplitsSupplierAdvancesAndCustomSettlementAccounts()
    {
        using var db = await NewDbAsync();
        SeedAccounts(db, "2201", "2209", "1216", "2215");
        // Supplier 7 settles on its own account 2209; supplier 8 on 2201.
        Exec(db, $"""
            INSERT INTO parties (id, company_id, kind, code, name_en, is_active, is_deleted, ledger_id, gl_account_code)
            VALUES ('{Guid.NewGuid():D}', '{Company}', 'S', 'SUP-7', 'Supplier Seven', 1, 0, 7, '2209'),
                   ('{Guid.NewGuid():D}', '{Company}', 'S', 'SUP-8', 'Supplier Eight', 1, 0, 8, NULL);
            INSERT INTO party_ledger
                (company_id, party_kind, party_id, doc_kind, doc_no, entry_date,
                 debit, credit, base_debit, base_credit, currency_code)
            VALUES
                ('{Company}', 'S', 8, 'PUR', 'PUR-1', '2026-06-01', 0, 500, 0, 500, 'SAR'),
                ('{Company}', 'S', 7, 'PUR', 'PUR-2', '2026-06-01', 0, 300, 0, 300, 'SAR'),
                ('{Company}', 'S', 8, 'ADR', 'PAY-ADV', '2026-06-03', 0, 100, 0, 100, 'SAR');
            """);
        long advanceLedgerId;
        using (var con = new SqliteConnection(db.ConnectionString))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO party_ledger
                    (company_id, party_kind, party_id, doc_kind, doc_no, entry_date,
                     debit, credit, base_debit, base_credit, currency_code)
                VALUES ('{Company}', 'S', 8, 'ADV', 'PAY-ADV', '2026-06-02',
                        1000, 0, 1000, 0, 'SAR')
                RETURNING ledger_id;
                """;
            advanceLedgerId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        // 400 of the advance allocated to PUR-1; 100 refunded (ADR above).
        Exec(db, $"""
            INSERT INTO payment_allocations
                (allocation_id, company_id, party_kind, party_id, payment_ledger_id,
                 doc_table, doc_id, doc_no, amount, allocated_by, source_kind, allocated_at)
            VALUES ('{Guid.NewGuid():D}', '{Company}', 'S', 8, {advanceLedgerId},
                    'PURCHASE', 1, 'PUR-1', 400, 'test', 'ADVANCE', '2026-06-02 10:00:00');
            """);
        // GL: invoices Cr 2201 500 / Cr 2209 300; advance Dr 1216 1000;
        // allocation Dr 2201 / Cr 1216 400; refund Cr 1216 100.
        // Withholding Cr 2215 50 is NOT supplier subledger: excluded.
        SeedGl(db, ("2201", 400m, 500m), ("2209", 0m, 300m), ("1216", 1000m, 500m), ("2215", 0m, 50m));

        var rows = await RptQuery.AccountsPayableReconciliationAsync(
            new DateTime(2026, 6, 30), CancellationToken.None);
        var row = Assert.Single(rows);
        Assert.Equal(400m, Dec(row, "SubledgerBase"));        // 800 invoiced - 400 allocated
        Assert.Equal(400m, Dec(row, "GlBalanceBase"));        // 2201 (100) + 2209 (300)
        Assert.Equal(0m, Dec(row, "DifferenceBase"));
        Assert.Equal(500m, Dec(row, "AdvanceSubledgerBase")); // 1000 - 100 refund - 400 allocated
        Assert.Equal(500m, Dec(row, "AdvanceGlBase"));        // 1216 debit balance
        Assert.Equal(0m, Dec(row, "AdvanceDifferenceBase"));
    }

    [Fact]
    public async Task InventoryReconciliation_BindsAsOf_ValuesSignedCostAmount_Separates1215()
    {
        using var db = await NewDbAsync();
        SeedAccounts(db, "1203", "1215");
        Exec(db, $"""
            INSERT INTO item_stock_movements
                (company_id, warehouse_id, item_id, movement_date, movement_type,
                 document_no, qty_in, qty_out, unit_cost, cost_amount, is_deleted)
            VALUES
                ('{Company}', 1, 1, '2026-06-01', 'PUR', 'PUR-1', 10, 0, 10, 120, 0),
                ('{Company}', 1, 1, '2026-06-02', 'LC', 'LC-1', 0, 0, 0, 30, 0),
                ('{Company}', 1, 1, '2026-06-03', 'DLV', 'DLV-1', 0, 2, 12, -24, 0);
            """);
        // GL: receipt + landed cost Dr 1203 150; delivery Dr 1215 / Cr 1203 24.
        SeedGl(db, ("1203", 150m, 24m), ("1215", 24m, 0m));

        var rows = await RptQuery.InventoryReconciliationAsync(
            new DateTime(2026, 6, 30), CancellationToken.None);
        var row = Assert.Single(rows);
        Assert.Equal(126m, Dec(row, "SubledgerBase"));   // 120 + 30 landed - 24 delivered
        Assert.Equal(126m, Dec(row, "GlBalanceBase"));   // 1203 only; 1215 not pooled
        Assert.Equal(0m, Dec(row, "DifferenceBase"));
        Assert.Equal(24m, Dec(row, "DeliveredMovementCostBase"));
        Assert.Equal(24m, Dec(row, "DeliveredNotBilledGlBase"));
        Assert.Equal(0m, Dec(row, "DeliveredNotBilledDifferenceBase"));

        // A past as-of date values nothing (and must not crash on the
        // previously unbound $asOfText parameter).
        var past = await RptQuery.InventoryReconciliationAsync(
            new DateTime(2026, 5, 31), CancellationToken.None);
        Assert.Equal(0m, Dec(Assert.Single(past), "SubledgerBase"));
        Assert.Equal(0m, Dec(Assert.Single(past), "DifferenceBase"));
    }

    // ---------------- fixtures ----------------

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string ConnectionString { get; init; }
        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
        }
    }

    private static async Task<TestDb> NewDbAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "rpt-fix-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "rpt.db");
        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = dbPath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
        AppState.SetCompany(Company, "Report Co", "Report Co");
        var db = new TestDb { Root = root, ConnectionString = $"Data Source={dbPath};" };
        Exec(db, "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ($id, $code, 'Report Co', 'Report Co');",
            ("$id", CompanyId.ToString("D")), ("$code", Company));
        return db;
    }

    private readonly Dictionary<string, Guid> _accounts = new();

    private void SeedAccounts(TestDb db, params string[] codes)
    {
        foreach (var code in codes)
        {
            var id = Guid.NewGuid();
            _accounts[code] = id;
            Exec(db, "INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ($id, $c, $code, $code, 'ASSET', 1, 1, 0);",
                ("$id", id.ToString("D")), ("$c", CompanyId.ToString("D")), ("$code", code));
        }
    }

    private void SeedGl(TestDb db, params (string Code, decimal Debit, decimal Credit)[] lines)
    {
        // Posted entries cannot be inserted directly (posting-guard
        // trigger): seed the June fiscal period, insert as a draft,
        // add the lines, then post — the only path the triggers allow.
        var periodId = Guid.NewGuid().ToString("D");
        long yearId;
        using (var con = new SqliteConnection(db.ConnectionString))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = """
                INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
                VALUES ($c, 2026, '', '2026-01-01', '2026-12-31', 1, 0);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$c", CompanyId.ToString("D"));
            yearId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        Exec(db, "INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status) VALUES ($id, $c, $y, 6, '2026-06', '2026-06-01', '2026-06-30', 'OPEN');",
            ("$id", periodId), ("$c", CompanyId.ToString("D")), ("$y", yearId));
        var entryId = Guid.NewGuid();
        Exec(db, "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, fiscal_period_id, created_by) VALUES ($id, $c, '2026-06-01', 'seed', 0, $p, 'rpt-test');",
            ("$id", entryId.ToString("D")), ("$c", CompanyId.ToString("D")), ("$p", periodId));
        var n = 0;
        foreach (var (code, debit, credit) in lines)
        {
            // Journal lines are single-sided by CHECK constraint: an
            // account with both sides seeds as two lines (the report
            // sums per account, so the totals are unchanged).
            if (debit > 0m)
                Exec(db, "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, base_debit, base_credit) VALUES ($e, $n, $a, $d, 0, $d, 0);",
                    ("$e", entryId.ToString("D")), ("$n", ++n), ("$a", _accounts[code].ToString("D")),
                    ("$d", debit));
            if (credit > 0m)
                Exec(db, "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, base_debit, base_credit) VALUES ($e, $n, $a, 0, $cr, 0, $cr);",
                    ("$e", entryId.ToString("D")), ("$n", ++n), ("$a", _accounts[code].ToString("D")),
                    ("$cr", credit));
        }
        Exec(db, "UPDATE journal_entries SET status = 1 WHERE journal_entry_id = $id;",
            ("$id", entryId.ToString("D")));
    }

    private static decimal Dec(IReadOnlyDictionary<string, object?> row, string key)
        => Convert.ToDecimal(row[key], CultureInfo.InvariantCulture);

    private static void Exec(TestDb db, string sql, params (string, object)[] ps)
    {
        using var con = new SqliteConnection(db.ConnectionString);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }
}

/// <summary>
/// Currency bulletin guard (Man 2026-12-25): average currency rates is
/// merged into the bulletin and its ribbon button/window are deleted;
/// the bulletin carries from/to, currency, bulletin/history and scope
/// filters, period average and voucher-weighted columns, and its labels
/// exist in all four catalogs.
/// </summary>
public sealed class CurBulT
{
    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new InvalidOperationException("repo root not found");
        return File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
    }

    [Fact]
    public void AverageRates_MergedIntoBulletin_RibbonButtonDeleted()
    {
        var mwin = Read("app", "Views", "MWin.xaml");
        Assert.DoesNotContain("Accounts.AverageCurrencyRate", mwin);
        Assert.Contains("Accounts.CurrencyRates", mwin);

        var win = Read("app", "Views", "MatMoveWin.cs");
        Assert.Contains("class CurBulWin", win);
        Assert.DoesNotContain("class AvgRateWin", win);
        foreach (var key in new[] { "\"From\"", "\"To\"", "\"Currency\"", "\"Mode\"", "\"Scope\"",
                     "\"AvgRate\"", "\"WeightedRate\"", "\"InverseRate\"", "\"ChangePct\"",
                     "\"VoucherAvgRate\"", "\"LastVoucherDate\"" })
            Assert.Contains(key, win);

        var query = Read("app", "SvcApp", "Rpt.cs");
        Assert.Contains("CurrencyBulletinAsync", query);
        Assert.DoesNotContain("AverageCurrencyRateAsync", query);

        var nav = Read("app", "SvcApp", "RptNav.cs");
        Assert.Contains("new CurBulWin()", nav);

        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var catalog = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[] { "\"CurrencyGroup\"", "\"InverseRate\"", "\"RateChanges\"",
                         "\"VoucherAvgRate\"", "\"Bulletin\"", "\"RateHistory\"",
                         "\"NeighbourCurrencies\"", "\"UsedInVouchers\"" })
                Assert.Contains(key, catalog);
        }
    }
}
