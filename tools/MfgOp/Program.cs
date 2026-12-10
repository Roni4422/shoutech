// Manufacturing operations harness (migration 147, SQLite, headless).
// Drives the REAL staged chain: work centers -> BOM with routing ->
// order Confirm generates job cards -> sequence refusal (MFG-1008) ->
// start/record time (GL Dr WIP / Cr Applied Overhead) -> complete ->
// Issue -> Finish values finished goods including operation cost ->
// Close with zero WIP. Plus refusal paths MFG-1007/1009/1010, the
// work-center delete guard, and staged cancel reversing MFG-OPER GL
// and cancelling open cards.
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

const string Actor = "mfgops-harness";
const string CompanyCode = "OPS";

var root = Path.Combine(Path.GetTempPath(), "mfgops-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "mfgops.db");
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

async Task<Exception?> Capture(Func<Task> action)
{
    try { await action(); return null; }
    catch (Exception ex) { return ex; }
}

string? CodeOf(Exception? ex) => (ex as AppError)?.Code;

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("schema migrates (through 147)", migration.Success, migration.Message);
Check("mfg operations tables exist",
    Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('mfg_work_centers','mfg_bom_operations','mfg_job_cards','mfg_job_time')") == 4);
Check("job-card permissions seeded",
    Scalar("SELECT COUNT(*) FROM permissions WHERE permission_code IN ('MFG.WORKCENTER.VIEW','MFG.WORKCENTER.MANAGE','MFG.JOBCARD.VIEW','MFG.JOBCARD.EXECUTE')") == 4);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(CompanyCode, "Ops Co", "Ops Co");

Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ('{companyId:D}', '{CompanyCode}', 'Ops Co', 'Ops Co');");
foreach (var (acct, name, type) in new[]
{
    ("1203", "Inventory", "ASSET"), ("1211", "Work In Progress", "ASSET"),
    ("1212", "Finished Goods", "ASSET"), ("401", "COGS", "EXPENSE"),
    ("406", "Manufacturing Variance", "EXPENSE"), ("409", "Applied Manufacturing Overhead", "EXPENSE")
})
    Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{acct}', '{name}', '{type}', 1, 1, 0);");
await new AccountingStructureRepository("SQLite", cs).CreateFiscalYearAsync(companyId, 2026, Actor);
Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (1, '{CompanyCode}', 'WH-01', 'Main', 'Main', 1, 0);");
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (1, '{CompanyCode}', 'RM-1', 'Raw One', 1, 0, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (2, '{CompanyCode}', 'FG-1', 'Finished One', 1, 0, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO material_stock_movements (company_id, warehouse_id, material_id, movement_date, movement_type, document_no, qty_in, qty_out, unit_cost, cost_amount, is_deleted) VALUES ('{CompanyCode}', 1, 1, '2026-11-01', 'OPENING', 'OPEN-1', 100, 0, 2, 200, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{CompanyCode}', 1, 1, 100, 0, 2, 2, 200, 0);");

var ops = new MfgOpsService(new MfgOpsRepository("SQLite", cs));
var boms = new BomService(new BomRepository("SQLite", cs));
var orders = new MfgOrderService(new MfgOrderRepository("SQLite", cs));

// ------------------------------------------------------------ work centers
var cut = new WorkCenter { Code = "WC-CUT", Name = "Cutting", HourlyRate = 60m };
var asm = new WorkCenter { Code = "WC-ASM", Name = "Assembly", HourlyRate = 30m };
await ops.SaveWorkCenterAsync(CompanyCode, cut, Actor);
await ops.SaveWorkCenterAsync(CompanyCode, asm, Actor);
Check("work centers saved", (await ops.GetWorkCentersAsync(CompanyCode)).Count == 2);
var dupEx = await Capture(() => ops.SaveWorkCenterAsync(CompanyCode,
    new WorkCenter { Code = "WC-CUT", Name = "Duplicate", HourlyRate = 1m }, Actor));
Check("duplicate work-center code refused", dupEx is InvalidOperationException, dupEx?.Message ?? "no exception");

// -------------------------------------------------------------------- BOM
var bom = new Bom
{
    MaterialCode = "FG-1",
    MaterialName = "Finished One",
    Version = 1,
    IsActive = true,
    IsDefault = true,
    OutputQty = 10m,
    OutputUnit = "PCS",
    Lines = new List<BomLine>
    {
        new() { ComponentCode = "RM-1", ComponentName = "Raw One", Qty = 25m, UnitCode = "PCS" }
    },
    Operations = new List<BomOperation>
    {
        new() { StepNo = 1, WorkCenterCode = "WC-CUT", OperationName = "Cut", SetupMinutes = 30m, RunMinutesPerUnit = 6m },
        new() { StepNo = 2, WorkCenterCode = "WC-ASM", OperationName = "Assemble", SetupMinutes = 0m, RunMinutesPerUnit = 12m }
    }
};
await boms.SaveAsync(CompanyCode, bom, Actor);
var loadedBom = await boms.GetByIdAsync(CompanyCode, bom.Id);
Check("BOM routing persisted", loadedBom is { Operations.Count: 2 }
    && loadedBom.Operations[0].WorkCenterCode == "WC-CUT" && loadedBom.Operations[1].StepNo == 2);
// Standard: lines 25*2=50 + ops (90/60*60=90) + (120/60*30=60) = 200 per 10.
Check("BOM standard cost includes operations (20/unit)",
    loadedBom!.StandardUnitCost == 20m, $"got {loadedBom.StandardUnitCost}");

var badBom = new Bom
{
    MaterialCode = "FG-1", Version = 2, OutputQty = 1m,
    Lines = new List<BomLine> { new() { ComponentCode = "RM-1", Qty = 1m } },
    Operations = new List<BomOperation> { new() { StepNo = 1, WorkCenterCode = "WC-NONE", OperationName = "Ghost" } }
};
var badBomEx = await Capture(() => boms.SaveAsync(CompanyCode, badBom, Actor));
Check("unknown work center refused MFG-1007", CodeOf(badBomEx) == ErrorCodes.WorkCenterNotFound, badBomEx?.Message ?? "no exception");

var deleteEx = await Capture(() => ops.DeleteWorkCenterAsync(CompanyCode, cut.Id, Actor));
Check("work-center delete refused while routing uses it", deleteEx is InvalidOperationException, deleteEx?.Message ?? "no exception");

// ------------------------------------------------------------------ order
MfgOrder NewOrder() => new()
{
    DocDate = new DateOnly(2026, 11, 15),
    ItemCode = "FG-1",
    ItemName = "Finished One",
    Qty = 10m,
    UnitCode = "PCS",
    WarehouseCode = "WH-01",
    OverheadAmount = 10m,
    StandardUnitCost = 20m,
    BomId = bom.Id,
    BomVersion = 1,
    Lines = new List<MfgOrderLine>
    {
        new() { LineKind = MfgLineKinds.Raw, ItemCode = "RM-1", ItemName = "Raw One", Qty = 25m, UnitCode = "PCS", UnitCost = 2m, StandardUnitCost = 2m }
    }
};

var order = NewOrder();
await orders.SaveDraftAsync(CompanyCode, order, Actor);
await orders.ConfirmAsync(CompanyCode, order.Id, Actor);
var cards = await ops.GetJobCardsAsync(CompanyCode, order.Id);
Check("Confirm generated 2 job cards", cards.Count == 2, $"got {cards.Count}");
Check("planned minutes = setup + run x qty (90 / 120)",
    cards.Count == 2 && cards[0].PlannedMinutes == 90m && cards[1].PlannedMinutes == 120m,
    cards.Count == 2 ? $"{cards[0].PlannedMinutes}/{cards[1].PlannedMinutes}" : "n/a");

var seqEx = await Capture(() => ops.StartJobCardAsync(CompanyCode, cards[1].Id, Actor));
Check("step 2 start refused MFG-1008", CodeOf(seqEx) == ErrorCodes.JobCardSequenceViolation, seqEx?.Message ?? "no exception");
var pendingTimeEx = await Capture(() => ops.RecordTimeAsync(CompanyCode, cards[0].Id, 10m, "Ali", null, Actor));
Check("time on Pending card refused MFG-1010", CodeOf(pendingTimeEx) == ErrorCodes.JobCardStateInvalid, pendingTimeEx?.Message ?? "no exception");

await ops.StartJobCardAsync(CompanyCode, cards[0].Id, Actor);
var time1 = await ops.RecordTimeAsync(CompanyCode, cards[0].Id, 90m, "Ali", null, Actor);
Check("90 min at 60/hr prices 90 into WIP", time1.CostAmount == 90m && time1.JournalDocNo is not null, $"cost={time1.CostAmount}");
Check("MFG-OPER GL posted balanced",
    Scalar("SELECT COALESCE(SUM(l.debit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.source_doc_type='MFG-OPER'") == 90m
    && Scalar("SELECT COALESCE(SUM(l.credit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id WHERE e.source_doc_type='MFG-OPER'") == 90m);

var qtyEx = await Capture(() => ops.CompleteJobCardAsync(CompanyCode, cards[0].Id, 11m, 0m, Actor));
Check("complete beyond planned refused MFG-1009", CodeOf(qtyEx) == ErrorCodes.JobCardQtyExceedsPlanned, qtyEx?.Message ?? "no exception");
var partialEx = await Capture(() => ops.CompleteJobCardAsync(CompanyCode, cards[0].Id, 9m, 0m, Actor));
Check("unexplained job-card remainder refused", partialEx is not null, partialEx?.Message ?? "no exception");
await ops.CompleteJobCardAsync(CompanyCode, cards[0].Id, 9m, 1m, Actor);
await ops.StartJobCardAsync(CompanyCode, cards[1].Id, Actor);
var time2 = await ops.RecordTimeAsync(CompanyCode, cards[1].Id, 60m, "Mona", null, Actor);
Check("60 min at 30/hr prices 30", time2.CostAmount == 30m, $"cost={time2.CostAmount}");
var resurrectEx = await Capture(() => ops.CompleteJobCardAsync(CompanyCode, cards[1].Id, 10m, 0m, Actor));
Check("earlier scrap cannot reappear in later step", resurrectEx is not null, resurrectEx?.Message ?? "no exception");
await ops.CompleteJobCardAsync(CompanyCode, cards[1].Id, 8m, 1m, Actor);

var afterOps = await orders.GetByDocNoAsync(CompanyCode, order.DocNo);
Check("order WIP carries operation cost 120 before issue",
    afterOps!.WipBalance == 120m && afterOps.AccumulatedCost == 120m, $"wip={afterOps.WipBalance} acc={afterOps.AccumulatedCost}");

var loadedOrder = await orders.GetByDocNoAsync(CompanyCode, order.DocNo);
await orders.IssueAsync(CompanyCode, order.Id,
    new[] { new MfgIssueLine(loadedOrder!.Lines[0].Id, 25m) }, Actor);
var scrapFinishEx = await Capture(() => orders.FinishAsync(CompanyCode, order.Id, 10m, Array.Empty<MfgReceiptLine>(), Actor));
Check("Finish beyond good qty (planned - job scrap) refused",
    scrapFinishEx is not null, scrapFinishEx?.Message ?? "no exception");
var finish = await orders.FinishAsync(CompanyCode, order.Id, 8m, Array.Empty<MfgReceiptLine>(), Actor);
// Pool: materials 50 + operations 120 + overhead 10 = 180 absorbed by
// the 8 good units (1 scrapped at each step) -> 22.5/unit, WIP zero.
Check("Finish values FG incl. operation cost (180)",
    finish.Amount == 180m && finish.WipBalance == 0m, $"amount={finish.Amount} wip={finish.WipBalance}");
Check("FG stock received at 22.5/unit (normal scrap absorbed)",
    Scalar("SELECT COALESCE(unit_cost,0) FROM material_stock_movements WHERE movement_type='MFG_PRODUCE' AND material_id=2") == 22.5m);
var close = await orders.CloseAsync(CompanyCode, order.Id, Actor);
Check("Close settles zero variance", close.Status == MfgOrderStatuses.Closed && close.WipBalance == 0m,
    $"status={close.Status} wip={close.WipBalance}");
var finalCards = await ops.GetJobCardsAsync(CompanyCode, order.Id);
Check("cards completed with actuals",
    finalCards.All(c => c.Status == JobCardStatuses.Completed)
    && finalCards[0].ActualMinutes == 90m && finalCards[1].ScrapQty == 1m
    && finalCards.Sum(c => c.OperationCost) == 120m);

// ------------------------------------------------- cancel reverses MFG-OPER
var order2 = NewOrder();
await orders.SaveDraftAsync(CompanyCode, order2, Actor);
await orders.ConfirmAsync(CompanyCode, order2.Id, Actor);
var cards2 = await ops.GetJobCardsAsync(CompanyCode, order2.Id);
await ops.StartJobCardAsync(CompanyCode, cards2[0].Id, Actor);
await ops.RecordTimeAsync(CompanyCode, cards2[0].Id, 30m, "Ali", null, Actor);
await orders.CancelAsync(CompanyCode, order2.Id, Actor);
var cancelledCards = await ops.GetJobCardsAsync(CompanyCode, order2.Id);
Check("cancel cancels open job cards",
    cancelledCards.All(c => c.Status == JobCardStatuses.Cancelled));
Check("cancel reverses MFG-OPER GL",
    Scalar($"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type='MFG-OPER' AND source_doc_id LIKE '{order2.Id:D}#%' AND reversal_of_entry_id IS NULL AND status=1") == 0
    && Scalar($"SELECT COUNT(*) FROM journal_entries WHERE reversal_of_entry_id IN (SELECT journal_entry_id FROM journal_entries WHERE source_doc_type='MFG-OPER' AND source_doc_id LIKE '{order2.Id:D}#%')") == 1);
Check("cancelled order WIP zeroed",
    Scalar($"SELECT COALESCE(wip_balance,0) FROM mfg_orders WHERE id='{order2.Id:D}'") == 0m);


// ------------------------------------------------- stage 6 material return
Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (3, '{CompanyCode}', 'SVC-1', 'Service One', 0, 1, 'WeightedAvg', 0, 0);");
var order3 = NewOrder();
order3.BomId = null;
order3.BomVersion = null;
order3.Lines.Add(new MfgOrderLine { LineKind = MfgLineKinds.Raw, ItemCode = "SVC-1", ItemName = "Service One", Qty = 4m, UnitCode = "PCS", UnitCost = 5m, StandardUnitCost = 5m });
await orders.SaveDraftAsync(CompanyCode, order3, Actor);
await orders.ConfirmAsync(CompanyCode, order3.Id, Actor);
var loaded3 = await orders.GetByDocNoAsync(CompanyCode, order3.DocNo);
var rmLine3 = loaded3!.Lines.Single(l => l.ItemCode == "RM-1");
var svcLine3 = loaded3.Lines.Single(l => l.ItemCode == "SVC-1");
var issue3 = await orders.IssueAsync(CompanyCode, order3.Id,
    new[] { new MfgIssueLine(rmLine3.Id, 20m), new MfgIssueLine(svcLine3.Id, 4m) }, Actor);
Check("issue stock+service into WIP (40+20=60)", issue3.Amount == 60m && issue3.WipBalance == 60m,
    $"amount={issue3.Amount} wip={issue3.WipBalance}");
Check("service line moved no stock",
    Scalar("SELECT COUNT(*) FROM material_stock_movements WHERE material_id=3") == 0);
var excessEx = await Capture(() => orders.ReturnAsync(CompanyCode, order3.Id,
    new[] { new MfgReturnLine(rmLine3.Id, 21m) }, Actor));
Check("return beyond issued refused MFG-1011", CodeOf(excessEx) == ErrorCodes.MfgReturnExceedsIssued,
    excessEx?.Message ?? "no exception");
var stockBeforeReturn = Scalar("SELECT COALESCE(available_qty,0) FROM material_stock_balances WHERE material_id=1 AND warehouse_id=1");
var returned = await orders.ReturnAsync(CompanyCode, order3.Id,
    new[] { new MfgReturnLine(rmLine3.Id, 2m), new MfgReturnLine(rmLine3.Id, 3m), new MfgReturnLine(svcLine3.Id, 1m) }, Actor);
Check("return stock+service out of WIP (10+5=15, split rows aggregated)",
    returned.Amount == 15m && returned.WipBalance == 45m && returned.JournalDocNo is not null,
    $"amount={returned.Amount} wip={returned.WipBalance}");
Check("returned stock back on hand at original rate",
    Scalar("SELECT COALESCE(available_qty,0) FROM material_stock_balances WHERE material_id=1 AND warehouse_id=1") == stockBeforeReturn + 5m
    && Scalar("SELECT COALESCE(SUM(cost_amount),0) FROM material_stock_movements WHERE movement_type='MFG_RETURN' AND material_id=1") == 10m);
Check("MFG-RETURN GL Dr Inventory 10 + Dr Applied Overhead 5 / Cr WIP 15",
    Scalar("SELECT COALESCE(SUM(l.debit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id JOIN chart_of_accounts a ON a.account_id=l.account_id WHERE e.source_doc_type='MFG-RETURN' AND a.account_code='1203'") == 10m
    && Scalar("SELECT COALESCE(SUM(l.debit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id JOIN chart_of_accounts a ON a.account_id=l.account_id WHERE e.source_doc_type='MFG-RETURN' AND a.account_code='409'") == 5m
    && Scalar("SELECT COALESCE(SUM(l.credit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id=l.journal_entry_id JOIN chart_of_accounts a ON a.account_id=l.account_id WHERE e.source_doc_type='MFG-RETURN' AND a.account_code='1211'") == 15m);
var afterReturn = await orders.GetByDocNoAsync(CompanyCode, order3.DocNo);
Check("consumed quantities net of return (RM 15 / SVC 3)",
    afterReturn!.Lines.Single(l => l.ItemCode == "RM-1").ConsumedQty == 15m
    && afterReturn.Lines.Single(l => l.ItemCode == "SVC-1").ConsumedQty == 3m
    && afterReturn.AccumulatedCost == 45m);
Check("Return production event recorded",
    Scalar($"SELECT COUNT(*) FROM mfg_production_events WHERE order_id='{order3.Id:D}' AND event_type='Return' AND amount=15") == 1);
var finish3 = await orders.FinishAsync(CompanyCode, order3.Id, 10m, Array.Empty<MfgReceiptLine>(), Actor);
Check("Finish after return values FG at net pool (45+overhead 10=55)",
    finish3.Amount == 55m && finish3.WipBalance == 0m, $"amount={finish3.Amount} wip={finish3.WipBalance}");
var close3 = await orders.CloseAsync(CompanyCode, order3.Id, Actor);
Check("Close after return settles zero variance", close3.Status == MfgOrderStatuses.Closed && close3.Amount == 0m);

// --------------------------------------- cancel after return nets correctly
var order4 = NewOrder();
order4.BomId = null;
order4.BomVersion = null;
await orders.SaveDraftAsync(CompanyCode, order4, Actor);
await orders.ConfirmAsync(CompanyCode, order4.Id, Actor);
var loaded4 = await orders.GetByDocNoAsync(CompanyCode, order4.DocNo);
var stockBefore4 = Scalar("SELECT COALESCE(available_qty,0) FROM material_stock_balances WHERE material_id=1 AND warehouse_id=1");
await orders.IssueAsync(CompanyCode, order4.Id, new[] { new MfgIssueLine(loaded4!.Lines[0].Id, 10m) }, Actor);
await orders.ReturnAsync(CompanyCode, order4.Id, new[] { new MfgReturnLine(loaded4.Lines[0].Id, 4m) }, Actor);
await orders.CancelAsync(CompanyCode, order4.Id, Actor);
Check("cancel after return restores stock exactly (no double re-entry)",
    Scalar("SELECT COALESCE(available_qty,0) FROM material_stock_balances WHERE material_id=1 AND warehouse_id=1") == stockBefore4);
Check("cancel reverses MFG-RETURN GL too",
    Scalar($"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type IN ('MFG-ISSUE','MFG-RETURN') AND source_doc_id LIKE '{order4.Id:D}#%' AND reversal_of_entry_id IS NULL AND status=1") == 0);

Console.WriteLine($"MFGOPS HARNESS: {pass} PASS / {fail} FAIL");
return fail == 0 ? 0 : 1;
