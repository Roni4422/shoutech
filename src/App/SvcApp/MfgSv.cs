// Manufacturing application services: BOM, operations, orders, planning, quality.
// Merged 2026-12-25 (architecture/file-budget stage): BomService.cs, MfgOpS.cs, MfgOdS.cs, PlnSv.cs, QltSv.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

// ========== BomService.cs ==========
namespace ShouTech.Application.Services
{
/// <summary>
/// BOM master service (migration 058): validation lives here; the
/// repository owns transactions, the standard-cost snapshot and the
/// cycle-safe explosion. A BOM is the reusable recipe the ribbon's
/// "Manufacturing templates" entry always promised (sweep MFG-6).
/// </summary>
public sealed class BomService
{
    private readonly IBomRepository _repository;
    private readonly Func<string, bool>? _hasPermission;
    public BomService(IBomRepository repository, Func<string, bool>? hasPermission = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasPermission = hasPermission;
    }

    // Service-layer RBAC (AssetService pattern): BOM create/update/delete
    // is gated here on MFG.BOM.MANAGE, not only in the window, so a direct
    // service caller cannot bypass the session permissions. The
    // composition root (AppHost) passes the session predicate.
    private void RequirePermission(string permission)
    {
        if (_hasPermission is not null && !_hasPermission(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{permission}' permission.", permission);
    }
    internal IBomRepository Repository => _repository;

    public Task<IReadOnlyList<Bom>> GetAllAsync(string companyId, bool includeInactive = false, CancellationToken cancellationToken = default)
        => _repository.GetAllAsync(RequireCompany(companyId), includeInactive, cancellationToken);

    public Task<Bom?> GetByIdAsync(string companyId, Guid bomId, CancellationToken cancellationToken = default)
    {
        if (bomId == Guid.Empty) throw new ArgumentException("BOM is required.", nameof(bomId));
        return _repository.GetByIdAsync(RequireCompany(companyId), bomId, cancellationToken);
    }

    public Task<Bom?> GetDefaultForItemAsync(string companyId, string itemCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(itemCode)) throw new ArgumentException("Item is required.", nameof(itemCode));
        return _repository.GetDefaultForItemAsync(RequireCompany(companyId), itemCode.Trim(), cancellationToken);
    }

    public async Task<Guid> SaveAsync(string companyId, Bom bom, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("MFG.BOM.MANAGE");
        RequireCompany(companyId);
        Validate(bom);
        await _repository.SaveAsync(companyId, bom, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        return bom.Id;
    }

    public Task DeleteAsync(string companyId, Guid bomId, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("MFG.BOM.MANAGE");
        if (bomId == Guid.Empty) throw new ArgumentException("BOM is required.", nameof(bomId));
        return _repository.SoftDeleteAsync(RequireCompany(companyId), bomId, RequireUser(userId), cancellationToken);
    }

    public Task<BomExplosion> ExplodeAsync(string companyId, Guid bomId, decimal outputQty, CancellationToken cancellationToken = default)
    {
        if (bomId == Guid.Empty) throw new ArgumentException("BOM is required.", nameof(bomId));
        if (outputQty <= 0) throw new InvalidOperationException("The output quantity must be greater than zero.");
        return _repository.ExplodeAsync(RequireCompany(companyId), bomId, outputQty, cancellationToken);
    }

    public Task<BomExplosion> ExplodeForItemAsync(string companyId, string itemCode, decimal outputQty, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(itemCode)) throw new ArgumentException("Item is required.", nameof(itemCode));
        if (outputQty <= 0) throw new InvalidOperationException("The output quantity must be greater than zero.");
        return _repository.ExplodeForItemAsync(RequireCompany(companyId), itemCode.Trim(), outputQty, cancellationToken);
    }

    public Task<IReadOnlyList<MfgItemOption>> GetItemOptionsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetItemOptionsAsync(RequireCompany(companyId), cancellationToken);

    public Task<IReadOnlyList<MfgWarehouseOption>> GetWarehouseOptionsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetWarehouseOptionsAsync(RequireCompany(companyId), cancellationToken);

    private static void Validate(Bom bom)
    {
        ArgumentNullException.ThrowIfNull(bom);
        if (string.IsNullOrWhiteSpace(bom.ItemCode))
            throw new InvalidOperationException("The finished item code is required.");
        if (bom.Version < 1)
            throw new InvalidOperationException("The BOM version must be at least 1.");
        if (bom.OutputQty <= 0)
            throw new InvalidOperationException("The BOM output quantity must be greater than zero.");
        if (bom.Lines is null || bom.Lines.Count == 0)
            throw new InvalidOperationException("A bill of items requires at least one component line.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in bom.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.ComponentCode))
                throw new InvalidOperationException("Every BOM line requires a component code.");
            if (!seen.Add(line.ComponentCode.Trim()))
                throw new InvalidOperationException($"Component '{line.ComponentCode}' appears more than once on this BOM.");
            if (line.Qty <= 0)
                throw new InvalidOperationException($"Line quantity for '{line.ComponentCode}' must be greater than zero.");
            if (line.ScrapPct is < 0 or >= 100)
                throw new InvalidOperationException($"Scrap percentage for '{line.ComponentCode}' must be between 0 and 100.");
            line.ComponentCode = line.ComponentCode.Trim();
        }
        bom.ItemCode = bom.ItemCode.Trim();
        if (string.IsNullOrWhiteSpace(bom.OutputUnit)) bom.OutputUnit = "PCS";
    }

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static string RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return userId;
    }
}
}

// ========== MfgOpS.cs ==========
namespace ShouTech.Application.Services
{
/// <summary>
/// Manufacturing operations service (migration 147): validation lives
/// here; the repository owns the transactional job-card execution and
/// the WIP cost posting for recorded time.
/// </summary>
public sealed class MfgOpsService
{
    private readonly IMfgOpsRepository _repository;
    private readonly Func<string, bool>? _hasPermission;
    public MfgOpsService(IMfgOpsRepository repository, Func<string, bool>? hasPermission = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasPermission = hasPermission;
    }

    // Service-layer RBAC (AssetService pattern): work-center maintenance
    // (MFG.WORKCENTER.MANAGE) and job-card execution
    // (MFG.JOBCARD.EXECUTE, which posts WIP cost) are gated here, not
    // only in the windows. AppHost passes the session predicate.
    private void RequirePermission(string permission)
    {
        if (_hasPermission is not null && !_hasPermission(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{permission}' permission.", permission);
    }
    internal IMfgOpsRepository Repository => _repository;

    public Task<IReadOnlyList<WorkCenter>> GetWorkCentersAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetWorkCentersAsync(RequireCompany(companyId), cancellationToken);

    public async Task<Guid> SaveWorkCenterAsync(string companyId, WorkCenter workCenter, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("MFG.WORKCENTER.MANAGE");
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(workCenter);
        if (string.IsNullOrWhiteSpace(workCenter.Code))
            throw new InvalidOperationException("The work center code is required.");
        if (string.IsNullOrWhiteSpace(workCenter.Name))
            throw new InvalidOperationException("The work center name is required.");
        if (workCenter.HourlyRate < 0)
            throw new InvalidOperationException("The work center hourly rate cannot be negative.");
        workCenter.Code = workCenter.Code.Trim();
        workCenter.Name = workCenter.Name.Trim();
        await _repository.SaveWorkCenterAsync(companyId, workCenter, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        return workCenter.Id;
    }

    public Task DeleteWorkCenterAsync(string companyId, Guid workCenterId, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("MFG.WORKCENTER.MANAGE");
        if (workCenterId == Guid.Empty) throw new ArgumentException("Work center is required.", nameof(workCenterId));
        return _repository.DeleteWorkCenterAsync(RequireCompany(companyId), workCenterId, RequireUser(userId), cancellationToken);
    }

    public Task<IReadOnlyList<JobCard>> GetJobCardsAsync(string companyId, Guid orderId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        return _repository.GetJobCardsAsync(RequireCompany(companyId), orderId, cancellationToken);
    }

    public Task<IReadOnlyList<MfgOrder>> GetJobCardOrdersAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetJobCardOrdersAsync(RequireCompany(companyId), cancellationToken);

    public Task<IReadOnlyList<JobCard>> GenerateJobCardsAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("MFG.JOBCARD.EXECUTE");
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        return _repository.GenerateJobCardsAsync(RequireCompany(companyId), orderId, RequireUser(userId), cancellationToken);
    }

    public Task StartJobCardAsync(string companyId, Guid jobCardId, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("MFG.JOBCARD.EXECUTE");
        if (jobCardId == Guid.Empty) throw new ArgumentException("Job card is required.", nameof(jobCardId));
        return _repository.StartJobCardAsync(RequireCompany(companyId), jobCardId, RequireUser(userId), cancellationToken);
    }

    public Task<JobTimeResult> RecordTimeAsync(string companyId, Guid jobCardId, decimal minutes, string? employeeName, string? notes, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("MFG.JOBCARD.EXECUTE");
        if (jobCardId == Guid.Empty) throw new ArgumentException("Job card is required.", nameof(jobCardId));
        if (minutes <= 0) throw new InvalidOperationException("Recorded minutes must be greater than zero.");
        return _repository.RecordTimeAsync(RequireCompany(companyId), jobCardId, minutes,
            string.IsNullOrWhiteSpace(employeeName) ? null : employeeName.Trim(),
            string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            RequireUser(userId), cancellationToken);
    }

    public Task CompleteJobCardAsync(string companyId, Guid jobCardId, decimal completedQty, decimal scrapQty, string userId, CancellationToken cancellationToken = default)
    {
        RequirePermission("MFG.JOBCARD.EXECUTE");
        if (jobCardId == Guid.Empty) throw new ArgumentException("Job card is required.", nameof(jobCardId));
        if (completedQty < 0 || scrapQty < 0)
            throw new InvalidOperationException("Completed and scrap quantities cannot be negative.");
        return _repository.CompleteJobCardAsync(RequireCompany(companyId), jobCardId, completedQty, scrapQty, RequireUser(userId), cancellationToken);
    }

    public Task<IReadOnlyList<JobTimeEntry>> GetTimeEntriesAsync(string companyId, Guid jobCardId, CancellationToken cancellationToken = default)
    {
        if (jobCardId == Guid.Empty) throw new ArgumentException("Job card is required.", nameof(jobCardId));
        return _repository.GetTimeEntriesAsync(RequireCompany(companyId), jobCardId, cancellationToken);
    }

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static string RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return userId;
    }
}
}

// ========== MfgOdS.cs ==========
namespace ShouTech.Application.Services
{
/// <summary>
/// Manufacturing orders service (RS-8): validation lives here; the
/// repository owns the transactional stock posting (consume RAW lines,
/// produce the finished item at the computed unit cost, snapshot the
/// standard unit cost for the variance reports).
/// </summary>
public sealed class MfgOrderService
{
    private readonly IMfgOrderRepository _repository;
    private readonly Func<string, bool>? _hasPermission;
    public MfgOrderService(IMfgOrderRepository repository, Func<string, bool>? hasPermission = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasPermission = hasPermission;
    }

    // Service-layer RBAC (AssetService pattern): posting / staged
    // execution moves stock and GL, cancellation reverses it — gated
    // here, not only in the windows.
    private void RequirePermission(string permission)
    {
        if (_hasPermission is not null && !_hasPermission(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{permission}' permission.", permission);
    }
    internal IMfgOrderRepository Repository => _repository;

    public Task<IReadOnlyList<MfgOrder>> GetAllAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetAllAsync(RequireCompany(companyId), cancellationToken);

    public Task<MfgOrder?> GetByDocNoAsync(string companyId, int docNo, CancellationToken cancellationToken = default)
    {
        if (docNo <= 0) throw new ArgumentException("Document number must be positive.", nameof(docNo));
        return _repository.GetByDocNoAsync(RequireCompany(companyId), docNo, cancellationToken);
    }

    public Task<int> GetNextDocNoAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetNextDocNoAsync(RequireCompany(companyId), cancellationToken);

    public async Task<Guid> SaveDraftAsync(string companyId, MfgOrder order, string userId, CancellationToken cancellationToken = default)
    {
        // Ordinary CRUD is gated too, not only posting/execution: a new
        // draft (no document number yet) needs ORDER.CREATE, editing an
        // existing draft needs ORDER.UPDATE.
        RequirePermission(order is { DocNo: > 0 } ? "MFG.ORDER.UPDATE" : "MFG.ORDER.CREATE");
        RequireCompany(companyId);
        Validate(order);
        await _repository.SaveDraftAsync(companyId, order, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        return order.Id;
    }

    public Task PostAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        RequirePermission("MFG.PRODUCTION.EXECUTE");
        return _repository.PostAsync(RequireCompany(companyId), orderId, RequireUser(userId), cancellationToken);
    }

    public Task CancelAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        RequirePermission("MFG.ORDER.CANCEL");
        return _repository.CancelAsync(RequireCompany(companyId), orderId, RequireUser(userId), cancellationToken);
    }

    // ---- Staged workflow (migration 058) --------------------------------
    public Task<MfgStageResult> ConfirmAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        RequirePermission("MFG.PRODUCTION.EXECUTE");
        return _repository.ConfirmAsync(RequireCompany(companyId), orderId, RequireUser(userId), cancellationToken);
    }

    public Task<MfgStageResult> IssueAsync(string companyId, Guid orderId, IReadOnlyList<MfgIssueLine> issues, string userId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        ArgumentNullException.ThrowIfNull(issues);
        foreach (var issue in issues)
            if (issue.Qty <= 0)
                throw new InvalidOperationException("Issue quantities must be greater than zero.");
        RequirePermission("MFG.PRODUCTION.EXECUTE");
        return _repository.IssueAsync(RequireCompany(companyId), orderId, issues, RequireUser(userId), cancellationToken);
    }

    public Task<MfgStageResult> ReturnAsync(string companyId, Guid orderId, IReadOnlyList<MfgReturnLine> returns, string userId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        ArgumentNullException.ThrowIfNull(returns);
        foreach (var line in returns)
            if (line.Qty <= 0)
                throw new InvalidOperationException("Return quantities must be greater than zero.");
        RequirePermission("MFG.PRODUCTION.EXECUTE");
        return _repository.ReturnAsync(RequireCompany(companyId), orderId, returns, RequireUser(userId), cancellationToken);
    }

    public Task<MfgStageResult> FinishAsync(string companyId, Guid orderId, decimal finishedQty, IReadOnlyList<MfgReceiptLine> receipts, string userId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        if (finishedQty <= 0) throw new InvalidOperationException("The finished quantity must be greater than zero.");
        RequirePermission("MFG.PRODUCTION.EXECUTE");
        return _repository.FinishAsync(RequireCompany(companyId), orderId, finishedQty,
            receipts ?? Array.Empty<MfgReceiptLine>(), RequireUser(userId), cancellationToken);
    }

    public Task<MfgStageResult> CloseAsync(string companyId, Guid orderId, string userId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        RequirePermission("MFG.PRODUCTION.EXECUTE");
        return _repository.CloseAsync(RequireCompany(companyId), orderId, RequireUser(userId), cancellationToken);
    }

    public Task<IReadOnlyList<MfgProductionEvent>> GetEventsAsync(string companyId, Guid orderId, CancellationToken cancellationToken = default)
    {
        if (orderId == Guid.Empty) throw new ArgumentException("Order is required.", nameof(orderId));
        return _repository.GetEventsAsync(RequireCompany(companyId), orderId, cancellationToken);
    }

    private static void Validate(MfgOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (string.IsNullOrWhiteSpace(order.ItemCode))
            throw new InvalidOperationException("The finished item code is required.");
        if (order.Qty <= 0)
            throw new InvalidOperationException("The produced quantity must be greater than zero.");
        if (order.OverheadAmount < 0)
            throw new InvalidOperationException("Overhead amount cannot be negative.");
        if (order.StandardUnitCost < 0)
            throw new InvalidOperationException("Standard unit cost cannot be negative.");
        if (order.Lines is null || order.Lines.Count == 0)
            throw new InvalidOperationException("A manufacturing order requires at least one raw-item line.");
        if (order.PlannedStartDate is { } start && order.PlannedEndDate is { } end && end < start)
            throw new InvalidOperationException("The planned end date cannot precede the planned start date.");
        foreach (var line in order.Lines)
        {
            if (!MfgLineKinds.All.Contains(line.LineKind))
                throw new InvalidOperationException($"Unknown manufacturing line kind '{line.LineKind}'.");
            if (string.IsNullOrWhiteSpace(line.ItemCode))
                throw new InvalidOperationException("Every manufacturing line requires a item code.");
            if (line.Qty <= 0)
                throw new InvalidOperationException($"Line quantity for '{line.ItemCode}' must be greater than zero.");
            if (line.UnitCost < 0 || line.StandardUnitCost < 0)
                throw new InvalidOperationException($"Line costs for '{line.ItemCode}' cannot be negative.");
            if (line.CostSharePct is < 0 or > 100)
                throw new InvalidOperationException($"Cost share for '{line.ItemCode}' must be between 0 and 100.");
            if (line.CostSharePct > 0 && line.LineKind != MfgLineKinds.ByProduct)
                throw new InvalidOperationException($"Only by-product lines carry a cost share ('{line.ItemCode}').");
            line.ItemCode = line.ItemCode.Trim();
        }
        if (order.Lines.Where(l => l.LineKind == MfgLineKinds.ByProduct).Sum(l => l.CostSharePct) > 100m)
            throw new InvalidOperationException("By-product cost shares cannot exceed 100% in total.");
        order.ItemCode = order.ItemCode.Trim();
        if (string.IsNullOrWhiteSpace(order.UnitCode)) order.UnitCode = "PCS";
    }

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static string RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return userId;
    }
}
}

// ========== PlnSv.cs ==========
namespace ShouTech.Application.Services
{
/// <summary>
/// MRP-lite planning service (migration 058): thin validation over
/// PlanningRepository. Feasibility answers from the SAME explosion the
/// planning run uses, so "can we build X?" and the plan can never
/// disagree.
/// </summary>
public sealed class PlanningService
{
    private readonly IPlanningRepository _repository;
    public PlanningService(IPlanningRepository repository)
        => _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    internal IPlanningRepository Repository => _repository;

    public Task<PlanningRun> RunPlanningAsync(string companyId, string userId, CancellationToken cancellationToken = default)
        => _repository.RunPlanningAsync(RequireCompany(companyId), RequireUser(userId), cancellationToken);

    public Task<IReadOnlyList<PlanningRun>> GetRunsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetRunsAsync(RequireCompany(companyId), cancellationToken);

    public Task<PlanningRun?> GetRunAsync(string companyId, Guid runId, CancellationToken cancellationToken = default)
    {
        if (runId == Guid.Empty) throw new ArgumentException("Planning run is required.", nameof(runId));
        return _repository.GetRunAsync(RequireCompany(companyId), runId, cancellationToken);
    }

    public Task<FeasibilityResult> CheckFeasibilityAsync(string companyId, string itemCode, decimal qty, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(itemCode)) throw new ArgumentException("Item is required.", nameof(itemCode));
        if (qty <= 0) throw new InvalidOperationException("The quantity must be greater than zero.");
        return _repository.CheckFeasibilityAsync(RequireCompany(companyId), itemCode.Trim(), qty, cancellationToken);
    }

    public Task<Guid> ConvertPlannedOrderAsync(string companyId, Guid plannedOrderId, string userId, CancellationToken cancellationToken = default)
    {
        if (plannedOrderId == Guid.Empty) throw new ArgumentException("Planned order is required.", nameof(plannedOrderId));
        return _repository.ConvertPlannedOrderAsync(RequireCompany(companyId), plannedOrderId, RequireUser(userId), cancellationToken);
    }

    public Task<(long DocId, string DocNo)> ConvertSuggestionAsync(string companyId, Guid suggestionId, string userId, CancellationToken cancellationToken = default)
    {
        if (suggestionId == Guid.Empty) throw new ArgumentException("Purchase suggestion is required.", nameof(suggestionId));
        return _repository.ConvertSuggestionAsync(RequireCompany(companyId), suggestionId, RequireUser(userId), cancellationToken);
    }

    public Task CancelPlannedOrderAsync(string companyId, Guid plannedOrderId, string userId, CancellationToken cancellationToken = default)
    {
        if (plannedOrderId == Guid.Empty) throw new ArgumentException("Planned order is required.", nameof(plannedOrderId));
        return _repository.CancelPlannedOrderAsync(RequireCompany(companyId), plannedOrderId, RequireUser(userId), cancellationToken);
    }

    public Task CancelSuggestionAsync(string companyId, Guid suggestionId, string userId, CancellationToken cancellationToken = default)
    {
        if (suggestionId == Guid.Empty) throw new ArgumentException("Purchase suggestion is required.", nameof(suggestionId));
        return _repository.CancelSuggestionAsync(RequireCompany(companyId), suggestionId, RequireUser(userId), cancellationToken);
    }

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static string RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return userId;
    }
}
}

// ========== QltSv.cs ==========
namespace ShouTech.Application.Services
{
/// <summary>
/// Quality application service (Phase B 056). All invariants are
/// validated here before the repository is touched (the repository and
/// the gate re-check company scope and state inside their transactions
/// as a second line of defence):
///   * parameters carry a code, a name, and a known kind; template
///     lines carry criteria that match their parameter's kind (a
///     numeric band for Numeric, an accepted value for Value, neither
///     for PassFail — formula criteria are deferred, decision Q3);
///   * an inspection's readings are at most 3 per line (v1 rule), and
///     a manual result that disagrees with the auto-evaluation is an
///     override and must be flagged as one;
///   * completion quantities are non-negative, and a rejected part
///     requires a disposition.
/// </summary>
public sealed class QualityService
{
    private readonly IQualityRepository _repository;

    public QualityService(IQualityRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    // ---- Gate mode ------------------------------------------------------
    public Task<string> GetGateModeAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetGateModeAsync(RequireCompany(companyId), cancellationToken);

    public Task SetGateModeAsync(string companyId, string gateMode, string userId, CancellationToken cancellationToken = default)
    {
        if (!QualityGateModes.All.Contains(gateMode))
            throw new InvalidOperationException($"Unknown QC gate mode '{gateMode}'.");
        return _repository.SetGateModeAsync(RequireCompany(companyId), gateMode, RequireUser(userId), cancellationToken);
    }

    // ---- Parameters / templates -------------------------------------------
    public Task<IReadOnlyList<QualityParameter>> GetParametersAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetParametersAsync(RequireCompany(companyId), cancellationToken);

    public async Task SaveParameterAsync(string companyId, QualityParameter parameter, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        if (string.IsNullOrWhiteSpace(parameter.Code))
            throw new InvalidOperationException("Parameter code is required.");
        if (string.IsNullOrWhiteSpace(parameter.NameEn) && string.IsNullOrWhiteSpace(parameter.NameAr))
            throw new InvalidOperationException("Parameter name is required.");
        if (!QualityParamTypes.All.Contains(parameter.ParamType))
            throw new InvalidOperationException($"Unknown parameter type '{parameter.ParamType}'.");
        parameter.Code = parameter.Code.Trim();
        await _repository.SaveParameterAsync(RequireCompany(companyId), parameter, RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteParameterAsync(string companyId, Guid parameterId, string userId, CancellationToken cancellationToken = default)
    {
        if (parameterId == Guid.Empty) throw new ArgumentException("Parameter is required.", nameof(parameterId));
        return _repository.SoftDeleteParameterAsync(RequireCompany(companyId), parameterId, RequireUser(userId), cancellationToken);
    }

    public Task<IReadOnlyList<QualityTemplate>> GetTemplatesAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetTemplatesAsync(RequireCompany(companyId), cancellationToken);

    public async Task SaveTemplateAsync(string companyId, QualityTemplate template, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (string.IsNullOrWhiteSpace(template.Code))
            throw new InvalidOperationException("Template code is required.");
        if (!QualityInspectionTypes.All.Contains(template.InspectionType))
            throw new InvalidOperationException($"Unknown inspection type '{template.InspectionType}'.");
        var parameters = await _repository.GetParametersAsync(RequireCompany(companyId), cancellationToken).ConfigureAwait(false);
        var byId = parameters.ToDictionary(p => p.Id);
        var seen = new HashSet<Guid>();
        foreach (var line in template.Lines)
        {
            if (!byId.TryGetValue(line.ParamId, out var parameter))
                throw new AppError(ErrorCodes.QualityTemplateInvalid,
                    $"Template '{template.Code}' references an unknown parameter.", template.Code);
            if (!seen.Add(line.ParamId))
                throw new AppError(ErrorCodes.QualityTemplateInvalid,
                    $"Template '{template.Code}' carries parameter '{parameter.Code}' twice.", template.Code, parameter.Code);
            switch (parameter.ParamType)
            {
                case QualityParamTypes.Numeric:
                    if (line.MinValue is null && line.MaxValue is null)
                        throw new AppError(ErrorCodes.QualityTemplateInvalid,
                            $"Numeric parameter '{parameter.Code}' needs a minimum, a maximum, or both.", parameter.Code);
                    if (line.MinValue is not null && line.MaxValue is not null && line.MinValue > line.MaxValue)
                        throw new AppError(ErrorCodes.QualityTemplateInvalid,
                            $"Parameter '{parameter.Code}' has a minimum above its maximum.", parameter.Code);
                    break;
                case QualityParamTypes.Value:
                    if (string.IsNullOrWhiteSpace(line.AcceptedValue))
                        throw new AppError(ErrorCodes.QualityTemplateInvalid,
                            $"Value parameter '{parameter.Code}' needs an accepted value.", parameter.Code);
                    break;
                default:
                    if (line.MinValue is not null || line.MaxValue is not null || !string.IsNullOrWhiteSpace(line.AcceptedValue))
                        throw new AppError(ErrorCodes.QualityTemplateInvalid,
                            $"Pass/fail parameter '{parameter.Code}' carries no acceptance criteria.", parameter.Code);
                    break;
            }
        }
        template.Code = template.Code.Trim();
        await _repository.SaveTemplateAsync(companyId, template, RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteTemplateAsync(string companyId, Guid templateId, string userId, CancellationToken cancellationToken = default)
    {
        if (templateId == Guid.Empty) throw new ArgumentException("Template is required.", nameof(templateId));
        return _repository.SoftDeleteTemplateAsync(RequireCompany(companyId), templateId, RequireUser(userId), cancellationToken);
    }

    public Task<IReadOnlyList<QualityItemOption>> GetItemOptionsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetItemOptionsAsync(RequireCompany(companyId), cancellationToken);

    public Task SetItemQualityAsync(string companyId, long itemId, bool qualityCheckRequired,
        bool outgoingRequired, Guid? templateInId, Guid? templateOutId, string userId,
        CancellationToken cancellationToken = default)
    {
        if (itemId <= 0) throw new ArgumentException("Item is required.", nameof(itemId));
        return _repository.SetItemQualityAsync(RequireCompany(companyId), itemId,
            qualityCheckRequired, outgoingRequired, templateInId, templateOutId, RequireUser(userId), cancellationToken);
    }

    // ---- Inspections -------------------------------------------------------
    public Task<IReadOnlyList<QualityInspection>> GetInspectionsAsync(string companyId, bool pendingOnly = false, CancellationToken cancellationToken = default)
        => _repository.GetInspectionsAsync(RequireCompany(companyId), pendingOnly, cancellationToken);

    public Task<QualityInspection?> GetInspectionAsync(string companyId, Guid inspectionId, CancellationToken cancellationToken = default)
    {
        if (inspectionId == Guid.Empty) throw new ArgumentException("Inspection is required.", nameof(inspectionId));
        return _repository.GetInspectionAsync(RequireCompany(companyId), inspectionId, cancellationToken);
    }

    public Task<Guid> CreateInspectionAsync(string companyId, QualityInspection inspection, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        if (!QualityInspectionTypes.All.Contains(inspection.InspectionType))
            throw new InvalidOperationException($"Unknown inspection type '{inspection.InspectionType}'.");
        if (inspection.ItemId <= 0)
            throw new InvalidOperationException("An inspection requires a item.");
        if (string.IsNullOrWhiteSpace(inspection.RefDocNo))
            throw new InvalidOperationException("An inspection requires a reference document number.");
        return _repository.CreateInspectionAsync(RequireCompany(companyId), inspection, RequireUser(userId), cancellationToken);
    }

    public async Task SaveResultsAsync(string companyId, QualityInspection inspection, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        foreach (var line in inspection.Lines)
        {
            if (line.Readings.Count > 3)
                throw new AppError(ErrorCodes.QualityInspectionStateInvalid,
                    $"Line '{line.ParamCode}' carries {line.Readings.Count} readings; at most 3 are supported.",
                    line.ParamCode);
            if (line.Readings.Select(r => r.ReadingNo).Distinct().Count() != line.Readings.Count
                || line.Readings.Any(r => r.ReadingNo is < 1 or > 3))
                throw new AppError(ErrorCodes.QualityInspectionStateInvalid,
                    $"Line '{line.ParamCode}' has duplicate or out-of-range reading numbers.", line.ParamCode);
            if (line.Result is not null && line.Result is not "Pass" and not "Fail")
                throw new AppError(ErrorCodes.QualityInspectionStateInvalid,
                    $"Line '{line.ParamCode}' has an unknown result '{line.Result}'.", line.ParamCode, line.Result);
        }
        await _repository.SaveResultsAsync(RequireCompany(companyId), inspection, RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    public Task<QualityCompletionResult> CompleteAsync(string companyId, Guid inspectionId,
        decimal acceptedQty, decimal rejectedQty, string? disposition,
        string inspector, string? notes, CancellationToken cancellationToken = default)
    {
        if (inspectionId == Guid.Empty) throw new ArgumentException("Inspection is required.", nameof(inspectionId));
        if (acceptedQty < 0 || rejectedQty < 0)
            throw new AppError(ErrorCodes.QualityInspectionQtyMismatch,
                "Accepted and rejected quantities cannot be negative.");
        if (rejectedQty > 0 && (string.IsNullOrWhiteSpace(disposition) || !QualityDispositions.All.Contains(disposition)))
            throw new AppError(ErrorCodes.QualityInspectionQtyMismatch,
                "A rejected quantity requires a valid disposition (ReturnToSupplier / Scrap / Rework / UseAsIs / Quarantine).");
        return _repository.CompleteAsync(RequireCompany(companyId), inspectionId,
            acceptedQty, rejectedQty, disposition, RequireUser(inspector), notes, cancellationToken);
    }

    public Task<IReadOnlyList<QualityInspection>> GetOverdueInspectionsAsync(string companyId, string asOfDate, CancellationToken cancellationToken = default)
        => _repository.GetOverdueInspectionsAsync(RequireCompany(companyId), asOfDate, cancellationToken);

    // ---- Alerts --------------------------------------------------------------
    public Task<IReadOnlyList<QualityAlert>> GetAlertsAsync(string companyId, bool openOnly = false, CancellationToken cancellationToken = default)
        => _repository.GetAlertsAsync(RequireCompany(companyId), openOnly, cancellationToken);

    public async Task SaveAlertAsync(string companyId, QualityAlert alert, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        if (!QualityAlertStatuses.All.Contains(alert.Status))
            throw new InvalidOperationException($"Unknown alert status '{alert.Status}'.");
        if (alert.Status == QualityAlertStatuses.Closed
            && (string.IsNullOrWhiteSpace(alert.RootCause) || string.IsNullOrWhiteSpace(alert.CorrectiveAction)))
            throw new InvalidOperationException(
                "A quality alert can only be closed with a root cause and a corrective action (the ShouTech rule).");
        await _repository.SaveAlertAsync(RequireCompany(companyId), alert, RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    // ---- Reports ----------------------------------------------------------------
    public Task<IReadOnlyList<QualitySummaryRow>> GetSummaryAsync(string companyId, bool bySupplier, CancellationToken cancellationToken = default)
        => _repository.GetSummaryAsync(RequireCompany(companyId), bySupplier, cancellationToken);

    private static string RequireCompany(string companyId)
        => string.IsNullOrWhiteSpace(companyId)
            ? throw new ArgumentException("Company is required.", nameof(companyId))
            : companyId.Trim();

    private static string RequireUser(string userId)
        => string.IsNullOrWhiteSpace(userId)
            ? throw new ArgumentException("User is required.", nameof(userId))
            : userId.Trim();
}
}
