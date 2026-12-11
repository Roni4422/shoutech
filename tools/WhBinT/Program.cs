// WhBinHarness — warehouse bins, putaway, goods in transit (166).
//   A: schema objects + permissions + bin_mandatory column.
//   B: bin create/duplicate, putaway specificity material>category>
//      group, priority, capacity skip, default fallback.
//   C: putaway/pick/move balances + guards (insufficient, capacity,
//      service material, foreign bin).
//   D: in-transit ship/partial receive/full receive/cancel + guards.
//   E: bin-mandatory warehouse refuses bin-less movement.
//   F: FEFO lots + bin reservation (171): earliest-expiry directed
//      pick, reserved qty not pickable by others (INV-6029), owner
//      fulfilment consumes the hold, cancel release frees it.
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;

const string Actor = "whbin-harness";
const string Company = "WBH";
var root = Path.Combine(Path.GetTempPath(), "whbin-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "wbh.db");
var cs = $"Data Source={dbPath};";
var pass = 0; var fail = 0;
void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}
void Exec(string sql)
{
    using var c = new SqliteConnection(cs); c.Open();
    using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery();
}
decimal Scalar(string sql)
{
    using var c = new SqliteConnection(cs); c.Open();
    using var cmd = c.CreateCommand(); cmd.CommandText = sql;
    var v = cmd.ExecuteScalar();
    return v is null or DBNull ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}
async Task<string> CatchCode(Func<DbConnection, DbTransaction, Task> action)
{
    using var c = new SqliteConnection(cs); c.Open();
    using var tx = c.BeginTransaction();
    try { await action(c, tx); tx.Commit(); return string.Empty; }
    catch (AppError ex) { tx.Rollback(); return ex.Code; }
    catch (Exception ex) { tx.Rollback(); return "OTHER:" + ex.GetType().Name + ":" + ex.Message; }
}
async Task<T> Tx<T>(Func<DbConnection, DbTransaction, Task<T>> work)
{
    using var c = new SqliteConnection(cs); c.Open();
    using var tx = c.BeginTransaction();
    var result = await work(c, tx);
    tx.Commit();
    return result;
}
Task TxRun(Func<DbConnection, DbTransaction, Task> work)
    => Tx(async (c, tx) => { await work(c, tx); return 0; });

var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A0 schema migrates through 171", migration.Success, migration.Message);
Check("A1 bin tables + bin_mandatory exist",
    Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('warehouse_bins','bin_stock_balances','bin_stock_movements','putaway_rules','stock_in_transit','bin_stock_lots','bin_reservations')") == 7
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('warehouses') WHERE name='bin_mandatory'") == 1);
Check("A2 bin permissions seeded",
    Scalar("SELECT COUNT(*) FROM permissions WHERE permission_code IN ('INV.BIN.VIEW','INV.BIN.MANAGE')") == 2);
var again = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A3 migrator rerun is a no-op success", again.Success, again.Message);

Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ('{Guid.NewGuid():D}', '{Company}', 'WBH Co', 'WBH Co', 'SAR');");
Exec($"INSERT INTO warehouses (company_id, warehouse_code, warehouse_name_ar, is_active, is_deleted) VALUES ('{Company}', 1, 'Main', 1, 0), ('{Company}', 2, 'Branch', 1, 0);");
var wh1 = (long)Scalar($"SELECT warehouse_id FROM warehouses WHERE company_id='{Company}' AND warehouse_code=1");
var wh2 = (long)Scalar($"SELECT warehouse_id FROM warehouses WHERE company_id='{Company}' AND warehouse_code=2");
Exec($"INSERT INTO materials (company_id, code, name, category, group_code, is_stocked, is_service) VALUES ('{Company}', 'M1', 'Mat1', 'CAT1', 'GRP1', 1, 0), ('{Company}', 'S1', 'Svc1', 'CAT1', 'GRP1', 0, 1);");
var mat = (long)Scalar($"SELECT material_id FROM materials WHERE company_id='{Company}' AND code='M1'");
var svc = (long)Scalar($"SELECT material_id FROM materials WHERE company_id='{Company}' AND code='S1'");

// B: bins + putaway
var binA = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", Company, wh1, "A-01", "Z1", "A", "R1", "S1", 100m, false, Actor));
var binB = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", Company, wh1, "B-01", "Z1", "B", "R1", "S1", 10m, true, Actor));
var binC = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", Company, wh2, "C-01", capacityQty: 0m, actor: Actor));
Check("B1 bins created", binA > 0 && binB > 0 && binC > 0);
Check("B2 duplicate bin code refused INV-6023",
    await CatchCode((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", Company, wh1, "A-01", actor: Actor)) == "INV-6023");
await TxRun(async (c, tx) =>
{
    await WarehouseBins.CreatePutawayRuleAsync(c, tx, "SQLite", Company, wh1, binB, groupCode: "GRP1", priority: 1, actor: Actor);
    await WarehouseBins.CreatePutawayRuleAsync(c, tx, "SQLite", Company, wh1, binB, category: "CAT1", priority: 1, actor: Actor);
    await WarehouseBins.CreatePutawayRuleAsync(c, tx, "SQLite", Company, wh1, binA, materialId: mat, priority: 50, actor: Actor);
});
var suggest = await Tx((c, tx) => WarehouseBins.SuggestBinAsync(c, tx, "SQLite", Company, wh1, mat, 5m));
Check("B3 material rule beats category/group", suggest is { BinId: var sb, MatchedBy: "Material" } && sb == binA, suggest?.ToString() ?? "null");
var suggestBig = await Tx((c, tx) => WarehouseBins.SuggestBinAsync(c, tx, "SQLite", Company, wh1, mat, 500m));
Check("B4 capacity-full rules skipped to default bin", suggestBig is { MatchedBy: "Default" } && suggestBig.BinId == binB, suggestBig?.ToString() ?? "null");
Check("B5 empty rule refused INV-6026",
    await CatchCode((c, tx) => WarehouseBins.CreatePutawayRuleAsync(c, tx, "SQLite", Company, wh1, binA, actor: Actor)) == "INV-6026");

// C: bin ledger
await TxRun((c, tx) => WarehouseBins.PutAwayAsync(c, tx, "SQLite", Company, wh1, binA, mat, 40m, "RCV-1", Actor));
Check("C1 putaway balance 40",
    await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", Company, binA, mat)) == 40m);
await TxRun((c, tx) => WarehouseBins.MoveBinAsync(c, tx, "SQLite", Company, wh1, binA, binB, mat, 10m, "MOV-1", Actor));
Check("C2 bin move balances 30/10",
    await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", Company, binA, mat)) == 30m
    && await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", Company, binB, mat)) == 10m);
Check("C3 pick beyond balance refused INV-6024",
    await CatchCode((c, tx) => WarehouseBins.PickAsync(c, tx, "SQLite", Company, wh1, binA, mat, 31m, "SAL-1", Actor)) == "INV-6024");
Check("C4 capacity exceeded refused INV-6025",
    await CatchCode((c, tx) => WarehouseBins.PutAwayAsync(c, tx, "SQLite", Company, wh1, binB, mat, 1m, "RCV-2", Actor)) == "INV-6025");
Check("C5 service material refused INV-6020",
    await CatchCode((c, tx) => WarehouseBins.PutAwayAsync(c, tx, "SQLite", Company, wh1, binA, svc, 1m, "RCV-3", Actor)) == "INV-6020");
Check("C6 foreign-warehouse bin refused INV-6023",
    await CatchCode((c, tx) => WarehouseBins.PutAwayAsync(c, tx, "SQLite", Company, wh1, binC, mat, 1m, "RCV-4", Actor)) == "INV-6023");
Check("C7 movement ledger rows written",
    Scalar($"SELECT COUNT(*) FROM bin_stock_movements WHERE company_id='{Company}'") == 3);

// D: in transit
var transit = await Tx((c, tx) => WarehouseBins.ShipInTransitAsync(c, tx, "SQLite", Company, "TRN-1", wh1, wh2, mat, 12m, 5m, binA, binC, Actor));
Check("D1 shipped, source bin 18",
    transit.Length > 0
    && await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", Company, binA, mat)) == 18m);
var partial = await Tx((c, tx) => WarehouseBins.ReceiveInTransitAsync(c, tx, "SQLite", Company, transit, 5m, Actor));
Check("D2 partial receive state + dest bin 5", partial.Status == "PartiallyReceived"
    && await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", Company, binC, mat)) == 5m);
Check("D3 over-receive refused INV-6027",
    await CatchCode((c, tx) => WarehouseBins.ReceiveInTransitAsync(c, tx, "SQLite", Company, transit, 8m, Actor)) == "INV-6027");
var full = await Tx((c, tx) => WarehouseBins.ReceiveInTransitAsync(c, tx, "SQLite", Company, transit, 7m, Actor));
Check("D4 full receive closes transit", full.Status == "Received" && full.ReceivedQty == 12m);
Check("D5 receive after close refused INV-6027",
    await CatchCode((c, tx) => WarehouseBins.ReceiveInTransitAsync(c, tx, "SQLite", Company, transit, 1m, Actor)) == "INV-6027");
var transit2 = await Tx((c, tx) => WarehouseBins.ShipInTransitAsync(c, tx, "SQLite", Company, "TRN-2", wh1, wh2, mat, 3m, 5m, binA, binC, Actor));
await TxRun((c, tx) => WarehouseBins.CancelInTransitAsync(c, tx, "SQLite", Company, transit2, Actor));
Check("D6 cancel returns qty to source bin",
    await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", Company, binA, mat)) == 18m
    && Scalar($"SELECT COUNT(*) FROM stock_in_transit WHERE transit_id='{transit2}' AND status='Cancelled'") == 1);
Check("D7 same-warehouse ship refused INV-6027",
    await CatchCode((c, tx) => WarehouseBins.ShipInTransitAsync(c, tx, "SQLite", Company, "TRN-3", wh1, wh1, mat, 1m, 0m, null, null, Actor)) == "INV-6027");

// E: bin mandatory
Exec($"UPDATE warehouses SET bin_mandatory=1 WHERE warehouse_id={wh1}");
Check("E1 bin-less movement in mandatory warehouse refused INV-6028",
    await CatchCode((c, tx) => WarehouseBins.RequireBinIfMandatoryAsync(c, tx, "SQLite", Company, wh1, null)) == "INV-6028");
Check("E2 named bin passes mandatory gate",
    await CatchCode((c, tx) => WarehouseBins.RequireBinIfMandatoryAsync(c, tx, "SQLite", Company, wh1, binA)) == string.Empty);
Check("E3 non-mandatory warehouse passes bin-less",
    await CatchCode((c, tx) => WarehouseBins.RequireBinIfMandatoryAsync(c, tx, "SQLite", Company, wh2, null)) == string.Empty);

// F: FEFO lots + bin-level reservation (171). State: binA 18 and
// binB 10 untracked; add dated lots to binA.
await TxRun(async (c, tx) =>
{
    await WarehouseBins.PutAwayAsync(c, tx, "SQLite", Company, wh1, binA, mat, 6m, "RCV-F1", Actor, "EARLY", "2026-03-01");
    await WarehouseBins.PutAwayAsync(c, tx, "SQLite", Company, wh1, binA, mat, 6m, "RCV-F2", Actor, "LATE", "2027-06-01");
});
Check("F1 lot rows written for dated receipts",
    Scalar($"SELECT COUNT(*) FROM bin_stock_lots WHERE company_id='{Company}' AND batch_no IN ('EARLY','LATE') AND qty=6") == 2);
var held = await Tx((c, tx) => WarehouseBins.SyncBinReservationAsync(
    c, tx, "SQLite", Company, wh1, mat, 20m, "SO", "99", 1, "SO-99", Actor));
Check("F2 bin hold 20 allocated FEFO (EARLY+LATE+untracked)", held == 20m
    && Scalar($"SELECT COALESCE(SUM(qty),0) FROM bin_reservations WHERE company_id='{Company}' AND owner_kind='SO' AND owner_id='99' AND status IN ('Active','PartiallyConsumed')") == 20m
    && Scalar($"SELECT qty FROM bin_reservations WHERE company_id='{Company}' AND owner_id='99' AND batch_no='EARLY'") == 6m);
Check("F3 pick beyond free qty refused INV-6029",
    await CatchCode((c, tx) => WarehouseBins.DirectedPickAsync(c, tx, "SQLite", Company, wh1, mat, 21m, "SAL-F", Actor)) == "INV-6029");
var ownPick = await Tx((c, tx) => WarehouseBins.DirectedPickAsync(
    c, tx, "SQLite", Company, wh1, mat, 6m, "DLV-99", Actor, "SO", "99", 1));
Check("F4 owner fulfilment picks EARLY lot and consumes hold",
    ownPick.Allocations.Count == 1 && ownPick.Allocations[0].BatchNo == "EARLY"
    && Scalar($"SELECT COALESCE(SUM(qty),0) FROM bin_reservations WHERE company_id='{Company}' AND owner_id='99' AND status IN ('Active','PartiallyConsumed')") == 14m);
var released = await Tx((c, tx) => WarehouseBins.ReleaseBinReservationsAsync(
    c, tx, "SQLite", Company, "SO", "99", null, "Order cancelled.", Actor));
Check("F5 cancel releases remaining hold 14", released == 14m
    && Scalar($"SELECT COUNT(*) FROM bin_reservations WHERE company_id='{Company}' AND owner_id='99' AND status IN ('Active','PartiallyConsumed') AND qty>0") == 0);
var fefoPick = await Tx((c, tx) => WarehouseBins.DirectedPickAsync(
    c, tx, "SQLite", Company, wh1, mat, 6m, "SAL-F2", Actor));
Check("F6 after release, directed pick takes LATE before untracked",
    fefoPick.Allocations.Count == 1 && fefoPick.Allocations[0].BatchNo == "LATE");
Check("F7 service material reservation refused INV-6020",
    await CatchCode((c, tx) => WarehouseBins.SyncBinReservationAsync(
        c, tx, "SQLite", Company, wh1, svc, 1m, "SO", "100", 1, "SO-100", Actor)) == "INV-6020");

Console.WriteLine($"WhBinHarness: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
