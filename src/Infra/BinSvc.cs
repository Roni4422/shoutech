using System.Data.Common;
using System.Globalization;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>
/// Warehouse bins, putaway rules and goods in transit (migration 166,
/// Microsoft-friend review item 5). Compared Dynamics 365 Business
/// Central (bins optional per location, bin-mandatory tier, in-transit
/// buffer that cannot be sold), ERPNext (putaway rule = item/warehouse
/// to target location with capacity and priority) and Odoo (most
/// specific rule wins: product before category); adapted as ShouTech's
/// own: bins are an optional sub-location layer inside a warehouse,
/// bin balances/movements are the bin ledger under the warehouse
/// stock ledger and never change warehouse totals, putaway resolves
/// material &gt; category &gt; group then priority then capacity, and
/// in-transit stock is shipped-not-received between two warehouses.
/// Every method runs inside the caller's transaction so bin, stock,
/// GL and document state commit or roll back together. Service /
/// non-stock materials never enter a bin (owner service rule).
/// </summary>
public static class WarehouseBins
{
    public const string TransitShipped = "Shipped";
    public const string TransitPartiallyReceived = "PartiallyReceived";
    public const string TransitReceived = "Received";
    public const string TransitCancelled = "Cancelled";

    public sealed record BinRow(long BinId, long WarehouseId, string BinCode,
        string Zone, string Aisle, string Rack, string Shelf,
        decimal CapacityQty, bool IsDefault, bool IsActive);
    public sealed record PutawaySuggestion(long BinId, string BinCode, long RuleId, string MatchedBy);
    public sealed record TransitRow(string TransitId, string DocumentNo,
        long FromWarehouseId, long ToWarehouseId, long? FromBinId, long? ToBinId,
        long MaterialId, decimal Qty, decimal ReceivedQty, decimal UnitCost, string Status);

    // ------------------------------------------------------------- bins

    public static async Task<long> CreateBinAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, string binCode,
        string zone = "", string aisle = "", string rack = "", string shelf = "",
        decimal capacityQty = 0m, bool isDefault = false, string? actor = null,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        if (string.IsNullOrWhiteSpace(binCode) || capacityQty < 0m)
            throw new AppError(ErrorCodes.BinInvalid,
                $"Bin code '{binCode}' or capacity is invalid.", binCode ?? string.Empty);
        await RequireWarehouseAsync(connection, transaction, isPg, companyId, warehouseId, cancellationToken).ConfigureAwait(false);
        if (isDefault)
            await ExecAsync(connection, transaction,
                $"UPDATE warehouse_bins SET is_default = {(isPg ? "FALSE" : "0")} WHERE company_id = @c AND warehouse_id = @w",
                cancellationToken, ("@c", companyId), ("@w", warehouseId)).ConfigureAwait(false);
        await using var command = CreateCommand(connection, transaction, isPg
            ? """INSERT INTO warehouse_bins (company_id, warehouse_id, bin_code, zone, aisle, rack, shelf, capacity_qty, is_default, created_by) VALUES (@c,@w,@code,@zone,@aisle,@rack,@shelf,@cap,@def,@by) RETURNING bin_id"""
            : """INSERT INTO warehouse_bins (company_id, warehouse_id, bin_code, zone, aisle, rack, shelf, capacity_qty, is_default, created_by) VALUES (@c,@w,@code,@zone,@aisle,@rack,@shelf,@cap,@def,@by); SELECT last_insert_rowid();""");
        Add(command, "@c", companyId); Add(command, "@w", warehouseId);
        Add(command, "@code", binCode.Trim()); Add(command, "@zone", zone ?? "");
        Add(command, "@aisle", aisle ?? ""); Add(command, "@rack", rack ?? "");
        Add(command, "@shelf", shelf ?? ""); Add(command, "@cap", capacityQty);
        Add(command, "@def", isPg ? isDefault : (isDefault ? 1 : 0));
        Add(command, "@by", (object?)actor ?? DBNull.Value);
        try
        {
            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
        }
        catch (DbException ex)
        {
            throw new AppError(ErrorCodes.BinInvalid,
                $"Bin '{binCode}' already exists in this warehouse.", binCode.Trim()) { Source = ex.Source };
        }
    }

    public static async Task<IReadOnlyList<BinRow>> ListBinsAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        var rows = new List<BinRow>();
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT bin_id, warehouse_id, bin_code, zone, aisle, rack, shelf, capacity_qty, is_default, is_active
            FROM warehouse_bins
            WHERE company_id = @c AND warehouse_id = @w AND is_deleted = {(isPg ? "FALSE" : "0")}
            ORDER BY zone, aisle, rack, shelf, bin_code
            """);
        Add(command, "@c", companyId); Add(command, "@w", warehouseId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(new BinRow(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetString(5), reader.GetString(6),
                Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                Convert.ToBoolean(reader.GetValue(8), CultureInfo.InvariantCulture),
                Convert.ToBoolean(reader.GetValue(9), CultureInfo.InvariantCulture)));
        return rows;
    }

    public static async Task<bool> IsBinMandatoryAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        var value = await ScalarAsync(connection, transaction,
            $"SELECT bin_mandatory FROM warehouses WHERE company_id = @c AND warehouse_id = @w AND is_deleted = {(isPg ? "FALSE" : "0")}",
            cancellationToken, ("@c", companyId), ("@w", warehouseId)).ConfigureAwait(false);
        return value is not null and not DBNull
            && Convert.ToBoolean(value, CultureInfo.InvariantCulture);
    }

    /// <summary>Refuses a bin-less movement in a bin-mandatory warehouse.</summary>
    public static async Task RequireBinIfMandatoryAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long? binId,
        CancellationToken cancellationToken = default)
    {
        if (binId is long id)
        {
            await RequireBinAsync(connection, transaction, IsPg(provider), companyId, warehouseId, id, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (await IsBinMandatoryAsync(connection, transaction, provider, companyId, warehouseId, cancellationToken).ConfigureAwait(false))
            throw new AppError(ErrorCodes.BinMandatory,
                $"Warehouse {warehouseId} requires a bin for every stock movement.",
                warehouseId.ToString(CultureInfo.InvariantCulture));
    }

    // ---------------------------------------------------------- putaway

    public static async Task<long> CreatePutawayRuleAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long binId,
        long? materialId = null, string? category = null, string? groupCode = null,
        int priority = 100, decimal capacityQty = 0m, string? actor = null,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        if (materialId is null && string.IsNullOrWhiteSpace(category) && string.IsNullOrWhiteSpace(groupCode))
            throw new AppError(ErrorCodes.PutawayRuleInvalid,
                "Putaway rule names no material, category or group.", "no target");
        if (priority < 1 || capacityQty < 0m)
            throw new AppError(ErrorCodes.PutawayRuleInvalid,
                "Putaway priority or capacity is invalid.", "priority/capacity");
        await RequireBinAsync(connection, transaction, isPg, companyId, warehouseId, binId, cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, transaction, isPg
            ? """INSERT INTO putaway_rules (company_id, warehouse_id, bin_id, material_id, category, group_code, priority, capacity_qty, created_by) VALUES (@c,@w,@b,@m,@cat,@grp,@pri,@cap,@by) RETURNING rule_id"""
            : """INSERT INTO putaway_rules (company_id, warehouse_id, bin_id, material_id, category, group_code, priority, capacity_qty, created_by) VALUES (@c,@w,@b,@m,@cat,@grp,@pri,@cap,@by); SELECT last_insert_rowid();""");
        Add(command, "@c", companyId); Add(command, "@w", warehouseId); Add(command, "@b", binId);
        Add(command, "@m", (object?)materialId ?? DBNull.Value);
        Add(command, "@cat", string.IsNullOrWhiteSpace(category) ? DBNull.Value : category.Trim());
        Add(command, "@grp", string.IsNullOrWhiteSpace(groupCode) ? DBNull.Value : groupCode.Trim());
        Add(command, "@pri", priority); Add(command, "@cap", capacityQty);
        Add(command, "@by", (object?)actor ?? DBNull.Value);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Best putaway bin for a receipt line: material rule beats category
    /// beats group (Odoo specificity), then lowest priority number
    /// (ERPNext), skipping bins whose rule/bin capacity cannot take the
    /// quantity; falls back to the warehouse default bin, else null.
    /// </summary>
    public static async Task<PutawaySuggestion?> SuggestBinAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long materialId, decimal qty,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        string? category = null, groupCode = null;
        await using (var mat = CreateCommand(connection, transaction,
            "SELECT category, group_code FROM materials WHERE material_id = @m"))
        {
            Add(mat, "@m", materialId);
            await using var r = await mat.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                category = r.IsDBNull(0) ? null : r.GetString(0);
                groupCode = r.IsDBNull(1) ? null : r.GetString(1);
            }
        }
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT r.rule_id, r.bin_id, b.bin_code, r.material_id, r.category, r.group_code,
                   r.priority, r.capacity_qty, b.capacity_qty,
                   COALESCE((SELECT SUM(bb.qty) FROM bin_stock_balances bb
                             WHERE bb.company_id = r.company_id AND bb.bin_id = r.bin_id), 0)
            FROM putaway_rules r
            JOIN warehouse_bins b ON b.bin_id = r.bin_id
            WHERE r.company_id = @c AND r.warehouse_id = @w
              AND r.is_active = {(isPg ? "TRUE" : "1")}
              AND b.is_active = {(isPg ? "TRUE" : "1")} AND b.is_deleted = {(isPg ? "FALSE" : "0")}
              AND (r.material_id = @m
                   OR (r.material_id IS NULL AND r.category IS NOT NULL AND r.category = @cat)
                   OR (r.material_id IS NULL AND r.category IS NULL AND r.group_code IS NOT NULL AND r.group_code = @grp))
            """);
        Add(command, "@c", companyId); Add(command, "@w", warehouseId); Add(command, "@m", materialId);
        Add(command, "@cat", (object?)category ?? DBNull.Value);
        Add(command, "@grp", (object?)groupCode ?? DBNull.Value);
        var candidates = new List<(int Rank, int Priority, long RuleId, long BinId, string Code, string By, decimal Room)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var byMaterial = !reader.IsDBNull(3);
                var byCategory = !byMaterial && !reader.IsDBNull(4);
                var ruleCap = Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture);
                var binCap = Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture);
                var used = Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture);
                var cap = ruleCap > 0m && binCap > 0m ? Math.Min(ruleCap, binCap)
                    : Math.Max(ruleCap, binCap);
                var room = cap > 0m ? cap - used : decimal.MaxValue;
                candidates.Add((byMaterial ? 0 : byCategory ? 1 : 2,
                    Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    reader.GetString(2),
                    byMaterial ? "Material" : byCategory ? "Category" : "Group",
                    room));
            }
        }
        var best = candidates.Where(c => c.Room >= qty)
            .OrderBy(c => c.Rank).ThenBy(c => c.Priority).ThenBy(c => c.RuleId)
            .FirstOrDefault();
        if (best.RuleId != 0)
            return new PutawaySuggestion(best.BinId, best.Code, best.RuleId, best.By);
        var fallback = await ScalarAsync(connection, transaction, $"""
            SELECT bin_id FROM warehouse_bins
            WHERE company_id = @c AND warehouse_id = @w AND is_default = {(isPg ? "TRUE" : "1")}
              AND is_active = {(isPg ? "TRUE" : "1")} AND is_deleted = {(isPg ? "FALSE" : "0")}
            ORDER BY bin_id LIMIT 1
            """, cancellationToken, ("@c", companyId), ("@w", warehouseId)).ConfigureAwait(false);
        if (fallback is null or DBNull)
            return null;
        var binId = Convert.ToInt64(fallback, CultureInfo.InvariantCulture);
        var code = await ScalarAsync(connection, transaction,
            "SELECT bin_code FROM warehouse_bins WHERE bin_id = @b",
            cancellationToken, ("@b", binId)).ConfigureAwait(false);
        return new PutawaySuggestion(binId, code?.ToString() ?? string.Empty, 0, "Default");
    }

    // ------------------------------------------------------- bin ledger

    /// <summary>Receipts qty into a bin (putaway), capacity-guarded.</summary>
    public static Task PutAwayAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long binId, long materialId, decimal qty,
        string documentNo = "", string? actor = null, CancellationToken cancellationToken = default)
        => AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, binId,
            materialId, qty, "Putaway", documentNo, actor, cancellationToken);

    /// <summary>Issues qty out of a bin (pick), balance-guarded.</summary>
    public static Task PickAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long binId, long materialId, decimal qty,
        string documentNo = "", string? actor = null, CancellationToken cancellationToken = default)
        => AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, binId,
            materialId, -qty, "Pick", documentNo, actor, cancellationToken);

    /// <summary>Moves qty between two bins of one warehouse atomically.</summary>
    public static async Task MoveBinAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long fromBinId, long toBinId,
        long materialId, decimal qty, string documentNo = "", string? actor = null,
        CancellationToken cancellationToken = default)
    {
        if (fromBinId == toBinId)
            throw new AppError(ErrorCodes.BinInvalid,
                "Source and destination bin are the same.", fromBinId.ToString(CultureInfo.InvariantCulture));
        await AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, fromBinId,
            materialId, -qty, "BinMoveOut", documentNo, actor, cancellationToken).ConfigureAwait(false);
        await AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, toBinId,
            materialId, qty, "BinMoveIn", documentNo, actor, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<decimal> BinBalanceAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long binId, long materialId,
        CancellationToken cancellationToken = default)
    {
        _ = IsPg(provider);
        var value = await ScalarAsync(connection, transaction,
            "SELECT qty FROM bin_stock_balances WHERE company_id = @c AND bin_id = @b AND material_id = @m",
            cancellationToken, ("@c", companyId), ("@b", binId), ("@m", materialId)).ConfigureAwait(false);
        return value is null or DBNull ? 0m
            : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static async Task AdjustBinAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long binId, long materialId, decimal delta,
        string movementType, string documentNo, string? actor, CancellationToken cancellationToken)
    {
        var isPg = IsPg(provider);
        if (delta == 0m)
            throw new AppError(ErrorCodes.BinInvalid, "Bin quantity is zero.", binId.ToString(CultureInfo.InvariantCulture));
        var bin = await RequireBinAsync(connection, transaction, isPg, companyId, warehouseId, binId, cancellationToken).ConfigureAwait(false);
        await RequireStockableAsync(connection, transaction, materialId, cancellationToken).ConfigureAwait(false);
        var current = await BinBalanceAsync(connection, transaction, provider, companyId, binId, materialId, cancellationToken).ConfigureAwait(false);
        var next = current + delta;
        if (next < 0m)
            throw new AppError(ErrorCodes.BinStockInsufficient,
                $"Bin '{bin.BinCode}' holds {current} of material {materialId}; {Math.Abs(delta)} requested.",
                bin.BinCode);
        if (delta > 0m && bin.CapacityQty > 0m)
        {
            var usedValue = await ScalarAsync(connection, transaction,
                "SELECT COALESCE(SUM(qty),0) FROM bin_stock_balances WHERE company_id = @c AND bin_id = @b",
                cancellationToken, ("@c", companyId), ("@b", binId)).ConfigureAwait(false);
            var used = Convert.ToDecimal(usedValue, CultureInfo.InvariantCulture);
            if (used + delta > bin.CapacityQty)
                throw new AppError(ErrorCodes.BinCapacityExceeded,
                    $"Bin '{bin.BinCode}' capacity {bin.CapacityQty} would be exceeded ({used} used).",
                    bin.BinCode);
        }
        await ExecAsync(connection, transaction, isPg
            ? """INSERT INTO bin_stock_balances (company_id, warehouse_id, bin_id, material_id, qty) VALUES (@c,@w,@b,@m,@q) ON CONFLICT (company_id, bin_id, material_id) DO UPDATE SET qty = EXCLUDED.qty, updated_at = NOW()"""
            : """INSERT INTO bin_stock_balances (company_id, warehouse_id, bin_id, material_id, qty) VALUES (@c,@w,@b,@m,@q) ON CONFLICT(company_id, bin_id, material_id) DO UPDATE SET qty = excluded.qty, updated_at = datetime('now')""",
            cancellationToken, ("@c", companyId), ("@w", warehouseId), ("@b", binId),
            ("@m", materialId), ("@q", next)).ConfigureAwait(false);
        await ExecAsync(connection, transaction,
            """INSERT INTO bin_stock_movements (company_id, warehouse_id, bin_id, material_id, movement_type, document_no, qty_in, qty_out, created_by) VALUES (@c,@w,@b,@m,@t,@doc,@in,@out,@by)""",
            cancellationToken, ("@c", companyId), ("@w", warehouseId), ("@b", binId),
            ("@m", materialId), ("@t", movementType), ("@doc", documentNo ?? ""),
            ("@in", delta > 0m ? delta : 0m), ("@out", delta < 0m ? -delta : 0m),
            ("@by", (object?)actor ?? DBNull.Value)).ConfigureAwait(false);
    }

    // ------------------------------------------------------- in transit

    /// <summary>
    /// Ships qty from one warehouse toward another: the goods leave the
    /// source bin (when named) and sit in-transit - owned, not sellable
    /// from either side - until received (Dynamics in-transit buffer).
    /// Warehouse stock totals are the caller's stock document; this is
    /// the transit custody record beside it.
    /// </summary>
    public static async Task<string> ShipInTransitAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string documentNo, long fromWarehouseId, long toWarehouseId,
        long materialId, decimal qty, decimal unitCost = 0m,
        long? fromBinId = null, long? toBinId = null, string? actor = null,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        if (qty <= 0m || fromWarehouseId == toWarehouseId)
            throw new AppError(ErrorCodes.InTransitStateInvalid,
                "In-transit shipment needs a positive quantity and two different warehouses.",
                documentNo ?? string.Empty);
        await RequireWarehouseAsync(connection, transaction, isPg, companyId, fromWarehouseId, cancellationToken).ConfigureAwait(false);
        await RequireWarehouseAsync(connection, transaction, isPg, companyId, toWarehouseId, cancellationToken).ConfigureAwait(false);
        await RequireStockableAsync(connection, transaction, materialId, cancellationToken).ConfigureAwait(false);
        if (fromBinId is long fb)
            await PickAsync(connection, transaction, provider, companyId, fromWarehouseId, fb,
                materialId, qty, documentNo ?? "", actor, cancellationToken).ConfigureAwait(false);
        if (toBinId is long tb)
            await RequireBinAsync(connection, transaction, isPg, companyId, toWarehouseId, tb, cancellationToken).ConfigureAwait(false);
        var id = Guid.NewGuid().ToString("N");
        await ExecAsync(connection, transaction,
            """INSERT INTO stock_in_transit (transit_id, company_id, document_no, from_warehouse_id, to_warehouse_id, from_bin_id, to_bin_id, material_id, qty, unit_cost, status, shipped_by) VALUES (@id,@c,@doc,@fw,@tw,@fb,@tb,@m,@q,@cost,'Shipped',@by)""",
            cancellationToken, ("@id", id), ("@c", companyId), ("@doc", documentNo ?? ""),
            ("@fw", fromWarehouseId), ("@tw", toWarehouseId),
            ("@fb", (object?)fromBinId ?? DBNull.Value), ("@tb", (object?)toBinId ?? DBNull.Value),
            ("@m", materialId), ("@q", qty), ("@cost", unitCost),
            ("@by", (object?)actor ?? DBNull.Value)).ConfigureAwait(false);
        return id;
    }

    /// <summary>Receives (part of) an in-transit shipment into the destination bin.</summary>
    public static async Task<TransitRow> ReceiveInTransitAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string transitId, decimal qty, string? actor = null,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        var row = await LoadTransitAsync(connection, transaction, isPg, companyId, transitId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.InTransitStateInvalid,
                $"Goods-in-transit '{transitId}' was not found.", transitId);
        if (row.Status is TransitReceived or TransitCancelled || qty <= 0m
            || row.ReceivedQty + qty > row.Qty)
            throw new AppError(ErrorCodes.InTransitStateInvalid,
                $"Goods-in-transit '{row.DocumentNo}' is {row.Status} with {row.Qty - row.ReceivedQty} outstanding; {qty} cannot be received.",
                row.DocumentNo);
        if (row.ToBinId is long tb)
            await PutAwayAsync(connection, transaction, provider, companyId, row.ToWarehouseId, tb,
                row.MaterialId, qty, row.DocumentNo, actor, cancellationToken).ConfigureAwait(false);
        var received = row.ReceivedQty + qty;
        var status = received >= row.Qty ? TransitReceived : TransitPartiallyReceived;
        await ExecAsync(connection, transaction, $"""
            UPDATE stock_in_transit
            SET received_qty = @rq, status = @st, received_by = @by,
                received_at = {(isPg ? "NOW()" : "datetime('now')")}
            WHERE transit_id = @id AND company_id = @c
            """, cancellationToken, ("@rq", received), ("@st", status),
            ("@by", (object?)actor ?? DBNull.Value), ("@id", transitId), ("@c", companyId)).ConfigureAwait(false);
        return row with { ReceivedQty = received, Status = status };
    }

    /// <summary>Cancels an unreceived shipment, returning qty to the source bin.</summary>
    public static async Task CancelInTransitAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string transitId, string? actor = null,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        var row = await LoadTransitAsync(connection, transaction, isPg, companyId, transitId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.InTransitStateInvalid,
                $"Goods-in-transit '{transitId}' was not found.", transitId);
        if (row.Status != TransitShipped || row.ReceivedQty > 0m)
            throw new AppError(ErrorCodes.InTransitStateInvalid,
                $"Goods-in-transit '{row.DocumentNo}' is {row.Status} and cannot be cancelled.",
                row.DocumentNo);
        if (row.FromBinId is long fb)
            await PutAwayAsync(connection, transaction, provider, companyId, row.FromWarehouseId, fb,
                row.MaterialId, row.Qty, row.DocumentNo, actor, cancellationToken).ConfigureAwait(false);
        await ExecAsync(connection, transaction,
            "UPDATE stock_in_transit SET status = 'Cancelled' WHERE transit_id = @id AND company_id = @c",
            cancellationToken, ("@id", transitId), ("@c", companyId)).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<TransitRow>> ListOpenInTransitAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        var rows = new List<TransitRow>();
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT transit_id, document_no, from_warehouse_id, to_warehouse_id,
                   from_bin_id, to_bin_id, material_id, qty, received_qty, unit_cost, status
            FROM stock_in_transit
            WHERE company_id = @c AND status IN ('Shipped', 'PartiallyReceived')
            ORDER BY shipped_at, document_no
            """);
        Add(command, "@c", companyId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(ReadTransit(reader));
        return rows;
    }

    // ------------------------------------------------------------ helpers

    private static async Task<TransitRow?> LoadTransitAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyId, string transitId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT transit_id, document_no, from_warehouse_id, to_warehouse_id,
                   from_bin_id, to_bin_id, material_id, qty, received_qty, unit_cost, status
            FROM stock_in_transit WHERE company_id = @c AND transit_id = @id
            {(isPg ? "FOR UPDATE" : string.Empty)}
            """);
        Add(command, "@c", companyId); Add(command, "@id", transitId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadTransit(reader) : null;
    }

    private static TransitRow ReadTransit(DbDataReader reader) => new(
        reader.GetString(0), reader.GetString(1),
        Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
        Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
        reader.IsDBNull(4) ? null : Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture),
        reader.IsDBNull(5) ? null : Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture),
        Convert.ToInt64(reader.GetValue(6), CultureInfo.InvariantCulture),
        Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
        Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
        Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture),
        reader.GetString(10));

    private static async Task<BinRow> RequireBinAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyId, long warehouseId, long binId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT bin_id, warehouse_id, bin_code, zone, aisle, rack, shelf, capacity_qty, is_default, is_active
            FROM warehouse_bins
            WHERE company_id = @c AND warehouse_id = @w AND bin_id = @b
              AND is_active = {(isPg ? "TRUE" : "1")} AND is_deleted = {(isPg ? "FALSE" : "0")}
            """);
        Add(command, "@c", companyId); Add(command, "@w", warehouseId); Add(command, "@b", binId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new AppError(ErrorCodes.BinInvalid,
                $"Bin {binId} is missing, inactive, or belongs to another warehouse.",
                binId.ToString(CultureInfo.InvariantCulture));
        return new BinRow(
            Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
            Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
            reader.GetString(2), reader.GetString(3), reader.GetString(4),
            reader.GetString(5), reader.GetString(6),
            Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
            Convert.ToBoolean(reader.GetValue(8), CultureInfo.InvariantCulture),
            Convert.ToBoolean(reader.GetValue(9), CultureInfo.InvariantCulture));
    }

    private static async Task RequireWarehouseAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyId, long warehouseId, CancellationToken cancellationToken)
    {
        var value = await ScalarAsync(connection, transaction,
            $"SELECT warehouse_id FROM warehouses WHERE company_id = @c AND warehouse_id = @w AND is_deleted = {(isPg ? "FALSE" : "0")}",
            cancellationToken, ("@c", companyId), ("@w", warehouseId)).ConfigureAwait(false);
        if (value is null or DBNull)
            throw new AppError(ErrorCodes.BinInvalid,
                $"Warehouse {warehouseId} was not found for this company.",
                warehouseId.ToString(CultureInfo.InvariantCulture));
    }

    private static async Task RequireStockableAsync(
        DbConnection connection, DbTransaction transaction, long materialId,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT is_stocked, is_service, item_type FROM materials WHERE material_id = @m");
        Add(command, "@m", materialId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new AppError(ErrorCodes.BinInvalid,
                $"Material {materialId} was not found.", materialId.ToString(CultureInfo.InvariantCulture));
        var isStocked = !reader.IsDBNull(0) && Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture);
        var isService = !reader.IsDBNull(1) && Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
        var itemType = reader.IsDBNull(2) ? null : reader.GetValue(2)?.ToString();
        if (!isStocked || isService
            || string.Equals(itemType, "Service", StringComparison.OrdinalIgnoreCase))
            throw new AppError(ErrorCodes.ServiceMaterialNotStockable,
                $"Material {materialId} is a service / non-stock material and cannot enter a bin.",
                materialId.ToString(CultureInfo.InvariantCulture));
    }

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static async Task<object?> ScalarAsync(
        DbConnection connection, DbTransaction transaction, string sql,
        CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExecAsync(
        DbConnection connection, DbTransaction transaction, string sql,
        CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsPg(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => false,
        "postgres" or "postgresql" or "npgsql" => true,
        _ => throw new NotSupportedException(
            $"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
