// Financial reports on posted lines — executed headless harness (SQLite).
// Posts real entries through JournalService and a real taxed purchase
// invoice through InvRepo into a fresh migrated company, then asserts:
//   * trial balance debits == credits per period, opening/closing
//     carried across periods, reversed pair nets to zero;
//   * balance sheet assets == liabilities + equity + current earnings,
//     reconciling to the trial balance closing balances;
//   * tax report base totals == posted tax-account journal lines,
//     every register row backed by a posted journal, and the invoice
//     reversal nets the tax report to zero;
//   * a tax snapshot with no posted journal behind it never appears;
//   * Stage 3: P&L/account statement/cash position/cost centers/chart
//     balances/bank book lines/TB integrity all net a reversed pair
//     (status 2 original + status 1 compensating reversal) to zero.
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

const string Actor = "fin-harness";
const string CompanyCode = "FIN";

var root = Path.Combine(Path.GetTempPath(), "fin-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "fin.db");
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

decimal Dec(object? value) => value is null ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
decimal Row(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string code, string key)
    => Dec(rows.Single(r => (string)r["Code"]! == code)[key]);

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("schema migrates", migration.Success, migration.Message);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(CompanyCode, "Fin Harness Co", "Fin Harness Co");
((PermServ)AppHost.Permissions).GrantAllCatalogPermissions(Actor);

Exec($"INSERT INTO companies (company_id, company_code, company_name, company_name_en) VALUES ('{companyId:D}', '{CompanyCode}', 'Fin Co', 'Fin Co');");
Exec($"""
    INSERT INTO company_tax_settings(company_code, country_code, tax_enabled, tax_scheme) VALUES ('{CompanyCode}', 'SA', 1, 'VAT');
    INSERT INTO company_tax_rules (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment, rate, calculation_mode, is_recoverable, output_account_code, input_account_code, effective_from, is_default, is_active)
      VALUES ('{CompanyCode}', 'SA', 'FIN-VAT15', 'Standard VAT', 'VAT', 'Standard', 15, 'Exclusive', 1, '2205', '1205', '2026-01-01', 1, 1);
    INSERT INTO company_tax_rules (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment, rate, calculation_mode, is_recoverable, output_account_code, input_account_code, effective_from, is_default, is_active, is_withholding, withholding_account_code, withholding_threshold_amount, withholding_threshold_mode)
      VALUES ('{CompanyCode}', 'SA', 'WHT5', 'Withholding 5%', 'WITHHOLDING', 'Withholding', 5, 'Exclusive', 0, '', '2215', '2026-01-01', 0, 1, 1, '2215', NULL, 'PerDocument');
    """);

var structure = new AccountingStructureRepository("SQLite", cs);
await structure.CreateFiscalYearAsync(companyId, 2026, Actor);

// Leap-year rollover regression: a leap fiscal year must not make the
// following year one day too long, and its 12 periods must be contiguous.
var leapCompanyId = Guid.NewGuid();
Exec($"INSERT INTO companies (company_id, company_code, company_name, company_name_en) VALUES ('{leapCompanyId:D}', 'LEAP', 'Leap Co', 'Leap Co');");
await structure.CreateFiscalYearAsync(leapCompanyId, 2024, Actor);
var operations = new OperationsService(new OperationsRepository("SQLite", cs));
await operations.CreateNextFiscalYearAsync("LEAP", Actor);
var leapYears = await operations.GetFiscalYearsAsync("LEAP");
var rolledYear = leapYears.Single(x => x.FiscalYear == 2025);
Check("leap-year rollover ends on 2025-12-31",
    rolledYear.StartDate.StartsWith("2025-01-01", StringComparison.Ordinal) &&
    rolledYear.EndDate.StartsWith("2025-12-31", StringComparison.Ordinal),
    $"{rolledYear.StartDate}/{rolledYear.EndDate}");
var rolledPeriods = (await operations.GetFiscalPeriodsAsync("LEAP", rolledYear.Id))
    .OrderBy(x => x.PeriodNumber)
    .ToList();
Check("rolled fiscal year has 12 periods", rolledPeriods.Count == 12, rolledPeriods.Count.ToString(CultureInfo.InvariantCulture));
var periodsContiguous = rolledPeriods.Count == 12;
DateOnly? previousPeriodEnd = null;
foreach (var period in rolledPeriods)
{
    if (!DateOnly.TryParse(period.StartDate[..Math.Min(10, period.StartDate.Length)], CultureInfo.InvariantCulture, out var periodStart) ||
        !DateOnly.TryParse(period.EndDate[..Math.Min(10, period.EndDate.Length)], CultureInfo.InvariantCulture, out var periodEnd) ||
        periodEnd < periodStart ||
        (previousPeriodEnd.HasValue && periodStart != previousPeriodEnd.Value.AddDays(1)))
    {
        periodsContiguous = false;
        break;
    }
    previousPeriodEnd = periodEnd;
}
Check("rolled fiscal periods are contiguous", periodsContiguous);

// Initialize the accounting schema before fixture rows assign operational account roles.
await RptQuery.TrialBalanceAsync(new DateTime(2026, 1, 1), new DateTime(2026, 1, 1), CancellationToken.None);

foreach (var (code, name, type) in new[]
{
    ("131", "Cash", "ASSET"), ("1205", "Input VAT", "ASSET"),
    ("2201", "Payable", "LIABILITY"), ("2205", "Output VAT", "LIABILITY"),
    ("2215", "Withholding Tax Payable", "LIABILITY"), ("31", "Capital", "EQUITY"),
    ("51", "Sales", "REVENUE"), ("402", "Purchases", "EXPENSE"), ("61", "Rent", "EXPENSE")
})
{
    var accountRole = code == "131" ? "CASH" : string.Empty;
    Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, account_role, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', '{accountRole}', 1, 1, 0);");
}

var salesParentId = ScalarText($"SELECT account_id FROM chart_of_accounts WHERE company_id = '{companyId:D}' AND account_code = '51';");
Exec($"UPDATE chart_of_accounts SET is_postable = 0 WHERE account_id = '{salesParentId}';");
var salesChildId = Guid.NewGuid();
Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, parent_account_id, is_postable, is_active, is_deleted) VALUES ('{salesChildId:D}', '{companyId:D}', '511', 'Domestic Sales', 'REVENUE', '{salesParentId}', 1, 1, 0);");
await FinStmtRepo.SaveAccountMappingAsync(salesParentId, "PL", "REVENUE", 1m, true);

Exec($"INSERT INTO cls (material_id, company_id, code, name, is_stocked, avg_cost, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item', 1, 40, 0);");
Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name, warehouse_name_en, is_deleted) VALUES (1, '{CompanyCode}', 1, 'Main', 'Main', 0);");
Exec($"INSERT INTO cls_stock_balances (company_id, warehouse_id, material_id, available_qty, average_cost, last_cost) VALUES ('{CompanyCode}', 1, 42, 1000, 40, 40);");

var partyRepo = new MasterCardRepository("SQLite", cs);
var supplier = new Party { Kind = "S", Code = "SUP-FIN", NameEn = "Harness Party", CreditLimit = 1000000m };
await partyRepo.SavePartyAsync(CompanyCode, supplier, Actor);

// ------------------------------------------------- journal postings (Jan/Feb)
var store = new JournalRepository("SQLite", cs);
var journal = new JournalService(store);
var cash = await store.ResolveAccountIdAsync(companyId, "131");
var sales = await store.ResolveAccountIdAsync(companyId, "511");
var rent = await store.ResolveAccountIdAsync(companyId, "61");
await FinStmtRepo.SaveAccountMappingAsync(rent.ToString(), "PL", "OPERATING", 1m, false);

var sale = await journal.CreateDraftAsync(companyId, new DateOnly(2026, 1, 10), "Sale", Actor,
    new[] { new JournalLineRequest(cash, 1000m, 0m), new JournalLineRequest(sales, 0m, 1000m) },
    documentNumber: "JV-FIN-1",
    classificationRequest: new AccountingClassificationRequest(AccountingSourceKind.JournalVoucher, AccountingTransactionNature.Sale));
await journal.PostAsync(sale, Actor);

var rentEntry = await journal.CreateDraftAsync(companyId, new DateOnly(2026, 1, 11), "Rent", Actor,
    new[] { new JournalLineRequest(rent, 250m, 0m), new JournalLineRequest(cash, 0m, 250m) },
    documentNumber: "JV-FIN-2",
    classificationRequest: new AccountingClassificationRequest(AccountingSourceKind.JournalVoucher, AccountingTransactionNature.OtherExpense));
await journal.PostAsync(rentEntry, Actor);

var feb = await journal.CreateDraftAsync(companyId, new DateOnly(2026, 2, 5), "Feb sale", Actor,
    new[] { new JournalLineRequest(cash, 400m, 0m), new JournalLineRequest(sales, 0m, 400m) },
    documentNumber: "JV-FIN-3",
    classificationRequest: new AccountingClassificationRequest(AccountingSourceKind.JournalVoucher, AccountingTransactionNature.Sale));
await journal.PostAsync(feb, Actor);
await journal.ReverseAsync(feb, Actor);

var invertedTrialBalanceRejected = false;
try
{
    await RptQuery.TrialBalanceAsync(new DateTime(2026, 2, 1), new DateTime(2026, 1, 31), CancellationToken.None);
}
catch (ArgumentException)
{
    invertedTrialBalanceRejected = true;
}
Check("TB rejects an inverted date range", invertedTrialBalanceRejected);

var invertedClassifiedTrialBalanceRejected = false;
try
{
    await RptQuery.ClassifiedTrialBalanceAsync(new DateTime(2026, 2, 1), new DateTime(2026, 1, 31), CancellationToken.None);
}
catch (ArgumentException)
{
    invertedClassifiedTrialBalanceRejected = true;
}
Check("classified TB rejects an inverted date range", invertedClassifiedTrialBalanceRejected);

// ------------------------------------------------------------ trial balance
var jan = await RptQuery.TrialBalanceAsync(new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), CancellationToken.None);
Check("TB Jan debits == credits (1,250)", jan.Sum(r => Dec(r["Debit"])) == 1250m && jan.Sum(r => Dec(r["Credit"])) == 1250m,
    $"{jan.Sum(r => Dec(r["Debit"]))}/{jan.Sum(r => Dec(r["Credit"]))}");
Check("TB Jan cash closing 750", Row(jan, "131", "Balance") == 750m, Row(jan, "131", "Balance").ToString(CultureInfo.InvariantCulture));
Check("TB Jan opening all zero", jan.All(r => Dec(r["Opening"]) == 0m));

var febTb = await RptQuery.TrialBalanceAsync(new DateTime(2026, 2, 1), new DateTime(2026, 2, 28), CancellationToken.None);
Check("TB Feb opening carries Jan closing (cash 750, sales -1,000)",
    Row(febTb, "131", "Opening") == 750m && Row(febTb, "511", "Opening") == -1000m);
Check("TB Feb reversed pair nets to zero (cash closing still 750)",
    Row(febTb, "131", "Balance") == 750m && Row(febTb, "511", "Balance") == -1000m,
    $"{Row(febTb, "131", "Balance")}/{Row(febTb, "51", "Balance")}");
Check("TB Feb debits == credits", febTb.Sum(r => Dec(r["Debit"])) == febTb.Sum(r => Dec(r["Credit"])));
Check("TB Feb closing nets to zero", febTb.Sum(r => Dec(r["Balance"])) == 0m);

// ------------------------------------------------------------- balance sheet
var bs = await RptQuery.BalanceSheetAsync(new DateTime(2026, 2, 28), CancellationToken.None);
var assets = Row(bs, "131", "Amount");
var earnings = Row(bs, "EARNINGS", "Amount");
Check("BS Feb cash 750", assets == 750m, assets.ToString(CultureInfo.InvariantCulture));
Check("BS Feb current earnings 750 (1,000 sales - 250 rent)", earnings == 750m, earnings.ToString(CultureInfo.InvariantCulture));
Check("BS Feb balances: assets == liabilities + equity + earnings",
    assets == bs.Where(r => (string)r["Code"]! != "131").Sum(r => Dec(r["Amount"])));
Check("BS Feb reconciles to TB closing (cash)",
    assets == Row(febTb, "131", "Balance"));

// Stage 3 reversal-netting: every finance aggregate/listing must count
// the reversed original (status 2) together with its compensating
// reversal (status 1); counting status 1 alone showed the Feb sale as
// -400 revenue and cash 350 instead of netting to zero / 750.
var janPl = await RptQuery.IncomeStatementAsync(new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), CancellationToken.None);
Check("P&L child account inherits the parent financial-statement mapping",
    janPl.Any(r => Convert.ToString(r["Code"], CultureInfo.InvariantCulture) == "511"
        && Convert.ToString(r["LineCode"], CultureInfo.InvariantCulture) == "REVENUE"));
var janTotals = RptQuery.CalculateIncomeStatementTotals(janPl);
Check("IFRS 18 revenue and gross profit subtotals reconcile to classified accounts",
    janTotals.Revenue == 1000m && janTotals.GrossProfit == 1000m);
Check("IFRS 18 operating profit and profit for period include mapped operating expenses",
    janTotals.OperatingExpenses == 250m && janTotals.OperatingProfit == 750m
        && janTotals.ProfitForPeriod == 750m,
    $"Operating expenses {janTotals.OperatingExpenses}; operating profit {janTotals.OperatingProfit}; profit {janTotals.ProfitForPeriod}");

var febPl = await RptQuery.IncomeStatementAsync(new DateTime(2026, 2, 1), new DateTime(2026, 2, 28), CancellationToken.None);
Check("P&L Feb reversed pair nets to zero (no revenue/expense rows)", febPl.Count == 0,
    string.Join(",", febPl.Select(r => $"{r["Code"]}={Dec(r["Amount"])}")));
var febStmt = await RptQuery.AccountStatementAsync("131", new DateTime(2026, 2, 1), new DateTime(2026, 2, 28), CancellationToken.None);
Check("Account statement Feb shows original + reversal netting to zero",
    febStmt.Count == 2 && febStmt.Sum(r => Dec(r["Debit"]) - Dec(r["Credit"])) == 0m
    && Dec(febStmt[0]["Opening"]) == 750m,
    $"{febStmt.Count} rows");
var cashPos = await RptQuery.CashPositionAsync(new DateTime(2026, 2, 28), CancellationToken.None);
Check("Cash position Feb 750 (reversal nets)", Dec(cashPos.Single()["Balance"]) == 750m,
    Dec(cashPos.Single()["Balance"]).ToString(CultureInfo.InvariantCulture));
var ccFeb = await RptQuery.CostCenterReportAsync(new DateTime(2026, 2, 1), new DateTime(2026, 2, 28), CancellationToken.None);
Check("Cost-center report Feb nets to zero", ccFeb.Sum(r => Dec(r["Balance"])) == 0m
    && ccFeb.Sum(r => Dec(r["Debit"])) == 800m);
var bankLines = await new OperationsRepository("SQLite", cs).GetBankJournalLinesAsync(CompanyCode, "131");
Check("Bank book lines include original + reversal (net 750)",
    bankLines.Sum(r => r.Debit - r.Credit) == 750m && bankLines.Count == 4,
    $"{bankLines.Count} lines net {bankLines.Sum(r => r.Debit - r.Credit)}");
var integrity = await new OperationsRepository("SQLite", cs).GetTrialBalanceIntegrityAsync(CompanyCode);
Check("TB integrity periods balance with reversal pair counted",
    integrity.Periods.All(r => r.Debit == r.Credit) && integrity.UnbalancedEntries.Count == 0);

// ------------------------------------------------------------- taxed invoice
var doc = new InvDoc
{
    Kind = InvDocKind.PurchaseInvoice,
    DocNo = InvRepo.NextDocNo(InvDocKind.PurchaseInvoice),
    DocDate = new DateTime(2026, 3, 10),
    PartyId = supplier.LedgerId,
    PartyCode = supplier.Code,
    PartyName = "Harness Party",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Qty = 1m, UnitPrice = 10000m, TaxCode = "FIN-VAT15", TaxRate = 15m, WarehouseId = 1 } }
};
InvRepo.SaveDraft(doc);
Exec($"UPDATE purchase_documents SET withholding_tax_code = 'WHT5' WHERE doc_id = {doc.DocId};");
InvRepo.Post(doc.DocId, InvDocKind.PurchaseInvoice, Actor);

var marTb = await RptQuery.TrialBalanceAsync(new DateTime(2026, 3, 1), new DateTime(2026, 3, 31), CancellationToken.None);
Check("TB Mar debits == credits", marTb.Sum(r => Dec(r["Debit"])) == marTb.Sum(r => Dec(r["Credit"])),
    $"{marTb.Sum(r => Dec(r["Debit"]))}/{marTb.Sum(r => Dec(r["Credit"]))}");
Check("TB Mar input VAT closing 1,500", Row(marTb, "1205", "Balance") == 1500m);
Check("TB Mar withholding closing -500", Row(marTb, "2215", "Balance") == -500m);

var bsMar = await RptQuery.BalanceSheetAsync(new DateTime(2026, 3, 31), CancellationToken.None);
var bsAssets = Row(bsMar, "131", "Amount") + Row(bsMar, "1205", "Amount");
var bsLiabEquityEarnings = Row(bsMar, "2201", "Amount") + Row(bsMar, "2215", "Amount") + Row(bsMar, "EARNINGS", "Amount");
Check("BS Mar balances (assets 2,250 == L+E+earnings)", bsAssets == 2250m && bsAssets == bsLiabEquityEarnings,
    $"{bsAssets}/{bsLiabEquityEarnings}");

// ---------------------------------------------------------------- tax report
var taxRows = TaxReportingSvc.LoadPeriod(new DateTime(2026, 3, 1), new DateTime(2026, 3, 31));
var vatRow = taxRows.Single(r => r.TaxType == "VAT");
var whtRow = taxRows.Single(r => r.TaxType == "WITHHOLDING");
Check("Tax Mar input VAT base 1,500", vatRow.BaseTaxAmount == 1500m, vatRow.BaseTaxAmount.ToString(CultureInfo.InvariantCulture));
Check("Tax Mar withholding base 500", whtRow.BaseTaxAmount == 500m, whtRow.BaseTaxAmount.ToString(CultureInfo.InvariantCulture));

decimal GlNet(string account, bool creditPositive) => Scalar($"""
    SELECT COALESCE(SUM({(creditPositive ? "l.credit - l.debit" : "l.debit - l.credit")}), 0)
    FROM journal_entry_lines l
    JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = '{companyId:D}'
    JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
    WHERE a.account_code = '{account}' AND e.company_id = '{companyId:D}' AND e.status IN (1, 2)
      AND e.entry_date >= '2026-03-01' AND e.entry_date < '2026-04-01'
    """);
Check("Tax VAT total == posted 1205 journal lines", vatRow.BaseTaxAmount == GlNet("1205", false),
    $"{vatRow.BaseTaxAmount}/{GlNet("1205", false)}");
Check("Tax withholding total == posted 2215 journal lines", whtRow.BaseTaxAmount == GlNet("2215", true),
    $"{whtRow.BaseTaxAmount}/{GlNet("2215", true)}");

var register = TaxReportingSvc.LoadRegister(new DateTime(2026, 3, 1), new DateTime(2026, 3, 31));
Check("Tax register rows all carry a posted journal number",
    register.Count > 0 && register.All(r => r.JournalNumber.Length > 0
        && Scalar($"SELECT COUNT(*) FROM journal_entries WHERE company_id = '{companyId:D}' AND document_number = '{r.JournalNumber}' AND entry_date = '{r.DocumentDate:yyyy-MM-dd}' AND status IN (1, 2)") == 1));

// An orphan snapshot (no posted journal behind it) must never appear.
Exec($"""
    INSERT INTO tax_transactions
        (company_code, country_code, source_doc_kind, source_doc_id, source_doc_no,
         line_no, tax_code, tax_type, tax_treatment, tax_rate, taxable_amount,
         tax_amount, is_recoverable, tax_direction, tax_account_code, currency_code,
         exchange_rate, base_tax_amount, journal_doc_no, created_by, document_date)
    VALUES
        ('{CompanyCode}', 'SA', 'PUR', 999999, 'ORPHAN', 1, 'FIN-VAT15', 'VAT', 'Standard', 15, 1000,
         150, 1, 'INPUT', '1205', 'SAR', 1, 150, 'JV-MISSING', '{Actor}', '2026-03-15');
    """);
var taxAfterOrphan = TaxReportingSvc.LoadPeriod(new DateTime(2026, 3, 1), new DateTime(2026, 3, 31));
Check("Tax orphan snapshot excluded (VAT still 1,500)",
    taxAfterOrphan.Single(r => r.TaxType == "VAT").BaseTaxAmount == 1500m);

// ------------------------------------------------------------- tax reversal
InvRepo.ReversePostedInvoice(doc.DocId, InvDocKind.PurchaseInvoice, "Fin harness reversal", Actor);
// The reversal document is dated today (a later period), so the
// netting is asserted over March..December.
var taxAfterReversal = TaxReportingSvc.LoadPeriod(new DateTime(2026, 3, 1), new DateTime(2026, 12, 31));
Check("Tax reversal nets VAT to zero",
    taxAfterReversal.Where(r => r.TaxType == "VAT").Sum(r => r.BaseTaxAmount) == 0m,
    taxAfterReversal.Where(r => r.TaxType == "VAT").Sum(r => r.BaseTaxAmount).ToString(CultureInfo.InvariantCulture));
Check("Tax reversal nets withholding to zero",
    taxAfterReversal.Where(r => r.TaxType == "WITHHOLDING").Sum(r => r.BaseTaxAmount) == 0m);
decimal GlNetAll(string account, bool creditPositive) => Scalar($"""
    SELECT COALESCE(SUM({(creditPositive ? "l.credit - l.debit" : "l.debit - l.credit")}), 0)
    FROM journal_entry_lines l
    JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = '{companyId:D}'
    JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
    WHERE a.account_code = '{account}' AND e.company_id = '{companyId:D}' AND e.status IN (1, 2)
    """);
Check("Tax after reversal == posted journal lines (1205 net 0)",
    GlNetAll("1205", false) == 0m && GlNetAll("2215", true) == 0m);

var bsAfter = await RptQuery.BalanceSheetAsync(new DateTime(2026, 12, 31), CancellationToken.None);
Check("BS after reversal balances again (cash 750 == earnings 750)",
    Row(bsAfter, "131", "Amount") == 750m && Row(bsAfter, "EARNINGS", "Amount") == 750m);

Console.WriteLine($"FIN HARNESS: {pass} PASS / {fail} FAIL");
return fail == 0 ? 0 : 1;
