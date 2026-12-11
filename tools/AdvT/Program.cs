// AdvHarness — customer advance as independent liability (165).
//   A: schema objects + 2206 seed + refund permission.
//   B: advance receipt credits 2206, never receivable; ADV ledger.
//   C: allocation clears Dr 2206 / Cr 1201; over-allocation refused.
//   D: refund guards (SAL-7032/7033), partial refund, audit row.
//   E: voucher reversal blocked while consumed/refunded; refund
//      reversal and unallocation restore; voucher reversal nets zero.
//   F: advance crediting receivable is rejected at posting.
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

const string Actor = "adv-harness";
const string CompanyCode = "ADVH";

var root = Path.Combine(Path.GetTempPath(), "adv-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "advh.db");
var cs = $"Data Source={dbPath};";
var companyId = Guid.NewGuid();

var pass = 0;
var fail = 0;
void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}

void Exec(string sql)
{
    using var connection = new SqliteConnection(cs);
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
}

decimal Scalar(string sql)
{
    using var connection = new SqliteConnection(cs);
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    var value = cmd.ExecuteScalar();
    return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
}

decimal GlNet(string account)
    => Scalar($"SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id=l.account_id JOIN journal_entries j ON j.journal_entry_id=l.journal_entry_id WHERE a.account_code='{account}' AND j.status IN (1,2)");

async Task<string> CatchCode(Func<Task> action)
{
    try { await action(); return string.Empty; }
    catch (AppError ex) { return ex.Code; }
    catch (Exception ex) { return "OTHER:" + ex.GetType().Name; }
}

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A0 schema migrates through 165", migration.Success, migration.Message);
Check("A1 refund table + allocation journal column exist",
    Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='customer_advance_refunds'") == 1
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('payment_allocations') WHERE name='allocation_journal_id'") == 1);
Check("A2 refund permission seeded sensitive",
    Scalar("SELECT COUNT(*) FROM permissions WHERE permission_code='ACC.PAYREC.REFUND_ADVANCE' AND is_sensitive=1") == 1);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(CompanyCode, "Adv Harness Co", "Adv Harness Co");

Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{companyId:D}', '{CompanyCode}', 'ADVH Co', 'ADVH Co', 'SAR');");
var structure = new AccountingStructureRepository("SQLite", cs);
await structure.CreateFiscalYearAsync(companyId, 2026, Actor);
foreach (var (code, name, type) in new[]
{
    ("131", "Cash", "ASSET"), ("1201", "Receivable", "ASSET"),
    ("2206", "Customer Advances", "LIABILITY"), ("301", "Sales", "REVENUE")
})
    Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);");

var master = new MasterCardRepository("SQLite", cs);
var customer = new Party { Kind = "C", Code = "CUST-ADV", NameEn = "Advance Customer" };
await master.SavePartyAsync(CompanyCode, customer, Actor);
Check("A3 customer saved with ledger id", customer.LedgerId > 0);

var journalRepo = new JournalRepository("SQLite", cs);
var journal = new JournalService(journalRepo);
var recon = new ReconciliationRepository("SQLite", cs);

async Task<Guid> AdvanceVoucher(string docNo, decimal amount, string creditAccount = "2206")
{
    var cashId = await journalRepo.ResolveAccountIdAsync(companyId, "131");
    var creditId = await journalRepo.ResolveAccountIdAsync(companyId, creditAccount);
    var id = await journal.CreateDraftAsync(companyId, new DateOnly(2026, 3, 5),
        $"Customer advance {docNo}", Actor,
        new[] { new JournalLineRequest(cashId, amount, 0m), new JournalLineRequest(creditId, 0m, amount) },
        documentNumber: docNo,
        partyLink: new VoucherPartyLinkRequest(CompanyCode, "C", customer.LedgerId,
            customer.Code, "RCV", docNo, amount, "SAR", null, IsAdvance: true));
    await journal.PostAsync(id, Actor);
    return id;
}

// ---------------------------------------------------------------- B
var voucherId = await AdvanceVoucher("RCV-ADV-1", 1000m);
Check("B1 advance credits 2206 liability", GlNet("2206") == -1000m, GlNet("2206").ToString(CultureInfo.InvariantCulture));
Check("B2 receivable untouched", GlNet("1201") == 0m);
Check("B3 ADV credit ledger entry",
    Scalar($"SELECT COUNT(*) FROM party_ledger WHERE company_id='{CompanyCode}' AND party_kind='C' AND doc_kind='ADV' AND credit=1000") == 1);
var advance = (await recon.GetPaymentsAsync(CompanyCode, "C")).Single();
Check("B4 offered as advance with full availability", advance.IsAdvance && advance.Available == 1000m);

// ---------------------------------------------------------------- C
Exec($"INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_id, party_name, currency_code, grand_total, paid_amount, status) VALUES ('{CompanyCode}', 'SAL', 'SAL-ADV-1', '2026-03-01', {customer.LedgerId}, 'Advance Customer', 'SAR', 800, 0, 'Posted');");
var invoiceId = (long)Scalar("SELECT doc_id FROM sales_documents WHERE doc_no='SAL-ADV-1'");
var allocationId = await recon.AllocateAsync(CompanyCode, "C", advance.LedgerId, "SALES", invoiceId, 600m, Actor, "Advance applied");
Check("C1 invoice settled 600", Scalar($"SELECT paid_amount FROM sales_documents WHERE doc_id={invoiceId}") == 600m);
Check("C2 clearing Dr 2206 / Cr 1201", GlNet("2206") == -400m && GlNet("1201") == -600m,
    $"{GlNet("2206")}/{GlNet("1201")}");
Check("C3 allocation provenance ADVANCE + clearing journal",
    Scalar($"SELECT COUNT(*) FROM payment_allocations WHERE allocation_id='{allocationId:D}' AND source_kind='ADVANCE' AND clearing_journal_id IS NOT NULL") == 1);
var overAlloc = await CatchCode(() => recon.AllocateAsync(CompanyCode, "C", advance.LedgerId, "SALES", invoiceId, 401m, Actor));
Check("C4 over-allocation refused", overAlloc.Length > 0, overAlloc);

// ---------------------------------------------------------------- D
var badAccount = await CatchCode(() => recon.RefundCustomerAdvanceAsync(CompanyCode, advance.LedgerId, 100m, "2206", Actor));
Check("D1 refund to liability refused SAL-7032", badAccount == ErrorCodes.CustomerAdvanceInvalid, badAccount);
var tooMuch = await CatchCode(() => recon.RefundCustomerAdvanceAsync(CompanyCode, advance.LedgerId, 401m, "131", Actor));
Check("D2 refund beyond remainder refused SAL-7033", tooMuch == ErrorCodes.CustomerAdvanceRefundExceedsAvailable, tooMuch);
var refundJournalId = await recon.RefundCustomerAdvanceAsync(CompanyCode, advance.LedgerId, 400m, "131", Actor, "Remainder back");
Check("D3 refund extinguishes 2206", GlNet("2206") == 0m, GlNet("2206").ToString(CultureInfo.InvariantCulture));
Check("D4 cash net 600 (1000 in, 400 out)", GlNet("131") == 600m);
Check("D5 refund row + audit in transaction",
    Scalar($"SELECT COUNT(*) FROM customer_advance_refunds WHERE advance_ledger_id={advance.LedgerId} AND amount=400 AND status='Posted' AND journal_entry_id='{refundJournalId:D}'") == 1
    && Scalar($"SELECT COUNT(*) FROM security_audit_log WHERE company_id='{CompanyCode}' AND event_type='CUSTOMER_ADVANCE_REFUND'") == 1);
Check("D6 nothing left available", (await recon.GetPaymentsAsync(CompanyCode, "C")).Count == 0);

// ---------------------------------------------------------------- E
var blocked = await CatchCode(() => journal.ReverseAsync(voucherId, Actor));
Check("E1 voucher reversal blocked while consumed/refunded",
    blocked == ErrorCodes.AdvanceReversalBlockedWhileConsumed, blocked);
await journal.ReverseAsync(refundJournalId, Actor);
var restored = (await recon.GetPaymentsAsync(CompanyCode, "C")).Single();
Check("E2 refund reversal restores 400 available", restored.Available == 400m && restored.Refunded == 0m,
    $"{restored.Available}/{restored.Refunded}");
Check("E3 refund row flipped to Reversed",
    Scalar($"SELECT COUNT(*) FROM customer_advance_refunds WHERE journal_entry_id='{refundJournalId:D}' AND status='Reversed'") == 1);
await recon.UnallocateAsync(CompanyCode, allocationId, Actor);
Check("E4 unallocation restores liability + invoice",
    GlNet("2206") == -1000m && GlNet("1201") == 0m
    && Scalar($"SELECT paid_amount FROM sales_documents WHERE doc_id={invoiceId}") == 0m);
await journal.ReverseAsync(voucherId, Actor);
Check("E5 voucher reversal nets liability to zero",
    GlNet("2206") == 0m && (await recon.GetPaymentsAsync(CompanyCode, "C")).Count == 0);

// ---------------------------------------------------------------- F
var badShape = await CatchCode(() => AdvanceVoucher("RCV-ADV-BAD", 400m, creditAccount: "1201"));
Check("F1 advance crediting receivable rejected", badShape.Length > 0, badShape);
Check("F2 no ADV entry from rejected voucher",
    Scalar($"SELECT COUNT(*) FROM party_ledger WHERE company_id='{CompanyCode}' AND doc_kind='ADV' AND credit=400") == 0);

Console.WriteLine($"AdvHarness: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
