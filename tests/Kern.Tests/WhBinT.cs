using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Warehouse bins / putaway / goods in transit (migration 166,
/// Microsoft-friend review item 5): specificity order, capacity and
/// balance guards, service-material refusal, in-transit lifecycle,
/// bin-mandatory gate. Schema mirrors migration 166 on SQLite.
/// </summary>
public sealed class WhBinT : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(),
        "whbin-" + Guid.NewGuid().ToString("N") + ".db");

    public WhBinT()
    {
        Exec("""
            CREATE TABLE warehouses (
                warehouse_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                warehouse_code INTEGER NOT NULL DEFAULT 0, warehouse_name_ar TEXT NOT NULL DEFAULT '',
                is_active INTEGER NOT NULL DEFAULT 1, is_deleted INTEGER NOT NULL DEFAULT 0,
                bin_mandatory INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE materials (
                material_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                code TEXT NOT NULL, name TEXT NOT NULL DEFAULT '', category TEXT, group_code TEXT,
                is_stocked INTEGER NOT NULL DEFAULT 1, is_service INTEGER NOT NULL DEFAULT 0,
                item_type TEXT);
            CREATE TABLE warehouse_bins (
                bin_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                warehouse_id INTEGER NOT NULL, bin_code TEXT NOT NULL,
                zone TEXT NOT NULL DEFAULT '', aisle TEXT NOT NULL DEFAULT '',
                rack TEXT NOT NULL DEFAULT '', shelf TEXT NOT NULL DEFAULT '',
                capacity_qty NUMERIC NOT NULL DEFAULT 0, is_default INTEGER NOT NULL DEFAULT 0,
                is_active INTEGER NOT NULL DEFAULT 1, is_deleted INTEGER NOT NULL DEFAULT 0,
                created_by TEXT, created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_by TEXT, updated_at TEXT);
            CREATE UNIQUE INDEX ux_warehouse_bins_code
                ON warehouse_bins(company_id, warehouse_id, bin_code) WHERE is_deleted = 0;
            CREATE TABLE bin_stock_balances (
                bin_balance_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                warehouse_id INTEGER NOT NULL, bin_id INTEGER NOT NULL, material_id INTEGER NOT NULL,
                qty NUMERIC NOT NULL DEFAULT 0, updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                UNIQUE(company_id, bin_id, material_id));
            CREATE TABLE bin_stock_movements (
                bin_movement_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                warehouse_id INTEGER NOT NULL, bin_id INTEGER NOT NULL, material_id INTEGER NOT NULL,
                movement_date TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, movement_type TEXT NOT NULL,
                document_no TEXT NOT NULL DEFAULT '', qty_in NUMERIC NOT NULL DEFAULT 0,
                qty_out NUMERIC NOT NULL DEFAULT 0, note TEXT, created_by TEXT);
            CREATE TABLE putaway_rules (
                rule_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                warehouse_id INTEGER NOT NULL, bin_id INTEGER NOT NULL, material_id INTEGER,
                category TEXT, group_code TEXT, priority INTEGER NOT NULL DEFAULT 100,
                capacity_qty NUMERIC NOT NULL DEFAULT 0, is_active INTEGER NOT NULL DEFAULT 1,
                created_by TEXT, created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
            CREATE TABLE stock_in_transit (
                transit_id TEXT NOT NULL PRIMARY KEY, company_id TEXT NOT NULL DEFAULT '',
                document_no TEXT NOT NULL DEFAULT '', from_warehouse_id INTEGER NOT NULL,
                to_warehouse_id INTEGER NOT NULL, from_bin_id INTEGER, to_bin_id INTEGER,
                material_id INTEGER NOT NULL, qty NUMERIC NOT NULL CHECK (qty > 0),
                received_qty NUMERIC NOT NULL DEFAULT 0, unit_cost NUMERIC NOT NULL DEFAULT 0,
                status TEXT NOT NULL DEFAULT 'Shipped', shipped_by TEXT,
                shipped_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                received_by TEXT, received_at TEXT, note TEXT);
            INSERT INTO warehouses (company_id, warehouse_code, warehouse_name_ar) VALUES ('C1', 1, 'Main'), ('C1', 2, 'Branch');
            INSERT INTO materials (company_id, code, name, category, group_code, is_stocked, is_service)
            VALUES ('C1', 'M1', 'Mat1', 'CAT1', 'GRP1', 1, 0), ('C1', 'S1', 'Svc1', 'CAT1', 'GRP1', 0, 1);
            """);
    }

    public void Dispose()
    {
        try { File.Delete(_path); } catch { /* temp cleanup */ }
    }

    [Fact]
    public async Task Putaway_SpecificityCapacity_AndBinLedgerGuards()
    {
        var binA = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 1, "A-01", capacityQty: 100m, actor: "t"));
        var binB = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 1, "B-01", capacityQty: 10m, isDefault: true, actor: "t"));
        await TxRun(async (c, tx) =>
        {
            await WarehouseBins.CreatePutawayRuleAsync(c, tx, "SQLite", "C1", 1, binB, groupCode: "GRP1", priority: 1, actor: "t");
            await WarehouseBins.CreatePutawayRuleAsync(c, tx, "SQLite", "C1", 1, binA, materialId: 1, priority: 50, actor: "t");
        });
        var suggest = await Tx((c, tx) => WarehouseBins.SuggestBinAsync(c, tx, "SQLite", "C1", 1, 1, 5m));
        Assert.Equal(binA, suggest!.BinId);
        Assert.Equal("Material", suggest.MatchedBy);
        var big = await Tx((c, tx) => WarehouseBins.SuggestBinAsync(c, tx, "SQLite", "C1", 1, 1, 500m));
        Assert.Equal("Default", big!.MatchedBy);

        await TxRun((c, tx) => WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 1, 40m, "RCV-1", "t"));
        Assert.Equal(40m, await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", "C1", binA, 1)));
        var pick = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => WarehouseBins.PickAsync(c, tx, "SQLite", "C1", 1, binA, 1, 41m, "SAL-1", "t")));
        Assert.Equal(ErrorCodes.BinStockInsufficient, pick.Code);
        var svc = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 2, 1m, "RCV-2", "t")));
        Assert.Equal(ErrorCodes.ServiceMaterialNotStockable, svc.Code);
    }

    [Fact]
    public async Task InTransit_ShipPartialReceiveClose_AndMandatoryGate()
    {
        var binA = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 1, "A-01", actor: "t"));
        var binC = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 2, "C-01", actor: "t"));
        await TxRun((c, tx) => WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 1, 20m, "RCV-1", "t"));
        var transit = await Tx((c, tx) => WarehouseBins.ShipInTransitAsync(
            c, tx, "SQLite", "C1", "TRN-1", 1, 2, 1, 12m, 5m, binA, binC, "t"));
        Assert.Equal(8m, await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", "C1", binA, 1)));
        var partial = await Tx((c, tx) => WarehouseBins.ReceiveInTransitAsync(c, tx, "SQLite", "C1", transit, 5m, "t"));
        Assert.Equal(WarehouseBins.TransitPartiallyReceived, partial.Status);
        var over = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => WarehouseBins.ReceiveInTransitAsync(c, tx, "SQLite", "C1", transit, 8m, "t")));
        Assert.Equal(ErrorCodes.InTransitStateInvalid, over.Code);
        var full = await Tx((c, tx) => WarehouseBins.ReceiveInTransitAsync(c, tx, "SQLite", "C1", transit, 7m, "t"));
        Assert.Equal(WarehouseBins.TransitReceived, full.Status);
        Assert.Equal(12m, await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", "C1", binC, 1)));

        Exec("UPDATE warehouses SET bin_mandatory = 1 WHERE warehouse_id = 1");
        var mandatory = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => WarehouseBins.RequireBinIfMandatoryAsync(c, tx, "SQLite", "C1", 1, null)));
        Assert.Equal(ErrorCodes.BinMandatory, mandatory.Code);
    }

    private async Task<T> Tx<T>(Func<SqliteConnection, SqliteTransaction, Task<T>> work)
    {
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();
        try
        {
            var result = await work(connection, tx);
            await tx.CommitAsync();
            return result;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private Task TxRun(Func<SqliteConnection, SqliteTransaction, Task> work)
        => Tx(async (c, tx) => { await work(c, tx); return 0; });

    private void Exec(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
