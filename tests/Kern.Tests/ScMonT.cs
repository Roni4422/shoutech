using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Slice A money-settlement regression tests (shared criticals,
/// 2026-12-23) against hand-built SQLite schema mirroring the migrated
/// tables these paths touch:
///   A1 installment collection posts GL Dr cash Cr receivable in the
///      company base currency, journal-linked INS party credit, FIFO
///      allocation; reversal reopens invoices and restores schedule.
///   A2 cheques settle parties (party link migration 196): IN credit /
///      OUT debit + FIFO allocation, bounce/cancel reopen, endorse to
///      supplier settles supplier, party-less legacy cheque works,
///      unknown party code fails closed with nothing posted.
///   A3 binned voucher: allocation queries exclude binned journals;
///      open-document allocated sum excludes binned-funded rows.
/// DocBinSvc itself is app-layer (WPF-adjacent) and is covered by
/// source guards in the full suite; its bin-refusal / closed-period /
/// cost-split clone rules are asserted here at the query level.
/// </summary>
public class ScMoneySettlementTests : IDisposable
{
    private const string Company = "SC1";
    private const string Actor = "sc-test";
    private readonly string _path;
    private readonly string _cs;
    private readonly Guid _companyGuid = Guid.NewGuid();

    public ScMoneySettlementTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"shoutech-scmon-{Guid.NewGuid():N}.db");
        _cs = $"Data Source={_path};";
        CreateSchema();
        Seed();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            if (File.Exists(_path + suffix)) File.Delete(_path + suffix);
    }

    // ------------------------------------------------------------ A1
    [Fact]
    public async Task A1_Collect_PostsGlPartyLedgerAllocation_InBaseCurrency()
    {
        var service = new DefinitionService(new DefinitionRepository("SQLite", _cs));
        var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
        {
            PartyCode = "C501", DocRef = "SAL-2", TotalAmount = 600m,
            DownPayment = 0m, InstallmentCount = 2, StartDate = new DateOnly(2026, 2, 1)
        }, Actor);
        var schedule = await service.ListScheduleAsync(Company, planId);

        var result = await service.CollectInstallmentAsync(
            Company, schedule[0].Id, 300m, new DateOnly(2026, 2, 1), "131", Actor);

        Assert.Equal(ScheduleStatuses.Paid, result.Row.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.JournalDocumentNumber));
        // GL: Dr cash 131 / Cr receivable 1201, KWD base (never SAR).
        Assert.Equal(300m, AccountNetDebit("131"));
        Assert.Equal(-300m, AccountNetDebit("1201"));
        Assert.Equal("KWD", ScalarText(
            $"SELECT currency_code FROM journal_entries WHERE journal_entry_id = '{result.JournalEntryId:D}'"));
        Assert.Equal("INS", ScalarText(
            $"SELECT source_doc_type FROM journal_entries WHERE journal_entry_id = '{result.JournalEntryId:D}'"));
        // Party ledger INS credit, journal-linked, KWD.
        Assert.Equal(1L, ScalarLong(
            $"SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'INS' AND credit = 300 AND currency_code = 'KWD' AND journal_entry_id = '{result.JournalEntryId:D}'"));
        // FIFO allocation: preferred doc_ref SAL-2 (200) first, then
        // oldest SAL-1 (100 of 250). Invoices settle; cannot re-settle.
        Assert.Equal(300m, result.AllocatedAmount);
        Assert.Equal(200m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-2'"));
        Assert.Equal(100m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-1'"));
        Assert.Equal(1L, ScalarLong(
            "SELECT COUNT(*) FROM installment_collections WHERE status = 'Posted' AND cash_account_code = '131' AND currency_code = 'KWD'"));

        // Partial second collection on row 2: distinct journal, no
        // duplicate-guard failure; remainder stays unallocated.
        var second = await service.CollectInstallmentAsync(
            Company, schedule[1].Id, 100m, new DateOnly(2026, 3, 1), "132", Actor);
        Assert.NotEqual(result.JournalEntryId, second.JournalEntryId);
        Assert.Equal(100m, second.AllocatedAmount);
        Assert.Equal(200m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-1'"));

        // Delete of a plan with collections is refused.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.DeleteInstallmentAsync(Company, planId, Actor));
    }

    [Fact]
    public async Task A1_Collect_BlankCashAndOverpay_RollBack()
    {
        var service = new DefinitionService(new DefinitionRepository("SQLite", _cs));
        var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
        {
            PartyCode = "C501", TotalAmount = 300m, DownPayment = 0m,
            InstallmentCount = 1, StartDate = new DateOnly(2026, 2, 1)
        }, Actor);
        var schedule = await service.ListScheduleAsync(Company, planId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CollectInstallmentAsync(
            Company, schedule[0].Id, 100m, new DateOnly(2026, 2, 1), " ", Actor));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CollectInstallmentAsync(
            Company, schedule[0].Id, 301m, new DateOnly(2026, 2, 1), "131", Actor));
        // Cash = receivable account refused.
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CollectInstallmentAsync(
            Company, schedule[0].Id, 100m, new DateOnly(2026, 2, 1), "1201", Actor));

        Assert.Equal(0L, ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'INS'"));
        Assert.Equal(0L, ScalarLong("SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'INS'"));
        Assert.Equal(0m, ScalarDecimal("SELECT paid_amount FROM installment_schedule WHERE id = '" + schedule[0].Id + "'"));
    }

    [Fact]
    public async Task A1_ReverseCollection_ReopensInvoicesAndSchedule()
    {
        var service = new DefinitionService(new DefinitionRepository("SQLite", _cs));
        var planId = await service.CreateInstallmentAsync(Company, new InstallmentPlan
        {
            PartyCode = "C501", DocRef = "SAL-2", TotalAmount = 200m,
            DownPayment = 0m, InstallmentCount = 1, StartDate = new DateOnly(2026, 2, 1)
        }, Actor);
        var schedule = await service.ListScheduleAsync(Company, planId);
        var result = await service.CollectInstallmentAsync(
            Company, schedule[0].Id, 200m, new DateOnly(2026, 2, 1), "131", Actor);
        Assert.Equal(200m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-2'"));

        await service.ReverseInstallmentCollectionAsync(
            Company, result.CollectionId, new DateOnly(2026, 2, 5), "wrong amount", Actor);

        Assert.Equal(0m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-2'"));
        Assert.Equal(0L, ScalarLong("SELECT COUNT(*) FROM payment_allocations"));
        Assert.Equal(0m, AccountNetDebit("131"));
        Assert.Equal(0m, AccountNetDebit("1201"));
        var rows = await service.ListScheduleAsync(Company, planId);
        Assert.Equal(ScheduleStatuses.Due, rows[0].Status);
        Assert.Equal(0m, rows[0].PaidAmount);
        Assert.Equal("Reversed", ScalarText("SELECT status FROM installment_collections"));
        // Second reversal refused; plan reopened to Active.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseInstallmentCollectionAsync(
                Company, result.CollectionId, new DateOnly(2026, 2, 6), "again", Actor));
        Assert.Equal("Active", ScalarText($"SELECT status FROM installments WHERE id = '{planId}'"));
    }

    // ------------------------------------------------------------ A2
    [Fact]
    public async Task A2_IncomingChequeWithParty_SettlesInvoice_BounceReopens()
    {
        var service = Cheques();
        var cheque = NewCheque("1001", 250m);
        cheque.PartyCode = "C501";
        var ids = await service.SaveBatchAsync(Company, new List<Cheque> { cheque },
            "133", Actor, new DateOnly(2026, 2, 1));

        var stored = await service.GetByIdAsync(Company, ids[0]);
        Assert.Equal("C", stored!.PartyKind);
        Assert.Equal(501L, stored.PartyId);
        Assert.Equal("C501", stored.PartyCode);
        // Party credit + FIFO allocation settle SAL-1 fully (250).
        Assert.Equal(1L, ScalarLong(
            "SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'CHQ' AND credit = 250 AND currency_code = 'KWD'"));
        Assert.Equal(250m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-1'"));
        // Blank cheque currency resolved to company base, not SAR.
        Assert.Equal("KWD", ScalarText("SELECT currency_code FROM cheques WHERE cheque_no = '1001'"));
        Assert.Equal("KWD", ScalarText(
            "SELECT currency_code FROM journal_entries WHERE source_doc_type = 'CHQ-ISSUE'"));

        await service.BounceAsync(Company, ids[0], new DateOnly(2026, 2, 10),
            "insufficient funds", 10m, Actor, bounceAuthorized: true);

        Assert.Equal(ChequeStatuses.Bounced, (await service.GetByIdAsync(Company, ids[0]))!.Status);
        Assert.Equal(0m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-1'"));
        Assert.Equal(0L, ScalarLong("SELECT COUNT(*) FROM payment_allocations"));
        // Fee party debit recorded in subledger.
        Assert.Equal(1L, ScalarLong(
            "SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'CHQ' AND debit = 10"));
        Assert.Equal(0m, AccountNetDebit("133") + 10m);
    }

    [Fact]
    public async Task A2_OutgoingChequeWithParty_SettlesPurchase_CancelReopens()
    {
        var service = Cheques();
        var cheque = NewCheque("2001", 400m);
        cheque.Direction = ChequeDirections.Out;
        cheque.PartyAccountCode = "2201";
        cheque.PartyName = "Supplier One";
        cheque.DrawerName = "Supplier One";
        cheque.PartyCode = "S601";
        var ids = await service.SaveBatchAsync(Company, new List<Cheque> { cheque },
            "133", Actor, new DateOnly(2026, 2, 1));

        Assert.Equal(1L, ScalarLong(
            "SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'CHQ' AND party_kind = 'S' AND debit = 400"));
        Assert.Equal(400m, ScalarDecimal("SELECT paid_amount FROM purchase_documents WHERE doc_no = 'PUR-1'"));

        await service.CancelOutgoingAsync(Company, ids[0], Actor,
            "stop payment", new DateOnly(2026, 2, 5), transitionAuthorized: true);

        Assert.Equal(ChequeStatuses.Cancelled, (await service.GetByIdAsync(Company, ids[0]))!.Status);
        Assert.Equal(0m, ScalarDecimal("SELECT paid_amount FROM purchase_documents WHERE doc_no = 'PUR-1'"));
        Assert.Equal(0L, ScalarLong("SELECT COUNT(*) FROM payment_allocations"));
    }

    [Fact]
    public async Task A2_EndorseToSupplier_SettlesSupplier_CustomerStands()
    {
        var service = Cheques();
        var cheque = NewCheque("1002", 200m);
        cheque.PartyCode = "C501";
        var ids = await service.SaveBatchAsync(Company, new List<Cheque> { cheque },
            "133", Actor, new DateOnly(2026, 2, 1));
        // Customer settlement: SAL-1 paid 200.
        Assert.Equal(200m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-1'"));

        await service.EndorseAsync(Company, ids[0], "2201", new DateOnly(2026, 2, 3),
            Actor, transitionAuthorized: true, endorsedPartyCode: "S601");

        var stored = await service.GetByIdAsync(Company, ids[0]);
        Assert.Equal(ChequeStatuses.Endorsed, stored!.Status);
        Assert.Equal(601L, stored.EndorsedPartyId);
        Assert.Equal("S601", stored.EndorsedPartyCode);
        // Supplier settled 200; customer settlement stands.
        Assert.Equal(200m, ScalarDecimal("SELECT paid_amount FROM purchase_documents WHERE doc_no = 'PUR-1'"));
        Assert.Equal(200m, ScalarDecimal("SELECT paid_amount FROM sales_documents WHERE doc_no = 'SAL-1'"));
    }

    [Fact]
    public async Task A2_PartyLessChequeWorks_UnknownPartyFailsClosed()
    {
        var service = Cheques();
        var legacy = NewCheque("1003", 100m);
        var ids = await service.SaveBatchAsync(Company, new List<Cheque> { legacy },
            "133", Actor, new DateOnly(2026, 2, 1));
        Assert.Null((await service.GetByIdAsync(Company, ids[0]))!.PartyId);
        Assert.Equal(0L, ScalarLong("SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'CHQ'"));

        var bad = NewCheque("1004", 100m);
        bad.PartyCode = "NOPE";
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveBatchAsync(Company, new List<Cheque> { bad },
                "133", Actor, new DateOnly(2026, 2, 1)));
        // Nothing posted for the refused cheque (atomic batch).
        Assert.Equal(0L, ScalarLong("SELECT COUNT(*) FROM cheques WHERE cheque_no = '1004'"));
        Assert.Equal(1L, ScalarLong(
            "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'CHQ-ISSUE' AND status = 1"));
    }

    // ------------------------------------------------------------ A3
    [Fact]
    public async Task A3_BinnedVoucher_ExcludedFromPaymentsAndOpenDocuments()
    {
        // Live receipt voucher 250 allocated to SAL-1, then simulate a
        // legacy binned journal (is_deleted = 1) funding it.
        var journalId = Guid.NewGuid();
        Exec($"""
            INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status,
                created_by, fiscal_period_id, currency_code, exchange_rate, document_number,
                source_doc_type, source_doc_id, source_doc_no, base_currency_code, is_deleted)
            VALUES ('{journalId:D}', '{_companyGuid:D}', '2026-02-01', 'Receipt', 1, '{Actor}',
                'per-2026-02', 'KWD', 1, 'JRN-900', 'RCV', 'rcv-1', 'RCV-1', 'KWD', 0);
            INSERT INTO party_ledger (company_id, party_kind, party_id, doc_kind, doc_no, entry_date,
                debit, credit, currency_code, journal_entry_id, base_debit, base_credit, exchange_rate)
            VALUES ('{Company}', 'C', 501, 'RCV', 'RCV-1', '2026-02-01', 0, 250, 'KWD',
                '{journalId:D}', 0, 250, 1);
            """);
        var ledgerId = ScalarLong("SELECT ledger_id FROM party_ledger WHERE doc_kind = 'RCV'");
        Exec($"""
            INSERT INTO payment_allocations (allocation_id, company_id, document_company_id, party_kind,
                party_id, payment_ledger_id, doc_table, doc_id, doc_no, amount, allocated_by, source_kind)
            VALUES ('{Guid.NewGuid():D}', '{Company}', '{Company}', 'C', 501, {ledgerId},
                'SALES', 1, 'SAL-1', 250, '{Actor}', 'PAYMENT');
            UPDATE sales_documents SET paid_amount = 250 WHERE doc_no = 'SAL-1';
            """);

        var repo = new ReconciliationRepository("SQLite", _cs);
        var payments = await repo.GetPaymentsAsync(Company, "C");
        Assert.DoesNotContain(payments, p => p.LedgerId == ledgerId && p.Available > 0.005m);

        // Bin the funding journal: payment source disappears entirely
        // and the allocated sum no longer counts as settling.
        Exec($"UPDATE journal_entries SET is_deleted = 1 WHERE journal_entry_id = '{journalId:D}';");
        payments = await repo.GetPaymentsAsync(Company, "C");
        Assert.DoesNotContain(payments, p => p.LedgerId == ledgerId);

        // Reopen the document amount as a legacy binned state would
        // leave it visible: allocated must read 0 for SAL-1.
        Exec("UPDATE sales_documents SET paid_amount = 0 WHERE doc_no = 'SAL-1';");
        var open = await repo.GetOpenDocumentsAsync(Company, "C");
        var sal1 = open.Single(d => d.DocNo == "SAL-1");
        Assert.Equal(0m, sal1.Allocated);
        Assert.Equal(250m, sal1.OpenAmount);

        // Direct allocation from the binned voucher is refused.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repo.AllocateAsync(Company, "C", ledgerId, "SALES", 1, 10m, Actor));
    }

    [Fact]
    public void A3_DocBinSourceGuards_Present()
    {
        // DocBinSvc is app-layer; pin its A3 rules at source level in
        // the DatabaseOnly job (full behavior needs the Windows app).
        var root = FindRepoRoot();
        var src = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "DocBinSvc.cs"));
        Assert.Contains("GuardJournalBinning", src);
        Assert.Contains("BinBlockedByAllocations", src);
        Assert.Contains("GuardOpenPeriod", src);
        Assert.Contains("EnsureOpenPeriodForDate", src);
        Assert.Contains("journal_line_cost_splits", src);
    }

    // ------------------------------------------------------------ fixture
    private ChequeService Cheques()
        => new(new ChequeRepository("SQLite", _cs), new JournalRepository("SQLite", _cs));

    private static Cheque NewCheque(string no, decimal amount) => new()
    {
        Direction = ChequeDirections.In,
        ChequeNo = no,
        BankName = "Bank A",
        DrawerName = "Customer One",
        PartyName = "Customer One",
        PartyAccountCode = "1201",
        Amount = amount,
        CurrencyCode = string.Empty,
        ExchangeRate = 1m,
        IssueDate = new DateOnly(2026, 2, 1),
        DueDate = new DateOnly(2026, 3, 1)
    };

    private void CreateSchema()
    {
        Exec("""
            CREATE TABLE companies (company_id TEXT PRIMARY KEY, company_code TEXT UNIQUE,
                currency_code TEXT, is_active INTEGER DEFAULT 1, is_deleted INTEGER DEFAULT 0);
            CREATE TABLE chart_of_accounts (account_id TEXT PRIMARY KEY, company_id TEXT,
                account_code TEXT, account_name TEXT, account_type TEXT,
                is_postable INTEGER DEFAULT 1, is_active INTEGER DEFAULT 1,
                is_deleted INTEGER DEFAULT 0, cost_required INTEGER DEFAULT 0);
            CREATE TABLE fiscal_years (fiscal_year_id INTEGER PRIMARY KEY, company_id TEXT,
                fiscal_year INTEGER, database_name TEXT, start_date TEXT, end_date TEXT,
                is_current INTEGER DEFAULT 1, is_closed INTEGER DEFAULT 0);
            CREATE TABLE fiscal_periods (fiscal_period_id TEXT PRIMARY KEY, company_id TEXT,
                fiscal_year_id INTEGER, period_number INTEGER, period_name TEXT,
                start_date TEXT, end_date TEXT, status TEXT DEFAULT 'OPEN');
            CREATE TABLE journal_entries (journal_entry_id TEXT PRIMARY KEY, company_id TEXT,
                entry_date TEXT, description TEXT, status INTEGER DEFAULT 0, created_by TEXT,
                created_at TEXT DEFAULT CURRENT_TIMESTAMP, posted_by TEXT, posted_at TEXT,
                reversed_by TEXT, reversed_at TEXT, reversal_of_entry_id TEXT,
                fiscal_period_id TEXT, reference_number TEXT, currency_code TEXT,
                exchange_rate NUMERIC, document_number TEXT, source_doc_type TEXT,
                source_doc_id TEXT, source_doc_no TEXT, base_currency_code TEXT,
                is_deleted INTEGER DEFAULT 0, deleted_at TEXT, deleted_by TEXT);
            CREATE TABLE journal_entry_lines (journal_entry_line_id INTEGER PRIMARY KEY AUTOINCREMENT,
                journal_entry_id TEXT, line_number INTEGER, account_id TEXT,
                debit NUMERIC DEFAULT 0, credit NUMERIC DEFAULT 0, cost_center TEXT, note TEXT,
                base_debit NUMERIC, base_credit NUMERIC, exchange_rate NUMERIC);
            CREATE TABLE journal_audit_events (journal_audit_event_id INTEGER PRIMARY KEY AUTOINCREMENT,
                journal_entry_id TEXT, event_type INTEGER, actor TEXT,
                event_at TEXT DEFAULT CURRENT_TIMESTAMP, details TEXT);
            CREATE TABLE journal_line_cost_splits (id TEXT PRIMARY KEY, company_id TEXT,
                journal_entry_id TEXT, line_number INTEGER, cost_center_id TEXT,
                cost_center_code TEXT, percentage NUMERIC, debit_amount NUMERIC DEFAULT 0,
                credit_amount NUMERIC DEFAULT 0, created_at TEXT DEFAULT CURRENT_TIMESTAMP);
            CREATE TABLE fiscal_period_number_sequences (company_id TEXT, series_key TEXT,
                fiscal_period_id TEXT, last_value INTEGER,
                PRIMARY KEY (company_id, series_key, fiscal_period_id));
            CREATE TABLE parties (id TEXT PRIMARY KEY, company_id TEXT, kind TEXT, code TEXT,
                name_en TEXT, name_ar TEXT, ledger_id INTEGER, gl_account_code TEXT,
                credit_days INTEGER DEFAULT 30, is_active INTEGER DEFAULT 1,
                is_deleted INTEGER DEFAULT 0);
            CREATE TABLE party_ledger (ledger_id INTEGER PRIMARY KEY AUTOINCREMENT,
                company_id TEXT, party_kind TEXT, party_id INTEGER, doc_kind TEXT, doc_id INTEGER,
                doc_no TEXT, entry_date TEXT, debit NUMERIC DEFAULT 0, credit NUMERIC DEFAULT 0,
                currency_code TEXT, note TEXT, journal_entry_id TEXT,
                base_debit NUMERIC, base_credit NUMERIC, exchange_rate NUMERIC,
                created_at TEXT DEFAULT CURRENT_TIMESTAMP);
            CREATE TABLE payment_allocations (allocation_id TEXT PRIMARY KEY, company_id TEXT,
                document_company_id TEXT, party_kind TEXT, party_id INTEGER,
                payment_ledger_id INTEGER, doc_table TEXT, doc_id INTEGER, doc_no TEXT,
                amount NUMERIC, allocated_by TEXT, allocated_at TEXT DEFAULT CURRENT_TIMESTAMP,
                note TEXT, discount_amount NUMERIC DEFAULT 0, doc_amount NUMERIC,
                fx_amount NUMERIC DEFAULT 0, source_kind TEXT, advance_po_doc_id INTEGER,
                clearing_journal_id TEXT, allocation_journal_id TEXT);
            CREATE TABLE payment_allocation_reversal_audit (audit_id TEXT PRIMARY KEY,
                company_id TEXT, allocation_id TEXT, payment_ledger_id INTEGER, doc_table TEXT,
                doc_id INTEGER, document_company_id TEXT, amount NUMERIC, allocated_by TEXT,
                note TEXT, released_by TEXT, reversal_journal_id TEXT,
                released_at TEXT DEFAULT CURRENT_TIMESTAMP);
            CREATE TABLE sales_documents (doc_id INTEGER PRIMARY KEY, company_id TEXT,
                doc_kind TEXT DEFAULT 'SAL', doc_no TEXT, doc_date TEXT, due_date TEXT,
                party_id INTEGER, party_name TEXT, currency_code TEXT DEFAULT 'KWD',
                grand_total NUMERIC DEFAULT 0, paid_amount NUMERIC DEFAULT 0,
                status TEXT DEFAULT 'Posted', is_deleted INTEGER DEFAULT 0);
            CREATE TABLE purchase_documents (doc_id INTEGER PRIMARY KEY, company_id TEXT,
                doc_kind TEXT DEFAULT 'PUR', doc_no TEXT, doc_date TEXT,
                party_id INTEGER, party_name TEXT, currency_code TEXT DEFAULT 'KWD',
                grand_total NUMERIC DEFAULT 0, paid_amount NUMERIC DEFAULT 0,
                withholding_amount NUMERIC DEFAULT 0,
                status TEXT DEFAULT 'Posted', is_deleted INTEGER DEFAULT 0);
            -- Mirrors the migrated schema incl. migration 211
            -- (party_type/party_name/account_code/currency_code/
            -- frequency/alert_days_before + schedule last_alert_date);
            -- the repository inserts/selects those columns, so a
            -- fixture without them fails every collection test.
            CREATE TABLE installments (id TEXT PRIMARY KEY, company_id TEXT, party_code TEXT,
                party_type TEXT NOT NULL DEFAULT 'Customer', party_name TEXT,
                account_code TEXT, currency_code TEXT,
                frequency TEXT NOT NULL DEFAULT 'Monthly',
                alert_days_before INTEGER NOT NULL DEFAULT 1,
                doc_ref TEXT, total_amount NUMERIC, down_payment NUMERIC DEFAULT 0,
                installment_count INTEGER, start_date TEXT, status TEXT DEFAULT 'Active',
                notes TEXT, is_deleted INTEGER DEFAULT 0, created_by TEXT,
                created_at TEXT DEFAULT CURRENT_TIMESTAMP, updated_by TEXT, updated_at TEXT);
            CREATE TABLE installment_schedule (id TEXT PRIMARY KEY, company_id TEXT,
                installment_id TEXT, seq INTEGER, due_date TEXT, amount NUMERIC,
                paid_amount NUMERIC DEFAULT 0, paid_date TEXT, status TEXT DEFAULT 'Due',
                last_alert_date TEXT,
                created_by TEXT, created_at TEXT DEFAULT CURRENT_TIMESTAMP,
                updated_by TEXT, updated_at TEXT);
            CREATE TABLE installment_collections (id TEXT PRIMARY KEY, company_id TEXT,
                installment_id TEXT, schedule_id TEXT, amount NUMERIC, paid_date TEXT,
                cash_account_code TEXT, currency_code TEXT, exchange_rate NUMERIC DEFAULT 1,
                party_ledger_id INTEGER, journal_entry_id TEXT,
                status TEXT DEFAULT 'Posted', created_by TEXT,
                created_at TEXT DEFAULT CURRENT_TIMESTAMP,
                reversed_by TEXT, reversed_at TEXT, reversal_reason TEXT);
            CREATE TABLE cheques (id TEXT PRIMARY KEY, company_id TEXT, direction TEXT,
                cheque_no TEXT, bank_name TEXT, branch_name TEXT, drawer_name TEXT,
                party_account_code TEXT, party_name TEXT, amount NUMERIC, currency_code TEXT,
                exchange_rate NUMERIC DEFAULT 1, issue_date TEXT, due_date TEXT, status TEXT,
                portfolio_account_code TEXT, deposit_bank_account_code TEXT, deposit_date TEXT,
                clearance_date TEXT, endorsed_to_account_code TEXT, bounce_date TEXT,
                bounce_reason TEXT, fees_amount NUMERIC DEFAULT 0, journal_entry_id TEXT,
                notes TEXT, batch_doc_no TEXT, cancel_reason TEXT,
                party_kind TEXT, party_id INTEGER, party_code TEXT,
                endorsed_party_id INTEGER, endorsed_party_code TEXT,
                is_deleted INTEGER DEFAULT 0, created_by TEXT,
                created_at TEXT DEFAULT CURRENT_TIMESTAMP, updated_by TEXT, updated_at TEXT);
            CREATE TABLE purchase_match_policies (company_code TEXT PRIMARY KEY,
                is_enabled INTEGER DEFAULT 0, policy_version INTEGER DEFAULT 1);
            CREATE TABLE purchase_match_evaluations (evaluation_id TEXT, company_code TEXT,
                invoice_doc_id INTEGER, decision TEXT, policy_version INTEGER,
                evaluation_version INTEGER DEFAULT 1);
            CREATE TABLE purchase_match_overrides (company_code TEXT, invoice_doc_id INTEGER,
                evaluation_id TEXT);
            """);
    }

    private void Seed()
    {
        var g = _companyGuid.ToString("D");
        Exec($"""
            INSERT INTO companies VALUES ('{g}', '{Company}', 'KWD', 1, 0);
            INSERT INTO fiscal_years VALUES (1, '{g}', 2026, '', '2026-01-01', '2026-12-31', 1, 0);
            """);
        for (var m = 1; m <= 12; m++)
        {
            var start = new DateOnly(2026, m, 1);
            var end = start.AddMonths(1).AddDays(-1);
            Exec($"""
                INSERT INTO fiscal_periods VALUES ('per-2026-{m:00}', '{g}', 1, {m},
                    '2026-{m:00}', '{start:yyyy-MM-dd}', '{end:yyyy-MM-dd}', 'OPEN');
                """);
        }
        foreach (var code in new[] { "131", "132", "133", "1201", "2201" })
            Exec($"""
                INSERT INTO chart_of_accounts VALUES ('{Guid.NewGuid():D}', '{g}', '{code}',
                    'Account {code}', 'ASSET', 1, 1, 0, 0);
                """);
        Exec($"""
            INSERT INTO parties VALUES ('{Guid.NewGuid():D}', '{Company}', 'C', 'C501',
                'Customer One', NULL, 501, NULL, 30, 1, 0);
            INSERT INTO parties VALUES ('{Guid.NewGuid():D}', '{Company}', 'S', 'S601',
                'Supplier One', NULL, 601, NULL, 30, 1, 0);
            INSERT INTO sales_documents VALUES (1, '{Company}', 'SAL', 'SAL-1', '2026-01-05',
                '2026-02-04', 501, 'Customer One', 'KWD', 250, 0, 'Posted', 0);
            INSERT INTO sales_documents VALUES (2, '{Company}', 'SAL', 'SAL-2', '2026-01-20',
                '2026-02-19', 501, 'Customer One', 'KWD', 200, 0, 'Posted', 0);
            INSERT INTO purchase_documents VALUES (1, '{Company}', 'PUR', 'PUR-1', '2026-01-10',
                601, 'Supplier One', 'KWD', 400, 0, 0, 'Posted', 0);
            INSERT INTO purchase_match_policies VALUES ('{Company}', 0, 1);
            """);
    }

    private void Exec(string sql)
    {
        using var connection = new SqliteConnection(_cs);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var connection = new SqliteConnection(_cs);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    private long ScalarLong(string sql)
        => Convert.ToInt64(Scalar(sql) ?? 0, CultureInfo.InvariantCulture);

    private decimal ScalarDecimal(string sql)
        => Convert.ToDecimal(Scalar(sql) ?? 0, CultureInfo.InvariantCulture);

    private string? ScalarText(string sql)
        => Scalar(sql) is { } v ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    private decimal AccountNetDebit(string accountCode)
        => ScalarDecimal($"""
            SELECT COALESCE(SUM(l.debit - l.credit), 0)
            FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.status IN (1, 2) AND a.account_code = '{accountCode}'
            """);

    private static string FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        throw new InvalidOperationException("Repository root not found.");
    }
}
