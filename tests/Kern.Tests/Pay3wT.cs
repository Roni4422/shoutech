using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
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
/// Three-way-match payment guard (PUR-1022): allocation was already
/// blocked per invoice, but a supplier payment voucher or an outgoing
/// cheque put cash in the supplier's hands before any allocation
/// existed, bypassing the Blocked decision (mandatory default: receipt
/// match required, warn above 1%, block above 5%, no-receipt inventory
/// invoice blocked until an auditor releases it). These tests prove
/// the money-out paths now refuse amounts beyond the supplier's
/// eligible (Pass/Warning/released) payable room, while Warning
/// invoices, released blocks, disabled policies, advances, and
/// ordinary expense payments keep working.
/// </summary>
public sealed class PurchaseMatchPaymentGuardTests
{
    private const string CompanyCode = "PM1";
    private const string Actor = "pay3way-tests";

    [Fact]
    public async Task BlockedInvoice_PaymentVoucher_Refused_NothingPosted()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Blocked Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-B1", 1000m, "Blocked");

        var journal = new JournalService(new JournalRepository("SQLite", db.ConnectionString));
        var voucherId = await PaymentVoucherAsync(db, journal, supplier, "PAY-B1", 600m);
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(voucherId, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);
        Assert.Equal(0m, ExecScalar(db,
            $"SELECT COUNT(*) FROM party_ledger WHERE company_id = '{CompanyCode}' AND doc_kind = 'PAY';"));
        Assert.Equal(0m, ExecScalar(db,
            $"SELECT status FROM journal_entries WHERE journal_entry_id = '{voucherId:D}';"));
    }

    [Fact]
    public async Task WarningInvoice_VoucherAllowedUpToEligible_SecondBeyondRoomRefused()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Warning Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-W1", 1000m, "Warning");

        var journal = new JournalService(new JournalRepository("SQLite", db.ConnectionString));
        await journal.PostAsync(await PaymentVoucherAsync(db, journal, supplier, "PAY-W1", 600m), Actor);

        // The unallocated 600 already consumes eligible room: another
        // 500 would necessarily settle something ineligible.
        var tooMuch = await PaymentVoucherAsync(db, journal, supplier, "PAY-W2", 500m);
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(tooMuch, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);

        await journal.PostAsync(await PaymentVoucherAsync(db, journal, supplier, "PAY-W3", 400m), Actor);
        Assert.Equal(1000m, ExecScalar(db,
            $"SELECT COALESCE(SUM(debit), 0) FROM party_ledger WHERE company_id = '{CompanyCode}' AND doc_kind = 'PAY';"));
    }

    [Fact]
    public async Task ReleasedBlockedInvoice_PaymentVoucher_Allowed()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Released Supplier");
        var invoiceId = InsertPurchaseInvoice(db, supplier, "PUR-R1", 1000m, "Blocked");
        Exec(db, $"""
            INSERT INTO purchase_match_overrides
                (override_id, company_code, invoice_doc_id, evaluation_id, previous_decision, released_by, release_reason)
            SELECT '{Guid.NewGuid():D}', '{CompanyCode}', {invoiceId}, evaluation_id, 'Blocked', 'auditor', 'Goods verified on site'
            FROM purchase_match_evaluations WHERE company_code = '{CompanyCode}' AND invoice_doc_id = {invoiceId};
            """);

        var journal = new JournalService(new JournalRepository("SQLite", db.ConnectionString));
        await journal.PostAsync(await PaymentVoucherAsync(db, journal, supplier, "PAY-R1", 1000m), Actor);
        Assert.Equal(1000m, ExecScalar(db,
            $"SELECT COALESCE(SUM(debit), 0) FROM party_ledger WHERE company_id = '{CompanyCode}' AND doc_kind = 'PAY';"));
    }

    [Fact]
    public async Task NoEvaluation_Refused_ExplicitlyDisabledPolicy_Allowed()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Unevaluated Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-N1", 1000m, decision: null);

        var journal = new JournalService(new JournalRepository("SQLite", db.ConnectionString));
        var refused = await PaymentVoucherAsync(db, journal, supplier, "PAY-N1", 100m);
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(refused, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);

        Exec(db, $"""
            INSERT INTO purchase_match_policies
                (company_code, is_enabled, require_receipt_match, price_warning_percent, price_block_percent,
                 tax_warning_percent, tax_block_percent, base_variance_warning_amount, base_variance_block_amount,
                 policy_version)
            VALUES ('{CompanyCode}', 0, 1, 1, 5, 1, 5, 0, 0, 1);
            """);
        await journal.PostAsync(await PaymentVoucherAsync(db, journal, supplier, "PAY-N2", 100m), Actor);
    }

    [Fact]
    public async Task AnonymousPayVoucher_DebitingPayable_Refused_ExpenseVoucher_Allowed()
    {
        using var db = await SeededAsync();
        var journalRepo = new JournalRepository("SQLite", db.ConnectionString);
        var journal = new JournalService(journalRepo);
        var payableId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "2201");
        var expenseId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "401");
        var cashId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "131");

        var anonymous = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 5),
            "Anonymous supplier payment", Actor,
            new[] { new JournalLineRequest(payableId, 100m, 0m), new JournalLineRequest(cashId, 0m, 100m) },
            documentNumber: "PAY-A1");
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(anonymous, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);

        var rent = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 5),
            "Rent payment", Actor,
            new[] { new JournalLineRequest(expenseId, 100m, 0m), new JournalLineRequest(cashId, 0m, 100m) },
            documentNumber: "PAY-A2");
        await journal.PostAsync(rent, Actor);
    }

    [Fact]
    public async Task OutgoingCheque_BlockedSupplier_Refused_NoGlNoCheque()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Blocked Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-B1", 1000m, "Blocked");

        var service = Cheques(db);
        var error = await Assert.ThrowsAsync<AppError>(() => service.SaveBatchAsync(
            CompanyCode, new List<Cheque> { OutgoingCheque("7001", "Blocked Supplier", "2201", 600m) },
            "1101", Actor, new DateOnly(2026, 3, 5)));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);
        Assert.Equal(0m, ExecScalar(db, "SELECT COUNT(*) FROM cheques;"));
        Assert.Equal(0m, ExecScalar(db,
            "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'CHQ-ISSUE';"));
    }

    [Fact]
    public async Task OutgoingCheque_WarningSupplier_Allowed_ConsumesRoom_BatchSplitRefused()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Warning Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-W1", 1000m, "Warning");

        var service = Cheques(db);
        // Splitting one over-room payment into two cheques in one
        // batch must not pass piece by piece.
        var split = await Assert.ThrowsAsync<AppError>(() => service.SaveBatchAsync(
            CompanyCode,
            new List<Cheque>
            {
                OutgoingCheque("7001", "Warning Supplier", "2201", 600m),
                OutgoingCheque("7002", "Warning Supplier", "2201", 600m)
            },
            "1101", Actor, new DateOnly(2026, 3, 5)));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, split.Code);
        Assert.Equal(0m, ExecScalar(db, "SELECT COUNT(*) FROM cheques;"));

        await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { OutgoingCheque("7003", "Warning Supplier", "2201", 600m) },
            "1101", Actor, new DateOnly(2026, 3, 5));

        // The outstanding cheque consumes room against vouchers too.
        var journal = new JournalService(new JournalRepository("SQLite", db.ConnectionString));
        var tooMuch = await PaymentVoucherAsync(db, journal, supplier, "PAY-W9", 500m);
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(tooMuch, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);
        await journal.PostAsync(await PaymentVoucherAsync(db, journal, supplier, "PAY-W10", 400m), Actor);
    }

    [Fact]
    public async Task OutgoingCheque_UnidentifiedSupplier_Refused_ExpenseCheque_Allowed()
    {
        using var db = await SeededAsync();
        var service = Cheques(db);
        var error = await Assert.ThrowsAsync<AppError>(() => service.SaveBatchAsync(
            CompanyCode, new List<Cheque> { OutgoingCheque("7001", "Nobody Known", "2201", 100m) },
            "1101", Actor, new DateOnly(2026, 3, 5)));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);

        await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { OutgoingCheque("7002", "Nobody Known", "401", 100m) },
            "1101", Actor, new DateOnly(2026, 3, 5));
        Assert.Equal(1m, ExecScalar(db, "SELECT COUNT(*) FROM cheques;"));
    }

    [Fact]
    public async Task EndorseToPayable_Refused_EndorseToSupplierGlAccount_AllowedWhenEligible()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Warning Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-W1", 1000m, "Warning");
        Exec(db, $"UPDATE parties SET gl_account_code = '2202' WHERE company_id = '{CompanyCode}' AND kind = 'S' AND code = 'SUP-1';");

        var service = Cheques(db);
        var incoming = new Cheque
        {
            Direction = ChequeDirections.In,
            ChequeNo = "8001",
            BankName = "Bank A",
            DrawerName = "Customer One",
            PartyName = "Customer One",
            PartyAccountCode = "1201",
            Amount = 500m,
            CurrencyCode = "SAR",
            ExchangeRate = 1m,
            IssueDate = new DateOnly(2026, 3, 5),
            DueDate = new DateOnly(2026, 4, 5)
        };
        var ids = await service.SaveBatchAsync(CompanyCode, new List<Cheque> { incoming },
            "1101", Actor, new DateOnly(2026, 3, 5));

        // transitionAuthorized: the caller holds VCH.SECURITY.MANAGE,
        // so the refusal below is the matching guard (PUR-1022),
        // not a permission denial masking it.
        var error = await Assert.ThrowsAsync<AppError>(() => service.EndorseAsync(
            CompanyCode, ids[0], "2201", new DateOnly(2026, 3, 6), Actor, transitionAuthorized: true));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);
        Assert.Equal(ChequeStatuses.InPortfolio, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);

        await service.EndorseAsync(CompanyCode, ids[0], "2202", new DateOnly(2026, 3, 6), Actor, transitionAuthorized: true);
        Assert.Equal(ChequeStatuses.Endorsed, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);
    }

    [Fact]
    public async Task Clearance_BlockedAfterIssue_Refused_ReleasedClearance_Allowed()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Warning Supplier");
        var invoiceId = InsertPurchaseInvoice(db, supplier, "PUR-W1", 1000m, "Warning");

        var service = Cheques(db);
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { OutgoingCheque("7001", "Warning Supplier", "2201", 600m) },
            "1101", Actor, new DateOnly(2026, 3, 5));

        // Re-evaluation blocks the invoice after the cheque was issued.
        var blockedEvaluationId = Guid.NewGuid();
        Exec(db, $"""
            INSERT INTO purchase_match_evaluations
                (evaluation_id, company_code, invoice_doc_id, evaluation_version, policy_version,
                 decision, reason_codes_json, policy_snapshot_json, result_snapshot_json, evaluated_by)
            VALUES ('{blockedEvaluationId:D}', '{CompanyCode}', {invoiceId}, 2, 1,
                    'Blocked', '["PURCHASE_PRICE_VARIANCE_BLOCKED"]', char(123) || char(125), char(123) || char(125), '{Actor}');
            """);
        var error = await Assert.ThrowsAsync<AppError>(() => service.ClearAsync(
            CompanyCode, ids[0], new DateOnly(2026, 3, 10), Actor, "1102", transitionAuthorized: true));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);
        Assert.Equal(ChequeStatuses.Issued, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);

        Exec(db, $"""
            INSERT INTO purchase_match_overrides
                (override_id, company_code, invoice_doc_id, evaluation_id, previous_decision, released_by, release_reason)
            VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', {invoiceId}, '{blockedEvaluationId:D}',
                    'Blocked', 'auditor', 'Price variance accepted');
            """);
        await service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 3, 10), Actor, "1102", transitionAuthorized: true);
        Assert.Equal(ChequeStatuses.Cleared, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);
    }

    [Fact]
    public async Task ClearedCheque_StillConsumesRoom_SecondPaymentRefused()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Mixed Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-W1", 1000m, "Warning");
        InsertPurchaseInvoice(db, supplier, "PUR-B1", 1000m, "Blocked");

        var service = Cheques(db);
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { OutgoingCheque("7001", "Mixed Supplier", "2201", 1000m) },
            "1101", Actor, new DateOnly(2026, 3, 5));
        await service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 3, 10), Actor, "1102", transitionAuthorized: true);
        Assert.Equal(ChequeStatuses.Cleared, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);

        // Collection must not free the eligible room: the cleared
        // cheque already paid the Warning invoice's 1000, so any
        // further payment can only settle the Blocked invoice.
        var journal = new JournalService(new JournalRepository("SQLite", db.ConnectionString));
        var voucher = await PaymentVoucherAsync(db, journal, supplier, "PAY-C1", 100m);
        var voucherError = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(voucher, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, voucherError.Code);

        var chequeError = await Assert.ThrowsAsync<AppError>(() => service.SaveBatchAsync(
            CompanyCode, new List<Cheque> { OutgoingCheque("7002", "Mixed Supplier", "2201", 100m) },
            "1101", Actor, new DateOnly(2026, 3, 11)));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, chequeError.Code);
    }

    [Fact]
    public async Task EndorsedCheque_StillConsumesRoom()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Warning Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-W1", 1000m, "Warning");
        Exec(db, $"UPDATE parties SET gl_account_code = '2202' WHERE company_id = '{CompanyCode}' AND kind = 'S' AND code = 'SUP-1';");

        var service = Cheques(db);
        var incoming = new Cheque
        {
            Direction = ChequeDirections.In,
            ChequeNo = "8001",
            BankName = "Bank A",
            DrawerName = "Customer One",
            PartyName = "Customer One",
            PartyAccountCode = "1201",
            Amount = 600m,
            CurrencyCode = "SAR",
            ExchangeRate = 1m,
            IssueDate = new DateOnly(2026, 3, 5),
            DueDate = new DateOnly(2026, 4, 5)
        };
        var ids = await service.SaveBatchAsync(CompanyCode, new List<Cheque> { incoming },
            "1101", Actor, new DateOnly(2026, 3, 5));
        await service.EndorseAsync(CompanyCode, ids[0], "2202", new DateOnly(2026, 3, 6), Actor, transitionAuthorized: true);

        var journal = new JournalService(new JournalRepository("SQLite", db.ConnectionString));
        var tooMuch = await PaymentVoucherAsync(db, journal, supplier, "PAY-E1", 500m);
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(tooMuch, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);
        await journal.PostAsync(await PaymentVoucherAsync(db, journal, supplier, "PAY-E2", 400m), Actor);
    }

    [Fact]
    public async Task ManualJournal_DebitingSupplierPayable_Refused_ExpenseAndReclassAllowed()
    {
        using var db = await SeededAsync();
        var supplier = await SaveSupplierAsync(db, "SUP-1", "Blocked Supplier");
        InsertPurchaseInvoice(db, supplier, "PUR-B1", 1000m, "Blocked");
        Exec(db, $"UPDATE parties SET gl_account_code = '2202' WHERE company_id = '{CompanyCode}' AND kind = 'S' AND code = 'SUP-1';");

        var journalRepo = new JournalRepository("SQLite", db.ConnectionString);
        var journal = new JournalService(journalRepo);
        var payableId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "2201");
        var supplierGlId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "2202");
        var expenseId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "401");
        var cashId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "131");

        // A manual JV is not a way around the block: Dr payable /
        // Cr cash pays the supplier exactly like a voucher does.
        var manualPay = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 5),
            "Manual supplier payment", Actor,
            new[] { new JournalLineRequest(payableId, 100m, 0m), new JournalLineRequest(cashId, 0m, 100m) },
            documentNumber: "JV-9001");
        var error = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(manualPay, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);
        Assert.Equal(0m, ExecScalar(db,
            "SELECT status FROM journal_entries WHERE journal_entry_id = '" + manualPay.ToString("D") + "';"));

        // The supplier's own GL account is a payable account too.
        var manualSupplierGl = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 5),
            "Manual supplier GL payment", Actor,
            new[] { new JournalLineRequest(supplierGlId, 100m, 0m), new JournalLineRequest(cashId, 0m, 100m) },
            documentNumber: "JV-9002");
        var glError = await Assert.ThrowsAsync<AppError>(() => journal.PostAsync(manualSupplierGl, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, glError.Code);

        // Ordinary expense JV and a pure payable-to-payable
        // reclassification (net payable debit zero) still post.
        var rent = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 5),
            "Rent accrual", Actor,
            new[] { new JournalLineRequest(expenseId, 100m, 0m), new JournalLineRequest(cashId, 0m, 100m) },
            documentNumber: "JV-9003");
        await journal.PostAsync(rent, Actor);

        var reclass = await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 5),
            "Payable reclassification", Actor,
            new[] { new JournalLineRequest(supplierGlId, 100m, 0m), new JournalLineRequest(payableId, 0m, 100m) },
            documentNumber: "JV-9004");
        await journal.PostAsync(reclass, Actor);
    }

    // ------------------------------------------------------------ helpers

    private static ChequeService Cheques(TestDb db)
        => new(new ChequeRepository("SQLite", db.ConnectionString),
               new JournalRepository("SQLite", db.ConnectionString));

    private static Cheque OutgoingCheque(string no, string partyName, string accountCode, decimal amount) => new()
    {
        Direction = ChequeDirections.Out,
        ChequeNo = no,
        BankName = "Bank A",
        DrawerName = partyName,
        PartyName = partyName,
        PartyAccountCode = accountCode,
        Amount = amount,
        CurrencyCode = "SAR",
        ExchangeRate = 1m,
        IssueDate = new DateOnly(2026, 3, 5),
        DueDate = new DateOnly(2026, 4, 5)
    };

    private static async Task<Party> SaveSupplierAsync(TestDb db, string code, string name)
    {
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        var party = new Party { Kind = "S", Code = code, NameEn = name, CreditLimit = 0m };
        await repo.SavePartyAsync(CompanyCode, party, Actor);
        Assert.True(party.LedgerId > 0);
        return party;
    }

    private static long InsertPurchaseInvoice(TestDb db, Party supplier, string docNo, decimal total, string? decision)
    {
        var invoiceId = (long)ExecScalar(db, $"""
            INSERT INTO purchase_documents
                (company_id, doc_kind, doc_no, doc_date, party_id, party_name, currency_code, grand_total, paid_amount, status)
            VALUES ('{CompanyCode}', 'PUR', '{docNo}', '2026-03-01', {supplier.LedgerId}, '{supplier.NameEn}', 'SAR',
                    {total.ToString(CultureInfo.InvariantCulture)}, 0, 'Posted');
            SELECT last_insert_rowid();
            """);
        Exec(db, $"""
            INSERT INTO party_ledger
                (company_id, party_kind, party_id, doc_kind, doc_id, doc_no, entry_date, debit, credit, currency_code)
            VALUES ('{CompanyCode}', 'S', {supplier.LedgerId}, 'PUR', {invoiceId}, '{docNo}', '2026-03-01', 0,
                    {total.ToString(CultureInfo.InvariantCulture)}, 'SAR');
            """);
        if (decision is not null)
            Exec(db, $"""
                INSERT INTO purchase_match_evaluations
                    (evaluation_id, company_code, invoice_doc_id, evaluation_version, policy_version,
                     decision, reason_codes_json, policy_snapshot_json, result_snapshot_json, evaluated_by)
                VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', {invoiceId}, 1, 1,
                        '{decision}', '[]', char(123) || char(125), char(123) || char(125), '{Actor}');
                """);
        return invoiceId;
    }

    private static async Task<Guid> PaymentVoucherAsync(
        TestDb db, JournalService journal, Party supplier, string docNo, decimal amount)
    {
        var journalRepo = new JournalRepository("SQLite", db.ConnectionString);
        var payableId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "2201");
        var cashId = await journalRepo.ResolveAccountIdAsync(db.CompanyId, "131");
        return await journal.CreateDraftAsync(db.CompanyId, new DateOnly(2026, 3, 5),
            $"Supplier payment {docNo}", Actor,
            new[] { new JournalLineRequest(payableId, amount, 0m), new JournalLineRequest(cashId, 0m, amount) },
            documentNumber: docNo,
            partyLink: new VoucherPartyLinkRequest(
                CompanyCode, "S", supplier.LedgerId, supplier.Code, "PAY", docNo, amount, "SAR"));
    }

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public required Guid CompanyId { get; init; }
        public string ConnectionString => $"Data Source={DbPath};";
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "pay3way-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "pay3way.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";

        File.Copy(await TemplateDbAsync(), dbPath);

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ($id, $code, 'Match Test Co', 'Match Test Co', 'SAR');";
            cmd.Parameters.AddWithValue("$id", companyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", CompanyCode);
            cmd.ExecuteNonQuery();
        }

        var structure = new AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            foreach (var (code, name, type) in new[]
            {
                ("131", "Cash", "ASSET"), ("1101", "Cheques Portfolio", "ASSET"), ("1102", "Bank", "ASSET"),
                ("1201", "Receivable", "ASSET"), ("1216", "Advances to Suppliers", "ASSET"),
                ("2201", "Payable", "LIABILITY"), ("2202", "Supplier Payable A", "LIABILITY"),
                ("2206", "Customer Advances", "LIABILITY"),
                ("301", "Sales", "REVENUE"), ("401", "COGS", "EXPENSE"), ("2104", "Retained Earnings", "EQUITY")
            })
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO chart_of_accounts
                        (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted)
                    VALUES ($id, $company, $code, $name, $type, 1, 1, 0);
                    """;
                cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("$company", companyId.ToString("D"));
                cmd.Parameters.AddWithValue("$code", code);
                cmd.Parameters.AddWithValue("$name", name);
                cmd.Parameters.AddWithValue("$type", type);
                cmd.ExecuteNonQuery();
            }
        }

        return new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
    }

    // Full migration apply is the expensive part of seeding and is
    // identical for every test: apply once per process to a template
    // file, then copy it. Tests still get isolated databases.
    private static readonly SemaphoreSlim TemplateLock = new(1, 1);
    private static string? _templateDb;

    private static async Task<string> TemplateDbAsync()
    {
        if (_templateDb is not null) return _templateDb;
        await TemplateLock.WaitAsync();
        try
        {
            if (_templateDb is not null) return _templateDb;
            var template = Path.Combine(Path.GetTempPath(),
                "pay3way-template-" + Environment.ProcessId + ".db");
            if (File.Exists(template)) File.Delete(template);
            Assert.True((await SchemaMigrator.ApplyAllAsync("SQLite", template)).Success);
            using (var connection = new SqliteConnection($"Data Source={template};"))
            {
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode=DELETE;";
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
            return _templateDb = template;
        }
        finally
        {
            TemplateLock.Release();
        }
    }

    private static void Exec(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static decimal ExecScalar(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
