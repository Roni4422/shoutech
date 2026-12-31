// Issue 42 cycle-integration matrix (SQLite, headless).
// ONE migrated database, ONE company story, expected-vs-actual
// balances after every step: stock entry/exit (no journal),
// purchase, sales with a service line (never stock), sales and
// purchase returns, receipt and payment vouchers with party links,
// POS cash sale offline, stock transfer, manufacturing, invoice
// reversal (compensating return), company-switch isolation, POS
// sync outbox idempotency, licensing trial, migration re-run
// (upgrade), trial-balance and inventory-GL tie-outs, year close.
// Exit code 0 only when every check passes. Evidence consumer:
// the release gate in docs/SALE_READINESS.md.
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

const string Actor = "cycmx-harness";
const string Co = "MX1";
const string CoB = "MX2";

var root = Path.Combine(Path.GetTempPath(), "cycmx-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "mx.db");
var cs = $"Data Source={dbPath};";
var companyId = Guid.NewGuid();
var companyBId = Guid.NewGuid();

var pass = 0;
var fail = 0;
void Check(string name, decimal expected, decimal actual)
{
    var ok = expected == actual;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} - {name} | expected {expected} actual {actual}");
    if (ok) pass++; else fail++;
}
void CheckTrue(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}
void Exec(string sql)
{
    using var c = new SqliteConnection(cs);
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
}
decimal Scalar(string sql)
{
    using var c = new SqliteConnection(cs);
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    var v = cmd.ExecuteScalar();
    return v is null or DBNull ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}
// Net debit (debit - credit) over posted entries of company A.
decimal GlNet(string account) => Scalar(
    $"SELECT COALESCE(SUM(l.debit)-SUM(l.credit),0) FROM journal_entry_lines l " +
    $"JOIN chart_of_accounts a ON a.account_id=l.account_id " +
    $"JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id " +
    $"WHERE e.company_id='{companyId:D}' AND a.account_code='{account}' AND e.status=1");
decimal Stock(long item, long? wh = null) => Scalar(
    $"SELECT COALESCE(SUM(available_qty),0) FROM item_stock_balances WHERE company_id='{Co}' AND item_id={item}" +
    (wh is null ? "" : $" AND warehouse_id={wh}"));
decimal PartyNet(long partyId) => Scalar( // credit - debit
    $"SELECT COALESCE(SUM(credit)-SUM(debit),0) FROM party_ledger WHERE company_id='{Co}' AND party_id={partyId}");
decimal JournalCount() => Scalar(
    $"SELECT COUNT(*) FROM journal_entries WHERE company_id='{companyId:D}' AND status=1");

InvDoc PostDoc(InvDocKind kind, InvLine[] lines, long partyId = 7,
    string partyCode = "CUST-1", string partyName = "Customer One",
    decimal paid = 0m, long? originalId = null, InvDocKind? originalKind = null,
    string originalNo = "", int warehouseId = 1)
{
    var doc = new InvDoc
    {
        Kind = kind,
        DocNo = InvRepo.NextDocNo(kind),
        DocDate = new DateTime(2026, 3, 10),
        PartyId = partyId,
        PartyCode = partyCode,
        PartyName = partyName,
        WarehouseId = warehouseId,
        CurrencyCode = "SAR",
        PaidAmount = paid,
        OriginalDocId = originalId,
        OriginalDocKind = originalKind,
        OriginalDocNo = originalNo,
        PaymentMethod = kind == InvDocKind.PosSale
            ? InvPaymentMethod.Cash : InvPaymentMethod.Credit,
        Lines = lines.ToList()
    };
    InvRepo.SaveDraft(doc);
    InvRepo.Post(doc.DocId, kind, Actor);
    return doc;
}
InvLine Line(long item, string code, decimal qty, decimal price, int wh = 1) =>
    new() { LineNo = 1, ItemId = item, ItemCode = code, Qty = qty, UnitPrice = price, WarehouseId = wh };

// ------------------------------------------------------------ setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
CheckTrue("fresh database migrates", migration.Success, migration.Message);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings
    { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(Co, "Matrix Co", "Matrix Co");

Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ('{companyId:D}', '{Co}', 'Matrix Co', 'Matrix Co');");
Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ('{companyBId:D}', '{CoB}', 'Other Co', 'Other Co');");
foreach (var (code, name, type) in new[]
{
    ("131", "Cash", "ASSET"), ("1201", "Receivable", "ASSET"),
    ("1203", "Inventory", "ASSET"), ("2201", "Payable", "LIABILITY"),
    ("2104", "Retained Earnings", "EQUITY"), ("301", "Sales", "REVENUE"),
    ("302", "Sales Returns", "REVENUE"), ("401", "COGS", "EXPENSE"),
    ("402", "Purchases", "EXPENSE"), ("403", "Purchase Returns", "EXPENSE")
})
    Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);");

var structure = new AccountingStructureRepository("SQLite", cs);
await structure.CreateFiscalYearAsync(companyId, 2026, Actor);

Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (1, '{Co}', 1, 'Main', 'Main', 1, 0);");
Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (2, '{Co}', 2, 'Branch', 'Branch', 1, 0);");
Exec($"INSERT INTO items (item_id, company_id, code, name, is_stocked, is_service, avg_cost, is_deleted) VALUES (42, '{Co}', 'MAT-42', 'Item', 1, 0, 10, 0);");
Exec($"INSERT INTO items (item_id, company_id, code, name, is_stocked, is_service, item_type, avg_cost, is_deleted) VALUES (43, '{Co}', 'SVC-43', 'Delivery service', 0, 1, 'Service', 0, 0);");
Exec($"INSERT INTO items (item_id, company_id, code, name, is_stocked, is_service, avg_cost, is_deleted) VALUES (1, '{Co}', 'RM-1', 'Raw', 1, 0, 2, 0);");
Exec($"INSERT INTO items (item_id, company_id, code, name, is_stocked, is_service, avg_cost, is_deleted) VALUES (2, '{Co}', 'FG-1', 'Finished', 1, 0, 0, 0);");
// Opening stock: item 42 = 100 @ 10, raw = 100 @ 2.
Exec($"INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, average_cost, last_cost, stock_value) VALUES ('{Co}', 1, 42, 100, 10, 10, 1000);");
Exec($"INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, average_cost, last_cost, stock_value) VALUES ('{Co}', 1, 1, 100, 2, 2, 200);");
Exec($"INSERT INTO item_stock_movements (company_id, warehouse_id, item_id, movement_date, movement_type, document_no, qty_in, qty_out, unit_cost, note) VALUES ('{Co}', 1, 1, '2026-03-01', 'OPN', 'OPEN-RM-1', 100, 0, 2, 'Opening stock fixture');");
Exec($"INSERT INTO parties (id, company_id, kind, code, name_en, credit_limit, is_active, is_deleted, created_by, ledger_id) VALUES ('{Guid.NewGuid():D}', '{Co}', 'C', 'CUST-1', 'Customer One', 0, 1, 0, '{Actor}', 7);");
Exec($"INSERT INTO parties (id, company_id, kind, code, name_en, credit_limit, is_active, is_deleted, created_by, ledger_id) VALUES ('{Guid.NewGuid():D}', '{Co}', 'S', 'SUP-1', 'Supplier One', 0, 1, 0, '{Actor}', 9);");

var journalRepo = new JournalRepository("SQLite", cs);
var journal = new JournalService(journalRepo);
async Task<Guid> Voucher(string docNo, string debitAcc, string creditAcc, decimal amount,
    VoucherPartyLinkRequest? link = null, string? series = null)
{
    var debitId = await journalRepo.ResolveAccountIdAsync(companyId, debitAcc);
    var creditId = await journalRepo.ResolveAccountIdAsync(companyId, creditAcc);
    var id = await journal.CreateDraftAsync(companyId, new DateOnly(2026, 3, 10),
        $"Matrix {docNo}", Actor,
        new[]
        {
            new JournalLineRequest(debitId, amount, 0m),
            new JournalLineRequest(creditId, 0m, amount)
        },
        documentNumber: docNo, partyLink: link);
    await journal.PostAsync(id, Actor);
    return id;
}

// Opening journal ties inventory GL to opening stock value (1200).
await Voucher("JV-OPEN", "1203", "2104", 1200m);
Check("opening inventory GL debit", 1200m, GlNet("1203"));

// ------------------------------------------ stock entry/exit: no journal
var journalsBefore = JournalCount();
PostDoc(InvDocKind.StockIn, new[] { Line(42, "MAT-42", 10m, 10m) }, partyId: 0, partyCode: "", partyName: "");
Check("stock entry adds qty", 110m, Stock(42));
PostDoc(InvDocKind.StockOut, new[] { Line(42, "MAT-42", 10m, 10m) }, partyId: 0, partyCode: "", partyName: "");
Check("stock exit removes qty", 100m, Stock(42));
Check("stock entry/exit create NO journal voucher", journalsBefore, JournalCount());

// ------------------------------------------------------------ purchase
var purchase = PostDoc(InvDocKind.PurchaseInvoice,
    new[] { Line(42, "MAT-42", 50m, 10m) }, partyId: 9, partyCode: "SUP-1", partyName: "Supplier One");
Check("purchase stock 100+50", 150m, Stock(42));
Check("purchase payable credit 500", -500m, GlNet("2201"));
Check("purchase inventory GL 1200+500", 1700m, GlNet("1203"));
Check("supplier ledger credit 500", 500m, PartyNet(9));

// ------------------------------------- sales + service line (never stock)
var sale = PostDoc(InvDocKind.SalesInvoice, new[]
{
    Line(42, "MAT-42", 30m, 25m),
    new InvLine { LineNo = 2, ItemId = 43, ItemCode = "SVC-43", Qty = 2m, UnitPrice = 50m, WarehouseId = 1 }
});
Check("sales stock 150-30 (service line moves nothing)", 120m, Stock(42));
Check("service item has no stock balance/movement", 0m,
    Scalar($"SELECT COUNT(*) FROM item_stock_movements WHERE company_id='{Co}' AND item_id=43"));
Check("receivable debit 750+100 service", 850m, GlNet("1201"));
Check("revenue credit 850", -850m, GlNet("301"));
Check("COGS debit 30x10", 300m, GlNet("401"));
Check("customer ledger debit 850", -850m, PartyNet(7));

// ------------------------------------------------------------ returns
PostDoc(InvDocKind.SalesReturn, new[] { Line(42, "MAT-42", 5m, 25m) },
    originalId: sale.DocId, originalKind: InvDocKind.SalesInvoice, originalNo: sale.DocNo);
Check("sales return stock 120+5", 125m, Stock(42));
Check("receivable after return 850-125", 725m, GlNet("1201"));
Check("sales returns debit 125", 125m, GlNet("302"));
Check("COGS after return 300-50", 250m, GlNet("401"));

PostDoc(InvDocKind.PurchaseReturn, new[] { Line(42, "MAT-42", 10m, 10m) },
    partyId: 9, partyCode: "SUP-1", partyName: "Supplier One",
    originalId: purchase.DocId, originalKind: InvDocKind.PurchaseInvoice, originalNo: purchase.DocNo);
Check("purchase return stock 125-10", 115m, Stock(42));
Check("payable after return credit 400", -400m, GlNet("2201"));

// ------------------------------------------- receipt / payment vouchers
await Voucher("RCV-1", "131", "1201", 400m,
    new VoucherPartyLinkRequest(Co, "C", 7, "CUST-1", "RCV", "RCV-1", 400m, "SAR"), "RCV");
Check("receipt cash debit 400", 400m, GlNet("131"));
Check("receivable after receipt 725-400", 325m, GlNet("1201"));
Check("customer ledger after receipt debit 325", -325m, PartyNet(7));

// Manual stock purchase with no receipt is payment-blocked until
// ANOTHER auditor releases it (owner rule): prove the block, the
// self-release refusal, then release and pay the same draft.
var payDebitId = await journalRepo.ResolveAccountIdAsync(companyId, "2201");
var payCreditId = await journalRepo.ResolveAccountIdAsync(companyId, "131");
var payId = await journal.CreateDraftAsync(companyId, new DateOnly(2026, 3, 10),
    "Matrix PAY-1", Actor,
    new[]
    {
        new JournalLineRequest(payDebitId, 250m, 0m),
        new JournalLineRequest(payCreditId, 0m, 250m)
    },
    documentNumber: "PAY-1",
    partyLink: new VoucherPartyLinkRequest(Co, "S", 9, "SUP-1", "PAY", "PAY-1", 250m, "SAR"));
Exception? payBlocked = null;
try { await journal.PostAsync(payId, Actor); }
catch (Exception ex) { payBlocked = ex; }
CheckTrue("no-receipt purchase payment blocked by three-way match",
    payBlocked is AppError, payBlocked?.Message ?? "posted without block");
Check("blocked payment moved no cash", 400m, GlNet("131"));
string ScalarText(string sql)
{
    using var c = new SqliteConnection(cs);
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = sql;
    return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
}
var evaluationId = Guid.Parse(ScalarText(
    $"SELECT evaluation_id FROM purchase_match_evaluations WHERE company_code='{Co}' AND invoice_doc_id={purchase.DocId} ORDER BY evaluation_version DESC LIMIT 1"));
var matchRepo = new PurchaseMatchPolicyRepository("SQLite", cs);
Exception? selfRelease = null;
try
{
    await matchRepo.RecordOverrideAsync(Co, purchase.DocId, evaluationId, Actor,
        "Self release attempt");
}
catch (Exception ex) { selfRelease = ex; }
CheckTrue("poster cannot release own blocked match", selfRelease is not null);
await matchRepo.RecordOverrideAsync(Co, purchase.DocId, evaluationId, "auditor-02",
    "Receipt verified by auditor");
await journal.PostAsync(payId, Actor);
Check("payment cash 400-250", 150m, GlNet("131"));
Check("payable after payment credit 150", -150m, GlNet("2201"));
Check("supplier ledger after payment credit 150", 150m, PartyNet(9));

// ------------------------------------------------ POS cash sale (offline)
var pos = PostDoc(InvDocKind.PosSale, new[] { Line(42, "MAT-42", 10m, 25m) }, paid: 250m);
Check("POS stock 115-10", 105m, Stock(42));
Check("POS cash 150+250 (cash, not receivable)", 400m, GlNet("131"));
Check("POS leaves receivable 325", 325m, GlNet("1201"));
Check("offline POS queues nothing without sync endpoint", 0m,
    Scalar("SELECT COUNT(*) FROM outbound_messages"));

// ------------------------------------------------------------ transfer
journalsBefore = JournalCount();
var transfer = new InvDoc
{
    Kind = InvDocKind.StockTransfer,
    DocNo = InvRepo.NextDocNo(InvDocKind.StockTransfer),
    DocDate = new DateTime(2026, 3, 10),
    WarehouseId = 1,
    TargetWarehouseId = 2,
    CurrencyCode = "SAR",
    Lines = new List<InvLine>
    {
        new() { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = 20m, UnitPrice = 10m, WarehouseId = 1 }
    }
};
InvRepo.SaveDraft(transfer);
InvRepo.Post(transfer.DocId, InvDocKind.StockTransfer, Actor);
Check("transfer warehouse 1: 105-20", 85m, Stock(42, 1));
Check("transfer warehouse 2: 0+20", 20m, Stock(42, 2));
Check("transfer total unchanged", 105m, Stock(42));
Check("transfer creates no journal", journalsBefore, JournalCount());

// --------------------------------------------------------- manufacturing
var mfgService = new MfgOrderService(new MfgOrderRepository("SQLite", cs));
var order = new MfgOrder
{
    DocDate = new DateOnly(2026, 3, 10),
    ItemCode = "FG-1",
    ItemName = "Finished",
    Qty = 10m,
    UnitCode = "PCS",
    WarehouseCode = "1",
    OverheadAmount = 0m,
    Lines = new List<MfgOrderLine>
    {
        new() { LineKind = MfgLineKinds.Raw, ItemCode = "RM-1", ItemName = "Raw", Qty = 10m, UnitCode = "KG", UnitCost = 2m, StandardUnitCost = 2m }
    }
};
await mfgService.SaveDraftAsync(Co, order, Actor);
await mfgService.PostAsync(Co, order.Id, Actor);
Check("manufacturing raw stock 100-10", 90m, Stock(1));
Check("manufacturing finished stock 0+10", 10m, Stock(2));

// ------------------------------------- reversal: compensating return doc
var small = PostDoc(InvDocKind.SalesInvoice, new[] { Line(42, "MAT-42", 1m, 25m) });
Check("pre-reversal stock 105-1", 104m, Stock(42));
var reversalId = InvRepo.ReversePostedInvoice(small.DocId, InvDocKind.SalesInvoice, "matrix reversal", Actor);
CheckTrue("reversal creates a compensating document", reversalId > 0 && reversalId != small.DocId);
Check("reversal restores stock", 105m, Stock(42));
Check("reversal restores receivable", 325m, GlNet("1201"));

// ---------------- homed header facts + invoice-type guards (mig 222)
// Print counter increments on every real print; UUID minted at
// first save and stable on reload.
Check("print counter first print", 1m, InvRepo.RegisterPrint(sale.DocId, InvDocKind.SalesInvoice));
Check("print counter second print", 2m, InvRepo.RegisterPrint(sale.DocId, InvDocKind.SalesInvoice));
var saleReloaded = InvRepo.Load(sale.DocId, InvDocKind.SalesInvoice);
CheckTrue("document UUID minted and persisted",
    saleReloaded is not null && Guid.TryParse(saleReloaded.DocUuid, out _),
    saleReloaded?.DocUuid ?? "null");
Check("print count persisted", 2m, saleReloaded?.PrintCount ?? -1);

// Insurance + named tax in the document total, draft only (no GL):
// 2x50 = 100, tax 5% = 5, insurance 7, extra 3, discount 10 -> 105.
var taxed = new InvDoc
{
    Kind = InvDocKind.SalesInvoice,
    DocNo = InvRepo.NextDocNo(InvDocKind.SalesInvoice),
    DocDate = new DateTime(2026, 3, 10),
    PartyId = 7, PartyCode = "CUST-1", PartyName = "Customer One",
    WarehouseId = 1, CurrencyCode = "SAR",
    PaymentMethod = InvPaymentMethod.Credit,
    InsuranceAmount = 7m, LinesExtraAmount = 3m, LinesDiscountAmount = 10m,
    Lines = new List<InvLine>
    {
        new() { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = 2m,
            UnitPrice = 50m, WarehouseId = 1, TaxCode = "VAT", TaxRate = 5m }
    }
};
Check("invoice value with insurance+tax+extra-discount", 105m, taxed.InvoiceValue);
var statement = taxed.TaxStatement();
CheckTrue("tax statement names the tax once", statement.Count == 1 && statement[0].Code == "VAT");
Check("tax statement base", 100m, statement.Count == 1 ? statement[0].TaxableBase : -1m);
Check("tax statement amount", 5m, statement.Count == 1 ? statement[0].Amount : -1m);
InvRepo.SaveDraft(taxed);
var taxedReloaded = InvRepo.Load(taxed.DocId, InvDocKind.SalesInvoice);
Check("insurance persisted on draft", 7m, taxedReloaded?.InsuranceAmount ?? -1m);
CheckTrue("draft UUID minted at first save",
    taxedReloaded is not null && Guid.TryParse(taxedReloaded.DocUuid, out _));
Check("unposted draft moves no receivable", 325m, GlNet("1201"));

// Behavioral invoice types: stock-only kinds carry no tax, and a
// commercial total must be > 0. Both refusals move nothing.
Exception? stockTaxRefused = null;
try
{
    PostDoc(InvDocKind.StockIn, new[]
    {
        new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = 1m,
            UnitPrice = 10m, WarehouseId = 1, TaxCode = "VAT", TaxRate = 5m }
    }, partyId: 0, partyCode: "", partyName: "");
}
catch (Exception ex) { stockTaxRefused = ex; }
CheckTrue("stock entry with tax refused", stockTaxRefused is not null,
    "posted without refusal");
Check("refused stock entry moved no stock", 105m, Stock(42));

Exception? zeroTotalRefused = null;
try { PostDoc(InvDocKind.SalesInvoice, new[] { Line(43, "SVC-43", 1m, 0m) }); }
catch (Exception ex) { zeroTotalRefused = ex; }
CheckTrue("zero-total commercial invoice refused", zeroTotalRefused is not null,
    "posted without refusal");
Check("refused zero invoice moved no receivable", 325m, GlNet("1201"));

// ------------------------------------------------- tie-outs before close
Check("trial balance: total debit - credit = 0", 0m, Scalar(
    $"SELECT COALESCE(SUM(l.debit)-SUM(l.credit),0) FROM journal_entry_lines l " +
    $"JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id " +
    $"WHERE e.company_id='{companyId:D}' AND e.status=1"));
var stockValue = Scalar(
    $"SELECT COALESCE(SUM(stock_value),0) FROM item_stock_balances WHERE company_id='{Co}'");
Console.WriteLine($"INFO - stock value {stockValue}, inventory GL net debit {GlNet("1203")}");
Check("inventory GL ties to stock value", stockValue, GlNet("1203"));

// ------------------------------------------------ company-switch isolation
Check("company B has no journal entries", 0m,
    Scalar($"SELECT COUNT(*) FROM journal_entries WHERE company_id='{companyBId:D}'"));
Check("company B has no party ledger", 0m,
    Scalar($"SELECT COUNT(*) FROM party_ledger WHERE company_id='{CoB}'"));
Check("company B has no stock", 0m,
    Scalar($"SELECT COUNT(*) FROM item_stock_balances WHERE company_id='{CoB}'"));
AppState.SetCompany(CoB, "Other Co", "Other Co");
CheckTrue("company switch changes live context", AppState.CurrentCompanyCode == CoB);
AppState.SetCompany(Co, "Matrix Co", "Matrix Co");

// -------------------------------------- branch sync outbox (idempotency)
CoOptSvc.Save(CoOptSvc.Load() with { PosSyncUrl = "https://main-branch.example:7443/sync/pos" }, Actor);
var posLoaded = InvRepo.Load(pos.DocId, InvDocKind.PosSale);
CheckTrue("posted POS document reloads for sync", posLoaded is not null);
PosSyncEngine.EnqueuePosted(posLoaded!, "POS_SALE");
PosSyncEngine.EnqueuePosted(posLoaded!, "POS_SALE");
Check("sync outbox dedupes by idempotency key", 1m,
    Scalar("SELECT COUNT(*) FROM outbound_messages"));

// ------------------------------------------------------- licensing trial
var trialDir = Path.Combine(root, "trial");
Directory.CreateDirectory(trialDir);
var trial = new TrialStore(
    new InstallationKeyStore(Path.Combine(trialDir, "installation-key.dat")),
    new FingerprintSvc(new RecordedComponentSource(new Dictionary<string, string>
    {
        [FpComponent.MachineGuid] = "aaaaaaaa-1111-4222-8333-444444444444",
        [FpComponent.BaseBoardSerial] = "BOARD-A-001",
        [FpComponent.BiosSerial] = "BIOS-A-001",
        [FpComponent.DriveVolumeSerial] = "VOL-A-001",
        [FpComponent.NicMac] = "00-11-22-33-44-55",
        [FpComponent.MachineName] = "WS-A"
    })),
    Path.Combine(trialDir, "trial.dat"), Path.Combine(trialDir, "trial.json"),
    () => new DateTime(2026, 12, 2, 6, 0, 0, DateTimeKind.Utc));
CheckTrue("trial not started until started",
    trial.Evaluate(createIfMissing: false).State == TrialState.NotStarted);
var started = trial.Evaluate(createIfMissing: true);
CheckTrue("demo starts active with 50 documents",
    started.State == TrialState.Active && started.DocumentsRemaining == 50,
    $"{started.State}/{started.DocumentsRemaining}");

// ------------------------------------------------ upgrade: re-run migrator
var journalsPreUpgrade = JournalCount();
var upgrade = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
CheckTrue("migration re-run (upgrade) succeeds", upgrade.Success, upgrade.Message);
Check("upgrade preserves posted journals", journalsPreUpgrade, JournalCount());
Check("upgrade preserves stock", 105m, Stock(42));

// ------------------------------------------------------------ year close
// P&L: revenue credit 850+250 POS (+25-25 reversal pair, the
// compensating return debits revenue itself), returns debit 125,
// COGS debit 250+100 POS. Profit = 1100 - 125 - 350 = 625.
Check("pre-close revenue credit 1100", -1100m, GlNet("301"));
Check("pre-close sales returns debit 125", 125m, GlNet("302"));
Check("pre-close COGS debit 350", 350m, GlNet("401"));
var ops = new OperationsService(new OperationsRepository("SQLite", cs));
var yearId = (long)Scalar(
    $"SELECT fiscal_year_id FROM fiscal_years WHERE company_id='{companyId:D}' AND fiscal_year=2026");
var refused = false;
try { await ops.CloseFiscalYearAsync(Co, yearId, Actor); }
catch (InvalidOperationException) { refused = true; }
CheckTrue("year close refused while periods open / P&L uncleared", refused);

var revId = await journalRepo.ResolveAccountIdAsync(companyId, "301");
var retId = await journalRepo.ResolveAccountIdAsync(companyId, "302");
var cogsId = await journalRepo.ResolveAccountIdAsync(companyId, "401");
var retainedId = await journalRepo.ResolveAccountIdAsync(companyId, "2104");
var closingId = await journal.CreateDraftAsync(companyId, new DateOnly(2026, 12, 31),
    "Matrix year close", Actor,
    new[]
    {
        new JournalLineRequest(revId, 1100m, 0m),
        new JournalLineRequest(retId, 0m, 125m),
        new JournalLineRequest(cogsId, 0m, 350m),
        new JournalLineRequest(retainedId, 0m, 625m)
    },
    documentNumber: "JV-CLOSE");
await journal.PostAsync(closingId, Actor);
Check("P&L cleared: revenue", 0m, GlNet("301"));
Check("P&L cleared: COGS", 0m, GlNet("401"));
Check("retained earnings credit 1200 opening + 625 profit", -1825m, GlNet("2104"));
Exec($"UPDATE fiscal_periods SET status='CLOSED' WHERE company_id='{companyId:D}'");
await ops.CloseFiscalYearAsync(Co, yearId, Actor);
Check("fiscal year closed", 1m,
    Scalar($"SELECT is_closed FROM fiscal_years WHERE fiscal_year_id={yearId}"));
Check("trial balance still balanced after close", 0m, Scalar(
    $"SELECT COALESCE(SUM(l.debit)-SUM(l.credit),0) FROM journal_entry_lines l " +
    $"JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id " +
    $"WHERE e.company_id='{companyId:D}' AND e.status=1"));

Console.WriteLine($"CYCLE MATRIX: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
