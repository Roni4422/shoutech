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
    /// default), issues pick directed from the fullest bins first,
    /// splitting across bins when needed. Warehouses without bins are
    /// untouched unless bin-mandatory, which refuses the posting.
    /// Service/non-stock lines never touch bins.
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
            if (!IsStockable(connection, transaction, materialId)) continue;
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
                    connection, transaction, provider, company, wh, materialId, line.Qty)
                    .GetAwaiter().GetResult();
                var binId = suggestion?.BinId ?? bins[0].BinId;
                WarehouseBins.PutAwayAsync(connection, transaction, provider, company,
                    wh, binId, materialId, line.Qty, doc.DocNo, actor).GetAwaiter().GetResult();
            }
            else
            {
                var remaining = line.Qty;
                var balances = new List<(long BinId, decimal Qty)>();
                foreach (var bin in bins)
                {
                    var qty = WarehouseBins.BinBalanceAsync(
                        connection, transaction, provider, company, bin.BinId, materialId)
                        .GetAwaiter().GetResult();
                    if (qty > 0m) balances.Add((bin.BinId, qty));
                }
                balances.Sort((a, b) => b.Qty.CompareTo(a.Qty));
                foreach (var (binId, qty) in balances)
                {
                    if (remaining <= 0m) break;
                    var take = Math.Min(remaining, qty);
                    WarehouseBins.PickAsync(connection, transaction, provider, company,
                        wh, binId, materialId, take, doc.DocNo, actor).GetAwaiter().GetResult();
                    remaining -= take;
                }
                if (remaining > 0m)
                    WarehouseBins.RequireBinIfMandatoryAsync(
                        connection, transaction, provider, company, wh, null)
                        .GetAwaiter().GetResult();
                // Non-mandatory warehouse: the shortfall stays un-binned
                // (legacy stock received before bins existed).
            }
        }
    }

    private static bool IsStockable(DbConnection connection, DbTransaction transaction, long materialId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT COALESCE(is_service, 0), COALESCE(is_stocked, 1) FROM materials WHERE material_id = @m";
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
