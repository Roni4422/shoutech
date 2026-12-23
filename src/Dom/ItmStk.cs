namespace ShouTech.Domain;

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
            return (string.IsNullOrWhiteSpace(itemType) ? "Service" : itemType.Trim(), true, false);
        if (IsNonStockType(itemType))
            return ("NonStock", false, false);
        return (itemType?.Trim() ?? string.Empty, false, isStocked);
    }
}
