// TaxProgHarness — multi-tax-programs proof (SQLite, real posting code).
//   A: schema 131/132 objects exist; programs + codes load per program.
//   B: purchase invoice under DEFAULT (SA VAT 15%) + WHT program
//      withholding 5%: per-program GL splits and register rows.
//   C: sales invoice choosing the JO tax system at the invoice tax
//      field: JO GL account, register program JO, persisted + reloaded.
//   D: a line code from another system is refused at posting and
//      writes nothing.
//   E: reversal of the JO invoice mirrors GL + register exactly.
//   F: per-program tax report reconciles to the register/GL.
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

const string Actor = "taxprog-harness";
const string CompanyCode = "TPH";

var root = Path.Combine(Path.GetTempPath(), "taxprog-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "tph.db");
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

string ScalarText(string sql)
{
    using var connection = new SqliteConnection(cs);
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
}

(decimal Debit, decimal Credit) Gl(string sourceType, long sourceId, string account)
    => (Scalar($"SELECT COALESCE(SUM(l.debit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id=l.account_id JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.source_doc_type='{sourceType}' AND e.source_doc_id='{sourceId}' AND e.company_id='{companyId:D}' AND a.account_code='{account}' AND e.status=1"),
        Scalar($"SELECT COALESCE(SUM(l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id=l.account_id JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.source_doc_type='{sourceType}' AND e.source_doc_id='{sourceId}' AND e.company_id='{companyId:D}' AND a.account_code='{account}' AND e.status=1"));

decimal GlAccountNet(string account)
    => Scalar($"SELECT COALESCE(SUM(l.debit)-SUM(l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id=l.account_id JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.company_id='{companyId:D}' AND a.account_code='{account}' AND e.status=1");

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A0 schema migrates (through 132)", migration.Success, migration.Message);
Check("A1 migrations 131/132 objects exist",
    Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tax_programs'") == 1
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('company_tax_rules') WHERE name='program_code'") == 1
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('tax_transactions') WHERE name='program_code'") == 1
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('tax_programs') WHERE name='country_code'") == 1
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('sales_documents') WHERE name='tax_program_code'") == 1
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('purchase_documents') WHERE name='tax_program_code'") == 1);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(CompanyCode, "TaxProg Harness Co", "TaxProg Harness Co");
AppHost.Permissions.GrantAllCatalogPermissions(Actor);

Exec($"INSERT INTO companies (company_id, company_code, company_name, company_name_en) VALUES ('{companyId:D}', '{CompanyCode}', 'TPH Co', 'TPH Co');");
Exec($"""
    INSERT INTO company_tax_settings(company_code, country_code, tax_enabled, tax_scheme) VALUES ('{CompanyCode}', 'SA', 1, 'VAT');
    INSERT INTO tax_programs (company_code, program_code, program_name, program_kind, calculation_basis, compounding_order, liability_account_code, recoverable_account_code, effective_from, is_default, is_active, created_by, country_code)
      VALUES ('{CompanyCode}', 'DEFAULT', 'Saudi Arabia tax', 'VAT', 'Exclusive', 0, '2205', '1205', '2026-01-01', 1, 1, '{Actor}', 'SA');
    INSERT INTO tax_programs (company_code, program_code, program_name, program_kind, calculation_basis, compounding_order, liability_account_code, recoverable_account_code, effective_from, is_default, is_active, created_by, country_code)
      VALUES ('{CompanyCode}', 'JO', 'Jordan tax', 'SALES', 'Exclusive', 0, '2206', '1206', '2026-01-01', 0, 1, '{Actor}', 'JO');
    INSERT INTO tax_programs (company_code, program_code, program_name, program_kind, calculation_basis, compounding_order, liability_account_code, recoverable_account_code, effective_from, is_default, is_active, created_by, country_code)
      VALUES ('{CompanyCode}', 'WHT', 'Withholding tax', 'WITHHOLDING', 'Exclusive', 1, '2215', '', '2026-01-01', 0, 1, '{Actor}', 'SA');
    INSERT INTO company_tax_rules (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment, rate, calculation_mode, is_recoverable, output_account_code, input_account_code, effective_from, is_default, is_active, program_code)
      VALUES ('{CompanyCode}', 'SA', 'SA-VAT15', 'Saudi VAT 15%', 'VAT', 'Standard', 15, 'Exclusive', 1, '2205', '1205', '2026-01-01', 1, 1, 'DEFAULT');
    INSERT INTO company_tax_rules (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment, rate, calculation_mode, is_recoverable, output_account_code, input_account_code, effective_from, is_default, is_active, program_code)
      VALUES ('{CompanyCode}', 'JO', 'JO-GST16', 'Jordan GST 16%', 'GST', 'Standard', 16, 'Exclusive', 1, '2206', '1206', '2026-01-01', 1, 1, 'JO');
    INSERT INTO company_tax_rules (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment, rate, calculation_mode, is_recoverable, output_account_code, input_account_code, effective_from, is_default, is_active, is_withholding, withholding_account_code, withholding_threshold_amount, withholding_threshold_mode, program_code)
      VALUES ('{CompanyCode}', 'SA', 'WHT5', 'Withholding 5%', 'WITHHOLDING', 'Withholding', 5, 'Exclusive', 0, '', '2215', '2026-01-01', 0, 1, 1, '2215', NULL, 'PerDocument', 'WHT');
    """);

var structure = new AccountingStructureRepository("SQLite", cs);
await structure.CreateFiscalYearAsync(companyId, 2026, Actor);

foreach (var (code, name, type) in new[]
{
    ("131", "Cash", "ASSET"), ("132", "Bank", "ASSET"), ("1201", "Receivable", "ASSET"), ("1203", "Inventory", "ASSET"),
    ("1205", "Input VAT SA", "ASSET"), ("1206", "Input GST JO", "ASSET"), ("2201", "Payable", "LIABILITY"),
    ("2205", "Output VAT SA", "LIABILITY"), ("2206", "Output GST JO", "LIABILITY"),
    ("2215", "Withholding Tax Payable", "LIABILITY"), ("301", "Sales", "REVENUE"), ("302", "Sales Returns", "REVENUE"),
    ("401", "COGS", "EXPENSE"), ("402", "Purchases", "EXPENSE"), ("403", "Purchase Returns", "EXPENSE"), ("415", "PPV", "EXPENSE")
})
    Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);");

Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item 42', 1, 0, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name, warehouse_name_en, is_active, is_deleted) VALUES (1, '{CompanyCode}', 'WH-01', 'Main', 'Main', 1, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{CompanyCode}', 1, 42, 1000, 0, 40, 40, 40000, 0);");

async Task<Party> SavePartyAsync(string kind, string code)
{
    var repo = new MasterCardRepository("SQLite", cs);
    var party = new Party { Kind = kind, Code = code, NameEn = "Harness Party", CreditLimit = 1000000m };
    await repo.SavePartyAsync(CompanyCode, party, Actor);
    return party;
}

var supplier = await SavePartyAsync("S", "SUP-TP");
var customer = await SavePartyAsync("C", "CUS-TP");

// ------------------------------------------------- A: program code lists
var docDate = new DateTime(2026, 3, 10);
var defaultCodes = TaxSvc.LoadCodes(docDate, "DEFAULT");
var joCodes = TaxSvc.LoadCodes(docDate, "JO");
Check("A2 default tax system is DEFAULT", TaxSvc.GetDefaultProgramCode() == "DEFAULT", TaxSvc.GetDefaultProgramCode());
Check("A3 DEFAULT codes contain SA-VAT15 only",
    defaultCodes.Count == 1 && defaultCodes[0].Code == "SA-VAT15" && defaultCodes[0].ProgramCode == "DEFAULT",
    string.Join(",", defaultCodes.Select(c => c.Code)));
Check("A4 JO codes contain JO-GST16 only (filtered by chosen system)",
    joCodes.Count == 1 && joCodes[0].Code == "JO-GST16" && joCodes[0].ProgramCode == "JO",
    string.Join(",", joCodes.Select(c => c.Code)));
Check("A5 country pack application creates the AE program with review-required rules",
    TaxSvc.ApplyCountryPack("AE") == "AE"
    && Scalar($"SELECT COUNT(*) FROM tax_programs WHERE company_code='{CompanyCode}' AND program_code='AE' AND country_code='AE'") == 1
    && Scalar($"SELECT COUNT(*) FROM company_tax_rules WHERE company_code='{CompanyCode}' AND program_code='AE' AND data_status='BASELINE_REVIEW_REQUIRED'") >= 1);

// -------------------------------------- B: purchase VAT + withholding
var purchase = new InvDoc
{
    Kind = InvDocKind.PurchaseInvoice,
    DocNo = InvRepo.NextDocNo(InvDocKind.PurchaseInvoice),
    DocDate = docDate,
    PartyId = supplier.LedgerId,
    PartyCode = supplier.Code,
    PartyName = "Harness Party",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    TaxCode = "SA-VAT15",
    TaxProgramCode = "DEFAULT",
    DefaultTaxRate = 15m,
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Qty = 1m, UnitPrice = 10000m, TaxCode = "SA-VAT15", TaxRate = 15m, WarehouseId = 1 } }
};
InvRepo.SaveDraft(purchase);
Exec($"UPDATE purchase_documents SET withholding_tax_code = 'WHT5' WHERE doc_id = {purchase.DocId};");
InvRepo.Post(purchase.DocId, InvDocKind.PurchaseInvoice, Actor);

Check("B1 purchase GL: input VAT (DEFAULT) Dr 1,500 on 1205", Gl("PUR", purchase.DocId, "1205").Debit == 1500m, Gl("PUR", purchase.DocId, "1205").ToString());
Check("B2 purchase GL: withholding (WHT) Cr 500 on 2215", Gl("PUR", purchase.DocId, "2215").Credit == 500m, Gl("PUR", purchase.DocId, "2215").ToString());
Check("B3 purchase header persists tax system DEFAULT",
    ScalarText($"SELECT tax_program_code FROM purchase_documents WHERE doc_id={purchase.DocId}") == "DEFAULT");
Check("B4 register rows carry their programs (DEFAULT VAT + WHT withholding)",
    Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={purchase.DocId} AND program_code='DEFAULT' AND tax_amount=1500") == 1
    && Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={purchase.DocId} AND program_code='WHT' AND tax_amount=500") == 1);

// -------------------------------------- C: sales under the JO system
var sales = new InvDoc
{
    Kind = InvDocKind.SalesInvoice,
    DocNo = InvRepo.NextDocNo(InvDocKind.SalesInvoice),
    DocDate = docDate,
    PartyId = customer.LedgerId,
    PartyCode = customer.Code,
    PartyName = "Harness Party",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    PaymentMethod = InvPaymentMethod.Credit,
    TaxCode = "JO-GST16",
    TaxProgramCode = "JO",
    DefaultTaxRate = 16m,
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Qty = 1m, UnitPrice = 5000m, TaxCode = "JO-GST16", TaxRate = 16m, WarehouseId = 1 } }
};
InvRepo.SaveDraft(sales);
Check("C1 draft persists chosen tax system JO",
    ScalarText($"SELECT tax_program_code FROM sales_documents WHERE doc_id={sales.DocId}") == "JO"
    && InvRepo.Load(sales.DocId, InvDocKind.SalesInvoice)?.TaxProgramCode == "JO");
InvRepo.Post(sales.DocId, InvDocKind.SalesInvoice, Actor);
Check("C2 sales GL: JO output tax Cr 800 on 2206 (not SA 2205)",
    Gl("SAL", sales.DocId, "2206").Credit == 800m && Gl("SAL", sales.DocId, "2205").Credit == 0m,
    $"2206={Gl("SAL", sales.DocId, "2206")} 2205={Gl("SAL", sales.DocId, "2205")}");
Check("C3 register row carries program JO and country JO",
    Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={sales.DocId} AND program_code='JO' AND country_code='JO' AND tax_amount=800") == 1);
Check("C4 posted invoice reloads tax system JO exactly",
    InvRepo.Load(sales.DocId, InvDocKind.SalesInvoice)?.TaxProgramCode == "JO");

// -------------------------------------- D: cross-system code refused
var mismatch = new InvDoc
{
    Kind = InvDocKind.SalesInvoice,
    DocNo = InvRepo.NextDocNo(InvDocKind.SalesInvoice),
    DocDate = docDate,
    PartyId = customer.LedgerId,
    PartyCode = customer.Code,
    PartyName = "Harness Party",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    PaymentMethod = InvPaymentMethod.Credit,
    TaxCode = "SA-VAT15",
    TaxProgramCode = "JO",
    DefaultTaxRate = 15m,
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Qty = 1m, UnitPrice = 1000m, TaxCode = "SA-VAT15", TaxRate = 15m, WarehouseId = 1 } }
};
InvRepo.SaveDraft(mismatch);
var refused = false;
try { InvRepo.Post(mismatch.DocId, InvDocKind.SalesInvoice, Actor); }
catch (InvalidOperationException ex) { refused = ex.Message.Contains("tax system", StringComparison.OrdinalIgnoreCase); }
Check("D1 SA code under JO system refused at posting", refused);
Check("D2 refused posting wrote nothing (still Draft, no journal, no register rows)",
    ScalarText($"SELECT status FROM sales_documents WHERE doc_id={mismatch.DocId}") == "Draft"
    && Scalar($"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type='SAL' AND source_doc_id='{mismatch.DocId}'") == 0
    && Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={mismatch.DocId}") == 0);

// -------------------------------------- E: JO reversal exactness
var reversalId = InvRepo.ReversePostedInvoice(sales.DocId, InvDocKind.SalesInvoice, "TaxProg harness reversal", Actor);
Check("E1 reversal document carries tax system JO",
    ScalarText($"SELECT tax_program_code FROM sales_documents WHERE doc_id={reversalId}") == "JO");
Check("E2 JO output account nets to zero after reversal", GlAccountNet("2206") == 0m, GlAccountNet("2206").ToString(CultureInfo.InvariantCulture));
Check("E3 register JO rows net to zero (original + mirror)",
    Scalar($"SELECT COALESCE(SUM(tax_amount),0) FROM tax_transactions WHERE company_code='{CompanyCode}' AND program_code='JO'") == 0m);

// -------------------------------------- F: per-program report
var period = TaxReportingSvc.LoadPeriod(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
decimal ProgramSum(string program, string direction)
    => period.Where(r => r.ProgramCode == program && r.Direction == direction).Sum(r => r.TaxAmount);
Check("F1 report: DEFAULT input tax 1,500 reconciles to register",
    ProgramSum("DEFAULT", "INPUT") == 1500m
    && ProgramSum("DEFAULT", "INPUT") == Scalar($"SELECT COALESCE(SUM(tax_amount),0) FROM tax_transactions WHERE company_code='{CompanyCode}' AND program_code='DEFAULT' AND tax_direction='INPUT'"),
    string.Join(";", period.Select(r => $"{r.ProgramCode}/{r.Direction}={r.TaxAmount}")));
Check("F2 report: JO output tax nets 0 after reversal", ProgramSum("JO", "OUTPUT") == 0m);
Check("F3 report: WHT withheld 500 under its own program",
    period.Where(r => r.ProgramCode == "WHT").Sum(r => r.TaxAmount) == 500m,
    string.Join(";", period.Select(r => $"{r.ProgramCode}/{r.Direction}={r.TaxAmount}")));

Console.WriteLine($"TaxProgHarness: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
