// Item rules: stock rule, replenishment, barcode template.
// Merged 2026-12-25 (architecture/file-budget stage): ItmStk.cs, Repl.cs, BarcodeTpl.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.
using System;
using System.Collections.Generic;
using System.Globalization;

// ========== ItmStk.cs ==========
namespace ShouTech.Domain
{
/// <summary>
/// The ONE stockability rule (owner, 2026-11-17, extended to the
/// NonStock type 2026-12-23): a service item and a non-stock item are
/// sellable and purchasable but NEVER stock. The card keeps three
/// views of the fact (item_type, is_service, is_stocked); a legacy or
/// imported row may carry them inconsistently, so every gate honors
/// ANY non-stock indication instead of trusting one view. Callers
/// that legitimately skip such lines check <see cref="IsStockable"/>
/// first; a movement that still reaches the stock engine is refused.
/// </summary>
public static class ItemStockRule
{
    /// <summary>True when the item TYPE alone forbids stock:
    /// Service or NonStock (spelling variants normalized).</summary>
    public static bool IsNonStockType(string? itemType)
    {
        if (string.IsNullOrWhiteSpace(itemType)) return false;
        var normalized = itemType.Trim()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        return string.Equals(normalized, "Service", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "NonStock", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsServiceType(string? itemType)
        => string.Equals(itemType?.Trim(), "Service", StringComparison.OrdinalIgnoreCase);

    /// <summary>Stock may move only for a stocked, non-service item
    /// whose type does not forbid stock.</summary>
    public static bool IsStockable(bool isStocked, bool isService, string? itemType)
        => isStocked && !isService && !IsNonStockType(itemType);

    /// <summary>
    /// Brings the three stored views into agreement before a save:
    /// a service indication (type or flag) normalizes to
    /// Service / is_service / not stocked; a NonStock type keeps its
    /// identity and is simply never stocked. Sellable/purchasable
    /// flags are not touched here.
    /// </summary>
    public static (string ItemType, bool IsService, bool IsStocked) Normalize(
        string? itemType, bool isService, bool isStocked)
    {
        if (IsServiceType(itemType) || isService)
            return ("Service", true, false);
        if (IsNonStockType(itemType))
            return ("NonStock", false, false);
        return (itemType?.Trim() ?? string.Empty, false, isStocked);
    }
}
}

// ========== Repl.cs ==========
namespace ShouTech.Domain
{
/// <summary>
/// Replenishment levels for one item, in base units (the unit
/// stock is kept in). Semantics preserved from the item card the
/// user filled in: <see cref="MinQty"/> is the minimum (Al-Ameen
/// minimum, itself called the reorder point there),
/// <see cref="ReorderPoint"/> is the stored reorder_qty entered under
/// the "Reorder Point" label — a level, never an order quantity —
/// and <see cref="SafetyStock"/> is the safety floor (ERPNext safety
/// stock component). Zero means "not set" for every field.
/// </summary>
public sealed record ItemLevels(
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
/// never disagree about whether a item needs ordering or how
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
 public static ReplenishResult Evaluate(ItemLevels levels, decimal projectedQty)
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
 /// Item-card level validation (Al-Ameen: max must not be less
 /// than min; extended to every floor the effective level reads).
 /// Returns stable problem kinds; empty means valid. Zero is "not
 /// set" and always allowed; negatives are never a level.
 /// </summary>
 public static IReadOnlyList<string> Validate(ItemLevels levels)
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
}

// ========== BarcodeTpl.cs ==========
namespace ShouTech.Domain
{
/// <summary>
/// A composite (parsed) barcode template (OPTWIN_SECTIONS §3.4):
/// scale-printed labels whose digits split into a item-code
/// segment and an embedded-weight segment at fixed positions, so a
/// scan resolves to item + weight at once. Positions are
/// 1-based, matching how the segments are read off the label.
/// Pure logic — the store (BcdTplSvc) and the scan consumers
/// (TaxSvc.ParseScan -> POS scan box and invoice grid entry) build
/// on it, and the Options editor's live test field runs this exact
/// parser, so what the owner tests is what the till will do.
/// </summary>
public sealed record BarcodeTemplate(
    string Prefix,
    int TotalLength,
    int CodeStart,
    int CodeLength,
    int WeightIntStart,
    int WeightIntLength,
    int WeightFracStart,
    int WeightFracLength,
    string Mode = "Weight",
    bool CheckDigit = false)
{
    /// <summary>Structural validation for the editor's save: the
    /// prefix is non-empty, every segment lies inside the total
    /// length, and no two segments overlap.</summary>
    public bool IsValid(out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(Prefix)) { reason = "prefix"; return false; }
        if (Mode is not ("Weight" or "Price")) { reason = "mode"; return false; }
        if (TotalLength < 4 || TotalLength > 64) { reason = "length"; return false; }
        var segments = new[]
        {
            (CodeStart, CodeLength, "code"),
            (WeightIntStart, WeightIntLength, "weight-int"),
            (WeightFracStart, WeightFracLength, "weight-frac")
        };
        foreach (var (start, length, name) in segments)
        {
            if (start < 1 || length < 1 || start + length - 1 > TotalLength)
            {
                reason = name;
                return false;
            }
        }
        for (var i = 0; i < segments.Length; i++)
            for (var j = i + 1; j < segments.Length; j++)
            {
                var (s1, l1, _) = segments[i];
                var (s2, l2, _) = segments[j];
                if (s1 < s2 + l2 && s2 < s1 + l1)
                {
                    reason = "overlap";
                    return false;
                }
            }
        return true;
    }

    /// <summary>Parses one scanned string. A hit requires: exact
    /// total length, the prefix, all-digit segments, and a positive
    /// weight. The item code keeps its leading zeros (it is a
    /// code, not a number). Weight = integer segment + fraction
    /// segment / 10^fraction-length.</summary>
    public bool TryParse(string? scanned, out string code, out decimal weight)
    {
        code = string.Empty;
        weight = 0m;
        if (string.IsNullOrWhiteSpace(scanned))
            return false;
        var text = scanned.Trim();
        if (!IsValid(out _))
            return false;
        if (text.Length != TotalLength)
            return false;
        if (!text.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        if (CheckDigit && !ValidCheckDigit(text))
            return false;
        var codeSegment = Segment(text, CodeStart, CodeLength);
        var intSegment = Segment(text, WeightIntStart, WeightIntLength);
        var fracSegment = Segment(text, WeightFracStart, WeightFracLength);
        if (!AllDigits(codeSegment) || !AllDigits(intSegment) || !AllDigits(fracSegment))
            return false;

        var intPart = long.Parse(intSegment, CultureInfo.InvariantCulture);
        var fracPart = long.Parse(fracSegment, CultureInfo.InvariantCulture);
        var scale = 1m;
        for (var i = 0; i < WeightFracLength; i++) scale *= 10m;
        weight = intPart + fracPart / scale;
        if (weight <= 0m)
            return false;
        code = codeSegment;
        return true;
    }

    /// <summary>GS1 mod-10 check digit is the last digit; data
    /// digits weighted 3,1,... from the right. Scale labels are
    /// usually EAN-13 with this digit.</summary>
    public static bool ValidCheckDigit(string text)
    {
        if (text.Length < 2 || !AllDigits(text)) return false;
        var sum = 0;
        for (var i = text.Length - 2; i >= 0; i--)
            sum += (text[i] - '0') * ((text.Length - 2 - i) % 2 == 0 ? 3 : 1);
        return (10 - sum % 10) % 10 == text[^1] - '0';
    }

    private static string Segment(string text, int start, int length) =>
        text.Substring(start - 1, length);

    private static bool AllDigits(string value)
    {
        if (value.Length == 0) return false;
        foreach (var ch in value)
            if (ch < '0' || ch > '9') return false;
        return true;
    }
}
}

// ========== BulkReprice (Phenix P1 mat_reprice_det, 2026-12-31) ==========
namespace ShouTech.Domain
{
/// <summary>How a bulk reprice computes each new price.</summary>
public enum RepriceMode
{
    /// <summary>New = old x (1 + value/100); value may be negative.</summary>
    Percent,
    /// <summary>New = old + value; value may be negative.</summary>
    Amount,
    /// <summary>Win percent on cost (Phenix mat_winper): new = cost x (1 + value/100).</summary>
    WinPercentOnCost,
    /// <summary>New = value for every selected row.</summary>
    Fixed
}

/// <summary>One price cell entering a bulk reprice preview.</summary>
public sealed record RepriceRow(
    string ItemCode, string UnitName, string PriceField,
    decimal OldPrice, decimal Cost);

/// <summary>One previewed change; applying writes NewPrice, rollback
/// writes OldPrice back. Blocked rows carry the refusal reason and
/// must never be applied.</summary>
public sealed record RepriceChange(
    RepriceRow Row, decimal NewPrice, bool Blocked, string? BlockReason)
{
    public decimal Delta => NewPrice - Row.OldPrice;
}

/// <summary>
/// Bulk repricing engine (Phenix P1 mat_reprice_det gap): preview
/// old-&gt;new for a selected set (items/class/group resolved by the
/// caller) across the few ShouTech prices, by percent, amount,
/// win-percent on cost, or fixed price, with step rounding and a
/// never-below-cost guard. Pure: persistence, permission, audit
/// (spr_price_history old-&gt;new per cell, one transaction) and
/// rollback belong to the applying service, which must apply only
/// unblocked changes atomically and record actor/date/origin.
/// Research: docs/ULT_S7_PHENIX_P1.md (2026-12-31 addendum).
/// </summary>
public static class BulkReprice
{
    public static IReadOnlyList<RepriceChange> Preview(
        IEnumerable<RepriceRow> rows, RepriceMode mode, decimal value,
        decimal roundStep = 0m, bool neverBelowCost = true)
    {
        var result = new List<RepriceChange>();
        foreach (var row in rows)
        {
            var raw = mode switch
            {
                RepriceMode.Percent => row.OldPrice * (1m + value / 100m),
                RepriceMode.Amount => row.OldPrice + value,
                RepriceMode.WinPercentOnCost => row.Cost * (1m + value / 100m),
                RepriceMode.Fixed => value,
                _ => row.OldPrice
            };
            var rounded = RoundToStep(raw, roundStep);
            string? block = null;
            if (rounded < 0m) block = "NegativePrice";
            else if (neverBelowCost && row.Cost > 0m && rounded < row.Cost)
                block = "BelowCost";
            result.Add(new RepriceChange(row, rounded, block is not null, block));
        }
        return result;
    }

    /// <summary>Rounds to the nearest step (0.05/0.10/0.50/1...);
    /// step &lt;= 0 rounds to 4 decimals, exact-decimal, no float tails.</summary>
    public static decimal RoundToStep(decimal value, decimal step)
    {
        if (step <= 0m)
            return Math.Round(value, 4, MidpointRounding.AwayFromZero);
        return Math.Round(value / step, 0, MidpointRounding.AwayFromZero) * step;
    }
}
}
