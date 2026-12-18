namespace ShouTech.Domain.Entities;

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
