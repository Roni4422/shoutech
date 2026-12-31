// ========================================================================
// FILE: Services/Inventory.cs
// PROJECT: SHOUTECH ERP - Inventory & Item master
// Merged: InventoryModels, IInvServ, InvServ, InvRepo, InventoryRepositoryFactory, MatRepo
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System;
using Dapper;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Common;
using ShouTech.App.Views;
using System.IO;

using ShouTech.Domain;
using ShouTech.Infra;
using ShouTech.Infrastructure;
namespace ShouTech.App.Services
{

    // ========== InventoryModels.cs ==========
public sealed record InventoryItem(
    int Id,
    string Code,
    string Name,
    int ClassId,
    string Unit,
    decimal Cost,
    decimal Price,
    bool IsActive);

    // ========== IInvServ.cs ==========
public interface IInvServ
    {
        // Items
        Task<Guid> CreateItemAsync(string code, string name, Guid classId,
            string unit, decimal cost, decimal price, string userId, CancellationToken ct = default);

        Task UpdateItemAsync(Guid id, string name, Guid classId,
            string unit, decimal cost, decimal price, string userId, CancellationToken ct = default);

        Task SoftDeleteItemAsync(Guid id, string userId, CancellationToken ct = default);

        Task<bool> ItemCodeExistsAsync(string code, Guid? excludeId = null, CancellationToken ct = default);

        // Stock
        Task<Guid> PostStockInAsync(Guid warehouseId, Guid itemId, decimal qty, decimal cost,
            string? refDoc, string userId, CancellationToken ct = default);

        Task<Guid> PostStockOutAsync(Guid warehouseId, Guid itemId, decimal qty,
            string? refDoc, string userId, CancellationToken ct = default);

        Task<decimal> GetAvailableQtyAsync(Guid warehouseId, Guid itemId, CancellationToken ct = default);
    }

    // ========== InvServ.cs ==========
/// <summary>
    /// Enterprise Inventory service.
    /// Protected by License (CanWrite + Module INV) and Permissions.
    /// </summary>
    public sealed class InvServ : IInvServ
    {
        private readonly ILicServ _lic;
        private readonly IPermServ _perm;
        // private readonly IInvRepo _repo; // to be wired with the data layer

        public InvServ(ILicServ lic, IPermServ perm)
        {
            _lic = lic ?? throw new ArgumentNullException(nameof(lic));
            _perm = perm ?? throw new ArgumentNullException(nameof(perm));
        }

        public async Task<Guid> CreateItemAsync(
            string code, string name, Guid classId,
            string unit, decimal cost, decimal price, string userId,
            CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Inv, ct);

            if (!_perm.Has(PermKey.InvCreate))
                throw new UnauthorizedAccessException("You do not have permission to create items.");

            if (string.IsNullOrWhiteSpace(code))
                throw new ArgumentException("Item code is required.");
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Item name is required.");
            if (cost < 0 || price < 0)
                throw new ArgumentException("Cost and Price cannot be negative.");

            // Operational code paths use IInvRepo (SqliteInvRepo/SqlInvRepo) directly.
            // This service is a legacy validation facade; it must not return a fake
            // identifier that makes an unexecuted operation look successful.
            throw new NotSupportedException(
                "InvServ is a validation-only legacy facade. " +
                "Use IInvRepo (SqliteInvRepo/SqlInvRepo) for persistence operations.");
        }

        public async Task UpdateItemAsync(
            Guid id, string name, Guid classId,
            string unit, decimal cost, decimal price, string userId,
            CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Inv, ct);

            if (!_perm.Has(PermKey.InvCreate))
                throw new UnauthorizedAccessException("You do not have permission to update items.");

            if (id == Guid.Empty)
                throw new ArgumentException("Invalid item id.");
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Item name is required.");
        }

        public async Task SoftDeleteItemAsync(Guid id, string userId, CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Inv, ct);

            if (!_perm.Has(PermKey.InvDelete))
                throw new UnauthorizedAccessException("You do not have permission to delete items.");

            if (id == Guid.Empty)
                throw new ArgumentException("Invalid item id.");
        }

        public async Task<bool> ItemCodeExistsAsync(string code, Guid? excludeId = null, CancellationToken ct = default)
        {
            await _lic.EnsureModuleAsync(ModKey.Inv, ct);

            // Must not return a fake false - it could allow duplicate item codes.
            // The real query is available via IInvRepo.ItemCodeExistsAsync.
            throw new NotSupportedException(
                "InvServ is a validation-only legacy facade. " +
                "Use IInvRepo.ItemCodeExistsAsync for the real query.");
        }

        public async Task<Guid> PostStockInAsync(
            Guid warehouseId, Guid itemId, decimal qty, decimal cost,
            string? refDoc, string userId, CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Inv, ct);

            if (!_perm.Has(PermKey.InvMove))
                throw new UnauthorizedAccessException("You do not have permission to post stock movements.");

            if (qty <= 0)
                throw new ArgumentException("Quantity must be greater than zero.");
            if (cost < 0)
                throw new ArgumentException("Cost cannot be negative.");

            throw new NotSupportedException(
                "InvServ is a validation-only legacy facade. " +
                "Use IInvRepo.PostStockInAsync for the real posting.");
        }

        public async Task<Guid> PostStockOutAsync(
            Guid warehouseId, Guid itemId, decimal qty,
            string? refDoc, string userId, CancellationToken ct = default)
        {
            await _lic.EnsureCanWriteAsync(ct);
            await _lic.EnsureModuleAsync(ModKey.Inv, ct);

            if (!_perm.Has(PermKey.InvMove))
                throw new UnauthorizedAccessException("You do not have permission to post stock movements.");

            if (qty <= 0)
                throw new ArgumentException("Quantity must be greater than zero.");

            var available = await GetAvailableQtyAsync(warehouseId, itemId, ct);
            if (available < qty)
                throw new InvalidOperationException("Insufficient stock quantity.");

            throw new NotSupportedException(
                "InvServ is a validation-only legacy facade. " +
                "Use IInvRepo.PostStockOutAsync for the real posting.");
        }

        public async Task<decimal> GetAvailableQtyAsync(Guid warehouseId, Guid itemId, CancellationToken ct = default)
        {
            await _lic.EnsureModuleAsync(ModKey.Inv, ct);

            // Returning silent 0 would block every stock out with "insufficient".
            // The real query is available via IInvRepo.
            throw new NotSupportedException(
                "InvServ is a validation-only legacy facade. " +
                "Use IInvRepo.GetAvailableQtyAsync for the real query.");
        }
    }

    // ========== InvRepo.cs ==========
public interface IInvRepo
{
    Task<IReadOnlyList<InventoryItem>> GetItemsAsync(string? search, Guid companyId, CancellationToken ct);
    Task<InventoryItem?> GetItemAsync(int id, Guid companyId, CancellationToken ct);
    Task<int> CreateItemAsync(string code, string name, int classId,
        string unit, decimal cost, decimal price, Guid companyId, Guid userId, CancellationToken ct);
    Task UpdateItemAsync(int id, string name, int classId, string unit,
        decimal cost, decimal price, Guid companyId, Guid userId, CancellationToken ct);
    Task SoftDeleteItemAsync(int id, Guid companyId, Guid userId, CancellationToken ct);
    Task<bool> ItemCodeExistsAsync(string code, int? excludeId, Guid companyId, CancellationToken ct);
    Task<long> PostStockInAsync(long warehouseId, int itemId, decimal qty, decimal cost,
        string? reference, Guid companyId, Guid userId, CancellationToken ct);
    Task<long> PostStockOutAsync(long warehouseId, int itemId, decimal qty,
        string? reference, Guid companyId, Guid userId, CancellationToken ct);
    Task<decimal> GetAvailableQtyAsync(long warehouseId, int itemId, Guid companyId, CancellationToken ct);
}

/// <summary>PostgreSQL implementation backed by the inventory tables.</summary>
public sealed class SqlInvRepo : IInvRepo
{
    private readonly string _connectionString;
    public SqlInvRepo(string connectionString)
        => _connectionString = string.IsNullOrWhiteSpace(connectionString)
            ? throw new ArgumentException("A database connection string is required.", nameof(connectionString))
            : connectionString;

    private GuardedPgConnection OpenConnection() => new(_connectionString);

    public async Task<IReadOnlyList<InventoryItem>> GetItemsAsync(string? search, Guid companyId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            SELECT p.product_id Id, p.product_code Code, p.product_name Name,
                   p.class_id ClassId, u.uom_code Unit, p.cost_price Cost, p.default_sale_price Price, p.is_active IsActive
            FROM products p INNER JOIN units_of_measure u ON u.uom_id=p.primary_uom_id
            WHERE p.company_id=@companyId AND p.is_deleted=false
              AND (@search IS NULL OR p.product_code ILIKE '%' || @search || '%' OR p.product_name ILIKE '%' || @search || '%')
            ORDER BY p.product_code LIMIT 1000
            """;
        var rows = await db.QueryAsync<InventoryItem>(new CommandDefinition(sql, new { companyId, search = string.IsNullOrWhiteSpace(search) ? null : search.Trim() }, cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<InventoryItem?> GetItemAsync(int id, Guid companyId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            SELECT p.product_id Id, p.product_code Code, p.product_name Name,
                   p.class_id ClassId, u.uom_code Unit, p.cost_price Cost, p.default_sale_price Price, p.is_active IsActive
            FROM products p INNER JOIN units_of_measure u ON u.uom_id=p.primary_uom_id
            WHERE p.product_id=@id AND p.company_id=@companyId AND p.is_deleted=false LIMIT 1
            """;
        return await db.QuerySingleOrDefaultAsync<InventoryItem>(new CommandDefinition(sql, new { id, companyId }, cancellationToken: ct));
    }

    public async Task<int> CreateItemAsync(string code, string name, int classId,
        string unit, decimal cost, decimal price, Guid companyId, Guid userId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            INSERT INTO products
                (company_id, product_code, product_name, class_id, primary_uom_id,
                 default_sale_price, default_purchase_price, cost_price, created_by)
            SELECT @companyId, @code, @name, @classId, u.uom_id,
                   @price, @cost, @cost, @userId
            FROM units_of_measure u
            WHERE u.company_id = @companyId AND u.uom_code = @unit AND u.is_deleted = false AND u.is_active = true
            RETURNING product_id;
            """;
        var id = await db.ExecuteScalarAsync<int?>(new CommandDefinition(sql, new
        { companyId, code, name, classId, unit, cost, price, userId }, cancellationToken: ct));
        return id ?? throw new InvalidOperationException("The specified unit was not found for the company.");
    }

    public async Task UpdateItemAsync(int id, string name, int classId, string unit,
        decimal cost, decimal price, Guid companyId, Guid userId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            UPDATE products p SET product_name=@name, class_id=@classId,
                primary_uom_id=u.uom_id, cost_price=@cost, default_sale_price=@price,
                default_purchase_price=@cost, updated_by=@userId, updated_at=now()
            FROM units_of_measure u
            WHERE p.product_id=@id AND p.company_id=@companyId AND p.is_deleted=false
              AND u.company_id=p.company_id AND u.uom_code=@unit AND u.is_deleted=false AND u.is_active=true;
            """;
        var affected = await db.ExecuteAsync(new CommandDefinition(sql,
            new { id, name, classId, unit, cost, price, companyId, userId }, cancellationToken: ct));
        if (affected != 1) throw new KeyNotFoundException("Inventory item was not found.");
    }

    public async Task SoftDeleteItemAsync(int id, Guid companyId, Guid userId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            UPDATE products SET is_deleted=true, is_active=false, deleted_at=now(),
                deleted_by=@userId WHERE product_id=@id AND company_id=@companyId AND is_deleted=false;
            """;
        var affected = await db.ExecuteAsync(new CommandDefinition(sql, new { id, companyId, userId }, cancellationToken: ct));
        if (affected != 1) throw new KeyNotFoundException("Inventory item was not found.");
    }

    public async Task<bool> ItemCodeExistsAsync(string code, int? excludeId, Guid companyId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            SELECT CAST(CASE WHEN EXISTS (
                SELECT 1 FROM products WHERE company_id=@companyId AND product_code=@code
                    AND is_deleted=false AND (@excludeId IS NULL OR product_id<>@excludeId)
            ) THEN 1 ELSE 0 END)
            """;
        return await db.ExecuteScalarAsync<bool>(new CommandDefinition(sql,
            new { code, excludeId, companyId }, cancellationToken: ct));
    }

    public Task<long> PostStockInAsync(long warehouseId, int itemId, decimal qty, decimal cost,
        string? reference, Guid companyId, Guid userId, CancellationToken ct)
        => ExecuteMovementAsync(true, warehouseId, itemId, qty, cost, reference, companyId, userId, ct);

    public Task<long> PostStockOutAsync(long warehouseId, int itemId, decimal qty,
        string? reference, Guid companyId, Guid userId, CancellationToken ct)
        => ExecuteMovementAsync(false, warehouseId, itemId, qty, null, reference, companyId, userId, ct);

    private async Task<long> ExecuteMovementAsync(bool increase, long warehouseId, int itemId, decimal qty,
        decimal? cost, string? reference, Guid companyId, Guid userId, CancellationToken ct)
    {
        if (qty <= 0) throw new ArgumentOutOfRangeException(nameof(qty), "Quantity must be positive.");
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var delta = increase ? qty : -qty;
        var movementType = increase ? "PURCHASE" : "SALE";
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO stock_balances (company_id, warehouse_id, product_id, available_qty, last_cost, last_updated, is_deleted)
            VALUES (@companyId, @warehouseId, @itemId, @delta, @cost, now(), false)
            ON CONFLICT (company_id, warehouse_id, product_id) DO UPDATE SET available_qty=stock_balances.available_qty + EXCLUDED.available_qty, last_cost=COALESCE(EXCLUDED.last_cost, stock_balances.last_cost), last_updated=now()
            """, new { companyId, warehouseId, itemId, delta, cost }, tx, cancellationToken: ct));
        if (!increase && await db.ExecuteScalarAsync<decimal>(new CommandDefinition(
            "SELECT available_qty FROM stock_balances WHERE company_id=@companyId AND warehouse_id=@warehouseId AND product_id=@itemId FOR UPDATE",
            new { companyId, warehouseId, itemId }, tx, cancellationToken: ct)) < 0)
            throw new InvalidOperationException("Insufficient available stock.");
        var id = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO stock_movements
                (company_id, movement_type, warehouse_id_to, product_id, quantity, unit_cost,
                 reference_table, notes, created_by)
            VALUES (@companyId, @movementType, @warehouseId, @itemId, @qty, @cost,
                    'Inventory', @reference, @userId)
            RETURNING movement_id
            """, new { companyId, movementType, warehouseId, itemId, qty, cost, reference, userId }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return id;
    }

    public async Task<decimal> GetAvailableQtyAsync(long warehouseId, int itemId, Guid companyId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = "SELECT COALESCE(available_qty, 0) FROM stock_balances WHERE company_id=@companyId AND warehouse_id=@warehouseId AND product_id=@itemId AND is_deleted=false";
        return await db.ExecuteScalarAsync<decimal?>(new CommandDefinition(sql,
            new { companyId, warehouseId, itemId }, cancellationToken: ct)) ?? 0m;
    }
}

public sealed class SqliteInvRepo : IInvRepo
{
    private readonly string _connectionString;
    public SqliteInvRepo(string connectionString)
        => _connectionString = string.IsNullOrWhiteSpace(connectionString)
            ? throw new ArgumentException("A database connection string is required.", nameof(connectionString))
            : connectionString;

    private SqliteConnection OpenConnection() => new(_connectionString);

    public async Task<IReadOnlyList<InventoryItem>> GetItemsAsync(string? search, Guid companyId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            SELECT p.product_id Id, p.product_code Code, p.product_name Name,
                   p.class_id ClassId, u.uom_code Unit, p.cost_price Cost, p.default_sale_price Price, p.is_active IsActive
            FROM products p INNER JOIN units_of_measure u ON u.uom_id=p.primary_uom_id
            WHERE p.company_id=@companyId AND p.is_deleted=0
              AND (@search IS NULL OR p.product_code LIKE '%' || @search || '%' OR p.product_name LIKE '%' || @search || '%')
            ORDER BY p.product_code LIMIT 1000
            """;
        var rows = await db.QueryAsync<InventoryItem>(new CommandDefinition(sql, new { companyId = companyId.ToString(), search = string.IsNullOrWhiteSpace(search) ? null : search.Trim() }, cancellationToken: ct));
        return rows.AsList();
    }

    public async Task<InventoryItem?> GetItemAsync(int id, Guid companyId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            SELECT p.product_id Id, p.product_code Code, p.product_name Name,
                   p.class_id ClassId, u.uom_code Unit, p.cost_price Cost, p.default_sale_price Price, p.is_active IsActive
            FROM products p INNER JOIN units_of_measure u ON u.uom_id=p.primary_uom_id
            WHERE p.product_id=@id AND p.company_id=@companyId AND p.is_deleted=0 LIMIT 1
            """;
        return await db.QuerySingleOrDefaultAsync<InventoryItem>(new CommandDefinition(sql, new { id, companyId = companyId.ToString() }, cancellationToken: ct));
    }

    public async Task<int> CreateItemAsync(string code, string name, int classId,
        string unit, decimal cost, decimal price, Guid companyId, Guid userId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var uomId = await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT uom_id FROM units_of_measure
            WHERE company_id=@companyId AND uom_code=@unit AND is_deleted=0 AND is_active=1
            LIMIT 1
            """, new { companyId = companyId.ToString(), unit }, tx, cancellationToken: ct));
        if (!uomId.HasValue)
            throw new InvalidOperationException("The specified unit was not found for the company.");

        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO products
                (company_id, product_code, product_name, class_id, primary_uom_id,
                 default_sale_price, default_purchase_price, cost_price, created_by)
            VALUES (@companyId, @code, @name, @classId, @primaryUomId,
                    @price, @cost, @cost, @userId)
            """, new
        {
            companyId = companyId.ToString(),
            code,
            name,
            classId,
            primaryUomId = uomId.Value,
            price,
            cost,
            userId = userId.ToString()
        }, tx, cancellationToken: ct));
        var id = await db.ExecuteScalarAsync<long>(new CommandDefinition("SELECT last_insert_rowid()", transaction: tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return checked((int)id);
    }

    public async Task UpdateItemAsync(int id, string name, int classId, string unit,
        decimal cost, decimal price, Guid companyId, Guid userId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var uomId = await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT uom_id FROM units_of_measure
            WHERE company_id=@companyId AND uom_code=@unit AND is_deleted=0 AND is_active=1
            LIMIT 1
            """, new { companyId = companyId.ToString(), unit }, tx, cancellationToken: ct));
        if (!uomId.HasValue)
            throw new InvalidOperationException("The specified unit was not found for the company.");

        var affected = await db.ExecuteAsync(new CommandDefinition("""
            UPDATE products
            SET product_name=@name,
                class_id=@classId,
                primary_uom_id=@primaryUomId,
                cost_price=@cost,
                default_sale_price=@price,
                default_purchase_price=@cost,
                updated_by=@userId,
                updated_at=CURRENT_TIMESTAMP
            WHERE product_id=@id AND company_id=@companyId AND is_deleted=0
            """, new
        {
            id,
            name,
            classId,
            primaryUomId = uomId.Value,
            cost,
            price,
            companyId = companyId.ToString(),
            userId = userId.ToString()
        }, tx, cancellationToken: ct));
        if (affected != 1) throw new KeyNotFoundException("Inventory item was not found.");
        await tx.CommitAsync(ct);
    }

    public async Task SoftDeleteItemAsync(int id, Guid companyId, Guid userId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            UPDATE products SET is_deleted=1, is_active=0, deleted_at=CURRENT_TIMESTAMP,
                deleted_by=@userId WHERE product_id=@id AND company_id=@companyId AND is_deleted=0;
            """;
        var affected = await db.ExecuteAsync(new CommandDefinition(sql, new { id, companyId = companyId.ToString(), userId = userId.ToString() }, cancellationToken: ct));
        if (affected != 1) throw new KeyNotFoundException("Inventory item was not found.");
    }

    public async Task<bool> ItemCodeExistsAsync(string code, int? excludeId, Guid companyId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = """
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM products WHERE company_id=@companyId AND product_code=@code
                    AND is_deleted=0 AND (@excludeId IS NULL OR product_id<>@excludeId)
            ) THEN 1 ELSE 0 END
            """;
        return await db.ExecuteScalarAsync<bool>(new CommandDefinition(sql,
            new { code, excludeId, companyId = companyId.ToString() }, cancellationToken: ct));
    }

    public Task<long> PostStockInAsync(long warehouseId, int itemId, decimal qty, decimal cost,
        string? reference, Guid companyId, Guid userId, CancellationToken ct)
        => ExecuteMovementAsync(true, warehouseId, itemId, qty, cost, reference, companyId, userId, ct);

    public Task<long> PostStockOutAsync(long warehouseId, int itemId, decimal qty,
        string? reference, Guid companyId, Guid userId, CancellationToken ct)
        => ExecuteMovementAsync(false, warehouseId, itemId, qty, null, reference, companyId, userId, ct);

    private async Task<long> ExecuteMovementAsync(bool increase, long warehouseId, int itemId, decimal qty,
        decimal? cost, string? reference, Guid companyId, Guid userId, CancellationToken ct)
    {
        if (qty <= 0) throw new ArgumentOutOfRangeException(nameof(qty), "Quantity must be positive.");
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var delta = increase ? qty : -qty;
        var movementType = increase ? "PURCHASE" : "SALE";
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO stock_balances (company_id, warehouse_id, product_id, available_qty, last_cost, last_updated, is_deleted)
            VALUES (@companyId, @warehouseId, @itemId, @delta, @cost, CURRENT_TIMESTAMP, 0)
            ON CONFLICT (company_id, warehouse_id, product_id) DO UPDATE SET
                available_qty = stock_balances.available_qty + excluded.available_qty,
                last_cost = COALESCE(excluded.last_cost, stock_balances.last_cost),
                last_updated = CURRENT_TIMESTAMP
            """, new { companyId = companyId.ToString(), warehouseId, itemId, delta, cost }, tx, cancellationToken: ct));
        if (!increase && await db.ExecuteScalarAsync<decimal>(new CommandDefinition(
            "SELECT available_qty FROM stock_balances WHERE company_id=@companyId AND warehouse_id=@warehouseId AND product_id=@itemId",
            new { companyId = companyId.ToString(), warehouseId, itemId }, tx, cancellationToken: ct)) < 0)
            throw new InvalidOperationException("Insufficient available stock.");
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO stock_movements
                (company_id, movement_type, warehouse_id_to, product_id, quantity, unit_cost,
                 reference_table, notes, created_by)
            VALUES (@companyId, @movementType, @warehouseId, @itemId, @qty, @cost,
                    'Inventory', @reference, @userId)
            """, new { companyId = companyId.ToString(), movementType, warehouseId, itemId, qty, cost, reference, userId = userId.ToString() }, tx, cancellationToken: ct));
        var id = await db.ExecuteScalarAsync<long>(new CommandDefinition("SELECT last_insert_rowid()", transaction: tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return id;
    }

    public async Task<decimal> GetAvailableQtyAsync(long warehouseId, int itemId, Guid companyId, CancellationToken ct)
    {
        await using var db = OpenConnection();
        await db.OpenAsync(ct);
        const string sql = "SELECT COALESCE(available_qty, 0) FROM stock_balances WHERE company_id=@companyId AND warehouse_id=@warehouseId AND product_id=@itemId AND is_deleted=0";
        return await db.ExecuteScalarAsync<decimal?>(new CommandDefinition(sql,
            new { companyId = companyId.ToString(), warehouseId, itemId }, cancellationToken: ct)) ?? 0m;
    }
}

    // ========== InventoryRepositoryFactory.cs ==========
public static class InventoryRepositoryFactory
{
    public static IInvRepo Create(string provider, string connectionString)
    {
        var normalized = ShouTech.App.Common.DatabaseProviderNames.Normalize(provider);
        ShouTech.App.Common.DatabaseProviderNames.EnsureCoreImplementation(normalized);
        return normalized switch
        {
            ShouTech.App.Common.DatabaseProviderNames.Sqlite => new SqliteInvRepo(connectionString),
            ShouTech.App.Common.DatabaseProviderNames.PostgreSql => new SqlInvRepo(connectionString),
            _ => throw new NotSupportedException($"Unsupported database provider '{provider}'.")
        };
    }
}

    // ========== MatRepo.cs ==========
/// <summary>Attribute row for item master (must be public for WPF DataGrid CanUserAddRows).</summary>
public sealed class MatAttrRow
{
    public long Id { get; set; }
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public string Group { get; set; } = "";
    public int SortOrder { get; set; }
    /// <summary>Measurement unit of the value (migration 206), e.g. mm/kg/V.</summary>
    public string Unit { get; set; } = "";
    /// <summary>Text / Number / Integer / Bool / Date / List (migration 206).</summary>
    public string ValueType { get; set; } = "Text";
    public bool IsRequired { get; set; }
    /// <summary>Comma-separated allowed values when ValueType is List.</summary>
    public string AllowedValues { get; set; } = "";
}

internal static class MatRepo
{
	public sealed class ItemClassRec
	{
		public string Id { get; set; } = "";
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
	}

    public sealed class MatGroupRec
	{
		public long Id { get; set; }
		public long CardNo { get; set; }
		public string Code { get; set; } = "";
		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";
		public string? ParentCode { get; set; }
		public string? Warehouse { get; set; }
		public string Notes { get; set; } = "";
		public bool IsSalesClass { get; set; }
		/// <summary>Entity kind: 'class' (صنف, ClsWin/Class Card) or
		/// 'itemsGroup' (مجموعات المواد, MatGroupWin). The two entities
		/// share the item_groups table historically; kind is the
		/// discriminator and they must never be conflated (owner
		/// 2026-12-17: MatCard group field listed classes).</summary>
		public string Kind { get; set; } = "class";
		public bool IsDeleted { get; set; }
		public string Status { get; set; } = "Active";
		public long DisplayOrder { get; set; }
		public string Description { get; set; } = "";
		public long LinkedCount { get; set; }
		public string? CreatedBy { get; set; }
		public string? CreatedAt { get; set; }
		public string? UpdatedBy { get; set; }
		public string? UpdatedAt { get; set; }
		public string? GeneralSpecs { get; set; }
		public string? ImagePath { get; set; }
		public byte[]? ImageData { get; set; }
		public string? ImageMime { get; set; }

		/// <summary>UI label: code - name, Western digits always.
		/// ToString returns the same label so no combo/tree/list can
		/// ever surface the internal type name.</summary>
		public string Display
		{
			get
			{
				var name = !string.IsNullOrWhiteSpace(Name) ? Name.Trim() : NameEn?.Trim() ?? "";
				var label = string.IsNullOrWhiteSpace(Code)
					? name
					: string.IsNullOrWhiteSpace(name) ? Code.Trim() : $"{Code.Trim()} - {name}";
				return LangDirSv.WesternDigits(label);
			}
		}

		public override string ToString() => Display;
	}

    /// <summary>Lightweight item row for the class tree:
    /// only what the tree shows and links by.</summary>
    public sealed record ClsMatRec(
        long Id, string Code, string Name, string? Class, string? GroupCode);

    internal sealed class MatRec
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string ShortName { get; set; } = "";
        public string SearchName { get; set; } = "";
        public string? AltCode { get; set; }
        public string? OldCode { get; set; }
        public string? SupplierCode { get; set; }
        public string? CustomerCode { get; set; }
        public string? ManufacturerCode { get; set; }
        public string? HsCode { get; set; }
        public string? Gtin { get; set; }
        public string? SkuExternal { get; set; }
        public string PosName { get; set; } = "";
        public string? GroupCode { get; set; }
        public string? Class { get; set; }
        public string? SubClass { get; set; }
        public string? Brand { get; set; }
        public string? Model { get; set; }
        public string? Color { get; set; }
        public string? SizeSpec { get; set; }
        public string? Grade { get; set; }
        public string? Class1 { get; set; }
        public string? Class2 { get; set; }
        public string? Class3 { get; set; }
        public string? Class4 { get; set; }
        public string? Class5 { get; set; }
        public string? ProductLine { get; set; }
        public string? AbcClass { get; set; }
        public string? Season { get; set; }
        public string ItemType { get; set; } = "";
        public string Status { get; set; } = "";
        public string LifecycleStatus { get; set; } = "";
        public string MakeOrBuy { get; set; } = "";
        public string StockStage { get; set; } = "";
        public bool IsStocked { get; set; }
        public bool IsPurchased { get; set; }
        public bool IsSold { get; set; }
        public bool IsProduced { get; set; }
        public bool IsService { get; set; }
        public decimal WeightNet { get; set; }
        public decimal WeightGross { get; set; }
        public string? WeightUnit { get; set; }
        public decimal Volume { get; set; }
        public string? VolumeUnit { get; set; }
        public decimal Length { get; set; }
        public decimal Width { get; set; }
        public decimal Height { get; set; }
        public string? DimUnit { get; set; }
        public decimal Area { get; set; }
        public string? AreaUnit { get; set; }
        public decimal PackQty { get; set; }
        public decimal UnitsPerParcel { get; set; }
        public string? OriginCountry { get; set; }
        public string? Manufacturer { get; set; }
        public string? BrandOwner { get; set; }
        public string? Source { get; set; }
        public int WarrantyMonths { get; set; }
        public string? CatalogueRef { get; set; }
        public string? WebUrl { get; set; }
        public string Tags { get; set; } = "";
        public string? Unit1 { get; set; }
        public decimal Unit1Factor { get; set; }
        public string? Unit1Barcode { get; set; }
        public string? Unit2 { get; set; }
        public decimal Unit2Factor { get; set; }
        public string? Unit2Barcode { get; set; }
        public string? Unit3 { get; set; }
        public decimal Unit3Factor { get; set; }
        public string? Unit3Barcode { get; set; }
        public string? Unit4 { get; set; }
        public decimal Unit4Factor { get; set; }
        public string? Unit4Barcode { get; set; }
        public string? Unit5 { get; set; }
        public decimal Unit5Factor { get; set; }
        public string? Unit5Barcode { get; set; }
        // Basic-unit marker mirror (migration 202, Man
        // 2026-12-24): "" / Sale / Purchase / Both for units
        // 1-5; units_json stays authoritative for every unit.
        public string? Unit1DefaultUse { get; set; }
        public string? Unit2DefaultUse { get; set; }
        public string? Unit3DefaultUse { get; set; }
        public string? Unit4DefaultUse { get; set; }
        public string? Unit5DefaultUse { get; set; }
        public string? DefaultUnit { get; set; }
        public string? PurchaseUnit { get; set; }
        public string? SalesUnit { get; set; }
        public string CostMethod { get; set; } = "";
        public decimal Cost { get; set; }
        public decimal StandardCost { get; set; }
        public decimal LastPurchaseCost { get; set; }
        public decimal AvgCost { get; set; }
        public string CostCurrency { get; set; } = "";
        public decimal OverheadPct { get; set; }
        public decimal LandedCost { get; set; }
        public string? LastPurchaseDate { get; set; }
        public decimal PriceWholesale { get; set; }
        public decimal PriceSpecial { get; set; }
        public decimal PriceList { get; set; }
        // Cost is a real card field (unit 1 mirror; other units
        // carry theirs in UnitsJson). Zero = not set.
        public decimal PriceCost { get; set; }
        public string PriceCurrency { get; set; } = "";
        public decimal MarginTargetPct { get; set; }
        public decimal DiscountMaxPct { get; set; }
        public bool AllowInvoiceDisc { get; set; }
        public bool PriceIncludesTax { get; set; }
        public decimal QtyOnHand { get; set; }
        public decimal MinQty { get; set; }
        public decimal MaxQty { get; set; }
        public decimal ReorderQty { get; set; }
        public decimal SafetyStock { get; set; }
        public string? DefaultWarehouse { get; set; }
        public string? ShelfBin { get; set; }
        public int LeadTimeDays { get; set; }
        public decimal LotSize { get; set; }
        public decimal OrderMultiple { get; set; }
        public decimal EconomicOrderQty { get; set; }
        public string ReplenishmentMethod { get; set; } = "";
        public bool HasExpiry { get; set; }
        public int ShelfLifeDays { get; set; }
        public int AlertBeforeExpiryDays { get; set; }
        public bool HasSerial { get; set; }
        public bool HasBatch { get; set; }
        public bool HasLot { get; set; }
        public bool TrackLocation { get; set; }
        public bool QualityCheckRequired { get; set; }
        public bool IsTaxable { get; set; }
        public decimal TaxRate { get; set; }
        public string? TaxCode { get; set; }
        public string? TaxAccount { get; set; }
        public string? TaxType { get; set; }
        public bool IsZeroRated { get; set; }
        public string? AccInventory { get; set; }
        public string? AccSales { get; set; }
        public string? AccSalesReturn { get; set; }
        public string? AccCogs { get; set; }
        public string? AccPurchase { get; set; }
        public string? AccPurchaseReturn { get; set; }
        public string? AccExpense { get; set; }
        public string? AccWip { get; set; }
        public bool AllowSale { get; set; }
        public bool AllowPurchase { get; set; }
        public bool AllowReturn { get; set; }
        public bool AllowNegative { get; set; }
        public decimal CommissionPct { get; set; }
        public decimal BonusQty { get; set; }
        public string? BonusItemCode { get; set; }
        public decimal MinSaleQty { get; set; }
        public decimal MaxSaleQty { get; set; }
        public bool SalesBlocked { get; set; }
        public string? ImagePath { get; set; }
        public byte[]? ImageData { get; set; }
        public string? ImageMime { get; set; }
        public string? ImagePath2 { get; set; }
        public string? AttachmentPath { get; set; }
        public string Description { get; set; } = "";
        public string Notes { get; set; } = "";
        public string InternalNotes { get; set; } = "";
        public string SpecSheet { get; set; } = "";
        public string LabelText { get; set; } = "";
        public string UnitsJson { get; set; } = "";
        public string PricesJson { get; set; } = "";
        public string AttributesJson { get; set; } = "";
        public string? CreatedAt { get; set; }
        public string? UpdatedAt { get; set; }
        public string? CreatedBy { get; set; }
        public string? UpdatedBy { get; set; }
        public List<MatAttrRow> Attributes { get; set; } = new();
        public List<MatBarcode> ExtraBarcodes { get; set; } = new();
        public List<MatPriceLine> PriceLines { get; set; } = new();
        public List<MatSupplier> Suppliers { get; set; } = new();
    }

    internal sealed class MatBarcode { public long Id { get; set; } public string Barcode { get; set; } = ""; public string BarcodeType { get; set; } = "EAN"; public string? UnitName { get; set; } }
    internal sealed class MatPriceLine { public long Id { get; set; } public string PriceLevel { get; set; } = ""; public decimal Price { get; set; } public string Currency { get; set; } = ""; public string? UnitName { get; set; } public string? ValidFrom { get; set; } public string? ValidTo { get; set; } }
    internal sealed class MatSupplier { public long Id { get; set; } public string SupplierCode { get; set; } = ""; public string? SupplierItemCode { get; set; } public int LeadTimeDays { get; set; } public decimal MinOrderQty { get; set; } public bool IsPreferred { get; set; } }


    internal sealed record MatLookupRec(
        long Id, string Code, string Name, string ShortName,
        string SearchName, string AltCode, string Gtin, string SupplierCode);

    public static void EnsureSchema()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("No connection to the current company database.");
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'items';"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'items';";
        if (Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException("items schema is missing. Apply the provider migrations under dba/mig.");
    }

    public sealed class StockRec
    {
        public long ItemId { get; init; }
        public string Code { get; init; } = "";
        public string Name { get; init; } = "";
        public string NameEn { get; init; } = "";
        public string Unit { get; init; } = "";
        public decimal Quantity { get; init; }
        public decimal AverageCost { get; init; }
        public string ClassCode { get; init; } = "";
        public decimal LiveQuantity { get; init; }
        public string UnitsJson { get; init; } = "";
        public string GroupCode { get; init; } = "";
        public string Barcode { get; init; } = "";
        public decimal MinQty { get; init; }
        public decimal MaxQty { get; init; }
        public decimal ReorderQty { get; init; }
        public string ShelfBin { get; init; } = "";
    }

    // Imported/legacy rows may carry numbers as text (or blanks);
    // a count window must open and show the row, not die on
    // Convert.ToDecimal (INV-CNT-002 on the owner's run).
    internal static decimal SafeDecimal(object? value)
    {
        if (value is null or DBNull) return 0m;
        if (value is decimal d) return d;
        return decimal.TryParse(
            Convert.ToString(value, CultureInfo.InvariantCulture),
            NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : 0m;
    }

    internal static long SafeLong(object? value)
    {
        if (value is null or DBNull) return 0L;
        if (value is long l) return l;
        return long.TryParse(
            Convert.ToString(value, CultureInfo.InvariantCulture),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : 0L;
    }

    internal static bool SafeBool(object? value)
    {
        if (value is null or DBNull) return false;
        if (value is bool b) return b;
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
        return text is "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>THE unlimited unit list of a item (owner
    /// 2026-12-18: units are unlimited, 20+ on one item).
    /// units_json is authoritative; the legacy unit1..unit5
    /// columns are only a fallback for rows never saved through
    /// the card. Every chooser/conversion/barcode consumer must
    /// use this, never the five legacy columns directly.</summary>
    public static List<MatUnitRow> UnitsOf(MatRec item)
    {
        if (!string.IsNullOrWhiteSpace(item.UnitsJson))
        {
            try
            {
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<MatUnitRow>>(item.UnitsJson);
                if (rows is { Count: > 0 })
                {
                    var units = rows
                        .Where(r => !string.IsNullOrWhiteSpace(r.UnitName))
                        .ToList();
                    // The unit1..unit5 columns mirror the first
                    // five units_json rows, and narrow writes
                    // (SaveBarcode) update the mirror. A blank
                    // barcode in units_json must never hide the
                    // barcode the mirror carries — owner defect
                    // 2026-12-26: barcode generation showed only
                    // the first item's barcode and counted the
                    // rest missing although every card had one.
                    var mirrors = new[]
                    {
                        (item.Unit1Barcode, item.Unit1DefaultUse),
                        (item.Unit2Barcode, item.Unit2DefaultUse),
                        (item.Unit3Barcode, item.Unit3DefaultUse),
                        (item.Unit4Barcode, item.Unit4DefaultUse),
                        (item.Unit5Barcode, item.Unit5DefaultUse)
                    };
                    for (var i = 0; i < units.Count && i < mirrors.Length; i++)
                    {
                        if (string.IsNullOrWhiteSpace(units[i].Barcode)
                            && !string.IsNullOrWhiteSpace(mirrors[i].Item1))
                            units[i].Barcode = mirrors[i].Item1!.Trim();
                        if (string.IsNullOrWhiteSpace(units[i].DefaultUse)
                            && !string.IsNullOrWhiteSpace(mirrors[i].Item2))
                            units[i].DefaultUse = mirrors[i].Item2!;
                    }
                    return units;
                }
            }
            catch (System.Text.Json.JsonException ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.InventoryOperationFailed, ex, "MatRepo.UnitsOf");
            }
        }
        var legacy = new List<MatUnitRow>();
        void Add(string? name, decimal factor, string? barcode, string? defaultUse)
        {
            if (!string.IsNullOrWhiteSpace(name))
                legacy.Add(new MatUnitRow
                {
                    LineNo = legacy.Count + 1,
                    UnitName = name.Trim(),
                    Factor = factor > 0 ? factor : null,
                    Barcode = barcode ?? string.Empty,
                    DefaultUse = defaultUse ?? string.Empty
                });
        }
        Add(item.Unit1, item.Unit1Factor, item.Unit1Barcode, item.Unit1DefaultUse);
        Add(item.Unit2, item.Unit2Factor, item.Unit2Barcode, item.Unit2DefaultUse);
        Add(item.Unit3, item.Unit3Factor, item.Unit3Barcode, item.Unit3DefaultUse);
        Add(item.Unit4, item.Unit4Factor, item.Unit4Barcode, item.Unit4DefaultUse);
        Add(item.Unit5, item.Unit5Factor, item.Unit5Barcode, item.Unit5DefaultUse);
        return legacy;
    }

    /// <summary>The Phenix basic unit marked on the card for
    /// one side (Man 2026-12-24): sales/POS take the Sale or
    /// Both unit, purchases the Purchase or Both unit. Null
    /// when nothing is marked — callers keep the existing
    /// sales/purchase/default-unit fallback. Priority only:
    /// every unit remains selectable on both sides.</summary>
    public static string? MarkedUnit(MatRec item, bool salesSide)
        => MatUnitRow.MarkedDefaultUnit(UnitsOf(item), salesSide);

    public static string FirstUnitBarcode(MatRec item)
        => UnitsOf(item)
            .Select(u => u.Barcode)
            .FirstOrDefault(b => !string.IsNullOrWhiteSpace(b)) ?? string.Empty;

    /// <summary>Latest posted sale price per item (Man 2026-12-24:
    /// replaces the deleted distributor price; history-derived,
    /// never typed).</summary>
    public static Dictionary<long, decimal> LastCustomerSalePrices()
    {
        var result = new Dictionary<long, decimal>();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return result;
        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0";
        command.CommandText = $"""
            SELECT l.item_id, l.unit_price
            FROM sales_document_lines l
            JOIN sales_documents d ON d.doc_id = l.doc_id
            WHERE d.company_id = $company AND d.is_deleted = {notDeleted}
              AND d.status = 'Posted' AND d.doc_kind IN ('SAL', 'POS')
              AND l.unit_price > 0
            ORDER BY d.doc_date DESC, d.doc_id DESC
            """;
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (!result.ContainsKey(id))
                result[id] = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        }
        return result;
    }

    public static List<StockRec> LoadStockRows(long warehouseId)
        => LoadStockRows(warehouseId, null);

    /// <summary>Stock rows for counting. When asOf is given, Quantity
    /// is the book quantity at the end of that day (live balance
    /// minus movements after it); LiveQuantity always carries the
    /// current balance so posting can apply the counted difference
    /// to live stock. Service/non-stock/deleted items never
    /// appear; NULL stocked/service flags (legacy/imported rows)
    /// count as stocked/not-service, matching StkPost.</summary>
    public static List<StockRec> LoadStockRows(long warehouseId, DateTime? asOf)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(warehouseId);

        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("No connection to the current company database.");

        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.item_id, m.code,
                   COALESCE(NULLIF(m.name,''), NULLIF(m.short_name,''), m.code),
                   COALESCE(m.short_name, ''),
                   COALESCE(NULLIF(m.default_unit,''), m.unit1, ''),
                   COALESCE(s.available_qty, m.qty_on_hand, 0)
                     - COALESCE((SELECT SUM(COALESCE(mv.qty_in, 0) - COALESCE(mv.qty_out, 0))
                                 FROM item_stock_movements mv
                                 WHERE mv.company_id = m.company_id
                                   AND mv.item_id = m.item_id
                                   AND mv.warehouse_id = $warehouse
                                   AND CAST(mv.is_deleted AS TEXT) IN ('0', 'false')
                                   AND mv.movement_date >= $asOfEx), 0),
                   COALESCE(s.average_cost, m.avg_cost, m.cost, 0),
                   COALESCE(m.class_code, ''),
                   COALESCE(s.available_qty, m.qty_on_hand, 0),
                   COALESCE(m.units_json, ''),
                   COALESCE(m.group_code, ''),
                   COALESCE(NULLIF(m.gtin, ''), ''),
                   COALESCE(m.min_qty, 0), COALESCE(m.max_qty, 0),
                   COALESCE(m.reorder_qty, 0), COALESCE(m.shelf_bin, '')
            FROM items m
            LEFT JOIN item_stock_balances s
              ON s.company_id = m.company_id
             AND s.item_id = m.item_id
             AND s.warehouse_id = $warehouse
             AND CAST(s.is_deleted AS TEXT) IN ('0', 'false')
            WHERE m.company_id = $company
              AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
              AND (m.is_stocked IS NULL
                   OR CAST(m.is_stocked AS TEXT) IN ('1', 'true', 'True'))
              AND (m.is_service IS NULL
                   OR CAST(m.is_service AS TEXT) IN ('0', 'false', 'False'))
              AND LOWER(COALESCE(m.item_type, '')) NOT IN ('service', 'nonstock', 'non-stock', 'non_stock')
            ORDER BY m.code;
            """;
        if (DatabaseRuntime.IsPostgreSql())
        {
            command.CommandText = command.CommandText
                .Replace("CAST(s.is_deleted AS TEXT) IN ('0', 'false')", "s.is_deleted = FALSE", StringComparison.Ordinal)
                .Replace("CAST(m.is_deleted AS TEXT) IN ('0', 'false')", "m.is_deleted = FALSE", StringComparison.Ordinal)
                .Replace("CAST(mv.is_deleted AS TEXT) IN ('0', 'false')", "mv.is_deleted = FALSE", StringComparison.Ordinal);
        }
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        Add(command, "$warehouse", warehouseId);
        Add(command, "$asOfEx", asOf is DateTime day
            ? day.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "9999-12-31");

        using var reader = command.ExecuteReader();
        var rows = new List<StockRec>();
        while (reader.Read())
        {
            rows.Add(new StockRec
            {
                ItemId = SafeLong(reader.GetValue(0)),
                Code = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                Name = Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                NameEn = Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "",
                Unit = Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? "",
                Quantity = SafeDecimal(reader.GetValue(5)),
                AverageCost = SafeDecimal(reader.GetValue(6)),
                ClassCode = Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture) ?? "",
                LiveQuantity = SafeDecimal(reader.GetValue(8)),
                UnitsJson = Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture) ?? "",
                GroupCode = Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture) ?? "",
                Barcode = Convert.ToString(reader.GetValue(11), CultureInfo.InvariantCulture) ?? "",
                MinQty = SafeDecimal(reader.GetValue(12)),
                MaxQty = SafeDecimal(reader.GetValue(13)),
                ReorderQty = SafeDecimal(reader.GetValue(14)),
                ShelfBin = Convert.ToString(reader.GetValue(15), CultureInfo.InvariantCulture) ?? ""
            });
        }
        return rows;
    }

    /// <summary>
    /// Searches only the current company's live item rows and returns
    /// a small lookup projection. Full item data is loaded only after
    /// the user selects a result.
    /// </summary>
    public static List<MatLookupRec> SearchLookup(string query, int limit = 8)
    {
        var tokens = SrchTok.Tokens(query);
        var normalized = string.Join(" ", tokens);
        if (normalized.Length == 0)
            return new();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return new();

        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();

        static string SearchColumn(string column)
        {
            var expression = $"LOWER(COALESCE({column}, ''))";
            var alef = '\u0627';
            foreach (var variant in new[] { '\u0622', '\u0623', '\u0625', '\u0671' })
                expression = $"REPLACE({expression}, '{variant}', '{alef}')";
            expression = $"REPLACE({expression}, '\u0649', '\u064A')";
            for (var mark = '\u064B'; mark <= '\u065F'; mark++)
                expression = $"REPLACE({expression}, '{mark}', '')";
            return $"REPLACE(REPLACE({expression}, '\u0670', ''), '\u0640', '')";
        }

        var columns = new[]
        {
            "code", "name", "short_name", "search_name", "alt_code", "old_code",
            "supplier_code", "customer_code", "manufacturer_code", "hs_code",
            "gtin", "sku_external", "pos_name", "group_code", "class_code",
            "sub_class", "brand", "model", "color", "size_spec", "grade",
            "class1", "class2", "class3", "class4", "class5", "product_line",
            "abc_class", "season", "item_type", "manufacturer", "brand_owner",
            "catalogue_ref", "tags", "unit1_barcode", "unit2_barcode",
            "unit3_barcode", "unit4_barcode", "unit5_barcode"
        };
        // Multi-part search: every typed part must match some
        // column, in any order ("عما 160 30" finds the 160*30 item).
        var predicates = string.Join(" AND ", tokens.Select((_, i) =>
            "(" + string.Join(" OR ", columns.Select(column =>
                $"{SearchColumn(column)} LIKE $query{i} ESCAPE '\\'")) + ")"));
        command.CommandText = $"""
            SELECT item_id, code, name, short_name, search_name, alt_code, gtin, supplier_code
            FROM items
            WHERE company_id=$company AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false')) AND ({predicates})
            ORDER BY CASE
                WHEN {SearchColumn("code")}=$exact THEN 0
                WHEN {SearchColumn("code")} LIKE $prefix THEN 1
                WHEN {SearchColumn("name")} LIKE $prefix THEN 2
                ELSE 3 END,
                code
            LIMIT $limit;
            """;
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        for (var i = 0; i < tokens.Count; i++)
            Add(command, $"$query{i}", $"%{SrchTok.EscapeLike(tokens[i])}%");
        Add(command, "$exact", tokens.Count == 1 ? tokens[0] : normalized);
        Add(command, "$prefix", $"{tokens[0]}%");
        Add(command, "$limit", Math.Clamp(limit, 1, 50));

        var rows = new List<MatLookupRec>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new MatLookupRec(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture) ?? string.Empty));
        }
        return rows;
    }

    /// <summary>Live stock balance per item (all warehouses,
    /// available quantity) for search windows that show balance
    /// beside price (POS layout 2026-12-17). One grouped query;
    /// service/non-stock items simply have no row.</summary>
    public static Dictionary<long, decimal> StockBalanceMap()
    {
        var result = new Dictionary<long, decimal>();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return result;
        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT item_id, COALESCE(SUM(available_qty), 0)
            FROM item_stock_balances
            WHERE company_id = $company
              AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))
            GROUP BY item_id;
            """;
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result[Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                reader.IsDBNull(1) ? 0m : Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        return result;
    }

    public static List<MatRec> LoadAll()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return new();
        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT item_id, code, name, short_name, search_name, alt_code, old_code, supplier_code, customer_code, manufacturer_code, hs_code, gtin, sku_external, pos_name, group_code, class_code, sub_class, brand, model, color, size_spec, grade, class1, class2, class3, class4, class5, product_line, abc_class, season, item_type, status, lifecycle_status, make_or_buy, stock_stage, is_stocked, is_purchased, is_sold, is_produced, is_service, weight_net, weight_gross, weight_unit, volume, volume_unit, length, width, height, dim_unit, area, area_unit, pack_qty, units_per_parcel, origin_country, manufacturer, brand_owner, source, warranty_months, catalogue_ref, web_url, tags, unit1, unit1_factor, unit1_barcode, unit2, unit2_factor, unit2_barcode, unit3, unit3_factor, unit3_barcode, unit4, unit4_factor, unit4_barcode, unit5, unit5_factor, unit5_barcode, default_unit, purchase_unit, sales_unit, cost_method, cost, standard_cost, last_purchase_cost, avg_cost, cost_currency, overhead_pct, landed_cost, last_purchase_date, price_wholesale, price_special, price_list, price_currency, margin_target_pct, discount_max_pct, allow_invoice_disc, price_includes_tax, qty_on_hand, min_qty, max_qty, reorder_qty, safety_stock, default_warehouse, shelf_bin, lead_time_days, lot_size, order_multiple, economic_order_qty, replenishment_method, has_expiry, shelf_life_days, alert_before_expiry_days, has_serial, has_batch, has_lot, track_location, quality_check_required, is_taxable, tax_rate, tax_code, tax_account, tax_type, is_zero_rated, acc_inventory, acc_sales, acc_sales_return, acc_cogs, acc_purchase, acc_purchase_return, acc_expense, acc_wip, allow_sale, allow_purchase, allow_return, allow_negative, commission_pct, bonus_qty, bonus_item_code, min_sale_qty, max_sale_qty, sales_blocked, image_path, image_path2, attachment_path, description, notes, internal_notes, spec_sheet, label_text, units_json, prices_json, attributes_json, is_deleted, created_at, updated_at, created_by, updated_by, price_cost, unit1_default_use, unit2_default_use, unit3_default_use, unit4_default_use, unit5_default_use FROM items WHERE company_id=$company AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false')) ORDER BY code";
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        using var reader = command.ExecuteReader();
        var result = new List<MatRec>();
        while (reader.Read()) result.Add(Map(reader));
        return result;
    }

    /// <summary>Narrow barcode save (owner defect 2026-12-16:
    /// barcode generation "save fails but says saved"). The old
    /// path re-saved the WHOLE item card, so unrelated card
    /// validation (GL accounts, duplicate names, children) failed
    /// the barcode write. This updates only unit1_barcode (and
    /// optionally the retail price), then reads it back: true only
    /// when the stored value matches what was asked.</summary>
    public static bool SaveBarcode(long itemId, string? barcode, decimal? priceSale = null)
    {
        RequireCardPermission(PermCat.Inventory.ItemUpdate, PermCat.Inventory.BarcodeGenerate);
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return false;
        EnsureSchema();
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        // units_json is authoritative for the unit list, so the
        // first unit's barcode (and sale price) inside it must
        // move with the unit1_barcode/price_list mirrors in the
        // same transaction; updating the mirror alone left a
        // stale blank in units_json that hid the saved barcode
        // on reopen (owner defect 2026-12-26).
        string? unitsJson = null;
        using (var readUnits = connection.CreateCommand())
        {
            readUnits.Transaction = tx;
            readUnits.CommandText = "SELECT units_json FROM items WHERE company_id=$company AND item_id=$id";
            Add(readUnits, "$company", AppState.CurrentCompanyCode ?? string.Empty);
            Add(readUnits, "$id", itemId);
            var storedUnits = readUnits.ExecuteScalar();
            var unitsText = storedUnits is null or DBNull
                ? string.Empty
                : Convert.ToString(storedUnits, CultureInfo.InvariantCulture) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(unitsText))
            {
                try
                {
                    var units = System.Text.Json.JsonSerializer
                        .Deserialize<List<MatUnitRow>>(unitsText);
                    if (units is { Count: > 0 })
                    {
                        units[0].Barcode = string.IsNullOrWhiteSpace(barcode)
                            ? string.Empty : barcode.Trim();
                        if (priceSale is not null)
                            units[0].PriceSale = priceSale.Value;
                        unitsJson = System.Text.Json.JsonSerializer.Serialize(units);
                    }
                }
                catch (System.Text.Json.JsonException ex)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.InventoryOperationFailed, ex, "MatRepo.SaveBarcode.UnitsJson");
                }
            }
        }
        using (var update = connection.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = priceSale is null
                ? "UPDATE items SET unit1_barcode=$barcode, units_json=COALESCE(CAST($units_json AS TEXT), units_json), updated_by=$user, updated_at=CURRENT_TIMESTAMP WHERE company_id=$company AND item_id=$id AND CAST(is_deleted AS TEXT) IN ('0','false')"
                : "UPDATE items SET unit1_barcode=$barcode, price_list=$price, units_json=COALESCE(CAST($units_json AS TEXT), units_json), updated_by=$user, updated_at=CURRENT_TIMESTAMP WHERE company_id=$company AND item_id=$id AND CAST(is_deleted AS TEXT) IN ('0','false')";
            if (DatabaseRuntime.IsPostgreSql())
                update.CommandText = update.CommandText.Replace(
                    "CAST(is_deleted AS TEXT) IN ('0','false')", "is_deleted = FALSE", StringComparison.Ordinal);
            Add(update, "$barcode", string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim());
            Add(update, "$units_json", unitsJson);
            if (priceSale is not null) Add(update, "$price", priceSale.Value);
            Add(update, "$user", AppState.CurrentUser?.Username ?? string.Empty);
            Add(update, "$company", AppState.CurrentCompanyCode ?? string.Empty);
            Add(update, "$id", itemId);
            if (update.ExecuteNonQuery() != 1)
                return false;
        }
        using var read = connection.CreateCommand();
        read.Transaction = tx;
        read.CommandText = "SELECT unit1_barcode FROM items WHERE company_id=$company AND item_id=$id";
        Add(read, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        Add(read, "$id", itemId);
        var stored = read.ExecuteScalar();
        var storedText = stored is null or DBNull ? null : Convert.ToString(stored, CultureInfo.InvariantCulture);
        var wanted = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();
        if (!string.Equals(storedText, wanted, StringComparison.Ordinal))
            return false;
        tx.Commit();
        return true;
    }

    /// <summary>One stock serial for the serial-number editor
    /// (Inventory &gt; Edit serial number).</summary>
    public sealed record SerialRec(
        long SerialId, long ItemId, string SerialNo,
        string ItemCode, string ItemName,
        string Status, string Warehouse);

    /// <summary>All live stock serials of the current company,
    /// newest first. The ribbon serial editor used to open an
    /// empty picker because nothing ever loaded this data
    /// (owner defect 2026-12-16).</summary>
    public static List<SerialRec> LoadSerials()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return new();
        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT s.serial_id, s.item_id, s.serial_no, " +
            "COALESCE(m.code,''), COALESCE(m.name,''), COALESCE(s.status,''), " +
            "COALESCE(CAST(w.warehouse_code AS TEXT), CAST(s.current_warehouse_id AS TEXT), '') " +
            "FROM stock_serials s " +
            "LEFT JOIN items m ON m.company_id=s.company_id AND m.item_id=s.item_id " +
            "LEFT JOIN warehouses w ON w.company_id=s.company_id AND w.warehouse_id=s.current_warehouse_id " +
            "WHERE s.company_id=$company AND CAST(s.is_deleted AS TEXT) IN ('0','false') " +
            "ORDER BY s.serial_id DESC";
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        using var reader = command.ExecuteReader();
        var result = new List<SerialRec>();
        while (reader.Read())
        {
            string Text(int i) => reader.IsDBNull(i)
                ? string.Empty
                : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;
            result.Add(new SerialRec(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                Text(2), Text(3), Text(4), Text(5), Text(6)));
        }
        return result;
    }

    /// <summary>Renames one stock serial. Returns false when the
    /// new number is empty or already used by another serial of
    /// the same item (the UNIQUE(company, item, serial)
    /// rule), true after the persisted update.</summary>
    public static bool RenameSerial(long serialId, string newSerialNo)
    {
        var value = (newSerialNo ?? string.Empty).Trim();
        if (value.Length == 0)
            return false;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return false;
        EnsureSchema();
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        long itemId;
        using (var find = connection.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText =
                "SELECT item_id FROM stock_serials WHERE company_id=$company " +
                "AND serial_id=$id AND CAST(is_deleted AS TEXT) IN ('0','false')";
            Add(find, "$company", AppState.CurrentCompanyCode ?? string.Empty);
            Add(find, "$id", serialId);
            var found = find.ExecuteScalar();
            if (found is null or DBNull)
                return false;
            itemId = Convert.ToInt64(found, CultureInfo.InvariantCulture);
        }
        using (var dup = connection.CreateCommand())
        {
            dup.Transaction = tx;
            dup.CommandText =
                "SELECT COUNT(1) FROM stock_serials WHERE company_id=$company " +
                "AND item_id=$item AND serial_no=$serial AND serial_id<>$id " +
                "AND CAST(is_deleted AS TEXT) IN ('0','false')";
            Add(dup, "$company", AppState.CurrentCompanyCode ?? string.Empty);
            Add(dup, "$item", itemId);
            Add(dup, "$serial", value);
            Add(dup, "$id", serialId);
            if (Convert.ToInt64(dup.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                return false;
        }
        using var update = connection.CreateCommand();
        update.Transaction = tx;
        update.CommandText =
            "UPDATE stock_serials SET serial_no=$serial, updated_by=$user " +
            "WHERE company_id=$company AND serial_id=$id";
        Add(update, "$serial", value);
        Add(update, "$user", AppState.CurrentUser?.Username ?? string.Empty);
        Add(update, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        Add(update, "$id", serialId);
        var changed = update.ExecuteNonQuery();
        tx.Commit();
        return changed == 1;
    }

    /// <summary>Manual serial lifecycle transition (Reserved /
    /// Quarantine / Scrapped / back to InStock) through the canonical
    /// BatchSerialService state machine: held serials cannot issue,
    /// Delivered/Consumed are movement-only, Scrapped is terminal.
    /// Throws the numbered AppError (INV-6007) on an illegal
    /// transition. The caller enforces the stock-adjust permission.</summary>
    public static string TransitionSerial(long serialId, string targetStatus)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("No company database is open.");
        EnsureSchema();
        var pg = DatabaseRuntime.IsPostgreSql();
        var service = new BatchSerialService(
            pg ? "PostgreSQL" : "SQLite",
            pg ? cs : DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        return service.TransitionSerial(
            AppState.CurrentCompanyCode ?? string.Empty, serialId, targetStatus,
            AppState.CurrentUser?.Username ?? string.Empty);
    }

    /// <summary>
    /// Items for the class card tree, current company only.
    /// Class (set on the item card) is the tree parent;
    /// GroupCode is the fallback for older records. The caller
    /// sorts classes and items ascending.
    /// </summary>
    public static List<ClsMatRec> LoadClassItems()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return new();
        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT item_id, code, name, class_code, group_code FROM items " +
            "WHERE company_id=$company AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))";
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        using var reader = command.ExecuteReader();
        var result = new List<ClsMatRec>();
        while (reader.Read())
        {
            string? Text(int i) => reader.IsDBNull(i)
                ? null
                : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
            result.Add(new ClsMatRec(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Text(1) ?? string.Empty,
                Text(2) ?? string.Empty,
                Text(3),
                Text(4)));
        }
        return result;
    }

    public static MatRec? LoadById(long id, bool includeChildren = true)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return null;
        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT item_id, code, name, short_name, search_name, alt_code, old_code, supplier_code, customer_code, manufacturer_code, hs_code, gtin, sku_external, pos_name, group_code, class_code, sub_class, brand, model, color, size_spec, grade, class1, class2, class3, class4, class5, product_line, abc_class, season, item_type, status, lifecycle_status, make_or_buy, stock_stage, is_stocked, is_purchased, is_sold, is_produced, is_service, weight_net, weight_gross, weight_unit, volume, volume_unit, length, width, height, dim_unit, area, area_unit, pack_qty, units_per_parcel, origin_country, manufacturer, brand_owner, source, warranty_months, catalogue_ref, web_url, tags, unit1, unit1_factor, unit1_barcode, unit2, unit2_factor, unit2_barcode, unit3, unit3_factor, unit3_barcode, unit4, unit4_factor, unit4_barcode, unit5, unit5_factor, unit5_barcode, default_unit, purchase_unit, sales_unit, cost_method, cost, standard_cost, last_purchase_cost, avg_cost, cost_currency, overhead_pct, landed_cost, last_purchase_date, price_wholesale, price_special, price_list, price_currency, margin_target_pct, discount_max_pct, allow_invoice_disc, price_includes_tax, qty_on_hand, min_qty, max_qty, reorder_qty, safety_stock, default_warehouse, shelf_bin, lead_time_days, lot_size, order_multiple, economic_order_qty, replenishment_method, has_expiry, shelf_life_days, alert_before_expiry_days, has_serial, has_batch, has_lot, track_location, quality_check_required, is_taxable, tax_rate, tax_code, tax_account, tax_type, is_zero_rated, acc_inventory, acc_sales, acc_sales_return, acc_cogs, acc_purchase, acc_purchase_return, acc_expense, acc_wip, allow_sale, allow_purchase, allow_return, allow_negative, commission_pct, bonus_qty, bonus_item_code, min_sale_qty, max_sale_qty, sales_blocked, image_path, image_path2, attachment_path, description, notes, internal_notes, spec_sheet, label_text, units_json, prices_json, attributes_json, is_deleted, created_at, updated_at, created_by, updated_by, price_cost, unit1_default_use, unit2_default_use, unit3_default_use, unit4_default_use, unit5_default_use, image_data, image_mime FROM items WHERE company_id=$company AND item_id=$id AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))";
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        Add(command, "$id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var rec = Map(reader);
        reader.Close();
        if (includeChildren) LoadChildren(connection, rec);
        return rec;
    }

    public static bool CodeExists(string code, long? excludeId = null)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return false;
        EnsureSchema();
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = excludeId is null
            ? "SELECT COUNT(1) FROM items WHERE company_id=$company AND code=$code AND is_deleted=FALSE"
            : "SELECT COUNT(1) FROM items WHERE company_id=$company AND code=$code AND item_id<>$id AND is_deleted=FALSE";
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        Add(command, "$code", code.Trim());
        if (excludeId is not null) Add(command, "$id", excludeId.Value);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    // Compatibility allocator for callers that explicitly reserve a code.
    public static string NextCode(string? groupPrefix = null)
    {
        var prefix = groupPrefix ?? string.Empty;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) throw new InvalidOperationException("No connection to the current company database.");
        EnsureSchema();
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        using var connection = Open(cs);
        using var transaction = connection is SqliteConnection sqliteConnection
            ? sqliteConnection.BeginTransaction(deferred: false)
            : connection.BeginTransaction();
        var code = AllocateCode(connection, transaction, company, prefix);
        transaction.Commit();
        return code;
    }

    // Non-consuming preview for data-entry forms. The value is only a hint;
    // Save allocates under the write transaction and may advance it if another
    // user saves the same preview first.
    public static string PreviewCode(string? groupPrefix = null)
        => PreviewCodeCore(groupPrefix ?? string.Empty, null);

    public static string PreviewCodeForClass(string classCode)
    {
        var prefix = classCode?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(prefix))
            return PreviewCode();
        return PreviewCodeCore(prefix, prefix);
    }

    /// <summary>Class numbering scheme (owner 2026-12-18): a item
    /// numbered according to its parent class carries the class code
    /// followed by a numeric sequence (class 10 -> 100001). Anything
    /// else is a "random" number relative to that class and triggers
    /// the renumber question when the item is added to the class.
    /// Pure seam for tests.</summary>
    public static bool CodeFollowsClassScheme(string? code, string? classCode)
    {
        var c = code?.Trim() ?? string.Empty;
        var prefix = classCode?.Trim() ?? string.Empty;
        if (c.Length <= prefix.Length || prefix.Length == 0)
            return false;
        if (!c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        return c[prefix.Length..].All(char.IsDigit);
    }

    /// <summary>Next number under the parent class for renumbering an
    /// existing item: the class preview, advanced past any code
    /// another item already holds (the preview seed scans only
    /// the class's own items, so a same-shaped code filed under
    /// another class must not collide on save).</summary>
    public static string PreviewRenumberForClass(string classCode, long? excludeId = null)
    {
        var prefix = classCode?.Trim() ?? string.Empty;
        var candidate = PreviewCodeForClass(prefix);
        while (CodeExists(candidate, excludeId))
        {
            var suffix = candidate[prefix.Length..];
            if (!long.TryParse(suffix, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var value)
                || value == long.MaxValue)
                throw new InvalidOperationException(
                    "No free item number remains under class " + prefix + ".");
            candidate = prefix + (value + 1).ToString(
                "D" + suffix.Length.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture);
        }
        return candidate;
    }

    private static string PreviewCodeCore(string prefix, string? classCode)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) throw new InvalidOperationException("No connection to the current company database.");
        EnsureSchema();
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        using var connection = Open(cs);
        using var transaction = connection is SqliteConnection sqliteConnection
            ? sqliteConnection.BeginTransaction(deferred: false)
            : connection.BeginTransaction();
        var (seed, width) = ReadCodeSeed(connection, transaction, company, prefix, classCode);
        var current = SequenceAllocator.PeekMax(connection, transaction, company, $"MAT:{prefix}");
        transaction.Commit();
        var next = checked(Math.Max(seed, current) + 1);
        return prefix + next.ToString("D" + width.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    /// <summary>Next numeric barcode after the highest numeric
    /// unit barcode in the company (Options -> Display: card
    /// barcode increment after add).</summary>
    public static string NextNumericBarcode()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return string.Empty;
        EnsureSchema();
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        using var connection = Open(cs);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT unit1_barcode, unit2_barcode, unit3_barcode, unit4_barcode, unit5_barcode
            FROM items WHERE company_id=$company AND is_deleted=FALSE;
            """;
        Add(command, "$company", company);
        long max = 0;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            for (var i = 0; i < 5; i++)
            {
                if (reader.IsDBNull(i)) continue;
                var value = reader.GetValue(i)?.ToString()?.Trim() ?? string.Empty;
                if (value.Length > 0 && value.All(char.IsDigit)
                    && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    && parsed > max)
                    max = parsed;
            }
        }
        return (max + 1).ToString(CultureInfo.InvariantCulture);
    }

    private static (long Seed, int Width) ReadCodeSeed(
        DbConnection connection, DbTransaction transaction, string company, string prefix,
        string? classCode = null)
    {
        long seed = 0;
        var width = 4;
        using var scan = connection.CreateCommand();
        scan.Transaction = transaction;
        scan.CommandText = classCode is null
            ? "SELECT code FROM items WHERE company_id=$company AND code LIKE $p"
            : "SELECT code FROM items WHERE company_id=$company AND class_code=$class_code AND code LIKE $p";
        Add(scan, "$company", company);
        Add(scan, "$p", prefix + "%");
        if (classCode is not null) Add(scan, "$class_code", classCode);
        using var reader = scan.ExecuteReader();
        while (reader.Read())
        {
            var code = reader.GetString(0);
            if (!code.StartsWith(prefix, StringComparison.Ordinal)) continue;
            // A class code is itself a prefix (for example CAT-10),
            // so only the digits after that exact prefix form the sequence.
            // Parsing the entire trailing digit run would read CAT-100001 as
            // 100001 instead of 0001 and cause the next allocation to jump.
            string numericSuffix;
            if (classCode is not null)
            {
                if (code.Length <= classCode.Length) continue;
                numericSuffix = code[classCode.Length..];
                if (numericSuffix.Length == 0 || !numericSuffix.All(char.IsDigit)) continue;
            }
            else
            {
                var i = code.Length - 1;
                while (i >= 0 && char.IsDigit(code[i])) i--;
                if (i >= code.Length - 1) continue;
                numericSuffix = code[(i + 1)..];
            }

            if (long.TryParse(numericSuffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                seed = Math.Max(seed, value);
                width = Math.Max(width, numericSuffix.Length);
            }
        }
        return (seed, width);
    }

    private static string AllocateCode(
        DbConnection connection, DbTransaction transaction, string company, string prefix,
        string? classCode = null)
    {
        var (seed, width) = ReadCodeSeed(connection, transaction, company, prefix, classCode);
        var allocated = SequenceAllocator.Allocate(
            connection, transaction, DatabaseRuntime.IsPostgreSql(), company, $"MAT:{prefix}", 0, seed);
        return prefix + allocated.ToString("D" + width.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    private static void SyncItemGroupMembership(
        DbConnection connection, DbTransaction transaction, MatRec value,
        string? previousGroupCode = null)
    {
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        var groupCode = value.GroupCode?.Trim();
        previousGroupCode = previousGroupCode?.Trim();
        long? groupId = null;
        string? groupStatus = null;

        if (!string.IsNullOrWhiteSpace(groupCode))
        {
            // is_deleted is INTEGER in both provider schemas. Keep this
            // predicate provider-neutral; INTEGER = FALSE is invalid in PostgreSQL.
            using var lookup = connection.CreateCommand();
            lookup.Transaction = transaction;
            lookup.CommandText = """
                SELECT group_id, status
                FROM item_groups
                WHERE company_id = $company
                  AND group_code = $groupCode
                  AND kind = 'itemsGroup'
                  AND COALESCE(is_deleted, 0) = 0
                ORDER BY group_id;
                """;
            Add(lookup, "$company", company);
            Add(lookup, "$groupCode", groupCode);
            using var reader = lookup.ExecuteReader();
            if (reader.Read())
            {
                groupId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                groupStatus = reader.IsDBNull(1) ? "Active" : reader.GetValue(1)?.ToString();
            }
            if (reader.Read())
                throw new InvalidOperationException(
                    $"More than one active items group uses code '{groupCode}'. Resolve the duplicate group codes before assigning this item.");
            if (!groupId.HasValue)
                throw new InvalidOperationException("The selected items group no longer exists or has been deleted.");
            if (!string.Equals(groupStatus, "Active", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(previousGroupCode, groupCode, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("An inactive items group cannot be newly assigned.");
        }

        if (string.IsNullOrWhiteSpace(groupCode))
        {
            // An empty group field explicitly means the item is ungrouped.
            using var clear = connection.CreateCommand();
            clear.Transaction = transaction;
            clear.CommandText = """
                DELETE FROM item_group_items
                WHERE company_id = $company AND item_id = $item;
                """;
            Add(clear, "$company", company);
            Add(clear, "$item", value.Id);
            clear.ExecuteNonQuery();
            return;
        }

        // The card owns one primary group. Remove only the previous primary
        // membership on change; memberships managed through MatGroupWin remain.
        if (!string.IsNullOrWhiteSpace(previousGroupCode)
            && !string.Equals(previousGroupCode, groupCode, StringComparison.OrdinalIgnoreCase))
        {
            using var removePrevious = connection.CreateCommand();
            removePrevious.Transaction = transaction;
            removePrevious.CommandText = """
                DELETE FROM item_group_items
                WHERE company_id = $company
                  AND item_id = $item
                  AND group_id IN (
                      SELECT group_id FROM item_groups
                      WHERE company_id = $company AND group_code = $previousGroup
                  );
                """;
            Add(removePrevious, "$company", company);
            Add(removePrevious, "$item", value.Id);
            Add(removePrevious, "$previousGroup", previousGroupCode);
            removePrevious.ExecuteNonQuery();
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO item_group_items
                (company_id, group_id, item_id, created_at, created_by)
            SELECT $company, $group, $item, CURRENT_TIMESTAMP, $actor
            WHERE NOT EXISTS (
                SELECT 1 FROM item_group_items
                WHERE company_id = $company
                  AND group_id = $group
                  AND item_id = $item
            );
            """;
        Add(insert, "$company", company);
        Add(insert, "$group", groupId!.Value);
        Add(insert, "$item", value.Id);
        Add(insert, "$actor", string.IsNullOrWhiteSpace(value.UpdatedBy)
            ? AppState.CurrentUser?.Username ?? "system"
            : value.UpdatedBy);
        insert.ExecuteNonQuery();
    }

    // Interactive-session permission gate (neighbour audit 2026-12-16):
    // card windows and BaseWin shortcuts must not bypass the ribbon.
    // Pre-login system paths (seeding/import with no signed-in user)
    // are unaffected; a signed-in user needs one of the named rights.
    private static void RequireCardPermission(params string[] keys)
    {
        if (AppState.CurrentUser is null) return;
        if (keys.Any(k => AppHost.Permissions.Has(k))) return;
        // Administrator = full catalog minus explicit denies; see
        // AccRepo.RequireAccountPermission for the session-load race.
        if (AppState.CurrentUser.IsAdministrator
            && keys.Any(k => !AppHost.Permissions.IsExplicitlyDenied(k)))
            return;
        AppHost.Permissions.Require(keys[0], "INVENTORY");
        throw new InvalidOperationException("Permission denied for this card operation.");
    }

    public static MatRec Save(MatRec value, bool isNew)
    {
        RequireCardPermission(isNew ? PermCat.Inventory.ItemCreate : PermCat.Inventory.ItemUpdate,
            PermCat.Inventory.BarcodeGenerate);
        // Service/non-stock rule at the one save choke point (card,
        // import and every other writer): the three views are
        // normalized together, so no path can persist a Service or
        // NonStock item as stocked. Sellable/purchasable untouched.
        (value.ItemType, value.IsService, value.IsStocked) =
            ItemStockRule.Normalize(value.ItemType, value.IsService, value.IsStocked);
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) throw new InvalidOperationException("No connection to the current company database.");
        // Replenishment levels (Al-Ameen: maximum not below minimum;
        // extended to reorder point / safety stock, negatives refused).
        var levelProblems = ReplenishEval.Validate(new ItemLevels(
            value.MinQty, value.MaxQty, value.ReorderQty, value.SafetyStock,
            value.EconomicOrderQty, value.LotSize, value.OrderMultiple));
        if (levelProblems.Count > 0)
            throw new AppError(ErrorCodes.ItemLevelsInvalid,
                "Item stock levels are invalid: " + string.Join(", ", levelProblems),
                string.Join(", ", levelProblems));
        // Man 2026-12-23: an item cannot be saved without at
        // least one named unit; first equivalent defaults to 1,
        // other units need a positive equivalent. Unlimited units.
        if (MatUnitRow.ValidateUnits(UnitsOf(value)) is { } unitError)
            throw new InvalidOperationException(
                "Item requires at least one unit with name and equivalent (" + unitError + ").");
        EnsureSchema();
        using var connection = Open(cs);
        using var transaction = connection.BeginTransaction();
        ValidateGlAccounts(connection, transaction, value);
        // Company file options: duplicate item names are
        // refused unless the company allows them.
        if (!CoOptSvc.Load().AllowDuplicateItemName
            && !string.IsNullOrWhiteSpace(value.Name))
        {
            using var dupCommand = connection.CreateCommand();
            dupCommand.Transaction = transaction;
            dupCommand.CommandText = """
                SELECT COUNT(*) FROM items
                WHERE company_id=$company AND is_deleted=FALSE AND name=$name
                  AND ($id IS NULL OR item_id<>$id);
                """;
            Add(dupCommand, "$company", AppState.CurrentCompanyCode ?? string.Empty);
            Add(dupCommand, "$name", value.Name.Trim());
            Add(dupCommand, "$id", isNew ? null : value.Id);
            var duplicates = Convert.ToInt64(dupCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (duplicates > 0)
                throw new AppError(ErrorCodes.DuplicateItemName, "Duplicate item name: " + value.Name.Trim());
        }
        if (isNew)
        {
            // The displayed code is a preview only. Allocate it in this save
            // transaction when it still matches the next generated value;
            // cancellation therefore never consumes a item number.
            var company = AppState.CurrentCompanyCode ?? string.Empty;
            var classCode = value.Class?.Trim();
            var prefix = classCode ?? string.Empty;
            var scopedClass = string.IsNullOrWhiteSpace(classCode) ? null : classCode;
            if (!string.IsNullOrWhiteSpace(classCode))
            {
                using var parentCheck = connection.CreateCommand();
                parentCheck.Transaction = transaction;
                const string activeGroupPredicate = "COALESCE(is_deleted, 0) = 0";
                parentCheck.CommandText = $"""
                    SELECT COUNT(1)
                    FROM item_groups
                    WHERE company_id=$company
                      AND group_code=$classCode
                      AND {activeGroupPredicate};
                    """;
                Add(parentCheck, "$company", company);
                Add(parentCheck, "$classCode", classCode);
                if (Convert.ToInt64(parentCheck.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("The selected parent class is not available in the current company.");

                // A class scopes the auto-generated code sequence
                // (PreviewCodeForClass), but it does not dictate the
                // code itself: the card lets the user type a manual code,
                // and imported/legacy items carry codes that do not
                // start with their class. Such codes persist as typed;
                // only a code still matching the class preview below
                // consumes the next sequence value.
            }
            var (seed, width) = ReadCodeSeed(connection, transaction, company, prefix, scopedClass);
            var nextPreview = checked(Math.Max(seed,
                SequenceAllocator.PeekMax(connection, transaction, company, $"MAT:{prefix}")) + 1);
            var expectedPreview = prefix + nextPreview.ToString("D" + width.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            if (string.Equals(value.Code, expectedPreview, StringComparison.Ordinal))
                value.Code = AllocateCode(connection, transaction, company, prefix, scopedClass);
            if (CodeExistsOn(connection, transaction, value.Code, null)) throw new InvalidOperationException("Item code already exists: " + value.Code);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO items (company_id, code, name, short_name, search_name, alt_code, old_code, supplier_code, customer_code, manufacturer_code, hs_code, gtin, sku_external, pos_name, group_code, class_code, sub_class, brand, model, color, size_spec, grade, class1, class2, class3, class4, class5, product_line, abc_class, season, item_type, status, lifecycle_status, make_or_buy, stock_stage, is_stocked, is_purchased, is_sold, is_produced, is_service, weight_net, weight_gross, weight_unit, volume, volume_unit, length, width, height, dim_unit, area, area_unit, pack_qty, units_per_parcel, origin_country, manufacturer, brand_owner, source, warranty_months, catalogue_ref, web_url, tags, unit1, unit1_factor, unit1_barcode, unit2, unit2_factor, unit2_barcode, unit3, unit3_factor, unit3_barcode, unit4, unit4_factor, unit4_barcode, unit5, unit5_factor, unit5_barcode, default_unit, purchase_unit, sales_unit, cost_method, cost, standard_cost, last_purchase_cost, avg_cost, cost_currency, overhead_pct, landed_cost, last_purchase_date, price_wholesale, price_special, price_list, price_currency, margin_target_pct, discount_max_pct, allow_invoice_disc, price_includes_tax, qty_on_hand, min_qty, max_qty, reorder_qty, safety_stock, default_warehouse, shelf_bin, lead_time_days, lot_size, order_multiple, economic_order_qty, replenishment_method, has_expiry, shelf_life_days, alert_before_expiry_days, has_serial, has_batch, has_lot, track_location, quality_check_required, is_taxable, tax_rate, tax_code, tax_account, tax_type, is_zero_rated, acc_inventory, acc_sales, acc_sales_return, acc_cogs, acc_purchase, acc_purchase_return, acc_expense, acc_wip, allow_sale, allow_purchase, allow_return, allow_negative, commission_pct, bonus_qty, bonus_item_code, min_sale_qty, max_sale_qty, sales_blocked, image_path, image_path2, attachment_path, description, notes, internal_notes, spec_sheet, label_text, units_json, prices_json, attributes_json, is_deleted, created_by, updated_by, price_cost, unit1_default_use, unit2_default_use, unit3_default_use, unit4_default_use, unit5_default_use, image_data, image_mime) VALUES ($company, $code, $name, $short_name, $search_name, $alt_code, $old_code, $supplier_code, $customer_code, $manufacturer_code, $hs_code, $gtin, $sku_external, $pos_name, $group_code, $class_code, $sub_class, $brand, $model, $color, $size_spec, $grade, $class1, $class2, $class3, $class4, $class5, $product_line, $abc_class, $season, $item_type, $status, $lifecycle_status, $make_or_buy, $stock_stage, $is_stocked, $is_purchased, $is_sold, $is_produced, $is_service, $weight_net, $weight_gross, $weight_unit, $volume, $volume_unit, $length, $width, $height, $dim_unit, $area, $area_unit, $pack_qty, $units_per_parcel, $origin_country, $manufacturer, $brand_owner, $source, $warranty_months, $catalogue_ref, $web_url, $tags, $unit1, $unit1_factor, $unit1_barcode, $unit2, $unit2_factor, $unit2_barcode, $unit3, $unit3_factor, $unit3_barcode, $unit4, $unit4_factor, $unit4_barcode, $unit5, $unit5_factor, $unit5_barcode, $default_unit, $purchase_unit, $sales_unit, $cost_method, $cost, $standard_cost, $last_purchase_cost, $avg_cost, $cost_currency, $overhead_pct, $landed_cost, $last_purchase_date, $price_wholesale, $price_special, $price_list, $price_currency, $margin_target_pct, $discount_max_pct, $allow_invoice_disc, $price_includes_tax, $qty_on_hand, $min_qty, $max_qty, $reorder_qty, $safety_stock, $default_warehouse, $shelf_bin, $lead_time_days, $lot_size, $order_multiple, $economic_order_qty, $replenishment_method, $has_expiry, $shelf_life_days, $alert_before_expiry_days, $has_serial, $has_batch, $has_lot, $track_location, $quality_check_required, $is_taxable, $tax_rate, $tax_code, $tax_account, $tax_type, $is_zero_rated, $acc_inventory, $acc_sales, $acc_sales_return, $acc_cogs, $acc_purchase, $acc_purchase_return, $acc_expense, $acc_wip, $allow_sale, $allow_purchase, $allow_return, $allow_negative, $commission_pct, $bonus_qty, $bonus_item_code, $min_sale_qty, $max_sale_qty, $sales_blocked, $image_path, $image_path2, $attachment_path, $description, $notes, $internal_notes, $spec_sheet, $label_text, $units_json, $prices_json, $attributes_json, $is_deleted, $created_by, $updated_by, $price_cost, $unit1_default_use, $unit2_default_use, $unit3_default_use, $unit4_default_use, $unit5_default_use, $image_data, $image_mime)";
            Bind(command, value);
            command.ExecuteNonQuery();
            using var idCmd = connection.CreateCommand();
            idCmd.Transaction = transaction;
            idCmd.CommandText = DatabaseRuntime.IsPostgreSql() ? "SELECT currval(pg_get_serial_sequence('items','item_id'))" : "SELECT last_insert_rowid()";
            value.Id = Convert.ToInt64(idCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            SyncItemGroupMembership(connection, transaction, value);
            SaveChildren(connection, transaction, value);
            transaction.Commit();
            return value;
        }
        else
        {
            if (CodeExistsOn(connection, transaction, value.Code, value.Id)) throw new InvalidOperationException("Item code already exists: " + value.Code);
            // Preserve the previous primary group so the membership update
            // remains atomic with this item update.
            string? previousGroupCode;
            using (var oldGroupCommand = connection.CreateCommand())
            {
                oldGroupCommand.Transaction = transaction;
                oldGroupCommand.CommandText = "SELECT group_code FROM items WHERE company_id=$company AND item_id=$id AND COALESCE(is_deleted, FALSE)=FALSE";
                Add(oldGroupCommand, "$company", AppState.CurrentCompanyCode ?? string.Empty);
                Add(oldGroupCommand, "$id", value.Id);
                previousGroupCode = oldGroupCommand.ExecuteScalar()?.ToString();
            }

            // W7a price-change history: capture the stored prices
            // BEFORE the update so changed values can be recorded
            // old -> new in spr_price_history (same transaction).
            var oldPrices = new Dictionary<string, decimal>();
            var oldPriceLines = new Dictionary<string, decimal>();
            {
                using var oldCmd = connection.CreateCommand();
                oldCmd.Transaction = transaction;
                oldCmd.CommandText = "SELECT price_wholesale, price_special, price_list, price_cost FROM items WHERE company_id=$company AND item_id=$id";
                Add(oldCmd, "$company", AppState.CurrentCompanyCode ?? string.Empty);
                Add(oldCmd, "$id", value.Id);
                using var oldReader = oldCmd.ExecuteReader();
                if (oldReader.Read())
                {
                    string[] cols = { "price_wholesale", "price_special", "price_list", "price_cost" };
                    for (var i = 0; i < cols.Length; i++)
                        oldPrices[cols[i]] = oldReader.IsDBNull(i) ? 0m : Convert.ToDecimal(oldReader.GetValue(i), CultureInfo.InvariantCulture);
                }
            }
            {
                using var oldCmd = connection.CreateCommand();
                oldCmd.Transaction = transaction;
                oldCmd.CommandText = "SELECT price_level, price FROM item_price_list WHERE company_id=$company AND item_id=$id";
                Add(oldCmd, "$company", AppState.CurrentCompanyCode ?? string.Empty);
                Add(oldCmd, "$id", value.Id);
                using var oldReader = oldCmd.ExecuteReader();
                while (oldReader.Read())
                    oldPriceLines[oldReader.GetValue(0)?.ToString() ?? ""] = oldReader.IsDBNull(1) ? 0m : Convert.ToDecimal(oldReader.GetValue(1), CultureInfo.InvariantCulture);
            }
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            // Stock-maintained columns (qty_on_hand, avg_cost,
            // last_purchase_cost, last_purchase_date) are deliberately
            // absent: the stock engine owns them, and binding the card's
            // load-time snapshot reverted any movement since load.
            command.CommandText = "UPDATE items SET name=$name, short_name=$short_name, search_name=$search_name, alt_code=$alt_code, old_code=$old_code, supplier_code=$supplier_code, customer_code=$customer_code, manufacturer_code=$manufacturer_code, hs_code=$hs_code, gtin=$gtin, sku_external=$sku_external, pos_name=$pos_name, group_code=$group_code, class_code=$class_code, sub_class=$sub_class, brand=$brand, model=$model, color=$color, size_spec=$size_spec, grade=$grade, class1=$class1, class2=$class2, class3=$class3, class4=$class4, class5=$class5, product_line=$product_line, abc_class=$abc_class, season=$season, item_type=$item_type, status=$status, lifecycle_status=$lifecycle_status, make_or_buy=$make_or_buy, stock_stage=$stock_stage, is_stocked=$is_stocked, is_purchased=$is_purchased, is_sold=$is_sold, is_produced=$is_produced, is_service=$is_service, weight_net=$weight_net, weight_gross=$weight_gross, weight_unit=$weight_unit, volume=$volume, volume_unit=$volume_unit, length=$length, width=$width, height=$height, dim_unit=$dim_unit, area=$area, area_unit=$area_unit, pack_qty=$pack_qty, units_per_parcel=$units_per_parcel, origin_country=$origin_country, manufacturer=$manufacturer, brand_owner=$brand_owner, source=$source, warranty_months=$warranty_months, catalogue_ref=$catalogue_ref, web_url=$web_url, tags=$tags, unit1=$unit1, unit1_factor=$unit1_factor, unit1_barcode=$unit1_barcode, unit2=$unit2, unit2_factor=$unit2_factor, unit2_barcode=$unit2_barcode, unit3=$unit3, unit3_factor=$unit3_factor, unit3_barcode=$unit3_barcode, unit4=$unit4, unit4_factor=$unit4_factor, unit4_barcode=$unit4_barcode, unit5=$unit5, unit5_factor=$unit5_factor, unit5_barcode=$unit5_barcode, default_unit=$default_unit, purchase_unit=$purchase_unit, sales_unit=$sales_unit, cost_method=$cost_method, cost=$cost, standard_cost=$standard_cost, cost_currency=$cost_currency, overhead_pct=$overhead_pct, landed_cost=$landed_cost, price_wholesale=$price_wholesale, price_special=$price_special, price_list=$price_list, price_currency=$price_currency, margin_target_pct=$margin_target_pct, discount_max_pct=$discount_max_pct, allow_invoice_disc=$allow_invoice_disc, price_includes_tax=$price_includes_tax, min_qty=$min_qty, max_qty=$max_qty, reorder_qty=$reorder_qty, safety_stock=$safety_stock, default_warehouse=$default_warehouse, shelf_bin=$shelf_bin, lead_time_days=$lead_time_days, lot_size=$lot_size, order_multiple=$order_multiple, economic_order_qty=$economic_order_qty, replenishment_method=$replenishment_method, has_expiry=$has_expiry, shelf_life_days=$shelf_life_days, alert_before_expiry_days=$alert_before_expiry_days, has_serial=$has_serial, has_batch=$has_batch, has_lot=$has_lot, track_location=$track_location, quality_check_required=$quality_check_required, is_taxable=$is_taxable, tax_rate=$tax_rate, tax_code=$tax_code, tax_account=$tax_account, tax_type=$tax_type, is_zero_rated=$is_zero_rated, acc_inventory=$acc_inventory, acc_sales=$acc_sales, acc_sales_return=$acc_sales_return, acc_cogs=$acc_cogs, acc_purchase=$acc_purchase, acc_purchase_return=$acc_purchase_return, acc_expense=$acc_expense, acc_wip=$acc_wip, allow_sale=$allow_sale, allow_purchase=$allow_purchase, allow_return=$allow_return, allow_negative=$allow_negative, commission_pct=$commission_pct, bonus_qty=$bonus_qty, bonus_item_code=$bonus_item_code, min_sale_qty=$min_sale_qty, max_sale_qty=$max_sale_qty, sales_blocked=$sales_blocked, image_path=$image_path, image_path2=$image_path2, attachment_path=$attachment_path, description=$description, notes=$notes, internal_notes=$internal_notes, spec_sheet=$spec_sheet, label_text=$label_text, units_json=$units_json, prices_json=$prices_json, attributes_json=$attributes_json, is_deleted=$is_deleted, updated_by=$updated_by, price_cost=$price_cost, unit1_default_use=$unit1_default_use, unit2_default_use=$unit2_default_use, unit3_default_use=$unit3_default_use, unit4_default_use=$unit4_default_use, unit5_default_use=$unit5_default_use, image_data=$image_data, image_mime=$image_mime, updated_at=CURRENT_TIMESTAMP WHERE company_id=$company AND item_id=$id AND is_deleted=FALSE";
            Bind(command, value);
            Add(command, "$id", value.Id);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Item was not saved because it no longer exists or is no longer editable.");
            using (var del = connection.CreateCommand()) { del.Transaction = transaction; del.CommandText = "DELETE FROM item_attributes WHERE company_id=$company AND item_id=$id"; Add(del, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(del, "$id", value.Id); del.ExecuteNonQuery(); }
            using (var del = connection.CreateCommand()) { del.Transaction = transaction; del.CommandText = "DELETE FROM item_extra_barcodes WHERE company_id=$company AND item_id=$id"; Add(del, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(del, "$id", value.Id); del.ExecuteNonQuery(); }
            using (var del = connection.CreateCommand()) { del.Transaction = transaction; del.CommandText = "DELETE FROM item_price_list WHERE company_id=$company AND item_id=$id"; Add(del, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(del, "$id", value.Id); del.ExecuteNonQuery(); }
            using (var del = connection.CreateCommand()) { del.Transaction = transaction; del.CommandText = "DELETE FROM item_suppliers WHERE company_id=$company AND item_id=$id"; Add(del, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(del, "$id", value.Id); del.ExecuteNonQuery(); }
            SyncItemGroupMembership(connection, transaction, value, previousGroupCode);
            SaveChildren(connection, transaction, value);
            // W7a: record the price changes captured above.
            {
                var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
                var company = AppState.CurrentCompanyCode ?? string.Empty;
                var actor = string.IsNullOrWhiteSpace(value.UpdatedBy)
                    ? (AppState.CurrentUser?.Username ?? "system")
                    : value.UpdatedBy!;
                var newPrices = new Dictionary<string, decimal>
                {
                    ["price_wholesale"] = value.PriceWholesale,
                    ["price_special"] = value.PriceSpecial,
                    ["price_list"] = value.PriceList,
                    ["price_cost"] = value.PriceCost,
                };
                foreach (var (field, newValue) in newPrices)
                {
                    if (oldPrices.TryGetValue(field, out var oldValue))
                        SalesPriceHistory.Record(connection, transaction, provider, company,
                            "Item", value.Code, field, oldValue, newValue, actor);
                }
                foreach (var line in value.PriceLines)
                {
                    oldPriceLines.TryGetValue(line.PriceLevel, out var oldLinePrice);
                    SalesPriceHistory.Record(connection, transaction, provider, company,
                        "PriceList", $"{value.Code}:{line.PriceLevel}", "price",
                        oldPriceLines.ContainsKey(line.PriceLevel) ? oldLinePrice : null,
                        line.Price, actor);
                }
            }
            transaction.Commit();
            return value;
        }
    }

    /// <summary>Every non-blank GL account on the item must exist
    /// in the chart of accounts; free-typed codes that match nothing
    /// are refused instead of stored.</summary>
    private static void ValidateGlAccounts(DbConnection connection, DbTransaction tx, MatRec value)
    {
        var companyCode = AppState.CurrentCompanyCode ?? string.Empty;
        var companyKey = companyCode;
        using (var probe = connection.CreateCommand())
        {
            probe.Transaction = tx;
            probe.CommandText = DatabaseRuntime.IsPostgreSql()
                ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'companies'"
                : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'companies'";
            if (Convert.ToInt32(probe.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) == 1)
            {
                using var lookup = connection.CreateCommand();
                lookup.Transaction = tx;
                lookup.CommandText = "SELECT company_id FROM companies WHERE company_code=$company";
                Add(lookup, "$company", companyCode.Trim());
                var resolved = lookup.ExecuteScalar();
                if (resolved is not null and not DBNull)
                    companyKey = Convert.ToString(resolved, CultureInfo.InvariantCulture) ?? companyCode;
            }
        }

        foreach (var (label, code) in new[]
        {
            ("Inventory account", value.AccInventory), ("Sales account", value.AccSales),
            ("Sales return account", value.AccSalesReturn), ("COGS account", value.AccCogs),
            ("Purchase account", value.AccPurchase), ("Purchase return account", value.AccPurchaseReturn),
            ("Expense account", value.AccExpense), ("WIP account", value.AccWip),
            ("Tax account", value.TaxAccount)
        })
        {
            if (string.IsNullOrWhiteSpace(code)) continue;
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT COUNT(*) FROM chart_of_accounts WHERE CAST(company_id AS TEXT) IN ($company, $companyKey) AND account_code=$code";
            Add(cmd, "$company", companyCode);
            Add(cmd, "$companyKey", companyKey);
            Add(cmd, "$code", code.Trim());
            if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                throw new InvalidOperationException($"{label} '{code.Trim()}' was not found in the chart of accounts.");
        }
    }

    public static void SoftDelete(long id)
    {
        RequireCardPermission(PermCat.Inventory.ItemDelete);
        if (id <= 0)
            throw new ArgumentOutOfRangeException(nameof(id), "Item id must be positive.");

        var companyCode = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new InvalidOperationException("A company must be selected before deleting a item.");

        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("The company database connection is not configured.");

        EnsureSchema();
        using var connection = Open(cs);
        // A item with stock on hand cannot be deleted: its
        // balances would vanish from every stock report.
        using (var stockCheck = connection.CreateCommand())
        {
            stockCheck.CommandText = "SELECT COALESCE(SUM(available_qty),0) FROM item_stock_balances WHERE company_id=$company AND item_id=$id";
            Add(stockCheck, "$company", companyCode);
            Add(stockCheck, "$id", id);
            if (Convert.ToDecimal(stockCheck.ExecuteScalar(), CultureInfo.InvariantCulture) != 0m)
                throw new InvalidOperationException("This item has stock on hand and cannot be deleted.");
        }
        using var command = connection.CreateCommand();
        var deletedValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
        var activeValue = DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0";
        command.CommandText = $"UPDATE items SET is_deleted={deletedValue}, deleted_at=$deletedAt, deleted_by=$deletedBy, updated_at=CURRENT_TIMESTAMP WHERE company_id=$company AND item_id=$id AND COALESCE(is_deleted,{activeValue})={activeValue}";
        Add(command, "$company", companyCode);
        Add(command, "$id", id);
        Add(command, "$deletedAt", AppClock.UtcNowOffset);
        Add(command, "$deletedBy", AppState.CurrentUser?.Username);
        var affected = command.ExecuteNonQuery();
        if (affected == 0)
            throw new InvalidOperationException("The item was not found in the selected company or has already been deleted.");
    }

    private static bool CodeExistsOn(DbConnection connection, DbTransaction tx, string code, long? excludeId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = excludeId is null
            ? "SELECT COUNT(1) FROM items WHERE company_id=$company AND code=$code AND is_deleted=FALSE"
            : "SELECT COUNT(1) FROM items WHERE company_id=$company AND code=$code AND item_id<>$id AND is_deleted=FALSE";
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        Add(command, "$code", code.Trim());
        if (excludeId is not null) Add(command, "$id", excludeId.Value);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    // Imported/legacy rows may carry numbers as text (or
    // blanks): mapping must never throw on one bad cell and
    // take down every window that lists items (groups,
    // directory, barcode, serials, price list). SafeDecimal/
    // SafeLong/SafeBool read text numbers and default blanks.
    private static MatRec Map(DbDataReader r)
    {
        var m = new MatRec();
        m.Id = SafeLong(r.GetValue(0));
        m.Code = r.IsDBNull(1) ? "" : (r.GetValue(1)?.ToString() ?? "");
        m.Name = r.IsDBNull(2) ? "" : (r.GetValue(2)?.ToString() ?? "");
        m.ShortName = r.IsDBNull(3) ? "" : (r.GetValue(3)?.ToString() ?? "");
        m.SearchName = r.IsDBNull(4) ? "" : (r.GetValue(4)?.ToString() ?? "");
        m.AltCode = r.IsDBNull(5) ? null : r.GetValue(5)?.ToString();
        m.OldCode = r.IsDBNull(6) ? null : r.GetValue(6)?.ToString();
        m.SupplierCode = r.IsDBNull(7) ? null : r.GetValue(7)?.ToString();
        m.CustomerCode = r.IsDBNull(8) ? null : r.GetValue(8)?.ToString();
        m.ManufacturerCode = r.IsDBNull(9) ? null : r.GetValue(9)?.ToString();
        m.HsCode = r.IsDBNull(10) ? null : r.GetValue(10)?.ToString();
        m.Gtin = r.IsDBNull(11) ? null : r.GetValue(11)?.ToString();
        m.SkuExternal = r.IsDBNull(12) ? null : r.GetValue(12)?.ToString();
        m.PosName = r.IsDBNull(13) ? "" : (r.GetValue(13)?.ToString() ?? "");
        m.GroupCode = r.IsDBNull(14) ? null : r.GetValue(14)?.ToString();
        m.Class = r.IsDBNull(15) ? null : r.GetValue(15)?.ToString();
        m.SubClass = r.IsDBNull(16) ? null : r.GetValue(16)?.ToString();
        m.Brand = r.IsDBNull(17) ? null : r.GetValue(17)?.ToString();
        m.Model = r.IsDBNull(18) ? null : r.GetValue(18)?.ToString();
        m.Color = r.IsDBNull(19) ? null : r.GetValue(19)?.ToString();
        m.SizeSpec = r.IsDBNull(20) ? null : r.GetValue(20)?.ToString();
        m.Grade = r.IsDBNull(21) ? null : r.GetValue(21)?.ToString();
        m.Class1 = r.IsDBNull(22) ? null : r.GetValue(22)?.ToString();
        m.Class2 = r.IsDBNull(23) ? null : r.GetValue(23)?.ToString();
        m.Class3 = r.IsDBNull(24) ? null : r.GetValue(24)?.ToString();
        m.Class4 = r.IsDBNull(25) ? null : r.GetValue(25)?.ToString();
        m.Class5 = r.IsDBNull(26) ? null : r.GetValue(26)?.ToString();
        m.ProductLine = r.IsDBNull(27) ? null : r.GetValue(27)?.ToString();
        m.AbcClass = r.IsDBNull(28) ? null : r.GetValue(28)?.ToString();
        m.Season = r.IsDBNull(29) ? null : r.GetValue(29)?.ToString();
        m.ItemType = r.IsDBNull(30) ? "" : (r.GetValue(30)?.ToString() ?? "");
        m.Status = r.IsDBNull(31) ? "" : (r.GetValue(31)?.ToString() ?? "");
        m.LifecycleStatus = r.IsDBNull(32) ? "" : (r.GetValue(32)?.ToString() ?? "");
        m.MakeOrBuy = r.IsDBNull(33) ? "" : (r.GetValue(33)?.ToString() ?? "");
        m.StockStage = r.IsDBNull(34) ? "" : (r.GetValue(34)?.ToString() ?? "");
        m.IsStocked = ReadBool(r, 35);
        m.IsPurchased = ReadBool(r, 36);
        m.IsSold = ReadBool(r, 37);
        m.IsProduced = ReadBool(r, 38);
        m.IsService = ReadBool(r, 39);
        m.WeightNet = r.IsDBNull(40) ? 0m : SafeDecimal(r.GetValue(40));
        m.WeightGross = r.IsDBNull(41) ? 0m : SafeDecimal(r.GetValue(41));
        m.WeightUnit = r.IsDBNull(42) ? null : r.GetValue(42)?.ToString();
        m.Volume = r.IsDBNull(43) ? 0m : SafeDecimal(r.GetValue(43));
        m.VolumeUnit = r.IsDBNull(44) ? null : r.GetValue(44)?.ToString();
        m.Length = r.IsDBNull(45) ? 0m : SafeDecimal(r.GetValue(45));
        m.Width = r.IsDBNull(46) ? 0m : SafeDecimal(r.GetValue(46));
        m.Height = r.IsDBNull(47) ? 0m : SafeDecimal(r.GetValue(47));
        m.DimUnit = r.IsDBNull(48) ? null : r.GetValue(48)?.ToString();
        m.Area = r.IsDBNull(49) ? 0m : SafeDecimal(r.GetValue(49));
        m.AreaUnit = r.IsDBNull(50) ? null : r.GetValue(50)?.ToString();
        m.PackQty = r.IsDBNull(51) ? 0m : SafeDecimal(r.GetValue(51));
        m.UnitsPerParcel = r.IsDBNull(52) ? 0m : SafeDecimal(r.GetValue(52));
        m.OriginCountry = r.IsDBNull(53) ? null : r.GetValue(53)?.ToString();
        m.Manufacturer = r.IsDBNull(54) ? null : r.GetValue(54)?.ToString();
        m.BrandOwner = r.IsDBNull(55) ? null : r.GetValue(55)?.ToString();
        m.Source = r.IsDBNull(56) ? null : r.GetValue(56)?.ToString();
        m.WarrantyMonths = r.IsDBNull(57) ? 0 : (int)SafeLong(r.GetValue(57));
        m.CatalogueRef = r.IsDBNull(58) ? null : r.GetValue(58)?.ToString();
        m.WebUrl = r.IsDBNull(59) ? null : r.GetValue(59)?.ToString();
        m.Tags = r.IsDBNull(60) ? "" : (r.GetValue(60)?.ToString() ?? "");
        m.Unit1 = r.IsDBNull(61) ? null : r.GetValue(61)?.ToString();
        m.Unit1Factor = r.IsDBNull(62) ? 0m : SafeDecimal(r.GetValue(62));
        m.Unit1Barcode = r.IsDBNull(63) ? null : r.GetValue(63)?.ToString();
        m.Unit2 = r.IsDBNull(64) ? null : r.GetValue(64)?.ToString();
        m.Unit2Factor = r.IsDBNull(65) ? 0m : SafeDecimal(r.GetValue(65));
        m.Unit2Barcode = r.IsDBNull(66) ? null : r.GetValue(66)?.ToString();
        m.Unit3 = r.IsDBNull(67) ? null : r.GetValue(67)?.ToString();
        m.Unit3Factor = r.IsDBNull(68) ? 0m : SafeDecimal(r.GetValue(68));
        m.Unit3Barcode = r.IsDBNull(69) ? null : r.GetValue(69)?.ToString();
        m.Unit4 = r.IsDBNull(70) ? null : r.GetValue(70)?.ToString();
        m.Unit4Factor = r.IsDBNull(71) ? 0m : SafeDecimal(r.GetValue(71));
        m.Unit4Barcode = r.IsDBNull(72) ? null : r.GetValue(72)?.ToString();
        m.Unit5 = r.IsDBNull(73) ? null : r.GetValue(73)?.ToString();
        m.Unit5Factor = r.IsDBNull(74) ? 0m : SafeDecimal(r.GetValue(74));
        m.Unit5Barcode = r.IsDBNull(75) ? null : r.GetValue(75)?.ToString();
        m.DefaultUnit = r.IsDBNull(76) ? null : r.GetValue(76)?.ToString();
        m.PurchaseUnit = r.IsDBNull(77) ? null : r.GetValue(77)?.ToString();
        m.SalesUnit = r.IsDBNull(78) ? null : r.GetValue(78)?.ToString();
        m.CostMethod = r.IsDBNull(79) ? "" : (r.GetValue(79)?.ToString() ?? "");
        m.Cost = r.IsDBNull(80) ? 0m : SafeDecimal(r.GetValue(80));
        m.StandardCost = r.IsDBNull(81) ? 0m : SafeDecimal(r.GetValue(81));
        m.LastPurchaseCost = r.IsDBNull(82) ? 0m : SafeDecimal(r.GetValue(82));
        m.AvgCost = r.IsDBNull(83) ? 0m : SafeDecimal(r.GetValue(83));
        m.CostCurrency = r.IsDBNull(84) ? "" : (r.GetValue(84)?.ToString() ?? "");
        m.OverheadPct = r.IsDBNull(85) ? 0m : SafeDecimal(r.GetValue(85));
        m.LandedCost = r.IsDBNull(86) ? 0m : SafeDecimal(r.GetValue(86));
        m.LastPurchaseDate = r.IsDBNull(87) ? null : r.GetValue(87)?.ToString();
        m.PriceWholesale = r.IsDBNull(88) ? 0m : SafeDecimal(r.GetValue(88));
        m.PriceSpecial = r.IsDBNull(89) ? 0m : SafeDecimal(r.GetValue(89));
        m.PriceList = r.IsDBNull(90) ? 0m : SafeDecimal(r.GetValue(90));
        m.PriceCurrency = r.IsDBNull(91) ? "" : (r.GetValue(91)?.ToString() ?? "");
        m.MarginTargetPct = r.IsDBNull(92) ? 0m : SafeDecimal(r.GetValue(92));
        m.DiscountMaxPct = r.IsDBNull(93) ? 0m : SafeDecimal(r.GetValue(93));
        m.AllowInvoiceDisc = ReadBool(r, 94);
        m.PriceIncludesTax = ReadBool(r, 95);
        m.QtyOnHand = r.IsDBNull(96) ? 0m : SafeDecimal(r.GetValue(96));
        m.MinQty = r.IsDBNull(97) ? 0m : SafeDecimal(r.GetValue(97));
        m.MaxQty = r.IsDBNull(98) ? 0m : SafeDecimal(r.GetValue(98));
        m.ReorderQty = r.IsDBNull(99) ? 0m : SafeDecimal(r.GetValue(99));
        m.SafetyStock = r.IsDBNull(100) ? 0m : SafeDecimal(r.GetValue(100));
        m.DefaultWarehouse = r.IsDBNull(101) ? null : r.GetValue(101)?.ToString();
        m.ShelfBin = r.IsDBNull(102) ? null : r.GetValue(102)?.ToString();
        m.LeadTimeDays = r.IsDBNull(103) ? 0 : (int)SafeLong(r.GetValue(103));
        m.LotSize = r.IsDBNull(104) ? 0m : SafeDecimal(r.GetValue(104));
        m.OrderMultiple = r.IsDBNull(105) ? 0m : SafeDecimal(r.GetValue(105));
        m.EconomicOrderQty = r.IsDBNull(106) ? 0m : SafeDecimal(r.GetValue(106));
        m.ReplenishmentMethod = r.IsDBNull(107) ? "" : (r.GetValue(107)?.ToString() ?? "");
        m.HasExpiry = ReadBool(r, 108);
        m.ShelfLifeDays = r.IsDBNull(109) ? 0 : (int)SafeLong(r.GetValue(109));
        m.AlertBeforeExpiryDays = r.IsDBNull(110) ? 0 : (int)SafeLong(r.GetValue(110));
        m.HasSerial = ReadBool(r, 111);
        m.HasBatch = ReadBool(r, 112);
        m.HasLot = ReadBool(r, 113);
        m.TrackLocation = ReadBool(r, 114);
        m.QualityCheckRequired = ReadBool(r, 115);
        m.IsTaxable = ReadBool(r, 116);
        m.TaxRate = r.IsDBNull(117) ? 0m : SafeDecimal(r.GetValue(117));
        m.TaxCode = r.IsDBNull(118) ? null : r.GetValue(118)?.ToString();
        m.TaxAccount = r.IsDBNull(119) ? null : r.GetValue(119)?.ToString();
        m.TaxType = r.IsDBNull(120) ? null : r.GetValue(120)?.ToString();
        m.IsZeroRated = ReadBool(r, 121);
        m.AccInventory = r.IsDBNull(122) ? null : r.GetValue(122)?.ToString();
        m.AccSales = r.IsDBNull(123) ? null : r.GetValue(123)?.ToString();
        m.AccSalesReturn = r.IsDBNull(124) ? null : r.GetValue(124)?.ToString();
        m.AccCogs = r.IsDBNull(125) ? null : r.GetValue(125)?.ToString();
        m.AccPurchase = r.IsDBNull(126) ? null : r.GetValue(126)?.ToString();
        m.AccPurchaseReturn = r.IsDBNull(127) ? null : r.GetValue(127)?.ToString();
        m.AccExpense = r.IsDBNull(128) ? null : r.GetValue(128)?.ToString();
        m.AccWip = r.IsDBNull(129) ? null : r.GetValue(129)?.ToString();
        m.AllowSale = ReadBool(r, 130);
        m.AllowPurchase = ReadBool(r, 131);
        m.AllowReturn = ReadBool(r, 132);
        m.AllowNegative = ReadBool(r, 133);
        m.CommissionPct = r.IsDBNull(134) ? 0m : SafeDecimal(r.GetValue(134));
        m.BonusQty = r.IsDBNull(135) ? 0m : SafeDecimal(r.GetValue(135));
        m.BonusItemCode = r.IsDBNull(136) ? null : r.GetValue(136)?.ToString();
        m.MinSaleQty = r.IsDBNull(137) ? 0m : SafeDecimal(r.GetValue(137));
        m.MaxSaleQty = r.IsDBNull(138) ? 0m : SafeDecimal(r.GetValue(138));
        m.SalesBlocked = ReadBool(r, 139);
        m.ImagePath = r.IsDBNull(140) ? null : r.GetValue(140)?.ToString();
        m.ImagePath2 = r.IsDBNull(141) ? null : r.GetValue(141)?.ToString();
        m.AttachmentPath = r.IsDBNull(142) ? null : r.GetValue(142)?.ToString();
        m.Description = r.IsDBNull(143) ? "" : (r.GetValue(143)?.ToString() ?? "");
        m.Notes = r.IsDBNull(144) ? "" : (r.GetValue(144)?.ToString() ?? "");
        m.InternalNotes = r.IsDBNull(145) ? "" : (r.GetValue(145)?.ToString() ?? "");
        m.SpecSheet = r.IsDBNull(146) ? "" : (r.GetValue(146)?.ToString() ?? "");
        m.LabelText = r.IsDBNull(147) ? "" : (r.GetValue(147)?.ToString() ?? "");
        m.UnitsJson = r.IsDBNull(148) ? "" : (r.GetValue(148)?.ToString() ?? "");
        m.PricesJson = r.IsDBNull(149) ? "" : (r.GetValue(149)?.ToString() ?? "");
        m.AttributesJson = r.IsDBNull(150) ? "" : (r.GetValue(150)?.ToString() ?? "");
        m.CreatedAt = r.IsDBNull(152) ? null : r.GetValue(152)?.ToString();
        m.UpdatedAt = r.IsDBNull(153) ? null : r.GetValue(153)?.ToString();
        m.CreatedBy = r.IsDBNull(154) ? null : r.GetValue(154)?.ToString();
        m.UpdatedBy = r.IsDBNull(155) ? null : r.GetValue(155)?.ToString();
        if (r.FieldCount > 156)
        {
            m.PriceCost = r.IsDBNull(156) ? 0m : SafeDecimal(r.GetValue(156));
        }
        if (r.FieldCount > 163)
        {
            m.ImageData = r.IsDBNull(162) ? null : r.GetValue(162) as byte[];
            m.ImageMime = r.IsDBNull(163) ? null : r.GetValue(163)?.ToString();
        }
        if (r.FieldCount > 161)
        {
            m.Unit1DefaultUse = r.IsDBNull(157) ? null : r.GetValue(157)?.ToString();
            m.Unit2DefaultUse = r.IsDBNull(158) ? null : r.GetValue(158)?.ToString();
            m.Unit3DefaultUse = r.IsDBNull(159) ? null : r.GetValue(159)?.ToString();
            m.Unit4DefaultUse = r.IsDBNull(160) ? null : r.GetValue(160)?.ToString();
            m.Unit5DefaultUse = r.IsDBNull(161) ? null : r.GetValue(161)?.ToString();
        }
        return m;
    }

    private static bool ReadBool(DbDataReader r, int i)
    {
        if (r.IsDBNull(i)) return false;
        var v = r.GetValue(i);
        if (v is bool b) return b;
        if (v is long l) return l != 0;
        if (v is int n) return n != 0;
        return SafeBool(v);
    }

    private static void Bind(DbCommand command, MatRec v)
    {
        Add(command, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        Add(command, "$code", v.Code);
        Add(command, "$name", v.Name);
        Add(command, "$short_name", v.ShortName);
        Add(command, "$search_name", v.SearchName);
        Add(command, "$alt_code", (object?)v.AltCode ?? DBNull.Value);
        Add(command, "$old_code", (object?)v.OldCode ?? DBNull.Value);
        Add(command, "$supplier_code", (object?)v.SupplierCode ?? DBNull.Value);
        Add(command, "$customer_code", (object?)v.CustomerCode ?? DBNull.Value);
        Add(command, "$manufacturer_code", (object?)v.ManufacturerCode ?? DBNull.Value);
        Add(command, "$hs_code", (object?)v.HsCode ?? DBNull.Value);
        Add(command, "$gtin", (object?)v.Gtin ?? DBNull.Value);
        Add(command, "$sku_external", (object?)v.SkuExternal ?? DBNull.Value);
        Add(command, "$pos_name", v.PosName);
        Add(command, "$group_code", (object?)v.GroupCode ?? DBNull.Value);
        Add(command, "$class_code", (object?)v.Class ?? DBNull.Value);
        Add(command, "$sub_class", (object?)v.SubClass ?? DBNull.Value);
        Add(command, "$brand", (object?)v.Brand ?? DBNull.Value);
        Add(command, "$model", (object?)v.Model ?? DBNull.Value);
        Add(command, "$color", (object?)v.Color ?? DBNull.Value);
        Add(command, "$size_spec", (object?)v.SizeSpec ?? DBNull.Value);
        Add(command, "$grade", (object?)v.Grade ?? DBNull.Value);
        Add(command, "$class1", (object?)v.Class1 ?? DBNull.Value);
        Add(command, "$class2", (object?)v.Class2 ?? DBNull.Value);
        Add(command, "$class3", (object?)v.Class3 ?? DBNull.Value);
        Add(command, "$class4", (object?)v.Class4 ?? DBNull.Value);
        Add(command, "$class5", (object?)v.Class5 ?? DBNull.Value);
        Add(command, "$product_line", (object?)v.ProductLine ?? DBNull.Value);
        Add(command, "$abc_class", (object?)v.AbcClass ?? DBNull.Value);
        Add(command, "$season", (object?)v.Season ?? DBNull.Value);
        Add(command, "$item_type", v.ItemType);
        Add(command, "$status", v.Status);
        Add(command, "$lifecycle_status", v.LifecycleStatus);
        Add(command, "$make_or_buy", v.MakeOrBuy);
        Add(command, "$stock_stage", v.StockStage);
        Add(command, "$is_stocked", v.IsStocked);
        Add(command, "$is_purchased", v.IsPurchased);
        Add(command, "$is_sold", v.IsSold);
        Add(command, "$is_produced", v.IsProduced);
        Add(command, "$is_service", v.IsService);
        Add(command, "$weight_net", v.WeightNet);
        Add(command, "$weight_gross", v.WeightGross);
        Add(command, "$weight_unit", (object?)v.WeightUnit ?? DBNull.Value);
        Add(command, "$volume", v.Volume);
        Add(command, "$volume_unit", (object?)v.VolumeUnit ?? DBNull.Value);
        Add(command, "$length", v.Length);
        Add(command, "$width", v.Width);
        Add(command, "$height", v.Height);
        Add(command, "$dim_unit", (object?)v.DimUnit ?? DBNull.Value);
        Add(command, "$area", v.Area);
        Add(command, "$area_unit", (object?)v.AreaUnit ?? DBNull.Value);
        Add(command, "$pack_qty", v.PackQty);
        Add(command, "$units_per_parcel", v.UnitsPerParcel);
        Add(command, "$origin_country", (object?)v.OriginCountry ?? DBNull.Value);
        Add(command, "$manufacturer", (object?)v.Manufacturer ?? DBNull.Value);
        Add(command, "$brand_owner", (object?)v.BrandOwner ?? DBNull.Value);
        Add(command, "$source", (object?)v.Source ?? DBNull.Value);
        Add(command, "$warranty_months", v.WarrantyMonths);
        Add(command, "$catalogue_ref", (object?)v.CatalogueRef ?? DBNull.Value);
        Add(command, "$web_url", (object?)v.WebUrl ?? DBNull.Value);
        Add(command, "$tags", v.Tags);
        Add(command, "$unit1", (object?)v.Unit1 ?? DBNull.Value);
        Add(command, "$unit1_factor", v.Unit1Factor);
        Add(command, "$unit1_barcode", (object?)v.Unit1Barcode ?? DBNull.Value);
        Add(command, "$unit2", (object?)v.Unit2 ?? DBNull.Value);
        Add(command, "$unit2_factor", v.Unit2Factor);
        Add(command, "$unit2_barcode", (object?)v.Unit2Barcode ?? DBNull.Value);
        Add(command, "$unit3", (object?)v.Unit3 ?? DBNull.Value);
        Add(command, "$unit3_factor", v.Unit3Factor);
        Add(command, "$unit3_barcode", (object?)v.Unit3Barcode ?? DBNull.Value);
        Add(command, "$unit4", (object?)v.Unit4 ?? DBNull.Value);
        Add(command, "$unit4_factor", v.Unit4Factor);
        Add(command, "$unit4_barcode", (object?)v.Unit4Barcode ?? DBNull.Value);
        Add(command, "$unit5", (object?)v.Unit5 ?? DBNull.Value);
        Add(command, "$unit5_factor", v.Unit5Factor);
        Add(command, "$unit5_barcode", (object?)v.Unit5Barcode ?? DBNull.Value);
        Add(command, "$unit1_default_use", MatUnitRow.NormalizeDefaultUse(v.Unit1DefaultUse));
        Add(command, "$unit2_default_use", MatUnitRow.NormalizeDefaultUse(v.Unit2DefaultUse));
        Add(command, "$unit3_default_use", MatUnitRow.NormalizeDefaultUse(v.Unit3DefaultUse));
        Add(command, "$unit4_default_use", MatUnitRow.NormalizeDefaultUse(v.Unit4DefaultUse));
        Add(command, "$unit5_default_use", MatUnitRow.NormalizeDefaultUse(v.Unit5DefaultUse));
        Add(command, "$default_unit", (object?)v.DefaultUnit ?? DBNull.Value);
        Add(command, "$purchase_unit", (object?)v.PurchaseUnit ?? DBNull.Value);
        Add(command, "$sales_unit", (object?)v.SalesUnit ?? DBNull.Value);
        Add(command, "$cost_method", v.CostMethod);
        Add(command, "$cost", v.Cost);
        Add(command, "$standard_cost", v.StandardCost);
        Add(command, "$last_purchase_cost", v.LastPurchaseCost);
        Add(command, "$avg_cost", v.AvgCost);
        Add(command, "$cost_currency", v.CostCurrency);
        Add(command, "$overhead_pct", v.OverheadPct);
        Add(command, "$landed_cost", v.LandedCost);
        Add(command, "$last_purchase_date", (object?)v.LastPurchaseDate ?? DBNull.Value);
        Add(command, "$price_wholesale", v.PriceWholesale);
        Add(command, "$price_special", v.PriceSpecial);
        Add(command, "$price_list", v.PriceList);
        Add(command, "$price_cost", Math.Max(0m, v.PriceCost));
        Add(command, "$price_currency", v.PriceCurrency);
        Add(command, "$margin_target_pct", v.MarginTargetPct);
        Add(command, "$discount_max_pct", v.DiscountMaxPct);
        Add(command, "$allow_invoice_disc", v.AllowInvoiceDisc);
        Add(command, "$price_includes_tax", v.PriceIncludesTax);
        Add(command, "$qty_on_hand", v.QtyOnHand);
        Add(command, "$min_qty", v.MinQty);
        Add(command, "$max_qty", v.MaxQty);
        Add(command, "$reorder_qty", v.ReorderQty);
        Add(command, "$safety_stock", v.SafetyStock);
        Add(command, "$default_warehouse", (object?)v.DefaultWarehouse ?? DBNull.Value);
        Add(command, "$shelf_bin", (object?)v.ShelfBin ?? DBNull.Value);
        Add(command, "$lead_time_days", v.LeadTimeDays);
        Add(command, "$lot_size", v.LotSize);
        Add(command, "$order_multiple", v.OrderMultiple);
        Add(command, "$economic_order_qty", v.EconomicOrderQty);
        Add(command, "$replenishment_method", v.ReplenishmentMethod);
        Add(command, "$has_expiry", v.HasExpiry);
        Add(command, "$shelf_life_days", v.ShelfLifeDays);
        Add(command, "$alert_before_expiry_days", v.AlertBeforeExpiryDays);
        Add(command, "$has_serial", v.HasSerial);
        Add(command, "$has_batch", v.HasBatch);
        Add(command, "$has_lot", v.HasLot);
        Add(command, "$track_location", v.TrackLocation);
        Add(command, "$quality_check_required", v.QualityCheckRequired);
        Add(command, "$is_taxable", v.IsTaxable);
        Add(command, "$tax_rate", v.TaxRate);
        Add(command, "$tax_code", (object?)v.TaxCode ?? DBNull.Value);
        Add(command, "$tax_account", (object?)v.TaxAccount ?? DBNull.Value);
        Add(command, "$tax_type", (object?)v.TaxType ?? DBNull.Value);
        Add(command, "$is_zero_rated", v.IsZeroRated);
        Add(command, "$acc_inventory", (object?)v.AccInventory ?? DBNull.Value);
        Add(command, "$acc_sales", (object?)v.AccSales ?? DBNull.Value);
        Add(command, "$acc_sales_return", (object?)v.AccSalesReturn ?? DBNull.Value);
        Add(command, "$acc_cogs", (object?)v.AccCogs ?? DBNull.Value);
        Add(command, "$acc_purchase", (object?)v.AccPurchase ?? DBNull.Value);
        Add(command, "$acc_purchase_return", (object?)v.AccPurchaseReturn ?? DBNull.Value);
        Add(command, "$acc_expense", (object?)v.AccExpense ?? DBNull.Value);
        Add(command, "$acc_wip", (object?)v.AccWip ?? DBNull.Value);
        Add(command, "$allow_sale", v.AllowSale);
        Add(command, "$allow_purchase", v.AllowPurchase);
        Add(command, "$allow_return", v.AllowReturn);
        Add(command, "$allow_negative", v.AllowNegative);
        Add(command, "$commission_pct", v.CommissionPct);
        Add(command, "$bonus_qty", v.BonusQty);
        Add(command, "$bonus_item_code", (object?)v.BonusItemCode ?? DBNull.Value);
        Add(command, "$min_sale_qty", v.MinSaleQty);
        Add(command, "$max_sale_qty", v.MaxSaleQty);
        Add(command, "$sales_blocked", v.SalesBlocked);
        Add(command, "$image_path", (object?)v.ImagePath ?? DBNull.Value);
        Add(command, "$image_data", (object?)v.ImageData ?? DBNull.Value);
        Add(command, "$image_mime", (object?)v.ImageMime ?? DBNull.Value);
        Add(command, "$image_path2", (object?)v.ImagePath2 ?? DBNull.Value);
        Add(command, "$attachment_path", (object?)v.AttachmentPath ?? DBNull.Value);
        Add(command, "$description", v.Description);
        Add(command, "$notes", v.Notes);
        Add(command, "$internal_notes", v.InternalNotes);
        Add(command, "$spec_sheet", v.SpecSheet);
        Add(command, "$label_text", v.LabelText);
        Add(command, "$units_json", v.UnitsJson);
        Add(command, "$prices_json", v.PricesJson);
        Add(command, "$attributes_json", v.AttributesJson);
        Add(command, "$is_deleted", false);
        Add(command, "$created_by", (object?)v.CreatedBy ?? DBNull.Value);
        Add(command, "$updated_by", (object?)v.UpdatedBy ?? DBNull.Value);
    }


    private static (string ConnectionString, bool Exists)? _attrColumnsExist;
    /// <summary>Migration 206 columns; older trial databases that have
    /// not migrated yet keep working with the five legacy columns.</summary>
    private static bool AttrColumnsExist(DbConnection connection, DbTransaction? tx = null)
    {
        // Cached per connection string: companies live in separate
        // databases, so one company's schema answer must never be
        // reused for another. Callers inside a transaction pass it:
        // a command on a connection with a pending local transaction
        // must carry that transaction or Execute throws.
        if (_attrColumnsExist is { } cached
            && string.Equals(cached.ConnectionString, connection.ConnectionString, StringComparison.Ordinal))
            return cached.Exists;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='item_attributes' AND column_name='attr_unit'"
            : "SELECT COUNT(*) FROM pragma_table_info('item_attributes') WHERE name='attr_unit'";
        var exists = Convert.ToInt32(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) > 0;
        _attrColumnsExist = (connection.ConnectionString, exists);
        return exists;
    }

    private static MatAttrRow MapAttr(System.Data.Common.DbDataReader rd) => new()
    {
        Id = Convert.ToInt64(rd.GetValue(0), CultureInfo.InvariantCulture),
        Key = rd.GetValue(1)?.ToString() ?? "",
        Value = rd.GetValue(2)?.ToString() ?? "",
        Group = rd.GetValue(3)?.ToString() ?? "",
        SortOrder = rd.IsDBNull(4) ? 0 : Convert.ToInt32(rd.GetValue(4), CultureInfo.InvariantCulture),
        Unit = rd.FieldCount > 5 && !rd.IsDBNull(5) ? rd.GetValue(5)?.ToString() ?? "" : "",
        ValueType = rd.FieldCount > 6 && !rd.IsDBNull(6) && !string.IsNullOrWhiteSpace(rd.GetValue(6)?.ToString())
            ? rd.GetValue(6)!.ToString()! : "Text",
        IsRequired = rd.FieldCount > 7 && !rd.IsDBNull(7)
            && Convert.ToString(rd.GetValue(7), CultureInfo.InvariantCulture) is "1" or "True" or "true",
        AllowedValues = rd.FieldCount > 8 && !rd.IsDBNull(8) ? rd.GetValue(8)?.ToString() ?? "" : ""
    };

    private static void InsertAttr(DbCommand cmd, string company, long itemId, MatAttrRow a, bool extended)
    {
        cmd.CommandText = extended
            ? "INSERT INTO item_attributes (company_id, item_id, attr_key, attr_value, attr_group, sort_order, attr_unit, attr_type, is_required, allowed_values) VALUES ($company,$id,$k,$v,$g,$s,$u,$t,$r,$av)"
            : "INSERT INTO item_attributes (company_id, item_id, attr_key, attr_value, attr_group, sort_order) VALUES ($company,$id,$k,$v,$g,$s)";
        Add(cmd, "$company", company); Add(cmd, "$id", itemId);
        Add(cmd, "$k", a.Key.Trim()); Add(cmd, "$v", a.Value ?? ""); Add(cmd, "$g", a.Group ?? "");
        Add(cmd, "$s", a.SortOrder);
        if (extended)
        {
            Add(cmd, "$u", a.Unit ?? ""); Add(cmd, "$t", string.IsNullOrWhiteSpace(a.ValueType) ? "Text" : a.ValueType.Trim());
            Add(cmd, "$r", DatabaseRuntime.IsPostgreSql() ? a.IsRequired : a.IsRequired ? 1 : 0);
            Add(cmd, "$av", a.AllowedValues ?? "");
        }
    }

    /// <summary>Specifications of one item (item_attributes rows).</summary>
    public static List<MatAttrRow> LoadAttributes(long itemId)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return new();
        EnsureSchema();
        using var connection = Open(cs);
        var rec = new MatRec { Id = itemId };
        LoadChildren(connection, rec);
        return rec.Attributes;
    }

    /// <summary>Attribute count + summary per item for the specs window table.</summary>
    public static Dictionary<long, (int Count, string Summary)> SpecSummaryMap()
    {
        var result = new Dictionary<long, (int, string)>();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return result;
        EnsureSchema();
        using var connection = Open(cs);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT item_id, attr_key, attr_value FROM item_attributes WHERE company_id=$company ORDER BY item_id, sort_order, attr_key";
        Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty);
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            var id = Convert.ToInt64(rd.GetValue(0), CultureInfo.InvariantCulture);
            var part = $"{rd.GetValue(1)}: {rd.GetValue(2)}";
            result[id] = result.TryGetValue(id, out var cur)
                ? (cur.Item1 + 1, cur.Item2.Length > 160 ? cur.Item2 : cur.Item2 + " · " + part)
                : (1, part);
        }
        return result;
    }

    /// <summary>Standard specification columns editable from the specs
    /// window (allow-list; identifiers never come from user input).</summary>
    public static readonly IReadOnlyDictionary<string, bool> SpecStandardColumns =
        new Dictionary<string, bool>
        {
            ["brand"] = false, ["model"] = false, ["color"] = false,
            ["size_spec"] = false, ["grade"] = false, ["origin_country"] = false,
            ["manufacturer"] = false, ["description"] = false, ["spec_sheet"] = false,
            ["tags"] = false, ["weight_unit"] = false, ["dim_unit"] = false,
            ["volume_unit"] = false,
            ["weight_net"] = true, ["weight_gross"] = true, ["length"] = true,
            ["width"] = true, ["height"] = true, ["volume"] = true,
            ["warranty_months"] = true
        };

    /// <summary>Validates specification rows; returns an error code or null.</summary>
    public static string? ValidateAttrs(IReadOnlyList<MatAttrRow> attrs)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in attrs)
        {
            if (string.IsNullOrWhiteSpace(a.Key)) return "KeyRequired";
            if (!seen.Add(a.Key.Trim())) return "DuplicateKey:" + a.Key.Trim();
            var type = string.IsNullOrWhiteSpace(a.ValueType) ? "Text" : a.ValueType.Trim();
            if (type is not ("Text" or "Number" or "Integer" or "Bool" or "Date" or "List"))
                return "BadType:" + a.Key.Trim();
            var value = (a.Value ?? "").Trim();
            if (a.IsRequired && value.Length == 0) return "ValueRequired:" + a.Key.Trim();
            if (value.Length == 0) continue;
            var ok = type switch
            {
                "Number" => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _),
                "Integer" => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
                "Bool" => value is "1" or "0" or "True" or "False" or "true" or "false",
                "Date" => DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                "List" => (a.AllowedValues ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase)),
                _ => true
            };
            if (!ok) return "BadValue:" + a.Key.Trim();
        }
        return null;
    }

    /// <summary>
    /// Saves specifications for one or many items in ONE transaction
    /// (Man 2026-12-25 specs window): standard fields present in
    /// <paramref name="standard"/> are written to every selected item;
    /// attribute rows replace the whole set for a single item, and are
    /// upserted by key for many items (other specs of each item stay).
    /// </summary>
    public static void SaveSpecs(
        IReadOnlyList<long> itemIds,
        IReadOnlyDictionary<string, string?> standard,
        IReadOnlyList<MatAttrRow> attrs,
        bool replaceAttrs)
    {
        RequireCardPermission(PermCat.Inventory.ItemUpdate);
        if (itemIds.Count == 0) throw new InvalidOperationException("No item selected.");
        if (ValidateAttrs(attrs) is { } error)
            throw new InvalidOperationException("Invalid specification: " + error);
        foreach (var key in standard.Keys)
            if (!SpecStandardColumns.ContainsKey(key))
                throw new InvalidOperationException("Unknown specification field: " + key);
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("No connection to the current company database.");
        EnsureSchema();
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        var actor = AppState.CurrentUser?.Username ?? "system";
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        var extended = AttrColumnsExist(connection, tx);
        foreach (var itemId in itemIds)
        {
            if (standard.Count > 0)
            {
                using var update = connection.CreateCommand();
                update.Transaction = tx;
                var sets = new List<string>();
                var i = 0;
                foreach (var (column, raw) in standard)
                {
                    var param = "$p" + i++;
                    sets.Add($"{column}={param}");
                    if (SpecStandardColumns[column])
                    {
                        if (!decimal.TryParse((raw ?? "").Trim(), NumberStyles.Number,
                                CultureInfo.InvariantCulture, out var number) || number < 0)
                            throw new InvalidOperationException("Invalid number for " + column);
                        Add(update, param, column == "warranty_months" ? (object)(int)number : number);
                    }
                    else Add(update, param, string.IsNullOrWhiteSpace(raw) ? DBNull.Value : raw.Trim());
                }
                sets.Add("updated_by=$actor");
                sets.Add("updated_at=CURRENT_TIMESTAMP");
                update.CommandText =
                    $"UPDATE items SET {string.Join(", ", sets)} WHERE company_id=$company AND item_id=$id";
                Add(update, "$actor", actor); Add(update, "$company", company); Add(update, "$id", itemId);
                if (update.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("Item no longer exists: " + itemId);
            }
            if (replaceAttrs)
            {
                using var del = connection.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM item_attributes WHERE company_id=$company AND item_id=$id";
                Add(del, "$company", company); Add(del, "$id", itemId);
                del.ExecuteNonQuery();
            }
            foreach (var attr in attrs)
            {
                if (!replaceAttrs)
                {
                    using var del = connection.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM item_attributes WHERE company_id=$company AND item_id=$id AND attr_key=$k";
                    Add(del, "$company", company); Add(del, "$id", itemId); Add(del, "$k", attr.Key.Trim());
                    del.ExecuteNonQuery();
                }
                using var insert = connection.CreateCommand();
                insert.Transaction = tx;
                InsertAttr(insert, company, itemId, attr, extended);
                insert.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    /// <summary>Deletes one specification key from many items (bulk edit).</summary>
    public static void DeleteSpecKey(IReadOnlyList<long> itemIds, string key)
    {
        RequireCardPermission(PermCat.Inventory.ItemUpdate);
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs) || itemIds.Count == 0 || string.IsNullOrWhiteSpace(key)) return;
        EnsureSchema();
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        foreach (var itemId in itemIds)
        {
            using var del = connection.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM item_attributes WHERE company_id=$company AND item_id=$id AND attr_key=$k";
            Add(del, "$company", AppState.CurrentCompanyCode ?? string.Empty);
            Add(del, "$id", itemId); Add(del, "$k", key.Trim());
            del.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static void LoadChildren(DbConnection connection, MatRec rec)
    {
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = AttrColumnsExist(connection)
                ? "SELECT attr_id, attr_key, attr_value, attr_group, sort_order, attr_unit, attr_type, is_required, allowed_values FROM item_attributes WHERE company_id=$company AND item_id=$id ORDER BY sort_order, attr_key"
                : "SELECT attr_id, attr_key, attr_value, attr_group, sort_order FROM item_attributes WHERE company_id=$company AND item_id=$id ORDER BY sort_order, attr_key";
            Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(cmd, "$id", rec.Id);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) rec.Attributes.Add(MapAttr(rd));
        }
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT barcode_id, barcode, barcode_type, unit_name FROM item_extra_barcodes WHERE company_id=$company AND item_id=$id";
            Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(cmd, "$id", rec.Id);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) rec.ExtraBarcodes.Add(new MatBarcode { Id = Convert.ToInt64(rd.GetValue(0), CultureInfo.InvariantCulture), Barcode = rd.GetValue(1)?.ToString() ?? "", BarcodeType = rd.GetValue(2)?.ToString() ?? "EAN", UnitName = rd.IsDBNull(3) ? null : rd.GetValue(3)?.ToString() });
        }
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT price_id, price_level, price, currency, unit_name, valid_from, valid_to FROM item_price_list WHERE company_id=$company AND item_id=$id";
            Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(cmd, "$id", rec.Id);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) rec.PriceLines.Add(new MatPriceLine { Id = Convert.ToInt64(rd.GetValue(0), CultureInfo.InvariantCulture), PriceLevel = rd.GetValue(1)?.ToString() ?? "", Price = rd.IsDBNull(2) ? 0m : Convert.ToDecimal(rd.GetValue(2), CultureInfo.InvariantCulture), Currency = rd.GetValue(3)?.ToString() ?? "", UnitName = rd.IsDBNull(4) ? null : rd.GetValue(4)?.ToString(), ValidFrom = rd.IsDBNull(5) ? null : rd.GetValue(5)?.ToString(), ValidTo = rd.IsDBNull(6) ? null : rd.GetValue(6)?.ToString() });
        }
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT id, supplier_code, supplier_item_code, lead_time_days, min_order_qty, is_preferred FROM item_suppliers WHERE company_id=$company AND item_id=$id";
            Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(cmd, "$id", rec.Id);
            using var rd = cmd.ExecuteReader();
            while (rd.Read()) rec.Suppliers.Add(new MatSupplier { Id = Convert.ToInt64(rd.GetValue(0), CultureInfo.InvariantCulture), SupplierCode = rd.GetValue(1)?.ToString() ?? "", SupplierItemCode = rd.IsDBNull(2) ? null : rd.GetValue(2)?.ToString(), LeadTimeDays = rd.IsDBNull(3) ? 0 : Convert.ToInt32(rd.GetValue(3), CultureInfo.InvariantCulture), MinOrderQty = rd.IsDBNull(4) ? 0m : Convert.ToDecimal(rd.GetValue(4), CultureInfo.InvariantCulture), IsPreferred = ReadBool(rd, 5) });
        }
    }

    private static void SaveChildren(DbConnection connection, DbTransaction tx, MatRec rec)
    {
        foreach (var a in rec.Attributes)
        {
            using var cmd = connection.CreateCommand(); cmd.Transaction = tx;
            InsertAttr(cmd, AppState.CurrentCompanyCode ?? string.Empty, rec.Id, a, AttrColumnsExist(connection, tx));
            cmd.ExecuteNonQuery();
        }
        foreach (var b in rec.ExtraBarcodes)
        {
            using var cmd = connection.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO item_extra_barcodes (company_id, item_id, barcode, barcode_type, unit_name) VALUES ($company,$id,$b,$t,$u)";
            Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(cmd, "$id", rec.Id); Add(cmd, "$b", b.Barcode); Add(cmd, "$t", b.BarcodeType); Add(cmd, "$u", (object?)b.UnitName ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        foreach (var p in rec.PriceLines)
        {
            using var cmd = connection.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO item_price_list (company_id, item_id, price_level, price, currency, unit_name, valid_from, valid_to) VALUES ($company,$id,$l,$p,$c,$u,$f,$t)";
            Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(cmd, "$id", rec.Id); Add(cmd, "$l", p.PriceLevel); Add(cmd, "$p", p.Price); Add(cmd, "$c", p.Currency); Add(cmd, "$u", (object?)p.UnitName ?? DBNull.Value); Add(cmd, "$f", (object?)p.ValidFrom ?? DBNull.Value); Add(cmd, "$t", (object?)p.ValidTo ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        foreach (var s in rec.Suppliers)
        {
            using var cmd = connection.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO item_suppliers (company_id, item_id, supplier_code, supplier_item_code, lead_time_days, min_order_qty, is_preferred) VALUES ($company,$id,$sc,$si,$lt,$mq,$pr)";
            Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty); Add(cmd, "$id", rec.Id); Add(cmd, "$sc", s.SupplierCode); Add(cmd, "$si", (object?)s.SupplierItemCode ?? DBNull.Value); Add(cmd, "$lt", s.LeadTimeDays); Add(cmd, "$mq", s.MinOrderQty); Add(cmd, "$pr", s.IsPreferred ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    private static DbConnection Open(string connectionString)
    {
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }

	private static void EnsureGroupCardSchema(DbConnection conn)
	{
		using var command = conn.CreateCommand();
		command.CommandText = DatabaseRuntime.IsPostgreSql()
			? """
			  SELECT COUNT(*) FROM information_schema.tables
			  WHERE table_schema = current_schema()
			    AND table_name IN ('item_groups', 'item_group_sequences')
			  """
			: """
			  SELECT COUNT(*) FROM sqlite_master
			  WHERE type = 'table'
			    AND name IN ('item_groups', 'item_group_sequences')
			  """;
		if (Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 2)
			throw new InvalidOperationException("Item-group schema is missing. Apply the provider migrations under dba/mig.");

		// kind discriminator (migration 192): 'class' vs 'itemsGroup'.
		// Databases that have not applied 192 yet get the column here
		// with the class default; the migration backfills itemsGroup
		// rows from promotion/group usage.
		using var kindCheck = conn.CreateCommand();
		kindCheck.CommandText = DatabaseRuntime.IsPostgreSql()
			? "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'item_groups' AND column_name = 'kind'"
			: "SELECT COUNT(*) FROM pragma_table_info('item_groups') WHERE name = 'kind'";
		if (Convert.ToInt32(kindCheck.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) == 0)
		{
			// Schema provisioning on a pre-192 database: must not
			// break opening/viewing in read-only (slice E).
			using var system = WriteGate.SystemScope("group kind schema provisioning");
			using var addKind = conn.CreateCommand();
			addKind.CommandText =
				"ALTER TABLE item_groups ADD COLUMN kind TEXT NOT NULL DEFAULT 'class'";
			addKind.ExecuteNonQuery();
		}
	}

	// ====================================================================
	// Warehouse master
	// ====================================================================

	/// <summary>
	/// Warehouse master row for WhsWin.
	///
	/// Data contract:
	///   Id         - internal primary key (warehouse_id), never shown to the user
	///   Code       - system-generated numeric warehouse code (unique per company)
	///   CardNo     - user-entered numeric warehouse number (unique per company when &gt; 0)
	///   ParentCode - Code of the parent warehouse, or null for a root warehouse
	/// </summary>
	public sealed class WarehouseRec
	{
		public long Id { get; set; }

		/// <summary>System-generated numeric warehouse code (read-only in UI).</summary>
		public long Code { get; set; }

		/// <summary>User-entered numeric warehouse number. 0 means not assigned.</summary>
		public long CardNo { get; set; }

		public string Name { get; set; } = "";
		public string NameEn { get; set; } = "";

		/// <summary>Code of the parent warehouse, or null for a root warehouse.</summary>
		public long? ParentCode { get; set; }

		public bool IsDefault { get; set; }
		public bool IsActive { get; set; } = true;
		public bool IsDeleted { get; set; }

		public string? Address { get; set; }
		public string? City { get; set; }
		public string? Region { get; set; }
		public string? Country { get; set; }
		public string? Phone { get; set; }
		public string? Aisle { get; set; }
		public string? Rack { get; set; }
		public string? Shelf { get; set; }
		public string? Notes { get; set; }

		/// <summary>UI label used by ComboBox and TreeView.</summary>
		public string Display
		{
			get
			{
				// Sentinel entry used by the parent ComboBox ("no parent").
				if (Id == 0)
					return "(No Parent)";

				var codeText = Code.ToString(CultureInfo.InvariantCulture);

				if (!string.IsNullOrWhiteSpace(Name))
					return LangDirSv.WesternDigits($"{codeText} - {Name.Trim()}");

				if (!string.IsNullOrWhiteSpace(NameEn))
					return LangDirSv.WesternDigits($"{codeText} - {NameEn.Trim()}");

				return codeText;
			}
		}

		/// <summary>Never surface the internal type name in a field:
		/// any combo/list without DisplayMemberPath shows Display.</summary>
		public override string ToString() => Display;
	}

	internal static void EnsureWarehouseSchema(DbConnection conn)
	{
		using var command = conn.CreateCommand();
		command.CommandText = DatabaseRuntime.IsPostgreSql()
			? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'warehouses';"
			: "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'warehouses';";
		if (Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 1)
			throw new InvalidOperationException("Warehouse schema is missing. Apply the provider migrations under dba/mig.");
	}

	private static string RequireCurrentCompanyCode()
	{
		var company = AppState.CurrentCompanyCode?.Trim();

		if (string.IsNullOrWhiteSpace(company))
			throw new InvalidOperationException(
				"WHS-005: No current company is selected.");

		return company;
	}

	private static void LogWarehouseError(string operation, Exception ex)
	{
		try
		{
			var path =
				AppHost.Logging?.LogFilePath ??
				Path.Combine(
					LogServ.ResolveLogDirectory(),
					LogServ.OperationalLogFileName);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);

			var text =
				$"[{AppClock.LocalNow:yyyy-MM-dd HH:mm:ss}] " +
				$"[Warehouse] [{operation}] " +
				$"{ex}\r\n";

			File.AppendAllText(path, text);
		}
		catch (Exception exL1582)
		{
			AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL1582, "Inventory.LogWarehouseError");
			// Logging must never break the application.
		}
	}

	/// <summary>
	/// Loads active warehouses for the current company. If the company has no
	/// active warehouse, a default "Main" warehouse is created with warehouse_code = 1.
	/// </summary>
	public static List<WarehouseRec> LoadWarehouses()
	{
		try
		{
			var cs = DatabaseRuntime.GetConnectionString();

			if (string.IsNullOrWhiteSpace(cs))
			{
				throw new InvalidOperationException(
					"WHS-004: Current company database connection is unavailable.");
			}

			var company = RequireCurrentCompanyCode();

			using var conn = Open(cs);
			EnsureWarehouseSchema(conn);

			var result = ReadActiveWarehouses(conn, company);

			if (result.Count == 0)
			{
				// Seed provisioning for a company with no warehouse
				// yet; viewing must not fail in read-only (slice E).
				using var system = WriteGate.SystemScope("main warehouse seed");
				result = InsertMainWarehouse(conn, company);
			}

			return result;
		}
		catch (Exception ex)
		{
			LogWarehouseError("LoadWarehouses", ex);

			throw new InvalidOperationException(
				$"WHS-003: Failed to load warehouses. {ex.Message}",
				ex);
		}
	}

	/// <summary>
	/// Loads ALL non-deleted warehouses (active and inactive) for the current
	/// company, without the auto-create side effect of <see cref="LoadWarehouses"/>.
	/// Master-data windows (WhsWin) must use this: the consumer loader filters
	/// is_active = 1, which made deactivated warehouses vanish from the very
	/// window that manages them (they could never be reactivated).
	/// </summary>
	public static List<WarehouseRec> LoadAllWarehouses()
	{
		var cs = DatabaseRuntime.GetConnectionString();

		if (string.IsNullOrWhiteSpace(cs))
		{
			throw new InvalidOperationException(
				"WHS-004: Current company database connection is unavailable.");
		}

		var company = RequireCurrentCompanyCode();

		using var conn = Open(cs);
		EnsureWarehouseSchema(conn);

		return ReadActiveWarehouses(conn, company, activeOnly: false);
	}

	private static List<WarehouseRec> ReadActiveWarehouses(
		DbConnection conn,
		string company,
		bool activeOnly = true)
	{
		var result = new List<WarehouseRec>();

		using var cmd = conn.CreateCommand();

		cmd.CommandText = @"
			SELECT
				warehouse_id,
				card_no,
				warehouse_code,
				warehouse_name_ar,
				warehouse_name_en,
				parent_code,
				is_default,
				is_active,
				address_line1,
				city,
				region,
				country,
				phone,
				aisle,
				rack,
				shelf,
				notes
			FROM warehouses
			WHERE company_id = $co
			  AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))
			  " + (activeOnly ? "AND is_active = 1" : string.Empty) + @"
			ORDER BY warehouse_id;";

		Add(cmd, "$co", company);

		using var rd = cmd.ExecuteReader();

		while (rd.Read())
			result.Add(MapWarehouse(rd));

		return result;
	}

	private static WarehouseRec MapWarehouse(DbDataReader rd)
	{
		var id = rd.IsDBNull(0) ? 0L : SafeLong(rd.GetValue(0));

		return new WarehouseRec
		{
			Id = id,

			CardNo = rd.IsDBNull(1) ? 0L : SafeLong(rd.GetValue(1)),

			Code = rd.IsDBNull(2) ? 0L : SafeLong(rd.GetValue(2)),

			Name = rd.IsDBNull(3)
				? ""
				: rd.GetValue(3)?.ToString() ?? "",

			NameEn = rd.IsDBNull(4)
				? ""
				: rd.GetValue(4)?.ToString() ?? "",

			ParentCode = rd.IsDBNull(5) ? (long?)null : SafeLong(rd.GetValue(5)),

			IsDefault = !rd.IsDBNull(6) && SafeBool(rd.GetValue(6)),

			IsActive = rd.IsDBNull(7) || SafeBool(rd.GetValue(7)),

			IsDeleted = false,

			Address = rd.IsDBNull(8)  ? null : rd.GetValue(8)?.ToString(),
			City    = rd.IsDBNull(9)  ? null : rd.GetValue(9)?.ToString(),
			Region  = rd.IsDBNull(10) ? null : rd.GetValue(10)?.ToString(),
			Country = rd.IsDBNull(11) ? null : rd.GetValue(11)?.ToString(),
			Phone   = rd.IsDBNull(12) ? null : rd.GetValue(12)?.ToString(),
			Aisle   = rd.IsDBNull(13) ? null : rd.GetValue(13)?.ToString(),
			Rack    = rd.IsDBNull(14) ? null : rd.GetValue(14)?.ToString(),
			Shelf   = rd.IsDBNull(15) ? null : rd.GetValue(15)?.ToString(),
			Notes   = rd.IsDBNull(16) ? null : rd.GetValue(16)?.ToString()
		};
	}

	private static List<WarehouseRec> InsertMainWarehouse(
		DbConnection conn,
		string company)
	{
		// Never pass warehouse_id explicitly: on PostgreSQL it would desynchronize
		// the BIGSERIAL sequence and break every subsequent insert.
		using (var tx = conn.BeginTransaction())
		{
			try
			{
				using (var ins = conn.CreateCommand())
				{
					ins.Transaction = tx;

					ins.CommandText = DatabaseRuntime.IsPostgreSql()
						? @"
							INSERT INTO warehouses
							  (company_id, card_no, warehouse_code,
							   warehouse_name_ar, warehouse_name_en,
							   is_default, is_active, is_deleted, created_at)
							VALUES
							  ($co, 0, 1, 'Main', 'Main', 1, 1, 0, NOW());"
						: @"
							INSERT INTO warehouses
							  (company_id, card_no, warehouse_code,
							   warehouse_name_ar, warehouse_name_en,
							   is_default, is_active, is_deleted, created_at)
							VALUES
							  ($co, 0, 1, 'Main', 'Main', 1, 1, 0, CURRENT_TIMESTAMP);";

					Add(ins, "$co", company);

					var affected = ins.ExecuteNonQuery();

					if (affected != 1)
					{
						throw new InvalidOperationException(
							"WHS-008: Main warehouse insert affected zero rows.");
					}
				}

				tx.Commit();
			}
			catch
			{
				try { tx.Rollback(); } catch (Exception exL1766) {
					AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL1766, "Inventory.InsertMainWarehouse"); /* ignored */ }
				throw;
			}
		}

		return ReadActiveWarehouses(conn, company);
	}

	/// <summary>
	/// Returns the next system-generated numeric warehouse code for the current
	/// company. Numbers are contiguous and start at 1 (no zero-padding).
	/// </summary>
	public static long NextWarehouseCardNo()
	{
		var cs = DatabaseRuntime.GetConnectionString();
		if (string.IsNullOrWhiteSpace(cs))
			throw new InvalidOperationException("WHS-004: Current company database connection is unavailable.");
		var company = RequireCurrentCompanyCode();
		using var conn = Open(cs);
		EnsureWarehouseSchema(conn);
		using var tx = conn.BeginTransaction();
		using var cmd = conn.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = "SELECT COALESCE(MAX(card_no), 0) FROM warehouses WHERE company_id = $co;";
		Add(cmd, "$co", company);
		var maximum = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
		var reserved = SequenceAllocator.PeekMax(conn, tx, company, "WH-CARD");
		tx.Commit();
		return checked(Math.Max(maximum, reserved) + 1);
	}

	public static long NextWarehouseCode()
	{
		var cs = DatabaseRuntime.GetConnectionString();

		if (string.IsNullOrWhiteSpace(cs))
		{
			throw new InvalidOperationException(
				"WHS-004: Current company database connection is unavailable.");
		}

		var company = RequireCurrentCompanyCode();

		using var conn = Open(cs);
		EnsureWarehouseSchema(conn);

		using var cmd = conn.CreateCommand();

		cmd.CommandText = @"
			SELECT COALESCE(MAX(warehouse_code), 0)
			FROM warehouses
			WHERE company_id = $co;";

		Add(cmd, "$co", company);

		var max = Convert.ToInt64(
			cmd.ExecuteScalar() ?? 0L,
			CultureInfo.InvariantCulture);

		// Preview only (nothing consumed): the WH counter and binned
		// warehouses both keep their codes reserved (NUMBERING_STUDY).
		var stored = SequenceAllocator.Peek(conn, null!, company, "WH", 0);
		if (stored > max) max = stored;

		return checked(max + 1);
	}

	/// <summary>
	/// Insert or update a warehouse for the current company.
	/// Both operations are transactional and verify the affected row.
	/// </summary>
	public static WarehouseRec SaveWarehouse(
		WarehouseRec rec,
		bool isNew)
	{
		RequireCardPermission(isNew ? PermCat.Inventory.WarehouseCreate : PermCat.Inventory.WarehouseUpdate);
		ArgumentNullException.ThrowIfNull(rec);

		if (rec.CardNo <= 0)
		{
			throw new ArgumentException(
				"WHS-006: Warehouse number is required and must be positive.",
				nameof(rec));
		}

		if (string.IsNullOrWhiteSpace(rec.Name)
			&& string.IsNullOrWhiteSpace(rec.NameEn))
		{
			throw new ArgumentException(
				"WHS-007: Warehouse name is required.",
				nameof(rec));
		}

		var cs = DatabaseRuntime.GetConnectionString();

		if (string.IsNullOrWhiteSpace(cs))
		{
			throw new InvalidOperationException(
				"WHS-004: Current company database connection is unavailable.");
		}

		try
		{
			var company = RequireCurrentCompanyCode();

			using var conn = Open(cs);
			EnsureWarehouseSchema(conn);

			using var tx = conn is SqliteConnection sqlite
				? sqlite.BeginTransaction(deferred: false)
				: conn.BeginTransaction();

			try
			{
				if (isNew)
				{
					// CardNo is a lifetime warehouse-card identity. The form shows
					// a non-consuming preview; reserve it only inside this insert
					// transaction so concurrent creators receive distinct numbers.
					using var maxCard = conn.CreateCommand();
					maxCard.Transaction = tx;
					maxCard.CommandText = "SELECT COALESCE(MAX(card_no), 0) FROM warehouses WHERE company_id = $co;";
					Add(maxCard, "$co", company);
					var maximum = Convert.ToInt64(maxCard.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
					var reserved = SequenceAllocator.PeekMax(conn, tx, company, "WH-CARD");
					var preview = checked(Math.Max(maximum, reserved) + 1);
					if (rec.CardNo == preview)
						rec.CardNo = SequenceAllocator.Allocate(conn, tx, DatabaseRuntime.IsPostgreSql(),
							company, "WH-CARD", 0, Math.Max(maximum, reserved));
				}
				EnsureCardNoIsUnique(conn, tx, company, rec, isNew);

				if (rec.IsDefault)
					ClearDefaultFlag(conn, tx, company);

				if (isNew)
					InsertWarehouse(conn, tx, company, rec);
				else
					UpdateWarehouse(conn, tx, company, rec);

				tx.Commit();
				return rec;
			}
			catch
			{
				try { tx.Rollback(); } catch (Exception exL1869) {
					AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL1869, "Inventory.SaveWarehouse"); /* ignored */ }
				throw;
			}
		}
		catch (Exception ex)
		{
			LogWarehouseError(
				isNew ? "SaveWarehouse.Insert" : "SaveWarehouse.Update",
				ex);

			throw;
		}
	}

	private static void EnsureCardNoIsUnique(
		DbConnection conn,
		DbTransaction tx,
		string company,
		WarehouseRec rec,
		bool isNew)
	{
		if (rec.CardNo <= 0)
			return;

		using var chk = conn.CreateCommand();
		chk.Transaction = tx;

		chk.CommandText = isNew
			? @"SELECT COUNT(1) FROM warehouses
				WHERE company_id = $co AND card_no = $card;"
			: @"SELECT COUNT(1) FROM warehouses
				WHERE company_id = $co AND card_no = $card
				  AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false')) AND warehouse_id <> $id;";

		Add(chk, "$co",   company);
		Add(chk, "$card", rec.CardNo);

		if (!isNew)
			Add(chk, "$id", rec.Id);

		var count = Convert.ToInt64(
			chk.ExecuteScalar() ?? 0L,
			CultureInfo.InvariantCulture);

		if (count > 0)
		{
			throw new InvalidOperationException(
				"WHS-006: Warehouse number already exists for this company.");
		}
	}

	private static void ClearDefaultFlag(
		DbConnection conn,
		DbTransaction tx,
		string company)
	{
		using var clr = conn.CreateCommand();
		clr.Transaction = tx;

		clr.CommandText = @"
			UPDATE warehouses
			SET is_default = 0
			WHERE company_id = $co
			  AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'));";

		Add(clr, "$co", company);
		clr.ExecuteNonQuery();
	}

	private static void InsertWarehouse(
		DbConnection conn,
		DbTransaction tx,
		string company,
		WarehouseRec rec)
	{
		// Assign the next system code inside the same transaction.
		long nextCode;

		using (var seq = conn.CreateCommand())
		{
			seq.Transaction = tx;

			seq.CommandText = @"
				SELECT COALESCE(MAX(warehouse_code), 0)
				FROM warehouses
				WHERE company_id = $co;";

			Add(seq, "$co", company);

			var seed = Convert.ToInt64(
				seq.ExecuteScalar() ?? 0L,
				CultureInfo.InvariantCulture);

			nextCode = SequenceAllocator.Allocate(conn, tx, DatabaseRuntime.IsPostgreSql(), company, "WH", 0, seed);
		}

		rec.Code = nextCode;

		using var ins = conn.CreateCommand();
		ins.Transaction = tx;

		var insertSql = @"
			INSERT INTO warehouses
			(
				company_id, card_no, warehouse_code,
				warehouse_name_ar, warehouse_name_en, parent_code,
				address_line1, city, region, country, phone,
				aisle, rack, shelf, notes,
				is_default, is_active, is_deleted, created_at
			)
			VALUES
			(
				$co, $card, $code,
				$na, $ne, $pc,
				$ad, $ci, $re, $cy, $ph,
				$ai, $rk, $sh, $no,
				$def, $act, 0, {0}
			)";

		ins.CommandText = string.Format(
			CultureInfo.InvariantCulture,
			insertSql,
			DatabaseRuntime.IsPostgreSql() ? "NOW()" : "CURRENT_TIMESTAMP");

		if (DatabaseRuntime.IsPostgreSql())
			ins.CommandText += " RETURNING warehouse_id;";

		Add(ins, "$co",   company);
		Add(ins, "$card", rec.CardNo);
		Add(ins, "$code", rec.Code);
		Add(ins, "$na",   rec.Name ?? "");
		Add(ins, "$ne",   rec.NameEn ?? "");
		Add(ins, "$pc",   rec.ParentCode.HasValue
							? (object)rec.ParentCode.Value
							: DBNull.Value);
		Add(ins, "$ad",   (object?)rec.Address ?? DBNull.Value);
		Add(ins, "$ci",   (object?)rec.City    ?? DBNull.Value);
		Add(ins, "$re",   (object?)rec.Region  ?? DBNull.Value);
		Add(ins, "$cy",   (object?)rec.Country ?? DBNull.Value);
		Add(ins, "$ph",   (object?)rec.Phone   ?? DBNull.Value);
		Add(ins, "$ai",   (object?)rec.Aisle   ?? DBNull.Value);
		Add(ins, "$rk",   (object?)rec.Rack    ?? DBNull.Value);
		Add(ins, "$sh",   (object?)rec.Shelf   ?? DBNull.Value);
		Add(ins, "$no",   (object?)rec.Notes   ?? DBNull.Value);
		Add(ins, "$def",  rec.IsDefault ? 1 : 0);
		Add(ins, "$act",  rec.IsActive ? 1 : 0);

		if (DatabaseRuntime.IsPostgreSql())
		{
			var idObj = ins.ExecuteScalar();

			if (idObj == null || idObj is DBNull)
			{
				throw new InvalidOperationException(
					"WHS-008: Warehouse ID was not returned by the database.");
			}

			rec.Id = Convert.ToInt64(idObj, CultureInfo.InvariantCulture);
		}
		else
		{
			var affected = ins.ExecuteNonQuery();

			if (affected != 1)
			{
				throw new InvalidOperationException(
					"WHS-008: Warehouse insert affected zero rows.");
			}

			using var idCmd = conn.CreateCommand();
			idCmd.Transaction = tx;
			idCmd.CommandText = "SELECT last_insert_rowid();";

			rec.Id = Convert.ToInt64(
				idCmd.ExecuteScalar(),
				CultureInfo.InvariantCulture);
		}

		if (rec.Id <= 0)
		{
			throw new InvalidOperationException(
				"WHS-008: Invalid warehouse ID returned.");
		}
	}

	private static void UpdateWarehouse(
		DbConnection conn,
		DbTransaction tx,
		string company,
		WarehouseRec rec)
	{
		if (rec.Id <= 0)
		{
			throw new InvalidOperationException(
				"WHS-009: Invalid warehouse ID.");
		}

		using var upd = conn.CreateCommand();
		upd.Transaction = tx;

		var updateSql = @"
			UPDATE warehouses SET
				card_no           = $card,
				warehouse_name_ar = $na,
				warehouse_name_en = $ne,
				parent_code       = $pc,
				address_line1     = $ad,
				city              = $ci,
				region            = $re,
				country           = $cy,
				phone             = $ph,
				aisle             = $ai,
				rack              = $rk,
				shelf             = $sh,
				notes             = $no,
				is_default        = $def,
				is_active         = $act,
				updated_at        = {0}
			WHERE warehouse_id = $id
			  AND company_id   = $co
			  AND is_deleted   = 0;";

		upd.CommandText = string.Format(
			CultureInfo.InvariantCulture,
			updateSql,
			DatabaseRuntime.IsPostgreSql() ? "NOW()" : "CURRENT_TIMESTAMP");

		Add(upd, "$card", rec.CardNo);
		Add(upd, "$na",   rec.Name ?? "");
		Add(upd, "$ne",   rec.NameEn ?? "");
		Add(upd, "$pc",   rec.ParentCode.HasValue
							? (object)rec.ParentCode.Value
							: DBNull.Value);
		Add(upd, "$ad",   (object?)rec.Address ?? DBNull.Value);
		Add(upd, "$ci",   (object?)rec.City    ?? DBNull.Value);
		Add(upd, "$re",   (object?)rec.Region  ?? DBNull.Value);
		Add(upd, "$cy",   (object?)rec.Country ?? DBNull.Value);
		Add(upd, "$ph",   (object?)rec.Phone   ?? DBNull.Value);
		Add(upd, "$ai",   (object?)rec.Aisle   ?? DBNull.Value);
		Add(upd, "$rk",   (object?)rec.Rack    ?? DBNull.Value);
		Add(upd, "$sh",   (object?)rec.Shelf   ?? DBNull.Value);
		Add(upd, "$no",   (object?)rec.Notes   ?? DBNull.Value);
		Add(upd, "$def",  rec.IsDefault ? 1 : 0);
		Add(upd, "$act",  rec.IsActive ? 1 : 0);
		Add(upd, "$id",   rec.Id);
		Add(upd, "$co",   company);

		var affected = upd.ExecuteNonQuery();

		if (affected != 1)
		{
			throw new KeyNotFoundException(
				$"WHS-010: Warehouse {rec.Id} was not found in the current company database.");
		}
	}

	/// <summary>Soft-delete warehouse by id for the current company.</summary>
	public static void SoftDeleteWarehouse(long id)
	{
		RequireCardPermission(PermCat.Inventory.WarehouseDelete);
		if (id <= 0)
			throw new InvalidOperationException("WHS-002: Warehouse id is required.");

		var cs = DatabaseRuntime.GetConnectionString();
		if (string.IsNullOrWhiteSpace(cs))
			throw new InvalidOperationException("WHS-002: No company database is open.");

		using var conn = Open(cs);
		EnsureWarehouseSchema(conn);

		var company = RequireCurrentCompanyCode();

		// Delete guard: child warehouses or stock on hand block the
		// delete instead of orphaning them.
		using (var guard = conn.CreateCommand())
		{
			guard.CommandText = @"
				SELECT
					(SELECT COUNT(*) FROM warehouses WHERE company_id = $co AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))
						AND parent_code = (SELECT warehouse_code FROM warehouses WHERE warehouse_id = $id AND company_id = $co))
					+ (SELECT COUNT(*) FROM stock_balances WHERE company_id = $co AND warehouse_id = $id AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false')) AND COALESCE(available_qty, 0) <> 0)
					+ (SELECT COUNT(*) FROM item_stock_balances WHERE company_id = $co AND warehouse_id = $id AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false')) AND COALESCE(available_qty, 0) <> 0);";
			Add(guard, "$id", id);
			Add(guard, "$co", company);
			if (Convert.ToInt64(guard.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) > 0)
				throw new InvalidOperationException("WHS-003: Warehouse has child warehouses or stock on hand and cannot be deleted.");
		}

		using var cmd = conn.CreateCommand();

		cmd.CommandText = @"
			UPDATE warehouses
			SET is_deleted = 1,
				is_active  = 0,
				is_default = 0
			WHERE warehouse_id = $id
			  AND company_id   = $co
			  AND is_deleted   = 0;";

		Add(cmd, "$id", id);
		Add(cmd, "$co", company);

		var affected = cmd.ExecuteNonQuery();

		if (affected != 1)
		{
			throw new KeyNotFoundException(
				$"WHS-002: Warehouse {id} was not found or was already deleted.");
		}
	}

	// ====================================================================
	// Items groups (ClsWin)
	// ====================================================================

	public static List<ItemClassRec> LoadItemClasses()
	{
		var result = new List<ItemClassRec>();
		var cs = DatabaseRuntime.GetConnectionString();
		if (string.IsNullOrWhiteSpace(cs)) return result;

		using var conn = Open(cs);
		using var cmd = conn.CreateCommand();
		// item_classes flag columns are INTEGER on both providers.
		var activeValue = "1";
		var notDeletedValue = "0";
		cmd.CommandText = $@"
			SELECT class_id, class_code, name
			FROM item_classes
			WHERE company_id = (
				SELECT company_id FROM companies WHERE company_code = $company LIMIT 1
			  )
			  AND is_active = {activeValue}
			  AND is_deleted = {notDeletedValue}
			ORDER BY class_code;";
		Add(cmd, "$company", AppState.CurrentCompanyCode ?? string.Empty);
		using var reader = cmd.ExecuteReader();
		while (reader.Read())
		{
			result.Add(new ItemClassRec
			{
				Id = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "",
				Code = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
				Name = reader.IsDBNull(2) ? "" : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? ""
			});
		}
		return result;
	}

	/// <summary>
	/// Unit-name suggestions for the item card's units grid autocomplete:
	/// the units master (units_of_measure) merged with the distinct unit
	/// names already saved on items' unit rows, so suggestions are never
	/// empty when units exist anywhere — the master alone can be empty in a
	/// fresh company because nothing else populates it yet.
	/// </summary>
	public static List<string> LoadUnitNameSuggestions()
	{
		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var cs = DatabaseRuntime.GetConnectionString();
		if (string.IsNullOrWhiteSpace(cs)) return new List<string>();

		var company = AppState.CurrentCompanyCode ?? string.Empty;

		using var conn = Open(cs);
		var unitsCompany = ResolveUnitsCompanyId(conn, company);

		// Source 1: the units master. Skipped quietly when the
		// company row is absent: units_of_measure.company_id is
		// the internal companies.company_id, so binding the
		// company code instead would error on PostgreSQL.
		if (unitsCompany != null)
		try
		{
			using var cmd = conn.CreateCommand();
			var activeValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
			var notDeletedValue = DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0";
			cmd.CommandText = $@"
				SELECT uom_code
				FROM units_of_measure
				WHERE company_id = $company
				  AND is_active = {activeValue}
				  AND is_deleted = {notDeletedValue};";
			Add(cmd, "$company", unitsCompany);
			using var reader = cmd.ExecuteReader();
			while (reader.Read())
			{
				var name = reader.IsDBNull(0) ? null : reader.GetValue(0)?.ToString()?.Trim();
				if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
			}
		}
		catch (Exception exUom)
		{
			AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exUom,
				"MatRepo.LoadUnitNameSuggestions.UnitsOfMeasure");
		}

		// Source 2: unit names already saved on items (unit1..unit5).
		try
		{
			using var cmd = conn.CreateCommand();
			cmd.CommandText = @"
				SELECT unit1, unit2, unit3, unit4, unit5, units_json
				FROM items
				WHERE company_id = $company AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'));";
			Add(cmd, "$company", company);
			using var reader = cmd.ExecuteReader();
			while (reader.Read())
			{
				for (var i = 0; i < 5; i++)
				{
					var name = reader.IsDBNull(i) ? null : reader.GetValue(i)?.ToString()?.Trim();
					if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
				}
				// Unlimited units (owner 2026-12-18): units beyond the
				// five legacy columns live only in units_json, so their
				// names must be offered too (Warehouse Inventory unit
				// filter, item-card autocomplete).
				var unitsJson = reader.IsDBNull(5) ? null : reader.GetValue(5)?.ToString();
				if (!string.IsNullOrWhiteSpace(unitsJson))
				{
					try
					{
						using var doc = System.Text.Json.JsonDocument.Parse(unitsJson);
						if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
							foreach (var item in doc.RootElement.EnumerateArray())
								if (item.TryGetProperty("UnitName", out var prop) &&
									prop.ValueKind == System.Text.Json.JsonValueKind.String &&
									prop.GetString()?.Trim() is { Length: > 0 } unitName)
									names.Add(unitName);
					}
					catch (System.Text.Json.JsonException exJson)
					{
						AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exJson,
							"MatRepo.LoadUnitNameSuggestions.UnitsJson");
					}
				}
			}
		}
		catch (Exception exMat)
		{
			AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exMat,
				"MatRepo.LoadUnitNameSuggestions.Items");
		}

		return names.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
	}

	/// <summary>units_of_measure.company_id references
	/// companies.company_id, while the app addresses companies by
	/// company_code — inserting the code ('003') violated the FK on
	/// every item-card save (owner log 2026-12-25, INV-6001).
	/// Resolve code to id; null when the company row is absent, so
	/// callers skip the master instead of crashing after a save.</summary>
	private static string? ResolveUnitsCompanyId(
		System.Data.Common.DbConnection conn, string companyCode)
	{
		using var cmd = conn.CreateCommand();
		cmd.CommandText =
			"SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = $company LIMIT 1;";
		Add(cmd, "$company", companyCode);
		var value = cmd.ExecuteScalar();
		return value is null or DBNull
			? null
			: Convert.ToString(value, CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// Persists unit names typed on the item card into the units
	/// master (units_of_measure) so a newly typed unit becomes a saved
	/// unit that contextual search offers afterwards. Existing names
	/// (case-insensitive) are left untouched.
	/// </summary>
	public static void EnsureUnitNames(IEnumerable<string?> names)
	{
		var wanted = names
			.Where(n => !string.IsNullOrWhiteSpace(n))
			.Select(n => n!.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (wanted.Count == 0) return;
		try
		{
			var cs = DatabaseRuntime.GetConnectionString();
			if (string.IsNullOrWhiteSpace(cs)) return;
			var company = AppState.CurrentCompanyCode ?? string.Empty;
			using var conn = Open(cs);
			var unitsCompany = ResolveUnitsCompanyId(conn, company);
			if (unitsCompany == null) return;
			foreach (var name in wanted)
			{
				using var check = conn.CreateCommand();
				check.CommandText = "SELECT COUNT(*) FROM units_of_measure WHERE company_id = $company AND LOWER(uom_code) = LOWER($name);";
				Add(check, "$company", unitsCompany);
				Add(check, "$name", name);
				if (Convert.ToInt64(check.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0) continue;
				using var insert = conn.CreateCommand();
				insert.CommandText = "INSERT INTO units_of_measure (company_id, uom_code) VALUES ($company, $name);";
				Add(insert, "$company", unitsCompany);
				Add(insert, "$name", name);
				insert.ExecuteNonQuery();
			}
		}
		catch (Exception ex)
		{
			AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex,
				"MatRepo.EnsureUnitNames");
		}
	}

	/// <summary>Classes only (صنف, ClsWin/Class Card).</summary>
	public static List<MatGroupRec> LoadClasses() => LoadGroups("class");

	/// <summary>Items groups only (مجموعات المواد, itemsGroup).</summary>
	public static List<MatGroupRec> LoadItemsGroups() => LoadGroups("itemsGroup");

	/// <summary>All rows, or one kind when <paramref name="kind"/> is
	/// 'class' / 'itemsGroup'. Callers that present one entity must
	/// use LoadClasses/LoadItemsGroups, never the unfiltered list.</summary>
	public static List<MatGroupRec> LoadGroups(string? kind = null)
	{
		var result = new List<MatGroupRec>();

		try
		{
			var cs = DatabaseRuntime.GetConnectionString();

			if (string.IsNullOrWhiteSpace(cs))
				return result;

			using var conn = Open(cs);

			EnsureGroupCardSchema(conn);

			using var cmd = conn.CreateCommand();

			cmd.CommandText = @"
				SELECT
					group_id,
					company_id,
					card_no,
					group_code,
					group_name,
					group_name_en,
					parent_code,
					warehouse,
					notes,
					is_sales_class,
					is_deleted,
					status,
					general_specs,
					image_path,
					created_by,
					created_at,
					updated_by,
					updated_at,
					kind,
					image_data,
					image_mime
				FROM item_groups
				WHERE company_id = $co
				  AND ($kind = '' OR kind = $kind)
				  AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))
				ORDER BY card_no;";

			Add(
				cmd,
				"$co",
				AppState.CurrentCompanyCode ?? string.Empty);
			Add(cmd, "$kind", kind ?? string.Empty);

			using var reader = cmd.ExecuteReader();

			while (reader.Read())
			{
				result.Add(new MatGroupRec
				{
					Id = reader.IsDBNull(0)
						? 0
						: Convert.ToInt64(
							reader.GetValue(0),
							CultureInfo.InvariantCulture),

					CardNo = reader.IsDBNull(2)
						? 0
						: Convert.ToInt64(
							reader.GetValue(2),
							CultureInfo.InvariantCulture),

					Code = reader.IsDBNull(3)
						? ""
						: reader.GetValue(3)?.ToString() ?? "",

					Name = reader.IsDBNull(4)
						? ""
						: reader.GetValue(4)?.ToString() ?? "",

					NameEn = reader.IsDBNull(5)
						? ""
						: reader.GetValue(5)?.ToString() ?? "",

					ParentCode = reader.IsDBNull(6)
						? null
						: reader.GetValue(6)?.ToString(),

					Warehouse = reader.IsDBNull(7)
						? null
						: reader.GetValue(7)?.ToString(),

					Notes = reader.IsDBNull(8)
						? ""
						: reader.GetValue(8)?.ToString() ?? "",

					IsSalesClass =
						!reader.IsDBNull(9) &&
						Convert.ToInt32(
							reader.GetValue(9),
							CultureInfo.InvariantCulture) != 0,

					IsDeleted =
						!reader.IsDBNull(10) &&
						Convert.ToInt32(
							reader.GetValue(10),
							CultureInfo.InvariantCulture) != 0,

					Status = reader.IsDBNull(11)
						? "Active"
						: reader.GetValue(11)?.ToString() ?? "Active",

					GeneralSpecs = reader.FieldCount > 12 && !reader.IsDBNull(12)
						? reader.GetValue(12)?.ToString() ?? ""
						: "",

					ImagePath = reader.FieldCount > 13 && !reader.IsDBNull(13)
						? reader.GetValue(13)?.ToString()
						: null,

					ImageData = reader.FieldCount > 19 && !reader.IsDBNull(19)
						? reader.GetValue(19) as byte[]
						: null,

					ImageMime = reader.FieldCount > 20 && !reader.IsDBNull(20)
						? reader.GetValue(20)?.ToString()
						: null,

					CreatedBy = reader.FieldCount > 14 && !reader.IsDBNull(14)
						? reader.GetValue(14)?.ToString()
						: null,

					CreatedAt = reader.FieldCount > 15 && !reader.IsDBNull(15)
						? reader.GetValue(15)?.ToString()
						: null,

					UpdatedBy = reader.FieldCount > 16 && !reader.IsDBNull(16)
						? reader.GetValue(16)?.ToString()
						: null,

					UpdatedAt = reader.FieldCount > 17 && !reader.IsDBNull(17)
						? reader.GetValue(17)?.ToString()
						: null,

					Kind = reader.FieldCount > 18 && !reader.IsDBNull(18)
						? reader.GetValue(18)?.ToString() ?? "class"
						: "class"
				});
			}
		}
		catch (Exception exL2329)
		{
			AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL2329, "Inventory.LoadGroups");
			// Existing project behavior.
		}

		return result;
	}

	/// <summary>
	/// Display preview for a new item card: the current company's
	/// last saved item serial (including soft-deleted rows, whose
	/// numbers are never reused) + 1. Search/display only; the database
	/// assigns the stored serial transactionally on save.
	/// </summary>
	public static long GetNextItemIdPreview()
	{
		var company = AppState.CurrentCompanyCode ?? string.Empty;
		if (string.IsNullOrWhiteSpace(company))
			throw new InvalidOperationException("Current company is not defined.");

		var cs = DatabaseRuntime.GetConnectionString();
		if (string.IsNullOrWhiteSpace(cs))
			throw new InvalidOperationException("Database connection is not configured.");

		using var conn = Open(cs);
		using var cmd = conn.CreateCommand();
		cmd.CommandText = @"
			SELECT COALESCE(MAX(item_id), 0) + 1
			FROM items
			WHERE company_id = $co;";
		Add(cmd, "$co", company);
		return Convert.ToInt64(cmd.ExecuteScalar() ?? 1L, CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// Returns a display preview of the next permanent class-card number.
	/// The actual number is assigned again transactionally when the record is saved.
	/// </summary>
	public static long GetNextGroupCardNoPreview()
	{
		var company = AppState.CurrentCompanyCode ?? string.Empty;
		if (string.IsNullOrWhiteSpace(company))
			throw new InvalidOperationException("Current company is not defined.");

		var cs = DatabaseRuntime.GetConnectionString();
		if (string.IsNullOrWhiteSpace(cs))
			throw new InvalidOperationException("Database connection is not configured.");

		using var conn = Open(cs);
		EnsureGroupCardSchema(conn);
		using var cmd = conn.CreateCommand();
		cmd.CommandText = @"
			SELECT MAX(
				COALESCE((SELECT last_card_no FROM item_group_sequences WHERE company_id = $co), 0),
				COALESCE((SELECT MAX(card_no) FROM item_groups WHERE company_id = $co), 0)
			) + 1;";
		Add(cmd, "$co", company);
		return Convert.ToInt64(cmd.ExecuteScalar() ?? 1L, CultureInfo.InvariantCulture);
	}

	// Gets the next permanent card number for the current company.
	// This number is never reused after deletion.
	private static long NextGroupCardNo(
		DbConnection conn,
		DbTransaction tx)
	{
		var company =
			AppState.CurrentCompanyCode ?? string.Empty;

		if (string.IsNullOrWhiteSpace(company))
			throw new InvalidOperationException(
				"Current company is not defined.");

		// Reconcile the sequence with all existing records (including soft-deleted
		// ones) before incrementing. This safely upgrades older databases where the
		// sequence table is missing a company row or is behind the stored card numbers.
		if (DatabaseRuntime.IsPostgreSql())
		{
			using var sync = conn.CreateCommand();
			sync.Transaction = tx;
			sync.CommandText = @"
				INSERT INTO item_group_sequences (company_id, last_card_no)
				SELECT $co, COALESCE(MAX(card_no), 0)
				FROM item_groups
				WHERE company_id = $co
				ON CONFLICT (company_id) DO UPDATE SET
					last_card_no = GREATEST(
						item_group_sequences.last_card_no,
						EXCLUDED.last_card_no);";
			Add(sync, "$co", company);
			sync.ExecuteNonQuery();
		}
		else
		{
			using var sync = conn.CreateCommand();
			sync.Transaction = tx;
			sync.CommandText = @"
				INSERT OR IGNORE INTO item_group_sequences (company_id, last_card_no)
				SELECT $co, COALESCE(MAX(card_no), 0)
				FROM item_groups
				WHERE company_id = $co;";
			Add(sync, "$co", company);
			sync.ExecuteNonQuery();

			using var reconcile = conn.CreateCommand();
			reconcile.Transaction = tx;
			reconcile.CommandText = @"
				UPDATE item_group_sequences
				SET last_card_no = MAX(
					last_card_no,
					(SELECT COALESCE(MAX(card_no), 0)
					 FROM item_groups WHERE company_id = $co))
				WHERE company_id = $co;";
			Add(reconcile, "$co", company);
			reconcile.ExecuteNonQuery();
		}

		if (DatabaseRuntime.IsPostgreSql())
		{
			using var cmd = conn.CreateCommand();
			cmd.Transaction = tx;

			cmd.CommandText = @"
				INSERT INTO item_group_sequences
					(company_id, last_card_no)
				VALUES
					($co, 1)
				ON CONFLICT (company_id)
				DO UPDATE SET
					last_card_no =
						item_group_sequences.last_card_no + 1
				RETURNING last_card_no;";

			Add(cmd, "$co", company);

			return Convert.ToInt64(
				cmd.ExecuteScalar(),
				CultureInfo.InvariantCulture);
		}

		// SQLite
		using (var update = conn.CreateCommand())
		{
			update.Transaction = tx;

			update.CommandText = @"
				UPDATE item_group_sequences
				SET last_card_no = last_card_no + 1
				WHERE company_id = $co;";

			Add(update, "$co", company);

			var affected = update.ExecuteNonQuery();

			if (affected == 0)
			{
				using var insert = conn.CreateCommand();
				insert.Transaction = tx;

				insert.CommandText = @"
					INSERT INTO item_group_sequences
						(company_id, last_card_no)
					VALUES
						($co, 1);";

				Add(insert, "$co", company);
				insert.ExecuteNonQuery();

				return 1;
			}
		}

		using (var select = conn.CreateCommand())
		{
			select.Transaction = tx;

			select.CommandText = @"
				SELECT last_card_no
				FROM item_group_sequences
				WHERE company_id = $co;";

			Add(select, "$co", company);

			return Convert.ToInt64(
				select.ExecuteScalar(),
				CultureInfo.InvariantCulture);
		}
	}

	public static MatGroupRec SaveGroup(
		MatGroupRec rec,
		bool isNew)
	{
		RequireCardPermission(isNew ? PermCat.Inventory.ClassCreate : PermCat.Inventory.ClassUpdate);
		var cs = DatabaseRuntime.GetConnectionString();

		if (string.IsNullOrWhiteSpace(cs))
			return rec;

		using var conn = Open(cs);

		EnsureGroupCardSchema(conn);

		using var tx = conn.BeginTransaction();

		try
		{
			var company =
				AppState.CurrentCompanyCode ?? string.Empty;

			if (isNew)
			{
				// Generate permanent automatic card number.
				rec.CardNo = NextGroupCardNo(conn, tx);

				using var cmd = conn.CreateCommand();
				cmd.Transaction = tx;

				cmd.CommandText = @"
					INSERT INTO item_groups
					(
						company_id,
						card_no,
						group_code,
						group_name,
						group_name_en,
						parent_code,
						warehouse,
						notes,
						general_specs,
						image_path,
						image_data,
						image_mime,
						is_sales_class,
						kind,
						is_deleted,
						status,
						created_by,
						created_at
					)
					VALUES
					(
						$co,
						$card,
						$c,
						$n,
						$ne,
						$p,
						$w,
						$no,
						$gs,
						$img,
						$imgd,
						$imgm,
						$sc,
						$kind,
						0,
						$st,
						$uby,
						$uat
					);";

				var now = AppClock.UtcNow.ToString("o", CultureInfo.InvariantCulture);
				var user = AppState.CurrentUser?.Username ?? "";

				Add(cmd, "$co", company);
				Add(cmd, "$card", rec.CardNo);
				Add(cmd, "$c", rec.Code);
				Add(cmd, "$n", rec.Name ?? "");
				Add(cmd, "$ne", rec.NameEn ?? "");
				Add(cmd, "$p", (object?)rec.ParentCode ?? DBNull.Value);
				Add(cmd, "$w", (object?)rec.Warehouse ?? DBNull.Value);
				Add(cmd, "$no", rec.Notes ?? "");
				Add(cmd, "$gs", rec.GeneralSpecs ?? "");
				Add(cmd, "$img", (object?)rec.ImagePath ?? DBNull.Value);
				Add(cmd, "$imgd", (object?)rec.ImageData ?? DBNull.Value);
				Add(cmd, "$imgm", (object?)rec.ImageMime ?? DBNull.Value);
				Add(cmd, "$sc", rec.IsSalesClass ? 1 : 0);
				Add(cmd, "$kind", string.Equals(rec.Kind, "itemsGroup", StringComparison.OrdinalIgnoreCase) ? "itemsGroup" : "class");
				Add(cmd, "$st", rec.Status ?? "Active");
				Add(cmd, "$uby", user);
				Add(cmd, "$uat", now);

				cmd.ExecuteNonQuery();

				// Obtain internal database identity.
				using var idCmd = conn.CreateCommand();
				idCmd.Transaction = tx;

				if (DatabaseRuntime.IsPostgreSql())
				{
					idCmd.CommandText = @"
						SELECT group_id
						FROM item_groups
						WHERE company_id = $co
						  AND card_no = $card;";

					Add(idCmd, "$co", company);
					Add(idCmd, "$card", rec.CardNo);

					rec.Id = Convert.ToInt64(
						idCmd.ExecuteScalar(),
						CultureInfo.InvariantCulture);
				}
				else
				{
					idCmd.CommandText =
						"SELECT last_insert_rowid();";

					rec.Id = Convert.ToInt64(
						idCmd.ExecuteScalar(),
						CultureInfo.InvariantCulture);
				}
			}
			else
			{
				// group_code is the key children and items point at:
				// read the old code so a rename can cascade instead of
				// orphaning child groups and member items. The
				// stored KIND is read too: class and itemsGroup
				// are distinct entities sharing this table, codes may
				// overlap across kinds, and an update must never
				// convert one into the other or cascade into the
				// other kind's children/items (owner 2026-12-17).
				string? oldCode = null;
				var storedKind = "class";
				using (var oldCmd = conn.CreateCommand())
				{
					oldCmd.Transaction = tx;
					oldCmd.CommandText = "SELECT group_code, kind FROM item_groups WHERE company_id = $co AND group_id = $id;";
					Add(oldCmd, "$co", company);
					Add(oldCmd, "$id", rec.Id);
					using var oldReader = oldCmd.ExecuteReader();
					if (oldReader.Read())
					{
						oldCode = oldReader.IsDBNull(0) ? null : oldReader.GetValue(0)?.ToString();
						storedKind = oldReader.IsDBNull(1)
							? "class"
							: string.Equals(oldReader.GetValue(1)?.ToString(), "itemsGroup", StringComparison.OrdinalIgnoreCase)
								? "itemsGroup" : "class";
					}
				}
				if (oldCode is null)
					throw new InvalidOperationException("Items group was not saved because it no longer exists.");
				rec.Kind = storedKind;

				using var cmd = conn.CreateCommand();
				cmd.Transaction = tx;

				cmd.CommandText = @"
					UPDATE item_groups
					SET
						group_code = $c,
						group_name = $n,
						group_name_en = $ne,
						parent_code = $p,
						warehouse = $w,
						notes = $no,
						general_specs = $gs,
						image_path = $img,
						image_data = $imgd,
						image_mime = $imgm,
						is_sales_class = $sc,
					kind = $kind,
						status = $st,
						updated_by = $uby,
						updated_at = $uat
					WHERE company_id = $co
					  AND group_id = $id;";

				var now = AppClock.UtcNow.ToString("o", CultureInfo.InvariantCulture);
				var user = AppState.CurrentUser?.Username ?? "";

				Add(cmd, "$co", company);
				Add(cmd, "$id", rec.Id);
				Add(cmd, "$c", rec.Code ?? "");
				Add(cmd, "$n", rec.Name ?? "");
				Add(cmd, "$ne", rec.NameEn ?? "");
				Add(cmd, "$p", (object?)rec.ParentCode ?? DBNull.Value);
				Add(cmd, "$w", (object?)rec.Warehouse ?? DBNull.Value);
				Add(cmd, "$no", rec.Notes ?? "");
				Add(cmd, "$gs", rec.GeneralSpecs ?? "");
				Add(cmd, "$img", (object?)rec.ImagePath ?? DBNull.Value);
				Add(cmd, "$imgd", (object?)rec.ImageData ?? DBNull.Value);
				Add(cmd, "$imgm", (object?)rec.ImageMime ?? DBNull.Value);
				Add(cmd, "$sc", rec.IsSalesClass ? 1 : 0);
				Add(cmd, "$kind", storedKind);
				Add(cmd, "$st", rec.Status ?? "Active");
				Add(cmd, "$uby", user);
				Add(cmd, "$uat", now);

				if (cmd.ExecuteNonQuery() != 1)
					throw new InvalidOperationException("Items group was not saved because it no longer exists.");

				var newCode = rec.Code ?? "";
				if (!string.Equals(oldCode, newCode, StringComparison.Ordinal))
				{
					using var cascade = conn.CreateCommand();
					cascade.Transaction = tx;
					// Kind-scoped: a class rename touches class
					// children + items.class_code only; an
					// items-group rename touches items-group
					// children + items.group_code only. The
					// unscoped cascade rewrote the OTHER entity's
					// items whenever codes overlapped.
					cascade.CommandText = storedKind == "itemsGroup"
						? @"
						UPDATE item_groups SET parent_code = $new WHERE company_id = $co AND kind = 'itemsGroup' AND CAST(parent_code AS TEXT) = $old;
						UPDATE items SET group_code = $new WHERE company_id = $co AND group_code = $old;"
						: @"
						UPDATE item_groups SET parent_code = $new WHERE company_id = $co AND kind = 'class' AND CAST(parent_code AS TEXT) = $old;
						UPDATE items SET class_code = $new WHERE company_id = $co AND class_code = $old;";
					Add(cascade, "$co", company);
					Add(cascade, "$old", oldCode);
					Add(cascade, "$new", newCode);
					cascade.ExecuteNonQuery();
				}
			}

			tx.Commit();
		}
		catch
		{
			try
			{
				tx.Rollback();
			}
			catch (Exception exL2659)
			{
				AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL2659, "Inventory.SaveGroup");
			}

			throw;
		}

		return rec;
	}

	public static string NextGroupCode()
	{
		try
		{
			var cs = DatabaseRuntime.GetConnectionString();

			if (string.IsNullOrWhiteSpace(cs))
				return "0001";

			using var conn = Open(cs);
			using var cmd = conn.CreateCommand();

			cmd.CommandText = @"
				SELECT group_code
				FROM item_groups
				WHERE company_id = $co
				  AND (is_deleted IS NULL OR CAST(is_deleted AS TEXT) IN ('0', 'false'))
				ORDER BY group_code DESC
				LIMIT 1;";

			Add(
				cmd,
				"$co",
				AppState.CurrentCompanyCode ?? "");

			var last = cmd.ExecuteScalar()?.ToString();

			if (string.IsNullOrWhiteSpace(last))
				return "0001";

			if (int.TryParse(last, out var n))
			{
				return (n + 1).ToString(
					"D4",
					CultureInfo.InvariantCulture);
			}

			return "0001";
		}
		catch (Exception exL2708)
		{
			AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL2708, "Inventory.NextGroupCode");
			return "0001";
		}
	}

	public static void SoftDeleteGroup(long id)
	{
		RequireCardPermission(PermCat.Inventory.ClassDelete);
		if (id <= 0)
			throw new ArgumentOutOfRangeException(nameof(id), "Items group id must be positive.");

		var companyCode = AppState.CurrentCompanyCode;
		if (string.IsNullOrWhiteSpace(companyCode))
			throw new InvalidOperationException("A company must be selected before deleting a items group.");

		var cs = DatabaseRuntime.GetConnectionString();
		if (string.IsNullOrWhiteSpace(cs))
			throw new InvalidOperationException("The company database connection is not configured.");

		EnsureSchema();
		using var conn = Open(cs);
		EnsureGroupCardSchema(conn);

		// A group with child groups or items still pointing at it
		// cannot be deleted: they would be orphaned silently. The
		// guard is KIND-scoped (class vs itemsGroup are distinct
		// entities and codes may overlap): a class is blocked by its
		// class children/items, an items group by its group
		// children, items.group_code and membership rows.
		string? groupCode;
		var groupKind = "class";
		using (var lookup = conn.CreateCommand())
		{
			lookup.CommandText = "SELECT group_code, kind FROM item_groups WHERE company_id = $co AND group_id = $id AND COALESCE(is_deleted, 0) = 0";
			Add(lookup, "$co", companyCode);
			Add(lookup, "$id", id);
			using var lookupReader = lookup.ExecuteReader();
			if (lookupReader.Read())
			{
				groupCode = lookupReader.IsDBNull(0) ? null : lookupReader.GetValue(0)?.ToString();
				groupKind = lookupReader.IsDBNull(1)
					? "class"
					: string.Equals(lookupReader.GetValue(1)?.ToString(), "itemsGroup", StringComparison.OrdinalIgnoreCase)
						? "itemsGroup" : "class";
			}
			else
			{
				groupCode = null;
			}
		}
		if (string.IsNullOrWhiteSpace(groupCode))
			throw new InvalidOperationException("The items group was not found in the selected company or has already been deleted.");
		using (var guard = conn.CreateCommand())
		{
			guard.CommandText = groupKind == "itemsGroup"
				? """
				SELECT (SELECT COUNT(*) FROM item_groups WHERE company_id = $co AND kind = 'itemsGroup' AND CAST(parent_code AS TEXT) = $code AND COALESCE(is_deleted, 0) = 0)
				     + (SELECT COUNT(*) FROM items WHERE company_id = $co AND group_code = $code AND COALESCE(is_deleted, FALSE) = FALSE)
				     + (SELECT COUNT(*) FROM item_group_items WHERE company_id = $co AND group_id = $id)
				"""
				: """
				SELECT (SELECT COUNT(*) FROM item_groups WHERE company_id = $co AND kind = 'class' AND CAST(parent_code AS TEXT) = $code AND COALESCE(is_deleted, 0) = 0)
				     + (SELECT COUNT(*) FROM items WHERE company_id = $co AND class_code = $code AND COALESCE(is_deleted, FALSE) = FALSE)
				""";
			Add(guard, "$co", companyCode);
			Add(guard, "$code", groupCode);
			if (groupKind == "itemsGroup")
				Add(guard, "$id", id);
			if (Convert.ToInt64(guard.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
				throw new InvalidOperationException("This group still has child groups or items and cannot be deleted.");
		}

		using var cmd = conn.CreateCommand();

		cmd.CommandText = @"
			UPDATE item_groups
			SET is_deleted = 1,
			    deleted_at = $deletedAt,
			    deleted_by = $deletedBy
			WHERE company_id = $co
			  AND group_id = $id
			  AND COALESCE(is_deleted, 0) = 0;";

		Add(cmd, "$co", companyCode);
		Add(cmd, "$id", id);
		Add(cmd, "$deletedAt", AppClock.UtcNowOffset);
		Add(cmd, "$deletedBy", AppState.CurrentUser?.Username);

		var affected = cmd.ExecuteNonQuery();
		if (affected == 0)
			throw new InvalidOperationException("The items group was not found in the selected company or has already been deleted.");
	}
	}
}
