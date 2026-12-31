using ShouTech.Domain;
// Manufacturing entities: BOM, operations, orders, planning, maintenance.
// Merged 2026-12-25 (architecture/file-budget stage): Bom.cs, MfgOps.cs, MfgOrder.cs, Planning.cs, MaintReport.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.

// ========== Bom.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>
/// A versioned bill of items (migration 058): the reusable recipe for
/// one finished item. Exactly one version per item is normally
/// flagged <see cref="Bom.IsDefault"/>; several versions may be active.
/// A component line may itself have a BOM — explosion expands multi-level
/// and refuses cycles with MFG-1001.
/// </summary>
public sealed class Bom
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ItemCode { get; set; } = string.Empty;
    public string? ItemName { get; set; }
    /// <summary>Version number within (company, item); starts at 1.</summary>
    public int Version { get; set; } = 1;
    public bool IsActive { get; set; } = true;
    public bool IsDefault { get; set; }
    /// <summary>Batch size: the quantity of finished item this BOM
    /// produces; line quantities are stated per this output quantity.</summary>
    public decimal OutputQty { get; set; } = 1m;
    public string OutputUnit { get; set; } = "PCS";
    public string? Notes { get; set; }
    public List<BomLine> Lines { get; set; } = new();
    /// <summary>Routing steps (migration 147): the operations that turn
    /// the components into the finished item, in step order.</summary>
    public List<BomOperation> Operations { get; set; } = new();

    /// <summary>Planned operation cost of one output batch at the work
    /// centers' current hourly rates (setup spread over the batch plus
    /// run minutes per unit).</summary>
    public decimal OperationBatchCost => Operations.Sum(o => o.PlannedCost(OutputQty, o.HourlyRate));

    /// <summary>Rolled standard cost of one output batch: component lines
    /// at their snapshot standard costs INCLUDING the scrap allowance
    /// (qty x (1 + scrap%) x standard unit cost — P1: scrap item is
    /// consumed and paid for, so excluding it understated every rolled
    /// standard) plus the planned operation cost.</summary>
    public decimal StandardBatchCost => Lines.Sum(l => decimal.Round(l.Qty * (1m + l.ScrapPct / 100m) * l.StandardUnitCost, 2)) + OperationBatchCost;

    /// <summary>Rolled standard cost per ONE finished unit (in the output
    /// unit): batch cost / output quantity.</summary>
    public decimal StandardUnitCost => OutputQty > 0
        ? decimal.Round(StandardBatchCost / OutputQty, 4, MidpointRounding.AwayFromZero)
        : 0m;
}

/// <summary>One component line of a BOM. Qty is expressed in the line's
/// own unit per <see cref="Bom.OutputQty"/> of finished output;
/// ScrapPct is the waste allowance explosion adds on top
/// (required = qty x (1 + scrap/100), ERPNext/Odoo pattern).</summary>
public sealed class BomLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BomId { get; set; }
    public int LineNo { get; set; }
    public string ComponentCode { get; set; } = string.Empty;
    public string? ComponentName { get; set; }
    public decimal Qty { get; set; }
    public string? UnitCode { get; set; }
    public decimal ScrapPct { get; set; }
    /// <summary>Per-line source warehouse (code or id text, the same
    /// convention as mfg_orders.warehouse_code); null = order default.</summary>
    public string? WarehouseCode { get; set; }
    /// <summary>Standard cost snapshot per line unit, taken from the
    /// valuation engine's current rate when the BOM is saved.</summary>
    public decimal StandardUnitCost { get; set; }
}

/// <summary>One LEAF requirement produced by BOM explosion: a component
/// with no (active) BOM of its own, with the fully multiplied quantity.
/// Qty is in the leaf line's display unit; BaseQty is the same quantity
/// in the item's base (first) unit — the unit stock is kept in.</summary>
public sealed record BomRequirement(
    string ItemCode,
    string? ItemName,
    decimal Qty,
    string? UnitCode,
    decimal BaseQty,
    decimal StandardUnitCost,
    string? WarehouseCode,
    int Level)
{
    /// <summary>Standard value of the requirement at the snapshot rate
    /// (per display unit).</summary>
    public decimal StandardAmount => decimal.Round(Qty * StandardUnitCost, 2);
}

/// <summary>The result of exploding one BOM for a requested output
/// quantity: leaf requirements aggregated per item + warehouse, and
/// the rolled standard cost of the whole explosion.</summary>
public sealed record BomExplosion(
    Guid BomId,
    string ItemCode,
    int BomVersion,
    decimal RequestedQty,
    IReadOnlyList<BomRequirement> Requirements)
{
    public decimal TotalStandardCost => Requirements.Sum(r => r.StandardAmount);
}

/// <summary>A item as the BOM / manufacturing pickers offer it:
/// code, display name, base (first) unit and current valuation rate.</summary>
public sealed record MfgItemOption(
    string Code, string? Name, string? BaseUnit, decimal CurrentCost, long ItemId);

/// <summary>A warehouse as the manufacturing pickers offer it.</summary>
public sealed record MfgWarehouseOption(long WarehouseId, string Code, string? Name);
}

// ========== MfgOps.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>
/// A work center (migration 147): the machine / bench / cell an
/// operation runs on, with the hourly rate that prices recorded time
/// into manufacturing cost. Code is unique per company.
/// </summary>
public sealed class WorkCenter
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Cost per hour of recorded time at this work center.</summary>
    public decimal HourlyRate { get; set; }
    public string? Notes { get; set; }
}

/// <summary>
/// One routing step on a BOM (migration 147): the operation sequence
/// that turns components into the finished item. Planned minutes
/// for an order = SetupMinutes + RunMinutesPerUnit x order quantity
/// (ERPNext/Odoo operation-time model, in ShouTech's own form).
/// </summary>
public sealed class BomOperation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BomId { get; set; }
    public int StepNo { get; set; }
    public Guid WorkCenterId { get; set; }
    /// <summary>Work-center code as entered/picked; the repository
    /// resolves it to <see cref="WorkCenterId"/> (MFG-1007 when the
    /// code is unknown for the company).</summary>
    public string WorkCenterCode { get; set; } = string.Empty;
    public string? WorkCenterName { get; set; }
    public string OperationName { get; set; } = string.Empty;
    public decimal SetupMinutes { get; set; }
    public decimal RunMinutesPerUnit { get; set; }
    /// <summary>The work center's current hourly rate, loaded with the
    /// operation (not stored on the operation row); prices the planned
    /// standard cost. Time entries snapshot the rate at record time.</summary>
    public decimal HourlyRate { get; set; }
    public string? Notes { get; set; }

    /// <summary>Planned minutes for a batch of <paramref name="qty"/>
    /// finished units.</summary>
    public decimal PlannedMinutes(decimal qty)
        => decimal.Round(SetupMinutes + RunMinutesPerUnit * qty, 2, MidpointRounding.AwayFromZero);

    /// <summary>Planned operation cost for a batch at the work
    /// center's hourly rate.</summary>
    public decimal PlannedCost(decimal qty, decimal hourlyRate)
        => decimal.Round(PlannedMinutes(qty) / 60m * hourlyRate, 2, MidpointRounding.AwayFromZero);
}

/// <summary>Job-card lifecycle statuses (migration 147).</summary>
public static class JobCardStatuses
{
    public const string Pending = "Pending";
    public const string InProgress = "InProgress";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> All =
        new[] { Pending, InProgress, Completed, Cancelled };
}

/// <summary>
/// One job card (migration 147): the executable unit of one routing
/// step on one manufacturing order. Generated at order Confirm from
/// the BOM routing; a step starts only when the previous step is
/// Completed; recorded time accumulates cost into the order's WIP.
/// </summary>
public sealed class JobCard
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    /// <summary>Display number of the parent order (report/list use).</summary>
    public int OrderDocNo { get; set; }
    public Guid? BomOperationId { get; set; }
    public int StepNo { get; set; }
    public Guid WorkCenterId { get; set; }
    public string WorkCenterCode { get; set; } = string.Empty;
    public string? WorkCenterName { get; set; }
    public string OperationName { get; set; } = string.Empty;
    public decimal PlannedQty { get; set; }
    public decimal CompletedQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal PlannedMinutes { get; set; }
    public decimal ActualMinutes { get; set; }
    public decimal OperationCost { get; set; }
    public string Status { get; set; } = JobCardStatuses.Pending;
    public string? StartedAt { get; set; }
    public string? CompletedAt { get; set; }
    public string? Notes { get; set; }

    /// <summary>Minutes variance: actual minus planned (positive =
    /// overran the routing estimate).</summary>
    public decimal MinutesVariance => decimal.Round(ActualMinutes - PlannedMinutes, 2);
}

/// <summary>One recorded time entry on a job card (migration 147).
/// CostAmount is priced at the work center's hourly rate at record
/// time and posted to WIP in the same transaction.</summary>
public sealed record JobTimeEntry(
    Guid Id, Guid JobCardId, string? EmployeeName, decimal Minutes,
    decimal CostAmount, string? JournalDocNo, string? Notes, string? CreatedBy);

/// <summary>The outcome of recording time on a job card: the money
/// that entered WIP and the GL document GlPosting created (null when
/// the entry priced to zero, e.g. a zero-rate work center).</summary>
public sealed record JobTimeResult(
    Guid JobCardId, decimal Minutes, decimal CostAmount,
    string? JournalDocNo, decimal OrderWipBalance);
}

// ========== MfgOrder.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>Manufacturing order lifecycle statuses (RS-8 + staged
/// workflow, migration 058). Legacy one-step orders move
/// Draft → Posted → Cancelled. Staged orders move
/// Draft → Confirmed → InProcess → Completed → Closed, with Cancelled
/// reachable from every pre-Closed stage. Both lifecycles share the
/// table, the valuation engine and GlPosting.</summary>
public static class MfgOrderStatuses
{
    public const string Draft = "Draft";
    public const string Confirmed = "Confirmed";
    public const string InProcess = "InProcess";
    public const string Completed = "Completed";
    public const string Closed = "Closed";
    public const string Posted = "Posted";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> All =
        new[] { Draft, Confirmed, InProcess, Completed, Closed, Posted, Cancelled };

    /// <summary>Statuses the staged workflow can act on (not legacy
    /// Posted, not terminal).</summary>
    public static bool IsStaged(string status)
        => status is Draft or Confirmed or InProcess or Completed;
}

/// <summary>Line kinds on a manufacturing order. RAW lines consume stock
/// on issue; BYPRODUCT lines are extra outputs received at Finish with a
/// cost share (ERPNext by-product model); SCRAP lines record scrapped
/// output at Finish (zero value, scrap warehouse); COST lines carry
/// labour / added-cost amounts absorbed like overhead.</summary>
public static class MfgLineKinds
{
    public const string Raw = "RAW";
    public const string Cost = "COST";
    public const string ByProduct = "BYPRODUCT";
    public const string Scrap = "SCRAP";

    public static readonly IReadOnlyList<string> All = new[] { Raw, Cost, ByProduct, Scrap };
}

/// <summary>
/// A manufacturing order: produces Qty of ItemCode by consuming its RAW lines.
/// TotalCost / UnitCost are computed at posting time from the actual line
/// amounts plus overhead; StandardUnitCost is the snapshot taken at save time
/// and feeds the variance reports.
/// </summary>
public sealed class MfgOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int DocNo { get; set; }
    public DateOnly DocDate { get; set; } = DateOnly.FromDateTime(AppClock.Today);
    public string ItemCode { get; set; } = string.Empty;
    public string? ItemName { get; set; }
    public decimal Qty { get; set; } = 1m;
    public string UnitCode { get; set; } = "PCS";
    public string? WarehouseCode { get; set; }
    public decimal OverheadAmount { get; set; }
    public decimal StandardUnitCost { get; set; }
    public decimal TotalCost { get; set; }
    public decimal UnitCost { get; set; }
    public string Status { get; set; } = MfgOrderStatuses.Draft;
    public string? Notes { get; set; }

    // ---- Staged workflow (migration 058) -------------------------------
    /// <summary>The BOM this order was built from (fetch/explode pins the
    /// version); null for ad-hoc orders typed by hand.</summary>
    public Guid? BomId { get; set; }
    public int? BomVersion { get; set; }
    public DateOnly? PlannedStartDate { get; set; }
    public DateOnly? PlannedEndDate { get; set; }
    /// <summary>Make-to-order link: the sales_documents doc_id + number
    /// of the sales order this production serves.</summary>
    public long? SalesOrderDocId { get; set; }
    public string? SalesOrderNo { get; set; }
    public string? CostCenter { get; set; }
    /// <summary>Project dimension (migration 225): projects.project_code
    /// this production serves; every staged GL leg carries it, so the
    /// order's WIP/cost lands in the project financials. Null = none.</summary>
    public string? ProjectCode { get; set; }
    /// <summary>Split warehouses (codes or id text, the mfg convention).
    /// Null falls back to <see cref="WarehouseCode"/> at posting time.</summary>
    public string? SourceWarehouseCode { get; set; }
    public string? WipWarehouseCode { get; set; }
    public string? TargetWarehouseCode { get; set; }
    public string? ScrapWarehouseCode { get; set; }
    /// <summary>Finished quantity actually received so far (header unit).</summary>
    public decimal ProducedQty { get; set; }
    /// <summary>Total cost accumulated into the order (issues at engine
    /// cost + absorbed overhead / COST lines).</summary>
    public decimal AccumulatedCost { get; set; }
    /// <summary>Cost still sitting in WIP for this order: accumulated
    /// minus the pool taken by finishes and the close settlement. The
    /// staged GL keeps the WIP account equal to this per order.</summary>
    public decimal WipBalance { get; set; }
    /// <summary>The WIP remainder settled to the variance account at
    /// Close (positive = extra cost expensed; negative = over-absorbed).</summary>
    public decimal VarianceAmount { get; set; }
    /// <summary>Informational standard variance at Close: actual finished
    /// value minus produced qty x standard unit cost.</summary>
    public decimal StandardVariance { get; set; }

    public List<MfgOrderLine> Lines { get; set; } = new();

    /// <summary>The effective source warehouse for issues.</summary>
    public string? EffectiveSourceWarehouse => SourceWarehouseCode ?? WarehouseCode;
    /// <summary>The effective target warehouse for finished receipts.</summary>
    public string? EffectiveTargetWarehouse => TargetWarehouseCode ?? WarehouseCode;
    /// <summary>The effective scrap warehouse for scrap receipts.</summary>
    public string? EffectiveScrapWarehouse => ScrapWarehouseCode ?? WarehouseCode;
}

/// <summary>One line of a manufacturing order. Qty is the REQUIRED
/// (planned) quantity in the line's unit for RAW lines, the planned
/// output for BYPRODUCT / SCRAP lines, and the cost basis quantity for
/// COST lines. ConsumedQty / ProducedQty track the staged actuals in
/// the same unit, so required-vs-actual is always visible.</summary>
public sealed class MfgOrderLine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    /// <summary>Stable display order (migration 058; fixes MFG-9).</summary>
    public int LineNo { get; set; }
    public string LineKind { get; set; } = MfgLineKinds.Raw;
    public string ItemCode { get; set; } = string.Empty;
    public string? ItemName { get; set; }
    public decimal Qty { get; set; }
    public string? UnitCode { get; set; }
    public decimal UnitCost { get; set; }
    public decimal StandardUnitCost { get; set; }
    public decimal Amount { get; set; }
    /// <summary>RAW: quantity actually issued so far (line unit).</summary>
    public decimal ConsumedQty { get; set; }
    /// <summary>BYPRODUCT / SCRAP: quantity actually received so far.</summary>
    public decimal ProducedQty { get; set; }
    /// <summary>Per-line source warehouse override; null = order source.</summary>
    public string? WarehouseCode { get; set; }
    /// <summary>BYPRODUCT only: share (0-100%) of the finish pool this
    /// by-product carries (ERPNext by-product cost allocation).</summary>
    public decimal CostSharePct { get; set; }
    /// <summary>BYPRODUCT only (migration 182): cost share already
    /// credited to this line across earlier partial finishes, so the
    /// share is allocated once over the order, never repeated.</summary>
    public decimal CreditedAmount { get; set; }

    /// <summary>RAW remaining to issue (line unit).</summary>
    public decimal RemainingToIssue => LineKind == MfgLineKinds.Raw ? Qty - ConsumedQty : 0m;
}

/// <summary>One issue instruction inside a staged Issue call: how much of
/// one RAW line to issue now (line unit). Lines not mentioned are not
/// issued in this call — partial issues are the norm.</summary>
public sealed record MfgIssueLine(Guid LineId, decimal Qty);

/// <summary>One return instruction inside a staged Return call: how much
/// of one issued RAW line goes back to stock (line unit). Returning more
/// than the line's consumed quantity is refused with MFG-1011.</summary>
public sealed record MfgReturnLine(Guid LineId, decimal Qty);

/// <summary>One receipt instruction inside a staged Finish call for a
/// BYPRODUCT or SCRAP line: how much of that line to receive now.</summary>
public sealed record MfgReceiptLine(Guid LineId, decimal Qty);

/// <summary>The outcome of one staged Issue / Finish / Close action:
/// the new order status, the money that moved, and the real GL document
/// number GlPosting created (null when the action moved no money).</summary>
public sealed record MfgStageResult(
    Guid OrderId, string Status, decimal Amount, string? JournalDocNo,
    decimal WipBalance, decimal ProducedQty);

/// <summary>One recorded staged action on an order (mfg_production_events).</summary>
public sealed record MfgProductionEvent(
    Guid Id, Guid OrderId, string EventType, string EventDate, int Seq,
    decimal Qty, decimal Amount, string? JournalDocNo, string? Notes, string? CreatedBy);
}

// ========== Planning.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>Planned-order lifecycle (migration 058, MRP-lite planning).</summary>
public static class PlannedOrderStatuses
{
    public const string Planned = "Planned";
    public const string Converted = "Converted";
    public const string Cancelled = "Cancelled";
    public static readonly IReadOnlyList<string> All = new[] { Planned, Converted, Cancelled };
}

/// <summary>Purchase-suggestion lifecycle (migration 058).</summary>
public static class PurchaseSuggestionStatuses
{
    public const string Suggested = "Suggested";
    public const string Converted = "Converted";
    public const string Cancelled = "Cancelled";
    public static readonly IReadOnlyList<string> All = new[] { Suggested, Converted, Cancelled };
}

/// <summary>One planning run (MRP-lite): demand from open sales orders and
/// reorder-point shortages, netted against stock and incoming purchase
/// orders, exploded through active BOMs.</summary>
public sealed class PlanningRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string RunDate { get; set; } = string.Empty;
    public string Status { get; set; } = "Completed";
    public string? Notes { get; set; }
    public List<PlannedOrder> PlannedOrders { get; set; } = new();
    public List<PurchaseSuggestion> Suggestions { get; set; } = new();
}

/// <summary>A planned production order: build Qty of a item that has
/// an active BOM. Converts into a real Draft manufacturing order whose
/// lines are the BOM explosion.</summary>
public sealed class PlannedOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string? ItemName { get; set; }
    public decimal Qty { get; set; }
    public string UnitCode { get; set; } = "PCS";
    public Guid? BomId { get; set; }
    public string? DueDate { get; set; }
    /// <summary>Why planning wants this built (SalesOrder / ReorderPoint /
    /// ComponentShortage), kept for the planning window's audit column.</summary>
    public string? Source { get; set; }
    public string Status { get; set; } = PlannedOrderStatuses.Planned;
    public Guid? ConvertedOrderId { get; set; }
}

/// <summary>A purchase suggestion for a leaf component: the net shortage
/// after stock and incoming purchase orders. Converts into a real Draft
/// purchase order through OrderDocumentRepository (the existing document
/// path — a commitment document with no GL/stock effects until posted
/// through the normal chain).</summary>
public sealed class PurchaseSuggestion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string? ItemName { get; set; }
    public decimal Qty { get; set; }
    public string? UnitCode { get; set; }
    public string? Source { get; set; }
    public string Status { get; set; } = PurchaseSuggestionStatuses.Suggested;
    public long? ConvertedDocId { get; set; }
    public string? ConvertedDocNo { get; set; }
}

/// <summary>One row of a feasibility answer (can we build X?): a leaf
/// requirement against availability. Feasibility reads the SAME
/// explosion planning uses, so the two can never disagree.</summary>
public sealed record FeasibilityRow(
    string ItemCode,
    string? ItemName,
    decimal RequiredBaseQty,
    decimal OnHandBaseQty,
    decimal IncomingBaseQty,
    string? UnitCode)
{
    public decimal ShortageBaseQty => Math.Max(0m, RequiredBaseQty - OnHandBaseQty - IncomingBaseQty);
    public bool IsAvailable => ShortageBaseQty <= 0m;
}

/// <summary>The feasibility answer for one finished item + quantity.</summary>
public sealed record FeasibilityResult(
    string ItemCode, decimal Qty, IReadOnlyList<FeasibilityRow> Rows)
{
    public bool CanBuild => Rows.All(r => r.IsAvailable);
}
}

// ========== MaintReport.cs ==========
namespace ShouTech.Domain.Entities
{
/// <summary>Immutable maintenance report snapshot stored in the active company database.</summary>
public sealed class MaintenanceReportRecord
{
    public long ReportNo { get; set; }
    public string RunAt { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int CheckCount { get; set; }
    public int PassedCount { get; set; }
    public int WarningCount { get; set; }
    public int FailedCount { get; set; }
    public string ReportJson { get; set; } = "{}";
}
}
