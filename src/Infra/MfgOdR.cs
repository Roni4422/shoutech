using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infra;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral Manufacturing persistence (SQLite + PostgreSQL):
/// parameterized SQL only, company scoping on every statement,
/// single-transaction writes. Posting follows the StkPost /
/// CommercialDocumentRepository stock convention: on-hand is
/// SUM(qty_in - qty_out) over item_stock_movements (mirrored in
/// item_stock_balances), items are resolved by company + code and
/// warehouses by id / code / first-active fallback.
/// </summary>
public sealed class MfgOrderRepository : IMfgOrderRepository
{
    /// <summary>All mfg_orders columns in ReadOrder ordinal order
    /// (034 base + 058 staged-workflow columns).</summary>
    private const string OrderColumns =
        "id, doc_no, doc_date, item_code, item_name, qty, unit_code, warehouse_code, overhead_amount, standard_unit_cost, total_cost, unit_cost, status, notes, " +
        "bom_id, bom_version, planned_start_date, planned_end_date, sales_order_doc_id, sales_order_no, cost_center, source_warehouse_code, wip_warehouse_code, target_warehouse_code, scrap_warehouse_code, produced_qty, accumulated_cost, wip_balance, variance_amount, standard_variance, project_code";

    private readonly string _provider;
    private readonly string _connectionString;

    public MfgOrderRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    internal string Provider => _provider;
    internal string ConnectionString => _connectionString;

    private string NotDeleted => _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";

    // ------------------------------------------------------------------
    // Queries
    // ------------------------------------------------------------------
    public async Task<IReadOnlyList<MfgOrder>> GetAllAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT {OrderColumns} FROM mfg_orders WHERE company_id = @company AND {NotDeleted} ORDER BY doc_no DESC");
        Add(command, "@company", companyId.Trim());
        var result = new List<MfgOrder>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadOrder(reader));
        foreach (var order in result)
            order.Lines = await ReadLinesAsync(connection, order.Id, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<MfgOrder?> GetByDocNoAsync(string companyId, int docNo, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT {OrderColumns} FROM mfg_orders WHERE company_id = @company AND doc_no = @doc AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@doc", docNo);
        MfgOrder? order = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                order = ReadOrder(reader);
        }
        if (order is not null)
            order.Lines = await ReadLinesAsync(connection, order.Id, cancellationToken).ConfigureAwait(false);
        return order;
    }

    /// <summary>Returns a non-consuming preview for the next manufacturing order number.</summary>
    public async Task<int> GetNextDocNoAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        // Preview only: never touch the sequence allocator while a user is
        // merely opening or resetting the entry form. SaveDraftAsync assigns
        // the definitive number under its write transaction.
        await using var command = CreateCommand(connection, null,
            "SELECT COALESCE(MAX(doc_no), 0) + 1 FROM mfg_orders WHERE company_id = @company");
        Add(command, "@company", companyId.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return checked(Convert.ToInt32(value, CultureInfo.InvariantCulture));
    }

    // ------------------------------------------------------------------
    // Save draft
    // ------------------------------------------------------------------
    public async Task SaveDraftAsync(string companyId, MfgOrder order, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(order);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, order.Id.ToString("D"));
            string? existingStatus = null;
            await using (var check = CreateCommand(connection, transaction,
                "SELECT status FROM mfg_orders WHERE company_id = @company AND id = @id"))
            {
                Add(check, "@company", companyId.Trim());
                Add(check, "@id", FormatGuid(order.Id));
                var value = await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                existingStatus = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            if (existingStatus is not null && existingStatus != MfgOrderStatuses.Draft)
                throw new InvalidOperationException($"Manufacturing order in status '{existingStatus}' cannot be edited; cancel and re-create it.");

            if (existingStatus is null)
            {
                // The number shown by the form is only a preview. Allocate
                // the definitive value inside this save transaction so two
                // users opening New simultaneously cannot collide.
                await using var next = CreateCommand(connection, transaction,
                    "SELECT COALESCE(MAX(doc_no), 0) + 1 FROM mfg_orders WHERE company_id = @company");
                Add(next, "@company", companyId.Trim());
                order.DocNo = Convert.ToInt32(await next.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
            else
            {
                await using var dup = CreateCommand(connection, transaction,
                    $"SELECT COUNT(*) FROM mfg_orders WHERE company_id = @company AND doc_no = @doc AND id <> @id AND {NotDeleted}");
                Add(dup, "@company", companyId.Trim());
                Add(dup, "@doc", order.DocNo);
                Add(dup, "@id", FormatGuid(order.Id));
                if (Convert.ToInt64(await dup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                    throw new InvalidOperationException($"Manufacturing order number {order.DocNo} already exists for this company.");
            }

            // Project dimension (migration 226): refuse an unknown /
            // completed project at save, not first at Issue posting.
            if (!string.IsNullOrWhiteSpace(order.ProjectCode))
                GlPosting.ResolveProjectIdByCode(connection, transaction, _provider,
                    ResolveCompanyGuid(connection, transaction, companyId), order.ProjectCode.Trim());
            ComputeTotals(order);
            if (existingStatus is null)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO mfg_orders (id, company_id, doc_no, doc_date, item_code, item_name, qty, unit_code, warehouse_code, overhead_amount, standard_unit_cost, total_cost, unit_cost, status, notes, bom_id, bom_version, planned_start_date, planned_end_date, sales_order_doc_id, sales_order_no, cost_center, project_code, source_warehouse_code, wip_warehouse_code, target_warehouse_code, scrap_warehouse_code, produced_qty, accumulated_cost, wip_balance, variance_amount, standard_variance, created_by) VALUES (@id, @company, @doc, @date, @item, @itemName, @qty, @unit, @warehouse, @overhead, @std, @total, @unitCost, @status, @notes, @bomId, @bomVersion, @plannedStart, @plannedEnd, @soDocId, @soNo, @costCenter, @project, @srcWhs, @wipWhs, @tgtWhs, @scrWhs, @producedQty, @accumulated, @wipBalance, @variance, @stdVariance, @user)");
                BindOrder(insert, companyId, order, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE mfg_orders SET doc_no = @doc, doc_date = @date, item_code = @item, item_name = @itemName, qty = @qty, unit_code = @unit, warehouse_code = @warehouse, overhead_amount = @overhead, standard_unit_cost = @std, total_cost = @total, unit_cost = @unitCost, notes = @notes, bom_id = @bomId, bom_version = @bomVersion, planned_start_date = @plannedStart, planned_end_date = @plannedEnd, sales_order_doc_id = @soDocId, sales_order_no = @soNo, cost_center = @costCenter, project_code = @project, source_warehouse_code = @srcWhs, wip_warehouse_code = @wipWhs, target_warehouse_code = @tgtWhs, scrap_warehouse_code = @scrWhs, produced_qty = @producedQty, accumulated_cost = @accumulated, wip_balance = @wipBalance, variance_amount = @variance, standard_variance = @stdVariance, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND status = 'Draft' AND {NotDeleted}");
                BindOrder(update, companyId, order, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Manufacturing order could not be updated (missing, deleted, or no longer draft).");
                await using var deleteLines = CreateCommand(connection, transaction,
                    "DELETE FROM mfg_order_lines WHERE order_id = @id");
                Add(deleteLines, "@id", FormatGuid(order.Id));
                await deleteLines.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var lineNo = 0;
            foreach (var line in order.Lines)
            {
                line.OrderId = order.Id;
                line.LineNo = ++lineNo;
                if (line.Id == Guid.Empty) line.Id = Guid.NewGuid();
                line.Amount = decimal.Round(line.Qty * line.UnitCost, 2);
                await using var insertLine = CreateCommand(connection, transaction,
                    "INSERT INTO mfg_order_lines (id, order_id, line_no, line_kind, item_code, item_name, qty, unit_code, unit_cost, standard_unit_cost, amount, consumed_qty, produced_qty, warehouse_code, cost_share_pct) VALUES (@id, @order, @lineNo, @kind, @item, @itemName, @qty, @unit, @cost, @std, @amount, @consumed, @produced, @warehouse, @share)");
                Add(insertLine, "@id", FormatGuid(line.Id));
                Add(insertLine, "@order", FormatGuid(order.Id));
                Add(insertLine, "@lineNo", line.LineNo);
                Add(insertLine, "@kind", line.LineKind);
                Add(insertLine, "@item", line.ItemCode.Trim());
                Add(insertLine, "@itemName", (object?)NullIfBlank(line.ItemName) ?? DBNull.Value);
                Add(insertLine, "@qty", line.Qty);
                Add(insertLine, "@unit", (object?)NullIfBlank(line.UnitCode) ?? DBNull.Value);
                Add(insertLine, "@cost", line.UnitCost);
                Add(insertLine, "@std", line.StandardUnitCost);
                Add(insertLine, "@amount", line.Amount);
                Add(insertLine, "@consumed", line.ConsumedQty);
                Add(insertLine, "@produced", line.ProducedQty);
                Add(insertLine, "@warehouse", (object?)NullIfBlank(line.WarehouseCode) ?? DBNull.Value);
                Add(insertLine, "@share", line.CostSharePct);
                await insertLine.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------------------------
    // Post: consume raw + produce finished in ONE transaction.
    // ------------------------------------------------------------------
    public async Task PostAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, orderId.ToString("D"));
            var order = await LoadOrderAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status != MfgOrderStatuses.Draft)
                throw new InvalidOperationException($"Only a draft manufacturing order can be posted (current status: '{order.Status}').");
            if (order.Lines.Count == 0)
                throw new InvalidOperationException("A manufacturing order requires at least one raw-item line.");

            var warehouseId = await ResolveWarehouseIdAsync(connection, transaction, companyId, order.WarehouseCode, cancellationToken).ConfigureAwait(false);
            var documentNo = $"MO-{order.DocNo}";
            var dateText = order.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            // Audit fix (MFG-1012): the legacy one-step Post can only
            // value a PURE stockable-raw order consistently. It used to
            // capitalize ComputeTotals (every line's entered amount +
            // overhead) into finished stock while the GL moved only the
            // engine-costed raw total, and by-product / scrap lines were
            // never received at all — stock and GL diverged by exactly
            // the non-raw / overhead / service share. Those orders are
            // refused here, before any movement, and directed to the
            // staged flow (Confirm -> Issue -> Finish), which absorbs
            // overhead/COST lines, credits service lines to Applied
            // Overhead, and receives by-products/scrap at their shares.
            var oneStepBlockers = new List<string>();
            if (order.OverheadAmount != 0m)
                oneStepBlockers.Add($"overhead {order.OverheadAmount.ToString(CultureInfo.InvariantCulture)}");
            foreach (var line in order.Lines.Where(l =>
                         !string.Equals(l.LineKind, MfgLineKinds.Raw, StringComparison.OrdinalIgnoreCase)))
                oneStepBlockers.Add($"{line.LineKind} line '{line.ItemCode.Trim()}'");
            var rawItems = new List<(MfgOrderLine Line, long ItemId)>();
            foreach (var line in order.Lines.Where(l =>
                         string.Equals(l.LineKind, MfgLineKinds.Raw, StringComparison.OrdinalIgnoreCase)))
            {
                var itemId = await ResolveItemIdAsync(connection, transaction, companyId, line.ItemCode, cancellationToken).ConfigureAwait(false);
                if (!await IsStockableAsync(connection, transaction, companyId, itemId, cancellationToken).ConfigureAwait(false))
                    oneStepBlockers.Add($"service / non-stock line '{line.ItemCode.Trim()}'");
                else
                    rawItems.Add((line, itemId));
            }
            var finishedId = await ResolveItemIdAsync(connection, transaction, companyId, order.ItemCode, cancellationToken).ConfigureAwait(false);
            if (!await IsStockableAsync(connection, transaction, companyId, finishedId, cancellationToken).ConfigureAwait(false))
                oneStepBlockers.Add($"service / non-stock finished item '{order.ItemCode.Trim()}'");
            if (oneStepBlockers.Count > 0)
                throw new AppError(ErrorCodes.MfgOneStepPostNotAllowed,
                    $"Manufacturing order {order.DocNo} cannot use one-step posting: {string.Join(", ", oneStepBlockers)}. Use the staged workflow (Confirm, Issue, Finish) instead.",
                    order.DocNo.ToString(CultureInfo.InvariantCulture), string.Join(", ", oneStepBlockers));

            // 1) Validate + consume every RAW line through the ONE
            //    valuation engine (Step 6, Phase B 053) — the private
            //    moving-average copy this repository used to carry is
            //    gone; consumption is costed per item cost_method.
            //    Non-stockable (service) lines never reach here: the
            //    MFG-1012 guard above sends them to the staged flow.
            //    Unit equivalents (Step 11, sweep MFG-2): stock moves in
            //    BASE units — a line expressed in a non-base unit consumes
            //    qty × equivalent(that unit), resolved by the SAME
            //    UnitEquivalents rule the invoice/chain paths use. The
            //    line keeps its display unit and display quantity on the
            //    order; only the stock crossing is converted. The
            //    availability guard compares base quantities, because
            //    on-hand is a base-unit figure.
            var rawEngineCosts = new List<(MfgOrderLine Line, decimal Cost)>();
            foreach (var (line, itemId) in rawItems)
            {
                var equivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, itemId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                var baseQty = line.Qty * equivalent;
                var onHand = await GetOnHandAsync(connection, transaction, companyId, warehouseId, itemId, cancellationToken).ConfigureAwait(false);
                if (onHand < baseQty)
                    throw new InvalidOperationException(
                        $"Insufficient stock for item '{line.ItemCode.Trim()}': required {baseQty} (base units), on hand {onHand} in warehouse {warehouseId}.");
                // Batch/serial (054): raw batch issues auto-allocate
                // FEFO/FIFO in the engine and the allocations are the
                // genealogy link (raw batch -> this order -> finished
                // batch); serial raw auto-picks in-stock serials.
                var consumed = StockValuationEngine.Apply(connection, transaction, _provider,
                    new StockMovementRequest(companyId.Trim(), warehouseId, itemId, dateText,
                        "MFG_CONSUME", documentNo, QtyIn: 0m, QtyOut: baseQty,
                        Note: $"Manufacturing order {documentNo} consumption",
                        AutoAllocateSerials: true, Actor: userId));
                rawEngineCosts.Add((line, -consumed.CostAmount));
            }

            // 2) Produce the finished item at the ENGINE value of what
            //    was consumed (rawTotal), never at the lines' entered
            //    amounts: finished stock, the order totals and the GL
            //    debit below are then the same number by construction.
            //    The receipt crosses into stock in BASE units
            //    (order.Qty x equivalent(finished unit)) carrying that
            //    exact total value (ReceiptCostAmount).
            var rawTotal = decimal.Round(rawEngineCosts.Sum(r => r.Cost), 2);
            order.TotalCost = rawTotal;
            order.UnitCost = order.Qty > 0
                ? decimal.Round(rawTotal / order.Qty, 4, MidpointRounding.AwayFromZero)
                : 0m;
            {
                var finishedEquivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, finishedId, order.UnitCode, cancellationToken).ConfigureAwait(false);
                var finishedBaseQty = order.Qty * finishedEquivalent;
                // Batch/serial (054): a batch-tracked finished item is
                // produced INTO a batch named after the order (design:
                // batch no defaults to the order's doc no) — together
                // with the raw allocations above this is the batch
                // genealogy. A serial-tracked finished item receives
                // system-generated serials MO-<doc>-<n> (Phenix allows
                // system-generated serials), one per base unit.
                var finishedTracking = BatchSerialCapture.LoadTracking(
                    connection, transaction, _provider, companyId.Trim(), finishedId);
                IReadOnlyList<BatchAllocationRequest>? finishedBatches = null;
                IReadOnlyList<SerialSelection>? finishedSerials = null;
                if (finishedTracking.HasBatch)
                    finishedBatches = new[] { new BatchAllocationRequest(documentNo, finishedBaseQty) };
                if (finishedTracking.HasSerial)
                {
                    if (finishedBaseQty != decimal.Truncate(finishedBaseQty))
                        throw new InvalidOperationException(
                            $"Finished item '{order.ItemCode.Trim()}' is serial-tracked: the produced quantity must be a whole number of units.");
                    finishedSerials = Enumerable.Range(1, (int)finishedBaseQty)
                        .Select(i => new SerialSelection($"{documentNo}-{i}"))
                        .ToList();
                }
                // Quality gate (Phase B 056): a QC-required finished
                // item is produced INTO the quarantine warehouse, not
                // sellable stock, and an InProcess inspection is
                // created against the order in this transaction;
                // completion releases it to the order warehouse.
                var qcProfile = QualityGate.LoadProfile(connection, transaction, _provider, companyId.Trim(), finishedId);
                var produceWarehouseId = warehouseId;
                long? quarantineId = null;
                if (qcProfile.QualityCheckRequired)
                {
                    var q = QualityGate.EnsureQuarantineWarehouse(connection, transaction, _provider, companyId.Trim());
                    if (q > 0)
                    {
                        quarantineId = q;
                        produceWarehouseId = q;
                    }
                }
                var produced = StockValuationEngine.Apply(connection, transaction, _provider,
                    new StockMovementRequest(companyId.Trim(), produceWarehouseId, finishedId, dateText,
                        "MFG_PRODUCE", documentNo, QtyIn: finishedBaseQty, QtyOut: 0m,
                        ReceiptCostAmount: rawTotal,
                        Note: $"Manufacturing order {documentNo} production",
                        BatchAllocations: finishedBatches,
                        Serials: finishedSerials, Actor: userId));
                if (quarantineId is not null)
                {
                    var batchId = produced.AllocationRecords
                        .FirstOrDefault(a => a.BatchId is not null)?.BatchId;
                    QualityGate.EnsureInspection(connection, transaction, _provider, companyId.Trim(),
                        QualityInspectionTypes.InProcess, "MFG", order.Id.ToString("D"), documentNo,
                        finishedId, batchId, warehouseId, quarantineId, null,
                        finishedBaseQty, dateText, userId);
                }
            }

            // 3) Persist computed costs + status (compare-and-swap on Draft).
            await using var update = CreateCommand(connection, transaction,
                $"UPDATE mfg_orders SET total_cost = @total, unit_cost = @unitCost, status = 'Posted', updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND status = 'Draft' AND {NotDeleted}");
            Add(update, "@total", order.TotalCost);
            Add(update, "@unitCost", order.UnitCost);
            Add(update, "@user", userId);
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", FormatGuid(order.Id));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Manufacturing order changed while posting.");
            order.Status = MfgOrderStatuses.Posted;

            // Real GL posting (Step 3, J-2): completion transfers the raw
            // items' value into finished inventory in this same
            // transaction — Dr Inventory (finished item's acc_inventory)
            // / Cr Inventory (each raw item's acc_inventory). Step 6:
            // the amounts are the valuation engine's consumption costs
            // (per item cost_method), not the order lines' entered
            // unit costs, so GL and the stock layer agree. (Overhead
            // orders never reach here — MFG-1012 above.)
            if (rawTotal > 0)
            {
                var companyGuid = ResolveCompanyGuid(connection, transaction, companyId);
                var glLines = new List<GlLineRequest>
                {
                    new(ItemInventoryAccount(connection, transaction, companyId, order.ItemCode), rawTotal, 0m)
                };
                // Per-line credits rounded to cents, with the rounding
                // residual on the largest line, so credits sum to the
                // debit exactly instead of drifting by a cent.
                var credits = rawEngineCosts.Where(r => r.Cost > 0)
                    .Select(r => (r.Line, Amount: decimal.Round(r.Cost, 2)))
                    .ToList();
                var residual = rawTotal - credits.Sum(c => c.Amount);
                if (residual != 0m && credits.Count > 0)
                {
                    var largest = credits.IndexOf(credits.MaxBy(c => c.Amount));
                    credits[largest] = (credits[largest].Line, credits[largest].Amount + residual);
                }
                foreach (var (rawLine, rawCost) in credits.Where(c => c.Amount > 0))
                    glLines.Add(new GlLineRequest(
                        ItemInventoryAccount(connection, transaction, companyId, rawLine.ItemCode), 0m, rawCost));
                GlPosting.PostInTransaction(connection, transaction, _provider,
                    new GlDocumentRequest(companyGuid, order.DocDate,
                        $"MFG {documentNo}", "MFG", order.Id.ToString("D"), documentNo,
                        string.Empty, 1m, WithProject(connection, transaction, companyGuid, order, glLines)),
                    userId);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------------------------
    // Cancel: draft -> status only; posted -> reversal movements.
    // ------------------------------------------------------------------
    public async Task CancelAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, orderId.ToString("D"));
            var order = await LoadOrderAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, DateOnly.FromDateTime(AppClock.Today));
            if (order.Status == MfgOrderStatuses.Cancelled)
                throw new InvalidOperationException("Manufacturing order is already cancelled.");
            if (order.Status == MfgOrderStatuses.Closed)
                throw StageError(order, "cancel");

            // Staged orders (058): reverse exactly what the stages
            // posted — scrap receipts out first (audit fix: valued
            // Warehouse-policy scrap is real stock whose GL leg is
            // reversed below, so leaving it on hand created inventory
            // with no GL; zero-value scrap-line receipts leave too),
            // then produced finished goods and by-products out,
            // consumed raw items back in at their original rates
            // and into their original batches/serials, then every
            // staged GL entry reversed through the shared path.
            if (order.Status is MfgOrderStatuses.Confirmed or MfgOrderStatuses.InProcess or MfgOrderStatuses.Completed)
            {
                var cancelDocNo = $"MO-{order.DocNo}";
                var cancelDate = DateOnly.FromDateTime(AppClock.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var targetWarehouseId = await ResolveWarehouseIdAsync(connection, transaction, companyId, order.EffectiveTargetWarehouse, cancellationToken).ConfigureAwait(false);

                // Scrap first, with its original batches/serials, so a
                // finished-goods reversal sharing the warehouse/item
                // can never consume the scrap identity (and vice versa).
                await ReverseScrapReceiptsAsync(connection, transaction, companyId,
                    cancelDocNo, cancelDate, userId, cancellationToken).ConfigureAwait(false);

                if (order.ProducedQty > 0)
                {
                    var finishedId = await ResolveItemIdAsync(connection, transaction, companyId, order.ItemCode, cancellationToken).ConfigureAwait(false);
                    if (await IsStockableAsync(connection, transaction, companyId, finishedId, cancellationToken).ConfigureAwait(false))
                    {
                        var finishedEquivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, finishedId, order.UnitCode, cancellationToken).ConfigureAwait(false);
                        var finishedBaseQty = order.ProducedQty * finishedEquivalent;
                        var produceWarehouseId = targetWarehouseId;
                        var onHand = await GetOnHandAsync(connection, transaction, companyId, produceWarehouseId, finishedId, cancellationToken).ConfigureAwait(false);
                        if (onHand < finishedBaseQty)
                        {
                            // QC-quarantined output sits in quarantine.
                            var qcProfile = QualityGate.LoadProfile(connection, transaction, _provider, companyId.Trim(), finishedId);
                            var quarantineId = qcProfile.QualityCheckRequired
                                ? QualityGate.EnsureQuarantineWarehouse(connection, transaction, _provider, companyId.Trim())
                                : 0;
                            if (quarantineId > 0 && await GetOnHandAsync(connection, transaction, companyId, quarantineId, finishedId, cancellationToken).ConfigureAwait(false) >= finishedBaseQty)
                                produceWarehouseId = quarantineId;
                            else
                                throw new InvalidOperationException(
                                    $"Cannot cancel: produced quantity of '{order.ItemCode.Trim()}' is no longer fully on hand (required {finishedBaseQty} base units, on hand {onHand}).");
                        }
                        StockValuationEngine.Apply(connection, transaction, _provider,
                            new StockMovementRequest(companyId.Trim(), produceWarehouseId, finishedId, cancelDate,
                                "MFG_PRODUCE_REV", cancelDocNo, QtyIn: 0m, QtyOut: finishedBaseQty,
                                Note: $"Manufacturing order {cancelDocNo} cancellation",
                                AutoAllocateSerials: true, Actor: userId));
                    }
                }

                foreach (var line in order.Lines.Where(l => l.LineKind == MfgLineKinds.ByProduct && l.ProducedQty > 0))
                {
                    var itemId = await ResolveItemIdAsync(connection, transaction, companyId, line.ItemCode, cancellationToken).ConfigureAwait(false);
                    if (!await IsStockableAsync(connection, transaction, companyId, itemId, cancellationToken).ConfigureAwait(false))
                        continue;
                    var equivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, itemId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                    var baseQty = line.ProducedQty * equivalent;
                    var onHand = await GetOnHandAsync(connection, transaction, companyId, targetWarehouseId, itemId, cancellationToken).ConfigureAwait(false);
                    if (onHand < baseQty)
                        throw new InvalidOperationException(
                            $"Cannot cancel: produced by-product '{line.ItemCode.Trim()}' is no longer fully on hand (required {baseQty} base units, on hand {onHand}).");
                    StockValuationEngine.Apply(connection, transaction, _provider,
                        new StockMovementRequest(companyId.Trim(), targetWarehouseId, itemId, cancelDate,
                            "MFG_PRODUCE_REV", cancelDocNo, QtyIn: 0m, QtyOut: baseQty,
                            Note: $"Manufacturing order {cancelDocNo} cancellation (by-product)",
                            AutoAllocateSerials: true, Actor: userId));
                }

                foreach (var line in order.Lines.Where(l => l.LineKind == MfgLineKinds.Raw && l.ConsumedQty > 0))
                {
                    var itemId = await ResolveItemIdAsync(connection, transaction, companyId, line.ItemCode, cancellationToken).ConfigureAwait(false);
                    if (!await IsStockableAsync(connection, transaction, companyId, itemId, cancellationToken).ConfigureAwait(false))
                        continue;
                    var warehouseId = await ResolveWarehouseIdAsync(connection, transaction, companyId,
                        line.WarehouseCode ?? order.EffectiveSourceWarehouse, cancellationToken).ConfigureAwait(false);
                    var equivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, itemId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                    var baseQty = line.ConsumedQty * equivalent;
                    var originalRate = OriginalIssueRate(connection, transaction, companyId, $"{cancelDocNo}-I", itemId, warehouseId);
                    var (batches, serials) = RebuildIssueAllocations(connection, transaction, companyId, cancelDocNo, itemId);
                    StockValuationEngine.Apply(connection, transaction, _provider,
                        new StockMovementRequest(companyId.Trim(), warehouseId, itemId, cancelDate,
                            "MFG_CONSUME_REV", cancelDocNo, QtyIn: baseQty, QtyOut: 0m,
                            ReceiptUnitCost: line.UnitCost, LinkedRate: originalRate,
                            Note: $"Manufacturing order {cancelDocNo} cancellation",
                            BatchAllocations: batches, Serials: serials, Actor: userId));
                }

                var companyGuid = ResolveCompanyGuid(connection, transaction, companyId);
                ReverseStagedGl(connection, transaction, companyGuid, order, userId);
                // Open job cards die with the order (migration 147);
                // their MFG-OPER entries were reversed just above.
                await MfgOpsRepository.CancelCardsInTransactionAsync(connection, transaction, _provider, companyId, order.Id, userId, cancellationToken).ConfigureAwait(false);
                order.WipBalance = 0m;
                await using (var zeroWip = CreateCommand(connection, transaction,
                    "UPDATE mfg_orders SET wip_balance = 0 WHERE company_id = @company AND id = @id"))
                {
                    Add(zeroWip, "@company", companyId.Trim());
                    Add(zeroWip, "@id", FormatGuid(order.Id));
                    await zeroWip.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                await InsertEventAsync(connection, transaction, companyId, order, "Cancel", DateOnly.FromDateTime(AppClock.Today), order.ProducedQty, 0m, null,
                    "Staged cancel: stock (incl. scrap receipts) + GL reversed.", userId, cancellationToken).ConfigureAwait(false);
            }

            if (order.Status == MfgOrderStatuses.Posted)
            {
                var warehouseId = await ResolveWarehouseIdAsync(connection, transaction, companyId, order.WarehouseCode, cancellationToken).ConfigureAwait(false);
                var documentNo = $"MO-{order.DocNo}";
                var dateText = DateOnly.FromDateTime(AppClock.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

                // The produced quantity must still be on hand to reverse out.
                // Non-stockable items (services) were never moved by Post,
                // so there is nothing to reverse for them either. The
                // reversal crosses in BASE units exactly as Post did
                // (Step 11): the finished guard and movement use
                // order.Qty × equivalent(finished unit).
                var finishedId = await ResolveItemIdAsync(connection, transaction, companyId, order.ItemCode, cancellationToken).ConfigureAwait(false);
                if (await IsStockableAsync(connection, transaction, companyId, finishedId, cancellationToken).ConfigureAwait(false))
                {
                    var finishedEquivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, finishedId, order.UnitCode, cancellationToken).ConfigureAwait(false);
                    var finishedBaseQty = order.Qty * finishedEquivalent;
                    var finishedOnHand = await GetOnHandAsync(connection, transaction, companyId, warehouseId, finishedId, cancellationToken).ConfigureAwait(false);
                    if (finishedOnHand < finishedBaseQty)
                        throw new InvalidOperationException(
                            $"Cannot cancel: produced quantity of '{order.ItemCode.Trim()}' is no longer fully on hand (required {finishedBaseQty} base units, on hand {finishedOnHand}).");
                    // Batch/serial (054): the reversal consumes the
                    // order's own finished batch (FEFO finds only it)
                    // and auto-picks the produced serials.
                    StockValuationEngine.Apply(connection, transaction, _provider,
                        new StockMovementRequest(companyId.Trim(), warehouseId, finishedId, dateText,
                            "MFG_PRODUCE_REV", documentNo, QtyIn: 0m, QtyOut: finishedBaseQty,
                            Note: $"Manufacturing order {documentNo} cancellation",
                            AutoAllocateSerials: true, Actor: userId));
                }

                foreach (var line in order.Lines.Where(l => l.LineKind == MfgLineKinds.Raw))
                {
                    var itemId = await ResolveItemIdAsync(connection, transaction, companyId, line.ItemCode, cancellationToken).ConfigureAwait(false);
                    if (!await IsStockableAsync(connection, transaction, companyId, itemId, cancellationToken).ConfigureAwait(false))
                        continue;
                    // Raw items re-enter at their ORIGINAL consumption
                    // rate (the rate the order consumed them at), never at
                    // a re-typed line cost (Step 6 return rule) — in BASE
                    // units, symmetric with the consumption (Step 11); the
                    // fallback receipt cost is the line cost restated per
                    // base unit for the case the linked rate is missing.
                    var equivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, itemId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                    var (baseQty, baseUnitCost) = UnitEquivalents.ToBase(line.Qty, line.UnitCost, equivalent);
                    var originalRate = StockValuationEngine.TryGetDocumentRate(
                        connection, transaction, _provider, companyId.Trim(), documentNo, itemId, warehouseId, issued: true);
                    // Batch/serial (054): raw re-enters its ORIGINAL
                    // batches/serials via the order's document number.
                    StockValuationEngine.Apply(connection, transaction, _provider,
                        new StockMovementRequest(companyId.Trim(), warehouseId, itemId, dateText,
                            "MFG_CONSUME_REV", documentNo, QtyIn: baseQty, QtyOut: 0m,
                            ReceiptUnitCost: baseUnitCost, LinkedRate: originalRate,
                            Note: $"Manufacturing order {documentNo} cancellation",
                            OriginalDocumentNo: documentNo, Actor: userId));
                }
            }

            // GL reversal (Step 3): cancelling a posted order reverses
            // its completion entry through the shared Reverse path, in
            // this same transaction. Orders posted before Step 3 have no
            // GL entry and simply have nothing to reverse.
            if (order.Status == MfgOrderStatuses.Posted)
            {
                var companyGuid = ResolveCompanyGuid(connection, transaction, companyId);
                var glEntryId = GlPosting.FindEntryBySource(connection, transaction, _provider, companyGuid, "MFG", order.Id.ToString("D"));
                if (glEntryId is not null)
                    GlPosting.ReverseInTransaction(connection, transaction, _provider, glEntryId.Value, userId,
                        $"Manufacturing order {order.DocNo} cancelled");
            }

            await using var update = CreateCommand(connection, transaction,
                $"UPDATE mfg_orders SET status = 'Cancelled', updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND status = @from AND {NotDeleted}");
            Add(update, "@user", userId);
            Add(update, "@company", companyId.Trim());
            Add(update, "@id", FormatGuid(order.Id));
            Add(update, "@from", order.Status);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Manufacturing order changed while cancelling.");

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ==================================================================
    // Staged workflow (migration 058): Confirm -> Issue -> Finish ->
    // Close, WIP + variance GL through GlPosting. Every stage is ONE
    // transaction. GL mapping (canonical template codes, GlAccounts):
    //   Issue : Dr WIP (1211, fallback Inventory 1203)
    //           / Cr Inventory (per component acc_inventory, fallback 1203)
    //           service-line costs ride the same entry as
    //           Cr Applied Overhead (409, fallback COGS 401).
    //   Finish: overhead absorption Dr WIP / Cr Applied Overhead (409->401);
    //           receipt Dr Finished Goods (1212 -> item acc_inventory
    //           -> 1203) + Dr by-product inventory / Cr WIP at the pool.
    //   Close : remaining WIP settled Dr/Cr Variance (406 -> 401) vs WIP.
    // ==================================================================

    public async Task<MfgStageResult> ConfirmAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, orderId.ToString("D"));
            var order = await LoadOrderAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status != MfgOrderStatuses.Draft)
                throw StageError(order, "confirm");
            if (order.Lines.Count == 0)
                throw new InvalidOperationException("A manufacturing order requires at least one raw-item line.");

            // Staged actuals start from zero at Confirm: the header's
            // TotalCost/UnitCost up to now are the DRAFT ESTIMATE
            // (lines x entered unit costs + overhead, ComputeTotals),
            // while the staged flow accumulates ACTUAL finished-goods
            // value receipt by receipt. Carrying the estimate into the
            // actuals would corrupt every downstream figure (unit cost,
            // standard variance at Close).
            order.TotalCost = 0m;
            order.UnitCost = 0m;
            order.AccumulatedCost = 0m;
            order.WipBalance = 0m;
            order.ProducedQty = 0m;
            await UpdateOrderStageAsync(connection, transaction, companyId, order, MfgOrderStatuses.Confirmed, userId, cancellationToken).ConfigureAwait(false);
            // Job cards from the BOM routing (migration 147), in the
            // same transaction: a confirmed order always carries its
            // executable operation steps.
            await MfgOpsRepository.GenerateCardsInTransactionAsync(connection, transaction, _provider, companyId, order, userId, cancellationToken).ConfigureAwait(false);
            await InsertEventAsync(connection, transaction, companyId, order, "Confirm", order.DocDate, 0m, 0m, null, null, userId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MfgStageResult(order.Id, MfgOrderStatuses.Confirmed, 0m, null, order.WipBalance, order.ProducedQty);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<MfgStageResult> IssueAsync(string companyId, Guid orderId, IReadOnlyList<MfgIssueLine> issues, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        ArgumentNullException.ThrowIfNull(issues);
        if (issues.Count == 0) throw new InvalidOperationException("At least one issue line is required.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, orderId.ToString("D"));
            var order = await LoadOrderAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status is not (MfgOrderStatuses.Confirmed or MfgOrderStatuses.InProcess))
                throw StageError(order, "issue items");
            var seq = await NextEventSeqAsync(connection, transaction, order.Id, cancellationToken).ConfigureAwait(false);
            var documentNo = $"MO-{order.DocNo}";
            var issueDocNo = $"{documentNo}-I{seq}";
            var dateText = order.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var companyGuid = ResolveCompanyGuid(connection, transaction, companyId);
            var wipAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.WorkInProgress, GlAccounts.Inventory);
            var overheadAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.AppliedManufacturingOverhead, GlAccounts.Cogs);

            var stockCost = 0m;
            var serviceCost = 0m;
            var glLines = new List<GlLineRequest>();
            var issuedQtyTotal = 0m;
            foreach (var issue in issues)
            {
                if (issue.Qty <= 0)
                    throw new InvalidOperationException("Issue quantities must be greater than zero.");
                var line = order.Lines.FirstOrDefault(l => l.Id == issue.LineId)
                    ?? throw new InvalidOperationException("An issue line does not belong to this order.");
                if (line.LineKind != MfgLineKinds.Raw)
                    throw new InvalidOperationException($"Only raw-item lines can be issued ('{line.ItemCode}' is {line.LineKind}).");
                if (issue.Qty > line.RemainingToIssue)
                    throw new AppError(ErrorCodes.MfgIssueExceedsRequired,
                        $"Issuing {issue.Qty} of '{line.ItemCode.Trim()}' exceeds the remaining required quantity {line.RemainingToIssue}.",
                        line.ItemCode.Trim(), issue.Qty.ToString(CultureInfo.InvariantCulture));
                var itemId = await ResolveItemIdAsync(connection, transaction, companyId, line.ItemCode, cancellationToken).ConfigureAwait(false);
                issuedQtyTotal += issue.Qty;
                if (!await IsStockableAsync(connection, transaction, companyId, itemId, cancellationToken).ConfigureAwait(false))
                {
                    // Service item: cost enters WIP at its entered
                    // rate with no stock movement (owner service rule);
                    // its GL leg credits Applied Overhead in this entry.
                    var entered = decimal.Round(issue.Qty * line.UnitCost, 2);
                    serviceCost += entered;
                    line.ConsumedQty += issue.Qty;
                    continue;
                }
                var warehouseId = await ResolveWarehouseIdAsync(connection, transaction, companyId,
                    line.WarehouseCode ?? order.EffectiveSourceWarehouse, cancellationToken).ConfigureAwait(false);
                var equivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, itemId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                var baseQty = issue.Qty * equivalent;
                var onHand = await GetOnHandAsync(connection, transaction, companyId, warehouseId, itemId, cancellationToken).ConfigureAwait(false);
                if (onHand < baseQty)
                    throw new InvalidOperationException(
                        $"Insufficient stock for item '{line.ItemCode.Trim()}': required {baseQty} (base units), on hand {onHand} in warehouse {warehouseId}.");
                // 054: batch issues auto-allocate FEFO/FIFO inside the
                // engine; serial issues auto-pick in-stock serials. The
                // allocations written are the genealogy link.
                var consumed = StockValuationEngine.Apply(connection, transaction, _provider,
                    new StockMovementRequest(companyId.Trim(), warehouseId, itemId, dateText,
                        "MFG_CONSUME", issueDocNo, QtyIn: 0m, QtyOut: baseQty,
                        Note: $"Manufacturing order {documentNo} issue {seq}",
                        AutoAllocateSerials: true, Actor: userId));
                var cost = -consumed.CostAmount;
                stockCost += cost;
                glLines.Add(new GlLineRequest(
                    ItemInventoryAccount(connection, transaction, companyId, line.ItemCode), 0m, decimal.Round(cost, 2)));
                line.ConsumedQty += issue.Qty;
            }

            var total = decimal.Round(stockCost + serviceCost, 2);
            string? journalDocNo = null;
            if (total > 0)
            {
                var lines = new List<GlLineRequest>
                {
                    new(wipAccount, total, 0m, NullIfBlank(order.CostCenter))
                };
                lines.AddRange(glLines);
                if (serviceCost > 0)
                    lines.Add(new GlLineRequest(overheadAccount, 0m, decimal.Round(serviceCost, 2)));
                var posted = GlPosting.PostInTransaction(connection, transaction, _provider,
                    new GlDocumentRequest(companyGuid, order.DocDate,
                        $"MFG issue {issueDocNo}", "MFG-ISSUE", order.Id.ToString("D") + "#" + seq, issueDocNo,
                        string.Empty, 1m, WithProject(connection, transaction, companyGuid, order, lines)),
                    userId);
                journalDocNo = posted.DocumentNumber;
            }

            foreach (var issue in issues)
            {
                var line = order.Lines.First(l => l.Id == issue.LineId);
                await UpdateLineActualAsync(connection, transaction, line, cancellationToken).ConfigureAwait(false);
            }
            order.AccumulatedCost = decimal.Round(order.AccumulatedCost + total, 2);
            order.WipBalance = decimal.Round(order.WipBalance + total, 2);
            order.Status = MfgOrderStatuses.InProcess;
            await UpdateOrderStageAsync(connection, transaction, companyId, order, order.Status, userId, cancellationToken).ConfigureAwait(false);
            await InsertEventAsync(connection, transaction, companyId, order, "Issue", order.DocDate, issuedQtyTotal, total, journalDocNo, issueDocNo, userId, cancellationToken, seq).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MfgStageResult(order.Id, order.Status, total, journalDocNo, order.WipBalance, order.ProducedQty);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }


    /// <summary>Stage 6 item return (de-issue): issued-but-unused
    /// RAW quantities go back to their source warehouse at the ORIGINAL
    /// issue rate, into their original batches/serials (net of earlier
    /// returns); service lines reverse at their entered rate with no
    /// stock movement (owner service rule). GL Dr Inventory (service:
    /// Dr Applied Overhead) / Cr WIP in one MFG-RETURN entry; consumed
    /// quantities, accumulated cost and the WIP balance fall by the
    /// returned value, so Finish/Close and Cancel all see the net
    /// position. Allowed while InProcess or Completed (unused item
    /// is typically returned after production, before Close settles
    /// the variance); beyond the consumed quantity is MFG-1011.</summary>
    public async Task<MfgStageResult> ReturnAsync(string companyId, Guid orderId, IReadOnlyList<MfgReturnLine> returns, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        ArgumentNullException.ThrowIfNull(returns);
        if (returns.Count == 0) throw new InvalidOperationException("At least one return line is required.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, orderId.ToString("D"));
            var order = await LoadOrderAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status is not (MfgOrderStatuses.InProcess or MfgOrderStatuses.Completed))
                throw StageError(order, "return items");
            // Aggregate duplicate instructions for one line before the
            // consumed-quantity guard, so split rows cannot slip past it.
            var aggregated = returns
                .GroupBy(r => r.LineId)
                .Select(g => new MfgReturnLine(g.Key, g.Sum(r => r.Qty)))
                .ToList();
            var seq = await NextEventSeqAsync(connection, transaction, order.Id, cancellationToken).ConfigureAwait(false);
            var documentNo = $"MO-{order.DocNo}";
            var returnDocNo = $"{documentNo}-R{seq}";
            var dateText = order.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var companyGuid = ResolveCompanyGuid(connection, transaction, companyId);
            var wipAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.WorkInProgress, GlAccounts.Inventory);
            var overheadAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.AppliedManufacturingOverhead, GlAccounts.Cogs);

            var stockValue = 0m;
            var serviceValue = 0m;
            var glLines = new List<GlLineRequest>();
            var returnedQtyTotal = 0m;
            foreach (var instruction in aggregated)
            {
                if (instruction.Qty <= 0)
                    throw new InvalidOperationException("Return quantities must be greater than zero.");
                var line = order.Lines.FirstOrDefault(l => l.Id == instruction.LineId)
                    ?? throw new InvalidOperationException("A return line does not belong to this order.");
                if (line.LineKind != MfgLineKinds.Raw)
                    throw new InvalidOperationException($"Only raw-item lines can be returned ('{line.ItemCode}' is {line.LineKind}).");
                if (instruction.Qty > line.ConsumedQty)
                    throw new AppError(ErrorCodes.MfgReturnExceedsIssued,
                        $"Returning {instruction.Qty} of '{line.ItemCode.Trim()}' exceeds the issued quantity {line.ConsumedQty}.",
                        line.ItemCode.Trim(), instruction.Qty.ToString(CultureInfo.InvariantCulture));
                var itemId = await ResolveItemIdAsync(connection, transaction, companyId, line.ItemCode, cancellationToken).ConfigureAwait(false);
                returnedQtyTotal += instruction.Qty;
                if (!await IsStockableAsync(connection, transaction, companyId, itemId, cancellationToken).ConfigureAwait(false))
                {
                    // Service item: reverse the entered-rate cost out
                    // of WIP; nothing ever entered stock for it.
                    serviceValue += decimal.Round(instruction.Qty * line.UnitCost, 2);
                    line.ConsumedQty -= instruction.Qty;
                    continue;
                }
                var warehouseId = await ResolveWarehouseIdAsync(connection, transaction, companyId,
                    line.WarehouseCode ?? order.EffectiveSourceWarehouse, cancellationToken).ConfigureAwait(false);
                var equivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, itemId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                var baseQty = instruction.Qty * equivalent;
                var originalRate = OriginalIssueRate(connection, transaction, companyId, $"{documentNo}-I", itemId, warehouseId);
                var (batches, serials) = TakeReturnAllocations(connection, transaction, companyId, documentNo, itemId, baseQty);
                var (fallbackBaseQty, fallbackBaseUnitCost) = UnitEquivalents.ToBase(instruction.Qty, line.UnitCost, equivalent);
                _ = fallbackBaseQty;
                var received = StockValuationEngine.Apply(connection, transaction, _provider,
                    new StockMovementRequest(companyId.Trim(), warehouseId, itemId, dateText,
                        "MFG_RETURN", returnDocNo, QtyIn: baseQty, QtyOut: 0m,
                        ReceiptUnitCost: fallbackBaseUnitCost, LinkedRate: originalRate,
                        Note: $"Manufacturing order {documentNo} item return {seq}",
                        BatchAllocations: batches, Serials: serials, Actor: userId));
                var value = decimal.Round(received.CostAmount, 2);
                stockValue += value;
                glLines.Add(new GlLineRequest(
                    ItemInventoryAccount(connection, transaction, companyId, line.ItemCode), value, 0m));
                line.ConsumedQty -= instruction.Qty;
            }

            var total = decimal.Round(stockValue + serviceValue, 2);
            string? journalDocNo = null;
            if (total > 0)
            {
                var lines = new List<GlLineRequest>();
                lines.AddRange(glLines.Where(l => l.Debit > 0));
                if (serviceValue > 0)
                    lines.Add(new GlLineRequest(overheadAccount, decimal.Round(serviceValue, 2), 0m));
                lines.Add(new GlLineRequest(wipAccount, 0m, total, NullIfBlank(order.CostCenter)));
                var posted = GlPosting.PostInTransaction(connection, transaction, _provider,
                    new GlDocumentRequest(companyGuid, order.DocDate,
                        $"MFG return {returnDocNo}", "MFG-RETURN", order.Id.ToString("D") + "#" + seq, returnDocNo,
                        string.Empty, 1m, WithProject(connection, transaction, companyGuid, order, lines)),
                    userId);
                journalDocNo = posted.DocumentNumber;
            }

            foreach (var instruction in aggregated)
            {
                var line = order.Lines.First(l => l.Id == instruction.LineId);
                await UpdateLineActualAsync(connection, transaction, line, cancellationToken).ConfigureAwait(false);
            }
            order.AccumulatedCost = decimal.Round(order.AccumulatedCost - total, 2);
            order.WipBalance = decimal.Round(order.WipBalance - total, 2);
            await UpdateOrderStageAsync(connection, transaction, companyId, order, order.Status, userId, cancellationToken).ConfigureAwait(false);
            await InsertEventAsync(connection, transaction, companyId, order, "Return", order.DocDate, returnedQtyTotal, total, journalDocNo, returnDocNo, userId, cancellationToken, seq).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MfgStageResult(order.Id, order.Status, total, journalDocNo, order.WipBalance, order.ProducedQty);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<MfgStageResult> FinishAsync(string companyId, Guid orderId, decimal finishedQty, IReadOnlyList<MfgReceiptLine> receipts, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        receipts ??= Array.Empty<MfgReceiptLine>();
        if (finishedQty <= 0) throw new InvalidOperationException("The finished quantity must be greater than zero.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, orderId.ToString("D"));
            var order = await LoadOrderAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status != MfgOrderStatuses.InProcess)
                throw StageError(order, "finish production");
            // Job-card scrap: units scrapped on completed cards can
            // never be finished as good output. How their cost is
            // treated is the company's own policy (migration 161,
            // Options > Company): absorb into good units (default),
            // expense/variance, valued scrap-warehouse receipt, or a
            // normal allowance % absorbed with only the excess
            // expensed / warehoused. Each country/company chooses.
            var jobScrapQty = 0m;
            if (PartyLedger.TableExists(connection, transaction, _provider, "mfg_job_cards"))
            {
                await using var scrapCmd = CreateCommand(connection, transaction,
                    $"SELECT COALESCE(SUM(scrap_qty), 0) FROM mfg_job_cards WHERE company_id = @company AND order_id = @order AND status = 'Completed' AND {NotDeleted}");
                Add(scrapCmd, "@company", companyId.Trim());
                Add(scrapCmd, "@order", FormatGuid(order.Id));
                jobScrapQty = Convert.ToDecimal(
                    await scrapCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
            }
            var scrapPolicy = LoadScrapPolicy(connection, transaction, companyId, order.Id);
            var chargeableScrapQty = ChargeableScrapQty(scrapPolicy, order.Qty, jobScrapQty);
            var remainingPlanned = order.Qty - order.ProducedQty - jobScrapQty;
            if (finishedQty > remainingPlanned)
                throw new AppError(ErrorCodes.MfgFinishExceedsPlanned,
                    $"Receiving {finishedQty} of '{order.ItemCode.Trim()}' exceeds the remaining planned quantity {remainingPlanned}.",
                    order.ItemCode.Trim(), finishedQty.ToString(CultureInfo.InvariantCulture));

            // Aggregate duplicate instructions for one line first, so
            // split rows cannot slip past the planned-quantity guard
            // or double-count a by-product cost share.
            receipts = receipts
                .GroupBy(r => r.LineId)
                .Select(g => new MfgReceiptLine(g.Key, g.Sum(r => r.Qty)))
                .ToList();
            var receiptLines = new List<(MfgOrderLine Line, decimal Qty)>();
            foreach (var receipt in receipts)
            {
                if (receipt.Qty <= 0)
                    throw new InvalidOperationException("Receipt quantities must be greater than zero.");
                var line = order.Lines.FirstOrDefault(l => l.Id == receipt.LineId)
                    ?? throw new InvalidOperationException("A receipt line does not belong to this order.");
                if (line.LineKind is not (MfgLineKinds.ByProduct or MfgLineKinds.Scrap))
                    throw new InvalidOperationException($"Only by-product / scrap lines can be received at finish ('{line.ItemCode}' is {line.LineKind}).");
                if (line.ProducedQty + receipt.Qty > line.Qty)
                    throw new AppError(ErrorCodes.MfgFinishExceedsPlanned,
                        $"Receiving {receipt.Qty} of '{line.ItemCode.Trim()}' exceeds the line's planned quantity {line.Qty}.",
                        line.ItemCode.Trim(), receipt.Qty.ToString(CultureInfo.InvariantCulture));
                receiptLines.Add((line, receipt.Qty));
            }

            var seq = await NextEventSeqAsync(connection, transaction, order.Id, cancellationToken).ConfigureAwait(false);
            var documentNo = $"MO-{order.DocNo}";
            var finishDocNo = $"{documentNo}-F{seq}";
            var dateText = order.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var companyGuid = ResolveCompanyGuid(connection, transaction, companyId);
            var wipAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.WorkInProgress, GlAccounts.Inventory);
            var overheadAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.AppliedManufacturingOverhead, GlAccounts.Cogs);
            var fgAccount = FinishedGoodsAccount(connection, transaction, companyGuid, companyId, order.ItemCode);

            // Overhead absorption: header overhead + COST lines are
            // absorbed pro-rata to production; the completing receipt
            // takes the exact remainder so absorption is exact in total.
            var absorbable = decimal.Round(order.OverheadAmount + order.Lines
                .Where(l => l.LineKind == MfgLineKinds.Cost).Sum(l => l.Amount), 2);
            var issuedTotal = await SumEventAmountsAsync(connection, transaction, order.Id, "Issue", cancellationToken).ConfigureAwait(false);
            // Operation time costs (migration 147) already sit in the
            // accumulated cost through their own WIP entries; they are
            // NOT absorbed overhead, so they must not shrink the
            // overhead share still to absorb.
            var operationTotal = await SumEventAmountsAsync(connection, transaction, order.Id, "Operation", cancellationToken).ConfigureAwait(false);
            // Item returns (stage 6) already reduced accumulated
            // cost; net them against issues so the overhead still to
            // absorb is not overstated by the returned value.
            var returnedTotal = await SumEventAmountsAsync(connection, transaction, order.Id, "Return", cancellationToken).ConfigureAwait(false);
            var absorbedBefore = decimal.Round(order.AccumulatedCost - issuedTotal + returnedTotal - operationTotal, 2);
            var completesOrder = order.ProducedQty + finishedQty + jobScrapQty >= order.Qty;
            var overheadShare = absorbable <= 0 ? 0m
                : completesOrder ? decimal.Round(absorbable - absorbedBefore, 2)
                : decimal.Round(absorbable * finishedQty / order.Qty, 2);
            if (overheadShare < 0) overheadShare = 0m;

            string? journalDocNo = null;
            if (overheadShare > 0)
            {
                var posted = GlPosting.PostInTransaction(connection, transaction, _provider,
                    new GlDocumentRequest(companyGuid, order.DocDate,
                        $"MFG overhead {finishDocNo}", "MFG-OVHD", order.Id.ToString("D") + "#" + seq, finishDocNo,
                        string.Empty, 1m, WithProject(connection, transaction, companyGuid, order, new GlLineRequest[]
                        {
                            new(wipAccount, overheadShare, 0m, NullIfBlank(order.CostCenter)),
                            new(overheadAccount, 0m, overheadShare)
                        })),
                    userId);
                journalDocNo = posted.DocumentNumber;
            }

            // The receipt pool: WIP on hand plus this receipt's absorbed
            // overhead. The completing receipt takes the whole pool.
            var pool = decimal.Round(order.WipBalance + overheadShare, 2);
            // Split the receipt pool between good output and the
            // chargeable scrap this finish accounts for. Absorb (or
            // scrap inside the normal allowance) keeps the old exact
            // behaviour: chargeable = 0 and good units take the pool.
            var receiptPool = completesOrder ? pool
                : decimal.Round(pool * (finishedQty + chargeableScrapQty)
                    / (remainingPlanned + chargeableScrapQty), 2);
            var scrapValue = chargeableScrapQty <= 0 ? 0m
                : decimal.Round(receiptPool * chargeableScrapQty
                    / (finishedQty + chargeableScrapQty), 2);
            var fgPool = decimal.Round(receiptPool - scrapValue, 2);

            // By-products take their cost share out of the pool
            // (ERPNext model); the finished good keeps the remainder, so
            // FG unit cost = (items + overhead - by-product share)
            // / qty for the receipt.
            // P1: the share belongs to the ORDER, not to each partial
            // finish. A receipt of part of the planned by-product
            // quantity earns only that fraction of the finish's share
            // (scaled against the by-product quantity this finish's
            // FG fraction implies), and the cumulative credited amount
            // per line (migration 182) caps the total at the line's
            // share of the order's whole expected pool — receiving a
            // token quantity in every partial finish can no longer
            // repeat the full share each time.
            var byProducts = receiptLines.Where(r => r.Line.LineKind == MfgLineKinds.ByProduct).ToList();
            var totalSharePct = order.Lines
                .Where(l => l.LineKind == MfgLineKinds.ByProduct).Sum(l => l.CostSharePct);
            if (totalSharePct > 100m)
                throw new InvalidOperationException("By-product cost shares cannot exceed 100% on one order.");
            var priorFinishPool = await SumEventAmountsAsync(connection, transaction, order.Id, "Finish", cancellationToken).ConfigureAwait(false);
            var expectedTotalPool = decimal.Round(
                priorFinishPool + fgPool + Math.Max(0m, pool - fgPool - scrapValue)
                + Math.Max(0m, absorbable - absorbedBefore - overheadShare), 2);
            var bpValues = new List<decimal>();
            var bpValueByLine = new Dictionary<Guid, decimal>();
            var bpTotal = 0m;
            foreach (var (line, qty) in byProducts)
            {
                var expectedForFinish = order.Qty > 0m
                    ? line.Qty * finishedQty / order.Qty
                    : line.Qty;
                var fraction = expectedForFinish > 0m ? qty / expectedForFinish : 1m;
                var scaled = decimal.Round(fgPool * line.CostSharePct / 100m * fraction, 2);
                var entitlement = decimal.Round(expectedTotalPool * line.CostSharePct / 100m, 2);
                var remainingEntitlement = Math.Max(0m, entitlement - line.CreditedAmount);
                var value = Math.Min(scaled, remainingEntitlement);
                if (completesOrder && line.ProducedQty + qty >= line.Qty)
                    value = Math.Min(remainingEntitlement,
                        Math.Max(value, decimal.Round(
                            (priorFinishPool + fgPool) * line.CostSharePct / 100m, 2) - line.CreditedAmount));
                value = Math.Max(0m, Math.Min(value, fgPool - bpTotal));
                bpValues.Add(value);
                bpValueByLine[line.Id] = value;
                bpTotal += value;
                line.CreditedAmount = decimal.Round(line.CreditedAmount + value, 2);
            }
            var fgValue = decimal.Round(fgPool - bpTotal, 2);

            var targetWarehouseId = await ResolveWarehouseIdAsync(connection, transaction, companyId,
                order.EffectiveTargetWarehouse, cancellationToken).ConfigureAwait(false);

            // ---- Stock: finished good receipt at the exact pool value.
            var finishedId = await ResolveItemIdAsync(connection, transaction, companyId, order.ItemCode, cancellationToken).ConfigureAwait(false);
            if (await IsStockableAsync(connection, transaction, companyId, finishedId, cancellationToken).ConfigureAwait(false))
            {
                var finishedEquivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, finishedId, order.UnitCode, cancellationToken).ConfigureAwait(false);
                var finishedBaseQty = finishedQty * finishedEquivalent;
                var finishedTracking = BatchSerialCapture.LoadTracking(
                    connection, transaction, _provider, companyId.Trim(), finishedId);
                IReadOnlyList<BatchAllocationRequest>? finishedBatches = null;
                IReadOnlyList<SerialSelection>? finishedSerials = null;
                if (finishedTracking.HasBatch)
                    finishedBatches = new[] { new BatchAllocationRequest(documentNo, finishedBaseQty) };
                if (finishedTracking.HasSerial)
                {
                    if (finishedBaseQty != decimal.Truncate(finishedBaseQty))
                        throw new InvalidOperationException(
                            $"Finished item '{order.ItemCode.Trim()}' is serial-tracked: the produced quantity must be a whole number of units.");
                    var producedBaseBefore = order.ProducedQty * finishedEquivalent;
                    finishedSerials = Enumerable.Range(1, (int)finishedBaseQty)
                        .Select(i => new SerialSelection($"{documentNo}-{(int)producedBaseBefore + i}"))
                        .ToList();
                }
                // Quality gate (056): QC-required output is produced
                // into quarantine, exactly like the one-step Post.
                var qcProfile = QualityGate.LoadProfile(connection, transaction, _provider, companyId.Trim(), finishedId);
                var produceWarehouseId = targetWarehouseId;
                long? quarantineId = null;
                if (qcProfile.QualityCheckRequired)
                {
                    var q = QualityGate.EnsureQuarantineWarehouse(connection, transaction, _provider, companyId.Trim());
                    if (q > 0) { quarantineId = q; produceWarehouseId = q; }
                }
                var produced = StockValuationEngine.Apply(connection, transaction, _provider,
                    new StockMovementRequest(companyId.Trim(), produceWarehouseId, finishedId, dateText,
                        "MFG_PRODUCE", finishDocNo, QtyIn: finishedBaseQty, QtyOut: 0m,
                        ReceiptCostAmount: fgValue,
                        Note: $"Manufacturing order {documentNo} finish {seq}",
                        BatchAllocations: finishedBatches,
                        Serials: finishedSerials, Actor: userId));
                if (quarantineId is not null)
                {
                    var batchId = produced.AllocationRecords.FirstOrDefault(a => a.BatchId is not null)?.BatchId;
                    QualityGate.EnsureInspection(connection, transaction, _provider, companyId.Trim(),
                        QualityInspectionTypes.InProcess, "MFG", order.Id.ToString("D"), finishDocNo,
                        finishedId, batchId, targetWarehouseId, quarantineId, null,
                        finishedBaseQty, dateText, userId);
                }
            }

            // ---- Stock: valued scrap receipt (Warehouse policy).
            if (scrapValue > 0 && IsWarehouseScrap(scrapPolicy.Mode))
            {
                var scrapWarehouseCode = NullIfBlank(scrapPolicy.WarehouseCode) ?? order.EffectiveScrapWarehouse;
                if (NullIfBlank(scrapPolicy.WarehouseCode) is not null)
                    RequireWarehouse(connection, transaction, companyId, scrapPolicy.WarehouseCode!);
                var scrapWarehouseId = await ResolveWarehouseIdAsync(connection, transaction, companyId,
                    scrapWarehouseCode, cancellationToken).ConfigureAwait(false);
                if (await IsStockableAsync(connection, transaction, companyId, finishedId, cancellationToken).ConfigureAwait(false))
                {
                    var scrapEquivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, finishedId, order.UnitCode, cancellationToken).ConfigureAwait(false);
                    var scrapBaseQty = chargeableScrapQty * scrapEquivalent;
                    var scrapTracking = BatchSerialCapture.LoadTracking(
                        connection, transaction, _provider, companyId.Trim(), finishedId);
                    IReadOnlyList<BatchAllocationRequest>? scrapBatches = scrapTracking.HasBatch
                        ? new[] { new BatchAllocationRequest(finishDocNo + "-SCRAP", scrapBaseQty) } : null;
                    IReadOnlyList<SerialSelection>? scrapSerials = null;
                    if (scrapTracking.HasSerial)
                    {
                        if (scrapBaseQty != decimal.Truncate(scrapBaseQty))
                            throw new InvalidOperationException(
                                $"Finished item '{order.ItemCode.Trim()}' is serial-tracked: the scrap quantity must be a whole number of units.");
                        scrapSerials = Enumerable.Range(1, (int)scrapBaseQty)
                            .Select(i => new SerialSelection($"{finishDocNo}-SCRAP-{i}")).ToList();
                    }
                    StockValuationEngine.Apply(connection, transaction, _provider,
                        new StockMovementRequest(companyId.Trim(), scrapWarehouseId, finishedId, dateText,
                            "MFG_SCRAP", finishDocNo, QtyIn: scrapBaseQty, QtyOut: 0m,
                            ReceiptCostAmount: scrapValue,
                            Note: $"Manufacturing order {documentNo} scrap policy {scrapPolicy.Mode} {seq}",
                            BatchAllocations: scrapBatches, Serials: scrapSerials, Actor: userId));
                }
            }

            // ---- Stock: by-product receipts at their share value, and
            // scrap receipts at zero value into the scrap warehouse.
            for (var i = 0; i < receiptLines.Count; i++)
            {
                var (line, qty) = receiptLines[i];
                var itemId = await ResolveItemIdAsync(connection, transaction, companyId, line.ItemCode, cancellationToken).ConfigureAwait(false);
                if (!await IsStockableAsync(connection, transaction, companyId, itemId, cancellationToken).ConfigureAwait(false))
                {
                    line.ProducedQty += qty;
                    continue;
                }
                var equivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, itemId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                var baseQty = qty * equivalent;
                var isScrap = line.LineKind == MfgLineKinds.Scrap;
                var warehouseId = isScrap
                    ? await ResolveWarehouseIdAsync(connection, transaction, companyId, order.EffectiveScrapWarehouse, cancellationToken).ConfigureAwait(false)
                    : targetWarehouseId;
                var tracking = BatchSerialCapture.LoadTracking(connection, transaction, _provider, companyId.Trim(), itemId);
                IReadOnlyList<BatchAllocationRequest>? batches = null;
                IReadOnlyList<SerialSelection>? serials = null;
                if (tracking.HasBatch)
                    batches = new[] { new BatchAllocationRequest(finishDocNo, baseQty) };
                if (tracking.HasSerial)
                {
                    if (baseQty != decimal.Truncate(baseQty))
                        throw new InvalidOperationException(
                            $"Item '{line.ItemCode.Trim()}' is serial-tracked: the received quantity must be a whole number of units.");
                    serials = Enumerable.Range(1, (int)baseQty)
                        .Select(n => new SerialSelection($"{finishDocNo}-{line.ItemCode.Trim()}-{n}"))
                        .ToList();
                }
                var value = isScrap ? 0m : bpValueByLine.GetValueOrDefault(line.Id);
                StockValuationEngine.Apply(connection, transaction, _provider,
                    new StockMovementRequest(companyId.Trim(), warehouseId, itemId, dateText,
                        isScrap ? "MFG_SCRAP" : "MFG_PRODUCE", finishDocNo, QtyIn: baseQty, QtyOut: 0m,
                        ReceiptCostAmount: value,
                        Note: $"Manufacturing order {documentNo} {(isScrap ? "scrap" : "by-product")} {seq}",
                        BatchAllocations: batches, Serials: serials, Actor: userId));
                line.ProducedQty += qty;
            }

            // ---- GL: Dr FG (+ by-products + scrap expense/inventory) / Cr WIP.
            if (fgPool + scrapValue > 0)
            {
                var glLines = new List<GlLineRequest>();
                if (fgValue > 0) glLines.Add(new GlLineRequest(fgAccount, fgValue, 0m));
                for (var i = 0; i < byProducts.Count; i++)
                {
                    if (bpValues[i] <= 0) continue;
                    glLines.Add(new GlLineRequest(
                        ItemInventoryAccount(connection, transaction, companyId, byProducts[i].Line.ItemCode),
                        bpValues[i], 0m));
                }
                if (scrapValue > 0)
                {
                    string scrapAccount;
                    if (IsWarehouseScrap(scrapPolicy.Mode))
                        scrapAccount = ItemInventoryAccount(connection, transaction, companyId, order.ItemCode);
                    else if (NullIfBlank(scrapPolicy.ExpenseAccountCode) is { } configured)
                    {
                        if (GlPosting.TryResolveAccount(connection, transaction, _provider, companyGuid, configured) is null)
                            throw new InvalidOperationException(
                                $"Scrap expense account '{configured}' is not a postable account in this company; fix it in Options.");
                        scrapAccount = configured;
                    }
                    else
                        scrapAccount = PickAccount(connection, transaction, companyGuid,
                            GlAccounts.ManufacturingVariance, GlAccounts.Cogs);
                    glLines.Add(new GlLineRequest(scrapAccount, scrapValue, 0m, NullIfBlank(order.CostCenter)));
                }
                glLines.Add(new GlLineRequest(wipAccount, 0m, fgPool + scrapValue, NullIfBlank(order.CostCenter)));
                var posted = GlPosting.PostInTransaction(connection, transaction, _provider,
                    new GlDocumentRequest(companyGuid, order.DocDate,
                        $"MFG finish {finishDocNo}", "MFG-FINISH", order.Id.ToString("D") + "#" + seq, finishDocNo,
                        string.Empty, 1m, WithProject(connection, transaction, companyGuid, order, glLines)),
                    userId);
                journalDocNo = posted.DocumentNumber;
            }

            foreach (var (line, _) in receiptLines)
                await UpdateLineActualAsync(connection, transaction, line, cancellationToken).ConfigureAwait(false);
            order.ProducedQty += finishedQty;
            order.AccumulatedCost = decimal.Round(order.AccumulatedCost + overheadShare, 2);
            order.WipBalance = decimal.Round(pool - fgPool - scrapValue, 2);
            order.TotalCost = decimal.Round(order.TotalCost + fgValue, 2);
            order.UnitCost = order.ProducedQty > 0
                ? decimal.Round(order.TotalCost / order.ProducedQty, 4, MidpointRounding.AwayFromZero)
                : 0m;
            order.Status = order.ProducedQty + jobScrapQty >= order.Qty ? MfgOrderStatuses.Completed : MfgOrderStatuses.InProcess;
            await UpdateOrderStageAsync(connection, transaction, companyId, order, order.Status, userId, cancellationToken).ConfigureAwait(false);
            if (chargeableScrapQty > 0)
                await MarkScrapAccountedAsync(connection, transaction, companyId, order.Id,
                    chargeableScrapQty, scrapValue, cancellationToken).ConfigureAwait(false);
            await InsertEventAsync(connection, transaction, companyId, order, "Finish", order.DocDate, finishedQty, fgPool, journalDocNo, finishDocNo, userId, cancellationToken, seq).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MfgStageResult(order.Id, order.Status, fgPool, journalDocNo, order.WipBalance, order.ProducedQty);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<MfgStageResult> CloseAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DocArchive.GuardMutation(connection, transaction, _provider, companyId, DocArchive.MfgOrdersTable, orderId.ToString("D"));
            var order = await LoadOrderAsync(connection, transaction, companyId, orderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manufacturing order was not found for this company.");
            EnsurePeriodOpen(connection, transaction, companyId, order.DocDate);
            if (order.Status is not (MfgOrderStatuses.InProcess or MfgOrderStatuses.Completed))
                throw StageError(order, "close");
            var seq = await NextEventSeqAsync(connection, transaction, order.Id, cancellationToken).ConfigureAwait(false);
            var documentNo = $"MO-{order.DocNo}";
            var closeDocNo = $"{documentNo}-C{seq}";
            var companyGuid = ResolveCompanyGuid(connection, transaction, companyId);
            var wipAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.WorkInProgress, GlAccounts.Inventory);
            var varianceAccount = PickAccount(connection, transaction, companyGuid, GlAccounts.ManufacturingVariance, GlAccounts.Cogs);

            var variance = decimal.Round(order.WipBalance, 2);
            var standardVariance = order.StandardUnitCost > 0
                ? decimal.Round(order.TotalCost - order.ProducedQty * order.StandardUnitCost, 2)
                : 0m;
            string? journalDocNo = null;
            if (variance != 0m)
            {
                var amount = Math.Abs(variance);
                var lines = variance > 0
                    ? new GlLineRequest[]
                    {
                        new(varianceAccount, amount, 0m, NullIfBlank(order.CostCenter)),
                        new(wipAccount, 0m, amount)
                    }
                    : new GlLineRequest[]
                    {
                        new(wipAccount, amount, 0m, NullIfBlank(order.CostCenter)),
                        new(varianceAccount, 0m, amount)
                    };
                var posted = GlPosting.PostInTransaction(connection, transaction, _provider,
                    new GlDocumentRequest(companyGuid, order.DocDate,
                        $"MFG close {closeDocNo}", "MFG-CLOSE", order.Id.ToString("D") + "#" + seq, closeDocNo,
                        string.Empty, 1m, WithProject(connection, transaction, companyGuid, order, lines)),
                    userId);
                journalDocNo = posted.DocumentNumber;
            }

            order.VarianceAmount = variance;
            order.StandardVariance = standardVariance;
            order.WipBalance = 0m;
            order.Status = MfgOrderStatuses.Closed;
            await UpdateOrderStageAsync(connection, transaction, companyId, order, order.Status, userId, cancellationToken).ConfigureAwait(false);
            await InsertEventAsync(connection, transaction, companyId, order, "Close", order.DocDate, order.ProducedQty, variance, journalDocNo, closeDocNo, userId, cancellationToken, seq).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MfgStageResult(order.Id, order.Status, variance, journalDocNo, 0m, order.ProducedQty);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<MfgProductionEvent>> GetEventsAsync(string companyId, Guid orderId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            "SELECT id, order_id, event_type, event_date, seq, qty, amount, journal_doc_no, notes, created_by FROM mfg_production_events WHERE company_id = @company AND order_id = @order ORDER BY seq");
        Add(command, "@company", companyId.Trim());
        Add(command, "@order", FormatGuid(orderId));
        var result = new List<MfgProductionEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new MfgProductionEvent(
                ReadGuid(reader, 0), ReadGuid(reader, 1),
                ReadString(reader, 2) ?? string.Empty, ReadString(reader, 3) ?? string.Empty,
                Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
                ReadDecimal(reader, 5), ReadDecimal(reader, 6),
                ReadString(reader, 7), ReadString(reader, 8), ReadString(reader, 9)));
        }
        return result;
    }

    // ------------------------------------------------------------------
    // Staged helpers
    // ------------------------------------------------------------------
    private static AppError StageError(MfgOrder order, string action)
        => new(ErrorCodes.MfgOrderStageInvalid,
            $"Manufacturing order {order.DocNo} cannot {action} in status '{order.Status}'.",
            order.DocNo.ToString(CultureInfo.InvariantCulture), order.Status);

    private sealed record ScrapPolicy(string Mode, decimal NormalAllowancePct,
        string? ExpenseAccountCode, string? WarehouseCode, decimal AccountedQty);

    private static bool IsWarehouseScrap(string mode) =>
        mode is "Warehouse" or "AllowanceWarehouse";

    private static decimal ChargeableScrapQty(ScrapPolicy policy, decimal plannedQty, decimal jobScrapQty)
    {
        var chargeableTotal = policy.Mode switch
        {
            "Expense" or "Warehouse" => jobScrapQty,
            "AllowanceExpense" or "AllowanceWarehouse" => Math.Max(0m,
                jobScrapQty - decimal.Round(plannedQty * Math.Clamp(policy.NormalAllowancePct, 0m, 100m) / 100m, 4)),
            _ => 0m // Absorb (default): cost stays with the good units.
        };
        return Math.Max(0m, chargeableTotal - policy.AccountedQty);
    }

    private ScrapPolicy LoadScrapPolicy(DbConnection connection, DbTransaction transaction, string companyId, Guid orderId)
    {
        var fallback = new ScrapPolicy("Absorb", 0m, null, null, 0m);
        if (!PartyLedger.ColumnExists(connection, transaction, _provider, "company_options", "scrap_policy_mode")
            || !PartyLedger.ColumnExists(connection, transaction, _provider, "mfg_orders", "scrap_accounted_qty"))
            return fallback;
        string mode = "Absorb"; decimal pct = 0m; string? account = null; string? warehouse = null;
        using (var command = CreateCommand(connection, transaction,
            "SELECT scrap_policy_mode, scrap_normal_allowance_pct, scrap_expense_account_code, scrap_warehouse_code FROM company_options WHERE company_id = @company"))
        {
            Add(command, "@company", companyId.Trim());
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                mode = ReadString(reader, 0) ?? "Absorb";
                pct = ReadDecimal(reader, 1);
                account = ReadString(reader, 2);
                warehouse = ReadString(reader, 3);
            }
        }
        decimal accounted = 0m;
        using (var command = CreateCommand(connection, transaction,
            "SELECT COALESCE(scrap_accounted_qty, 0) FROM mfg_orders WHERE company_id = @company AND id = @id"))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(orderId));
            var value = command.ExecuteScalar();
            if (value is not null and not DBNull)
                accounted = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }
        return new ScrapPolicy(mode.Trim(), pct, account, warehouse, accounted);
    }

    private async Task MarkScrapAccountedAsync(DbConnection connection, DbTransaction transaction,
        string companyId, Guid orderId, decimal qty, decimal value, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "UPDATE mfg_orders SET scrap_accounted_qty = COALESCE(scrap_accounted_qty, 0) + @qty, scrap_accounted_value = COALESCE(scrap_accounted_value, 0) + @value WHERE company_id = @company AND id = @id");
        Add(command, "@qty", qty);
        Add(command, "@value", value);
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(orderId));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private void RequireWarehouse(DbConnection connection, DbTransaction transaction, string companyId, string code)
    {
        using var command = CreateCommand(connection, transaction,
            $"SELECT COUNT(*) FROM warehouses WHERE company_id = @company AND (CAST(warehouse_code AS TEXT) = @code OR CAST(warehouse_id AS TEXT) = @code) AND is_deleted = 0");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", code.Trim());
        if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            throw new InvalidOperationException(
                $"Scrap warehouse '{code.Trim()}' was not found for this company; fix it in Options.");
    }

    /// <summary>Step-3 optional-leg account pick: the manufacturing code
    /// when the company's chart carries it postable, else the fallback.</summary>
    private string PickAccount(DbConnection connection, DbTransaction transaction, Guid companyGuid, string preferred, string fallback)
        => GlPosting.TryResolveAccount(connection, transaction, _provider, companyGuid, preferred) is not null
            ? preferred
            : fallback;

    /// <summary>The finished-goods account for an order: the finished
    /// item's own acc_inventory when postable, else Finished Goods
    /// 1212, else the canonical Inventory 1203.</summary>
    private string FinishedGoodsAccount(DbConnection connection, DbTransaction transaction, Guid companyGuid, string companyId, string itemCode)
    {
        var configured = ItemInventoryAccount(connection, transaction, companyId, itemCode);
        if (!string.Equals(configured, GlAccounts.Inventory, StringComparison.OrdinalIgnoreCase)
            && GlPosting.TryResolveAccount(connection, transaction, _provider, companyGuid, configured) is not null)
            return configured;
        return PickAccount(connection, transaction, companyGuid, GlAccounts.FinishedGoods, GlAccounts.Inventory);
    }

    private async Task<int> NextEventSeqAsync(DbConnection connection, DbTransaction transaction, Guid orderId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT COALESCE(MAX(seq), 0) + 1 FROM mfg_production_events WHERE order_id = @order");
        Add(command, "@order", FormatGuid(orderId));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private async Task<decimal> SumEventAmountsAsync(DbConnection connection, DbTransaction transaction, Guid orderId, string eventType, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT COALESCE(SUM(amount), 0) FROM mfg_production_events WHERE order_id = @order AND event_type = @type");
        Add(command, "@order", FormatGuid(orderId));
        Add(command, "@type", eventType);
        return Convert.ToDecimal(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private async Task InsertEventAsync(DbConnection connection, DbTransaction transaction, string companyId, MfgOrder order,
        string eventType, DateOnly eventDate, decimal qty, decimal amount, string? journalDocNo, string? notes,
        string userId, CancellationToken cancellationToken, int? seqOverride = null)
    {
        var seq = seqOverride ?? await NextEventSeqAsync(connection, transaction, order.Id, cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, transaction,
            "INSERT INTO mfg_production_events (id, company_id, order_id, event_type, event_date, seq, qty, amount, journal_doc_no, notes, created_by) VALUES (@id, @company, @order, @type, @date, @seq, @qty, @amount, @journal, @notes, @user)");
        Add(command, "@id", FormatGuid(Guid.NewGuid()));
        Add(command, "@company", companyId.Trim());
        Add(command, "@order", FormatGuid(order.Id));
        Add(command, "@type", eventType);
        Add(command, "@date", eventDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@seq", seq);
        Add(command, "@qty", qty);
        Add(command, "@amount", amount);
        Add(command, "@journal", (object?)journalDocNo ?? DBNull.Value);
        Add(command, "@notes", (object?)notes ?? DBNull.Value);
        Add(command, "@user", userId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Persists the stage-owned header fields (status, produced,
    /// accumulated, WIP, totals, variance) with a status CAS guard.</summary>
    private async Task UpdateOrderStageAsync(DbConnection connection, DbTransaction transaction, string companyId, MfgOrder order, string newStatus, string userId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            $"UPDATE mfg_orders SET status = @status, produced_qty = @produced, accumulated_cost = @accumulated, wip_balance = @wip, total_cost = @total, unit_cost = @unitCost, variance_amount = @variance, standard_variance = @stdVariance, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
        Add(command, "@status", newStatus);
        Add(command, "@produced", order.ProducedQty);
        Add(command, "@accumulated", order.AccumulatedCost);
        Add(command, "@wip", order.WipBalance);
        Add(command, "@total", order.TotalCost);
        Add(command, "@unitCost", order.UnitCost);
        Add(command, "@variance", order.VarianceAmount);
        Add(command, "@stdVariance", order.StandardVariance);
        Add(command, "@user", userId);
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(order.Id));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Manufacturing order changed while applying the stage action.");
        order.Status = newStatus;
    }

    private async Task UpdateLineActualAsync(DbConnection connection, DbTransaction transaction, MfgOrderLine line, CancellationToken cancellationToken)
    {
        var hasCredited = PartyLedger.ColumnExists(connection, transaction, _provider, "mfg_order_lines", "credited_amount");
        await using var command = CreateCommand(connection, transaction,
            "UPDATE mfg_order_lines SET consumed_qty = @consumed, produced_qty = @produced"
            + (hasCredited ? ", credited_amount = @credited" : string.Empty)
            + " WHERE id = @id");
        Add(command, "@consumed", line.ConsumedQty);
        Add(command, "@produced", line.ProducedQty);
        if (hasCredited) Add(command, "@credited", line.CreditedAmount);
        Add(command, "@id", FormatGuid(line.Id));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reverses every MFG_SCRAP receipt this order's finishes
    /// posted (valued Warehouse-policy scrap of the finished item AND
    /// zero-value SCRAP-line receipts), movement by movement: exact
    /// quantity and exact receipt value (IssueCostAmount, so the stock
    /// value removed is the value the receipt added, not today's
    /// average), original warehouse, and the original batch/serial
    /// allocations. An on-hand guard per warehouse+item (the FG
    /// rule) refuses the cancel when scrap is no longer fully on hand
    /// instead of driving stock negative while the GL reversal below
    /// removes its inventory leg. Prior MFG_SCRAP_REV movements are
    /// netted out defensively so a reversal can never run twice.
    /// Runs inside the cancel transaction, before the GL reversal.</summary>
    private async Task ReverseScrapReceiptsAsync(DbConnection connection, DbTransaction transaction,
        string companyId, string cancelDocNo, string cancelDate,
        string userId, CancellationToken cancellationToken)
    {
        var notDeleted = _provider == "PostgreSQL" ? "is_deleted = FALSE" : "is_deleted = 0";
        var receipts = new List<(long Id, long WarehouseId, long ItemId, string DocumentNo, decimal Qty, decimal Value)>();
        await using (var command = CreateCommand(connection, transaction, $"""
            SELECT stock_movement_id, warehouse_id, item_id, document_no, qty_in,
                   COALESCE(cost_amount, qty_in * unit_cost, 0)
            FROM item_stock_movements
            WHERE company_id = @c AND movement_type = 'MFG_SCRAP'
              AND document_no LIKE @prefix AND qty_in > 0 AND {notDeleted}
            ORDER BY stock_movement_id
            """))
        {
            Add(command, "@c", companyId.Trim());
            Add(command, "@prefix", cancelDocNo + "-F%");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                receipts.Add((
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? cancelDocNo,
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture)));
        }
        if (receipts.Count == 0) return;

        // Net out any reversal already recorded for these receipts
        // (aggregate per document/warehouse/item, oldest first).
        var reversed = new Dictionary<(string, long, long), (decimal Qty, decimal Value)>();
        await using (var command = CreateCommand(connection, transaction, $"""
            SELECT document_no, warehouse_id, item_id,
                   COALESCE(SUM(qty_out), 0), COALESCE(SUM(ABS(COALESCE(cost_amount, 0))), 0)
            FROM item_stock_movements
            WHERE company_id = @c AND movement_type = 'MFG_SCRAP_REV'
              AND document_no LIKE @prefix AND qty_out > 0 AND {notDeleted}
            GROUP BY document_no, warehouse_id, item_id
            """))
        {
            Add(command, "@c", companyId.Trim());
            Add(command, "@prefix", cancelDocNo + "-F%");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                reversed[(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                          Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                          Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture))] =
                    (Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                     Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture));
        }
        for (var i = 0; i < receipts.Count; i++)
        {
            var key = (receipts[i].DocumentNo, receipts[i].WarehouseId, receipts[i].ItemId);
            if (!reversed.TryGetValue(key, out var done) || done.Qty <= 0) continue;
            var qtyTaken = Math.Min(receipts[i].Qty, done.Qty);
            var valueTaken = qtyTaken >= receipts[i].Qty
                ? Math.Min(receipts[i].Value, done.Value)
                : Math.Min(done.Value, decimal.Round(receipts[i].Value * qtyTaken / receipts[i].Qty, 2));
            receipts[i] = receipts[i] with
            {
                Qty = receipts[i].Qty - qtyTaken,
                Value = receipts[i].Value - valueTaken
            };
            reversed[key] = (done.Qty - qtyTaken, done.Value - valueTaken);
        }
        receipts.RemoveAll(r => r.Qty <= 0);
        if (receipts.Count == 0) return;

        // On-hand guard, aggregated per warehouse+item, before
        // any scrap movement is written.
        foreach (var group in receipts.GroupBy(r => (r.WarehouseId, r.ItemId)))
        {
            var required = group.Sum(r => r.Qty);
            var onHand = await GetOnHandAsync(connection, transaction, companyId,
                group.Key.WarehouseId, group.Key.ItemId, cancellationToken).ConfigureAwait(false);
            if (onHand < required)
                throw new InvalidOperationException(
                    $"Cannot cancel: scrap received by order {cancelDocNo} is no longer fully on hand (item {group.Key.ItemId}, warehouse {group.Key.WarehouseId}: required {required} base units, on hand {onHand}).");
        }

        foreach (var receipt in receipts)
        {
            var (batches, serials) = await ScrapAllocationsAsync(connection, transaction,
                receipt.Id, cancellationToken).ConfigureAwait(false);
            StockValuationEngine.Apply(connection, transaction, _provider,
                new StockMovementRequest(companyId.Trim(), receipt.WarehouseId, receipt.ItemId,
                    cancelDate, "MFG_SCRAP_REV", receipt.DocumentNo,
                    QtyIn: 0m, QtyOut: receipt.Qty,
                    Note: $"Manufacturing order {cancelDocNo} cancellation (scrap reversal)",
                    BatchAllocations: batches, Serials: serials,
                    AutoAllocateSerials: serials is null,
                    Actor: userId,
                    IssueCostAmount: Math.Max(0m, decimal.Round(receipt.Value, 2))));
        }
    }

    /// <summary>The batch/serial allocations one original scrap
    /// receipt carried, as issue requests against those exact
    /// batches/serials. Nulls when the receipt was untracked (the
    /// engine then applies its normal issue rules).</summary>
    private async Task<(IReadOnlyList<BatchAllocationRequest>? Batches, IReadOnlyList<SerialSelection>? Serials)>
        ScrapAllocationsAsync(DbConnection connection, DbTransaction transaction,
            long movementId, CancellationToken cancellationToken)
    {
        var batches = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var serials = new List<string>();
        await using var command = CreateCommand(connection, transaction, """
            SELECT b.batch_no, a.qty, s.serial_no
            FROM stock_movement_allocations a
            LEFT JOIN stock_batches b ON b.batch_id = a.batch_id
            LEFT JOIN stock_serials s ON s.serial_id = a.serial_id
            WHERE a.stock_movement_id = @movement
            ORDER BY a.allocation_id
            """);
        Add(command, "@movement", movementId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var qty = Math.Abs(Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture));
            if (!reader.IsDBNull(0))
            {
                var batchNo = reader.GetString(0);
                batches[batchNo] = batches.GetValueOrDefault(batchNo) + qty;
            }
            if (!reader.IsDBNull(2))
            {
                var serialNo = reader.GetString(2);
                if (!serials.Contains(serialNo)) serials.Add(serialNo);
            }
        }
        return (batches.Count > 0
                    ? batches.Select(kv => new BatchAllocationRequest(kv.Key, kv.Value)).ToList()
                    : null,
                serials.Count > 0
                    ? serials.Select(s => new SerialSelection(s)).ToList()
                    : null);
    }

    /// <summary>Reverses every staged GL entry of an order (issue /
    /// finish / overhead / close) through the shared Reverse path.
    /// Called by Cancel for staged orders, inside the cancel
    /// transaction, after the stock reversals.</summary>
    private void ReverseStagedGl(DbConnection connection, DbTransaction transaction, Guid companyGuid, MfgOrder order, string userId)
    {
        var ids = new List<Guid>();
        using (var find = CreateCommand(connection, transaction,
            "SELECT journal_entry_id FROM journal_entries WHERE company_id = @company AND source_doc_type IN ('MFG-ISSUE','MFG-FINISH','MFG-OVHD','MFG-CLOSE','MFG-OPER','MFG-RETURN') AND source_doc_id LIKE @prefix AND reversal_of_entry_id IS NULL AND status = 1"))
        {
            Add(find, "@company", _provider == "PostgreSQL" ? (object)companyGuid : companyGuid.ToString("D"));
            Add(find, "@prefix", order.Id.ToString("D") + "#%");
            using var reader = find.ExecuteReader();
            while (reader.Read())
                ids.Add(Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!));
        }
        foreach (var id in ids)
            GlPosting.ReverseInTransaction(connection, transaction, _provider, id, userId,
                $"Manufacturing order {order.DocNo} cancelled");
    }

    /// <summary>The original consumption rate of one item across all
    /// of the order's issue documents (for cancel re-entry at the
    /// original rate, the Step-6 return rule).</summary>
    private decimal? OriginalIssueRate(DbConnection connection, DbTransaction transaction, string companyId, string docPrefix, long itemId, long warehouseId)
    {
        using var command = CreateCommand(connection, transaction, $"""
            SELECT COALESCE(SUM(ABS(COALESCE(cost_amount, 0))), 0), COALESCE(SUM(qty_out), 0)
            FROM item_stock_movements
            WHERE company_id = @c AND document_no LIKE @prefix AND item_id = @m
              AND warehouse_id = @w AND qty_out > 0 AND is_deleted = {(_provider == "PostgreSQL" ? "FALSE" : "0")}
            """);
        Add(command, "@c", companyId.Trim());
        Add(command, "@prefix", docPrefix + "%");
        Add(command, "@m", itemId);
        Add(command, "@w", warehouseId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var amount = Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture);
        var qty = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        return qty > 0 ? decimal.Round(amount / qty, 6, MidpointRounding.AwayFromZero) : null;
    }

    /// <summary>Net batch/serial allocations still out on an order for
    /// one item: issue allocations (MO-&lt;doc&gt;-I*) minus item
    /// returns already made (MO-&lt;doc&gt;-R*, stage 6), in original
    /// issue order. Cancel re-entry and further returns both draw from
    /// this net position, so a returned batch/serial is never
    /// re-entered twice.</summary>
    private List<(string? BatchNo, string? SerialNo, decimal Qty)> NetIssueAllocations(
        DbConnection connection, DbTransaction transaction, string companyId, string documentNo, long itemId)
    {
        var net = new List<(string? BatchNo, string? SerialNo, decimal Qty)>();
        using var command = CreateCommand(connection, transaction, $"""
            SELECT b.batch_no, a.qty, s.serial_no,
                   CASE WHEN m.qty_out > 0 THEN 1 ELSE -1 END AS sign
            FROM stock_movement_allocations a
            JOIN item_stock_movements m ON m.stock_movement_id = a.stock_movement_id
            LEFT JOIN stock_batches b ON b.batch_id = a.batch_id
            LEFT JOIN stock_serials s ON s.serial_id = a.serial_id
            WHERE m.company_id = @c AND m.item_id = @mat
              AND ((m.document_no LIKE @issuePrefix AND m.qty_out > 0)
                OR (m.document_no LIKE @returnPrefix AND m.qty_in > 0))
              AND m.is_deleted = {(_provider == "PostgreSQL" ? "FALSE" : "0")}
            ORDER BY a.allocation_id
            """);
        Add(command, "@c", companyId.Trim());
        Add(command, "@mat", itemId);
        Add(command, "@issuePrefix", documentNo + "-I%");
        Add(command, "@returnPrefix", documentNo + "-R%");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var batchNo = reader.IsDBNull(0) ? null : reader.GetString(0);
            var qty = Math.Abs(Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture));
            var serialNo = reader.IsDBNull(2) ? null : reader.GetString(2);
            var sign = Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture);
            var index = net.FindIndex(e =>
                string.Equals(e.BatchNo, batchNo, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.SerialNo, serialNo, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                net[index] = (net[index].BatchNo, net[index].SerialNo, net[index].Qty + sign * qty);
            else if (sign > 0)
                net.Add((batchNo, serialNo, qty));
        }
        return net.Where(e => e.Qty > 0).ToList();
    }

    private static (IReadOnlyList<BatchAllocationRequest>? Batches, IReadOnlyList<SerialSelection>? Serials)
        ToAllocationRequests(IEnumerable<(string? BatchNo, string? SerialNo, decimal Qty)> entries)
    {
        var batches = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var serials = new List<string>();
        foreach (var (batchNo, serialNo, qty) in entries)
        {
            if (batchNo is not null)
                batches[batchNo] = batches.GetValueOrDefault(batchNo) + qty;
            if (serialNo is not null && !serials.Contains(serialNo))
                serials.Add(serialNo);
        }
        return (batches.Count > 0 ? batches.Select(kv => new BatchAllocationRequest(kv.Key, kv.Value)).ToList() : null,
                serials.Count > 0 ? serials.Select(s => new SerialSelection(s)).ToList() : null);
    }

    /// <summary>The batch / serial allocations a cancel re-entry must
    /// carry so raw items return to their ORIGINAL batches and
    /// serials (054 genealogy), net of any stage-6 item returns.</summary>
    private (IReadOnlyList<BatchAllocationRequest>? Batches, IReadOnlyList<SerialSelection>? Serials)
        RebuildIssueAllocations(DbConnection connection, DbTransaction transaction, string companyId, string documentNo, long itemId)
        => ToAllocationRequests(NetIssueAllocations(connection, transaction, companyId, documentNo, itemId));

    /// <summary>The allocations for returning baseQty of one item:
    /// drawn oldest-first from the net issued position. Untracked
    /// items have no allocations and return plain; a tracked
    /// item whose net issued allocations cannot cover the return
    /// is refused rather than re-entered into a wrong batch.</summary>
    private (IReadOnlyList<BatchAllocationRequest>? Batches, IReadOnlyList<SerialSelection>? Serials)
        TakeReturnAllocations(DbConnection connection, DbTransaction transaction, string companyId, string documentNo, long itemId, decimal baseQty)
    {
        var net = NetIssueAllocations(connection, transaction, companyId, documentNo, itemId);
        if (net.Count == 0) return (null, null);
        if (net.Sum(e => e.Qty) < baseQty)
            throw new InvalidOperationException(
                "The issued batch/serial allocations do not cover this return quantity.");
        var taken = new List<(string?, string?, decimal)>();
        var remaining = baseQty;
        foreach (var entry in net)
        {
            if (remaining <= 0) break;
            var take = Math.Min(entry.Qty, remaining);
            taken.Add((entry.BatchNo, entry.SerialNo, take));
            remaining -= take;
        }
        return ToAllocationRequests(taken);
    }

    // ------------------------------------------------------------------
    // Stock helpers (StkPost convention)
    // ------------------------------------------------------------------
    /// <summary>
    /// Whether the item is stock-tracked, mirroring the guard the
    /// invoice posting applies: not stocked, flagged as a service, or
    /// typed as a Service (any one of the three views the item card
    /// keeps in agreement) means non-stock. Service items contribute
    /// cost to an order but never move stock (owner rule, 2026-11-17).
    /// </summary>
    private async Task<bool> IsStockableAsync(DbConnection connection, DbTransaction transaction, string companyId, long itemId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            $"SELECT is_stocked, is_service, item_type FROM items WHERE company_id = @company AND item_id = @item AND {NotDeleted} LIMIT 1");
        Add(command, "@company", companyId.Trim());
        Add(command, "@item", itemId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return false;

        var isStocked = !reader.IsDBNull(0) && Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture);
        var isService = !reader.IsDBNull(1) && Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
        var itemType = reader.IsDBNull(2) ? null : reader.GetValue(2)?.ToString();
        return ItemStockRule.IsStockable(isStocked, isService, itemType);
    }

    private async Task<long> ResolveItemIdAsync(DbConnection connection, DbTransaction transaction, string companyId, string itemCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(itemCode))
            throw new InvalidOperationException("A item code is required for stock posting.");
        await using var command = CreateCommand(connection, transaction,
            $"SELECT item_id FROM items WHERE company_id = @company AND code = @code AND {NotDeleted} LIMIT 1");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", itemCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull)
            throw new InvalidOperationException($"Item '{itemCode.Trim()}' does not exist in the current company.");
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private async Task<long> ResolveWarehouseIdAsync(DbConnection connection, DbTransaction transaction, string companyId, string? warehouseCode, CancellationToken cancellationToken)
    {
        var code = NullIfBlank(warehouseCode);
        if (code is not null && long.TryParse(code, NumberStyles.Integer, CultureInfo.InvariantCulture, out var asId))
        {
            await using var byId = CreateCommand(connection, transaction,
                $"SELECT warehouse_id FROM warehouses WHERE company_id = @company AND warehouse_id = @id AND is_deleted = 0 LIMIT 1");
            Add(byId, "@company", companyId.Trim());
            Add(byId, "@id", asId);
            var value = await byId.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (value is not null and not DBNull)
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        if (code is not null)
        {
            await using var byCode = CreateCommand(connection, transaction,
                $"SELECT warehouse_id FROM warehouses WHERE company_id = @company AND CAST(warehouse_code AS TEXT) = @code AND is_deleted = 0 ORDER BY warehouse_id LIMIT 1");
            Add(byCode, "@company", companyId.Trim());
            Add(byCode, "@code", code);
            var value = await byCode.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (value is not null and not DBNull)
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        // Fallback: first live warehouse of the company (StkPost default pattern).
        await using var first = CreateCommand(connection, transaction,
            $"SELECT warehouse_id FROM warehouses WHERE company_id = @company AND is_deleted = 0 ORDER BY warehouse_id LIMIT 1");
        Add(first, "@company", companyId.Trim());
        var fallback = await first.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (fallback is not null and not DBNull)
            return Convert.ToInt64(fallback, CultureInfo.InvariantCulture);
        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(code)
                ? "No warehouse exists for this company; create a warehouse before posting a manufacturing order."
                : $"Warehouse '{code}' was not found for this company.");
    }

    private async Task<decimal> GetOnHandAsync(DbConnection connection, DbTransaction transaction, string companyId, long warehouseId, long itemId, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            $"SELECT COALESCE(SUM(qty_in - qty_out), 0) FROM item_stock_movements WHERE company_id = @company AND warehouse_id = @warehouse AND item_id = @item AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@warehouse", warehouseId);
        Add(command, "@item", itemId);
        return Convert.ToDecimal(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------
    // Loading / mapping helpers
    // ------------------------------------------------------------------
    private async Task<MfgOrder?> LoadOrderAsync(DbConnection connection, DbTransaction transaction, string companyId, Guid orderId, CancellationToken cancellationToken)
    {
        MfgOrder? order = null;
        await using (var command = CreateCommand(connection, transaction,
            $"SELECT {OrderColumns} FROM mfg_orders WHERE company_id = @company AND id = @id AND {NotDeleted}"))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(orderId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                order = ReadOrder(reader);
        }
        if (order is not null)
            order.Lines = await ReadLinesAsync(connection, order.Id, cancellationToken, transaction).ConfigureAwait(false);
        return order;
    }

    private async Task<List<MfgOrderLine>> ReadLinesAsync(DbConnection connection, Guid orderId, CancellationToken cancellationToken, DbTransaction? transaction = null)
    {
        var hasCredited = PartyLedger.ColumnExists(connection, transaction, _provider, "mfg_order_lines", "credited_amount");
        await using var command = CreateCommand(connection, transaction,
            "SELECT id, order_id, line_kind, item_code, item_name, qty, unit_code, unit_cost, standard_unit_cost, amount, line_no, consumed_qty, produced_qty, warehouse_code, cost_share_pct"
            + (hasCredited ? ", credited_amount" : ", 0")
            + " FROM mfg_order_lines WHERE order_id = @order ORDER BY line_no, item_code");
        Add(command, "@order", FormatGuid(orderId));
        var result = new List<MfgOrderLine>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new MfgOrderLine
            {
                Id = ReadGuid(reader, 0),
                OrderId = ReadGuid(reader, 1),
                LineKind = ReadString(reader, 2) ?? MfgLineKinds.Raw,
                ItemCode = ReadString(reader, 3) ?? string.Empty,
                ItemName = ReadString(reader, 4),
                Qty = ReadDecimal(reader, 5),
                UnitCode = ReadString(reader, 6),
                UnitCost = ReadDecimal(reader, 7),
                StandardUnitCost = ReadDecimal(reader, 8),
                Amount = ReadDecimal(reader, 9),
                LineNo = reader.IsDBNull(10) ? 0 : Convert.ToInt32(reader.GetValue(10), CultureInfo.InvariantCulture),
                ConsumedQty = ReadDecimal(reader, 11),
                ProducedQty = ReadDecimal(reader, 12),
                WarehouseCode = ReadString(reader, 13),
                CostSharePct = ReadDecimal(reader, 14),
                CreditedAmount = ReadDecimal(reader, 15)
            });
        }
        return result;
    }

    private static void ComputeTotals(MfgOrder order)
    {
        foreach (var line in order.Lines)
            line.Amount = decimal.Round(line.Qty * line.UnitCost, 2);
        order.TotalCost = decimal.Round(order.Lines.Sum(l => l.Amount) + order.OverheadAmount, 2);
        order.UnitCost = order.Qty > 0 ? decimal.Round(order.TotalCost / order.Qty, 4) : 0m;
    }

    private void BindOrder(DbCommand command, string companyId, MfgOrder order, string userId)
    {
        Add(command, "@id", FormatGuid(order.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@doc", order.DocNo);
        Add(command, "@date", order.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(command, "@item", order.ItemCode.Trim());
        Add(command, "@itemName", (object?)NullIfBlank(order.ItemName) ?? DBNull.Value);
        Add(command, "@qty", order.Qty);
        Add(command, "@unit", string.IsNullOrWhiteSpace(order.UnitCode) ? "PCS" : order.UnitCode.Trim());
        Add(command, "@warehouse", (object?)NullIfBlank(order.WarehouseCode) ?? DBNull.Value);
        Add(command, "@overhead", order.OverheadAmount);
        Add(command, "@std", order.StandardUnitCost);
        Add(command, "@total", order.TotalCost);
        Add(command, "@unitCost", order.UnitCost);
        Add(command, "@status", MfgOrderStatuses.Draft);
        Add(command, "@notes", (object?)NullIfBlank(order.Notes) ?? DBNull.Value);
        Add(command, "@bomId", order.BomId is { } bomId ? FormatGuid(bomId) : DBNull.Value);
        Add(command, "@bomVersion", (object?)order.BomVersion ?? DBNull.Value);
        Add(command, "@plannedStart", (object?)order.PlannedStartDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        Add(command, "@plannedEnd", (object?)order.PlannedEndDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        Add(command, "@soDocId", (object?)order.SalesOrderDocId ?? DBNull.Value);
        Add(command, "@soNo", (object?)NullIfBlank(order.SalesOrderNo) ?? DBNull.Value);
        Add(command, "@costCenter", (object?)NullIfBlank(order.CostCenter) ?? DBNull.Value);
        Add(command, "@project", (object?)NullIfBlank(order.ProjectCode) ?? DBNull.Value);
        Add(command, "@srcWhs", (object?)NullIfBlank(order.SourceWarehouseCode) ?? DBNull.Value);
        Add(command, "@wipWhs", (object?)NullIfBlank(order.WipWarehouseCode) ?? DBNull.Value);
        Add(command, "@tgtWhs", (object?)NullIfBlank(order.TargetWarehouseCode) ?? DBNull.Value);
        Add(command, "@scrWhs", (object?)NullIfBlank(order.ScrapWarehouseCode) ?? DBNull.Value);
        Add(command, "@producedQty", order.ProducedQty);
        Add(command, "@accumulated", order.AccumulatedCost);
        Add(command, "@wipBalance", order.WipBalance);
        Add(command, "@variance", order.VarianceAmount);
        Add(command, "@stdVariance", order.StandardVariance);
        Add(command, "@user", userId);
    }

    private static MfgOrder ReadOrder(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        DocNo = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
        DocDate = ReadDate(reader, 2) ?? DateOnly.FromDateTime(AppClock.Today),
        ItemCode = ReadString(reader, 3) ?? string.Empty,
        ItemName = ReadString(reader, 4),
        Qty = ReadDecimal(reader, 5),
        UnitCode = ReadString(reader, 6) ?? "PCS",
        WarehouseCode = ReadString(reader, 7),
        OverheadAmount = ReadDecimal(reader, 8),
        StandardUnitCost = ReadDecimal(reader, 9),
        TotalCost = ReadDecimal(reader, 10),
        UnitCost = ReadDecimal(reader, 11),
        Status = ReadString(reader, 12) ?? MfgOrderStatuses.Draft,
        Notes = ReadString(reader, 13),
        BomId = reader.IsDBNull(14) ? null : ReadGuid(reader, 14),
        BomVersion = reader.IsDBNull(15) ? null : Convert.ToInt32(reader.GetValue(15), CultureInfo.InvariantCulture),
        PlannedStartDate = ReadDate(reader, 16),
        PlannedEndDate = ReadDate(reader, 17),
        SalesOrderDocId = reader.IsDBNull(18) ? null : Convert.ToInt64(reader.GetValue(18), CultureInfo.InvariantCulture),
        SalesOrderNo = ReadString(reader, 19),
        CostCenter = ReadString(reader, 20),
        SourceWarehouseCode = ReadString(reader, 21),
        WipWarehouseCode = ReadString(reader, 22),
        TargetWarehouseCode = ReadString(reader, 23),
        ScrapWarehouseCode = ReadString(reader, 24),
        ProducedQty = ReadDecimal(reader, 25),
        AccumulatedCost = ReadDecimal(reader, 26),
        WipBalance = ReadDecimal(reader, 27),
        VarianceAmount = ReadDecimal(reader, 28),
        StandardVariance = ReadDecimal(reader, 29),
        ProjectCode = ReadString(reader, 30)
    };

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    /// <summary>Project dimension (migration 226): every GL leg of a
    /// manufacturing entry carries the order's project code, so the
    /// project's WIP in, finished/scrap out and close variance all
    /// land in the project financials and net to the order WIP.</summary>
    private List<GlLineRequest> WithProject(
        DbConnection connection, DbTransaction transaction, Guid companyGuid,
        MfgOrder order, IEnumerable<GlLineRequest> lines)
    {
        var projectId = GlPosting.ResolveProjectIdByCode(
            connection, transaction, _provider, companyGuid, order.ProjectCode);
        return lines.Select(l => l with { ProjectId = projectId }).ToList();
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new GuardedPgConnection(_connectionString);

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction != null) command.Transaction = transaction;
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

    private object FormatGuid(Guid value) => _provider == "PostgreSQL" ? value : value.ToString("D");

    private static Guid ReadGuid(DbDataReader reader, int ordinal)
    {
        var value = reader.GetValue(ordinal);
        return value switch
        {
            Guid g => g,
            string s when Guid.TryParse(s, out var parsed) => parsed,
            _ => Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!)
        };
    }

    private static string? ReadString(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static DateOnly? ReadDate(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return null;
        var value = reader.GetValue(ordinal);
        return value switch
        {
            DateOnly d => d,
            DateTime dt => DateOnly.FromDateTime(dt),
            string s when s.Length >= 10 && DateOnly.TryParse(s[..10], CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

        /// <summary>Resolves the company Guid for GL posting from the
    /// company CODE this repository is keyed by.</summary>
    private void EnsurePeriodOpen(
        DbConnection connection, DbTransaction transaction, string companyCode, DateOnly date)
    {
        GlPosting.EnsureOpenPeriodForDate(
            connection, transaction, _provider, ResolveCompanyGuid(connection, transaction, companyCode), date);
    }

    private Guid ResolveCompanyGuid(DbConnection connection, DbTransaction transaction, string companyCode)
    {
        using var cmd = CreateCommand(connection, transaction,
            "SELECT company_id FROM companies WHERE company_code = @code");
        Add(cmd, "@code", companyCode.Trim());
        var value = cmd.ExecuteScalar();
        if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var guid) || guid == Guid.Empty)
            throw new InvalidOperationException($"Company '{companyCode.Trim()}' could not be resolved for GL posting.");
        return guid;
    }

    /// <summary>The item's acc_inventory code when it holds a code,
    /// else the canonical inventory account.</summary>
    private string ItemInventoryAccount(DbConnection connection, DbTransaction transaction, string companyCode, string itemCode)
    {
        using var cmd = CreateCommand(connection, transaction,
            $"SELECT acc_inventory FROM items WHERE company_id = @company AND code = @code AND {NotDeleted} LIMIT 1");
        Add(cmd, "@company", companyCode.Trim());
        Add(cmd, "@code", itemCode.Trim());
        var value = cmd.ExecuteScalar();
        var configured = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(configured) ? GlAccounts.Inventory : configured.Trim();
    }

private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
