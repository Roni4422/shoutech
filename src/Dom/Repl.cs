using System;
using System.Collections.Generic;

namespace ShouTech.Domain;

/// <summary>
/// Replenishment levels for one material, in base units (the unit
/// stock is kept in). Semantics preserved from the material card the
/// user filled in: <see cref="MinQty"/> is the minimum (Al-Ameen
/// minimum, itself called the reorder point there),
/// <see cref="ReorderPoint"/> is the stored reorder_qty entered under
/// the "Reorder Point" label — a level, never an order quantity —
/// and <see cref="SafetyStock"/> is the safety floor (ERPNext safety
/// stock component). Zero means "not set" for every field.
/// </summary>
public sealed record MaterialLevels(
 decimal MinQty,
 decimal MaxQty,
 decimal ReorderPoint,
 decimal SafetyStock,
 decimal EconomicOrderQty = 0m,
 decimal LotSize = 0m,
 decimal OrderMultiple = 0m)
{
 /// <summary>The one level every surface triggers on: the highest
 /// floor the user set. Surfaces must not each pick a different
 /// field (the pre-2026-12-16 split: shortage used min, warnings
 /// used reorder, planning demanded reorder as a quantity, safety
 /// was dead).</summary>
 public decimal EffectiveLevel =>
 Math.Max(MinQty, Math.Max(ReorderPoint, SafetyStock));
}

/// <summary>Outcome of one replenishment evaluation.</summary>
public sealed record ReplenishResult(
 decimal EffectiveLevel,
 decimal ProjectedQty,
 bool Triggered,
 decimal NeededQty);

/// <summary>
/// Pure replenishment evaluator shared by MRP-lite planning, the
/// shortage list and the stock warnings, so the three surfaces can
/// never disagree about whether a material needs ordering or how
/// much. Benchmark: ERPNext compares projected quantity (actual +
/// ordered + requested + planned − reserved) with the reorder level
/// and requests at least the shortfall; Al-Ameen warns below the
/// minimum / above the maximum and reports the difference to the
/// limit. Needed quantity here: up to max when max is set above the
/// level, otherwise at least the shortfall to the level and at
/// least the economic order quantity, rounded up to the lot size
/// and order multiple, never taking projected stock above max.
/// </summary>
public static class ReplenishEval
{
 public static ReplenishResult Evaluate(MaterialLevels levels, decimal projectedQty)
 {
 var level = levels.EffectiveLevel;
 if (level <= 0m || projectedQty > level)
 return new ReplenishResult(level, projectedQty, false, 0m);

 var shortfall = level - projectedQty;
 var needed = levels.MaxQty > level
 ? levels.MaxQty - projectedQty
 : Math.Max(shortfall, Math.Max(0m, levels.EconomicOrderQty));
 needed = RoundUpTo(needed, levels.LotSize);
 needed = RoundUpTo(needed, levels.OrderMultiple);
 if (levels.MaxQty > level)
 needed = Math.Min(needed, levels.MaxQty - projectedQty);
 return new ReplenishResult(level, projectedQty, true, needed);
 }

 private static decimal RoundUpTo(decimal qty, decimal step)
 {
 if (step <= 0m || qty <= 0m) return qty;
 return Math.Ceiling(qty / step) * step;
 }

 /// <summary>
 /// Material-card level validation (Al-Ameen: max must not be less
 /// than min; extended to every floor the effective level reads).
 /// Returns stable problem kinds; empty means valid. Zero is "not
 /// set" and always allowed; negatives are never a level.
 /// </summary>
 public static IReadOnlyList<string> Validate(MaterialLevels levels)
 {
 var problems = new List<string>();
 if (levels.MinQty < 0m) problems.Add("MinQtyNegative");
 if (levels.MaxQty < 0m) problems.Add("MaxQtyNegative");
 if (levels.ReorderPoint < 0m) problems.Add("ReorderPointNegative");
 if (levels.SafetyStock < 0m) problems.Add("SafetyStockNegative");
 if (levels.EconomicOrderQty < 0m) problems.Add("EconomicOrderQtyNegative");
 if (levels.LotSize < 0m) problems.Add("LotSizeNegative");
 if (levels.OrderMultiple < 0m) problems.Add("OrderMultipleNegative");
 if (levels.MaxQty > 0m && levels.MaxQty < levels.EffectiveLevel)
 problems.Add("MaxBelowLevel");
 return problems;
 }
}
