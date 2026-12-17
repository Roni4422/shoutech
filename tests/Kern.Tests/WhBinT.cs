using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Warehouse bins / putaway / goods in transit (migration 166,
/// Microsoft-friend review item 5) plus FEFO lots and bin-level
/// reservation (migration 171): specificity order, capacity and
/// balance guards, service-material refusal, in-transit lifecycle,
/// bin-mandatory gate, earliest-expiry directed picking, reserved
/// quantity not pickable by others, hold consume/release. Schema
/// mirrors migrations 166 + 171 on SQLite.
/// </summary>
public sealed class WhBinT : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(),
        "whbin-" + Guid.NewGuid().ToString("N") + ".db");

    public WhBinT()
    {
        Exec("""
            CREATE TABLE companies (
                company_id TEXT PRIMARY KEY, company_code TEXT NOT NULL);
            INSERT INTO companies VALUES ('11111111-1111-1111-1111-111111111111', 'C1');
            CREATE TABLE warehouses (
                warehouse_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                warehouse_code INTEGER NOT NULL DEFAULT 0, warehouse_name_ar TEXT NOT NULL DEFAULT '',
                is_active INTEGER NOT NULL DEFAULT 1, is_deleted INTEGER NOT NULL DEFAULT 0,
                bin_mandatory INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE materials (
                material_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                code TEXT NOT NULL, name TEXT NOT NULL DEFAULT '', class_code TEXT, group_code TEXT,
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
                class_code TEXT, group_code TEXT, priority INTEGER NOT NULL DEFAULT 100,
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
            CREATE TABLE bin_stock_lots (
                bin_lot_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
                warehouse_id INTEGER NOT NULL, bin_id INTEGER NOT NULL, material_id INTEGER NOT NULL,
                batch_no TEXT NOT NULL DEFAULT '', expiry_date TEXT,
                qty NUMERIC NOT NULL DEFAULT 0 CHECK (qty >= 0),
                updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                UNIQUE(company_id, bin_id, material_id, batch_no));
            CREATE TABLE bin_reservations (
                bin_reservation_id TEXT NOT NULL PRIMARY KEY, company_id TEXT NOT NULL DEFAULT '',
                warehouse_id INTEGER NOT NULL, bin_id INTEGER NOT NULL, material_id INTEGER NOT NULL,
                batch_no TEXT NOT NULL DEFAULT '', expiry_date TEXT,
                owner_kind TEXT NOT NULL, owner_id TEXT NOT NULL,
                owner_line_no INTEGER NOT NULL DEFAULT 0, document_no TEXT NOT NULL DEFAULT '',
                qty NUMERIC NOT NULL DEFAULT 0 CHECK (qty >= 0),
                consumed_qty NUMERIC NOT NULL DEFAULT 0, released_qty NUMERIC NOT NULL DEFAULT 0,
                status TEXT NOT NULL DEFAULT 'Active', created_by TEXT,
                created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_by TEXT, updated_at TEXT, closed_reason TEXT);
            INSERT INTO warehouses (company_id, warehouse_code, warehouse_name_ar) VALUES ('C1', 1, 'Main'), ('C1', 2, 'Branch');
            INSERT INTO materials (company_id, code, name, class_code, group_code, is_stocked, is_service)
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

    [Fact]
    public async Task DirectedPick_FefoAcrossBins_UntrackedLast()
    {
        var binA = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 1, "A-01", actor: "t"));
        var binB = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 1, "B-01", actor: "t"));
        await TxRun(async (c, tx) =>
        {
            // Later expiry in A, earliest expiry in B, untracked in A.
            await WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 1, 10m, "RCV-1", "t", "LATE", "2027-06-01");
            await WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binB, 1, 6m, "RCV-2", "t", "EARLY", "2026-03-01");
            await WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 1, 10m, "RCV-3", "t");
        });
        var pick = await Tx((c, tx) => WarehouseBins.DirectedPickAsync(
            c, tx, "SQLite", "C1", 1, 1, 20m, "SAL-1", "t"));
        Assert.Equal(20m, pick.PickedQty);
        Assert.Equal(0m, pick.ShortfallQty);
        Assert.Equal(3, pick.Allocations.Count);
        Assert.Equal(("EARLY", binB, 6m),
            (pick.Allocations[0].BatchNo, pick.Allocations[0].BinId, pick.Allocations[0].Qty));
        Assert.Equal(("LATE", binA, 10m),
            (pick.Allocations[1].BatchNo, pick.Allocations[1].BinId, pick.Allocations[1].Qty));
        Assert.Equal(("", 4m), (pick.Allocations[2].BatchNo, pick.Allocations[2].Qty));
        Assert.Equal(6m, await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", "C1", binA, 1)));
        Assert.Equal(0m, await Tx((c, tx) => WarehouseBins.BinBalanceAsync(c, tx, "SQLite", "C1", binB, 1)));
    }

    [Fact]
    public async Task BinReservation_BlocksOthers_OwnerConsumes_ReleaseFrees()
    {
        var binA = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 1, "A-01", actor: "t"));
        await TxRun(async (c, tx) =>
        {
            await WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 1, 10m, "RCV-1", "t", "EARLY", "2026-03-01");
            await WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 1, 10m, "RCV-2", "t", "LATE", "2027-06-01");
        });
        // Sales order 7 line 1 holds 12, FEFO: all EARLY + 2 LATE.
        var held = await Tx((c, tx) => WarehouseBins.SyncBinReservationAsync(
            c, tx, "SQLite", "C1", 1, 1, 12m, "SO", "7", 1, "SO-7", "t"));
        Assert.Equal(12m, held);
        var holds = await Tx((c, tx) => WarehouseBins.ListBinReservationsAsync(c, tx, "SQLite", "C1", "SO", "7"));
        Assert.Equal(2, holds.Count);
        Assert.Equal(("EARLY", 10m), (holds[0].BatchNo, holds[0].Qty));
        Assert.Equal(("LATE", 2m), (holds[1].BatchNo, holds[1].Qty));
        // Idempotent re-sync changes nothing.
        Assert.Equal(12m, await Tx((c, tx) => WarehouseBins.SyncBinReservationAsync(
            c, tx, "SQLite", "C1", 1, 1, 12m, "SO", "7", 1, "SO-7", "t")));

        // Another document can pick only the 8 free LATE units.
        Assert.Equal(8m, await Tx((c, tx) => WarehouseBins.BinPickableAsync(c, tx, "SQLite", "C1", 1, binA, 1)));
        var blocked = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => WarehouseBins.DirectedPickAsync(c, tx, "SQLite", "C1", 1, 1, 9m, "SAL-9", "t")));
        Assert.Equal(ErrorCodes.BinReserved, blocked.Code);
        var directBlocked = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => WarehouseBins.PickAsync(c, tx, "SQLite", "C1", 1, binA, 1, 9m, "SAL-9", "t")));
        Assert.Equal(ErrorCodes.BinReserved, directBlocked.Code);
        var other = await Tx((c, tx) => WarehouseBins.DirectedPickAsync(
            c, tx, "SQLite", "C1", 1, 1, 8m, "SAL-8", "t"));
        Assert.Equal(("LATE", 8m), (other.Allocations[0].BatchNo, other.Allocations[0].Qty));

        // The owner fulfils 10 against its hold: EARLY lot, hold consumed.
        var own = await Tx((c, tx) => WarehouseBins.DirectedPickAsync(
            c, tx, "SQLite", "C1", 1, 1, 10m, "DLV-7", "t", "SO", "7", 1));
        Assert.Equal(("EARLY", 10m), (own.Allocations[0].BatchNo, own.Allocations[0].Qty));
        holds = await Tx((c, tx) => WarehouseBins.ListBinReservationsAsync(c, tx, "SQLite", "C1", "SO", "7"));
        Assert.Single(holds);
        Assert.Equal(("LATE", 2m), (holds[0].BatchNo, holds[0].Qty));

        // Cancel releases the rest; the quantity is pickable again.
        Assert.Equal(2m, await Tx((c, tx) => WarehouseBins.ReleaseBinReservationsAsync(
            c, tx, "SQLite", "C1", "SO", "7", null, "Order cancelled.", "t")));
        Assert.Equal(2m, await Tx((c, tx) => WarehouseBins.BinPickableAsync(c, tx, "SQLite", "C1", 1, binA, 1)));
        Assert.Empty(await Tx((c, tx) => WarehouseBins.ListBinReservationsAsync(c, tx, "SQLite", "C1", "SO", "7")));

        // Service materials never reserve or pick from bins.
        var svc = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => WarehouseBins.SyncBinReservationAsync(
                c, tx, "SQLite", "C1", 1, 2, 1m, "SO", "8", 1, "SO-8", "t")));
        Assert.Equal(ErrorCodes.ServiceMaterialNotStockable, svc.Code);
    }

    [Fact]
    public async Task BinReservation_ShrinkReleasesLatestExpiryFirst_PartialWhenShort()
    {
        var binA = await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 1, "A-01", actor: "t"));
        await TxRun(async (c, tx) =>
        {
            await WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 1, 5m, "RCV-1", "t", "EARLY", "2026-03-01");
            await WarehouseBins.PutAwayAsync(c, tx, "SQLite", "C1", 1, binA, 1, 5m, "RCV-2", "t", "LATE", "2027-06-01");
        });
        // Asking for more than the bins hold is a partial hold, not an error.
        Assert.Equal(10m, await Tx((c, tx) => WarehouseBins.SyncBinReservationAsync(
            c, tx, "SQLite", "C1", 1, 1, 25m, "SO", "9", 1, "SO-9", "t")));
        // Shrink to 6: LATE hold released first, EARLY hold survives whole.
        Assert.Equal(6m, await Tx((c, tx) => WarehouseBins.SyncBinReservationAsync(
            c, tx, "SQLite", "C1", 1, 1, 6m, "SO", "9", 1, "SO-9", "t")));
        var holds = await Tx((c, tx) => WarehouseBins.ListBinReservationsAsync(c, tx, "SQLite", "C1", "SO", "9"));
        Assert.Equal(2, holds.Count);
        Assert.Equal(("EARLY", 5m), (holds[0].BatchNo, holds[0].Qty));
        Assert.Equal(("LATE", 1m), (holds[1].BatchNo, holds[1].Qty));
    }

    [Fact]
    public async Task BinRepo_PostingEffects_UseBaseUnitQuantity()
    {
        // Material 1: base unit PCS, BOX = 12 PCS (equivalent rule).
        Exec("""
            ALTER TABLE materials ADD COLUMN unit1 TEXT;
            ALTER TABLE materials ADD COLUMN unit1_factor NUMERIC;
            ALTER TABLE materials ADD COLUMN unit2 TEXT;
            ALTER TABLE materials ADD COLUMN unit2_factor NUMERIC;
            ALTER TABLE materials ADD COLUMN unit3 TEXT;
            ALTER TABLE materials ADD COLUMN unit3_factor NUMERIC;
            ALTER TABLE materials ADD COLUMN unit4 TEXT;
            ALTER TABLE materials ADD COLUMN unit4_factor NUMERIC;
            ALTER TABLE materials ADD COLUMN unit5 TEXT;
            ALTER TABLE materials ADD COLUMN unit5_factor NUMERIC;
            ALTER TABLE materials ADD COLUMN units_json TEXT;
            UPDATE materials SET unit1 = 'PCS', unit1_factor = 1,
                unit2 = 'BOX', unit2_factor = 12 WHERE material_id = 1;
            """);
        await Tx((c, tx) => WarehouseBins.CreateBinAsync(c, tx, "SQLite", "C1", 1, "A-01", isDefault: true, actor: "t"));

        InvDoc Doc(InvDocKind kind, string docNo, decimal qty) => new()
        {
            Kind = kind,
            DocNo = docNo,
            WarehouseId = 1,
            Lines = new System.Collections.Generic.List<InvLine>
            {
                new() { MaterialId = 1, MaterialCode = "M1", Unit = "BOX", Qty = qty, WarehouseId = 1 },
            },
        };

        // Receipt of 2 BOX puts away 24 PCS; sale of 1 BOX picks 12 PCS.
        await TxRun((c, tx) =>
        {
            BinRepo.ApplyPostingEffects(c, tx, "SQLite", "C1",
                Doc(InvDocKind.PurchaseInvoice, "PUR-BOX", 2m), "t");
            return Task.CompletedTask;
        });
        Assert.Equal(24m, BinQty());
        await TxRun((c, tx) =>
        {
            BinRepo.ApplyPostingEffects(c, tx, "SQLite", "C1",
                Doc(InvDocKind.SalesInvoice, "SAL-BOX", 1m), "t");
            return Task.CompletedTask;
        });
        Assert.Equal(12m, BinQty());
    }

    private decimal BinQty()
    {
        using var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(SUM(qty), 0) FROM bin_stock_balances WHERE company_id = 'C1' AND material_id = 1";
        return Convert.ToDecimal(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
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
