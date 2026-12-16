using System.Linq;
using ShouTech.Domain;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Operations benchmark (docs/OPS_BENCH_2026-12-16.md): the one
/// replenishment evaluator planning, the shortage list and the stock
/// warnings share. ERPNext projected-quantity trigger, Al-Ameen
/// min/max discipline, safety stock as a real floor.
/// </summary>
public class ReplenishmentTests
{
    [Fact]
    public void EffectiveLevel_IsHighestFloorSet()
    {
        var levels = new MaterialLevels(MinQty: 100m, MaxQty: 500m,
            ReorderPoint: 80m, SafetyStock: 120m);
        Assert.Equal(120m, levels.EffectiveLevel);
        Assert.False(ReplenishEval.Evaluate(levels, 121m).Triggered);
        // Reaches the level triggers (ERPNext), not only below it.
        Assert.True(ReplenishEval.Evaluate(levels, 120m).Triggered);
    }

    [Fact]
    public void Needed_TargetsMaxWhenSet()
    {
        var levels = new MaterialLevels(100m, 200m, 0m, 120m);
        var result = ReplenishEval.Evaluate(levels, 90m);
        Assert.True(result.Triggered);
        Assert.Equal(110m, result.NeededQty); // up to max, not to level
    }

    [Fact]
    public void Needed_AtLeastShortfallAndEoq_RoundedToLotAndMultiple()
    {
        var levels = new MaterialLevels(100m, 0m, 0m, 0m,
            EconomicOrderQty: 60m, LotSize: 25m, OrderMultiple: 10m);
        // Shortfall 10, EOQ 60 -> lot round 75 -> multiple round 80.
        Assert.Equal(80m, ReplenishEval.Evaluate(levels, 90m).NeededQty);
    }

    [Fact]
    public void Needed_NeverAboveMax()
    {
        var levels = new MaterialLevels(100m, 130m, 0m, 0m,
            EconomicOrderQty: 500m, LotSize: 40m);
        Assert.Equal(40m, ReplenishEval.Evaluate(levels, 90m).NeededQty);
    }

    [Fact]
    public void NoLevel_NeverTriggers()
    {
        var result = ReplenishEval.Evaluate(new MaterialLevels(0m, 0m, 0m, 0m), -5m);
        Assert.False(result.Triggered);
        Assert.Equal(0m, result.NeededQty);
    }

    [Fact]
    public void Validate_RefusesNegativeAndMaxBelowLevel()
    {
        Assert.Contains("MaxBelowLevel",
            ReplenishEval.Validate(new MaterialLevels(100m, 90m, 0m, 0m)));
        Assert.Contains("MaxBelowLevel",
            ReplenishEval.Validate(new MaterialLevels(0m, 90m, 0m, 120m)));
        Assert.Contains("SafetyStockNegative",
            ReplenishEval.Validate(new MaterialLevels(0m, 0m, 0m, -1m)));
        Assert.Empty(ReplenishEval.Validate(new MaterialLevels(100m, 100m, 80m, 50m)));
        Assert.Empty(ReplenishEval.Validate(new MaterialLevels(0m, 0m, 0m, 0m)));
    }

    [Fact]
    public void Warnings_AboveMaxOnStockIn_BelowLevelStockOutOnly()
    {
        var settings = WarnSettings.Defaults with
        {
            StockBelowMin = true, StockAboveMax = true, StockBelowReorder = true
        };
        // Purchase of 30 onto 90 with max 100: above-max fires,
        // below-min does not (it is not a sale).
        var purchase = new StockLineFact("M1", QtyOut: -30m, OnHandBefore: 90m,
            WarehouseOnHand: 90m, MinQty: 95m, MaxQty: 100m, ReorderQty: 0m,
            IsStocked: true, SafetyStock: 0m, IsStockIn: true);
        var hits = WarnEval.StockWarnings(settings, new[] { purchase });
        Assert.Contains(hits, h => h.Kind == "Warn.StockAboveMax");
        Assert.DoesNotContain(hits, h => h.Kind == "Warn.StockBelowMin");

        // Sale down to 110 with safety stock 120 (reorder point unset):
        // below-reorder fires on the safety floor.
        var sale = new StockLineFact("M1", QtyOut: 10m, OnHandBefore: 120m,
            WarehouseOnHand: 120m, MinQty: 0m, MaxQty: 0m, ReorderQty: 0m,
            IsStocked: true, SafetyStock: 120m, IsStockIn: false);
        hits = WarnEval.StockWarnings(settings, new[] { sale });
        var hit = Assert.Single(hits.Where(h => h.Kind == "Warn.StockBelowReorder"));
        Assert.Equal(120m, hit.Args[2]);
    }
}
