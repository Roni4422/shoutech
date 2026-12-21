namespace ShouTech.Domain.Entities;

/// <summary>Depreciation methods supported by the asset register.</summary>
public static class DepreciationMethods
{
    public const string StraightLine = "StraightLine";
    public const string DecliningBalance = "DecliningBalance";

    public static readonly IReadOnlyList<string> All = new[] { StraightLine, DecliningBalance };
}

/// <summary>Fixed-asset lifecycle statuses.</summary>
public static class AssetStatuses
{
    public const string Active = "Active";
    public const string Disposed = "Disposed";
    public const string FullyDepreciated = "FullyDepreciated";

    public static readonly IReadOnlyList<string> All = new[] { Active, Disposed, FullyDepreciated };
    public static readonly IReadOnlyList<string> Editable = new[] { Active, FullyDepreciated };
}

/// <summary>A registered fixed asset. Depreciation is computed, never stored.</summary>
public sealed class FixedAsset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Category { get; set; }
    public DateOnly PurchaseDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public decimal Cost { get; set; }
    public decimal SalvageValue { get; set; }
    public int UsefulLifeYears { get; set; } = 5;
    public string DepreciationMethod { get; set; } = DepreciationMethods.StraightLine;
    public string? Location { get; set; }
    public string Status { get; set; } = AssetStatuses.Active;
    public string? Notes { get; set; }
}


/// <summary>Reusable depreciation preferences scoped to a company and optionally a user.</summary>
public sealed class AssetDepreciationProfile
{
    public Guid ProfileId { get; set; } = Guid.NewGuid();
    public string ProfileName { get; set; } = string.Empty;
    public string Basis { get; set; } = "Accounting";
    public string? OwnerUserId { get; set; }
    public string SettingsJson { get; set; } = "{}";
    public bool IsDefault { get; set; }
}

/// <summary>Persisted depreciation run; archived runs are immutable historical references.</summary>
public sealed class AssetDepreciationRunRecord
{
    public Guid RunId { get; set; } = Guid.NewGuid();
    public string? FiscalYearId { get; set; }
    public string Basis { get; set; } = "Accounting";
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public string Status { get; set; } = "Draft";
    public Guid? ProfileId { get; set; }
    public Guid? SourceRunId { get; set; }
    public string SettingsJson { get; set; } = "{}";
    public string SnapshotJson { get; set; } = "{}";
    public string? JournalEntryId { get; set; }
    public string? JournalDocumentNo { get; set; }
    public bool IsArchived { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public string? ReversalEntryId { get; set; }
    public string? ReversalReason { get; set; }
    public DateTime? ReversedAt { get; set; }
    public string? ReversedBy { get; set; }
    public List<AssetDepreciationRunLineRecord> Lines { get; } = new();
}

/// <summary>Immutable source values and reviewed values for one asset in a depreciation run.</summary>
public sealed class AssetDepreciationRunLineRecord
{
    public Guid RunLineId { get; set; } = Guid.NewGuid();
    public Guid AssetId { get; set; }
    public Guid? ParentAssetId { get; set; }
    public string AssetCode { get; set; } = string.Empty;
    public string AssetName { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;
    public decimal Cost { get; set; }
    public decimal ResidualValue { get; set; }
    public decimal OpeningAccumulated { get; set; }
    public decimal CalculatedAmount { get; set; }
    public decimal RevisedAmount { get; set; }
    public decimal ClosingAccumulated { get; set; }
    public decimal ClosingBookValue { get; set; }
    public string? AdjustmentReason { get; set; }
    public string? SourceReference { get; set; }
}
