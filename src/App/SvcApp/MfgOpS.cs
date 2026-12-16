using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Application.Services;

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
