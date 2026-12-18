using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Application.Services;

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
