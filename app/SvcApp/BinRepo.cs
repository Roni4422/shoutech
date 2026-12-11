using System;
using System.Collections.Generic;
using System.Data.Common;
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
