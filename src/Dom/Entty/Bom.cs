namespace ShouTech.Domain.Entities;

/// <summary>
/// A versioned bill of materials (migration 058): the reusable recipe for
/// one finished material. Exactly one version per material is normally
/// flagged <see cref="Bom.IsDefault"/>; several versions may be active.
/// A component line may itself have a BOM — explosion expands multi-level
/// and refuses cycles with MFG-1001.
/// </summary>
public sealed class Bom
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string MaterialCode { get; set; } = string.Empty;
    public string? MaterialName { get; set; }
    /// <summary>Version number within (company, material); starts at 1.</summary>
    public int Version { get; set; } = 1;
    public bool IsActive { get; set; } = true;
    public bool IsDefault { get; set; }
    /// <summary>Batch size: the quantity of finished material this BOM
    /// produces; line quantities are stated per this output quantity.</summary>
    public decimal OutputQty { get; set; } = 1m;
    public string OutputUnit { get; set; } = "PCS";
    public string? Notes { get; set; }
    public List<BomLine> Lines { get; set; } = new();
    /// <summary>Routing steps (migration 147): the operations that turn
    /// the components into the finished material, in step order.</summary>
    public List<BomOperation> Operations { get; set; } = new();

    /// <summary>Planned operation cost of one output batch at the work
    /// centers' current hourly rates (setup spread over the batch plus
    /// run minutes per unit).</summary>
    public decimal OperationBatchCost => Operations.Sum(o => o.PlannedCost(OutputQty, o.HourlyRate));

    /// <summary>Rolled standard cost of one output batch: component lines
    /// at their snapshot standard costs INCLUDING the scrap allowance
    /// (qty x (1 + scrap%) x standard unit cost — P1: scrap material is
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
/// in the material's base (first) unit — the unit stock is kept in.</summary>
public sealed record BomRequirement(
    string MaterialCode,
    string? MaterialName,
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
/// quantity: leaf requirements aggregated per material + warehouse, and
/// the rolled standard cost of the whole explosion.</summary>
public sealed record BomExplosion(
    Guid BomId,
    string MaterialCode,
    int BomVersion,
    decimal RequestedQty,
    IReadOnlyList<BomRequirement> Requirements)
{
    public decimal TotalStandardCost => Requirements.Sum(r => r.StandardAmount);
}

/// <summary>A material as the BOM / manufacturing pickers offer it:
/// code, display name, base (first) unit and current valuation rate.</summary>
public sealed record MfgMaterialOption(
    string Code, string? Name, string? BaseUnit, decimal CurrentCost, long MaterialId);

/// <summary>A warehouse as the manufacturing pickers offer it.</summary>
public sealed record MfgWarehouseOption(long WarehouseId, string Code, string? Name);
