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
/// Migration 171 adds the FEFO lot sub-ledger (bin x material x batch,
/// expiry-ordered directed picking, Dynamics/Odoo FEFO removal) and
/// bin-level reservation holds under the warehouse-level stock
/// reservations: reserved bin quantity is not pickable by another
/// owner, holds are consumed on fulfilment and released on
/// cancel/close. Every method runs inside the caller's transaction so
/// bin, stock, GL and document state commit or roll back together.
/// Service / non-stock materials never enter a bin, a lot or a hold
/// (owner service rule).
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

    public const string ReservationActive = "Active";
    public const string ReservationPartiallyConsumed = "PartiallyConsumed";
    public const string ReservationConsumed = "Consumed";
    public const string ReservationReleased = "Released";

    // The warehouses master is dual-keyed: company creation stamps
    // company_id with the company Guid, other writers use the company
    // code, and bin callers pass either shape. A warehouse lookup must
    // accept both keys of the SAME company (the DocArchive pattern) —
    // matching only the caller's shape made a Guid-keyed warehouse
    // "not found" for code-keyed reservation sync, and silently
    // bypassed bin-mandatory for the opposite shape.
    private const string WarehouseCompanyPredicate =
        "(company_id = @c" +
        " OR company_id IN (SELECT company_code FROM companies WHERE CAST(company_id AS TEXT) = @c)" +
        " OR company_id IN (SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @c))";

    /// <summary>One FEFO slice taken by a directed pick.</summary>
    public sealed record PickAllocation(long BinId, string BinCode, string BatchNo,
        string? ExpiryDate, decimal Qty);
    /// <summary>Directed-pick outcome; ShortfallQty is quantity that no
    /// bin could supply (un-binned legacy stock or other owners' holds)
    /// when the caller allowed a partial pick.</summary>
    public sealed record DirectedPickResult(decimal PickedQty, decimal ShortfallQty,
        IReadOnlyList<PickAllocation> Allocations);
    /// <summary>One bin-level reservation hold row (migration 171).</summary>
    public sealed record BinReservationRow(string BinReservationId, long WarehouseId,
        long BinId, string BinCode, long MaterialId, string BatchNo, string? ExpiryDate,
        string OwnerKind, string OwnerId, int OwnerLineNo, string DocumentNo,
        decimal Qty, decimal ConsumedQty, decimal ReleasedQty, string Status);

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
            $"SELECT bin_mandatory FROM warehouses WHERE {WarehouseCompanyPredicate} AND warehouse_id = @w AND is_deleted = {(isPg ? "FALSE" : "0")}",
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

    /// <summary>
    /// THE bin effect of one posting line, shared by every posting
    /// path (native invoice via BinRepo, order conversion, chain
    /// delivery, receipt/return and their reversals): inbound lines
    /// put away into the suggested bin (material/category/group rule,
    /// else first bin) carrying batch/expiry captures into FEFO lots;
    /// outbound lines pick directed FEFO across bins, consuming the
    /// named owner's bin hold and never taking another owner's.
    /// Quantity is BASE units. A warehouse without bins is untouched
    /// unless bin-mandatory, which refuses the posting; a partial
    /// pick in a non-mandatory warehouse leaves the shortfall
    /// un-binned (legacy stock received before bins existed).
    /// Callers skip service/non-stock lines before calling.
    /// </summary>
    public static async Task ApplyPostingLineAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long materialId, decimal baseQty,
        bool inbound, string documentNo, string? actor,
        string? ownerKind = null, string? ownerId = null, int ownerLineNo = 0,
        IReadOnlyList<(string? BatchNo, string? ExpiryDate, decimal BaseQty)>? batchAllocations = null,
        CancellationToken cancellationToken = default)
    {
        if (baseQty <= 0m) return;
        if (!PartyLedger.TableExists(connection, transaction, provider, "warehouse_bins"))
            return; // pre-166 database: no bin layer to move
        var bins = await ListBinsAsync(connection, transaction, provider, companyId, warehouseId, cancellationToken).ConfigureAwait(false);
        if (bins.Count == 0)
        {
            await RequireBinIfMandatoryAsync(connection, transaction, provider, companyId, warehouseId, null, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (inbound)
        {
            var suggestion = await SuggestBinAsync(connection, transaction, provider, companyId, warehouseId, materialId, baseQty, cancellationToken).ConfigureAwait(false);
            var binId = suggestion?.BinId ?? bins[0].BinId;
            var allocated = 0m;
            if (batchAllocations is not null)
                foreach (var batch in batchAllocations)
                {
                    if (batch.BaseQty <= 0m || allocated >= baseQty) continue;
                    var take = Math.Min(batch.BaseQty, baseQty - allocated);
                    await PutAwayAsync(connection, transaction, provider, companyId, warehouseId, binId,
                        materialId, take, documentNo, actor, batch.BatchNo, batch.ExpiryDate, cancellationToken).ConfigureAwait(false);
                    allocated += take;
                }
            if (allocated < baseQty)
                await PutAwayAsync(connection, transaction, provider, companyId, warehouseId, binId,
                    materialId, baseQty - allocated, documentNo, actor, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var pick = await DirectedPickAsync(connection, transaction, provider, companyId, warehouseId,
                materialId, baseQty, documentNo, actor, ownerKind, ownerId, ownerLineNo,
                requireFull: false, cancellationToken).ConfigureAwait(false);
            if (pick.ShortfallQty > 0m)
                await RequireBinIfMandatoryAsync(connection, transaction, provider, companyId, warehouseId, null, cancellationToken).ConfigureAwait(false);
        }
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

    /// <summary>Receipts qty into a bin (putaway), capacity-guarded.
    /// With batch/expiry data the receipt lands in that FEFO lot
    /// (migration 171); without it, in the untracked lot.</summary>
    public static Task PutAwayAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long binId, long materialId, decimal qty,
        string documentNo = "", string? actor = null,
        string? batchNo = null, string? expiryDate = null,
        CancellationToken cancellationToken = default)
        => AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, binId,
            materialId, qty, "Putaway", documentNo, actor, cancellationToken,
            batchNo, expiryDate, null, null, 0);

    /// <summary>Issues qty out of a bin (pick), balance-guarded, FEFO
    /// across the bin's lots. Quantity held by another owner's bin
    /// reservation is not pickable (INV-6029); naming the owning
    /// reservation (ownerKind/ownerId/ownerLineNo) picks against that
    /// hold and consumes it. An explicit batchNo picks only that lot.</summary>
    public static Task PickAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long binId, long materialId, decimal qty,
        string documentNo = "", string? actor = null,
        string? batchNo = null, string? ownerKind = null, string? ownerId = null,
        int ownerLineNo = 0, CancellationToken cancellationToken = default)
        => AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, binId,
            materialId, -qty, "Pick", documentNo, actor, cancellationToken,
            batchNo, null, ownerKind, ownerId, ownerLineNo);

    /// <summary>Moves qty between two bins of one warehouse atomically,
    /// FEFO out of the source lots into the same lots at the target.
    /// Reserved quantity cannot be moved away from its hold.</summary>
    public static async Task MoveBinAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long fromBinId, long toBinId,
        long materialId, decimal qty, string documentNo = "", string? actor = null,
        CancellationToken cancellationToken = default)
    {
        if (fromBinId == toBinId)
            throw new AppError(ErrorCodes.BinInvalid,
                "Source and destination bin are the same.", fromBinId.ToString(CultureInfo.InvariantCulture));
        var slices = await AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, fromBinId,
            materialId, -qty, "BinMoveOut", documentNo, actor, cancellationToken,
            null, null, null, null, 0).ConfigureAwait(false);
        if (slices.Count == 0)
        {
            await AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, toBinId,
                materialId, qty, "BinMoveIn", documentNo, actor, cancellationToken,
                null, null, null, null, 0).ConfigureAwait(false);
            return;
        }
        foreach (var slice in slices)
            await AdjustBinAsync(connection, transaction, provider, companyId, warehouseId, toBinId,
                materialId, slice.Qty, "BinMoveIn", documentNo, actor, cancellationToken,
                slice.BatchNo, slice.ExpiryDate, null, null, 0).ConfigureAwait(false);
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

    /// <summary>Quantity in a bin that the named owner (or anyone, when
    /// no owner is named) may pick now: balance minus other owners'
    /// active bin reservations.</summary>
    public static async Task<decimal> BinPickableAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long binId, long materialId,
        string? ownerKind = null, string? ownerId = null, int ownerLineNo = 0,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        var balance = await BinBalanceAsync(connection, transaction, provider,
            companyId, binId, materialId, cancellationToken).ConfigureAwait(false);
        if (!await Has171Async(connection, transaction, isPg, cancellationToken).ConfigureAwait(false))
            return balance;
        var reservations = await LoadReservationsAsync(connection, transaction, isPg,
            companyId, warehouseId, materialId, cancellationToken).ConfigureAwait(false);
        var heldByOthers = reservations
            .Where(r => r.BinId == binId && !IsOwner(r, ownerKind, ownerId, ownerLineNo))
            .Sum(r => r.Qty);
        return Math.Max(0m, balance - heldByOthers);
    }

    // ------------------------------------------- FEFO directed picking

    /// <summary>
    /// Directed pick across the warehouse's bins: earliest-expiry lots
    /// first (FEFO), untracked/no-expiry lots last, splitting across
    /// lots and bins. Other owners' bin reservations are never taken;
    /// the named owner's hold is consumed for the quantity taken from
    /// its lots (fulfilment). With requireFull, a shortfall refuses
    /// the whole pick before anything moves (INV-6029 when the stock
    /// exists but is held by others, INV-6024 when it does not exist);
    /// otherwise the pickable part is taken and the shortfall is
    /// reported for the caller's legacy/mandatory handling.
    /// </summary>
    public static async Task<DirectedPickResult> DirectedPickAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long materialId, decimal qty,
        string documentNo = "", string? actor = null,
        string? ownerKind = null, string? ownerId = null, int ownerLineNo = 0,
        bool requireFull = true, CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        if (qty <= 0m)
            throw new AppError(ErrorCodes.BinInvalid, "Pick quantity is not positive.",
                warehouseId.ToString(CultureInfo.InvariantCulture));
        await RequireWarehouseAsync(connection, transaction, isPg, companyId, warehouseId, cancellationToken).ConfigureAwait(false);
        await RequireStockableAsync(connection, transaction, materialId, cancellationToken).ConfigureAwait(false);
        var lots = await LoadLotsAsync(connection, transaction, isPg, companyId,
            warehouseId, materialId, null, cancellationToken).ConfigureAwait(false);
        var reservations = await Has171Async(connection, transaction, isPg, cancellationToken).ConfigureAwait(false)
            ? await LoadReservationsAsync(connection, transaction, isPg, companyId,
                warehouseId, materialId, cancellationToken).ConfigureAwait(false)
            : new List<BinReservationRow>();

        var plan = new List<(LotSlice Lot, decimal Take)>();
        var remaining = qty;
        foreach (var lot in lots.OrderBy(l => l, FefoComparer.Instance))
        {
            if (remaining <= 0m) break;
            var pickable = PickableOf(lot, reservations, ownerKind, ownerId, ownerLineNo);
            if (pickable <= 0m) continue;
            var take = Math.Min(remaining, pickable);
            plan.Add((lot, take));
            remaining -= take;
        }
        if (remaining > 0m && requireFull)
        {
            var onHand = lots.GroupBy(l => l.BinId).Sum(g => g.First().BalanceQty);
            if (onHand >= qty)
                throw new AppError(ErrorCodes.BinReserved,
                    $"Warehouse {warehouseId} holds {onHand} of material {materialId} in bins, but only {qty - remaining} is pickable; the rest is reserved for other documents.",
                    warehouseId.ToString(CultureInfo.InvariantCulture));
            throw new AppError(ErrorCodes.BinStockInsufficient,
                $"Bins of warehouse {warehouseId} hold {onHand} of material {materialId}; {qty} requested.",
                warehouseId.ToString(CultureInfo.InvariantCulture));
        }

        var allocations = new List<PickAllocation>();
        foreach (var group in plan.GroupBy(p => p.Lot.BinId))
        {
            var bin = await RequireBinAsync(connection, transaction, isPg, companyId,
                warehouseId, group.Key, cancellationToken).ConfigureAwait(false);
            await ApplyBinDeltaAsync(connection, transaction, isPg, companyId, warehouseId,
                bin, materialId, -group.Sum(p => p.Take), "Pick", documentNo, actor,
                group.Select(p => (p.Lot, p.Take)).ToList(), cancellationToken).ConfigureAwait(false);
            foreach (var (lot, take) in group)
            {
                allocations.Add(new PickAllocation(lot.BinId, lot.BinCode,
                    lot.BatchNo, lot.ExpiryDate, take));
                await ConsumeOwnHoldAsync(connection, transaction, isPg, reservations,
                    lot, take, ownerKind, ownerId, ownerLineNo, actor, cancellationToken).ConfigureAwait(false);
            }
        }
        return new DirectedPickResult(qty - remaining, remaining, allocations);
    }

    // ------------------------------------------- bin-level reservation

    /// <summary>
    /// Reconciles one owner's bin-level hold for a material in a
    /// warehouse to the desired quantity (the bin layer of the
    /// warehouse stock reservation): growth allocates FEFO from free
    /// lot quantity (balance minus every active hold), shrinkage
    /// releases the latest-expiry holds first so the earliest-expiry
    /// hold survives. Partial holds are normal when free bin quantity
    /// is short; the held quantity actually achieved is returned.
    /// Idempotent for an unchanged desired quantity. A warehouse
    /// without bins holds nothing and returns 0.
    /// </summary>
    public static async Task<decimal> SyncBinReservationAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long materialId, decimal desiredQty,
        string ownerKind, string ownerId, int ownerLineNo = 0,
        string documentNo = "", string? actor = null,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        if (desiredQty < 0m || string.IsNullOrWhiteSpace(ownerKind)
            || string.IsNullOrWhiteSpace(ownerId))
            throw new AppError(ErrorCodes.BinReservationInvalid,
                "Bin reservation needs an owner and a non-negative quantity.",
                ownerId ?? string.Empty);
        await RequireWarehouseAsync(connection, transaction, isPg, companyId, warehouseId, cancellationToken).ConfigureAwait(false);
        await RequireStockableAsync(connection, transaction, materialId, cancellationToken).ConfigureAwait(false);
        if (!await Has171Async(connection, transaction, isPg, cancellationToken).ConfigureAwait(false))
            throw new AppError(ErrorCodes.BinReservationInvalid,
                "Bin reservation storage is unavailable; run the database migrations.",
                "bin_reservations");

        var reservations = await LoadReservationsAsync(connection, transaction, isPg,
            companyId, warehouseId, materialId, cancellationToken).ConfigureAwait(false);
        var own = reservations.Where(r => IsOwner(r, ownerKind, ownerId, ownerLineNo)).ToList();
        var held = own.Sum(r => r.Qty);

        if (desiredQty > held)
        {
            var lots = await LoadLotsAsync(connection, transaction, isPg, companyId,
                warehouseId, materialId, null, cancellationToken).ConfigureAwait(false);
            var remaining = desiredQty - held;
            foreach (var lot in lots.OrderBy(l => l, FefoComparer.Instance))
            {
                if (remaining <= 0m) break;
                var free = lot.Qty - reservations
                    .Where(r => r.BinId == lot.BinId && r.BatchNo == lot.BatchNo).Sum(r => r.Qty);
                if (free <= 0m) continue;
                var take = Math.Min(remaining, free);
                await MaterializeLotAsync(connection, transaction, isPg, companyId,
                    warehouseId, materialId, lot, cancellationToken).ConfigureAwait(false);
                var existing = own.FirstOrDefault(r => r.BinId == lot.BinId && r.BatchNo == lot.BatchNo);
                if (existing is not null)
                {
                    await UpdateHoldAsync(connection, transaction, isPg, existing,
                        existing.Qty + take, 0m, 0m, null, actor, cancellationToken).ConfigureAwait(false);
                    var index = own.IndexOf(existing);
                    own[index] = existing with { Qty = existing.Qty + take };
                }
                else
                {
                    var row = new BinReservationRow(Guid.NewGuid().ToString("N"), warehouseId,
                        lot.BinId, lot.BinCode, materialId, lot.BatchNo, lot.ExpiryDate,
                        ownerKind, ownerId, ownerLineNo, documentNo ?? "", take, 0m, 0m,
                        ReservationActive);
                    await InsertHoldAsync(connection, transaction, isPg, companyId, row,
                        actor, cancellationToken).ConfigureAwait(false);
                    own.Add(row);
                }
                remaining -= take;
                held += take;
            }
        }
        else if (desiredQty < held)
        {
            var excess = held - desiredQty;
            // Release latest-expiry holds first; the FEFO hold survives.
            foreach (var row in own.OrderByDescending(r => r, HoldFefoComparer.Instance))
            {
                if (excess <= 0m) break;
                var release = Math.Min(excess, row.Qty);
                await UpdateHoldAsync(connection, transaction, isPg, row,
                    row.Qty - release, 0m, release,
                    "Reservation reconciled to the remaining quantity.",
                    actor, cancellationToken).ConfigureAwait(false);
                excess -= release;
                held -= release;
            }
        }
        return held;
    }

    /// <summary>Releases every active bin hold of an owner (cancel /
    /// close), optionally one line only. Consumed quantity stays
    /// consumed. Returns the quantity released.</summary>
    public static async Task<decimal> ReleaseBinReservationsAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string ownerKind, string ownerId, int? ownerLineNo = null,
        string reason = "", string? actor = null,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        if (string.IsNullOrWhiteSpace(ownerKind) || string.IsNullOrWhiteSpace(ownerId))
            throw new AppError(ErrorCodes.BinReservationInvalid,
                "Bin reservation release needs an owner.", ownerId ?? string.Empty);
        if (!await Has171Async(connection, transaction, isPg, cancellationToken).ConfigureAwait(false))
            return 0m;
        var rows = new List<BinReservationRow>();
        await using (var command = CreateCommand(connection, transaction, $"""
            SELECT r.bin_reservation_id, r.warehouse_id, r.bin_id,
                   COALESCE(b.bin_code, ''), r.material_id, r.batch_no, r.expiry_date,
                   r.owner_kind, r.owner_id, r.owner_line_no, r.document_no,
                   r.qty, r.consumed_qty, r.released_qty, r.status
            FROM bin_reservations r
            LEFT JOIN warehouse_bins b ON b.bin_id = r.bin_id
            WHERE r.company_id = @c AND r.owner_kind = @ok AND r.owner_id = @oi
              AND r.status IN ('Active', 'PartiallyConsumed') AND r.qty > 0
              {(ownerLineNo is null ? string.Empty : "AND r.owner_line_no = @line")}
            {(isPg ? "FOR UPDATE OF r" : string.Empty)}
            """))
        {
            Add(command, "@c", companyId); Add(command, "@ok", ownerKind); Add(command, "@oi", ownerId);
            if (ownerLineNo is int line) Add(command, "@line", line);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(ReadHold(reader));
        }
        decimal released = 0m;
        foreach (var row in rows)
        {
            await UpdateHoldAsync(connection, transaction, isPg, row, 0m, 0m, row.Qty,
                string.IsNullOrWhiteSpace(reason) ? "Released." : reason,
                actor, cancellationToken).ConfigureAwait(false);
            released += row.Qty;
        }
        return released;
    }

    /// <summary>Active bin holds of one owner, FEFO order.</summary>
    public static async Task<IReadOnlyList<BinReservationRow>> ListBinReservationsAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, string ownerKind, string ownerId,
        CancellationToken cancellationToken = default)
    {
        var isPg = IsPg(provider);
        if (!await Has171Async(connection, transaction, isPg, cancellationToken).ConfigureAwait(false))
            return Array.Empty<BinReservationRow>();
        var rows = new List<BinReservationRow>();
        await using var command = CreateCommand(connection, transaction, """
            SELECT r.bin_reservation_id, r.warehouse_id, r.bin_id,
                   COALESCE(b.bin_code, ''), r.material_id, r.batch_no, r.expiry_date,
                   r.owner_kind, r.owner_id, r.owner_line_no, r.document_no,
                   r.qty, r.consumed_qty, r.released_qty, r.status
            FROM bin_reservations r
            LEFT JOIN warehouse_bins b ON b.bin_id = r.bin_id
            WHERE r.company_id = @c AND r.owner_kind = @ok AND r.owner_id = @oi
              AND r.status IN ('Active', 'PartiallyConsumed')
            """);
        Add(command, "@c", companyId); Add(command, "@ok", ownerKind); Add(command, "@oi", ownerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(ReadHold(reader));
        return rows.OrderBy(r => r, HoldFefoComparer.Instance).ToList();
    }

    // ------------------------------------------------- lot/hold engine

    /// <summary>One lot slice of a bin balance. Qty is pickable-basis
    /// lot quantity (lot row plus any un-lotted legacy remainder merged
    /// into the untracked slice); LotRowQty is the stored lot row.</summary>
    private sealed record LotSlice(long BinId, string BinCode, string BatchNo,
        string? ExpiryDate, decimal Qty, decimal LotRowQty, decimal BalanceQty);

    private sealed class FefoComparer : IComparer<LotSlice>
    {
        public static readonly FefoComparer Instance = new();
        public int Compare(LotSlice? x, LotSlice? y)
        {
            if (x is null || y is null) return x is null ? (y is null ? 0 : -1) : 1;
            var byExpiry = CompareExpiry(x.ExpiryDate, y.ExpiryDate);
            if (byExpiry != 0) return byExpiry;
            var byBin = string.CompareOrdinal(x.BinCode, y.BinCode);
            return byBin != 0 ? byBin : string.CompareOrdinal(x.BatchNo, y.BatchNo);
        }
    }

    private sealed class HoldFefoComparer : IComparer<BinReservationRow>
    {
        public static readonly HoldFefoComparer Instance = new();
        public int Compare(BinReservationRow? x, BinReservationRow? y)
        {
            if (x is null || y is null) return x is null ? (y is null ? 0 : -1) : 1;
            var byExpiry = CompareExpiry(x.ExpiryDate, y.ExpiryDate);
            if (byExpiry != 0) return byExpiry;
            var byBin = string.CompareOrdinal(x.BinCode, y.BinCode);
            return byBin != 0 ? byBin : string.CompareOrdinal(x.BatchNo, y.BatchNo);
        }
    }

    /// <summary>Earliest expiry first; no expiry (untracked) last.</summary>
    private static int CompareExpiry(string? x, string? y)
    {
        var xe = string.IsNullOrWhiteSpace(x);
        var ye = string.IsNullOrWhiteSpace(y);
        if (xe || ye) return xe == ye ? 0 : xe ? 1 : -1;
        return string.CompareOrdinal(x, y);
    }

    private static bool IsOwner(BinReservationRow row, string? ownerKind,
        string? ownerId, int ownerLineNo)
        => ownerKind is not null && ownerId is not null
           && row.OwnerKind == ownerKind && row.OwnerId == ownerId
           && row.OwnerLineNo == ownerLineNo;

    private static decimal PickableOf(LotSlice lot,
        IReadOnlyList<BinReservationRow> reservations,
        string? ownerKind, string? ownerId, int ownerLineNo)
    {
        var heldByOthers = reservations
            .Where(r => r.BinId == lot.BinId && r.BatchNo == lot.BatchNo
                        && !IsOwner(r, ownerKind, ownerId, ownerLineNo))
            .Sum(r => r.Qty);
        return Math.Max(0m, Math.Min(lot.Qty, lot.Qty - heldByOthers));
    }

    private static async Task<bool> Has171Async(
        DbConnection connection, DbTransaction transaction, bool isPg,
        CancellationToken cancellationToken)
    {
        var value = await ScalarAsync(connection, transaction, isPg
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'bin_reservations'"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'bin_reservations'",
            cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>All lot slices of a material in a warehouse (or one
    /// bin), including a synthetic untracked slice for any balance
    /// received before lots existed. PostgreSQL rows are locked for
    /// the caller's transaction so concurrent picks/reservations
    /// serialize on the same lots.</summary>
    private static async Task<List<LotSlice>> LoadLotsAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyId, long warehouseId, long materialId, long? binId,
        CancellationToken cancellationToken)
    {
        var bins = await ListBinsAsync(connection, transaction,
            isPg ? "PostgreSQL" : "SQLite", companyId, warehouseId, cancellationToken).ConfigureAwait(false);
        var codes = bins.ToDictionary(b => b.BinId, b => b.BinCode);
        var balances = new Dictionary<long, decimal>();
        await using (var command = CreateCommand(connection, transaction, $"""
            SELECT bin_id, qty FROM bin_stock_balances
            WHERE company_id = @c AND warehouse_id = @w AND material_id = @m
              {(binId is null ? string.Empty : "AND bin_id = @b")}
            {(isPg ? "FOR UPDATE" : string.Empty)}
            """))
        {
            Add(command, "@c", companyId); Add(command, "@w", warehouseId); Add(command, "@m", materialId);
            if (binId is long b) Add(command, "@b", b);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                balances[Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        }
        var slices = new List<LotSlice>();
        if (await Has171Async(connection, transaction, isPg, cancellationToken).ConfigureAwait(false))
        {
            await using var command = CreateCommand(connection, transaction, $"""
                SELECT bin_id, batch_no, expiry_date, qty FROM bin_stock_lots
                WHERE company_id = @c AND warehouse_id = @w AND material_id = @m
                  {(binId is null ? string.Empty : "AND bin_id = @b")}
                {(isPg ? "FOR UPDATE" : string.Empty)}
                """);
            Add(command, "@c", companyId); Add(command, "@w", warehouseId); Add(command, "@m", materialId);
            if (binId is long b) Add(command, "@b", b);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var lotBin = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                if (!codes.TryGetValue(lotBin, out var code)) continue;
                var qty = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture);
                slices.Add(new LotSlice(lotBin, code, reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    qty, qty, balances.GetValueOrDefault(lotBin)));
            }
        }
        foreach (var (balanceBin, balance) in balances)
        {
            if (balance <= 0m || !codes.TryGetValue(balanceBin, out var code)) continue;
            var lotted = slices.Where(s => s.BinId == balanceBin).Sum(s => s.LotRowQty);
            var remainder = balance - lotted;
            if (remainder <= 0m) continue;
            var untracked = slices.FindIndex(s => s.BinId == balanceBin && s.BatchNo.Length == 0);
            if (untracked >= 0)
                slices[untracked] = slices[untracked] with { Qty = slices[untracked].Qty + remainder };
            else
                slices.Add(new LotSlice(balanceBin, code, string.Empty, null,
                    remainder, 0m, balance));
        }
        return slices.Where(s => s.Qty > 0m).ToList();
    }

    private static async Task<List<BinReservationRow>> LoadReservationsAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyId, long warehouseId, long materialId,
        CancellationToken cancellationToken)
    {
        var rows = new List<BinReservationRow>();
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT r.bin_reservation_id, r.warehouse_id, r.bin_id,
                   COALESCE(b.bin_code, ''), r.material_id, r.batch_no, r.expiry_date,
                   r.owner_kind, r.owner_id, r.owner_line_no, r.document_no,
                   r.qty, r.consumed_qty, r.released_qty, r.status
            FROM bin_reservations r
            LEFT JOIN warehouse_bins b ON b.bin_id = r.bin_id
            WHERE r.company_id = @c AND r.warehouse_id = @w AND r.material_id = @m
              AND r.status IN ('Active', 'PartiallyConsumed') AND r.qty > 0
            {(isPg ? "FOR UPDATE OF r" : string.Empty)}
            """);
        Add(command, "@c", companyId); Add(command, "@w", warehouseId); Add(command, "@m", materialId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(ReadHold(reader));
        return rows;
    }

    private static BinReservationRow ReadHold(DbDataReader reader) => new(
        reader.GetString(0),
        Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
        Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
        reader.GetString(3),
        Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture),
        reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.GetString(7), reader.GetString(8),
        Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
        reader.GetString(10),
        Convert.ToDecimal(reader.GetValue(11), CultureInfo.InvariantCulture),
        Convert.ToDecimal(reader.GetValue(12), CultureInfo.InvariantCulture),
        Convert.ToDecimal(reader.GetValue(13), CultureInfo.InvariantCulture),
        reader.GetString(14));

    private static async Task InsertHoldAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyId, BinReservationRow row, string? actor,
        CancellationToken cancellationToken)
        => await ExecAsync(connection, transaction,
            """INSERT INTO bin_reservations (bin_reservation_id, company_id, warehouse_id, bin_id, material_id, batch_no, expiry_date, owner_kind, owner_id, owner_line_no, document_no, qty, status, created_by) VALUES (@id,@c,@w,@b,@m,@batch,@exp,@ok,@oi,@line,@doc,@q,'Active',@by)""",
            cancellationToken, ("@id", row.BinReservationId), ("@c", companyId),
            ("@w", row.WarehouseId), ("@b", row.BinId), ("@m", row.MaterialId),
            ("@batch", row.BatchNo), ("@exp", (object?)row.ExpiryDate ?? DBNull.Value),
            ("@ok", row.OwnerKind), ("@oi", row.OwnerId), ("@line", row.OwnerLineNo),
            ("@doc", row.DocumentNo), ("@q", row.Qty),
            ("@by", (object?)actor ?? DBNull.Value)).ConfigureAwait(false);

    private static async Task UpdateHoldAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        BinReservationRow row, decimal newQty, decimal consumedDelta,
        decimal releasedDelta, string? reason, string? actor,
        CancellationToken cancellationToken)
    {
        var consumed = row.ConsumedQty + consumedDelta;
        var status = newQty > 0m
            ? consumed > 0m ? ReservationPartiallyConsumed : ReservationActive
            : consumed > 0m && releasedDelta <= 0m ? ReservationConsumed
            : ReservationReleased;
        await ExecAsync(connection, transaction, $"""
            UPDATE bin_reservations
            SET qty = @q, consumed_qty = @cq, released_qty = @rq, status = @st,
                closed_reason = COALESCE(@reason, closed_reason),
                updated_by = @by, updated_at = {(isPg ? "NOW()" : "datetime('now')")}
            WHERE bin_reservation_id = @id
            """, cancellationToken, ("@q", newQty), ("@cq", consumed),
            ("@rq", row.ReleasedQty + releasedDelta), ("@st", status),
            ("@reason", (object?)reason ?? DBNull.Value),
            ("@by", (object?)actor ?? DBNull.Value),
            ("@id", row.BinReservationId)).ConfigureAwait(false);
    }

    /// <summary>Consumes the picking owner's hold on the lot just
    /// picked, up to the picked quantity (fulfilment release).</summary>
    private static async Task ConsumeOwnHoldAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        List<BinReservationRow> reservations, LotSlice lot, decimal take,
        string? ownerKind, string? ownerId, int ownerLineNo, string? actor,
        CancellationToken cancellationToken)
    {
        if (ownerKind is null || ownerId is null) return;
        var remaining = take;
        for (var i = 0; i < reservations.Count && remaining > 0m; i++)
        {
            var row = reservations[i];
            if (row.BinId != lot.BinId || row.BatchNo != lot.BatchNo
                || !IsOwner(row, ownerKind, ownerId, ownerLineNo) || row.Qty <= 0m)
                continue;
            var consume = Math.Min(remaining, row.Qty);
            await UpdateHoldAsync(connection, transaction, isPg, row,
                row.Qty - consume, consume, 0m, null, actor, cancellationToken).ConfigureAwait(false);
            reservations[i] = row with
            {
                Qty = row.Qty - consume,
                ConsumedQty = row.ConsumedQty + consume,
            };
            remaining -= consume;
        }
    }

    /// <summary>Writes the stored lot row for a synthetic (legacy
    /// un-lotted) slice before a hold is placed on it, so the hold's
    /// lot identity is durable.</summary>
    private static async Task MaterializeLotAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyId, long warehouseId, long materialId, LotSlice lot,
        CancellationToken cancellationToken)
    {
        if (lot.LotRowQty >= lot.Qty) return;
        await ExecAsync(connection, transaction, isPg
            ? """INSERT INTO bin_stock_lots (company_id, warehouse_id, bin_id, material_id, batch_no, expiry_date, qty) VALUES (@c,@w,@b,@m,@batch,@exp,@q) ON CONFLICT (company_id, bin_id, material_id, batch_no) DO UPDATE SET qty = EXCLUDED.qty, updated_at = NOW()"""
            : """INSERT INTO bin_stock_lots (company_id, warehouse_id, bin_id, material_id, batch_no, expiry_date, qty) VALUES (@c,@w,@b,@m,@batch,@exp,@q) ON CONFLICT(company_id, bin_id, material_id, batch_no) DO UPDATE SET qty = excluded.qty, updated_at = datetime('now')""",
            cancellationToken, ("@c", companyId), ("@w", warehouseId), ("@b", lot.BinId),
            ("@m", materialId), ("@batch", lot.BatchNo),
            ("@exp", (object?)lot.ExpiryDate ?? DBNull.Value), ("@q", lot.Qty)).ConfigureAwait(false);
    }

    /// <summary>Applies a signed bin delta: balance, capacity guard,
    /// one movement row per lot slice, and the lot rows themselves.
    /// The caller has already planned slices and reservation guards.</summary>
    private static async Task ApplyBinDeltaAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyId, long warehouseId, BinRow bin, long materialId,
        decimal delta, string movementType, string documentNo, string? actor,
        IReadOnlyList<(LotSlice Lot, decimal Qty)> slices,
        CancellationToken cancellationToken)
    {
        var provider = isPg ? "PostgreSQL" : "SQLite";
        var current = await BinBalanceAsync(connection, transaction, provider,
            companyId, bin.BinId, materialId, cancellationToken).ConfigureAwait(false);
        var next = current + delta;
        if (next < 0m)
            throw new AppError(ErrorCodes.BinStockInsufficient,
                $"Bin '{bin.BinCode}' holds {current} of material {materialId}; {Math.Abs(delta)} requested.",
                bin.BinCode);
        if (delta > 0m && bin.CapacityQty > 0m)
        {
            var usedValue = await ScalarAsync(connection, transaction,
                "SELECT COALESCE(SUM(qty),0) FROM bin_stock_balances WHERE company_id = @c AND bin_id = @b",
                cancellationToken, ("@c", companyId), ("@b", bin.BinId)).ConfigureAwait(false);
            var used = Convert.ToDecimal(usedValue, CultureInfo.InvariantCulture);
            if (used + delta > bin.CapacityQty)
                throw new AppError(ErrorCodes.BinCapacityExceeded,
                    $"Bin '{bin.BinCode}' capacity {bin.CapacityQty} would be exceeded ({used} used).",
                    bin.BinCode);
        }
        await ExecAsync(connection, transaction, isPg
            ? """INSERT INTO bin_stock_balances (company_id, warehouse_id, bin_id, material_id, qty) VALUES (@c,@w,@b,@m,@q) ON CONFLICT (company_id, bin_id, material_id) DO UPDATE SET qty = EXCLUDED.qty, updated_at = NOW()"""
            : """INSERT INTO bin_stock_balances (company_id, warehouse_id, bin_id, material_id, qty) VALUES (@c,@w,@b,@m,@q) ON CONFLICT(company_id, bin_id, material_id) DO UPDATE SET qty = excluded.qty, updated_at = datetime('now')""",
            cancellationToken, ("@c", companyId), ("@w", warehouseId), ("@b", bin.BinId),
            ("@m", materialId), ("@q", next)).ConfigureAwait(false);

        var has171 = await Has171Async(connection, transaction, isPg, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<(LotSlice Lot, decimal Qty)> movementSlices = slices.Count > 0
            ? slices
            : new List<(LotSlice, decimal)>
              { (new LotSlice(bin.BinId, bin.BinCode, string.Empty, null, 0m, 0m, current), Math.Abs(delta)) };
        foreach (var (lot, qty) in movementSlices)
        {
            if (qty <= 0m) continue;
            var note = lot.BatchNo.Length == 0 ? null
                : string.IsNullOrWhiteSpace(lot.ExpiryDate)
                    ? $"batch {lot.BatchNo}"
                    : $"batch {lot.BatchNo} expiry {lot.ExpiryDate}";
            await ExecAsync(connection, transaction,
                """INSERT INTO bin_stock_movements (company_id, warehouse_id, bin_id, material_id, movement_type, document_no, qty_in, qty_out, note, created_by) VALUES (@c,@w,@b,@m,@t,@doc,@in,@out,@note,@by)""",
                cancellationToken, ("@c", companyId), ("@w", warehouseId), ("@b", bin.BinId),
                ("@m", materialId), ("@t", movementType), ("@doc", documentNo ?? ""),
                ("@in", delta > 0m ? qty : 0m), ("@out", delta < 0m ? qty : 0m),
                ("@note", (object?)note ?? DBNull.Value),
                ("@by", (object?)actor ?? DBNull.Value)).ConfigureAwait(false);
            if (!has171) continue;
            if (delta > 0m)
            {
                // First expiry recorded for a batch lot wins; a later
                // receipt of the same batch does not rewrite FEFO.
                await ExecAsync(connection, transaction, isPg
                    ? """INSERT INTO bin_stock_lots (company_id, warehouse_id, bin_id, material_id, batch_no, expiry_date, qty) VALUES (@c,@w,@b,@m,@batch,@exp,@q) ON CONFLICT (company_id, bin_id, material_id, batch_no) DO UPDATE SET qty = bin_stock_lots.qty + EXCLUDED.qty, expiry_date = COALESCE(bin_stock_lots.expiry_date, EXCLUDED.expiry_date), updated_at = NOW()"""
                    : """INSERT INTO bin_stock_lots (company_id, warehouse_id, bin_id, material_id, batch_no, expiry_date, qty) VALUES (@c,@w,@b,@m,@batch,@exp,@q) ON CONFLICT(company_id, bin_id, material_id, batch_no) DO UPDATE SET qty = bin_stock_lots.qty + excluded.qty, expiry_date = COALESCE(bin_stock_lots.expiry_date, excluded.expiry_date), updated_at = datetime('now')""",
                    cancellationToken, ("@c", companyId), ("@w", warehouseId), ("@b", bin.BinId),
                    ("@m", materialId), ("@batch", lot.BatchNo),
                    ("@exp", (object?)lot.ExpiryDate ?? DBNull.Value), ("@q", qty)).ConfigureAwait(false);
            }
            else if (lot.LotRowQty > 0m)
            {
                await ExecAsync(connection, transaction, $"""
                    UPDATE bin_stock_lots
                    SET qty = CASE WHEN qty - @q < 0 THEN 0 ELSE qty - @q END,
                        updated_at = {(isPg ? "NOW()" : "datetime('now')")}
                    WHERE company_id = @c AND bin_id = @b AND material_id = @m AND batch_no = @batch
                    """, cancellationToken, ("@q", qty), ("@c", companyId), ("@b", bin.BinId),
                    ("@m", materialId), ("@batch", lot.BatchNo)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Single-bin signed delta with FEFO lot planning and the
    /// other-owner reservation guard. Returns the lot slices moved
    /// (empty on a pre-171 schema, where only the aggregate moves).</summary>
    private static async Task<IReadOnlyList<PickAllocation>> AdjustBinAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyId, long warehouseId, long binId, long materialId, decimal delta,
        string movementType, string documentNo, string? actor, CancellationToken cancellationToken,
        string? batchNo, string? expiryDate, string? ownerKind, string? ownerId, int ownerLineNo)
    {
        var isPg = IsPg(provider);
        if (delta == 0m)
            throw new AppError(ErrorCodes.BinInvalid, "Bin quantity is zero.", binId.ToString(CultureInfo.InvariantCulture));
        var bin = await RequireBinAsync(connection, transaction, isPg, companyId, warehouseId, binId, cancellationToken).ConfigureAwait(false);
        await RequireStockableAsync(connection, transaction, materialId, cancellationToken).ConfigureAwait(false);
        var current = await BinBalanceAsync(connection, transaction, provider, companyId, binId, materialId, cancellationToken).ConfigureAwait(false);
        if (current + delta < 0m)
            throw new AppError(ErrorCodes.BinStockInsufficient,
                $"Bin '{bin.BinCode}' holds {current} of material {materialId}; {Math.Abs(delta)} requested.",
                bin.BinCode);

        if (!await Has171Async(connection, transaction, isPg, cancellationToken).ConfigureAwait(false))
        {
            await ApplyBinDeltaAsync(connection, transaction, isPg, companyId, warehouseId,
                bin, materialId, delta, movementType, documentNo, actor,
                Array.Empty<(LotSlice, decimal)>(), cancellationToken).ConfigureAwait(false);
            return Array.Empty<PickAllocation>();
        }

        if (delta > 0m)
        {
            var slice = new LotSlice(binId, bin.BinCode, batchNo?.Trim() ?? string.Empty,
                string.IsNullOrWhiteSpace(expiryDate) ? null : expiryDate.Trim(),
                delta, 0m, current);
            await ApplyBinDeltaAsync(connection, transaction, isPg, companyId, warehouseId,
                bin, materialId, delta, movementType, documentNo, actor,
                new List<(LotSlice, decimal)> { (slice, delta) }, cancellationToken).ConfigureAwait(false);
            return new[] { new PickAllocation(binId, bin.BinCode, slice.BatchNo, slice.ExpiryDate, delta) };
        }

        var qty = -delta;
        var reservations = await LoadReservationsAsync(connection, transaction, isPg,
            companyId, warehouseId, materialId, cancellationToken).ConfigureAwait(false);
        var lots = await LoadLotsAsync(connection, transaction, isPg, companyId,
            warehouseId, materialId, binId, cancellationToken).ConfigureAwait(false);
        var plan = new List<(LotSlice Lot, decimal Take)>();
        if (!string.IsNullOrWhiteSpace(batchNo))
        {
            var lot = lots.FirstOrDefault(l => l.BatchNo == batchNo.Trim());
            var pickable = lot is null ? 0m
                : PickableOf(lot, reservations, ownerKind, ownerId, ownerLineNo);
            if (lot is null || pickable < qty)
            {
                if (lot is not null && lot.Qty >= qty)
                    throw new AppError(ErrorCodes.BinReserved,
                        $"Batch '{batchNo}' in bin '{bin.BinCode}' is reserved for another document.",
                        bin.BinCode);
                throw new AppError(ErrorCodes.BinStockInsufficient,
                    $"Bin '{bin.BinCode}' batch '{batchNo}' holds {lot?.Qty ?? 0m} of material {materialId}; {qty} requested.",
                    bin.BinCode);
            }
            plan.Add((lot, qty));
        }
        else
        {
            var remaining = qty;
            foreach (var lot in lots.OrderBy(l => l, FefoComparer.Instance))
            {
                if (remaining <= 0m) break;
                var pickable = PickableOf(lot, reservations, ownerKind, ownerId, ownerLineNo);
                if (pickable <= 0m) continue;
                var take = Math.Min(remaining, pickable);
                plan.Add((lot, take));
                remaining -= take;
            }
            if (remaining > 0m)
                throw new AppError(ErrorCodes.BinReserved,
                    $"Bin '{bin.BinCode}' holds {current} of material {materialId}, but {qty - remaining} is pickable; the rest is reserved for other documents.",
                    bin.BinCode);
        }
        await ApplyBinDeltaAsync(connection, transaction, isPg, companyId, warehouseId,
            bin, materialId, delta, movementType, documentNo, actor,
            plan, cancellationToken).ConfigureAwait(false);
        foreach (var (lot, take) in plan)
            await ConsumeOwnHoldAsync(connection, transaction, isPg, reservations,
                lot, take, ownerKind, ownerId, ownerLineNo, actor, cancellationToken).ConfigureAwait(false);
        return plan.Select(p => new PickAllocation(binId, bin.BinCode,
            p.Lot.BatchNo, p.Lot.ExpiryDate, p.Take)).ToList();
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
                materialId, qty, documentNo ?? "", actor, cancellationToken: cancellationToken).ConfigureAwait(false);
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
                row.MaterialId, qty, row.DocumentNo, actor, cancellationToken: cancellationToken).ConfigureAwait(false);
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
                row.MaterialId, row.Qty, row.DocumentNo, actor, cancellationToken: cancellationToken).ConfigureAwait(false);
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
            $"SELECT warehouse_id FROM warehouses WHERE {WarehouseCompanyPredicate} AND warehouse_id = @w AND is_deleted = {(isPg ? "FALSE" : "0")}",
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
