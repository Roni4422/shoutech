// Sales report catalog — executed headless harness (SQLite).
// Seeds posted sales documents, a posted return with a reason, a
// draft and a cancelled invoice, a sales contract, and one serial
// movement into a fresh migrated company, then asserts:
//   * period net == by-customer net (SRT subtracted) == by-warehouse net;
//   * S2-R1: customer/rep/cost-center/currency filters, base-currency
//     totals (grand_total * exchange_rate), invoice list SAL/POS only,
//     sales by material group net of returns;
//   * the returns report carries the recorded reason name;
//   * the invoice-list status filter separates Posted/Draft/Cancelled;
//   * contract fulfillment math (contracted/delivered/invoiced/%);
//   * the serial movement trace returns the seeded allocation.
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;

const string CompanyCode = "SALRPT";

var root = Path.Combine(Path.GetTempPath(), "salrpt-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "salrpt.db");
var cs = $"Data Source={dbPath};";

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

decimal Dec(object? v) => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
decimal Sum(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string key) => rows.Sum(r => Dec(r.GetValueOrDefault(key)));

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("schema migrates", migration.Success, migration.Message);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(CompanyCode, "SalRpt Co", "SalRpt Co");

var companyGuid = Guid.NewGuid();
Exec($"""
    INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en)
      VALUES ('{companyGuid:D}', '{CompanyCode}', 'SalRpt Co', 'SalRpt Co');
    INSERT INTO parties (company_id, kind, code, name_en, created_at, created_by)
      VALUES ('{CompanyCode}', 'C', 'C9', 'New Customer', '2026-03-01 10:00:00', 'harness');
    INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date)
      VALUES ('{companyGuid:D}', 2026, 'salrpt', '2026-01-01', '2026-12-31');
    INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
      VALUES ('fp1', '{companyGuid:D}', 1, 1, 'Jan 2026', '2026-01-01', '2026-12-31', 'OPEN');
    INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type)
      VALUES ('a1', '{companyGuid:D}', '1101', 'Cash', 'ASSET'), ('a2', '{companyGuid:D}', '4101', 'Sales', 'REVENUE');
    INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, currency_code, exchange_rate)
      VALUES ('j1', '{companyGuid:D}', '2026-01-15', 'USD sale', 0, 'harness', 'USD', 3.75);
    UPDATE journal_entries SET fiscal_period_id = 'fp1' WHERE journal_entry_id = 'j1';
    INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, base_debit, base_credit)
      VALUES ('j1', 1, 'a1', 100, 0, 375, 0), ('j1', 2, 'a2', 0, 100, 0, 375);
    UPDATE journal_entries SET status = 1 WHERE journal_entry_id = 'j1';
    INSERT INTO warehouses (company_id, warehouse_code, warehouse_name_ar, warehouse_name_en)
      VALUES ('{CompanyCode}', 1, 'Main', 'Main');
    INSERT INTO materials (company_id, code, name) VALUES ('{CompanyCode}', 'M1', 'Material 1');
    INSERT INTO srt_return_reasons (reason_id, company_id, code, name_en, name_ar)
      VALUES ('r1', '{CompanyCode}', 'DMG', 'Damaged goods', 'Damaged goods');
    INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_code, party_name, warehouse_id, warehouse_name, subtotal, tax_amount, grand_total, status)
      VALUES ('{CompanyCode}', 'SAL', 'S1', '2026-01-10', 'C1', 'Customer One', 1, 'Main', 1000, 150, 1150, 'Posted');
    INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_code, party_name, warehouse_id, warehouse_name, subtotal, tax_amount, grand_total, status)
      VALUES ('{CompanyCode}', 'SAL', 'S2', '2026-02-05', 'C1', 'Customer One', 1, 'Main', 2000, 300, 2300, 'Posted');
    INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_code, party_name, warehouse_id, warehouse_name, subtotal, tax_amount, grand_total, status, return_reason_code)
      VALUES ('{CompanyCode}', 'SRT', 'R1', '2026-02-20', 'C1', 'Customer One', 1, 'Main', 200, 30, 230, 'Posted', 'DMG');
    INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_code, party_name, subtotal, tax_amount, grand_total, status)
      VALUES ('{CompanyCode}', 'SAL', 'S3', '2026-02-21', 'C1', 'Customer One', 500, 0, 500, 'Draft');
    INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_code, party_name, subtotal, tax_amount, grand_total, status)
      VALUES ('{CompanyCode}', 'SAL', 'S4', '2026-02-22', 'C1', 'Customer One', 700, 0, 700, 'Cancelled');
    INSERT INTO sct_contracts (contract_id, company_id, contract_no, party_name, start_date, end_date, status)
      VALUES ('ct1', '{CompanyCode}', 'CT-1', 'Customer One', '2026-01-01', '2026-12-31', 'Active');
    INSERT INTO sct_contract_lines (line_id, company_id, contract_id, line_no, material_id, contracted_qty, unit_price, delivered_qty, invoiced_qty)
      VALUES ('cl1', '{CompanyCode}', 'ct1', 1, 1, 100, 10, 60, 40);
    INSERT INTO stock_serials (company_id, material_id, serial_no, status, current_warehouse_id)
      VALUES ('{CompanyCode}', 1, 'SN-001', 'Sold', 1);
    INSERT INTO material_stock_movements (company_id, warehouse_id, material_id, movement_date, movement_type, document_no, qty_out)
      VALUES ('{CompanyCode}', 1, 1, '2026-01-10', 'SAL', 'S1', 1);
    INSERT INTO stock_movement_allocations (stock_movement_id, serial_id, qty) VALUES (1, 1, 1);
    """);

var from = new DateTime(2026, 1, 1);
var to = new DateTime(2026, 12, 31);
var ct = CancellationToken.None;

// ------------------------------------------------------------- assertions
var byPeriod = await RptQuery.SalesByPeriodAsync(from, to, "Month", ct);
Check("period report has Jan+Feb rows", byPeriod.Count == 2, $"rows={byPeriod.Count}");
Check("period invoiced total", Sum(byPeriod, "Invoiced") == 3450m, Sum(byPeriod, "Invoiced").ToString(CultureInfo.InvariantCulture));
Check("period returns total", Sum(byPeriod, "Returns") == 230m);
Check("period net total", Sum(byPeriod, "Net") == 3220m);

var byCustomer = await RptQuery.SalesByPartyAsync(from, to, ct);
Check("by-customer net of returns == period net", Sum(byCustomer, "Actual") == 3220m, Sum(byCustomer, "Actual").ToString(CultureInfo.InvariantCulture));

var byWarehouse = await RptQuery.SalesByWarehouseAsync(from, to, ct);
Check("by-warehouse net == period net", Sum(byWarehouse, "Total") == 3220m, Sum(byWarehouse, "Total").ToString(CultureInfo.InvariantCulture));

var returns = await RptQuery.SalesReturnsAsync(from, to, ct);
Check("returns report one row", returns.Count == 1, $"rows={returns.Count}");
Check("returns reason name resolved", returns.Count == 1 && (string?)returns[0]["ReasonName"] == "Damaged goods");

var posted = await RptQuery.SalesInvoiceListAsync(from, to, ct, "Posted");
var draft = await RptQuery.SalesInvoiceListAsync(from, to, ct, "Draft");
var cancelled = await RptQuery.SalesInvoiceListAsync(from, to, ct, "Cancelled");
Check("status filter Posted (SAL/POS only, SRT excluded)", posted.Count == 2, $"rows={posted.Count}");
Check("status filter Draft", draft.Count == 1, $"rows={draft.Count}");
Check("status filter Cancelled", cancelled.Count == 1, $"rows={cancelled.Count}");

var contracts = await RptQuery.ContractFulfillmentAsync(from, to, ct);
Check("contract row present", contracts.Count == 1, $"rows={contracts.Count}");
if (contracts.Count == 1)
{
    Check("contracted value", Dec(contracts[0]["ContractedValue"]) == 1000m);
    Check("delivered value", Dec(contracts[0]["DeliveredValue"]) == 600m);
    Check("invoiced value", Dec(contracts[0]["InvoicedValue"]) == 400m);
    Check("remaining value", Dec(contracts[0]["RemainingValue"]) == 600m);
    Check("fulfillment pct", Dec(contracts[0]["FulfillmentPct"]) == 40m);
}

var newCust = await RptQuery.NewCustomersAsync(from, to, ct);
Check("new customers row present", newCust.Count == 1, $"rows={newCust.Count}");
Check("new customer code", newCust.Count == 1 && (string?)newCust[0]["PartyCode"] == "C9");

var curBal = await RptQuery.CurrencyBalancesAsync(from, to, ct);
Check("currency balance USD row", curBal.Count == 1 && (string?)curBal[0]["Currency"] == "USD", $"rows={curBal.Count}");
Check("currency base debit", curBal.Count == 1 && Dec(curBal[0]["BaseDebit"]) == 375m);
Check("currency balance nets zero", curBal.Count == 1 && Dec(curBal[0]["BaseBalance"]) == 0m);

var serials = await RptQuery.SerialMovesAsync(from, to, ct);
Check("serial movement row present", serials.Count == 1, $"rows={serials.Count}");
Check("serial number traced", serials.Count == 1 && (string?)serials[0]["SerialNo"] == "SN-001");

// ------------------------------------------------- S2-R1 phase 2
// A USD invoice + USD return for customer C2 (rep stored by NAME,
// cost center by CODE, as the invoice header writes them) and a SAR
// invoice for C1, all with lines on material M1 (group G1).
Exec($"""
    INSERT INTO parties (id, company_id, kind, code, name_en)
      VALUES ('p1', '{CompanyCode}', 'C', 'C1', 'Customer One'), ('p2', '{CompanyCode}', 'C', 'C2', 'Customer Two');
    INSERT INTO sales_reps (id, company_id, code, name_en) VALUES ('rep1', '{CompanyCode}', 'REP1', 'Rep One');
    INSERT INTO cost_centers (id, company_id, code, name_en) VALUES ('cc1', '{CompanyCode}', 'CC1', 'Center One');
    INSERT INTO currencies (id, company_id, code, name_en) VALUES ('cur1', '{CompanyCode}', 'USD', 'US Dollar');
    UPDATE materials SET group_code = 'G1' WHERE company_id = '{CompanyCode}' AND code = 'M1';
    INSERT INTO material_groups (company_id, group_code, group_name, group_name_en)
      VALUES ('{CompanyCode}', 'G1', 'Group One', 'Group One');
    UPDATE sct_contracts SET party_code = 'C1', currency_code = 'SAR' WHERE contract_id = 'ct1';
    INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_code, party_name, sales_rep_name, cost_center, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status)
      VALUES ('{CompanyCode}', 'SAL', 'S5', '2026-03-10', 'C2', 'Customer Two', 'Rep One', 'CC1', 'USD', 3.75, 100, 15, 115, 'Posted');
    INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_code, party_name, sales_rep_name, cost_center, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status)
      VALUES ('{CompanyCode}', 'SRT', 'R2', '2026-03-15', 'C2', 'Customer Two', 'Rep One', 'CC1', 'USD', 3.75, 20, 3, 23, 'Posted');
    INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, party_code, party_name, sales_rep_name, cost_center, currency_code, exchange_rate, subtotal, tax_amount, grand_total, status)
      VALUES ('{CompanyCode}', 'SAL', 'S6', '2026-03-20', 'C1', 'Customer One', 'Other Rep', 'CC2', 'SAR', 1, 200, 0, 200, 'Posted');
    INSERT INTO sales_document_lines (doc_id, line_no, material_id, material_code, description, qty, line_subtotal, line_tax, line_total)
      SELECT doc_id, 1, 1, 'M1', 'Material 1', 5, 100, 15, 115 FROM sales_documents WHERE doc_no = 'S5';
    INSERT INTO sales_document_lines (doc_id, line_no, material_id, material_code, description, qty, line_subtotal, line_tax, line_total)
      SELECT doc_id, 1, 1, 'M1', 'Material 1', 1, 20, 3, 23 FROM sales_documents WHERE doc_no = 'R2';
    INSERT INTO sales_document_lines (doc_id, line_no, material_id, material_code, description, qty, line_subtotal, line_tax, line_total)
      SELECT doc_id, 1, 1, 'M1', 'Material 1', 1, 200, 0, 200 FROM sales_documents WHERE doc_no = 'S6';
    """);

var byCustAll = await RptQuery.SalesByPartyAsync(from, to, ct);
Check("by-customer base-currency net", Sum(byCustAll, "Actual") == 3765m, Sum(byCustAll, "Actual").ToString(CultureInfo.InvariantCulture));
var byCustC2 = await RptQuery.SalesByPartyAsync(from, to, new SalFlt(Customer: "C2"), ct);
Check("customer filter C2 net USD base", byCustC2.Count == 1 && Sum(byCustC2, "Actual") == 345m);
var byCustRep = await RptQuery.SalesByPartyAsync(from, to, new SalFlt(Rep: "REP1"), ct);
Check("rep filter by code matches stored name", Sum(byCustRep, "Actual") == 345m, Sum(byCustRep, "Actual").ToString(CultureInfo.InvariantCulture));
var byCustCc = await RptQuery.SalesByPartyAsync(from, to, new SalFlt(CostCenter: "CC1"), ct);
Check("cost-center filter", Sum(byCustCc, "Actual") == 345m);
var byCustCur = await RptQuery.SalesByPartyAsync(from, to, new SalFlt(Currency: "USD"), ct);
Check("currency filter", Sum(byCustCur, "Actual") == 345m);
var byCustNone = await RptQuery.SalesByPartyAsync(from, to, new SalFlt(Rep: "NOPE"), ct);
Check("unknown rep filter empty", byCustNone.Count == 0);

var periodC2 = await RptQuery.SalesByPeriodAsync(from, to, "Month", new SalFlt(Customer: "C2"), ct);
Check("period customer filter net", Sum(periodC2, "Net") == 345m);
var whRep = await RptQuery.SalesByWarehouseAsync(from, to, new SalFlt(Rep: "REP1"), ct);
Check("warehouse rep filter total", Sum(whRep, "Total") == 345m);
var returnsC2 = await RptQuery.SalesReturnsAsync(from, to, new SalFlt(Customer: "C2"), ct);
Check("returns customer filter", returnsC2.Count == 1 && (string?)returnsC2[0]["DocNo"] == "R2");
var listPosted = await RptQuery.SalesInvoiceListAsync(from, to, ct, "Posted");
Check("invoice list posted SAL only", listPosted.Count == 4, $"rows={listPosted.Count}");
var listUsd = await RptQuery.SalesInvoiceListAsync(from, to, "Posted", new SalFlt(Currency: "USD"), ct);
Check("invoice list currency filter", listUsd.Count == 1 && (string?)listUsd[0]["DocNo"] == "S5");

var byGroup = await RptQuery.SalesByGroupAsync(from, to, ct);
Check("by-group one row", byGroup.Count == 1, $"rows={byGroup.Count}");
if (byGroup.Count == 1)
{
    Check("by-group code/name", (string?)byGroup[0]["GroupCode"] == "G1" && (string?)byGroup[0]["GroupName"] == "Group One");
    Check("by-group qty net", Dec(byGroup[0]["Qty"]) == 5m);
    Check("by-group subtotal base", Dec(byGroup[0]["Subtotal"]) == 500m, Dec(byGroup[0]["Subtotal"]).ToString(CultureInfo.InvariantCulture));
    Check("by-group tax base", Dec(byGroup[0]["Tax"]) == 45m);
    Check("by-group total base net SRT", Dec(byGroup[0]["Total"]) == 545m);
    Check("by-group doc count", Dec(byGroup[0]["DocCount"]) == 2m);
}
var byGroupC2 = await RptQuery.SalesByGroupAsync(from, to, new SalFlt(Customer: "C2"), ct);
Check("by-group customer filter", byGroupC2.Count == 1 && Dec(byGroupC2[0]["Total"]) == 345m && Dec(byGroupC2[0]["Qty"]) == 4m);

var profitC2 = await RptQuery.ItemProfitabilityAsync(from, to, new SalFlt(Customer: "C2"), ct);
Check("item profitability customer filter revenue base", Sum(profitC2, "Revenue") == 300m, Sum(profitC2, "Revenue").ToString(CultureInfo.InvariantCulture));
var contractC1 = await RptQuery.ContractFulfillmentAsync(from, to, new SalFlt(Customer: "C1"), ct);
Check("contract customer filter", contractC1.Count == 1);
var contractUsd = await RptQuery.ContractFulfillmentAsync(from, to, new SalFlt(Currency: "USD"), ct);
Check("contract currency filter excludes SAR", contractUsd.Count == 0);

Check("customer choices", RptQuery.CustomerChoices().Any(c => c.Key == "C2"));
Check("rep choices", RptQuery.RepChoices().Any(c => c.Key == "REP1"));
Check("cost-center choices", RptQuery.CostCenterChoices().Any(c => c.Key == "CC1"));
Check("currency choices", RptQuery.CurrencyChoices().Any(c => c.Key == "USD"));

Console.WriteLine($"SalRptHarness: {pass} pass, {fail} fail");
return fail == 0 ? 0 : 1;
