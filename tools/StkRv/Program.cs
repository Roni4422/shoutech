// Stock reservation harness (migration 139, SQLite, headless).
// Drives the REAL order chain: SO post reserves (full + partial + unit
// equivalents + service skip), a second order takes only free stock, a
// foreign issue into reserved stock is refused (SAL-7030), partial
// delivery consumes, DLV reversal restores, a DLV-linked invoice does
// not double-consume, close releases, direct SO->SAL consumes and its
// reversal restores stock + hold, amend releases and repost re-reserves,
// recycle-bin delete releases and restore re-reserves.
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infrastructure;

const string Actor = "stkresv-harness";
const string CompanyCode = "RES";
const string Company2Code = "RES2";

var root = Path.Combine(Path.GetTempPath(), "stkresv-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "stkresv.db");
var cs = $"Data Source={dbPath};";
var companyId = Guid.NewGuid();
var company2Id = Guid.NewGuid();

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

decimal OnHand(long materialId, string company = CompanyCode)
    => Scalar($"SELECT COALESCE(available_qty,0) FROM material_stock_balances WHERE company_id='{company}' AND warehouse_id=1 AND material_id={materialId}");

decimal Reserved(long materialId, string company = CompanyCode, long warehouseId = 1)
    => Scalar($"SELECT COALESCE(reserved_qty,0) FROM material_stock_balances WHERE company_id='{company}' AND warehouse_id={warehouseId} AND material_id={materialId}");

decimal ResvQty(long orderId, int lineNo, string column)
    => Scalar($"SELECT COALESCE({column},0) FROM stock_reservations WHERE sales_order_id={orderId} AND source_line_no={lineNo}");

string ResvStatus(long orderId, int lineNo)
    => ScalarText($"SELECT status FROM stock_reservations WHERE sales_order_id={orderId} AND source_line_no={lineNo}");

async Task<Exception?> Capture(Func<Task> action)
{
    try { await action(); return null; }
    catch (Exception ex) { return ex; }
}

CommercialDocumentDraft OrderDraft(Guid company, string docNo, params CommercialLineDraft[] lines)
    => new(company, CommercialDocKinds.SalesOrder, docNo, new DateOnly(2026, 11, 1),
        7, "Reservation Customer", 1, "SAR", 1m, "Stock reservation harness",
        lines, "CUS-1");

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("schema migrates (through 139)", migration.Success, migration.Message);
Check("stock_reservations table exists",
    Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='stock_reservations'") == 1);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(CompanyCode, "Reservation Co", "Reservation Co");

foreach (var (id, code) in new[] { (companyId, CompanyCode), (company2Id, Company2Code) })
{
    Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ('{id:D}', '{code}', '{code} Co', '{code} Co');");
    foreach (var (acct, name, type) in new[]
    {
        ("1201", "Receivable", "ASSET"), ("1203", "Inventory", "ASSET"),
        ("1215", "Stock Delivered Not Billed", "ASSET"), ("2205", "Output VAT", "LIABILITY"),
        ("301", "Sales", "REVENUE"), ("401", "COGS", "EXPENSE")
    })
        Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{id:D}', '{acct}', '{name}', '{type}', 1, 1, 0);");
    await new AccountingStructureRepository("SQLite", cs).CreateFiscalYearAsync(id, 2026, Actor);
    Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES ({(code == CompanyCode ? 1 : 2)}, '{code}', 'WH-01', 'Main', 'Main', 1, 0);");
}

Exec($"INSERT INTO parties (id, company_id, kind, code, name_en, credit_limit, is_active, is_deleted, created_by, ledger_id) VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'C', 'CUS-1', 'Reservation Customer', 1000000, 1, 0, '{Actor}', 7);");
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item 42', 1, 0, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (43, '{CompanyCode}', 'MAT-43', 'Item 43', 1, 0, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (44, '{CompanyCode}', 'SVC-44', 'Service 44', 0, 1, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted, unit1, unit1_factor, unit2, unit2_factor) VALUES (45, '{CompanyCode}', 'MAT-45', 'Item 45', 1, 0, 'WeightedAvg', 0, 0, 'KG', 1, 'G', 0.001);");
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (142, '{Company2Code}', 'MAT-142', 'Item 142', 1, 0, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{CompanyCode}', 1, 42, 100, 0, 10, 10, 1000, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{CompanyCode}', 1, 43, 10, 0, 5, 5, 50, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{CompanyCode}', 1, 45, 100, 0, 2, 2, 200, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{Company2Code}', 2, 142, 20, 0, 3, 3, 60, 0);");

var orders = new OrderDocumentRepository("SQLite", cs);
var chain = new CommercialDocumentRepository("SQLite", cs);
var service = new OrderService(orders, chain);

// ------------------------------------------------- quotation never reserves
var quoId = await orders.CreateDraftAsync(CommercialDocSide.Sales, new CommercialDocumentDraft(
    companyId, CommercialDocKinds.SalesQuotation, "QUO-RES-1", new DateOnly(2026, 11, 1),
    7, "Reservation Customer", 1, "SAR", 1m, null,
    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 20m, 0m, 0m, 1) }, "CUS-1"), Actor);
await service.PostOrderAsync(CommercialDocSide.Sales, quoId, Actor);
Check("quotation posts without reserving",
    Scalar($"SELECT COUNT(*) FROM stock_reservations WHERE sales_order_id={quoId}") == 0 && Reserved(42) == 0m);

// ------------------------------------------------- SO1: full + partial reserve
var so1 = await service.CreateOrderAsync(OrderDraft(companyId, "SO-RES-1",
    new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 60m, 20m, 0m, 0m, 1),
    new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 25m, 10m, 0m, 0m, 1),
    new CommercialLineDraft(44, "SVC-44", "Service 44", "PCS", 5m, 50m, 0m, 0m, 1),
    new CommercialLineDraft(45, "MAT-45", "Item 45", "G", 5000m, 0.01m, 0m, 0m, 1, UomFactor: 0.001m)), Actor);
await service.PostOrderAsync(CommercialDocSide.Sales, so1, Actor);
Check("SO1 post reserves 60 of MAT-42", ResvQty(so1, 1, "reserved_qty") == 60m && Reserved(42) == 60m && OnHand(42) == 100m,
    $"line={ResvQty(so1, 1, "reserved_qty")} balance={Reserved(42)}");
Check("SO1 partial reserve: 10 of 25 MAT-43 (stock short, posting not blocked)",
    ResvQty(so1, 2, "reserved_qty") == 10m && ResvQty(so1, 2, "ordered_qty") == 25m && ResvStatus(so1, 2) == "Active");
Check("service line never reserves",
    Scalar($"SELECT COUNT(*) FROM stock_reservations WHERE sales_order_id={so1} AND source_line_no=3") == 0);
Check("unit line reserves in base units (5000 G = 5 KG)",
    ResvQty(so1, 4, "reserved_qty") == 5m && Reserved(45) == 5m);

var progress1 = await service.GetProgressAsync(CommercialDocSide.Sales, so1);
Check("progress shows reserved per line in line units (60 / 10 / 5000)",
    progress1.Lines[0].ReservedQty == 60m && progress1.Lines[1].ReservedQty == 10m
    && progress1.Lines[1].UnreservedQty == 15m && progress1.Lines[3].ReservedQty == 5000m,
    string.Join(",", progress1.Lines.Select(l => l.ReservedQty)));

// ------------------------------------------------- SO2 takes only free stock
var so2 = await service.CreateOrderAsync(OrderDraft(companyId, "SO-RES-2",
    new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 50m, 20m, 0m, 0m, 1)), Actor);
await service.PostOrderAsync(CommercialDocSide.Sales, so2, Actor);
Check("SO2 reserves only the free 40 of 50", ResvQty(so2, 1, "reserved_qty") == 40m && Reserved(42) == 100m);

// ------------------------------------------------- foreign issue refused
Exception? issueEx = null;
using (var connection = new SqliteConnection(cs))
{
    connection.Open();
    using var tx = connection.BeginTransaction();
    try
    {
        StockValuationEngine.Apply(connection, tx, "SQLite",
            new StockMovementRequest(CompanyCode, 1, 42, "2026-11-02", "SAL", "FOREIGN-1", QtyIn: 0m, QtyOut: 1m));
        tx.Commit();
    }
    catch (Exception ex) { issueEx = ex; tx.Rollback(); }
}
Check("foreign issue into reserved stock refused SAL-7030",
    issueEx is AppError { Code: "SAL-7030" }, issueEx?.GetType().Name ?? "no exception");
Check("refused issue changed nothing", OnHand(42) == 100m && Reserved(42) == 100m);

// ------------------------------------------------- report availability
var reportRows = await RptQuery.StockBalancesAsync(null, "MAT-42", null, null, CancellationToken.None);
var reportRow = reportRows.FirstOrDefault(r => Convert.ToString(r.GetValueOrDefault("MaterialCode"), CultureInfo.InvariantCulture) == "MAT-42");
Check("stock report: free 0, reserved 100, on-hand 100 (no double count)",
    reportRow is not null
    && Convert.ToDecimal(reportRow.GetValueOrDefault("Qty"), CultureInfo.InvariantCulture) == 0m
    && Convert.ToDecimal(reportRow.GetValueOrDefault("Reserved"), CultureInfo.InvariantCulture) == 100m
    && Convert.ToDecimal(reportRow.GetValueOrDefault("OnHand"), CultureInfo.InvariantCulture) == 100m);

// ------------------------------------------------- partial delivery consumes
var (dlv1, _) = await service.CreateSalesDeliveryAsync(so1, new DateOnly(2026, 11, 3), Actor, _ => true,
    new Dictionary<int, decimal> { [1] = 20m });
await service.PostSalesDeliveryAsync(dlv1, Actor, _ => true);
Check("partial delivery 20 consumes 20 of SO1 hold",
    OnHand(42) == 80m && Reserved(42) == 80m && ResvQty(so1, 1, "reserved_qty") == 40m
    && ResvQty(so1, 1, "consumed_qty") == 20m && ResvStatus(so1, 1) == "PartiallyConsumed",
    $"onhand={OnHand(42)} reserved={Reserved(42)} line={ResvQty(so1, 1, "reserved_qty")}/{ResvQty(so1, 1, "consumed_qty")}");

// ------------------------------------------------- DLV reversal restores
await service.ReverseSalesChainDocumentAsync(dlv1, "Harness reversal", Actor);
Check("DLV reversal restores stock and hold",
    OnHand(42) == 100m && Reserved(42) == 100m && ResvQty(so1, 1, "reserved_qty") == 60m
    && ResvQty(so1, 1, "consumed_qty") == 0m && ResvStatus(so1, 1) == "Active"
    && Scalar($"SELECT COALESCE(SUM(qty),0) FROM stock_reservation_events WHERE source_doc_id={dlv1} AND event_type='Restore'") == 20m);

// ------------------------------------------------- deliver + invoice (no double consume)
var (dlv2, _) = await service.CreateSalesDeliveryAsync(so1, new DateOnly(2026, 11, 4), Actor, _ => true,
    new Dictionary<int, decimal> { [1] = 20m });
await service.PostSalesDeliveryAsync(dlv2, Actor, _ => true);
var (sal1, _) = await service.CreateSalesInvoiceFromDeliveryAsync(dlv2, new DateOnly(2026, 11, 5), Actor, _ => true);
await service.PostSalesChainDocumentAsync(sal1, Actor, _ => true);
Check("DLV-linked invoice does not consume twice",
    OnHand(42) == 80m && Reserved(42) == 80m && ResvQty(so1, 1, "consumed_qty") == 20m
    && Scalar($"SELECT COUNT(*) FROM stock_reservation_events WHERE source_doc_id={sal1} AND event_type='Consume'") == 0);

// ------------------------------------------------- direct invoice beyond hold refused
var convertEx = await Capture(() => service.ConvertToInvoiceAsync(CommercialDocSide.Sales, so2, new DateOnly(2026, 11, 6), Actor, _ => true));
Check("direct invoice of 50 refused while only 40 held + 0 free (SAL-7030)",
    convertEx is AppError { Code: "SAL-7030" }, convertEx?.GetType().Name ?? "no exception");
Check("refused conversion rolled back (no invoice, stock untouched)",
    Scalar($"SELECT COUNT(*) FROM document_links WHERE source_doc_id={so2} AND target_doc_kind='SAL'") == 0
    && OnHand(42) == 80m && Reserved(42) == 80m);

// ------------------------------------------------- close releases, then direct invoice consumes
await service.CloseOrderAsync(CommercialDocSide.Sales, so1, Actor);
Check("closing SO1 releases its holds (42:40, 43:10, 45:5)",
    Reserved(42) == 40m && Reserved(43) == 0m && Reserved(45) == 0m
    && ResvStatus(so1, 1) == "Released" && ResvQty(so1, 1, "released_qty") == 40m);

var (sal2, _) = await service.ConvertToInvoiceAsync(CommercialDocSide.Sales, so2, new DateOnly(2026, 11, 7), Actor, _ => true);
Check("direct invoice consumes hold + free stock (50 issued)",
    OnHand(42) == 30m && Reserved(42) == 0m && ResvQty(so2, 1, "consumed_qty") == 40m
    && ResvStatus(so2, 1) == "Consumed",
    $"onhand={OnHand(42)} reserved={Reserved(42)} consumed={ResvQty(so2, 1, "consumed_qty")} status={ResvStatus(so2, 1)}");

// ------------------------------------------------- direct invoice reversal restores
await service.ReverseSalesChainDocumentAsync(sal2, "Harness direct reversal", Actor);
Check("direct invoice reversal returns stock and restores hold",
    OnHand(42) == 80m && Reserved(42) == 40m && ResvQty(so2, 1, "reserved_qty") == 40m
    && ResvQty(so2, 1, "consumed_qty") == 0m && ResvStatus(so2, 1) == "Active",
    $"onhand={OnHand(42)} reserved={Reserved(42)} line={ResvQty(so2, 1, "reserved_qty")}/{ResvQty(so2, 1, "consumed_qty")}");

await service.CancelOrderAsync(CommercialDocSide.Sales, so2, Actor, reason: "Harness cancel");
Check("cancel releases the restored hold",
    Reserved(42) == 0m && ResvStatus(so2, 1) == "Released" && ResvQty(so2, 1, "released_qty") == 40m);

// ------------------------------------------------- amend releases, repost re-reserves
var so3 = await service.CreateOrderAsync(OrderDraft(companyId, "SO-RES-3",
    new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 8m, 10m, 0m, 0m, 1)), Actor);
await service.PostOrderAsync(CommercialDocSide.Sales, so3, Actor);
Check("SO3 reserves 8", Reserved(43) == 8m && ResvQty(so3, 1, "reserved_qty") == 8m);
await chain.AmendSalesDocumentAsync(so3, OrderDraft(companyId, "SO-RES-3",
    new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 6m, 10m, 0m, 0m, 1)), 1, Actor, "Harness amend");
Check("amend to draft releases the hold",
    Reserved(43) == 0m && ResvStatus(so3, 1) == "Released"
    && ScalarText($"SELECT status FROM sales_documents WHERE doc_id={so3}") == "Draft");
await service.PostOrderAsync(CommercialDocSide.Sales, so3, Actor);
Check("repost re-reserves the amended quantity 6",
    Reserved(43) == 6m && ResvQty(so3, 1, "reserved_qty") == 6m && ResvStatus(so3, 1) == "Active");

// ------------------------------------------------- company isolation
var soOther = await service.CreateOrderAsync(new CommercialDocumentDraft(
    company2Id, CommercialDocKinds.SalesOrder, "SO-RES-OTHER", new DateOnly(2026, 11, 1),
    null, null, 2, "SAR", 1m, null,
    new[] { new CommercialLineDraft(142, "MAT-142", "Item 142", "PCS", 5m, 10m, 0m, 0m, 2) }), Actor);
await service.PostOrderAsync(CommercialDocSide.Sales, soOther, Actor);
Check("second company reserves only its own stock",
    Reserved(142, Company2Code, 2) == 5m && Reserved(43) == 6m && Reserved(42) == 0m);

// ------------------------------------------------- recycle bin release / restore
DocBinSvc.SoftDeleteChainDocument(true, so3, CommercialDocKinds.SalesOrder, Actor);
Check("binning SO3 releases its hold",
    Reserved(43) == 0m && ResvStatus(so3, 1) == "Released" && ResvQty(so3, 1, "released_qty") == 6m
    && Scalar($"SELECT is_deleted FROM sales_documents WHERE doc_id={so3}") == 1,
    $"reserved={Reserved(43)} status={ResvStatus(so3, 1)} released={ResvQty(so3, 1, "released_qty")}");
DocBinSvc.RestoreChainDocument(true, so3, CommercialDocKinds.SalesOrder, Actor);
Check("restoring SO3 re-reserves from free stock",
    Reserved(43) == 6m && ResvQty(so3, 1, "reserved_qty") == 6m && ResvStatus(so3, 1) == "Active"
    && Scalar($"SELECT is_deleted FROM sales_documents WHERE doc_id={so3}") == 0,
    $"reserved={Reserved(43)} status={ResvStatus(so3, 1)} line={ResvQty(so3, 1, "reserved_qty")}");

// ------------------------------------------------- audit trail
Check("reservation events cover Reserve/Consume/Release/Restore",
    Scalar("SELECT COUNT(DISTINCT event_type) FROM stock_reservation_events") == 4);
Check("document events record allocations",
    Scalar($"SELECT COUNT(*) FROM sau_document_events WHERE event_type='Allocated' AND doc_id IN ({so1},{so2})") >= 4);


// ------------------------------------------------- stage 4 inventory
// Service-material rule at the engine choke point + shortage list on
// free stock (available - reserved), legacy Service item_type honored.
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, item_type, min_qty, cost_method, allow_negative, is_deleted) VALUES (46, '{CompanyCode}', 'LEG-SVC', 'Legacy service type', 1, 0, 'Service', 10, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{CompanyCode}', 1, 46, 3, 0, 5, 5, 15, 0);");
Exec($"UPDATE materials SET min_qty = 5 WHERE material_id = 43;");
Exec($"UPDATE materials SET min_qty = 10 WHERE material_id = 44;");

Exception? svcEx = null;
using (var connection = new SqliteConnection(cs))
{
    connection.Open();
    using var tx = connection.BeginTransaction();
    try
    {
        StockValuationEngine.Apply(connection, tx, "SQLite",
            new StockMovementRequest(CompanyCode, 1, 44, "2026-11-08", "ENT", "SVC-IN-1", QtyIn: 5m, QtyOut: 0m, ReceiptUnitCost: 10m));
        tx.Commit();
    }
    catch (Exception ex) { svcEx = ex; tx.Rollback(); }
}
Check("engine refuses stock receipt for service material INV-6020",
    svcEx is AppError { Code: "INV-6020" }
    && Scalar($"SELECT COUNT(*) FROM material_stock_movements WHERE material_id=44") == 0
    && Scalar($"SELECT COUNT(*) FROM material_stock_balances WHERE material_id=44") == 0,
    svcEx?.GetType().Name ?? "no exception");

Exception? legacyEx = null;
using (var connection = new SqliteConnection(cs))
{
    connection.Open();
    using var tx = connection.BeginTransaction();
    try
    {
        StockValuationEngine.Apply(connection, tx, "SQLite",
            new StockMovementRequest(CompanyCode, 1, 46, "2026-11-08", "ENT", "LEG-IN-1", QtyIn: 5m, QtyOut: 0m, ReceiptUnitCost: 10m));
        tx.Commit();
    }
    catch (Exception ex) { legacyEx = ex; tx.Rollback(); }
}
Check("engine refuses legacy Service item_type despite stocked flags INV-6020",
    legacyEx is AppError { Code: "INV-6020" } && OnHand(46) == 3m,
    legacyEx?.GetType().Name ?? "no exception");

// MAT-43: on hand 10, reserved 6, minimum 5 -> free 4 is a shortage
// (gross available 10 would have hidden it).
var shortages = await RptQuery.ShortagesAsync(null, null, null, CancellationToken.None);
string ShortCode(IReadOnlyDictionary<string, object?> r) =>
    Convert.ToString(r.GetValueOrDefault("MaterialCode"), CultureInfo.InvariantCulture) ?? string.Empty;
var shortage43 = shortages.FirstOrDefault(r => ShortCode(r) == "MAT-43");
Check("shortage list uses free stock (10 - 6 reserved = 4 <= min 5)",
    shortage43 is not null
    && Convert.ToDecimal(shortage43.GetValueOrDefault("AvailableQty"), CultureInfo.InvariantCulture) == 4m);
Check("shortage list excludes service and legacy Service-type materials",
    shortages.All(r => ShortCode(r) != "SVC-44" && ShortCode(r) != "LEG-SVC"));
var balanceRows = await RptQuery.StockBalancesAsync(null, "LEG-SVC", null, null, CancellationToken.None);
Check("stock balance report excludes legacy Service-type material",
    balanceRows.All(r => Convert.ToString(r.GetValueOrDefault("MaterialCode"), CultureInfo.InvariantCulture) != "LEG-SVC"));

Console.WriteLine($"--- {pass} PASS / {fail} FAIL ---");
return fail == 0 ? 0 : 1;
