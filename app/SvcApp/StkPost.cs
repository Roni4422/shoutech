using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Threading;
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
/// Updates the material stock ledger and appends movement audit rows.
/// </summary>
public static class StkPost
{
    public sealed record StockTransferLine(
        long MaterialId,
        string MaterialCode,
        decimal Quantity);

    public sealed record StockCountLine(
        long MaterialId,
        string MaterialCode,
        decimal CountedQty,
        decimal UnitCost,
        // Batch/serial capture for tracked materials (Phase B 054):
        // a surplus receipt needs them exactly like any receipt; a
        // shortage without them allocates FEFO/FIFO in the engine.
        IReadOnlyList<BatchAllocationRequest>? BatchAllocations = null,
        IReadOnlyList<SerialSelection>? Serials = null);

    public sealed record MaterialHistoryMoveResult(
        int DocumentLines,
        int Movements,
        int RelatedRows,
        string FirstMovementDate,
        string LastMovementDate,
        int ReferencesBefore,
        int ReferencesAfter,
        string ReferenceSummary)
    {
        public int Total => DocumentLines + Movements + RelatedRows;
    }

    public sealed record MaterialHistoryMoveProgress(int Percent, string PhaseKey, int RowsAffected);

    public sealed class MaterialHistoryMoveException : InvalidOperationException
    {
        public string ErrorCode { get; }

        public MaterialHistoryMoveException(string errorCode, string message, Exception? innerException = null)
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
    private static void EnsurePeriodOpenForStock(DbConnection connection, DbTransaction tx, DateTime date)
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
        var companyId = value is Guid parsed
            ? parsed
            : Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
        GlPosting.EnsureOpenPeriodForDate(
            connection, tx, ProviderName, companyId, DateOnly.FromDateTime(date));
    }

    public static void ApplyDocument(DbConnection connection, DbTransaction tx, InvDoc doc)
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

        foreach (var line in doc.Lines)
        {
            if (line.Qty == 0) continue;
            var productId = line.MaterialId;
            if (productId is null or 0)
            {
                productId = ResolveMaterialId(connection, tx, company, line.MaterialCode);
                if (productId is null)
                    throw new InvalidOperationException(
                        $"Material '{line.MaterialCode}' does not exist in the current company.");
            }

            var warehouseId = line.WarehouseId ?? doc.WarehouseId ?? EnsureDefaultWarehouse(connection, tx, company);
            EnsureWarehouseIsActive(connection, tx, company, warehouseId);
            if (!TryGetStockableMaterial(
                    connection, tx, company, productId.Value, line.MaterialCode, out var allowNegative))
                continue;

            // Unit equivalence (owner definition, 2026-11-17): stock is kept in
            // the material's FIRST (base) unit. A line entered in another unit
            // moves base_qty = line_qty x equivalent(chosen unit), and its unit
            // price (quoted per chosen unit) is restated per base unit so the
            // movement's qty x unit_cost stays the line's value.
            var equivalent = ResolveUnitEquivalent(connection, tx, company, productId.Value, line.Unit);
            var baseQty = line.Qty * equivalent;
            var qtyIn = isOut ? 0m : baseQty;
            var qtyOut = isOut ? baseQty : 0m;
            var unitCost = equivalent == 1m
                ? line.UnitPrice
                : decimal.Round(line.UnitPrice / equivalent, 6, MidpointRounding.AwayFromZero);

            // Quality gate (Phase B 056): the material's QC profile
            // decides diversion (incoming), the outgoing check, and
            // whether a sale may draw from quarantine. A pre-056
            // database disables the gate (all-off profile).
            var qcProfile = QualityGate.LoadProfile(connection, tx, ProviderName, company, productId.Value);
            var actor = AppState.CurrentUser?.Username ?? string.Empty;
            var dateText = doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            // Outgoing gate (decision Q4): a delivery/sale of an
            // outgoing-required material needs an accepted outgoing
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
                        $"Insufficient stock for material '{line.MaterialCode}'.");
            }

            // Valuation (Step 6, Phase B 053): the ONE StockValuationEngine
            // writes the movement (with its valuation record), the balance
            // and the layer queue. Receipts enter at their actual cost
            // (unitCost above); issues are valued by the engine from the
            // balance/queue per the material's cost_method — the line's
            // selling price NEVER values an outbound movement again, and
            // a linked sales return re-enters at the original sale's
            // issue rate (sweep RC-1).
            decimal? linkedRate = null;
            string? originalDocNo = null;
            if (doc.Kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn)
            {
                originalDocNo = ResolveOriginalDocNo(connection, tx, doc);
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
            // (Service / non-stock materials already returned above
            // via TryGetStockableMaterial: they never move either.)
            if (qtyIn > 0 && doc.Kind == InvDocKind.SalesReturn && line.ReturnCondition == "Damaged")
                continue;

            // Incoming diversion (Phase B 056, decision Q2): a receipt
            // of a QC-required material lands in the QUARANTINE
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
    /// material's BASE unit — the conversion the dedicated engines
    /// (PostTransfer / PostCount) require, since they take base-unit
    /// quantities. Uses the exact rule <see cref="ApplyDocument"/>
    /// applies to invoice documents: base_qty = qty × equivalent(chosen
    /// unit), and the unit price (quoted per chosen unit) is restated
    /// per base unit so qty × cost keeps the line's value.
    /// </summary>
    public static (decimal BaseQty, decimal BaseUnitCost) ToBaseUnits(
        DbConnection connection, DbTransaction tx, long materialId, string? unit, decimal qty, decimal unitPrice)
    {
        var company = AppState.CurrentCompanyCode ?? string.Empty;
        var equivalent = ResolveUnitEquivalent(connection, tx, company, materialId, unit);
        var baseQty = qty * equivalent;
        var baseUnitCost = equivalent == 1m
            ? unitPrice
            : decimal.Round(unitPrice / equivalent, 6, MidpointRounding.AwayFromZero);
        return (baseQty, baseUnitCost);
    }

    private static string ProviderName => DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";

    private static decimal ReadAvailableQty(
        DbConnection connection, DbTransaction tx, string company, long warehouseId, long materialId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT available_qty FROM cls_stock_balances WHERE company_id=$c AND warehouse_id=$w AND material_id=$m AND is_deleted=FALSE LIMIT 1;"
            : "SELECT available_qty FROM cls_stock_balances WHERE company_id=$c AND warehouse_id=$w AND material_id=$m AND is_deleted=0 LIMIT 1;";
        Add(cmd, "$c", company);
        Add(cmd, "$w", warehouseId);
        Add(cmd, "$m", materialId);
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

    /// <summary>
    /// Resolves the equivalence of a document line's chosen unit relative to
    /// the material's first (base) unit, from the unit rows saved on the
    /// material card (units_json carries the complete list; the
    /// unit1..unit5 column pairs are the fallback for legacy rows).
    /// Rules: no unit chosen, the base unit itself, and legacy cards with
    /// no unit metadata retain the base-unit factor 1. Once unit metadata
    /// exists, unknown/free-typed units and non-positive factors are rejected.
    /// </summary>
    private static decimal ResolveUnitEquivalent(
        DbConnection connection, DbTransaction tx, string company, long materialId, string? unitName)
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
                FROM cls
                WHERE company_id=$c AND material_id=$m;
                """;
            Add(cmd, "$c", company);
            Add(cmd, "$m", materialId);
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
                    {
                        if (string.IsNullOrWhiteSpace(row.UnitName))
                            continue;

                        // The first configured unit is the base unit by
                        // definition. Its equivalent is always one, even
                        // when older records stored NULL or zero.
                        var factor = units.Count == 0 ? 1m : row.Factor ?? 0m;
                        units.Add((row.UnitName.Trim(), factor));
                    }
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
                    var factor = units.Count == 0
                        ? 1m
                        : reader.IsDBNull(i * 2 + 1)
                            ? 0m
                            : Convert.ToDecimal(reader.GetValue(i * 2 + 1), CultureInfo.InvariantCulture);
                    units.Add((name.Trim(), factor));
                }
            }
        }

        return UnitEquivalents.ResolveFactor(units, wanted);
    }

    /// <summary>One unit row as serialized into materials.units_json by the material card.</summary>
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

        var materialIds = new HashSet<long>();
        foreach (var line in lines)
        {
            if (line.MaterialId <= 0 || string.IsNullOrWhiteSpace(line.MaterialCode))
                throw new ArgumentException("Every stock count line must identify a material.", nameof(lines));
            if (line.CountedQty < 0)
                throw new ArgumentOutOfRangeException(nameof(lines), "Counted quantity cannot be negative.");
            if (line.UnitCost < 0)
                throw new ArgumentOutOfRangeException(nameof(lines), "Unit cost cannot be negative.");
            if (decimal.Round(line.UnitCost, 6) != line.UnitCost)
                throw new ArgumentOutOfRangeException(nameof(lines), "Unit cost supports up to six decimal places.");
            if (decimal.Round(line.CountedQty, 4) != line.CountedQty)
                throw new ArgumentOutOfRangeException(nameof(lines), "Counted quantity supports up to four decimal places.");
            if (!materialIds.Add(line.MaterialId))
                throw new ArgumentException($"Material '{line.MaterialCode}' appears more than once.", nameof(lines));
        }

        MatRepo.EnsureSchema();
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("No connection to the current company database.");

        using DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(connectionString)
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
            EnsureMaterialExists(connection, tx, company, line.MaterialId, line.MaterialCode);

            decimal currentQty;
            decimal currentCost;
            using (var read = connection.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = DatabaseRuntime.IsPostgreSql()
                    ? """
                      SELECT available_qty, average_cost
                      FROM cls_stock_balances
                      WHERE company_id=$c AND warehouse_id=$w AND material_id=$m AND is_deleted=FALSE
                      LIMIT 1
                      FOR UPDATE;
                      """
                    : """
                      SELECT available_qty, average_cost
                      FROM cls_stock_balances
                      WHERE company_id=$c AND warehouse_id=$w AND material_id=$m AND is_deleted=0
                      LIMIT 1;
                      """;
                Add(read, "$c", company);
                Add(read, "$w", warehouseId);
                Add(read, "$m", line.MaterialId);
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
                    company, warehouseId, line.MaterialId, date,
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

    public static MaterialHistoryMoveResult MoveMaterialHistory(
        long sourceMaterialId,
        long targetMaterialId,
        IProgress<MaterialHistoryMoveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        void Report(int percent, string phaseKey, int rowsAffected = 0)
            => progress?.Report(new MaterialHistoryMoveProgress(percent, phaseKey, rowsAffected));

        cancellationToken.ThrowIfCancellationRequested();
        Report(0, "Inventory.MaterialMovePhase.Starting");
        if (sourceMaterialId <= 0 || targetMaterialId <= 0 || sourceMaterialId == targetMaterialId)
            throw new MaterialHistoryMoveException("INV-MRG-001", "Choose two different valid materials.");

        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new MaterialHistoryMoveException("INV-MRG-002", "No current company is selected.");

        MatRepo.EnsureSchema();
        DocSchema.Ensure();
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new MaterialHistoryMoveException("INV-MRG-002", "No connection to the current company database.");

        try
        {
            using DbConnection connection = DatabaseRuntime.IsPostgreSql()
                ? new NpgsqlConnection(connectionString)
                : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
            connection.Open();
            Report(5, "Inventory.MaterialMovePhase.Connected", 0);

            using DbTransaction tx = connection.BeginTransaction(System.Data.IsolationLevel.Serializable);
            var materials = new Dictionary<long, MaterialIdentity>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = DatabaseRuntime.IsPostgreSql()
                    ? """
                      SELECT material_id, code, name,
                             unit1, unit1_factor, unit2, unit2_factor,
                             unit3, unit3_factor, unit4, unit4_factor,
                             unit5, unit5_factor, default_unit, purchase_unit, sales_unit, units_json,
                             cost_method, cost_currency, avg_cost, last_purchase_cost, last_purchase_date,
                             has_batch, has_serial, has_lot, has_expiry, is_stocked, is_service, item_type
                      FROM cls
                      WHERE company_id=$c AND is_deleted=FALSE AND material_id IN ($source, $target)
                      ORDER BY material_id
                      FOR UPDATE;
                      """
                    : """
                      SELECT material_id, code, name,
                             unit1, unit1_factor, unit2, unit2_factor,
                             unit3, unit3_factor, unit4, unit4_factor,
                             unit5, unit5_factor, default_unit, purchase_unit, sales_unit, units_json,
                             cost_method, cost_currency, avg_cost, last_purchase_cost, last_purchase_date,
                             has_batch, has_serial, has_lot, has_expiry, is_stocked, is_service, item_type
                      FROM cls
                      WHERE company_id=$c AND is_deleted=0 AND material_id IN ($source, $target)
                      ORDER BY material_id;
                      """;
                Add(command, "$c", company);
                Add(command, "$source", sourceMaterialId);
                Add(command, "$target", targetMaterialId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var material = new MaterialIdentity(
                        Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                        ReadUnitSignature(reader),
                        Convert.ToString(reader.GetValue(17), CultureInfo.InvariantCulture) ?? "WeightedAvg",
                        Convert.ToString(reader.GetValue(18), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToDecimal(reader.GetValue(19), CultureInfo.InvariantCulture),
                        Convert.ToDecimal(reader.GetValue(20), CultureInfo.InvariantCulture),
                        reader.IsDBNull(21) ? null : Convert.ToString(reader.GetValue(21), CultureInfo.InvariantCulture),
                        Convert.ToBoolean(reader.GetValue(22), CultureInfo.InvariantCulture),
                        Convert.ToBoolean(reader.GetValue(23), CultureInfo.InvariantCulture),
                        Convert.ToBoolean(reader.GetValue(24), CultureInfo.InvariantCulture),
                        Convert.ToBoolean(reader.GetValue(25), CultureInfo.InvariantCulture),
                        Convert.ToBoolean(reader.GetValue(26), CultureInfo.InvariantCulture),
                        Convert.ToBoolean(reader.GetValue(27), CultureInfo.InvariantCulture),
                        Convert.ToString(reader.GetValue(28), CultureInfo.InvariantCulture) ?? string.Empty);
                    materials[Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture)] = material;
                }
            }

            if (!materials.TryGetValue(sourceMaterialId, out var source) ||
                !materials.TryGetValue(targetMaterialId, out var target))
                throw new MaterialHistoryMoveException("INV-MRG-001", "Both materials must be active in the current company.");

            if (!string.Equals(source.UnitSignature, target.UnitSignature, StringComparison.Ordinal))
                throw new MaterialHistoryMoveException(
                    "INV-MRG-003",
                    "The materials have different unit definitions or conversion factors. Align all five units and their factors before moving history.");

            if (!string.Equals(source.CostMethod, target.CostMethod, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(source.CostCurrency, target.CostCurrency, StringComparison.OrdinalIgnoreCase))
                throw new MaterialHistoryMoveException(
                    "INV-MRG-008",
                    "The materials must use the same inventory valuation method and cost currency.");

            if (source.HasBatch != target.HasBatch ||
                source.HasSerial != target.HasSerial ||
                source.HasLot != target.HasLot ||
                source.HasExpiry != target.HasExpiry ||
                source.IsStocked != target.IsStocked ||
                source.IsService != target.IsService ||
                !string.Equals(source.ItemType, target.ItemType, StringComparison.OrdinalIgnoreCase))
                throw new MaterialHistoryMoveException(
                    "INV-MRG-009",
                    "The materials must have compatible stock tracking and material classifications.");

            Report(12, "Inventory.MaterialMovePhase.Units", 0);
            var movementRange = ReadMaterialMovementRange(
                connection, tx, company, sourceMaterialId);
            if (movementRange.First is null || movementRange.Last is null)
                throw new MaterialHistoryMoveException(
                    "INV-MRG-004",
                    "No dated material movement was found. The history transfer was not started.");

            var referenceTables = ReadMaterialReferenceTables(connection, tx)
                .Where(x => !string.Equals(x.Name, "cls", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var beforeCounts = CountMaterialReferences(
                connection, tx, company, sourceMaterialId, referenceTables);
            var codeReferenceCounts = CountMaterialCodeReferences(
                connection, tx, company, source.Code);
            var beforeTotal = beforeCounts.Values.Sum() + codeReferenceCounts.Values.Sum();
            if (beforeTotal == 0)
                throw new MaterialHistoryMoveException("INV-MRG-004", "No material history or linked records were found to move.");

            Report(18, "Inventory.MaterialMovePhase.Scope", 0);
            var documentLines = 0;
            foreach (var lineTable in new[] { "sales_document_lines", "purchase_document_lines" })
            {
                cancellationToken.ThrowIfCancellationRequested();
                var headerTable = lineTable == "sales_document_lines"
                    ? "sales_documents"
                    : "purchase_documents";
                using var command = connection.CreateCommand();
                command.Transaction = tx;
                command.CommandText = $"""
                    UPDATE "{lineTable}"
                    SET material_id=$target
                    WHERE material_id=$source
                      AND doc_id IN (
                          SELECT doc_id FROM "{headerTable}" WHERE company_id=$c);
                    """;
                Add(command, "$target", targetMaterialId);
                Add(command, "$source", sourceMaterialId);
                Add(command, "$c", company);
                documentLines += command.ExecuteNonQuery();
            }

            var movements = 0;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = """
                    UPDATE cls_stock_movements
                    SET material_id=$target
                    WHERE company_id=$c AND material_id=$source;
                    """;
                Add(command, "$target", targetMaterialId);
                Add(command, "$source", sourceMaterialId);
                Add(command, "$c", company);
                movements = command.ExecuteNonQuery();
            }

            var relatedRows = 0;
            var processedRows = documentLines + movements;
            Report(MaterialMoveProgressPercent(processedRows, beforeTotal), "Inventory.MaterialMovePhase.Sales", documentLines + movements);

            var transferableTables = referenceTables
                .Where(x => x.Name is not "cls_stock_balances"
                    and not "cls_stock_movements"
                    and not "stock_cost_layers"
                    and not "sales_document_lines"
                    and not "purchase_document_lines")
                .ToList();

            for (var index = 0; index < transferableTables.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var table = transferableTables[index];
                var scope = MaterialReferenceScope(table);
                using var command = connection.CreateCommand();
                command.Transaction = tx;
                command.CommandText = $"""
                    UPDATE "{table.Name}"
                    SET material_id=$target
                    WHERE material_id=$source AND {scope};
                    """;
                Add(command, "$target", targetMaterialId);
                Add(command, "$source", sourceMaterialId);
                Add(command, "$c", company);
                var changed = command.ExecuteNonQuery();
                relatedRows += changed;

                processedRows = documentLines + movements + relatedRows;
                Report(MaterialMoveProgressPercent(processedRows, beforeTotal), "Inventory.MaterialMovePhase.Related", changed);
            }

            // Finished goods use a distinct material FK on the order header.
            // The material-code snapshot is updated by the explicit reference map;
            // the historical finished-material name snapshot remains unchanged.
            using (var command = connection.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = """
                    UPDATE manufacturing_orders
                    SET finished_material_id=$target
                    WHERE company_id=$c AND finished_material_id=$source;
                    """;
                Add(command, "$target", targetMaterialId);
                Add(command, "$source", sourceMaterialId);
                Add(command, "$c", company);
                relatedRows += command.ExecuteNonQuery();
            }

            processedRows = documentLines + movements + relatedRows;
            Report(MaterialMoveProgressPercent(processedRows, beforeTotal), "Inventory.MaterialMovePhase.Related", 0);

            cancellationToken.ThrowIfCancellationRequested();
            var balanceProgressRows = 0;
            MoveMaterialBalances(
                connection, tx, company, sourceMaterialId, targetMaterialId,
                rows =>
                {
                    balanceProgressRows += rows;
                    Report(MaterialMoveProgressPercent(processedRows + balanceProgressRows, beforeTotal),
                        "Inventory.MaterialMovePhase.Balances", rows);
                });
            UpdateTargetMaterialCostSnapshots(
                connection, tx, company, targetMaterialId, source, target);
            relatedRows += balanceProgressRows;
            relatedRows += UpdateMaterialCodeReferences(
                connection, tx, company, source.Code, target.Code);
            processedRows = documentLines + movements + relatedRows;
            Report(MaterialMoveProgressPercent(processedRows, beforeTotal), "Inventory.MaterialMovePhase.Balances", 0);

            var afterTables = ReadMaterialReferenceTables(connection, tx)
                .Where(x => !string.Equals(x.Name, "cls", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var afterCounts = CountMaterialReferences(
                connection, tx, company, sourceMaterialId, afterTables);
            var afterCodeReferences = CountMaterialCodeReferences(
                connection, tx, company, source.Code);
            var residuals = afterCounts.Where(x => x.Value > 0)
                .Select(x => $"{x.Key}: {x.Value}")
                .Concat(afterCodeReferences.Where(x => x.Value > 0)
                    .Select(x => $"{x.Key}: {x.Value}"))
                .ToList();
            if (residuals.Count > 0)
            {
                var detail = string.Join(", ", residuals);
                throw new MaterialHistoryMoveException(
                    "INV-MRG-006",
                    $"The transfer was rolled back because source references remain: {detail}.");
            }

            var afterTotal = afterCounts.Values.Sum() + afterCodeReferences.Values.Sum();
            var referenceSummary = string.Join(", ",
                beforeCounts.Where(x => x.Value > 0).Select(x => $"{x.Key}={x.Value}")
                    .Concat(codeReferenceCounts.Where(x => x.Value > 0)
                        .Select(x => $"{x.Key}={x.Value}")));
            if (documentLines == 0 && movements == 0 && relatedRows == 0)
                throw new MaterialHistoryMoveException("INV-MRG-004", "No material history or linked records were found to move.");

            Report(94, "Inventory.MaterialMovePhase.Final", 0);
            tx.Commit();
            Report(100, "Inventory.MaterialMovePhase.Completed", 0);

            return new MaterialHistoryMoveResult(
                documentLines,
                movements,
                relatedRows,
                movementRange.First,
                movementRange.Last,
                beforeTotal,
                afterTotal,
                referenceSummary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (MaterialHistoryMoveException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new MaterialHistoryMoveException(
                "INV-MRG-005",
                "The material history move failed and was rolled back.",
                ex);
        }
    }

private static void UpdateTargetMaterialCostSnapshots(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long targetMaterialId,
        MaterialIdentity source,
        MaterialIdentity target)
    {
        decimal totalQuantity;
        decimal totalValue;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = $"""
                SELECT COALESCE(SUM(available_qty), 0),
                       COALESCE(SUM(CASE WHEN stock_value=0
                                         THEN available_qty * average_cost
                                         ELSE stock_value END), 0)
                FROM cls_stock_balances
                WHERE company_id=$c AND material_id=$target
                  AND is_deleted={(DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0")};
                """;
            Add(command, "$c", company);
            Add(command, "$target", targetMaterialId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
                throw new MaterialHistoryMoveException(
                    "INV-MRG-005",
                    "The target material balance could not be summarized after transfer.");
            totalQuantity = Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture);
            totalValue = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        }

        var averageCost = totalQuantity > 0m
            ? decimal.Round(totalValue / totalQuantity, 6, MidpointRounding.AwayFromZero)
            : target.AverageCost;
        var useSourcePurchase = IsLaterPurchaseDate(source.LastPurchaseDate, target.LastPurchaseDate);
        var lastPurchaseCost = useSourcePurchase ? source.LastPurchaseCost : target.LastPurchaseCost;
        var lastPurchaseDate = useSourcePurchase ? source.LastPurchaseDate : target.LastPurchaseDate;

        using var update = connection.CreateCommand();
        update.Transaction = tx;
        update.CommandText = """
            UPDATE cls
            SET avg_cost=$averageCost,
                last_purchase_cost=$lastPurchaseCost,
                last_purchase_date=$lastPurchaseDate
            WHERE company_id=$c AND material_id=$target;
            """;
        Add(update, "$averageCost", averageCost);
        Add(update, "$lastPurchaseCost", lastPurchaseCost);
        Add(update, "$lastPurchaseDate", (object?)lastPurchaseDate ?? DBNull.Value);
        Add(update, "$c", company);
        Add(update, "$target", targetMaterialId);
        if (update.ExecuteNonQuery() != 1)
            throw new MaterialHistoryMoveException(
                "INV-MRG-005",
                "The target material cost summary could not be updated.");
    }

    private static bool IsLaterPurchaseDate(string? sourceDate, string? targetDate)
    {
        if (string.IsNullOrWhiteSpace(sourceDate))
            return false;
        if (string.IsNullOrWhiteSpace(targetDate))
            return true;

        if (DateTime.TryParse(sourceDate, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var sourceValue) &&
            DateTime.TryParse(targetDate, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var targetValue))
            return sourceValue > targetValue;

        return string.CompareOrdinal(sourceDate, targetDate) > 0;
    }

    private static int MaterialMoveProgressPercent(int processedRows, int totalRows)
    {
        if (totalRows <= 0)
            return 18;
        var completed = Math.Clamp(processedRows, 0, totalRows);
        return 18 + (int)Math.Round(
            62d * completed / totalRows,
            MidpointRounding.AwayFromZero);
    }

    private static (string? First, string? Last) ReadMaterialMovementRange(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long materialId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT MIN(movement_date), MAX(movement_date)
            FROM (
                SELECT movement_date
                FROM cls_stock_movements
                WHERE company_id=$c AND material_id=$material
                UNION ALL
                SELECT h.doc_date
                FROM sales_document_lines l
                INNER JOIN sales_documents h ON h.doc_id=l.doc_id
                WHERE h.company_id=$c AND h.status='Posted' AND l.material_id=$material
                UNION ALL
                SELECT h.doc_date
                FROM purchase_document_lines l
                INNER JOIN purchase_documents h ON h.doc_id=l.doc_id
                WHERE h.company_id=$c AND h.status='Posted' AND l.material_id=$material
                UNION ALL
                SELECT order_date
                FROM manufacturing_orders
                WHERE company_id=$c AND status='Posted' AND finished_material_id=$material
                UNION ALL
                SELECT h.order_date
                FROM manufacturing_order_lines l
                INNER JOIN manufacturing_orders h ON h.order_id=l.order_id
                WHERE h.company_id=$c AND h.status='Posted' AND l.material_id=$material
            ) history_dates;
            """;
        Add(command, "$c", company);
        Add(command, "$material", materialId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return (null, null);
        var first = reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
        var last = reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
        return (first, last);
    }

    private static List<MaterialReferenceTable> ReadMaterialReferenceTables(
        DbConnection connection,
        DbTransaction tx)
    {
        var columnsByTable = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (DatabaseRuntime.IsPostgreSql())
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                SELECT table_name, column_name
                FROM information_schema.columns
                WHERE table_schema=current_schema()
                  AND column_name IN ('material_id', 'company_id')
                ORDER BY table_name, ordinal_position;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var table = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
                var column = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
                if (!columnsByTable.TryGetValue(table, out var columns))
                    columnsByTable[table] = columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                columns.Add(column);
            }
        }
        else
        {
            var tableNames = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = tx;
                command.CommandText = """
                    SELECT name FROM sqlite_master
                    WHERE type='table' AND name NOT LIKE 'sqlite_%'
                    ORDER BY name;
                    """;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    tableNames.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty);
            }

            foreach (var table in tableNames)
            {
                if (!IsSafeSqlIdentifier(table))
                    continue;
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var command = connection.CreateCommand();
                command.Transaction = tx;
                command.CommandText = $"PRAGMA table_info(\"{table}\");";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var column = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
                    if (column.Equals("material_id", StringComparison.OrdinalIgnoreCase) ||
                        column.Equals("company_id", StringComparison.OrdinalIgnoreCase))
                        columns.Add(column);
                }
                if (columns.Contains("material_id"))
                    columnsByTable[table] = columns;
            }
        }

        return columnsByTable
            .Where(x => x.Value.Contains("material_id"))
            .Select(x => new MaterialReferenceTable(
                x.Key,
                x.Value.Contains("company_id")))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Dictionary<string, int> CountMaterialReferences(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long materialId,
        IReadOnlyCollection<MaterialReferenceTable> tables)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables)
        {
            if (table.Name.Equals("cls", StringComparison.OrdinalIgnoreCase))
                continue;
            var scope = MaterialReferenceScope(table);
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            var activeBalanceFilter = table.Name.Equals("cls_stock_balances", StringComparison.OrdinalIgnoreCase)
                ? (DatabaseRuntime.IsPostgreSql() ? " AND is_deleted=FALSE" : " AND is_deleted=0")
                : string.Empty;
            command.CommandText = $"""
                SELECT COUNT(*) FROM "{table.Name}"
                WHERE material_id=$source AND {scope}{activeBalanceFilter};
                """;
            Add(command, "$source", materialId);
            Add(command, "$c", company);
            counts[table.Name] = Convert.ToInt32(
                command.ExecuteScalar() ?? 0,
                CultureInfo.InvariantCulture);
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = """
                SELECT COUNT(*) FROM manufacturing_orders
                WHERE company_id=$c AND finished_material_id=$source;
                """;
            Add(command, "$source", materialId);
            Add(command, "$c", company);
            counts["manufacturing_orders.finished_material_id"] = Convert.ToInt32(
                command.ExecuteScalar() ?? 0,
                CultureInfo.InvariantCulture);
        }

        return counts;
    }

    private static readonly MaterialCodeReferenceColumn[] MaterialCodeReferenceColumns =
    {
        // These legacy text columns store material codes, not Class IDs.
        // All numeric material references use material_id; cls_id is never used.
        new("cls", "bonus_item_code", true),
        new("customer_prices", "cls_code", true),
        new("mfg_boms", "cls_code", true),
        new("mfg_planned_orders", "cls_code", true),
        new("mfg_purchase_suggestions", "cls_code", true),
        new("itm_grp_promo_rule", "gift_cls_code", true),
        new("stock_reservations", "cls_code", true),
        new("crm_opportunity_items", "cls_code", true),
        new("sales_picking_lines", "cls_code", false),
        new("pos_held_bill_lines", "cls_code", false),
        new("pos_cart_draft_lines", "cls_code", false),
        new("spr_price_overrides", "cls_code", true),
        new("sct_contract_lines", "cls_code", true),
        new("swa_warranties", "cls_code", true),
        new("manufacturing_orders", "finished_cls_code", true),
        new("manufacturing_order_lines", "cls_code", true)
    };

    private static Dictionary<string, int> CountMaterialCodeReferences(
        DbConnection connection,
        DbTransaction tx,
        string company,
        string materialCode)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in MaterialCodeReferenceColumns)
        {
            var scope = MaterialReferenceScope(
                new MaterialReferenceTable(reference.Table, reference.HasCompanyId));
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = $"""
                SELECT COUNT(*) FROM "{reference.Table}"
                WHERE "{reference.Column}"=$sourceCode AND {scope};
                """;
            Add(command, "$c", company);
            Add(command, "$sourceCode", materialCode);
            counts[$"{reference.Table}.{reference.Column}"] = Convert.ToInt32(
                command.ExecuteScalar() ?? 0,
                CultureInfo.InvariantCulture);
        }
        return counts;
    }

    private static int UpdateMaterialCodeReferences(
        DbConnection connection,
        DbTransaction tx,
        string company,
        string sourceCode,
        string targetCode)
    {
        var updated = 0;
        foreach (var reference in MaterialCodeReferenceColumns)
        {
            var scope = MaterialReferenceScope(
                new MaterialReferenceTable(reference.Table, reference.HasCompanyId));
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = $"""
                UPDATE "{reference.Table}"
                SET "{reference.Column}"=$targetCode
                WHERE "{reference.Column}"=$sourceCode AND {scope};
                """;
            Add(command, "$targetCode", targetCode);
            Add(command, "$sourceCode", sourceCode);
            Add(command, "$c", company);
            updated += command.ExecuteNonQuery();
        }
        return updated;
    }

    private static string MaterialReferenceScope(MaterialReferenceTable table)
    {
        if (table.Name.Equals("stock_reservations", StringComparison.OrdinalIgnoreCase))
            return "company_code=$c";
        if (table.HasCompanyId)
            return "company_id=$c";

        return table.Name switch
        {
            "sales_document_lines" =>
                "EXISTS (SELECT 1 FROM sales_documents h WHERE h.doc_id=sales_document_lines.doc_id AND h.company_id=$c)",
            "purchase_document_lines" =>
                "EXISTS (SELECT 1 FROM purchase_documents h WHERE h.doc_id=purchase_document_lines.doc_id AND h.company_id=$c)",
            "sales_picking_lines" =>
                "EXISTS (SELECT 1 FROM sales_picking p WHERE p.picking_id=sales_picking_lines.picking_id AND p.company_id=$c)",
            "pos_held_bill_lines" =>
                "EXISTS (SELECT 1 FROM pos_held_bills h WHERE h.id=pos_held_bill_lines.held_id AND h.company_id=$c)",
            "pos_cart_draft_lines" =>
                "EXISTS (SELECT 1 FROM pos_cart_drafts d WHERE d.id=pos_cart_draft_lines.draft_id AND d.company_id=$c)",
            "crm_opportunity_items" =>
                "company_id=$c",
            _ => throw new MaterialHistoryMoveException(
                "INV-MRG-007",
                $"Cannot safely scope material references in table '{table.Name}' to the current company.")
        };
    }

    private static bool IsSafeSqlIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !(char.IsLetter(value[0]) || value[0] == '_'))
            return false;
        return value.All(ch => char.IsLetterOrDigit(ch) || ch == '_');
    }

    private sealed record MaterialReferenceTable(string Name, bool HasCompanyId);
    private sealed record MaterialCodeReferenceColumn(string Table, string Column, bool HasCompanyId);
    
    private static void MoveMaterialBalances(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long sourceMaterialId,
        long targetMaterialId,
        Action<int>? balanceProgress = null)
    {
        var balances = new Dictionary<(long WarehouseId, long MaterialId), MaterialBalance>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = DatabaseRuntime.IsPostgreSql()
                ? """
                  SELECT stock_balance_id, warehouse_id, material_id, available_qty, reserved_qty,
                         average_cost, last_cost, is_deleted, stock_value
                  FROM cls_stock_balances
                  WHERE company_id=$c AND material_id IN ($source, $target)
                  FOR UPDATE;
                  """
                : """
                  SELECT stock_balance_id, warehouse_id, material_id, available_qty, reserved_qty,
                         average_cost, last_cost, is_deleted, stock_value
                  FROM cls_stock_balances
                  WHERE company_id=$c AND material_id IN ($source, $target);
                  """;
            Add(command, "$c", company);
            Add(command, "$source", sourceMaterialId);
            Add(command, "$target", targetMaterialId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var balance = new MaterialBalance
                {
                    Id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    WarehouseId = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    MaterialId = Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Available = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Reserved = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    AverageCost = Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    LastCost = Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                    IsDeleted = Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture),
                    StockValue = reader.IsDBNull(8) ? 0m : Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture)
                };
                balances[(balance.WarehouseId, balance.MaterialId)] = balance;
            }
        }

        // Step 6: the FIFO/LIFO layer queue follows the material, like
        // the movements above — otherwise the target material would
        // inherit balances whose layers still belong to the source.
        using (var layers = connection.CreateCommand())
        {
            layers.Transaction = tx;
            layers.CommandText = """
                UPDATE stock_cost_layers
                SET material_id=$target
                WHERE company_id=$c AND material_id=$source;
                """;
            Add(layers, "$target", targetMaterialId);
            Add(layers, "$source", sourceMaterialId);
            Add(layers, "$c", company);
            var changedLayers = layers.ExecuteNonQuery();
            balanceProgress?.Invoke(changedLayers);
        }

        var sourceBalances = balances.Values
            .Where(x => x.MaterialId == sourceMaterialId && !x.IsDeleted)
            .ToList();
        foreach (var sourceBalance in sourceBalances)
        {
            balances.TryGetValue((sourceBalance.WarehouseId, targetMaterialId), out var targetBalance);
            var targetActive = targetBalance is not null && !targetBalance.IsDeleted;
            var available = sourceBalance.Available + (targetActive ? targetBalance!.Available : 0m);
            var reserved = sourceBalance.Reserved + (targetActive ? targetBalance!.Reserved : 0m);
            // Preserve the engine-maintained value when present. Older
            // balance rows may predate stock_value and contain zero there;
            // recover their carrying value from quantity and average cost.
            var sourceValue = sourceBalance.StockValue != 0m || sourceBalance.Available == 0m
                ? sourceBalance.StockValue
                : sourceBalance.Available * sourceBalance.AverageCost;
            var targetValue = !targetActive
                ? 0m
                : targetBalance!.StockValue != 0m || targetBalance.Available == 0m
                    ? targetBalance.StockValue
                    : targetBalance.Available * targetBalance.AverageCost;
            var value = sourceValue + targetValue;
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
                    INSERT INTO cls_stock_balances
                    (company_id, warehouse_id, material_id, available_qty, reserved_qty,
                     average_cost, last_cost, stock_value, last_updated, is_deleted)
                    VALUES ($c, $w, $target, $available, $reserved, $average, $last, $value, {now},
                            {(DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0")});
                    """;
                Add(insert, "$c", company);
                Add(insert, "$w", sourceBalance.WarehouseId);
                Add(insert, "$target", targetMaterialId);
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
                    UPDATE cls_stock_balances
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
                UPDATE cls_stock_balances
                SET available_qty=0, reserved_qty=0, stock_value=0, last_updated={now},
                    is_deleted={(DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1")}
                WHERE stock_balance_id=$id;
                """;
            Add(clearSource, "$id", sourceBalance.Id);
            clearSource.ExecuteNonQuery();
            balanceProgress?.Invoke(1);
        }
    }

    private sealed class MaterialBalance
    {
        public long Id { get; init; }
        public long WarehouseId { get; init; }
        public long MaterialId { get; init; }
        public decimal Available { get; init; }
        public decimal Reserved { get; init; }
        public decimal AverageCost { get; init; }
        public decimal LastCost { get; init; }
        public bool IsDeleted { get; init; }
        public decimal StockValue { get; init; }
    }

    private sealed record MaterialIdentity(
        string Code,
        string Name,
        string UnitSignature,
        string CostMethod,
        string CostCurrency,
        decimal AverageCost,
        decimal LastPurchaseCost,
        string? LastPurchaseDate,
        bool HasBatch,
        bool HasSerial,
        bool HasLot,
        bool HasExpiry,
        bool IsStocked,
        bool IsService,
        string ItemType);

    private static string ReadUnitSignature(DbDataReader reader)
    {
        var units = new List<string>();
        for (var index = 3; index <= 11; index += 2)
        {
            var unit = Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
            if (unit.Length == 0)
                continue;
            var factor = reader.IsDBNull(index + 1)
                ? 1m
                : Convert.ToDecimal(reader.GetValue(index + 1), CultureInfo.InvariantCulture);
            units.Add($"{unit.ToUpperInvariant()}={factor.ToString("G29", CultureInfo.InvariantCulture)}");
        }

        units.Sort(StringComparer.Ordinal);
        var defaults = new[]
        {
            Convert.ToString(reader.GetValue(13), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty,
            Convert.ToString(reader.GetValue(14), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty,
            Convert.ToString(reader.GetValue(15), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty
        };
        var extendedUnits = Convert.ToString(reader.GetValue(16), CultureInfo.InvariantCulture) ?? "[]";
        return string.Join("|", units) + "::" +
               string.Join("|", defaults.Select(x => x.ToUpperInvariant())) +
               "::" + extendedUnits.Trim();
    }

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
            throw new StockTransferException("INV-TRF-001", "Add at least one material quantity to transfer.");

        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new StockTransferException("INV-TRF-002", "No current company is selected.");

        var materialIds = new HashSet<long>();
        foreach (var line in lines)
        {
            if (line.MaterialId <= 0 || string.IsNullOrWhiteSpace(line.MaterialCode) ||
                line.Quantity <= 0 || decimal.Round(line.Quantity, 4) != line.Quantity)
                throw new StockTransferException(
                    "INV-TRF-001",
                    $"Enter a valid positive quantity (up to four decimals) for '{line.MaterialCode}'.");
            if (!materialIds.Add(line.MaterialId))
                throw new StockTransferException(
                    "INV-TRF-001",
                    $"Material '{line.MaterialCode}' appears more than once.");
        }

        MatRepo.EnsureSchema();
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new StockTransferException("INV-TRF-002", "No connection to the current company database.");

        try
        {
            using DbConnection connection = DatabaseRuntime.IsPostgreSql()
                ? new NpgsqlConnection(connectionString)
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
                _ = EnsureMaterialExists(
                    connection, tx, company, line.MaterialId, line.MaterialCode);

                var source = ReadBalance(
                    connection, tx, company, sourceWarehouseId, line.MaterialId);
                if (source is null || source.Value.Quantity < line.Quantity)
                    throw new StockTransferException(
                        "INV-TRF-004",
                        $"Insufficient stock for material '{line.MaterialCode}'.");

                // Valuation (Step 6, Phase B 053): both legs go through
                // the ONE engine. Out at the source's method rate; in at
                // the EXACT same value (ReceiptCostAmount), so a transfer
                // never creates or destroys stock value, and FIFO layers
                // move with the stock at identical rates.
                var outbound = StockValuationEngine.Apply(connection, tx, ProviderName,
                    new StockMovementRequest(
                        company, sourceWarehouseId, line.MaterialId, movementDate,
                        "TRANSFER_OUT", documentNo,
                        QtyIn: 0m, QtyOut: line.Quantity,
                        Note: $"{reason.Trim()} → {targetWarehouseId.ToString(CultureInfo.InvariantCulture)}",
                        Actor: AppState.CurrentUser?.Username));
                // Batch/serial (054): the in-leg re-creates the out-leg's
                // allocations at the destination (SourceMovementId), so
                // batches keep their identity and serials keep their
                // numbers across the transfer.
                StockValuationEngine.Apply(connection, tx, ProviderName,
                    new StockMovementRequest(
                        company, targetWarehouseId, line.MaterialId, movementDate,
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
                "The material transfer failed and was rolled back.",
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
            ? new NpgsqlConnection(connectionString)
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
        long materialId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? """
              SELECT stock_balance_id, available_qty, average_cost, last_cost
              FROM cls_stock_balances
              WHERE company_id=$c AND warehouse_id=$w AND material_id=$m AND is_deleted=FALSE
              LIMIT 1 FOR UPDATE;
              """
            : """
              SELECT stock_balance_id, available_qty, average_cost, last_cost
              FROM cls_stock_balances
              WHERE company_id=$c AND warehouse_id=$w AND material_id=$m AND is_deleted=0
              LIMIT 1;
              """;
        Add(command, "$c", company);
        Add(command, "$w", warehouseId);
        Add(command, "$m", materialId);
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
        command.CommandText = DatabaseRuntime.IsPostgreSql()
            ? """
              SELECT COUNT(1) FROM warehouses
              WHERE company_id=$c AND warehouse_id=$w
                AND is_deleted=FALSE AND is_active=TRUE;
              """
            : """
              SELECT COUNT(1) FROM warehouses
              WHERE company_id=$c AND warehouse_id=$w
                AND is_deleted=0 AND is_active=1;
              """;
        Add(command, "$c", company);
        Add(command, "$w", warehouseId);
        if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException("The selected warehouse is unavailable or inactive.");
    }

    private static bool EnsureMaterialExists(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long materialId,
        string? materialCode = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        var postgres = DatabaseRuntime.IsPostgreSql();
        var stockable = postgres
            ? "is_deleted=FALSE AND is_stocked=TRUE AND is_service=FALSE AND LOWER(COALESCE(item_type, '')) <> 'service'"
            : "is_deleted=0 AND is_stocked=1 AND is_service=0 AND LOWER(COALESCE(item_type, '')) <> 'service'";
        var codeFilter = string.IsNullOrWhiteSpace(materialCode) ? "" : "AND code=$code";
        command.CommandText = $"""
            SELECT allow_negative FROM cls
            WHERE company_id=$c AND material_id=$m AND {stockable}
              {codeFilter};
            """;
        Add(command, "$c", company);
        Add(command, "$m", materialId);
        if (!string.IsNullOrWhiteSpace(materialCode))
            Add(command, "$code", materialCode.Trim());
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(materialCode)
                    ? $"Material {materialId} is no longer available for stock."
                    : $"Material '{materialCode}' is no longer available for stock.");
        return Convert.ToBoolean(value, CultureInfo.InvariantCulture);
    }

    private static bool TryGetStockableMaterial(
        DbConnection connection,
        DbTransaction tx,
        string company,
        long materialId,
        string? materialCode,
        out bool allowNegative)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        var postgres = DatabaseRuntime.IsPostgreSql();
        var active = postgres ? "is_deleted=FALSE" : "is_deleted=0";
        var codeFilter = string.IsNullOrWhiteSpace(materialCode) ? "" : "AND code=$code";
        command.CommandText = $"""
            SELECT is_stocked, is_service, allow_negative, item_type
            FROM cls
            WHERE company_id=$c AND material_id=$m AND {active}
              {codeFilter};
            """;
        Add(command, "$c", company);
        Add(command, "$m", materialId);
        if (!string.IsNullOrWhiteSpace(materialCode))
            Add(command, "$code", materialCode.Trim());

        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException(
                $"Material '{materialCode ?? materialId.ToString(CultureInfo.InvariantCulture)}' does not exist in the current company.");

        // Service-material rule (owner, 2026-11-17): a service material is
        // non-stock and must never move stock. The card keeps the type and
        // the flags in agreement, but a legacy or imported row may carry
        // the Service TYPE with inconsistent flags — honor any of the
        // three views here so such a row still cannot post stock.
        var itemType = reader.IsDBNull(3) ? null : reader.GetValue(3)?.ToString();
        if (!Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture) ||
            Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture) ||
            string.Equals(itemType, "Service", StringComparison.OrdinalIgnoreCase))
        {
            allowNegative = false;
            return false;
        }

        allowNegative = Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture);
        return true;
    }

    private static long? ResolveMaterialId(DbConnection connection, DbTransaction tx, string company, string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? """
              SELECT material_id FROM cls
              WHERE company_id=$c AND code=$code AND is_deleted=FALSE LIMIT 1;
              """
            : """
              SELECT material_id FROM cls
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
            cmd.CommandText = DatabaseRuntime.IsPostgreSql()
                ? """
                  SELECT warehouse_id FROM warehouses
                  WHERE company_id=$c AND is_deleted=FALSE
                  ORDER BY warehouse_id LIMIT 1;
                  """
                : """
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
                    INSERT INTO warehouses (company_id, warehouse_code, warehouse_name, is_active)
                    VALUES ($c, 'MAIN', 'Main Warehouse', TRUE) RETURNING warehouse_id;
                    """;
            }
            else
            {
                ins.CommandText = """
                    INSERT INTO warehouses (company_id, warehouse_code, warehouse_name, is_active)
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
