using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Views;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

namespace ShouTech.App.Services;

/// <summary>
/// Posts inventory effects for commercial documents.
/// Sales: qty out; Sales return: qty in; Purchase: qty in; Purchase return: qty out.
/// Updates the item stock ledger and appends movement audit rows.
/// </summary>
public static class StkPost
{
    public sealed record StockTransferLine(
        long ItemId,
        string ItemCode,
        decimal Quantity,
        // Batch/serial capture at the source warehouse (2026-12-30),
        // quantities already in BASE units like Quantity. Null for a
        // tracked item fails honestly in the engine (INV-6005)
        // instead of silently auto-picking serials.
        IReadOnlyList<BatchAllocationRequest>? BatchAllocations = null,
        IReadOnlyList<SerialSelection>? Serials = null,
        bool AllowExpiredBatchIssue = false);

    public sealed record StockCountLine(
        long ItemId,
        string ItemCode,
        decimal CountedQty,
        decimal UnitCost,
        // Batch/serial capture for tracked items (Phase B 054):
        // a surplus receipt needs them exactly like any receipt; a
        // shortage without them allocates FEFO/FIFO in the engine.
        IReadOnlyList<BatchAllocationRequest>? BatchAllocations = null,
        IReadOnlyList<SerialSelection>? Serials = null);

    public sealed record ItemHistoryMoveResult(int DocumentLines, int Movements)
    {
        public int Total => DocumentLines + Movements;
    }

    public sealed class ItemHistoryMoveException : InvalidOperationException
    {
        public string ErrorCode { get; }

        public ItemHistoryMoveException(string errorCode, string message, Exception? innerException = null)
            : base(message, innerException)
        {
            ErrorCode = errorCode;
        }
    }

    // Period-close guard (docs/PERIOD_CLOSE_STUDY.md SS3): stock-only
    // postings never resolve a GL period, so they consult the same fiscal
    // calendar here. Refuses with ACC-5021 naming the period when the
    // movement date falls inside a CLOSED/LOCKED period (or a closed
    // fiscal year); silent when no period covers the date, so companies
    // that never defined fiscal years keep posting stock as before.
    internal static void EnsurePeriodOpenForStock(DbConnection connection, DbTransaction tx, DateTime date)
    {
        var companyCode = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(companyCode))
            return; // callers validate the current company separately
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT company_id FROM companies WHERE company_code = @code";
        var codeParam = cmd.CreateParameter();
        codeParam.ParameterName = "@code";
        codeParam.Value = companyCode;
        cmd.Parameters.Add(codeParam);
        var value = cmd.ExecuteScalar();
        if (value is null || value is DBNull)
            return;
        // companies.company_id is not a Guid in every company
        // database (legacy integer/code ids): Guid.Parse threw
        // FormatException out of the settlement/count posting and
        // surfaced as dispatcher SYS-0002 (owner defect 2026-12-16).
        if (!Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var companyId))
            return;
        GlPosting.EnsureOpenPeriodForDate(
            connection, tx, ProviderName, companyId, DateOnly.FromDateTime(date));
    }

    public static void ApplyDocument(DbConnection connection, DbTransaction tx, InvDoc doc,
        decimal? effectiveRate = null,
        IReadOnlyList<decimal>? nonRecoverableTaxByLine = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Lines.Count == 0) return;

        if (doc.Kind == InvDocKind.Quotation) return;

        // Step 5 kind guard (defense in depth — InvRepo.Post blocks these
        // kinds before this point): a stock transfer applied as a generic
        // document posted every line as qty-IN at the single header
        // warehouse, creating stock from nothing (sweep I-6), and an
        // inventory count added the full counted quantity instead of the
        // delta (I-7). Transfers post through PostTransfer (two-sided)
        // and counts through PostCount (delta-based); this generic
        // document path must never move stock for them.
        if (doc.Kind is InvDocKind.StockTransfer or InvDocKind.InventoryCount) return;

        EnsurePeriodOpenForStock(connection, tx, doc.DocDate);

        var company = AppState.CurrentCompanyCode ?? string.Empty;
        var isOut = doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PosSale or InvDocKind.PurchaseReturn or InvDocKind.StockOut;
        var moveType = doc.Kind switch
        {
            InvDocKind.SalesInvoice => "SAL",
            InvDocKind.SalesReturn => "SRT",
            InvDocKind.PosSale => "POS",
            InvDocKind.PurchaseInvoice => "PUR",
            InvDocKind.PurchaseReturn => "PRT",
            InvDocKind.StockIn => "ENT",
            InvDocKind.StockOut => "EXT",
            InvDocKind.StockTransfer => "TRN",
            InvDocKind.OpeningStock => "OPN",
            InvDocKind.InventoryCount => "CNT",
            _ => "ADJ"
        };

        // Header discount/extra shares for a manual purchase, allocated
        // across ALL lines by |line subtotal| with the residue on the
        // largest line — exactly the allocation InvRepo.BuildGlLines
        // applies to the GL legs, so a stockable line's stock value
        // carries the same share its Inventory debit carries (service
        // lines absorb their share in Purchases, never in stock).
        var headerShares = new decimal[doc.Lines.Count];
        if (doc.Kind == InvDocKind.PurchaseInvoice)
        {
            var headerAdjustment = doc.LinesExtraAmount - doc.LinesDiscountAmount;
            if (headerAdjustment != 0m)
            {
                var weights = doc.Lines.Select(l => Math.Abs(l.LineSubtotal)).ToArray();
                var weightSum = weights.Sum();
                var largest = 0;
                var allocated = 0m;
                for (var i = 0; i < weights.Length; i++)
                {
                    if (weights[i] > weights[largest]) largest = i;
                    headerShares[i] = weightSum == 0m
                        ? (i == 0 ? headerAdjustment : 0m)
                        : decimal.Round(headerAdjustment * weights[i] / weightSum,
                            4, MidpointRounding.AwayFromZero);
                    allocated += headerShares[i];
                }
                headerShares[largest] += headerAdjustment - allocated;
            }
        }

        for (var lineIndex = 0; lineIndex < doc.Lines.Count; lineIndex++)
        {
            var line = doc.Lines[lineIndex];
            if (line.Qty == 0) continue;
            var productId = line.ItemId;
            if (productId is null or 0)
            {
                productId = ResolveItemId(connection, tx, company, line.ItemCode);
                if (productId is null)
                    throw new InvalidOperationException(
                        $"Item '{line.ItemCode}' does not exist in the current company.");
            }

            var warehouseId = line.WarehouseId ?? doc.WarehouseId ?? EnsureDefaultWarehouse(connection, tx, company);
            EnsureWarehouseIsActive(connection, tx, company, warehouseId);
            if (!TryGetStockableItem(
                    connection, tx, company, productId.Value, line.ItemCode, out var allowNegative))
                continue;

            // Unit equivalence (owner definition, 2026-11-17): stock is kept in
            // the item's FIRST (base) unit. A line entered in another unit
            // moves base_qty = line_qty x equivalent(chosen unit), and its unit
            // price (quoted per chosen unit) is restated per base unit so the
            // movement's qty x unit_cost stays the line's value.
            var equivalent = ResolveUnitEquivalent(connection, tx, company, productId.Value, line.Unit);
            var baseQty = line.Qty * equivalent;
            var qtyIn = isOut ? 0m : baseQty;
            var qtyOut = isOut ? baseQty : 0m;
            // A manual purchase receipt enters stock at its actual
            // base-currency cost, mirroring the GL Inventory leg
            // InvRepo.BuildGlLines builds for the same line: the
            // tax-exclusive line subtotal (line discount applied, tax
            // stripped when the price was tax-inclusive) plus this
            // line's header discount/extra share plus any
            // NON-recoverable input tax (capitalized into stock cost;
            // recoverable tax is an Input VAT asset, never stock),
            // converted at the document's EFFECTIVE exchange rate
            // (the rate InvRepo resolved once through FxRates and
            // passes in; resolved the same way here for direct
            // callers) and restated per base unit. Without the
            // discount / FX conversion a discounted or
            // foreign-currency purchase misstated stock value and
            // every later COGS issue while the GL debit carried the
            // discounted, converted leg amount. Other receipt kinds
            // keep their entered cost unchanged (a sales return
            // re-enters at the linked original rate below).
            var unitCost = doc.Kind == InvDocKind.PurchaseInvoice && baseQty != 0m
                ? decimal.Round(
                    (line.LineSubtotal + headerShares[lineIndex]
                        + (nonRecoverableTaxByLine is not null
                            && lineIndex < nonRecoverableTaxByLine.Count
                            ? nonRecoverableTaxByLine[lineIndex] : 0m))
                        * (effectiveRate is > 0m ? effectiveRate.Value
                            : FxRates.ResolveByCompanyCode(
                                connection, tx, ProviderName, company, doc.CurrencyCode,
                                DateOnly.FromDateTime(doc.DocDate), doc.ExchangeRate).Rate)
                        / baseQty,
                    6, MidpointRounding.AwayFromZero)
                : equivalent == 1m
                    ? line.UnitPrice
                    : decimal.Round(line.UnitPrice / equivalent, 6, MidpointRounding.AwayFromZero);

            // Quality gate (Phase B 056): the item's QC profile
            // decides diversion (incoming), the outgoing check, and
            // whether a sale may draw from quarantine. A pre-056
            // database disables the gate (all-off profile).
            var qcProfile = QualityGate.LoadProfile(connection, tx, ProviderName, company, productId.Value);
            var actor = AppState.CurrentUser?.Username ?? string.Empty;
            var dateText = doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            // Outgoing gate (decision Q4): a delivery/sale of an
            // outgoing-required item needs an accepted outgoing
            // inspection (Stop refuses, Warn posts + raises it; a
            // Rejected inspection blocks in both modes).
            if (qtyOut > 0 && qcProfile.OutgoingRequired
                && doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PosSale or InvDocKind.StockOut)
            {
                QualityGate.CheckOutgoing(connection, tx, ProviderName, company,
                    moveType, doc.DocId.ToString(CultureInfo.InvariantCulture), doc.DocNo ?? string.Empty,
                    productId.Value, warehouseId, doc.PartyId, dateText, actor);
            }

            // Sale gate: stock that exists only in quarantine is not
            // sellable. PlanQuarantineDraw returns the Warn-mode
            // shortfall the sale may draw from quarantine (0 = no
            // draw) and throws INV-6012 in Stop mode. Explicit batch
            // captures are honored exactly, so the draw applies only
            // to lines without them.
            var quarantineDraw = 0m;
            long quarantineWarehouseId = 0;
            if (qtyOut > 0 && line.BatchAllocations.Count == 0 && line.Serials.Count == 0
                && doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PosSale or InvDocKind.StockOut)
            {
                quarantineDraw = QualityGate.PlanQuarantineDraw(connection, tx, ProviderName,
                    company, warehouseId, productId.Value, qtyOut, doc.DocNo ?? string.Empty, actor);
                if (quarantineDraw > 0)
                    quarantineWarehouseId = QualityGate.FindQuarantineWarehouse(connection, tx, ProviderName, company) ?? 0;
            }

            // Availability guard (unchanged message/behaviour): the
            // engine carries the same check as a backstop (INV-6002),
            // but this path has always failed with this exact error.
            // A Warn-mode quarantine draw covers its shortfall from the
            // quarantine warehouse instead (two movements below).
            if (qtyOut > 0 && !allowNegative && quarantineDraw == 0)
            {
                var available = ReadAvailableQty(connection, tx, company, warehouseId, productId.Value);
                if (available - qtyOut < 0)
                    throw new InvalidOperationException(
                        $"Insufficient stock for item '{line.ItemCode}'.");
            }

            // Valuation (Step 6, Phase B 053): the ONE StockValuationEngine
            // writes the movement (with its valuation record), the balance
            // and the layer queue. Receipts enter at their actual cost
            // (unitCost above); issues are valued by the engine from the
            // balance/queue per the item's cost_method — the line's
            // selling price NEVER values an outbound movement again, and
            // a linked sales return re-enters at the original sale's
            // issue rate (sweep RC-1).
            decimal? linkedRate = null;
            string? originalDocNo = null;
            long? originalLineId = null;
            string? originalMoveType = null;
            if (doc.Kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn)
            {
                originalDocNo = ResolveOriginalDocNo(connection, tx, doc);
                // Exact original-line linkage for the batch/serial
                // allocator: the return line number IS the original
                // line number (preserved on save), so the original
                // line row resolves directly. Stamping it on the
                // movement lets later partial returns net this
                // return's slices instead of re-allocating the first
                // batch/serial slices again.
                originalLineId = ResolveOriginalLineId(connection, tx, doc, line);
                originalMoveType = doc.OriginalDocKind switch
                {
                    InvDocKind.SalesInvoice => "SAL",
                    InvDocKind.PosSale => "POS",
                    InvDocKind.PurchaseInvoice => "PUR",
                    _ => null
                };
                if (doc.Kind == InvDocKind.SalesReturn && !string.IsNullOrWhiteSpace(originalDocNo))
                    linkedRate = StockValuationEngine.TryGetDocumentRate(
                        connection, tx, ProviderName, company, originalDocNo,
                        productId.Value, warehouseId, issued: true);
            }

            // Batch/serial dimension (Phase B 054): the line's captured
            // batches/serials travel with the movement into the engine,
            // whose allocator validates and records them. Batch slices
            // were captured in the line's chosen unit, so they are
            // restated per base unit with the same equivalent as the
            // line quantity; returns carry the original document number
            // so the allocator re-enters / consumes the ORIGINAL
            // batches and serials where the line captured none.
            IReadOnlyList<BatchAllocationRequest>? batchAllocs = null;
            if (line.BatchAllocations.Count > 0)
            {
                batchAllocs = line.BatchAllocations
                    .Select(b => new BatchAllocationRequest(
                        b.BatchNo, b.Qty * equivalent, b.ExpiryDate, b.MfgDate, b.SupplierBatchNo))
                    .ToList();
            }
            IReadOnlyList<SerialSelection>? serials =
                line.Serials.Count > 0 ? line.Serials : null;

            // W6 condition routing (migration 100) for sales returns:
            // a DAMAGED line never re-enters stock — no movement is
            // written, so valuation and the Inventory GL both stay
            // put and the original sale's COGS stands as the loss.
            // (Service / non-stock items already returned above
            // via TryGetStockableItem: they never move either.)
            if (qtyIn > 0 && doc.Kind == InvDocKind.SalesReturn && line.ReturnCondition == "Damaged")
                continue;

            // Incoming diversion (Phase B 056, decision Q2): a receipt
            // of a QC-required item lands in the QUARANTINE
            // warehouse — not in sellable stock — and a Draft
            // inspection is created against the receipt below, in this
            // same transaction. Completion releases it (QualityGate).
            var effectiveWarehouseId = warehouseId;
            var diverted = false;
            if (qtyIn > 0 && qcProfile.QualityCheckRequired)
            {
                var quarantineId = QualityGate.EnsureQuarantineWarehouse(connection, tx, ProviderName, company);
                if (quarantineId > 0)
                {
                    effectiveWarehouseId = quarantineId;
                    diverted = true;
                }
            }
            else if (qtyIn > 0 && doc.Kind == InvDocKind.SalesReturn && line.ReturnCondition == "Quarantine")
            {
                // W6: a return line inspected/routed as Quarantine
                // lands in the same quarantine warehouse. The return's
                // OWN inspection decision (migration 100) governs it,
                // so no QC inspection row is created here (diverted
                // stays false); the linked original rate above was
                // resolved against the document warehouse, as with the
                // QC diversion.
                var quarantineId = QualityGate.EnsureQuarantineWarehouse(connection, tx, ProviderName, company);
                if (quarantineId > 0)
                    effectiveWarehouseId = quarantineId;
            }

            if (quarantineDraw > 0)
            {
                // Warn-mode sale split: the sellable part leaves the
                // document warehouse; the shortfall leaves quarantine
                // (the gate already recorded its GateWarning alert).
                var sellablePart = qtyOut - quarantineDraw;
                if (sellablePart > 0)
                {
                    StockValuationEngine.Apply(connection, tx, ProviderName,
                        new StockMovementRequest(
                            company, warehouseId, productId.Value, dateText,
                            moveType, doc.DocNo ?? string.Empty,
                            0m, sellablePart,
                            Note: line.Description,
                            BatchAllocations: batchAllocs,
                            Serials: serials,
                            OriginalDocumentNo: originalDocNo,
                            OriginalSourceDocumentLineId: originalLineId,
                            OriginalDocumentType: originalMoveType,
                            AllowExpiredBatchIssue: line.AllowExpiredBatchIssue,
                            PartyId: doc.PartyId,
                            Actor: actor));
                }
                StockValuationEngine.Apply(connection, tx, ProviderName,
                    new StockMovementRequest(
                        company, quarantineWarehouseId, productId.Value, dateText,
                        moveType, doc.DocNo ?? string.Empty,
                        0m, quarantineDraw,
                        Note: $"{line.Description} (QC quarantine draw, Warn gate)".Trim(),
                        AutoAllocateSerials: true,
                        PartyId: doc.PartyId,
                        Actor: actor));
                continue;
            }

            var movement = StockValuationEngine.Apply(connection, tx, ProviderName,
                new StockMovementRequest(
                    company, effectiveWarehouseId, productId.Value,
                    doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    moveType, doc.DocNo ?? string.Empty,
                    qtyIn, qtyOut,
                    ReceiptUnitCost: qtyIn > 0 && doc.Kind != InvDocKind.SalesReturn ? unitCost : null,
                    LinkedRate: linkedRate,
                    Note: line.Description,
                    BatchAllocations: batchAllocs,
                    Serials: serials,
                    OriginalDocumentNo: originalDocNo,
                    OriginalSourceDocumentLineId: originalLineId,
                    OriginalDocumentType: originalMoveType,
                    AllowExpiredBatchIssue: line.AllowExpiredBatchIssue,
                    PartyId: doc.PartyId,
                    Actor: AppState.CurrentUser?.Username));

            if (diverted)
            {
                var batchId = movement.AllocationRecords
                    .FirstOrDefault(a => a.BatchId is not null)?.BatchId;
                QualityGate.EnsureInspection(connection, tx, ProviderName, company,
                    QualityInspectionTypes.Incoming, moveType,
                    doc.DocId.ToString(CultureInfo.InvariantCulture), doc.DocNo ?? string.Empty,
                    productId.Value, batchId, warehouseId, effectiveWarehouseId,
                    doc.PartyId, qtyIn, dateText, actor);
            }
        }
    }

    /// <summary>
    /// Step 9: restates a document line's quantity and unit price in the
    /// item's BASE unit — the conversion the dedicated engines
    /// (PostTransfer / PostCount) require, since they take base-unit
    /// quantities. Uses the exact rule <see cref="ApplyDocument"/>
    /// applies to invoice documents: base_qty = qty × equivalent(chosen
    /// unit), and the unit price (quoted per chosen unit) is restated
    /// per base unit so qty × cost keeps the line's value.
    /// </summary>
    public static (decimal BaseQty, decimal BaseUnitCost) ToBaseUnits(
        DbConnection connection, DbTransaction tx, long itemId, string? unit, decimal qty, decimal unitPrice)
    {
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        var equivalent = ResolveUnitEquivalent(connection, tx, company, itemId, unit);
        var baseQty = qty * equivalent;
        var baseUnitCost = equivalent == 1m
            ? unitPrice
            : decimal.Round(unitPrice / equivalent, 6, MidpointRounding.AwayFromZero);
        return (baseQty, baseUnitCost);
    }

    private static string ProviderName => DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";

    private static decimal ReadAvailableQty(
        DbConnection connection, DbTransaction tx, string company, long warehouseId, long itemId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT available_qty FROM item_stock_balances WHERE company_id=$c AND warehouse_id=$w AND item_id=$m AND is_deleted=FALSE LIMIT 1;"
            : "SELECT available_qty FROM item_stock_balances WHERE company_id=$c AND warehouse_id=$w AND item_id=$m AND is_deleted=0 LIMIT 1;";
        Add(cmd, "$c", company);
        Add(cmd, "$w", warehouseId);
        Add(cmd, "$m", itemId);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    /// <summary>The original document number of a return document, from
    /// the in-memory document when the caller set it, else from the
    /// stored header (InvRepo.Post loads headers without the original_*
    /// columns, so the reversal's link lives only in storage there).</summary>
    private static string? ResolveOriginalDocNo(DbConnection connection, DbTransaction tx, InvDoc doc)
    {
        if (!string.IsNullOrWhiteSpace(doc.OriginalDocNo)) return doc.OriginalDocNo;
        if (doc.DocId <= 0) return null;
        var table = doc.Kind.IsSales() ? "sales_documents" : "purchase_documents";
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT original_doc_no FROM {table} WHERE doc_id=$id AND company_id=$c LIMIT 1;";
        Add(cmd, "$id", doc.DocId);
        Add(cmd, "$c", AppState.CurrentCompanyCode ?? string.Empty);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    /// <summary>The original document's line row id for a linked
    /// return line (return line_no = original line_no), or null
    /// when the return is not linked to a native original.</summary>
    private static long? ResolveOriginalLineId(
        DbConnection connection, DbTransaction tx, InvDoc doc, InvLine line)
    {
        if (doc.OriginalDocId is not long originalId || originalId <= 0 || line.LineNo <= 0)
            return null;
        var table = doc.Kind.IsSales() ? "sales_document_lines" : "purchase_document_lines";
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT line_id FROM {table} WHERE doc_id=$id AND line_no=$no LIMIT 1;";
        Add(cmd, "$id", originalId);
        Add(cmd, "$no", line.LineNo);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull
            ? null
            : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Resolves the equivalence of a document line's chosen unit relative to
    /// the item's first (base) unit, from the unit rows saved on the
    /// item card (units_json carries the complete list; the
    /// unit1..unit5 column pairs are the fallback for legacy rows).
    /// Rules: no unit chosen, the base unit itself, an unknown or free-typed
    /// unit, or a stored equivalent of 0 or less all resolve to 1 — the
    /// quantity is then already expressed in base units.
    /// </summary>
    internal static decimal ResolveUnitEquivalent(
        DbConnection connection, DbTransaction tx, string company, long itemId, string? unitName)
    {
        if (string.IsNullOrWhiteSpace(unitName)) return 1m;
        var wanted = unitName.Trim();

        var units = new List<(string Name, decimal Factor)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT unit1, unit1_factor, unit2, unit2_factor, unit3, unit3_factor,
                       unit4, unit4_factor, unit5, unit5_factor, units_json
                FROM items
                WHERE company_id=$c AND item_id=$m;
                """;
            Add(cmd, "$c", company);
            Add(cmd, "$m", itemId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return 1m;

            var json = reader.IsDBNull(10) ? null : reader.GetValue(10)?.ToString();
            if (!string.IsNullOrWhiteSpace(json) && json.Trim() != "[]")
            {
                try
                {
                    var rows = System.Text.Json.JsonSerializer.Deserialize<List<UnitFactorRow>>(json)
                               ?? new List<UnitFactorRow>();
                    foreach (var row in rows)
                        if (!string.IsNullOrWhiteSpace(row.UnitName))
                            units.Add((row.UnitName.Trim(), row.Factor ?? 0m));
                }
                catch (Exception exJson)
                {
                    // Malformed legacy JSON must not block posting: report it
                    // and fall back to the unit column pairs below.
                    AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exJson,
                        "StkPost.ResolveUnitEquivalent");
                    units.Clear();
                }
            }

            if (units.Count == 0)
            {
                for (var i = 0; i < 5; i++)
                {
                    var name = reader.IsDBNull(i * 2) ? null : reader.GetValue(i * 2)?.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var factor = reader.IsDBNull(i * 2 + 1)
                        ? 0m
                        : Convert.ToDecimal(reader.GetValue(i * 2 + 1), CultureInfo.InvariantCulture);
                    units.Add((name.Trim(), factor));
                }
            }
        }

        if (units.Count == 0) return 1m;

        // The first unit is the base unit: its equivalent is 1 by definition.
        if (string.Equals(wanted, units[0].Name, StringComparison.OrdinalIgnoreCase)) return 1m;

        foreach (var (name, factor) in units)
            if (string.Equals(wanted, name, StringComparison.OrdinalIgnoreCase))
                return factor > 0 ? factor : 1m;

        return 1m;
    }

    /// <summary>One unit row as serialized into items.units_json by the item card.</summary>
    private sealed class UnitFactorRow
    {
        public string? UnitName { get; set; }
        public decimal? Factor { get; set; }
    }

    public static int PostCount(
        long warehouseId,
        DateTime countDate,
        string reason,
        IReadOnlyCollection<StockCountLine> lines,
        string? operationKey = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(warehouseId);
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A stock count reason is required.", nameof(reason));
        if (lines.Count == 0)
            throw new ArgumentException("There are no stock count lines to post.", nameof(lines));

        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new InvalidOperationException("No current company is selected.");

        var itemIds = new HashSet<long>();
        foreach (var line in lines)
        {
            if (line.ItemId <= 0 || string.IsNullOrWhiteSpace(line.ItemCode))
                throw new ArgumentException("Every stock count line must identify a item.", nameof(lines));
            if (line.CountedQty < 0)
                throw new ArgumentOutOfRangeException(nameof(lines), "Counted quantity cannot be negative.");
            if (line.UnitCost < 0)
                throw new ArgumentOutOfRangeException(nameof(lines), "Unit cost cannot be negative.");
            if (decimal.Round(line.UnitCost, 6) != line.UnitCost)
                throw new ArgumentOutOfRangeException(nameof(lines), "Unit cost supports up to six decimal places.");
            if (decimal.Round(line.CountedQty, 4) != line.CountedQty)
                throw new ArgumentOutOfRangeException(nameof(lines), "Counted quantity supports up to four decimal places.");
            if (!itemIds.Add(line.ItemId))
                throw new ArgumentException($"Item '{line.ItemCode}' appears more than once.", nameof(lines));
        }

        MatRepo.EnsureSchema();
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("No connection to the current company database.");

        using DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        using DbTransaction tx = DatabaseRuntime.IsPostgreSql()
            ? connection.BeginTransaction(System.Data.IsolationLevel.Serializable)
            : connection.BeginTransaction();

        // A committed operation must remain recoverable even if the warehouse
        // is later deactivated. Check the durable receipt before mutable
        // master-data validation so a retry can safely finalize its document.
        if (!string.IsNullOrWhiteSpace(operationKey)
            && TryReadCompletedOperation(connection, tx, company, operationKey, "InventoryCount",
                out _, out var completedMovementCount))
            return completedMovementCount;
        EnsurePeriodOpenForStock(connection, tx, countDate);
        EnsureWarehouseIsActive(connection, tx, company, warehouseId);

        var documentNo = $"CNT-{countDate:yyyyMMdd}-{Guid.NewGuid():N}";
        var date = countDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var posted = 0;

        foreach (var line in lines)
        {
            EnsureItemExists(connection, tx, company, line.ItemId, line.ItemCode);

            decimal currentQty;
            decimal currentCost;
            using (var read = connection.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = DatabaseRuntime.IsPostgreSql()
                    ? """
                      SELECT available_qty, average_cost
                      FROM item_stock_balances
                      WHERE company_id=$c AND warehouse_id=$w AND item_id=$m AND is_deleted=FALSE
                      LIMIT 1
                      FOR UPDATE;
                      """
                    : """
                      SELECT available_qty, average_cost
                      FROM item_stock_balances
                      WHERE company_id=$c AND warehouse_id=$w AND item_id=$m AND is_deleted=0
                      LIMIT 1;
                      """;
                Add(read, "$c", company);
                Add(read, "$w", warehouseId);
                Add(read, "$m", line.ItemId);
                using var reader = read.ExecuteReader();
                if (reader.Read())
                {
                    currentQty = Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture);
                    currentCost = reader.IsDBNull(1)
                        ? line.UnitCost
                        : Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
                }
                else
                {
                    currentQty = 0;
                    currentCost = line.UnitCost;
                }
            }

            var delta = line.CountedQty - currentQty;
            if (delta == 0)
                continue; // no stock effect; a zero movement is not recorded

            // Valuation (Step 6, Phase B 053): the delta goes through
            // the ONE engine. A surplus enters at the current rate when
            // stock is on hand (LinkedRate = the balance's display
            // average), else at the count sheet's cost; a shortage is
            // valued by the engine per cost_method (FIFO counts consume
            // the newest layers first, per the design).
            StockValuationEngine.Apply(connection, tx, ProviderName,
                new StockMovementRequest(
                    company, warehouseId, line.ItemId, date,
                    "COUNT_CLOSE", documentNo,
                    QtyIn: Math.Max(delta, 0), QtyOut: Math.Max(-delta, 0),
                    ReceiptUnitCost: line.UnitCost,
                    LinkedRate: delta > 0 && currentQty > 0 ? currentCost : null,
                    Note: reason.Trim(),
                    BatchAllocations: line.BatchAllocations,
                    Serials: line.Serials,
                    Actor: AppState.CurrentUser?.Username));
            posted++;
        }

        if (!string.IsNullOrWhiteSpace(operationKey))
            RecordCompletedOperation(connection, tx, company, operationKey, "InventoryCount", documentNo, posted);

        tx.Commit();
        return posted;
    }

    public static ItemHistoryMoveResult MoveItemHistory(long sourceItemId, long targetItemId)
    {
        if (sourceItemId <= 0 || targetItemId <= 0 || sourceItemId == targetItemId)
            throw new ItemHistoryMoveException("INV-MRG-001", "Choose two different valid items.");

        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new ItemHistoryMoveException("INV-MRG-002", "No current company is selected.");

        MatRepo.EnsureSchema();
        DocSchema.Ensure();
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ItemHistoryMoveException("INV-MRG-002", "No connection to the current company database.");

        try
        {
            using DbConnection connection = DatabaseRuntime.IsPostgreSql()
                ? new GuardedPgConnection(connectionString)
                : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
            connection.Open();
            using DbTransaction tx = DatabaseRuntime.IsPostgreSql()
                ? connection.BeginTransaction(System.Data.IsolationLevel.Serializable)
                : connection.BeginTransaction();

            var items = new Dictionary<long, ItemIdentity>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = DatabaseRuntime.IsPostgreSql()
                    ? """
                      SELECT item_id, code, name,
                             COALESCE(TRIM(unit1), ''), COALESCE(unit1_factor, 1)
                      FROM items
                      WHERE company_id=$c AND is_deleted=FALSE AND item_id IN ($source, $target)
                      ORDER BY item_id
                      FOR UPDATE;
                      """
                    : """
                      SELECT item_id, code, name,
                             COALESCE(TRIM(unit1), ''), COALESCE(unit1_factor, 1)
                      FROM items
                      WHERE company_id=$c AND is_deleted=0 AND item_id IN ($source, $target)
                      ORDER BY item_id;
                      """;
                Add(command, "$c", company);
                Add(command, "$source", sourceItemId);
                Add(command, "$target", targetItemId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var item = new ItemIdentity(
                        Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                        Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                        Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "",
                        Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture));
                    items[Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture)] = item;
                }
            }

            if (!items.TryGetValue(sourceItemId, out var source) ||
                !items.TryGetValue(targetItemId, out var target))
                throw new ItemHistoryMoveException("INV-MRG-001", "Both items must be active in the current company.");
            // Owner rule 2026-12-18: FIRST units must match
            // EXACTLY — «1 كغ» vs «1 كيلوغرام» is a mismatch and
            // the transfer is refused, same meaning or not.
            if (string.IsNullOrWhiteSpace(source.Unit) ||
                !string.Equals(source.Unit.Trim(), target.Unit.Trim(), StringComparison.Ordinal) ||
                source.Factor != target.Factor)
                throw new ItemHistoryMoveException("INV-MRG-003",
                    "The first units of the two items must match exactly.");

            var documentLines = 0;
            foreach (var lineTable in new[] { "sales_document_lines", "purchase_document_lines" })
            {
                using var command = connection.CreateCommand();
                command.Transaction = tx;
                command.CommandText = $"""
                    UPDATE {lineTable}
                    SET item_id=$target, item_code=$targetCode,
                        description=CASE
                            WHEN description=$sourceName THEN $targetName
                            WHEN description=$sourceCode THEN $targetCode
                            ELSE description
                        END
                    WHERE item_id=$source
                      AND doc_id IN (
                          SELECT doc_id FROM {(lineTable == "sales_document_lines" ? "sales_documents" : "purchase_documents")}
                          WHERE company_id=$c);
                    """;
                Add(command, "$target", targetItemId);
                Add(command, "$targetCode", target.Code);
                Add(command, "$targetName", target.Name);
                Add(command, "$sourceName", source.Name);
                Add(command, "$sourceCode", source.Code);
                Add(command, "$source", sourceItemId);
                Add(command, "$c", company);
                documentLines += command.ExecuteNonQuery();
            }

            int movements;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = """
                    UPDATE item_stock_movements
                    SET item_id=$target
                    WHERE company_id=$c AND item_id=$source;
                    """;
                Add(command, "$target", targetItemId);
                Add(command, "$source", sourceItemId);
                Add(command, "$c", company);
                movements = command.ExecuteNonQuery();
            }

            // Stock reservations (migration 139) follow the item:
            // order lines now name the target, so their holds must too.
            using (var command = connection.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = """
                    UPDATE stock_reservations
                    SET item_id=$target, item_code=$targetCode
                    WHERE company_code=$c AND item_id=$source;
                    """;
                Add(command, "$target", targetItemId);
                Add(command, "$targetCode", target.Code);
                Add(command, "$source", sourceItemId);
                Add(command, "$c", company);
                command.ExecuteNonQuery();
            }

            // Every other movement/operation table follows the
            // item in the SAME transaction (owner 2026-12-18:
            // purchases, sales, returns, entry/exit, orders, POS,
            // manufacturing, adjustments, serial/batch/expiry).
            // Master definitions (attributes, barcodes, groups,
            // prices, suppliers) stay with their own card.
            var transferred = TransferItemReferences(
                connection, tx, company, source, target,
                sourceItemId, targetItemId);
            movements += transferred;

            if (documentLines == 0 && movements == 0)
                throw new ItemHistoryMoveException("INV-MRG-004", "No item history was found to move.");

            MoveItemBalances(connection, tx, company, sourceItemId, targetItemId);
            AuditTx.WriteAsync(connection, tx,
                    DatabaseRuntime.IsPostgreSql() ? "postgresql" : "sqlite",
                    company, AppState.CurrentUser?.Username,
                    "ItemHistoryMove",
                    $"from={source.Code} to={target.Code} documentLines={documentLines} movements={movements}")
                .GetAwaiter().GetResult();
            tx.Commit();
            return new ItemHistoryMoveResult(documentLines, movements);
        }
        catch (ItemHistoryMoveException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ItemHistoryMoveException(
                "INV-MRG-005",
                "The item history move failed and was rolled back.",
                ex);
        }
    }

    private static int TransferItemReferences(
        DbConnection connection, DbTransaction tx, string company,
        ItemIdentity source, ItemIdentity target,
        long sourceItemId, long targetItemId)
    {
        // (table, company column or null, has item_code)
        var tables = new (string Table, string? CompanyCol, bool HasCode)[]
        {
            ("bin_reservations", "company_id", false),
            ("bin_stock_lots", "company_id", false),
            ("bin_stock_movements", "company_id", false),
            ("crm_opportunity_items", "company_id", true),
            ("manufacturing_order_lines", "company_id", true),
            ("pos_cart_draft_lines", null, true),
            ("pos_held_bill_lines", null, true),
            ("purchase_landed_cost_allocations", "company_id", false),
            ("purchase_landed_cost_stock_adjustments", "company_id", false),
            ("purchase_receipt_invoice_matches", "company_id", false),
            ("purchase_receipt_return_line_allocations", "company_id", false),
            ("purchase_return_line_allocations", "company_id", false),
            ("quality_alerts", "company_id", false),
            ("quality_inspections", "company_id", false),
            ("sales_picking_lines", null, true),
            ("sct_contract_lines", "company_id", true),
            ("stock_batches", "company_id", false),
            ("stock_in_transit", "company_id", false),
            ("stock_revaluation_job_lines", "company_id", false),
            ("stock_revaluation_jobs", "company_id", false),
            ("stock_serials", "company_id", false),
            ("swa_warranties", "company_id", true),
            ("swa_warranty_claim_parts", "company_id", true),
        };
        var total = 0;
        foreach (var (table, companyCol, hasCode) in tables)
        {
            if (!TableExists(connection, tx, table)) continue;
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                $"UPDATE {table} SET item_id=$target" +
                (hasCode ? ", item_code=$targetCode" : "") +
                " WHERE item_id=$source" +
                (companyCol is null ? "" : $" AND {companyCol}=$c");
            Add(command, "$target", targetItemId);
            if (hasCode) Add(command, "$targetCode", target.Code);
            Add(command, "$source", sourceItemId);
            if (companyCol is not null) Add(command, "$c", company);
            total += command.ExecuteNonQuery();
        }
        // Code-keyed manufacturing references.
        foreach (var table in new[] { "mfg_boms", "mfg_planned_orders", "mfg_purchase_suggestions" })
        {
            if (!TableExists(connection, tx, table)) continue;
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText =
                $"UPDATE {table} SET item_code=$targetCode " +
                "WHERE item_code=$sourceCode AND company_id=$c";
            Add(command, "$targetCode", target.Code);
            Add(command, "$sourceCode", source.Code);
            Add(command, "$c", company);
            total += command.ExecuteNonQuery();
        }
        return total;
    }

    private static bool TableExists(DbConnection connection, DbTransaction tx, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=current_schema() AND table_name=$t"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$t";
        Add(command, "$t", table);
        return Convert.ToInt64(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) > 0;
    }

    private static void MoveItemBalances(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long sourceItemId,
        long targetItemId)
    {
        var balances = new Dictionary<(long WarehouseId, long ItemId), ItemBalance>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = DatabaseRuntime.IsPostgreSql()
                ? """
                  SELECT stock_balance_id, warehouse_id, item_id, available_qty, reserved_qty,
                         average_cost, last_cost, is_deleted, stock_value
                  FROM item_stock_balances
                  WHERE company_id=$c AND item_id IN ($source, $target)
                  FOR UPDATE;
                  """
                : """
                  SELECT stock_balance_id, warehouse_id, item_id, available_qty, reserved_qty,
                         average_cost, last_cost, is_deleted, stock_value
                  FROM item_stock_balances
                  WHERE company_id=$c AND item_id IN ($source, $target);
                  """;
            Add(command, "$c", company);
            Add(command, "$source", sourceItemId);
            Add(command, "$target", targetItemId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var balance = new ItemBalance
                {
                    Id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    WarehouseId = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    ItemId = Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Available = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Reserved = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    AverageCost = Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    LastCost = Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                    IsDeleted = Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture),
                    StockValue = reader.IsDBNull(8) ? 0m : Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture)
                };
                balances[(balance.WarehouseId, balance.ItemId)] = balance;
            }
        }

        // Step 6: the FIFO/LIFO layer queue follows the item, like
        // the movements above — otherwise the target item would
        // inherit balances whose layers still belong to the source.
        using (var layers = connection.CreateCommand())
        {
            layers.Transaction = tx;
            layers.CommandText = """
                UPDATE stock_cost_layers
                SET item_id=$target
                WHERE company_id=$c AND item_id=$source;
                """;
            Add(layers, "$target", targetItemId);
            Add(layers, "$source", sourceItemId);
            Add(layers, "$c", company);
            layers.ExecuteNonQuery();
        }

        foreach (var sourceBalance in balances.Values
                     .Where(x => x.ItemId == sourceItemId && !x.IsDeleted))
        {
            balances.TryGetValue((sourceBalance.WarehouseId, targetItemId), out var targetBalance);
            var targetActive = targetBalance is not null && !targetBalance.IsDeleted;
            var available = sourceBalance.Available + (targetActive ? targetBalance!.Available : 0m);
            var reserved = sourceBalance.Reserved + (targetActive ? targetBalance!.Reserved : 0m);
            // Step 6: merge the engine-maintained stock_value, not a
            // re-derived qty x average (the two are the same only while
            // every writer was the engine).
            var value = sourceBalance.StockValue + (targetActive ? targetBalance!.StockValue : 0m);
            var averageCost = available == 0
                ? (targetActive ? targetBalance!.AverageCost : sourceBalance.AverageCost)
                : decimal.Round(value / available, 6, MidpointRounding.AwayFromZero);
            var lastCost = targetActive ? targetBalance!.LastCost : sourceBalance.LastCost;
            var now = DatabaseRuntime.IsPostgreSql()
                ? "NOW()"
                : "datetime('now')";

            if (targetBalance is null)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = $"""
                    INSERT INTO item_stock_balances
                    (company_id, warehouse_id, item_id, available_qty, reserved_qty,
                     average_cost, last_cost, stock_value, last_updated, is_deleted)
                    VALUES ($c, $w, $target, $available, $reserved, $average, $last, $value, {now},
                            {(DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0")});
                    """;
                Add(insert, "$c", company);
                Add(insert, "$w", sourceBalance.WarehouseId);
                Add(insert, "$target", targetItemId);
                Add(insert, "$available", available);
                Add(insert, "$reserved", reserved);
                Add(insert, "$average", averageCost);
                Add(insert, "$last", lastCost);
                Add(insert, "$value", value);
                insert.ExecuteNonQuery();
            }
            else
            {
                using var updateTarget = connection.CreateCommand();
                updateTarget.Transaction = tx;
                updateTarget.CommandText = $"""
                    UPDATE item_stock_balances
                    SET available_qty=$available, reserved_qty=$reserved,
                        average_cost=$average, last_cost=$last, stock_value=$value, last_updated={now},
                        is_deleted={(DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0")}
                    WHERE stock_balance_id=$id;
                    """;
                Add(updateTarget, "$available", available);
                Add(updateTarget, "$reserved", reserved);
                Add(updateTarget, "$average", averageCost);
                Add(updateTarget, "$last", lastCost);
                Add(updateTarget, "$value", value);
                Add(updateTarget, "$id", targetBalance.Id);
                updateTarget.ExecuteNonQuery();
            }

            using var clearSource = connection.CreateCommand();
            clearSource.Transaction = tx;
            clearSource.CommandText = $"""
                UPDATE item_stock_balances
                SET available_qty=0, reserved_qty=0, stock_value=0, last_updated={now},
                    is_deleted={(DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1")}
                WHERE stock_balance_id=$id;
                """;
            Add(clearSource, "$id", sourceBalance.Id);
            clearSource.ExecuteNonQuery();
        }
    }

    private sealed class ItemBalance
    {
        public long Id { get; init; }
        public long WarehouseId { get; init; }
        public long ItemId { get; init; }
        public decimal Available { get; init; }
        public decimal Reserved { get; init; }
        public decimal AverageCost { get; init; }
        public decimal LastCost { get; init; }
        public bool IsDeleted { get; init; }
        public decimal StockValue { get; init; }
    }

    private sealed record ItemIdentity(string Code, string Name, string Unit, decimal Factor);

    public static string PostTransfer(
        long sourceWarehouseId,
        long targetWarehouseId,
        DateTime transferDate,
        string reason,
        IReadOnlyCollection<StockTransferLine> lines,
        string? operationKey = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWarehouseId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetWarehouseId);
        if (sourceWarehouseId == targetWarehouseId)
            throw new StockTransferException("INV-TRF-001", "Source and destination warehouses must be different.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new StockTransferException("INV-TRF-001", "A transfer reason is required.");
        if (lines.Count == 0)
            throw new StockTransferException("INV-TRF-001", "Add at least one item quantity to transfer.");

        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new StockTransferException("INV-TRF-002", "No current company is selected.");

        var itemIds = new HashSet<long>();
        foreach (var line in lines)
        {
            if (line.ItemId <= 0 || string.IsNullOrWhiteSpace(line.ItemCode) ||
                line.Quantity <= 0 || decimal.Round(line.Quantity, 4) != line.Quantity)
                throw new StockTransferException(
                    "INV-TRF-001",
                    $"Enter a valid positive quantity (up to four decimals) for '{line.ItemCode}'.");
            if (!itemIds.Add(line.ItemId))
                throw new StockTransferException(
                    "INV-TRF-001",
                    $"Item '{line.ItemCode}' appears more than once.");
        }

        MatRepo.EnsureSchema();
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new StockTransferException("INV-TRF-002", "No connection to the current company database.");

        try
        {
            using DbConnection connection = DatabaseRuntime.IsPostgreSql()
                ? new GuardedPgConnection(connectionString)
                : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
            connection.Open();
            using DbTransaction tx = DatabaseRuntime.IsPostgreSql()
                ? connection.BeginTransaction(System.Data.IsolationLevel.Serializable)
                : connection.BeginTransaction();

            // A durable receipt takes precedence over current warehouse
            // activation state: the stock transaction has already committed.
            if (!string.IsNullOrWhiteSpace(operationKey)
                && TryReadCompletedOperation(connection, tx, company, operationKey, "StockTransfer",
                    out var completedDocumentNo, out _))
                return completedDocumentNo;
            EnsurePeriodOpenForStock(connection, tx, transferDate);
            EnsureWarehouseIsActive(connection, tx, company, sourceWarehouseId);
            EnsureWarehouseIsActive(connection, tx, company, targetWarehouseId);

            var documentNo = string.Create(
                CultureInfo.InvariantCulture,
                $"TRF-{transferDate:yyyyMMdd}-{Guid.NewGuid():N}");
            var movementDate = transferDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            foreach (var line in lines)
            {
                _ = EnsureItemExists(
                    connection, tx, company, line.ItemId, line.ItemCode);

                var source = ReadBalance(
                    connection, tx, company, sourceWarehouseId, line.ItemId);
                if (source is null || source.Value.Quantity < line.Quantity)
                    throw new StockTransferException(
                        "INV-TRF-004",
                        $"Insufficient stock for item '{line.ItemCode}'.");

                // Valuation (Step 6, Phase B 053): both legs go through
                // the ONE engine. Out at the source's method rate; in at
                // the EXACT same value (ReceiptCostAmount), so a transfer
                // never creates or destroys stock value, and FIFO layers
                // move with the stock at identical rates.
                var outbound = StockValuationEngine.Apply(connection, tx, ProviderName,
                    new StockMovementRequest(
                        company, sourceWarehouseId, line.ItemId, movementDate,
                        "TRANSFER_OUT", documentNo,
                        QtyIn: 0m, QtyOut: line.Quantity,
                        Note: $"{reason.Trim()} → {targetWarehouseId.ToString(CultureInfo.InvariantCulture)}",
                        BatchAllocations: line.BatchAllocations,
                        Serials: line.Serials,
                        AllowExpiredBatchIssue: line.AllowExpiredBatchIssue,
                        Actor: AppState.CurrentUser?.Username));
                // Batch/serial (054): the in-leg re-creates the out-leg's
                // allocations at the destination (SourceMovementId), so
                // batches keep their identity and serials keep their
                // numbers across the transfer.
                StockValuationEngine.Apply(connection, tx, ProviderName,
                    new StockMovementRequest(
                        company, targetWarehouseId, line.ItemId, movementDate,
                        "TRANSFER_IN", documentNo,
                        QtyIn: line.Quantity, QtyOut: 0m,
                        ReceiptCostAmount: -outbound.CostAmount,
                        Note: $"{reason.Trim()} ← {sourceWarehouseId.ToString(CultureInfo.InvariantCulture)}",
                        SourceMovementId: outbound.MovementId,
                        Actor: AppState.CurrentUser?.Username));
            }

            if (!string.IsNullOrWhiteSpace(operationKey))
                RecordCompletedOperation(connection, tx, company, operationKey, "StockTransfer",
                    documentNo, lines.Count * 2);

            tx.Commit();
            return documentNo;
        }
        catch (StockTransferException)
        {
            throw;
        }
        catch (AppError)
        {
            // Catalog errors (e.g. ACC-5021, posting into a closed period)
            // reach the caller unmasked — wrapping them in the generic
            // transfer failure would hide the catalog code and its
            // localized message from the user.
            throw;
        }
        catch (Exception ex)
        {
            throw new StockTransferException(
                "INV-TRF-005",
                "The item transfer failed and was rolled back.",
                ex);
        }
    }

    public static bool IsOperationCompleted(string operationKey, string expectedType)
    {
        if (string.IsNullOrWhiteSpace(operationKey))
            throw new ArgumentException("An operation key is required.", nameof(operationKey));
        if (string.IsNullOrWhiteSpace(expectedType))
            throw new ArgumentException("An operation type is required.", nameof(expectedType));

        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new InvalidOperationException("No current company is selected.");
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("No connection to the current company database.");

        using DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_type
            FROM stock_posting_operations
            WHERE company_id=$company AND operation_key=$key;
            """;
        Add(command, "$company", company);
        Add(command, "$key", operationKey);
        var value = command.ExecuteScalar();
        if (value is null or DBNull) return false;
        var actualType = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        if (!string.Equals(actualType, expectedType, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "The stock posting operation key is already registered for a different operation type.");
        return true;
    }

    private static bool TryReadCompletedOperation(
        DbConnection connection,
        DbTransaction tx,
        string company,
        string operationKey,
        string expectedType,
        out string documentNo,
        out int movementCount)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT operation_type, document_no, movement_count
            FROM stock_posting_operations
            WHERE company_id=$company AND operation_key=$key;
            """;
        Add(command, "$company", company);
        Add(command, "$key", operationKey);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            documentNo = string.Empty;
            movementCount = 0;
            return false;
        }

        var actualType = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
        if (!string.Equals(actualType, expectedType, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "The stock posting operation key is already registered for a different operation type.");

        documentNo = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
        movementCount = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
        return true;
    }

    private static void RecordCompletedOperation(
        DbConnection connection,
        DbTransaction tx,
        string company,
        string operationKey,
        string operationType,
        string documentNo,
        int movementCount)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO stock_posting_operations
                (company_id, operation_key, operation_type, document_no, movement_count, created_at)
            VALUES ($company, $key, $type, $documentNo, $count, CURRENT_TIMESTAMP);
            """;
        Add(command, "$company", company);
        Add(command, "$key", operationKey);
        Add(command, "$type", operationType);
        Add(command, "$documentNo", documentNo);
        Add(command, "$count", movementCount);
        command.ExecuteNonQuery();
    }

    private static (long BalanceId, decimal Quantity, decimal AverageCost, decimal LastCost)? ReadBalance(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long warehouseId,
        long itemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? """
              SELECT stock_balance_id, available_qty, average_cost, last_cost
              FROM item_stock_balances
              WHERE company_id=$c AND warehouse_id=$w AND item_id=$m AND is_deleted=FALSE
              LIMIT 1 FOR UPDATE;
              """
            : """
              SELECT stock_balance_id, available_qty, average_cost, last_cost
              FROM item_stock_balances
              WHERE company_id=$c AND warehouse_id=$w AND item_id=$m AND is_deleted=0
              LIMIT 1;
              """;
        Add(command, "$c", company);
        Add(command, "$w", warehouseId);
        Add(command, "$m", itemId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        return (
            Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
            Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
            reader.IsDBNull(2) ? 0 : Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
            reader.IsDBNull(3) ? 0 : Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture));
    }

    private static void EnsureWarehouseIsActive(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long warehouseId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        // warehouses flag columns are INTEGER on both providers.
        command.CommandText = """
              SELECT COUNT(1) FROM warehouses
              WHERE company_id=$c AND warehouse_id=$w
                AND is_deleted=0 AND is_active=1;
              """;
        Add(command, "$c", company);
        Add(command, "$w", warehouseId);
        if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException("The selected warehouse is unavailable or inactive.");
    }

    private static bool EnsureItemExists(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long itemId,
        string? itemCode = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        var postgres = DatabaseRuntime.IsPostgreSql();
        var stockable = postgres
            ? "is_deleted=FALSE AND is_stocked=TRUE AND is_service=FALSE AND LOWER(COALESCE(item_type, '')) NOT IN ('service', 'nonstock', 'non-stock', 'non_stock')"
            : "is_deleted=0 AND is_stocked=1 AND is_service=0 AND LOWER(COALESCE(item_type, '')) NOT IN ('service', 'nonstock', 'non-stock', 'non_stock')";
        var codeFilter = string.IsNullOrWhiteSpace(itemCode) ? "" : "AND code=$code";
        command.CommandText = $"""
            SELECT allow_negative FROM items
            WHERE company_id=$c AND item_id=$m AND {stockable}
              {codeFilter};
            """;
        Add(command, "$c", company);
        Add(command, "$m", itemId);
        if (!string.IsNullOrWhiteSpace(itemCode))
            Add(command, "$code", itemCode.Trim());
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(itemCode)
                    ? $"Item {itemId} is no longer available for stock."
                    : $"Item '{itemCode}' is no longer available for stock.");
        return Convert.ToBoolean(value, CultureInfo.InvariantCulture);
    }

    internal static bool TryGetStockableItem(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long itemId,
        string? itemCode,
        out bool allowNegative)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        var postgres = DatabaseRuntime.IsPostgreSql();
        var active = postgres ? "is_deleted=FALSE" : "is_deleted=0";
        var codeFilter = string.IsNullOrWhiteSpace(itemCode) ? "" : "AND code=$code";
        command.CommandText = $"""
            SELECT is_stocked, is_service, allow_negative, item_type
            FROM items
            WHERE company_id=$c AND item_id=$m AND {active}
              {codeFilter};
            """;
        Add(command, "$c", company);
        Add(command, "$m", itemId);
        if (!string.IsNullOrWhiteSpace(itemCode))
            Add(command, "$code", itemCode.Trim());

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException(
                $"Item '{itemCode ?? itemId.ToString(CultureInfo.InvariantCulture)}' does not exist in the current company.");

        // Service/non-stock rule (owner, 2026-11-17; NonStock type
        // 2026-12-23): a service or non-stock item must never move
        // stock. The card keeps the type and the flags in agreement,
        // but a legacy or imported row may carry the TYPE with
        // inconsistent flags — honor any of the three views here so
        // such a row still cannot post stock.
        var itemType = reader.IsDBNull(3) ? null : reader.GetValue(3)?.ToString();
        if (!ItemStockRule.IsStockable(
                Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture),
                itemType))
        {
            allowNegative = false;
            return false;
        }

        allowNegative = Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture);
        return true;
    }

    internal static long? ResolveItemId(DbConnection connection, DbTransaction tx, string company, string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? """
              SELECT item_id FROM items
              WHERE company_id=$c AND code=$code AND is_deleted=FALSE LIMIT 1;
              """
            : """
              SELECT item_id FROM items
              WHERE company_id=$c AND code=$code AND is_deleted=0 LIMIT 1;
              """;
        Add(cmd, "$c", company);
        Add(cmd, "$code", code.Trim());
        var v = cmd.ExecuteScalar();
        return v is null or DBNull ? null : Convert.ToInt64(v, CultureInfo.InvariantCulture);
    }

    private static long EnsureDefaultWarehouse(DbConnection connection, DbTransaction tx, string company)
    {
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                  SELECT warehouse_id FROM warehouses
                  WHERE company_id=$c AND is_deleted=0
                  ORDER BY warehouse_id LIMIT 1;
                  """;
            Add(cmd, "$c", company);
            var v = cmd.ExecuteScalar();
            if (v is not null and not DBNull)
                return Convert.ToInt64(v, CultureInfo.InvariantCulture);
        }

        using (var ins = connection.CreateCommand())
        {
            ins.Transaction = tx;
            if (DatabaseRuntime.IsPostgreSql())
            {
                ins.CommandText = """
                    INSERT INTO warehouses (company_id, warehouse_code, warehouse_name_ar, is_active)
                    VALUES ($c, 'MAIN', 'Main Warehouse', 1) RETURNING warehouse_id;
                    """;
            }
            else
            {
                ins.CommandText = """
                    INSERT INTO warehouses (company_id, warehouse_code, warehouse_name_ar, is_active)
                    VALUES ($c, 'MAIN', 'Main Warehouse', 1);
                    SELECT last_insert_rowid();
                    """;
            }
            Add(ins, "$c", company);
            return Convert.ToInt64(ins.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }

    public sealed class StockTransferException : InvalidOperationException
    {
        public string ErrorCode { get; }

        public StockTransferException(string errorCode, string message, Exception? innerException = null)
            : base(message, innerException)
        {
            ErrorCode = errorCode;
        }
    }
}
