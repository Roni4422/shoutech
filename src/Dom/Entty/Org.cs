// Company, identity and organisation entities.
// Merged 2026-12-25 (architecture/file-budget stage): EntBase.cs, Comp.cs, Usr.cs, Rol.cs, Device.cs, LicInfo.cs, FYear.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using ShouTech.Domain.Entities;
using System.ComponentModel.DataAnnotations;
using ShouTech.Domain.Enums;
using ShouTech.Domain;

// ========== EntBase.cs ==========
namespace ShouTech.Domain.Entities
{
// shoutech_erp_v0.1.6/src/ShouTech.Domain/Entities/EntBase.cs



/// <summary>
/// Base class for all domain entities (GUID + RowVersion + SoftDelete + Audit).
/// </summary>
public abstract class EntBase
{
    public Guid Id { get; protected set; } = Guid.NewGuid();

    [Timestamp]
    public byte[] RowVersion { get; protected set; } = Array.Empty<byte>();

    public bool IsDeleted { get; protected set; }
    public DateTime? DeletedAt { get; protected set; }
    public Guid? DeletedBy { get; protected set; }

    public DateTime CreatedAt { get; protected set; } = AppClock.UtcNow;
    public Guid? CreatedBy { get; protected set; }
    public DateTime? ModifiedAt { get; protected set; }
    public Guid? ModifiedBy { get; protected set; }

    public virtual void SoftDelete(Guid deletedBy)
    {
        if (IsDeleted) return;
        IsDeleted = true;
        DeletedAt = AppClock.UtcNow;
        DeletedBy = deletedBy;
        ModifiedAt = DeletedAt;
        ModifiedBy = deletedBy;
    }

    public virtual void Restore(Guid restoredBy)
    {
        if (!IsDeleted) return;
        IsDeleted = false;
        DeletedAt = null;
        DeletedBy = null;
        ModifiedAt = AppClock.UtcNow;
        ModifiedBy = restoredBy;
    }

    protected void Touch(Guid modifiedBy)
    {
        ModifiedAt = AppClock.UtcNow;
        ModifiedBy = modifiedBy;
    }
}
}

// ========== Comp.cs ==========
// shoutech_erp_v0.1.6/src/ShouTech.Domain/Entities/Comp.cs


public class Comp : EntBase
{
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string NameSecondary { get; private set; } = string.Empty;
    public string? TaxNumber { get; private set; }
    public string DefaultCurrencyCode { get; private set; } = "SAR";
    public bool IsActive { get; private set; } = true;
    public Guid? GroupId { get; private set; }
    public int SortOrder { get; private set; }
    public string? Notes { get; private set; }

    private Comp() { }

    public static Comp Create(
        string code,
        string name,
        string nameSecondary,
        string defaultCurrencyCode,
        Guid createdBy,
        string? taxNumber = null,
        Guid? groupId = null,
        int sortOrder = 0,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Company code is required.", nameof(code));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Company name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(defaultCurrencyCode) || defaultCurrencyCode.Length != 3)
            throw new ArgumentException("Default currency must be a valid 3-letter ISO code.", nameof(defaultCurrencyCode));

        return new Comp
        {
            Id = Guid.NewGuid(),
            Code = code.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            NameSecondary = nameSecondary?.Trim() ?? string.Empty,
            DefaultCurrencyCode = defaultCurrencyCode.Trim().ToUpperInvariant(),
            TaxNumber = taxNumber?.Trim(),
            GroupId = groupId,
            SortOrder = sortOrder,
            Notes = notes?.Trim(),
            IsActive = true,
            CreatedAt = AppClock.UtcNow,
            CreatedBy = createdBy
        };
    }

    public void Update(
        string name,
        string nameSecondary,
        string? taxNumber,
        string defaultCurrencyCode,
        Guid? groupId,
        int sortOrder,
        string? notes,
        Guid modifiedBy)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Company name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(defaultCurrencyCode) || defaultCurrencyCode.Length != 3)
            throw new ArgumentException("Default currency must be a valid 3-letter ISO code.", nameof(defaultCurrencyCode));

        Name = name.Trim();
        NameSecondary = nameSecondary?.Trim() ?? string.Empty;
        TaxNumber = taxNumber?.Trim();
        DefaultCurrencyCode = defaultCurrencyCode.Trim().ToUpperInvariant();
        GroupId = groupId;
        SortOrder = sortOrder;
        Notes = notes?.Trim();
        Touch(modifiedBy);
    }

    public void SetActive(bool isActive, Guid modifiedBy)
    {
        if (IsActive == isActive) return;
        IsActive = isActive;
        Touch(modifiedBy);
    }
}

// ========== Usr.cs ==========
namespace ShouTech.Domain.Entities
{
// shoutech_erp_v0.1.6/src/ShouTech.Domain/Entities/Usr.cs

public class Usr : EntBase
{
    public string UserName { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string? Email { get; private set; }
    public string? Mobile { get; private set; }
    public bool IsActive { get; private set; } = true;
    public bool IsSystem { get; private set; }
    public string PreferredLanguage { get; private set; } = "en";
    public string PreferredTheme { get; private set; } = "Light";
    public DateTime? LastLoginAt { get; private set; }

    private Usr() { }

    public static Usr Create(
        string userName,
        string displayName,
        Guid createdBy,
        string? email = null,
        string? mobile = null,
        string preferredLanguage = "en",
        bool isSystem = false)
    {
        if (string.IsNullOrWhiteSpace(userName))
            throw new ArgumentException("User name is required.", nameof(userName));
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("Display name is required.", nameof(displayName));

        return new Usr
        {
            Id = Guid.NewGuid(),
            UserName = userName.Trim(),
            DisplayName = displayName.Trim(),
            Email = email?.Trim(),
            Mobile = mobile?.Trim(),
            PreferredLanguage = string.IsNullOrWhiteSpace(preferredLanguage) ? "en" : preferredLanguage.Trim().ToLowerInvariant(),
            IsSystem = isSystem,
            IsActive = true,
            CreatedAt = AppClock.UtcNow,
            CreatedBy = createdBy
        };
    }

    public void UpdateProfile(
        string displayName,
        string? email,
        string? mobile,
        string preferredLanguage,
        string preferredTheme,
        Guid modifiedBy)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("Display name is required.", nameof(displayName));

        DisplayName = displayName.Trim();
        Email = email?.Trim();
        Mobile = mobile?.Trim();
        PreferredLanguage = string.IsNullOrWhiteSpace(preferredLanguage) ? PreferredLanguage : preferredLanguage.Trim().ToLowerInvariant();
        PreferredTheme = string.IsNullOrWhiteSpace(preferredTheme) ? PreferredTheme : preferredTheme.Trim();
        Touch(modifiedBy);
    }

    public void SetActive(bool isActive, Guid modifiedBy)
    {
        if (IsSystem && !isActive)
            throw new InvalidOperationException("System accounts cannot be deactivated.");
        if (IsActive == isActive) return;
        IsActive = isActive;
        Touch(modifiedBy);
    }

    public void RecordLogin() => LastLoginAt = AppClock.UtcNow;
}
}

// ========== Rol.cs ==========
namespace ShouTech.Domain.Entities
{
// shoutech_erp_v0.1.6/src/ShouTech.Domain/Entities/Rol.cs



public class Rol : EntBase
{
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public bool IsSystem { get; private set; }
    public bool IsActive { get; private set; } = true;

    private Rol() { }

    public static Rol Create(
        string code,
        string name,
        Guid createdBy,
        string? description = null,
        bool isSystem = false)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Role code is required.", nameof(code));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Role name is required.", nameof(name));

        return new Rol
        {
            Id = Guid.NewGuid(),
            Code = code.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            Description = description?.Trim(),
            IsSystem = isSystem,
            IsActive = true,
            CreatedAt = AppClock.UtcNow,
            CreatedBy = createdBy
        };
    }

    public void Update(string name, string? description, Guid modifiedBy)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Role name is required.", nameof(name));

        Name = name.Trim();
        Description = description?.Trim();
        Touch(modifiedBy);
    }

    public void SetActive(bool isActive, Guid modifiedBy)
    {
        if (IsSystem && !isActive)
            throw new InvalidOperationException("System roles cannot be deactivated.");
        if (IsActive == isActive) return;
        IsActive = isActive;
        Touch(modifiedBy);
    }
}

// ---- merged from src/Domain/Entities/RolPerm.cs ----
/// <summary>
/// Many-to-many link between Role and Permission.
/// </summary>
public class RolPerm : EntBase
{
    public Guid RoleId { get; private set; }
    public Guid PermissionId { get; private set; }

    private RolPerm() { }

    public static RolPerm Create(Guid roleId, Guid permissionId, Guid createdBy)
    {
        if (roleId == Guid.Empty)
            throw new ArgumentException("RoleId is required.", nameof(roleId));
        if (permissionId == Guid.Empty)
            throw new ArgumentException("PermissionId is required.", nameof(permissionId));

        return new RolPerm
        {
            Id = Guid.NewGuid(),
            RoleId = roleId,
            PermissionId = permissionId,
            CreatedAt = AppClock.UtcNow,
            CreatedBy = createdBy
        };
    }
}

// ---- merged from src/Domain/Entities/Perm.cs ----
public class Perm : EntBase
{
    public string Code { get; private set; } = string.Empty;          // e.g. "INV.VIEW", "FIN.POST"
    public string Name { get; private set; } = string.Empty;
    public string Module { get; private set; } = string.Empty;         // INV, FIN, CRM, SYS...
    public string? Description { get; private set; }
    public bool IsSystem { get; private set; } = true;

    private Perm() { }

    public static Perm Create(
        string code,
        string name,
        string module,
        Guid createdBy,
        string? description = null)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Permission code is required.", nameof(code));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Permission name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(module))
            throw new ArgumentException("Module is required.", nameof(module));

        return new Perm
        {
            Id = Guid.NewGuid(),
            Code = code.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            Module = module.Trim().ToUpperInvariant(),
            Description = description?.Trim(),
            IsSystem = true,
            CreatedAt = AppClock.UtcNow,
            CreatedBy = createdBy
        };
    }
}
}

// ========== Device.cs ==========
namespace ShouTech.Domain.Entities
{
// shoutech_erp_v0.1.6/src/ShouTech.Domain/Entities/Device.cs


/// <summary>
/// Registered device bound to a license (HWID + optional dongle info).
/// </summary>
public class Device : EntBase
{
    public Guid LicenseId { get; private set; }
    public string HardwareId { get; private set; } = string.Empty;
    public string? DongleSerial { get; private set; }
    public string? MachineName { get; private set; }
    public string? OsVersion { get; private set; }
    public DateTime? LastSeenAt { get; private set; }
    public bool IsActive { get; private set; } = true;

    private Device() { }

    public static Device Create(
        Guid licenseId,
        string hardwareId,
        Guid createdBy,
        string? dongleSerial = null,
        string? machineName = null,
        string? osVersion = null)
    {
        if (licenseId == Guid.Empty)
            throw new ArgumentException("LicenseId is required.", nameof(licenseId));
        if (string.IsNullOrWhiteSpace(hardwareId))
            throw new ArgumentException("HardwareId is required.", nameof(hardwareId));

        return new Device
        {
            Id = Guid.NewGuid(),
            LicenseId = licenseId,
            HardwareId = hardwareId.Trim(),
            DongleSerial = dongleSerial?.Trim(),
            MachineName = machineName?.Trim(),
            OsVersion = osVersion?.Trim(),
            IsActive = true,
            LastSeenAt = AppClock.UtcNow,
            CreatedAt = AppClock.UtcNow,
            CreatedBy = createdBy
        };
    }

    public void UpdateLastSeen()
    {
        LastSeenAt = AppClock.UtcNow;
    }

    public void SetActive(bool isActive, Guid modifiedBy)
    {
        if (IsActive == isActive) return;
        IsActive = isActive;
        Touch(modifiedBy);
    }
}
}

// ========== LicInfo.cs ==========
namespace ShouTech.Domain.Entities
{
// shoutech_erp_v0.1.6/src/ShouTech.Domain/Entities/LicInfo.cs



/// <summary>
/// Stores the current license state in the Master database.
/// Actual cryptographic validation is performed by the native engine.
/// </summary>
public class LicInfo : EntBase
{
    public string LicenseKey { get; private set; } = string.Empty;
    public LicEd Edition { get; private set; }
    public LicStat Status { get; private set; }
    public DateTime? IssuedAt { get; private set; }
    public DateTime? ExpiresAt { get; private set; }
    public DateTime? GracePeriodEndsAt { get; private set; }
    public int MaxDevices { get; private set; }
    public string? CustomerName { get; private set; }
    public string? CustomerEmail { get; private set; }
    public string? Notes { get; private set; }

    private LicInfo() { }

    public static LicInfo Create(
        string licenseKey,
        LicEd edition,
        DateTime? expiresAt,
        int maxDevices,
        Guid createdBy,
        string? customerName = null,
        string? customerEmail = null)
    {
        if (string.IsNullOrWhiteSpace(licenseKey))
            throw new ArgumentException("License key is required.", nameof(licenseKey));

        return new LicInfo
        {
            Id = Guid.NewGuid(),
            LicenseKey = licenseKey.Trim(),
            Edition = edition,
            Status = LicStat.Valid,
            IssuedAt = AppClock.UtcNow,
            ExpiresAt = expiresAt,
            MaxDevices = maxDevices,
            CustomerName = customerName?.Trim(),
            CustomerEmail = customerEmail?.Trim(),
            CreatedAt = AppClock.UtcNow,
            CreatedBy = createdBy
        };
    }

    public void UpdateStatus(LicStat status, DateTime? gracePeriodEndsAt, Guid modifiedBy)
    {
        Status = status;
        GracePeriodEndsAt = gracePeriodEndsAt;
        Touch(modifiedBy);
    }
}
}

// ========== FYear.cs ==========
namespace ShouTech.Domain.Entities
{
// shoutech_erp_v0.1.6/src/ShouTech.Domain/Entities/FYear.cs


public class FYear : EntBase
{
    public Guid CompanyId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public bool IsClosed { get; private set; }
    public string DatabaseName { get; private set; } = string.Empty;
    public bool IsCurrent { get; private set; }

    private FYear() { }

    public static FYear Create(
        Guid companyId,
        string name,
        DateOnly startDate,
        DateOnly endDate,
        string databaseName,
        Guid createdBy,
        bool isCurrent = false)
    {
        if (companyId == Guid.Empty)
            throw new ArgumentException("CompanyId is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Fiscal year name is required.", nameof(name));
        if (endDate < startDate)
            throw new ArgumentException("EndDate cannot be earlier than StartDate.");
        if (string.IsNullOrWhiteSpace(databaseName))
            throw new ArgumentException("DatabaseName is required.", nameof(databaseName));

        return new FYear
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Name = name.Trim(),
            StartDate = startDate,
            EndDate = endDate,
            DatabaseName = databaseName.Trim(),
            IsCurrent = isCurrent,
            IsClosed = false,
            CreatedAt = AppClock.UtcNow,
            CreatedBy = createdBy
        };
    }

    public void Close(Guid closedBy)
    {
        if (IsClosed) return;
        IsClosed = true;
        IsCurrent = false;
        Touch(closedBy);
    }

    public void SetAsCurrent(Guid modifiedBy)
    {
        if (IsClosed)
            throw new InvalidOperationException("A closed fiscal year cannot be set as current.");
        IsCurrent = true;
        Touch(modifiedBy);
    }

    public void ClearCurrent(Guid modifiedBy)
    {
        if (!IsCurrent) return;
        IsCurrent = false;
        Touch(modifiedBy);
    }
}
}
