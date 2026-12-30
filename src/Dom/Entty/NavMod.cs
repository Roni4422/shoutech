// Module, navigation and licence vocabulary.
// Merged 2026-12-25 (architecture/file-budget stage): NavMod.cs, ModKey.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using System;

// ========== NavMod.cs ==========
namespace ShouTech.Domain.Entities.Navigation
{
public class MainMenuItem
{
    public string ItemCode { get; set; } = string.Empty;
    public string TitleAr { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public string TargetView { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
}

public class RibbonLayoutRow
{
    public string TabCode { get; set; } = string.Empty;
    public string TabLocalizationKey { get; set; } = string.Empty;
    public string HeaderIcon { get; set; } = string.Empty;
    public string TabModuleCode { get; set; } = string.Empty;
    public int TabDisplayOrder { get; set; }
    public string GroupCode { get; set; } = string.Empty;
    public string GroupLocalizationKey { get; set; } = string.Empty;
    public string GroupTitleAr { get; set; } = string.Empty;
    public string GroupTitleEn { get; set; } = string.Empty;
    public int GroupDisplayOrder { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string ActionKey { get; set; } = string.Empty;
    public string ItemTitleAr { get; set; } = string.Empty;
    public string ItemTitleEn { get; set; } = string.Empty;
    public string HandlerType { get; set; } = string.Empty;
    public string TargetViewName { get; set; } = string.Empty;
    public string TargetViewModelName { get; set; } = string.Empty;
    public int ItemDisplayOrder { get; set; }
    public string PermissionCode { get; set; } = string.Empty;
}
}

// ========== ModKey.cs ==========
namespace ShouTech.Domain.Enums
{
// shoutech_erp_v0.1.6/src/ShouTech.Domain/Enums/ModKey.cs


// ---- merged from src/Domain/Enums/AppMode.cs ----
    public enum AppMode
    {
        Standalone,
        Server,
        Client
    }

// ---- merged from src/Domain/Enums/LicenseType.cs ----
    public enum LicenseType
    {
        SingleDevice,
        NetworkServer,
        NetworkClient
    }

// ---- merged from src/Domain/Enums/LicStat.cs ----
public enum LicStat : byte
{
    Valid = 0,
    GracePeriod = 1,
    Expired = 2,
    Revoked = 3,
    HardwareMismatch = 4,
    InvalidSignature = 5,
    DeviceLimitExceeded = 6,
    NotFound = 7
}

// ---- merged from src/Domain/Enums/LicEd.cs ----
/// <summary>
/// Commercial license state (not feature set).
/// Feature set is controlled by Module Flags.
/// </summary>
public enum LicEd : byte
{
    /// <summary>Time-limited full or partial trial.</summary>
    Demo = 0,

    /// <summary>Read-only. No create / edit / post allowed.</summary>
    Viewer = 1,

    /// <summary>Paid core license (Accounting + Inventory + basic Sales/Purchase).</summary>
    Core = 10
}

/// <summary>
/// Strongly-typed module keys used for licensing and dynamic UI.
/// Values must remain stable after commercial release.
/// </summary>
public static class ModKey
{
    // ===== Core (always present in paid Core license) =====
    public const string Acc = "ACC";          // Financial accounting
    public const string Inv = "INV";          // Inventory
    public const string Sales = "SALES";      // Core sales
    public const string Purch = "PURCH";      // Core purchasing

    // ===== Optional paid modules =====
    public const string Crm = "CRM";          // Customer relationship management (Phase B 057; entitlement gating postponed by the owner - the key is registered, no gate is enforced yet)
    public const string Hr = "HR";            // Human resources
    public const string Mfg = "MFG";          // Manufacturing
    public const string Pos = "POS";          // Point of sale
    public const string Ai = "AI";            // Artificial intelligence
    public const string AdvRpt = "ADV_RPT";   // Advanced reports
    public const string MultiCur = "MULTI_CUR"; // Advanced multi-currency
    public const string WhiteLabel = "WL";    // White-label branding
}
}
