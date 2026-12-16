// PosHarness — OptWin L4-L7 + POS X/Z + POS standalone proof
// (SQLite, real PosService/PosRepository + real posting engine).
//   A: schema 136-138 objects exist.
//   B: POS settings round-trip + invalid settings refused (POS-1013).
//   C: standalone route decision (cashier set -> POS, admin/full -> shell).
//   D: payment methods resolve (global + company override, CREDIT).
//   E: held-bill cap refuses the bill past the limit (POS-1011).
//   F: POS sale with method tenders: commission GL, tender rows,
//      loyalty earn (L5/L7).
//   G: points redemption sale: Points tender, Sales Discounts GL,
//      balance movement; over-redemption refused (POS-1014).
//   H: POS return restores points and reverses earn; returns window
//      refuses an old bill (POS-1012).
//   I: terminal tasks seed/save/validate (POS-1018) + touch round-trip.
//   J: X report does not close; denomination close persists rows,
//      counted cash and variance (Z).
//   K: invalid payment method / commission config refused
//   L: drawer paid-in/out (150): expected cash, Z split, perf split.
//      (POS-1015 / POS-1016).
//   N: sale idempotency + cart draft recovery (159): retry returns
//      the original sale, capture-cancel retry adopts the draft,
//      unique index refuses a twin, cart draft round-trips.
//   M: defined-terminal different entry password (155): set,
//      app-password and duplicate refusals, direct lookup, clear.
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

const string Actor = "pos-harness";
const string CompanyCode = "POSH";

var root = Path.Combine(Path.GetTempPath(), "pos-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "posh.db");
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

(decimal Debit, decimal Credit) Gl(long sourceId, string account)
    => (Scalar($"SELECT COALESCE(SUM(l.debit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id=l.account_id JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.source_doc_id='{sourceId}' AND e.company_id='{companyId:D}' AND a.account_code='{account}' AND e.status=1"),
        Scalar($"SELECT COALESCE(SUM(l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id=l.account_id JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.source_doc_id='{sourceId}' AND e.company_id='{companyId:D}' AND a.account_code='{account}' AND e.status=1"));

async Task<string> CatchCode(Func<Task> action)
{
    try { await action(); return string.Empty; }
    catch (AppError ex) { return ex.Code; }
    catch (Exception ex) { return "OTHER:" + ex.GetType().Name + ":" + ex.Message; }
}

string CatchCodeSync(Action action)
{
    try { action(); return string.Empty; }
    catch (AppError ex) { return ex.Code; }
    catch (Exception ex) { return "OTHER:" + ex.GetType().Name + ":" + ex.Message; }
}

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A0 schema migrates (through 138)", migration.Success, migration.Message);
Check("A1 migrations 136-138 objects exist",
    Scalar("SELECT COUNT(*) FROM pragma_table_info('pos_settings') WHERE name IN ('held_bills_limit','returns_window_days','auto_print_receipt','receipt_width_mm','loyalty_enabled','loyalty_earn_pct')") == 6
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('pos_sale_tenders') WHERE name IN ('payment_method_code','gl_account_code','commission_amount','points_amount')") == 4
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('payment_methods') WHERE name IN ('commission_cap','shortcut')") == 2
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('loyalty_entries') WHERE name IN ('entry_kind','source_doc_id')") == 2
    && Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('pos_terminal_tasks','pos_terminal_touch','pos_session_denominations')") == 3);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(CompanyCode, "Pos Harness Co", "Pos Harness Co");
AppHost.Permissions.GrantAllCatalogPermissions(Actor);

Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ('{companyId:D}', '{CompanyCode}', 'POSH Co', 'POSH Co');");
var structure = new AccountingStructureRepository("SQLite", cs);
await structure.CreateFiscalYearAsync(companyId, DateTime.Today.Year, Actor);

foreach (var (code, name, type) in new[]
{
    ("131", "Cash", "ASSET"), ("132", "Bank", "ASSET"), ("1201", "Receivable", "ASSET"), ("1203", "Inventory", "ASSET"),
    ("2205", "Output VAT", "LIABILITY"), ("301", "Sales", "REVENUE"), ("302", "Sales Returns", "REVENUE"),
    ("305", "Sales Discounts", "REVENUE"), ("306", "Other Income", "REVENUE"),
    ("401", "COGS", "EXPENSE"), ("416", "Card Commission", "EXPENSE"),
    ("518", "Miscellaneous Expenses", "EXPENSE"), ("1217", "POS Drawer Clearing", "ASSET")
})
    Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);");

Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item 42', 1, 0, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (1, '{CompanyCode}', 'WH-01', 'Main', 'Main', 1, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{CompanyCode}', 1, 42, 1000, 0, 40, 40, 40000, 0);");

var master = new MasterCardRepository("SQLite", cs);
var customer = new Party { Kind = "C", Code = "CUS-POS", NameEn = "Harness Customer", CreditLimit = 1000000m };
await master.SavePartyAsync(CompanyCode, customer, Actor);

// Company VISA override: 2% commission capped at 3, GL 132, reference required.
Exec($"""
    INSERT INTO payment_methods (id, company_id, code, name_en, kind, gl_account_code, commission_pct, commission_cap, commission_account_code, requires_reference, is_pos_enabled, pos_sort_order, shortcut, created_by)
    VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'VISA', 'Visa', 'Card', '132', 2, 3, '416', 1, 1, 5, 'Ctrl+2', '{Actor}');
    INSERT INTO payment_methods (id, company_id, code, name_en, kind, gl_account_code, commission_pct, commission_cap, commission_account_code, requires_reference, is_pos_enabled, pos_sort_order, created_by)
    VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'MC', 'Mastercard', 'Card', '132', 1, 0, NULL, 0, 1, 6, '{Actor}');
    """);

var pos = new PosService(new PosRepository("SQLite", cs));

// ---------------------------------------------------------------- B: settings
var defaults = await pos.GetSettingsAsync(CompanyCode);
Check("B1 defaults: hold cap 3, window 0, auto-print on, width 80, loyalty off",
    defaults.HeldBillsLimit == 3 && defaults.ReturnsWindowDays == 0 && defaults.AutoPrintReceipt
    && defaults.ReceiptWidthMm == 80 && defaults.ReceiptMarginRightMm == 5 && defaults.ReceiptMarginLeftMm == 5
    && !defaults.LoyaltyEnabled);
await pos.SaveSettingsAsync(CompanyCode, new PosSettings
{
    AllowSessionless = false,
    DefaultTerminalCode = "T1",
    DefaultWarehouseId = 1,
    HeldBillsLimit = 2,
    ReturnsWindowDays = 30,
    AutoPrintReceipt = false,
    ReceiptWidthMm = 58,
    ReceiptMarginRightMm = 3,
    ReceiptMarginLeftMm = 4,
    ReceiptMarginTopMm = 2,
    ReceiptHeaderText = "Harness Header",
    ReceiptFooterText = "Harness Footer",
    LoyaltyEnabled = true,
    LoyaltyEarnPct = 10m,
    LoyaltyRedeemPct = 50m,
    LoyaltyMinPoints = 5m
}, Actor);
var saved = await pos.GetSettingsAsync(CompanyCode);
Check("B2 settings round-trip (L4 behaviours + L5 loyalty + receipt shape)",
    saved.HeldBillsLimit == 2 && saved.ReturnsWindowDays == 30 && !saved.AutoPrintReceipt
    && saved.ReceiptWidthMm == 58 && saved.ReceiptMarginRightMm == 3 && saved.ReceiptMarginLeftMm == 4
    && saved.ReceiptMarginTopMm == 2 && saved.ReceiptHeaderText == "Harness Header"
    && saved.ReceiptFooterText == "Harness Footer" && saved.LoyaltyEnabled
    && saved.LoyaltyEarnPct == 10m && saved.LoyaltyRedeemPct == 50m && saved.LoyaltyMinPoints == 5m);
Check("B3 invalid settings refused (POS-1013)",
    await CatchCode(() => pos.SaveSettingsAsync(CompanyCode, new PosSettings { HeldBillsLimit = -1 }, Actor)) == ErrorCodes.PosSettingsInvalid);

// ---------------------------------------------------------------- C: standalone route
Check("C1 cashier permission set routes to POS",
    PosStandaloneRoute.IsPosOnly(false, new[] { "POS.INVOICE.CREATE", "DOC.POS.POST", "POS.SESSION.OPEN", "SALES.CASH.CREATE" }));
Check("C2 administrator never routes to POS",
    !PosStandaloneRoute.IsPosOnly(true, new[] { "POS.INVOICE.CREATE", "DOC.POS.POST" }));
Check("C3 one full-app permission routes to the shell",
    !PosStandaloneRoute.IsPosOnly(false, new[] { "POS.INVOICE.CREATE", "SYS.SETTINGS.UPDATE" }));
Check("C4 no selling permission routes to the shell",
    !PosStandaloneRoute.IsPosOnly(false, new[] { "POS.REPORTS.VIEW" })
    && !PosStandaloneRoute.IsPosOnly(false, null));

// ---------------------------------------------------------------- D: payment methods
var methods = await pos.GetPosPaymentMethodsAsync(CompanyCode);
Check("D1 POS methods include CASH, CREDIT and the company VISA override",
    methods.Any(m => m.Code == "CASH") && methods.Any(m => m.Code == "CREDIT")
    && methods.Single(m => m.Code == "VISA").CommissionPct == 2m
    && methods.Single(m => m.Code == "VISA").CommissionCap == 3m);
Check("D2 tender mapping: CREDIT on account, Cash cash, Card card; commission capped",
    PosPaymentMethodMath.TenderTypeFor(methods.Single(m => m.Code == "CREDIT")) == PosTenderTypes.OnAccount
    && PosPaymentMethodMath.TenderTypeFor(methods.Single(m => m.Code == "CASH")) == PosTenderTypes.Cash
    && PosPaymentMethodMath.TenderTypeFor(methods.Single(m => m.Code == "VISA")) == PosTenderTypes.Card
    && PosPaymentMethodMath.CommissionFor(methods.Single(m => m.Code == "VISA"), 1000m) == 3m);

// ---------------------------------------------------------------- E: session + hold cap
var session = await pos.OpenSessionAsync(CompanyCode, "T1", "cashier1", 1, "SAR", 100m, Actor);
PosHeldBill Held() => new()
{
    SessionId = session.Id,
    Cashier = "cashier1",
    CurrencyCode = "SAR",
    Lines = { new PosHeldLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item 42", Qty = 1m, UnitPrice = 50m, WarehouseId = 1 } }
};
await pos.HoldBillAsync(CompanyCode, Held(), Actor);
await pos.HoldBillAsync(CompanyCode, Held(), Actor);
Check("E1 third held bill refused at the cap of 2 (POS-1011)",
    await CatchCode(() => pos.HoldBillAsync(CompanyCode, Held(), Actor)) == ErrorCodes.PosHeldBillLimitReached);

// ---------------------------------------------------------------- F: sale with method tenders + earn
InvDoc Sale(decimal price) => new()
{
    Kind = InvDocKind.PosSale,
    DocNo = InvRepo.NextDocNo(InvDocKind.PosSale),
    DocDate = DateTime.Today,
    PartyId = customer.LedgerId,
    PartyCode = customer.Code,
    PartyName = "Harness Customer",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Qty = 1m, UnitPrice = price, WarehouseId = 1 } }
};

var sale1 = PosPosting.CompleteSale(Sale(200m), session.Id, new List<PosTender>
{
    new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m, PaymentMethodCode = "CASH" },
    new() { TenderType = PosTenderTypes.Card, Amount = 100m, PaymentMethodCode = "VISA", CardRef = "AUTH-1" }
}, Actor, _ => new Dictionary<int, LineBatchSerialCapture>());

Check("F1 sale posts", sale1.Status == InvDocStatus.Posted, sale1.Status.ToString());
Check("F2 tender rows carry method, GL and capped commission",
    Scalar($"SELECT COUNT(*) FROM pos_sale_tenders WHERE doc_id={sale1.DocId} AND payment_method_code='VISA' AND gl_account_code='132' AND commission_amount=2") == 1
    && Scalar($"SELECT COUNT(*) FROM pos_sale_tenders WHERE doc_id={sale1.DocId} AND payment_method_code='CASH'") == 1);
Check("F3 GL: cash 131 Dr 100, bank 132 Dr 98 net, commission 416 Dr 2",
    Gl(sale1.DocId, "131").Debit == 100m && Gl(sale1.DocId, "132").Debit == 98m && Gl(sale1.DocId, "416").Debit == 2m,
    $"131={Gl(sale1.DocId, "131")} 132={Gl(sale1.DocId, "132")} 416={Gl(sale1.DocId, "416")}");
Check("F4 loyalty earn 10% of 200 = 20 points, idempotent entry",
    Scalar($"SELECT points_balance FROM loyalty_accounts WHERE company_id='{CompanyCode}' AND party_code='CUS-POS'") == 20m
    && Scalar($"SELECT COUNT(*) FROM loyalty_entries WHERE company_id='{CompanyCode}' AND source_doc_id={sale1.DocId} AND entry_kind='PosEarn' AND points=20") == 1);

// ---------------------------------------------------------------- G: redemption
var sale2 = PosPosting.CompleteSale(Sale(100m), session.Id, new List<PosTender>
{
    new() { TenderType = PosTenderTypes.Points, Amount = 10m, PointsAmount = 10m },
    new() { TenderType = PosTenderTypes.Cash, Amount = 90m, TenderedAmount = 90m, PaymentMethodCode = "CASH" }
}, Actor, _ => new Dictionary<int, LineBatchSerialCapture>());
Check("G1 points sale posts; Points tender persisted with points amount",
    sale2.Status == InvDocStatus.Posted
    && Scalar($"SELECT COUNT(*) FROM pos_sale_tenders WHERE doc_id={sale2.DocId} AND tender_type='Points' AND points_amount=10") == 1);
Check("G2 redeemed points debit Sales Discounts 305",
    Gl(sale2.DocId, "305").Debit == 10m, Gl(sale2.DocId, "305").ToString());
Check("G3 balance 20 - 10 redeemed + 10 earned = 20",
    Scalar($"SELECT points_balance FROM loyalty_accounts WHERE company_id='{CompanyCode}' AND party_code='CUS-POS'") == 20m);
Check("G4 redemption above balance refused (POS-1014), nothing posted",
    CatchCodeSync(() => PosPosting.CompleteSale(Sale(100m), session.Id, new List<PosTender>
    {
        new() { TenderType = PosTenderTypes.Points, Amount = 40m, PointsAmount = 40m },
        new() { TenderType = PosTenderTypes.Cash, Amount = 60m, TenderedAmount = 60m, PaymentMethodCode = "CASH" }
    }, Actor, _ => new Dictionary<int, LineBatchSerialCapture>())) == ErrorCodes.PosLoyaltyInvalid);

// ---------------------------------------------------------------- H: return + window
var original = await pos.GetOriginalBillAsync(CompanyCode, sale2.DocNo);
var returned = PosPosting.CreatePosReturn(original, new Dictionary<int, decimal> { [1] = 1m },
    90m, 0m, session.Id, "Harness return", Actor, _ => new Dictionary<int, LineBatchSerialCapture>(), 10m);
Check("H1 return posts; points restored, earn reversed (balance stays 20)",
    returned.Status == InvDocStatus.Posted
    && Scalar($"SELECT points_balance FROM loyalty_accounts WHERE company_id='{CompanyCode}' AND party_code='CUS-POS'") == 20m
    && Scalar($"SELECT COUNT(*) FROM loyalty_entries WHERE company_id='{CompanyCode}' AND source_doc_id={returned.DocId} AND entry_kind='PosRedeemRestore' AND points=10") == 1
    && Scalar($"SELECT COUNT(*) FROM loyalty_entries WHERE company_id='{CompanyCode}' AND source_doc_id={returned.DocId} AND entry_kind='PosEarnReversal' AND points=-10") == 1);
Check("H2 restored points credit Sales Discounts 305",
    Gl(returned.DocId, "305").Credit == 10m, Gl(returned.DocId, "305").ToString());
Exec($"UPDATE sales_documents SET doc_date='{DateTime.Today.AddDays(-60):yyyy-MM-dd}' WHERE doc_id={sale1.DocId};");
Check("H3 bill older than the 30-day window refused (POS-1012)",
    await CatchCode(() => pos.GetOriginalBillAsync(CompanyCode, sale1.DocNo)) == ErrorCodes.PosReturnWindowExpired);

// ---------------------------------------------------------------- I: tasks + touch
var tasks = await pos.GetTerminalTasksAsync(CompanyCode, "T1", Actor);
Check("I1 first read seeds the implemented operations in order",
    tasks.Count == PosTaskOperations.All.Count
    && tasks[0].OperationKey == PosTaskOperations.Products
    && tasks[^1].OperationKey == PosTaskOperations.Checkout
    && tasks.All(t => t.IsVisible));
var edited = tasks.Select(t => new PosTerminalTask
{
    TerminalCode = "T1",
    OperationKey = t.OperationKey,
    Shortcut = t.OperationKey == PosTaskOperations.HoldBill ? "F6" : t.Shortcut,
    GroupKey = t.GroupKey,
    Colour = t.OperationKey == PosTaskOperations.Checkout ? "#087F8C" : t.Colour,
    SortOrder = t.SortOrder,
    IsVisible = t.OperationKey != PosTaskOperations.ClearSale
}).ToList();
await pos.SaveTerminalTasksAsync(CompanyCode, "T1", edited, Actor);
var reloaded = await pos.GetTerminalTasksAsync(CompanyCode, "T1", Actor);
Check("I2 task edits round-trip (shortcut, colour, visibility)",
    reloaded.Single(t => t.OperationKey == PosTaskOperations.HoldBill).Shortcut == "F6"
    && reloaded.Single(t => t.OperationKey == PosTaskOperations.Checkout).Colour == "#087F8C"
    && !reloaded.Single(t => t.OperationKey == PosTaskOperations.ClearSale).IsVisible);
Check("I3 unimplemented operation refused (POS-1018)",
    await CatchCode(() => pos.SaveTerminalTasksAsync(CompanyCode, "T1",
        new List<PosTerminalTask> { new() { TerminalCode = "T1", OperationKey = "GiftCard", SortOrder = 10 } }, Actor))
    == ErrorCodes.PosTerminalTaskInvalid);
await pos.SaveTerminalTouchAsync(CompanyCode, new PosTerminalTouch
{
    TerminalCode = "T1", ProductButtonWidth = 160, ProductButtonHeight = 110, ShowProductImages = false, ShowProductStock = true
}, Actor);
var touch = await pos.GetTerminalTouchAsync(CompanyCode, "T1");
Check("I4 touch settings round-trip",
    touch.ProductButtonWidth == 160 && touch.ProductButtonHeight == 110 && !touch.ShowProductImages && touch.ShowProductStock);

// ---------------------------------------------------------------- J: X/Z + denominations
var x = await pos.GetXReportAsync(CompanyCode, session.Id);
Check("J1 X report is a non-closing snapshot (kind X, session still open)",
    x.ReportKind == PosReportKinds.X
    && (await pos.GetSessionAsync(CompanyCode, session.Id))?.Status == PosSessionStatuses.Open);
Check("J2 X totals: sales 300, returns 100, points 10, commission 2, expected 200",
    x.SalesTotal == 300m && x.ReturnsTotal == 100m && x.PointsTendered == 10m
    && x.CommissionTotal == 2m && x.ExpectedCash == 200m,
    $"sales={x.SalesTotal} ret={x.ReturnsTotal} pts={x.PointsTendered} comm={x.CommissionTotal} exp={x.ExpectedCash}");
var z = await pos.CloseSessionWithDenominationsAsync(CompanyCode, session.Id, new List<PosCashDenomination>
{
    new() { DenominationValue = 100m, Quantity = 1 },
    new() { DenominationValue = 50m, Quantity = 2 },
    new() { DenominationValue = 10m, Quantity = 3 }
}, Actor);
Check("J3 Z close: kind Z, counted 230 from denominations, variance 30",
    z.ReportKind == PosReportKinds.Z && z.CountedCash == 230m && z.Variance == 30m,
    $"counted={z.CountedCash} var={z.Variance}");
Check("J3b shift-close GL: overage Dr Cash 30 / Cr Other Income 30 (PCL), journal stamped",
    !string.IsNullOrWhiteSpace(z.JournalRef)
    && Scalar($"SELECT COALESCE(SUM(l.debit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id=l.account_id JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.source_doc_type='PCL' AND e.source_doc_id='{session.Id:D}' AND e.status=1 AND a.account_code='131'") == 30m
    && Scalar($"SELECT COALESCE(SUM(l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id=l.account_id JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.source_doc_type='PCL' AND e.source_doc_id='{session.Id:D}' AND e.status=1 AND a.account_code='306'") == 30m,
    $"journal={z.JournalRef}");
Check("J4 denomination rows persisted and session closed",
    Scalar($"SELECT COUNT(*) FROM pos_session_denominations WHERE session_id='{session.Id:D}'") == 3
    && (await pos.GetSessionAsync(CompanyCode, session.Id))?.Status == PosSessionStatuses.Closed);
Check("J5 denomination template reuses the last close values",
    (await pos.GetDenominationTemplateAsync(CompanyCode, "T1")).SequenceEqual(new[] { 100m, 50m, 10m }));

// ---------------------------------------------------------------- K: method refusals
var session2 = await pos.OpenSessionAsync(CompanyCode, "T1", "cashier1", 1, "SAR", 0m, Actor);
Check("K1 non-POS method refused (POS-1015)",
    CatchCodeSync(() => PosPosting.CompleteSale(Sale(50m), session2.Id, new List<PosTender>
    {
        new() { TenderType = PosTenderTypes.Card, Amount = 50m, PaymentMethodCode = "CHEQUE", CardRef = "CHQ-1" }
    }, Actor, _ => new Dictionary<int, LineBatchSerialCapture>())) == ErrorCodes.PosPaymentMethodInvalid);
Check("K2 commission without a commission account refused (POS-1016)",
    CatchCodeSync(() => PosPosting.CompleteSale(Sale(50m), session2.Id, new List<PosTender>
    {
        new() { TenderType = PosTenderTypes.Card, Amount = 50m, PaymentMethodCode = "MC" }
    }, Actor, _ => new Dictionary<int, LineBatchSerialCapture>())) == ErrorCodes.PosCommissionConfigInvalid);
Check("K3 missing required reference refused (POS-1015)",
    CatchCodeSync(() => PosPosting.CompleteSale(Sale(50m), session2.Id, new List<PosTender>
    {
        new() { TenderType = PosTenderTypes.Card, Amount = 50m, PaymentMethodCode = "VISA" }
    }, Actor, _ => new Dictionary<int, LineBatchSerialCapture>())) == ErrorCodes.PosPaymentMethodInvalid);

// ---------------------------------------------------------------- L: drawer movements (150)
var paidIn = await pos.RecordSessionDrawerMovementAsync(CompanyCode, session2.Id, PosDrawerMovementKinds.In, 50m, "Float top-up", "TOP-1", Actor);
await pos.RecordSessionExpenseAsync(CompanyCode, session2.Id, 20m, "Till supplies", null, Actor);
var xl = await pos.GetXReportAsync(CompanyCode, session2.Id);
Check("L1 paid-in numbered PIN, kind persisted, X expected = 0 + 50 - 20",
    paidIn.ExpenseNo.StartsWith("PIN-", StringComparison.Ordinal) && paidIn.MovementKind == "IN"
    && xl.PaidInsCount == 1 && xl.PaidInsTotal == 50m && xl.PaidOutsCount == 1 && xl.PaidOutsTotal == 20m
    && xl.ExpectedCash == 30m,
    $"pin={paidIn.ExpenseNo} in={xl.PaidInsTotal} out={xl.PaidOutsTotal} exp={xl.ExpectedCash}");
Check("L2 unknown movement kind refused (cataloged)",
    await CatchCode(() => pos.RecordSessionDrawerMovementAsync(CompanyCode, session2.Id, "SIDE", 5m, "x", null, Actor))
    == ErrorCodes.PosSessionStateInvalid);
var perf = await pos.GetPerformanceAsync(CompanyCode, DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1), "T1", null);
Check("L3 performance splits paid-ins from paid-outs",
    perf.Sum(r => r.PaidIns) == 50m && perf.Sum(r => r.PaidOuts) == 20m,
    $"in={perf.Sum(r => r.PaidIns)} out={perf.Sum(r => r.PaidOuts)}");

// ---------------------------------------------------------------- M: direct-entry password (155)
var appPassword = PwdHash.Create("CashierApp!234");
Exec($"INSERT INTO users (user_id, company_id, username, password_hash, password_salt, full_name, full_name_ar, full_name_en) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', 'cashier1', '{appPassword.Hash}', '{appPassword.Salt}', 'Cashier One', 'Cashier One', 'Cashier One');");
var terminalId = PosTermRepo.Save(new PosTermRepo.PosTermRec(
    string.Empty, "T1", "Till 1", "Till 1", "WH-01", "131", "132", null, null,
    "CUS-POS", null, "cashier1", true), Actor);
Check("M1 entry-password columns exist (155)",
    Scalar("SELECT COUNT(*) FROM pragma_table_info('pos_terminals') WHERE name IN ('entry_password_hash','entry_password_salt')") == 2);
Check("M2 entry password equal to app password refused (POS-1019)",
    CatchCodeSync(() => PosTermRepo.SetEntryPassword(terminalId, "CashierApp!234", "cashier1", Actor))
    == ErrorCodes.PosEntryPasswordInvalid);
PosTermRepo.SetEntryPassword(terminalId, "TillEntry!987", "cashier1", Actor);
Check("M3 permitted user + different entry password finds exactly T1",
    PosTermRepo.FindEntryTerminalCode("cashier1", "TillEntry!987") == "T1"
    && PosTermRepo.FindByCode("T1")?.HasEntryPassword == true);
Check("M4 other user and wrong password do not enter",
    PosTermRepo.FindEntryTerminalCode("other", "TillEntry!987") is null
    && PosTermRepo.FindEntryTerminalCode("cashier1", "WrongEntry!987") is null);
var terminal2Id = PosTermRepo.Save(new PosTermRepo.PosTermRec(
    string.Empty, "T2", "Till 2", "Till 2", "WH-01", "131", "132", null, null,
    "CUS-POS", null, "cashier1", true), Actor);
Check("M5 same entry password on another terminal refused (POS-1019)",
    CatchCodeSync(() => PosTermRepo.SetEntryPassword(terminal2Id, "TillEntry!987", "cashier1", Actor))
    == ErrorCodes.PosEntryPasswordInvalid);
PosTermRepo.ClearEntryPassword(terminalId, Actor);
Check("M6 cleared entry password no longer enters",
    PosTermRepo.FindEntryTerminalCode("cashier1", "TillEntry!987") is null
    && PosTermRepo.FindByCode("T1")?.HasEntryPassword == false);


// ---------------------------------------------------------------- N: idempotency + cart draft (159)
Check("N1 migration 159 objects exist",
    Scalar("SELECT COUNT(*) FROM pragma_table_info('sales_documents') WHERE name='pos_idempotency_key'") == 1
    && Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('pos_cart_drafts','pos_cart_draft_lines')") == 2
    && Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='ux_sales_documents_pos_idempotency'") == 1);
InvDoc SaleKey(decimal price, string key)
{
    var doc = Sale(price);
    doc.PosIdempotencyKey = key;
    return doc;
}
var idemKey = PosPosting.NewIdempotencyKey();
var cash100 = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m, PaymentMethodCode = "CASH" } };
var stockBefore = Scalar("SELECT available_qty FROM material_stock_balances WHERE company_id='POSH' AND material_id=42 AND warehouse_id=1");
var idemSale = PosPosting.CompleteSale(SaleKey(100m, idemKey), session2.Id, cash100, Actor,
    _ => new Dictionary<int, LineBatchSerialCapture>());
var idemRetry = PosPosting.CompleteSale(SaleKey(100m, idemKey), session2.Id, cash100, Actor,
    _ => new Dictionary<int, LineBatchSerialCapture>());
Check("N2 retry with same key returns original sale, stock/tenders/GL once",
    idemSale.Status == InvDocStatus.Posted && idemRetry.DocId == idemSale.DocId && idemRetry.DocNo == idemSale.DocNo
    && Scalar("SELECT available_qty FROM material_stock_balances WHERE company_id='POSH' AND material_id=42 AND warehouse_id=1") == stockBefore - 1
    && Scalar($"SELECT COUNT(*) FROM pos_sale_tenders WHERE doc_id={idemSale.DocId}") == 1
    && Scalar($"SELECT COUNT(*) FROM sales_documents WHERE pos_idempotency_key='{idemKey}' AND is_deleted=0") == 1,
    $"sale={idemSale.DocNo} retry={idemRetry.DocNo}");
var draftKey = PosPosting.NewIdempotencyKey();
var cancelledCapture = PosPosting.CompleteSale(SaleKey(100m, draftKey), session2.Id, cash100, Actor, _ => null);
var adopted = PosPosting.CompleteSale(SaleKey(100m, draftKey), session2.Id, cash100, Actor,
    _ => new Dictionary<int, LineBatchSerialCapture>());
Check("N3 capture-cancel retry adopts the same draft document",
    cancelledCapture.Status == InvDocStatus.Draft && adopted.Status == InvDocStatus.Posted
    && adopted.DocId == cancelledCapture.DocId && adopted.DocNo == cancelledCapture.DocNo
    && Scalar($"SELECT COUNT(*) FROM sales_documents WHERE pos_idempotency_key='{draftKey}' AND is_deleted=0") == 1);
var twin = Sale(100m);
InvRepo.SaveDraft(twin);
Check("N4 unique index refuses stamping the key on a second document",
    CatchCodeSync(() => Exec($"UPDATE sales_documents SET pos_idempotency_key='{idemKey}' WHERE doc_id={twin.DocId}"))
        .StartsWith("OTHER:SqliteException", StringComparison.Ordinal));
var cartKey = PosPosting.NewIdempotencyKey();
PosCartDraftStore.Save("T1", Actor, new PosCartDraft(cartKey, customer.LedgerId, customer.Code,
    "Harness Customer", "SAR", 5m, "VISA",
    new List<PosCartDraftLine> { new(42, "MAT-42", "Item 42", "pcs", 2m, 50m, 10m, 0m, "", "Exclusive") }));
var restoredCart = PosCartDraftStore.Load("T1", Actor);
Check("N5 cart draft round-trips with its idempotency key; other cashier none",
    restoredCart is not null && restoredCart.IdempotencyKey == cartKey
    && restoredCart.BillDiscount == 5m && restoredCart.PaymentMethodCode == "VISA"
    && restoredCart.Lines.Count == 1 && restoredCart.Lines[0].Qty == 2m
    && PosCartDraftStore.Load("T1", "someone-else") is null);
PosCartDraftStore.Clear("T1", Actor);
Check("N6 cleared cart draft is gone",
    PosCartDraftStore.Load("T1", Actor) is null
    && Scalar("SELECT COUNT(*) FROM pos_cart_draft_lines") == 0);

Console.WriteLine($"PosHarness: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
