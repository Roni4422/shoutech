using System.Data.Common;
using System.Globalization;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.Infrastructure;

/// <summary>
/// Stock reservations for posted sales orders (migration 139, sales-cycle
/// §18 gap). A reservation is a hold on physical stock, never a stock
/// movement: posting a sales order reserves min(remaining, free) per line
/// in base units, delivery/direct-invoice posting consumes the owning
/// order's hold through <see cref="StockValuationEngine"/>, and
/// cancel/close/amend releases what is no longer owed. The ledger row per
/// order line is the authority; material_stock_balances.reserved_qty is
/// its transactionally maintained aggregate, and the valuation engine
/// refuses any issue that would enter another order's hold (SAL-7030).
/// Service/non-stock materials never reserve. All methods run inside the
/// caller's transaction so reservation, stock, GL, and document status
/// commit or roll back together. Migration 171: every hold change also
/// syncs the bin-level hold (WarehouseBins.SyncBinReservationAsync,
/// FEFO lots) in the same transaction, so reserved bin quantity is
/// not pickable by other documents; fulfilment consumption and
/// cancel/close release flow through the same sync.
/// </summary>
public static class StockReservations
{
    public const string StatusActive = "Active";
    public const string StatusPartiallyConsumed = "PartiallyConsumed";
    public const string StatusConsumed = "Consumed";
    public const string StatusReleased = "Released";

    /// <summary>A planned consumption of one reservation by one issue.</summary>
    public sealed record ConsumptionPlan(string ReservationId, decimal Qty);

    private sealed record OrderHead(long DocId, string CompanyText, string DocNo, string Status, long? WarehouseId);
    private sealed record OrderLine(long LineId, int LineNo, long? MaterialId, string? MaterialCode,
        string? Unit, decimal Qty, long? WarehouseId, decimal? UomFactor);
    private sealed record ReservationRow(string ReservationId, int LineNo, long WarehouseId, long MaterialId,
        decimal ReservedQty, decimal ConsumedQty, decimal ReleasedQty, string Status);
    private sealed record BalanceRow(long Id, decimal OnHand, decimal Reserved);

    // ------------------------------------------------------------ reserve

    /// <summary>
    /// Reserves (or reconciles) the holds for a posted sales order:
    /// per stockable line, desired hold = min(remaining-to-fulfill,
    /// current hold + free stock), all in base units. Partial holds are
    /// normal — shortage never blocks posting. Idempotent: re-running it
    /// on an already-reserved order changes nothing.
    /// </summary>
    public static async Task ReserveForSalesOrderAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, long orderId, string actor, CancellationToken cancellationToken = default)
    {
        var prov = NormalizeProvider(provider);
        var isPg = prov == "PostgreSQL";
        EnsureTable(connection, transaction, prov);
        var order = await LoadOrderAsync(connection, transaction, isPg, companyId, orderId, cancellationToken).ConfigureAwait(false);
        if (order is null || order.Status != CommercialDocumentStatus.Posted)
            return;
        var companyCode = PartyLedger.ResolveCompanyCode(connection, transaction, prov, order.CompanyText);
        var lines = await LoadLinesAsync(connection, transaction, orderId, cancellationToken).ConfigureAwait(false);

        // Deterministic balance-lock order (warehouse, material, line)
        // keeps concurrent reservations deadlock-free on PostgreSQL.
        var plans = new List<(OrderLine Line, long WarehouseId, decimal Equivalent, decimal OrderedBase, decimal RemainingBase)>();
        foreach (var line in lines)
        {
            if (line.MaterialId is not long materialId)
                continue;
            if (!await IsStockableAsync(connection, transaction, materialId, cancellationToken).ConfigureAwait(false))
                continue;
            var warehouseId = line.WarehouseId ?? order.WarehouseId
                ?? await ResolveDefaultWarehouseAsync(connection, transaction, isPg, companyCode, cancellationToken).ConfigureAwait(false);
            var equivalent = await EquivalentAsync(connection, transaction, line, cancellationToken).ConfigureAwait(false);
            var orderedBase = line.Qty * equivalent;
            var remainingBase = await RemainingBaseAsync(connection, transaction, isPg, order, line, equivalent, cancellationToken).ConfigureAwait(false);
            plans.Add((line, warehouseId, equivalent, orderedBase, remainingBase));
        }

        decimal totalReserved = 0m;
        foreach (var (line, warehouseId, _, orderedBase, remainingBase) in plans
                     .OrderBy(p => p.WarehouseId).ThenBy(p => p.Line.MaterialId).ThenBy(p => p.Line.LineNo))
        {
            var materialId = line.MaterialId!.Value;
            var row = await LoadReservationAsync(connection, transaction, isPg, order.CompanyText,
                orderId, line.LineNo, warehouseId, materialId, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                row = await InsertReservationAsync(connection, transaction, isPg, order, companyCode,
                    line, warehouseId, orderedBase, actor, cancellationToken).ConfigureAwait(false);
            }
            else if (row.Status is StatusReleased or StatusConsumed)
            {
                // Repost after amend/reversal: the row is reused, its
                // quantities restart, and the event ledger keeps history.
                await ResetReservationAsync(connection, transaction, isPg, row.ReservationId, actor, cancellationToken).ConfigureAwait(false);
                row = row with { ReservedQty = 0m, ConsumedQty = 0m, ReleasedQty = 0m, Status = StatusActive };
            }

            var balance = await LoadBalanceAsync(connection, transaction, isPg, companyCode, warehouseId, materialId, cancellationToken).ConfigureAwait(false);
            var freeQty = balance is null ? 0m : Math.Max(0m, balance.OnHand - balance.Reserved);
            var desired = Math.Min(remainingBase, row.ReservedQty + freeQty);
            var delta = desired - row.ReservedQty;
            var released = row.ReleasedQty;
            if (delta > 0m)
            {
                await AdjustBalanceReservedAsync(connection, transaction, isPg, companyCode, warehouseId, materialId, delta, line.MaterialCode, cancellationToken).ConfigureAwait(false);
                await InsertEventAsync(connection, transaction, isPg, row.ReservationId, order.CompanyText, companyCode,
                    "Reserve", delta, CommercialDocKinds.SalesOrder, orderId, order.DocNo, actor, null, cancellationToken).ConfigureAwait(false);
            }
            else if (delta < 0m)
            {
                await AdjustBalanceReservedAsync(connection, transaction, isPg, companyCode, warehouseId, materialId, delta, line.MaterialCode, cancellationToken).ConfigureAwait(false);
                released += -delta;
                await InsertEventAsync(connection, transaction, isPg, row.ReservationId, order.CompanyText, companyCode,
                    "Release", -delta, CommercialDocKinds.SalesOrder, orderId, order.DocNo, actor,
                    "Reservation reconciled to the remaining quantity.", cancellationToken).ConfigureAwait(false);
            }

            var status = remainingBase <= 0m ? StatusConsumed
                : row.ConsumedQty > 0m ? StatusPartiallyConsumed
                : StatusActive;
            await UpdateReservationAsync(connection, transaction, isPg, row.ReservationId,
                orderedBase, desired, row.ConsumedQty, released, status, actor,
                status == StatusConsumed ? "Order line fully fulfilled." : null, cancellationToken).ConfigureAwait(false);
            await SyncBinHoldAsync(connection, transaction, prov, companyCode, orderId,
                line.LineNo, warehouseId, materialId, desired, order.DocNo, actor,
                cancellationToken).ConfigureAwait(false);
            totalReserved += desired;
        }

        DocEvents.Write(connection, transaction, prov, order.CompanyText, "SALES",
            CommercialDocKinds.SalesOrder, orderId, order.DocNo, DocEventTypes.Allocated, actor,
            $"stock reserved={totalReserved.ToString(CultureInfo.InvariantCulture)} base units");
    }

    // ------------------------------------------------------------ release

    /// <summary>Releases every remaining hold of a sales order (cancel,
    /// close, amend-to-draft). Consumed quantities stay consumed.</summary>
    public static async Task ReleaseForSalesOrderAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, long orderId, string actor, string reason, CancellationToken cancellationToken = default)
    {
        var prov = NormalizeProvider(provider);
        var isPg = prov == "PostgreSQL";
        if (!PartyLedger.TableExists(connection, transaction, prov, "stock_reservations"))
            return;
        var order = await LoadOrderAsync(connection, transaction, isPg, companyId, orderId, cancellationToken).ConfigureAwait(false);
        if (order is null)
            return;
        var companyCode = PartyLedger.ResolveCompanyCode(connection, transaction, prov, order.CompanyText);
        var rows = await LoadOrderReservationsAsync(connection, transaction, isPg, order.CompanyText, orderId, cancellationToken).ConfigureAwait(false);

        decimal totalReleased = 0m;
        foreach (var row in rows.Where(r => r.Status is StatusActive or StatusPartiallyConsumed))
        {
            if (row.ReservedQty > 0m)
            {
                await AdjustBalanceReservedAsync(connection, transaction, isPg, companyCode, row.WarehouseId, row.MaterialId,
                    -row.ReservedQty, null, cancellationToken).ConfigureAwait(false);
                await InsertEventAsync(connection, transaction, isPg, row.ReservationId, order.CompanyText, companyCode,
                    "Release", row.ReservedQty, CommercialDocKinds.SalesOrder, orderId, order.DocNo, actor, reason, cancellationToken).ConfigureAwait(false);
                totalReleased += row.ReservedQty;
            }
            await UpdateReservationAsync(connection, transaction, isPg, row.ReservationId,
                null, 0m, row.ConsumedQty, row.ReleasedQty + row.ReservedQty, StatusReleased, actor, reason, cancellationToken).ConfigureAwait(false);
            await SyncBinHoldAsync(connection, transaction, prov, companyCode, orderId,
                row.LineNo, row.WarehouseId, row.MaterialId, 0m, order.DocNo, actor,
                cancellationToken).ConfigureAwait(false);
        }

        if (rows.Count > 0)
            DocEvents.Write(connection, transaction, prov, order.CompanyText, "SALES",
                CommercialDocKinds.SalesOrder, orderId, order.DocNo, DocEventTypes.Allocated, actor,
                $"stock reservation released={totalReleased.ToString(CultureInfo.InvariantCulture)} base units: {reason}");
    }

    // ------------------------------------------------------------ consume

    /// <summary>
    /// Plans how much of an issue (delivery or direct invoice line, base
    /// units) consumes the source order line's reservation. Creates the
    /// reservation first for orders posted before migration 139, so a
    /// legacy order can only take currently free stock. The reservation
    /// row stays locked until the caller's transaction commits.
    /// </summary>
    public static async Task<ConsumptionPlan?> PlanConsumptionAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, long orderId, int sourceLineNo, long warehouseId, long materialId,
        decimal baseQty, string actor, CancellationToken cancellationToken = default)
    {
        if (baseQty <= 0m)
            return null;
        var prov = NormalizeProvider(provider);
        var isPg = prov == "PostgreSQL";
        EnsureTable(connection, transaction, prov);
        var companyText = companyId.ToString("D");
        var row = await LoadReservationAsync(connection, transaction, isPg, companyText,
            orderId, sourceLineNo, warehouseId, materialId, cancellationToken).ConfigureAwait(false);
        if (row is null || row.Status is StatusReleased or StatusConsumed)
        {
            await ReserveForSalesOrderAsync(connection, transaction, prov, companyId, orderId, actor, cancellationToken).ConfigureAwait(false);
            row = await LoadReservationAsync(connection, transaction, isPg, companyText,
                orderId, sourceLineNo, warehouseId, materialId, cancellationToken).ConfigureAwait(false);
        }
        if (row is null || row.ReservedQty <= 0m)
            return null;
        return new ConsumptionPlan(row.ReservationId, Math.Min(baseQty, row.ReservedQty));
    }

    /// <summary>Records a planned consumption after the valuation engine
    /// accepted the issue (the engine already decremented the aggregate
    /// hold in the same balance update).</summary>
    public static async Task RecordConsumptionAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, long orderId, ConsumptionPlan plan,
        string sourceDocKind, long sourceDocId, string sourceDocNo, string actor,
        CancellationToken cancellationToken = default)
    {
        var prov = NormalizeProvider(provider);
        var isPg = prov == "PostgreSQL";
        var order = await LoadOrderAsync(connection, transaction, isPg, companyId, orderId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.StockReservationInvalid,
                $"The sales order '{orderId}' for a reservation consumption was not found.", orderId.ToString(CultureInfo.InvariantCulture));
        var companyCode = PartyLedger.ResolveCompanyCode(connection, transaction, prov, order.CompanyText);
        var row = await LoadReservationByIdAsync(connection, transaction, isPg, plan.ReservationId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.StockReservationInvalid,
                "The stock reservation for this issue was not found.", sourceDocNo);
        if (plan.Qty > row.ReservedQty)
            throw new AppError(ErrorCodes.StockReservationInvalid,
                $"The reservation consumption {plan.Qty} exceeds the reserved quantity {row.ReservedQty}.", sourceDocNo);

        await UpdateReservationAsync(connection, transaction, isPg, row.ReservationId,
            null, row.ReservedQty - plan.Qty, row.ConsumedQty + plan.Qty, row.ReleasedQty,
            StatusPartiallyConsumed, actor, null, cancellationToken).ConfigureAwait(false);
        await SyncBinHoldAsync(connection, transaction, prov, companyCode, orderId,
            row.LineNo, row.WarehouseId, row.MaterialId, row.ReservedQty - plan.Qty,
            order.DocNo, actor, cancellationToken).ConfigureAwait(false);
        await InsertEventAsync(connection, transaction, isPg, row.ReservationId, order.CompanyText, companyCode,
            "Consume", plan.Qty, sourceDocKind, sourceDocId, sourceDocNo, actor, null, cancellationToken).ConfigureAwait(false);
        DocEvents.Write(connection, transaction, prov, order.CompanyText, "SALES",
            CommercialDocKinds.SalesOrder, orderId, order.DocNo, DocEventTypes.Allocated, actor,
            $"stock reservation consumed={plan.Qty.ToString(CultureInfo.InvariantCulture)} base units by {sourceDocKind} {sourceDocNo}");
    }

    /// <summary>
    /// After a delivery/invoice posts, releases any hold above the
    /// quantity still owed (fulfillment may have come from another
    /// warehouse) and closes lines that are fully fulfilled.
    /// </summary>
    public static async Task ReconcileAfterFulfillmentAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, long orderId, string actor,
        string sourceDocKind, long sourceDocId, string sourceDocNo,
        CancellationToken cancellationToken = default)
    {
        var prov = NormalizeProvider(provider);
        var isPg = prov == "PostgreSQL";
        if (!PartyLedger.TableExists(connection, transaction, prov, "stock_reservations"))
            return;
        var order = await LoadOrderAsync(connection, transaction, isPg, companyId, orderId, cancellationToken).ConfigureAwait(false);
        if (order is null || order.Status != CommercialDocumentStatus.Posted)
            return;
        var companyCode = PartyLedger.ResolveCompanyCode(connection, transaction, prov, order.CompanyText);
        var lines = await LoadLinesAsync(connection, transaction, orderId, cancellationToken).ConfigureAwait(false);
        var rows = await LoadOrderReservationsAsync(connection, transaction, isPg, order.CompanyText, orderId, cancellationToken).ConfigureAwait(false);

        foreach (var row in rows.Where(r => r.Status is StatusActive or StatusPartiallyConsumed))
        {
            var line = lines.FirstOrDefault(l => l.LineNo == RowLineNo(row));
            if (line is null || line.MaterialId is not long materialId)
                continue;
            var equivalent = await EquivalentAsync(connection, transaction, line, cancellationToken).ConfigureAwait(false);
            var remainingBase = await RemainingBaseAsync(connection, transaction, isPg, order, line, equivalent, cancellationToken).ConfigureAwait(false);
            var reserved = row.ReservedQty;
            var released = row.ReleasedQty;
            if (reserved > remainingBase)
            {
                var excess = reserved - remainingBase;
                await AdjustBalanceReservedAsync(connection, transaction, isPg, companyCode, row.WarehouseId, materialId,
                    -excess, line.MaterialCode, cancellationToken).ConfigureAwait(false);
                released += excess;
                reserved = remainingBase;
                await InsertEventAsync(connection, transaction, isPg, row.ReservationId, order.CompanyText, companyCode,
                    "Release", excess, sourceDocKind, sourceDocId, sourceDocNo, actor,
                    "Fulfilled quantity no longer needs this hold.", cancellationToken).ConfigureAwait(false);
            }
            var status = remainingBase <= 0m ? StatusConsumed
                : row.ConsumedQty > 0m ? StatusPartiallyConsumed
                : StatusActive;
            await UpdateReservationAsync(connection, transaction, isPg, row.ReservationId,
                null, reserved, row.ConsumedQty, released, status, actor,
                status == StatusConsumed ? "Order line fully fulfilled." : null, cancellationToken).ConfigureAwait(false);
            await SyncBinHoldAsync(connection, transaction, prov, companyCode, orderId,
                row.LineNo, row.WarehouseId, row.MaterialId, reserved, order.DocNo,
                actor, cancellationToken).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ restore

    /// <summary>
    /// Restores the reservation consumption of a reversed delivery or
    /// direct invoice after its stock has been received back. Only a
    /// still-posted order regains its hold; a closed/cancelled order
    /// stays released.
    /// </summary>
    public static async Task RestoreForReversalAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string sourceDocKind, long sourceDocId, string sourceDocNo,
        string actor, string reason, CancellationToken cancellationToken = default)
    {
        var prov = NormalizeProvider(provider);
        var isPg = prov == "PostgreSQL";
        if (!PartyLedger.TableExists(connection, transaction, prov, "stock_reservations"))
            return;
        var companyText = companyId.ToString("D");

        var netByReservation = new Dictionary<string, decimal>(StringComparer.Ordinal);
        await using (var events = CreateCommand(connection, transaction, """
            SELECT reservation_id, event_type, COALESCE(SUM(qty), 0)
            FROM stock_reservation_events
            WHERE company_id = @company AND source_doc_kind = @kind AND source_doc_id = @doc
              AND event_type IN ('Consume', 'Restore')
            GROUP BY reservation_id, event_type
            """))
        {
            Add(events, "@company", companyText);
            Add(events, "@kind", sourceDocKind);
            Add(events, "@doc", sourceDocId);
            await using var reader = await events.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var id = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!;
                var qty = Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture);
                netByReservation[id] = netByReservation.GetValueOrDefault(id)
                    + (reader.GetString(1) == "Consume" ? qty : -qty);
            }
        }

        foreach (var (reservationId, net) in netByReservation.Where(kv => kv.Value > 0m))
        {
            var row = await LoadReservationByIdAsync(connection, transaction, isPg, reservationId, cancellationToken).ConfigureAwait(false);
            if (row is null)
                continue;
            var orderId = await LoadReservationOrderIdAsync(connection, transaction, reservationId, cancellationToken).ConfigureAwait(false);
            var order = await LoadOrderAsync(connection, transaction, isPg, companyId, orderId, cancellationToken).ConfigureAwait(false);
            if (order is null || order.Status != CommercialDocumentStatus.Posted)
                continue;
            var companyCode = PartyLedger.ResolveCompanyCode(connection, transaction, prov, order.CompanyText);
            var lines = await LoadLinesAsync(connection, transaction, orderId, cancellationToken).ConfigureAwait(false);
            var line = lines.FirstOrDefault(l => l.LineNo == RowLineNo(row));
            if (line is null)
                continue;
            var equivalent = await EquivalentAsync(connection, transaction, line, cancellationToken).ConfigureAwait(false);
            var remainingBase = await RemainingBaseAsync(connection, transaction, isPg, order, line, equivalent, cancellationToken).ConfigureAwait(false);
            var balance = await LoadBalanceAsync(connection, transaction, isPg, companyCode, row.WarehouseId, row.MaterialId, cancellationToken).ConfigureAwait(false);
            var freeQty = balance is null ? 0m : Math.Max(0m, balance.OnHand - balance.Reserved);
            var restore = Math.Min(net, Math.Min(freeQty, Math.Max(0m, remainingBase - row.ReservedQty)));
            if (restore < net)
                throw new AppError(ErrorCodes.StockReservationInvalid,
                    $"The reservation of {net} for '{line.MaterialCode}' cannot be restored after reversing '{sourceDocNo}'.",
                    line.MaterialCode ?? sourceDocNo);

            await AdjustBalanceReservedAsync(connection, transaction, isPg, companyCode, row.WarehouseId, row.MaterialId,
                restore, line.MaterialCode, cancellationToken).ConfigureAwait(false);
            var consumed = row.ConsumedQty - restore;
            await UpdateReservationAsync(connection, transaction, isPg, row.ReservationId,
                null, row.ReservedQty + restore, consumed, row.ReleasedQty,
                consumed > 0m ? StatusPartiallyConsumed : StatusActive, actor, null, cancellationToken).ConfigureAwait(false);
            await SyncBinHoldAsync(connection, transaction, prov, companyCode, orderId,
                row.LineNo, row.WarehouseId, row.MaterialId, row.ReservedQty + restore,
                order.DocNo, actor, cancellationToken).ConfigureAwait(false);
            await InsertEventAsync(connection, transaction, isPg, row.ReservationId, order.CompanyText, companyCode,
                "Restore", restore, sourceDocKind, sourceDocId, sourceDocNo, actor, reason, cancellationToken).ConfigureAwait(false);
            DocEvents.Write(connection, transaction, prov, order.CompanyText, "SALES",
                CommercialDocKinds.SalesOrder, orderId, order.DocNo, DocEventTypes.Allocated, actor,
                $"stock reservation restored={restore.ToString(CultureInfo.InvariantCulture)} base units by reversal of {sourceDocKind} {sourceDocNo}");
        }
    }

    // ------------------------------------------------------------ reading

    /// <summary>Reserved base quantity per source line (order progress).</summary>
    public static async Task<IReadOnlyDictionary<int, decimal>> ReservedBaseByLineAsync(
        DbConnection connection, DbTransaction? transaction, string provider,
        Guid companyId, long orderId, CancellationToken cancellationToken = default)
    {
        var prov = NormalizeProvider(provider);
        if (!PartyLedger.TableExists(connection, transaction, prov, "stock_reservations"))
            return new Dictionary<int, decimal>();
        await using var command = CreateCommand(connection, transaction, """
            SELECT source_line_no, COALESCE(SUM(reserved_qty), 0)
            FROM stock_reservations
            WHERE company_id = @company AND sales_order_id = @order
              AND status IN ('Active', 'PartiallyConsumed')
            GROUP BY source_line_no
            """);
        Add(command, "@company", companyId.ToString("D"));
        Add(command, "@order", orderId);
        var result = new Dictionary<int, decimal>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        return result;
    }

    // ------------------------------------------------------------ helpers

    private static int RowLineNo(ReservationRow row) => row.LineNo;

    /// <summary>Syncs the bin-level hold (migration 171) to this order
    /// line's warehouse-level hold, inside the caller's transaction.
    /// Skipped on a pre-171 schema; a warehouse without bins holds
    /// nothing at bin level. Quantities are base units, the basis of
    /// the warehouse reservation.</summary>
    private static async Task SyncBinHoldAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, long orderId, int lineNo, long warehouseId,
        long materialId, decimal desiredQty, string docNo, string actor,
        CancellationToken cancellationToken)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "bin_reservations"))
            return;
        await WarehouseBins.SyncBinReservationAsync(connection, transaction, provider,
            companyCode, warehouseId, materialId, desiredQty,
            CommercialDocKinds.SalesOrder,
            orderId.ToString(CultureInfo.InvariantCulture), lineNo, docNo, actor,
            cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureTable(DbConnection connection, DbTransaction transaction, string provider)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "stock_reservations"))
            throw new AppError(ErrorCodes.StockReservationInvalid,
                "Stock reservation storage is unavailable; run the database migrations.", "stock_reservations");
    }

    private static async Task<OrderHead?> LoadOrderAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        Guid companyId, long orderId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT doc_id, company_id, doc_kind, doc_no, status, warehouse_id
            FROM sales_documents
            WHERE doc_id = @doc AND is_deleted = {(isPg ? "FALSE" : "0")}
            """);
        Add(command, "@doc", orderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        var companyText = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!;
        if (!string.Equals(companyText, companyId.ToString("D"), StringComparison.OrdinalIgnoreCase)
            || reader.GetString(2) != CommercialDocKinds.SalesOrder)
            return null;
        return new OrderHead(
            Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
            companyText, reader.GetString(3), reader.GetString(4),
            reader.IsDBNull(5) ? null : Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture));
    }

    private static async Task<List<OrderLine>> LoadLinesAsync(
        DbConnection connection, DbTransaction transaction, long orderId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, """
            SELECT line_id, line_no, material_id, material_code, unit, qty, warehouse_id, uom_factor
            FROM sales_document_lines
            WHERE doc_id = @doc
            ORDER BY line_no
            """);
        Add(command, "@doc", orderId);
        var lines = new List<OrderLine>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            lines.Add(new OrderLine(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                reader.IsDBNull(2) ? null : Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                reader.IsDBNull(6) ? null : Convert.ToInt64(reader.GetValue(6), CultureInfo.InvariantCulture),
                reader.IsDBNull(7) ? null : Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture)));
        }
        return lines;
    }

    private static async Task<decimal> RemainingBaseAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        OrderHead order, OrderLine line, decimal equivalent, CancellationToken cancellationToken)
    {
        if (line.MaterialId is not long materialId)
            return 0m;
        decimal fulfilledBase = 0m;
        await using (var command = CreateCommand(connection, transaction, $"""
            SELECT l.qty, l.unit, l.uom_factor
            FROM document_links dl
            JOIN sales_documents d
              ON d.company_id = dl.company_id AND d.doc_id = dl.target_doc_id AND d.doc_kind = dl.target_doc_kind
            JOIN sales_document_lines l ON l.doc_id = d.doc_id
            WHERE dl.company_id = @company AND dl.source_doc_kind = @orderKind AND dl.source_doc_id = @order
              AND dl.target_doc_kind IN (@deliveryKind, @invoiceKind)
              AND d.status = @posted AND d.is_deleted = {(isPg ? "FALSE" : "0")}
              AND l.line_no = @line AND l.material_id = @material
              AND (dl.target_doc_kind = @deliveryKind OR NOT EXISTS (
                  SELECT 1 FROM document_links dlv
                  WHERE dlv.company_id = dl.company_id AND dlv.source_doc_kind = @deliveryKind
                    AND dlv.target_doc_kind = @invoiceKind AND dlv.target_doc_id = d.doc_id))
            """))
        {
            Add(command, "@company", order.CompanyText);
            Add(command, "@orderKind", CommercialDocKinds.SalesOrder);
            Add(command, "@order", order.DocId);
            Add(command, "@deliveryKind", CommercialDocKinds.DeliveryNote);
            Add(command, "@invoiceKind", CommercialDocKinds.SalesInvoice);
            Add(command, "@posted", CommercialDocumentStatus.Posted);
            Add(command, "@line", line.LineNo);
            Add(command, "@material", materialId);
            var fulfilled = new List<(decimal Qty, string? Unit, decimal? Factor)>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                fulfilled.Add((
                    Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture)));
            }
            foreach (var (qty, unit, factor) in fulfilled)
            {
                var targetEquivalent = factor is decimal f && f > 0m
                    ? f
                    : await UnitEquivalents.ResolveAsync(connection, transaction, null, materialId, unit, cancellationToken).ConfigureAwait(false);
                fulfilledBase += qty * targetEquivalent;
            }
        }
        return Math.Max(0m, line.Qty * equivalent - fulfilledBase);
    }

    private static async Task<decimal> EquivalentAsync(
        DbConnection connection, DbTransaction transaction, OrderLine line, CancellationToken cancellationToken)
        => line.UomFactor is decimal factor && factor > 0m
            ? factor
            : await UnitEquivalents.ResolveAsync(connection, transaction, null, line.MaterialId!.Value, line.Unit, cancellationToken).ConfigureAwait(false);

    private static async Task<bool> IsStockableAsync(
        DbConnection connection, DbTransaction transaction, long materialId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, """
            SELECT is_stocked, is_service, item_type FROM materials WHERE material_id = @material
            """);
        Add(command, "@material", materialId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return true;
        var isStocked = !reader.IsDBNull(0) && Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture);
        var isService = !reader.IsDBNull(1) && Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
        var itemType = reader.IsDBNull(2) ? null : reader.GetValue(2)?.ToString();
        return isStocked && !isService
               && !string.Equals(itemType, "Service", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<long> ResolveDefaultWarehouseAsync(
        DbConnection connection, DbTransaction transaction, bool isPg, string companyCode, CancellationToken cancellationToken)
    {
        await using (var command = CreateCommand(connection, transaction, $"""
            SELECT warehouse_id FROM warehouses
            WHERE company_id = @company AND is_deleted = {(isPg ? "FALSE" : "0")}
            ORDER BY warehouse_id LIMIT 1
            """))
        {
            Add(command, "@company", companyCode);
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (value is not null and not DBNull)
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        await using var insert = CreateCommand(connection, transaction, isPg
            ? "INSERT INTO warehouses (company_id, warehouse_code, warehouse_name_ar, is_active) VALUES (@company, 'MAIN', 'Main Warehouse', TRUE) RETURNING warehouse_id"
            : "INSERT INTO warehouses (company_id, warehouse_code, warehouse_name_ar, is_active) VALUES (@company, 'MAIN', 'Main Warehouse', 1); SELECT last_insert_rowid();");
        Add(insert, "@company", companyCode);
        return Convert.ToInt64(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static async Task<BalanceRow?> LoadBalanceAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyCode, long warehouseId, long materialId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT stock_balance_id, available_qty, reserved_qty
            FROM material_stock_balances
            WHERE company_id = @company AND warehouse_id = @warehouse AND material_id = @material
              AND is_deleted = {(isPg ? "FALSE" : "0")}
            LIMIT 1{(isPg ? " FOR UPDATE" : string.Empty)}
            """);
        Add(command, "@company", companyCode);
        Add(command, "@warehouse", warehouseId);
        Add(command, "@material", materialId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new BalanceRow(
            Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
            Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
            Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture));
    }

    private static async Task AdjustBalanceReservedAsync(
        DbConnection connection, DbTransaction transaction, bool isPg,
        string companyCode, long warehouseId, long materialId, decimal delta, string? materialCode,
        CancellationToken cancellationToken)
    {
        if (delta == 0m)
            return;
        var balance = await LoadBalanceAsync(connection, transaction, isPg, companyCode, warehouseId, materialId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.StockReservationInvalid,
                $"No stock balance exists for '{materialCode}' in warehouse {warehouseId}.", materialCode ?? materialId.ToString(CultureInfo.InvariantCulture));
        var next = balance.Reserved + delta;
        if (next < 0m || (delta > 0m && next > Math.Max(0m, balance.OnHand)))
            throw new AppError(ErrorCodes.StockReservationInvalid,
                $"The reservation for '{materialCode}' exceeds the available stock.", materialCode ?? materialId.ToString(CultureInfo.InvariantCulture));
        await using var command = CreateCommand(connection, transaction, $"""
            UPDATE material_stock_balances
            SET reserved_qty = @reserved, last_updated = {(isPg ? "NOW()" : "datetime('now')")}
            WHERE stock_balance_id = @id
            """);
        Add(command, "@reserved", next);
        Add(command, "@id", balance.Id);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new AppError(ErrorCodes.StockReservationInvalid,
                $"The stock balance for '{materialCode}' changed while its reservation was being recorded.", materialCode ?? materialId.ToString(CultureInfo.InvariantCulture));
    }

    private static async Task<ReservationRow?> LoadReservationAsync(
        DbConnection connection, DbTransaction transaction, bool isPg, string companyText,
        long orderId, int lineNo, long warehouseId, long materialId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT reservation_id, source_line_no, warehouse_id, material_id, reserved_qty, consumed_qty, released_qty, status
            FROM stock_reservations
            WHERE company_id = @company AND sales_order_id = @order AND source_line_no = @line
              AND warehouse_id = @warehouse AND material_id = @material
            LIMIT 1{(isPg ? " FOR UPDATE" : string.Empty)}
            """);
        Add(command, "@company", companyText);
        Add(command, "@order", orderId);
        Add(command, "@line", lineNo);
        Add(command, "@warehouse", warehouseId);
        Add(command, "@material", materialId);
        return await ReadReservationAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ReservationRow?> LoadReservationByIdAsync(
        DbConnection connection, DbTransaction transaction, bool isPg, string reservationId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT reservation_id, source_line_no, warehouse_id, material_id, reserved_qty, consumed_qty, released_qty, status
            FROM stock_reservations
            WHERE reservation_id = @id
            LIMIT 1{(isPg ? " FOR UPDATE" : string.Empty)}
            """);
        Add(command, "@id", reservationId);
        return await ReadReservationAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<List<ReservationRow>> LoadOrderReservationsAsync(
        DbConnection connection, DbTransaction transaction, bool isPg, string companyText, long orderId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            SELECT reservation_id, source_line_no, warehouse_id, material_id, reserved_qty, consumed_qty, released_qty, status
            FROM stock_reservations
            WHERE company_id = @company AND sales_order_id = @order
            ORDER BY warehouse_id, material_id, source_line_no{(isPg ? " FOR UPDATE" : string.Empty)}
            """);
        Add(command, "@company", companyText);
        Add(command, "@order", orderId);
        var rows = new List<ReservationRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(ReadReservation(reader));
        return rows;
    }

    private static async Task<ReservationRow?> ReadReservationAsync(DbCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadReservation(reader) : null;
    }

    private static ReservationRow ReadReservation(DbDataReader reader) => new(
        Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!,
        Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
        Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
        Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
        Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
        Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
        Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
        reader.GetString(7));

    private static async Task<long> LoadReservationOrderIdAsync(
        DbConnection connection, DbTransaction transaction, string reservationId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT sales_order_id FROM stock_reservations WHERE reservation_id = @id");
        Add(command, "@id", reservationId);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static async Task<ReservationRow> InsertReservationAsync(
        DbConnection connection, DbTransaction transaction, bool isPg, OrderHead order, string companyCode,
        OrderLine line, long warehouseId, decimal orderedBase, string actor, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("D");
        await using var command = CreateCommand(connection, transaction, """
            INSERT INTO stock_reservations
                (reservation_id, company_id, company_code, sales_order_id, sales_order_no,
                 source_line_no, source_line_id, warehouse_id, material_id, material_code,
                 ordered_qty, reserved_qty, consumed_qty, released_qty, status, created_by, updated_by)
            VALUES (@id, @company, @code, @order, @docNo, @line, @lineId, @warehouse, @material, @materialCode,
                    @ordered, 0, 0, 0, 'Active', @actor, @actor)
            """);
        Add(command, "@id", id);
        Add(command, "@company", order.CompanyText);
        Add(command, "@code", companyCode);
        Add(command, "@order", order.DocId);
        Add(command, "@docNo", order.DocNo);
        Add(command, "@line", line.LineNo);
        Add(command, "@lineId", line.LineId);
        Add(command, "@warehouse", warehouseId);
        Add(command, "@material", line.MaterialId!.Value);
        Add(command, "@materialCode", (object?)line.MaterialCode ?? DBNull.Value);
        Add(command, "@ordered", orderedBase);
        Add(command, "@actor", actor.Trim());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return new ReservationRow(id, line.LineNo, warehouseId, line.MaterialId.Value, 0m, 0m, 0m, StatusActive);
    }

    private static async Task ResetReservationAsync(
        DbConnection connection, DbTransaction transaction, bool isPg, string reservationId, string actor, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, $"""
            UPDATE stock_reservations
            SET reserved_qty = 0, consumed_qty = 0, released_qty = 0, status = 'Active',
                closed_by = NULL, closed_at = NULL, close_reason = NULL,
                updated_by = @actor, updated_at = {(isPg ? "NOW()" : "datetime('now')")}
            WHERE reservation_id = @id
            """);
        Add(command, "@actor", actor.Trim());
        Add(command, "@id", reservationId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task UpdateReservationAsync(
        DbConnection connection, DbTransaction transaction, bool isPg, string reservationId,
        decimal? orderedQty, decimal reservedQty, decimal consumedQty, decimal releasedQty,
        string status, string actor, string? closeReason, CancellationToken cancellationToken)
    {
        var closed = status is StatusConsumed or StatusReleased;
        await using var command = CreateCommand(connection, transaction, $"""
            UPDATE stock_reservations
            SET ordered_qty = {(orderedQty.HasValue ? "@ordered" : "ordered_qty")},
                reserved_qty = @reserved, consumed_qty = @consumed, released_qty = @released,
                status = @status, updated_by = @actor, updated_at = {(isPg ? "NOW()" : "datetime('now')")},
                closed_by = @closedBy, closed_at = {(closed ? (isPg ? "NOW()" : "datetime('now')") : "NULL")},
                close_reason = @closeReason
            WHERE reservation_id = @id
            """);
        if (orderedQty.HasValue)
            Add(command, "@ordered", orderedQty.Value);
        Add(command, "@reserved", reservedQty);
        Add(command, "@consumed", consumedQty);
        Add(command, "@released", releasedQty);
        Add(command, "@status", status);
        Add(command, "@actor", actor.Trim());
        Add(command, "@closedBy", closed ? actor.Trim() : DBNull.Value);
        Add(command, "@closeReason", (object?)closeReason ?? DBNull.Value);
        Add(command, "@id", reservationId);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new AppError(ErrorCodes.StockReservationInvalid,
                "The stock reservation changed while it was being recorded.", reservationId);
    }

    private static async Task InsertEventAsync(
        DbConnection connection, DbTransaction transaction, bool isPg, string reservationId,
        string companyText, string companyCode, string eventType, decimal qty,
        string? sourceDocKind, long? sourceDocId, string? sourceDocNo, string actor, string? reason,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, """
            INSERT INTO stock_reservation_events
                (event_id, reservation_id, company_id, company_code, event_type, qty,
                 source_doc_kind, source_doc_id, source_doc_no, actor, reason)
            VALUES (@id, @reservation, @company, @code, @type, @qty, @kind, @doc, @docNo, @actor, @reason)
            """);
        Add(command, "@id", Guid.NewGuid().ToString("D"));
        Add(command, "@reservation", reservationId);
        Add(command, "@company", companyText);
        Add(command, "@code", companyCode);
        Add(command, "@type", eventType);
        Add(command, "@qty", qty);
        Add(command, "@kind", (object?)sourceDocKind ?? DBNull.Value);
        Add(command, "@doc", (object?)sourceDocId ?? DBNull.Value);
        Add(command, "@docNo", (object?)sourceDocNo ?? DBNull.Value);
        Add(command, "@actor", actor.Trim());
        Add(command, "@reason", (object?)reason ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction is not null)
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

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
