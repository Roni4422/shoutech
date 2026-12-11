using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using ShouTech.App.Reporting.Invoices;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Infrastructure;

namespace ShouTech.App.Services;

/// <summary>
/// App-layer entry to warehouse bins / putaway / goods in transit
/// (migration 166). All rules live centrally in
/// <see cref="WarehouseBins"/>; this repo only binds the live company
/// database, the actor and the permission gate, in one transaction.
/// </summary>
public static class BinRepo
{
    public static List<WarehouseBins.BinRow> LoadBins(long warehouseId)
        => Run((connection, transaction, provider, company) =>
            WarehouseBins.ListBinsAsync(connection, transaction, provider, company, warehouseId)
                .GetAwaiter().GetResult() is { } rows ? new List<WarehouseBins.BinRow>(rows) : new());

    public static List<WarehouseBins.TransitRow> LoadOpenInTransit()
        => Run((connection, transaction, provider, company) =>
            new List<WarehouseBins.TransitRow>(
                WarehouseBins.ListOpenInTransitAsync(connection, transaction, provider, company)
                    .GetAwaiter().GetResult()));

    public static long CreateBin(long warehouseId, string binCode, string zone, string aisle,
        string rack, string shelf, decimal capacityQty, bool isDefault)
    {
        RequireManage();
        return Run((connection, transaction, provider, company) =>
            WarehouseBins.CreateBinAsync(connection, transaction, provider, company, warehouseId,
                binCode, zone, aisle, rack, shelf, capacityQty, isDefault, Actor())
                .GetAwaiter().GetResult());
    }

    /// <summary>
    /// Bin effects of a posting document, inside the posting
    /// transaction (friend-review bin integration): receipts put away
    /// into the suggested bin (material/category/group rule, else
    /// default), carrying the line's batch/expiry capture into FEFO
    /// lots (migration 171); issues pick directed FEFO across bins
    /// (earliest expiry first, untracked last), never taking quantity
    /// held by another document's bin reservation. Warehouses without
    /// bins are untouched unless bin-mandatory, which refuses the
    /// posting. Service/non-stock lines never touch bins.
    /// </summary>
    public static void ApplyPostingEffects(
        DbConnection connection, DbTransaction transaction, string provider,
        string company, InvDoc doc, string actor)
    {
        var inbound = doc.Kind is InvDocKind.PurchaseInvoice or InvDocKind.SalesReturn
            or InvDocKind.StockIn or InvDocKind.OpeningStock;
        var outbound = doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PosSale
            or InvDocKind.PurchaseReturn or InvDocKind.StockOut;
        if (!inbound && !outbound) return;
        foreach (var line in doc.Lines)
        {
            if (line.MaterialId is not long materialId || line.Qty <= 0m) continue;
            var warehouseId = (long?)(line.WarehouseId ?? doc.WarehouseId);
            if (warehouseId is not long wh) continue;
            if (!IsStockable(connection, transaction, provider, materialId)) continue;
            // Bins hold BASE-unit quantity, exactly like stock balances:
            // a line entered in another unit moves qty x equivalent(unit)
            // (the StkPost rule), and its batch captures restate the same.
            var equivalent = StkPost.ResolveUnitEquivalent(
                connection, transaction, company, materialId, line.Unit);
            var baseQty = line.Qty * equivalent;
            var bins = WarehouseBins.ListBinsAsync(connection, transaction, provider, company, wh)
                .GetAwaiter().GetResult();
            if (bins.Count == 0)
            {
                WarehouseBins.RequireBinIfMandatoryAsync(
                    connection, transaction, provider, company, wh, null)
                    .GetAwaiter().GetResult();
                continue;
            }
            if (inbound)
            {
                var suggestion = WarehouseBins.SuggestBinAsync(
                    connection, transaction, provider, company, wh, materialId, baseQty)
                    .GetAwaiter().GetResult();
                var binId = suggestion?.BinId ?? bins[0].BinId;
                // Batch captures are in the line's unit; restate each to
                // base units with the line's equivalent. Each allocation
                // lands in its own FEFO lot, any remainder untracked.
                var allocated = 0m;
                foreach (var batch in line.BatchAllocations)
                {
                    if (batch.Qty <= 0m || allocated >= baseQty) continue;
                    var take = Math.Min(batch.Qty * equivalent, baseQty - allocated);
                    WarehouseBins.PutAwayAsync(connection, transaction, provider, company,
                        wh, binId, materialId, take, doc.DocNo, actor,
                        batch.BatchNo, batch.ExpiryDate).GetAwaiter().GetResult();
                    allocated += take;
                }
                if (allocated < baseQty)
                    WarehouseBins.PutAwayAsync(connection, transaction, provider, company,
                        wh, binId, materialId, baseQty - allocated, doc.DocNo, actor)
                        .GetAwaiter().GetResult();
            }
            else
            {
                // FEFO directed pick; quantity held by a sales order's
                // bin reservation is not taken by this document.
                var pick = WarehouseBins.DirectedPickAsync(
                    connection, transaction, provider, company, wh, materialId,
                    baseQty, doc.DocNo, actor, requireFull: false)
                    .GetAwaiter().GetResult();
                if (pick.ShortfallQty > 0m)
                    WarehouseBins.RequireBinIfMandatoryAsync(
                        connection, transaction, provider, company, wh, null)
                        .GetAwaiter().GetResult();
                // Non-mandatory warehouse: the shortfall stays un-binned
                // (legacy stock received before bins existed, or stock
                // held by another document's bin reservation).
            }
        }
    }

    private static bool IsStockable(DbConnection connection, DbTransaction transaction, string provider, long materialId)
    {
        // is_service / is_stocked are BOOLEAN on PostgreSQL, INTEGER on
        // SQLite: COALESCE(bool, 0/1) crashes on PG.
        var isPg = provider.Trim().ToLowerInvariant() is "postgres" or "postgresql" or "npgsql";
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = isPg
            ? "SELECT COALESCE(is_service, FALSE), COALESCE(is_stocked, TRUE) FROM materials WHERE material_id = @m"
            : "SELECT COALESCE(is_service, 0), COALESCE(is_stocked, 1) FROM materials WHERE material_id = @m";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@m";
        parameter.Value = materialId;
        command.Parameters.Add(parameter);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return false;
        var isService = Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture);
        var isStocked = Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
        return !isService && isStocked;
    }

    private static void RequireManage()
    {
        if (!AppHost.Permissions.Require(PermCat.Inventory.BinManage, "INVENTORY"))
            throw new UnauthorizedAccessException("Warehouse bin management permission is required.");
    }

    private static string? Actor() => AppState.CurrentUser?.Username;

    private static T Run<T>(Func<DbConnection, DbTransaction, string, string, T> work)
    {
        var company = AppState.CurrentCompanyCode
            ?? throw new InvalidOperationException("No company is open.");
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            var result = work(connection, transaction,
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite", company);
            transaction.Commit();
            return result;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("The active company database is not configured.");
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        connection.Open();
        return connection;
    }
}
