// BankHarness — bank statement import proof (migration 141).
// Seeds company BANK1 with real posted GL receipts (600 + 400) and a
// real outgoing cheque 9001 (250) cleared through ChequeService, so
// the bank book side is 600 + 400 - 250 = 750. A CSV statement with
// those three movements plus a 10 bank fee (closing 740) must:
// preview without writing, import 4 lines creating NO journal
// entries, re-import as 0 new / 4 duplicates, suggest exactly the
// three book matches (the cheque by its number), confirm them so
// the Difference becomes exactly the -10 fee, and refuse a
// cross-company import with ACC-5029. OFX (FITID duplicate control)
// and QIF parsing and a malformed-file refusal (ACC-5027) are
// proven on a second statement.
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

const string Actor = "bank-harness";
const string CompanyCode = "BANK1";
const string OtherCompanyCode = "BANK2";
const string Portfolio = "1101";
const string Bank = "1102";
const string Party = "4101";
const string Supplier = "2101";

var root = Path.Combine(Path.GetTempPath(), "bank-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "bank.db");
var cs = $"Data Source={dbPath};";
var companyId = Guid.NewGuid();
var otherCompanyId = Guid.NewGuid();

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

object? Scalar(string sql)
{
    using var connection = new SqliteConnection(cs);
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    return cmd.ExecuteScalar();
}

long Lng(object? value) => value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);

long JournalCount() => Lng(Scalar("SELECT COUNT(*) FROM journal_entries"));
long StatementLineCount(string company) =>
    Lng(Scalar($"SELECT COUNT(*) FROM bank_statement_lines WHERE company_id = '{company}' AND is_deleted = 0"));

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("schema migrates (through 132)", migration.Success, migration.Message);
Check("migration 141 recorded",
    Lng(Scalar("SELECT COUNT(*) FROM schema_migrations WHERE migration_id = '141_bank_statement_import.sql'")) == 1);
var migrationAgain = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("migrator re-run is idempotent", migrationAgain.Success, migrationAgain.Message);
Check("import-key unique index exists",
    Lng(Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='ux_bank_statement_lines_import_key'")) == 1);

Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{companyId:D}', '{CompanyCode}', 'Bank Co', 'Bank Co', 'SAR');");
Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{otherCompanyId:D}', '{OtherCompanyCode}', 'Other Co', 'Other Co', 'SAR');");
foreach (var code in new[] { Portfolio, Bank, Party, Supplier })
    Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_active, is_deleted, is_postable, cost_required) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{code}', 'ASSET', 1, 0, 1, 0);");

var structure = new AccountingStructureRepository("SQLite", cs);
await structure.CreateFiscalYearAsync(companyId, 2026, Actor);

var journal = new JournalRepository("SQLite", cs);
foreach (var (amount, day) in new[] { (600m, 15), (400m, 16) })
{
    await journal.PostDocumentAsync(new GlDocumentRequest(
        companyId, new DateOnly(2026, 11, day), $"Receipt {amount}",
        "TEST-RCPT", Guid.NewGuid().ToString("D"), $"RCPT-{amount}", "SAR", 1m,
        new[]
        {
            new GlLineRequest(Bank, amount, 0m),
            new GlLineRequest(Party, 0m, amount)
        }), Actor);
}

var chequeRepo = new ChequeRepository("SQLite", cs);
var cheques = new ChequeService(chequeRepo, journal);
var cheque = new Cheque
{
    Direction = ChequeDirections.Out,
    ChequeNo = "9001",
    BankName = "Bank A",
    DrawerName = "Supplier",
    PartyName = "Supplier",
    PartyAccountCode = Supplier,
    Amount = 250m,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    IssueDate = new DateOnly(2026, 11, 17),
    DueDate = new DateOnly(2026, 12, 17)
};
var chequeIds = await cheques.SaveBatchAsync(CompanyCode, new List<Cheque> { cheque }, Portfolio, Actor, new DateOnly(2026, 11, 17));
await cheques.ClearAsync(CompanyCode, chequeIds[0], new DateOnly(2026, 11, 20), Actor, Bank, transitionAuthorized: true);

var ops = new OperationsService(new OperationsRepository("SQLite", cs));
var bookLines = await ops.GetBankJournalLinesAsync(CompanyCode, Bank);
Check("book side has 3 posted bank lines totalling 750",
    bookLines.Count == 3 && bookLines.Sum(l => l.Amount) == 750m,
    $"count={bookLines.Count} total={bookLines.Sum(l => l.Amount)}");

var statement = new BankStatement
{
    AccountCode = Bank,
    StatementDate = new DateOnly(2026, 11, 30),
    StatementRef = "STMT-NOV",
    OpeningBalance = 0m,
    ClosingBalance = 740m
};
await ops.SaveBankStatementAsync(CompanyCode, statement, Actor);

var csv = Encoding.UTF8.GetBytes(
    "Date,Reference,Description,Amount\n" +
    "2026-11-15,RCPT-600,Customer receipt,600.00\n" +
    "2026-11-16,,Customer receipt,400.00\n" +
    "2026-11-20,9001,Cheque 9001,-250.00\n" +
    "2026-11-21,FEE-1,Bank fee,-10.00\n");

// ---------------------------------------------------------------- preview
var journalsBefore = JournalCount();
var preview = await ops.PreviewBankImportAsync(CompanyCode, statement.Id, "nov.csv", csv);
Check("preview reads 4 new lines, no duplicates, no errors",
    preview.NewCount == 4 && preview.DuplicateCount == 0 && preview.ErrorCount == 0,
    $"new={preview.NewCount} dup={preview.DuplicateCount} err={preview.ErrorCount}");
Check("preview writes nothing (no statement lines, no journals)",
    StatementLineCount(CompanyCode) == 0 && JournalCount() == journalsBefore);

// ---------------------------------------------------------------- import
var result = await ops.ImportBankStatementAsync(CompanyCode, statement.Id, "nov.csv", csv, Actor);
Check("import brings in 4 lines", result.ImportedLines == 4 && result.DuplicateLines == 0,
    $"imported={result.ImportedLines} dup={result.DuplicateLines}");
Check("import creates no journal entries and no marks",
    JournalCount() == journalsBefore
    && Lng(Scalar($"SELECT COUNT(*) FROM bank_reconciliation_marks WHERE company_id = '{CompanyCode}'")) == 0);
Check("import batch recorded with file hash",
    Lng(Scalar($"SELECT COUNT(*) FROM bank_statement_imports WHERE company_id = '{CompanyCode}' AND imported_lines = 4 AND file_hash IS NOT NULL")) == 1);
Check("import audit row written",
    Lng(Scalar($"SELECT COUNT(*) FROM security_audit_log WHERE company_id = '{CompanyCode}' AND event_type = 'BANK_IMPORT'")) == 1);
Check("imported lines carry provenance",
    Lng(Scalar($"SELECT COUNT(*) FROM bank_statement_lines WHERE company_id = '{CompanyCode}' AND import_key IS NOT NULL AND import_batch_id IS NOT NULL")) == 4);

// ---------------------------------------------------------------- duplicates
var reimport = await ops.ImportBankStatementAsync(CompanyCode, statement.Id, "nov.csv", csv, Actor);
Check("re-import imports zero new lines (4 duplicates)",
    reimport.ImportedLines == 0 && reimport.DuplicateLines == 4 && StatementLineCount(CompanyCode) == 4,
    $"imported={reimport.ImportedLines} dup={reimport.DuplicateLines} lines={StatementLineCount(CompanyCode)}");

// ---------------------------------------------------------------- suggestions
var suggestions = await ops.SuggestBankMatchesAsync(CompanyCode, statement.Id);
Check("suggestions find the 3 book matches, fee stays unmatched",
    suggestions.Count == 3 && suggestions.All(s => s.Amount != -10m),
    $"count={suggestions.Count}");
var chequeSuggestion = suggestions.FirstOrDefault(s => s.Amount == -250m);
Check("cheque line suggested by cheque number",
    chequeSuggestion is not null && chequeSuggestion.Reason == "Cheque" && chequeSuggestion.Score >= 100,
    chequeSuggestion?.ToString() ?? "missing");

var (matched, failed) = await ops.ConfirmBankMatchesAsync(CompanyCode, statement.Id, suggestions, Actor);
Check("confirming suggestions matches 3, fails 0", matched == 3 && failed == 0, $"matched={matched} failed={failed}");

bookLines = await ops.GetBankJournalLinesAsync(CompanyCode, Bank);
var statementLines = await ops.GetBankStatementLinesAsync(CompanyCode, statement.Id);
var totals = OperationsService.ComputeTotals(bookLines, statement, statementLines);
Check("difference is exactly the -10 bank fee after matching",
    totals.Difference == -10m && totals.UnmatchedStatementTotal == -10m && totals.ClearedTotal == 750m,
    $"diff={totals.Difference} unmatched={totals.UnmatchedStatementTotal} cleared={totals.ClearedTotal}");

// ---------------------------------------------------------------- cross-company
string? crossCode = null;
try
{
    await ops.ImportBankStatementAsync(OtherCompanyCode, statement.Id, "nov.csv", csv, Actor);
}
catch (AppError ex) { crossCode = ex.Code; }
Check("cross-company import refused with ACC-5029 and writes nothing",
    crossCode == ErrorCodes.BankImportTargetInvalid && StatementLineCount(OtherCompanyCode) == 0,
    crossCode ?? "no error");

// ---------------------------------------------------------------- malformed
var badCsv = Encoding.UTF8.GetBytes(
    "Date,Reference,Description,Amount\n" +
    "not-a-date,X,Broken row,10.00\n");
string? badCode = null;
try
{
    await ops.ImportBankStatementAsync(CompanyCode, statement.Id, "bad.csv", badCsv, Actor);
}
catch (AppError ex) { badCode = ex.Code; }
Check("malformed file refused whole with ACC-5027",
    badCode == ErrorCodes.BankImportParseFailed && StatementLineCount(CompanyCode) == 4,
    badCode ?? "no error");

// ---------------------------------------------------------------- OFX / QIF
var statement2 = new BankStatement
{
    AccountCode = Bank,
    StatementDate = new DateOnly(2026, 12, 31),
    StatementRef = "STMT-DEC",
    OpeningBalance = 740m,
    ClosingBalance = 800m
};
await ops.SaveBankStatementAsync(CompanyCode, statement2, Actor);
var ofx = Encoding.UTF8.GetBytes(
    "OFXHEADER:100\n<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><BANKACCTFROM><ACCTID>123456</BANKACCTFROM>" +
    "<BANKTRANLIST><DTSTART>20261201<DTEND>20261231" +
    "<STMTTRN><TRNTYPE>CREDIT<DTPOSTED>20261205<TRNAMT>60.00<FITID>FIT-1<NAME>Interest<MEMO>Monthly interest</STMTTRN>" +
    "</BANKTRANLIST><LEDGERBAL><BALAMT>800.00</LEDGERBAL></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>");
var ofxResult = await ops.ImportBankStatementAsync(CompanyCode, statement2.Id, "dec.ofx", ofx, Actor);
var ofxAgain = await ops.ImportBankStatementAsync(CompanyCode, statement2.Id, "dec.ofx", ofx, Actor);
Check("OFX imports once; FITID re-import is a duplicate",
    ofxResult.ImportedLines == 1 && ofxAgain.ImportedLines == 0 && ofxAgain.DuplicateLines == 1,
    $"first={ofxResult.ImportedLines} again={ofxAgain.ImportedLines}/{ofxAgain.DuplicateLines}");
Check("OFX external id preserved",
    Lng(Scalar($"SELECT COUNT(*) FROM bank_statement_lines WHERE company_id = '{CompanyCode}' AND external_id = 'FIT-1'")) == 1);

var qif = Encoding.UTF8.GetBytes("!Type:Bank\nD12/10/2026\nT-25.00\nNCHG-9\nPBank charges\n^\n");
var qifPreview = await ops.PreviewBankImportAsync(CompanyCode, statement2.Id, "dec.qif", qif);
Check("QIF preview reads one new line",
    qifPreview.Format == "QIF" && qifPreview.NewCount == 1 && qifPreview.ErrorCount == 0,
    $"format={qifPreview.Format} new={qifPreview.NewCount} err={qifPreview.ErrorCount}");

Console.WriteLine($"BankHarness: {pass} passed, {fail} failed.");
return fail == 0 ? 0 : 1;
