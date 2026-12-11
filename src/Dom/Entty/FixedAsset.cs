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

    // Acquisition/disposal GL state (migration 178): the counterpart
    // account the acquisition credited (payable/cash/bank/opening
    // equity) and the live AST-ACQ journal; disposal mirrors it with
    // the proceeds account and the live AST-DISP journal. A journal id
    // is present exactly while that posting stands (reversal clears
    // it), which is what the posting guards key on.
    public string? AcquisitionAccountCode { get; set; }
    public Guid? AcquisitionJournalId { get; set; }
    public DateOnly? DisposalDate { get; set; }
    public decimal? DisposalProceeds { get; set; }
    public string? DisposalAccountCode { get; set; }
    public Guid? DisposalJournalId { get; set; }
}
