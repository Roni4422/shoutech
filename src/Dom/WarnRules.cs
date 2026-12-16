using System;
using System.Collections.Generic;
using System.Linq;

namespace ShouTech.Domain;

/// <summary>
/// Warning toggles governed by Options -> Warnings (Al-Ameen
/// evidence, docs/ALAMEEN_OPTIONS_STUDY.md; Phenix remains
/// the governing OptWin benchmark — these fill governed behavior
/// ShouTech lacked). Pure data: the app layer builds it from
/// UsrPref; defaults are the photo-observed states.
/// </summary>
public sealed record WarnSettings(
 bool ConfirmSave,
 bool ConfirmEdit,
 bool ConfirmCancel,
 bool DateBeforeToday,
 bool PaymentExceedsDebt,
 bool StockBelowMin,
 bool StockAboveMax,
 bool StockBelowReorder,
 bool WarehouseEmpty,
 bool NegativeStock,
 bool DuplicateMaterial,
 bool DuplicateAccount,
 bool AccountNoNarration,
 bool CostCenterImbalance,
 bool EquivRateOnDateChange)
{
 /// <summary>Photo-observed states (2026-12-02): confirm on
 /// save/edit/cancel, warehouse-empty and negative-stock
 /// warnings on; the rest off.</summary>
 public static WarnSettings Defaults { get; } = new(
 ConfirmSave: true,
 ConfirmEdit: true,
 ConfirmCancel: true,
 DateBeforeToday: false,
 PaymentExceedsDebt: false,
 StockBelowMin: false,
 StockAboveMax: false,
 StockBelowReorder: false,
 WarehouseEmpty: true,
 NegativeStock: true,
 DuplicateMaterial: false,
 DuplicateAccount: false,
 AccountNoNarration: false,
 CostCenterImbalance: false,
 EquivRateOnDateChange: false);
}

/// <summary>One evaluated warning. <see cref="Kind"/> is the stable
/// key the app layer localizes (Warn.* catalog keys); Args carry
/// the display values (material code, amounts).</summary>
public sealed record WarnHit(string Kind, params object?[] Args);

/// <summary>Stock facts for one invoice line, in base units.</summary>
public sealed record StockLineFact(
 string MaterialCode,
 decimal QtyOut,
 decimal OnHandBefore,
 decimal WarehouseOnHand,
 decimal MinQty,
 decimal MaxQty,
 decimal ReorderQty,
 bool IsStocked,
 decimal SafetyStock = 0m,
 bool IsStockIn = false);

/// <summary>Journal-line facts for voucher warnings.</summary>
public sealed record JournalLineFact(
 string AccountCode,
 string? Narration,
 string? CostCenter,
 decimal Debit,
 decimal Credit);

/// <summary>
/// Pure warning evaluator: given facts + toggles, returns the
/// warnings that fire. The app layer shows them as one confirm
/// dialog before saving/posting; toggling a setting off removes
/// exactly its warnings (the harness proves both directions).
/// </summary>
public static class WarnEval
{
 public static bool ShouldConfirmSave(WarnSettings s, bool isEdit) =>
 isEdit ? s.ConfirmEdit : s.ConfirmSave;

 public static bool ShouldConfirmCancel(WarnSettings s, bool dirty) =>
 dirty && s.ConfirmCancel;

 public static IReadOnlyList<WarnHit> DateWarnings(
 WarnSettings s, DateOnly docDate, DateOnly today)
 {
 var hits = new List<WarnHit>();
 if (s.DateBeforeToday && docDate < today)
 hits.Add(new WarnHit("Warn.DateBeforeToday", docDate.ToString("yyyy-MM-dd")));
 return hits;
 }

 public static IReadOnlyList<WarnHit> PaymentWarnings(
 WarnSettings s, decimal payment, decimal openDebt)
 {
 var hits = new List<WarnHit>();
 if (s.PaymentExceedsDebt && payment > openDebt && openDebt >= 0)
 hits.Add(new WarnHit("Warn.PaymentExceedsDebt", payment, openDebt));
 return hits;
 }

 public static IReadOnlyList<WarnHit> StockWarnings(
 WarnSettings s, IEnumerable<StockLineFact> lines)
 {
 var hits = new List<WarnHit>();
 foreach (var line in lines)
 {
 if (!line.IsStocked) continue;
 var after = line.OnHandBefore - line.QtyOut;
 if (s.WarehouseEmpty && line.QtyOut > 0 && line.WarehouseOnHand <= 0)
 hits.Add(new WarnHit("Warn.WarehouseEmpty", line.MaterialCode));
 if (s.NegativeStock && after < 0)
 hits.Add(new WarnHit("Warn.NegativeStock", line.MaterialCode, after));
 // Below-level warnings belong to stock-out documents (Al-Ameen:
 // minimum warning on sale); above-maximum belongs to stock-in
 // documents (maximum warning on purchase). A purchase that is
 // still below the minimum must not warn as if it were a sale.
 if (!line.IsStockIn && s.StockBelowMin && line.MinQty > 0 && after < line.MinQty)
 hits.Add(new WarnHit("Warn.StockBelowMin", line.MaterialCode, after, line.MinQty));
 var reorderLevel = Math.Max(line.ReorderQty, line.SafetyStock);
 if (!line.IsStockIn && s.StockBelowReorder && reorderLevel > 0 && after < reorderLevel)
 hits.Add(new WarnHit("Warn.StockBelowReorder", line.MaterialCode, after, reorderLevel));
 if (s.StockAboveMax && line.MaxQty > 0 && after > line.MaxQty)
 hits.Add(new WarnHit("Warn.StockAboveMax", line.MaterialCode, after, line.MaxQty));
 }
 return hits;
 }

 public static IReadOnlyList<WarnHit> DuplicateMaterialWarnings(
 WarnSettings s, IEnumerable<string> materialCodes)
 {
 var hits = new List<WarnHit>();
 if (!s.DuplicateMaterial) return hits;
 foreach (var group in materialCodes
 .Where(c => !string.IsNullOrWhiteSpace(c))
 .GroupBy(c => c.Trim(), StringComparer.OrdinalIgnoreCase)
 .Where(g => g.Count() > 1))
 hits.Add(new WarnHit("Warn.DuplicateMaterial", group.Key));
 return hits;
 }

 public static IReadOnlyList<WarnHit> JournalWarnings(
 WarnSettings s, IEnumerable<JournalLineFact> lines)
 {
 var hits = new List<WarnHit>();
 var list = lines.ToList();
 if (s.DuplicateAccount)
 foreach (var group in list
 .Where(l => !string.IsNullOrWhiteSpace(l.AccountCode))
 .GroupBy(l => l.AccountCode.Trim(), StringComparer.OrdinalIgnoreCase)
 .Where(g => g.Count() > 1))
 hits.Add(new WarnHit("Warn.DuplicateAccount", group.Key));
 if (s.AccountNoNarration)
 foreach (var line in list.Where(l =>
 (l.Debit != 0 || l.Credit != 0) &&
 string.IsNullOrWhiteSpace(l.Narration)))
 hits.Add(new WarnHit("Warn.AccountNoNarration", line.AccountCode));
 if (s.CostCenterImbalance)
 foreach (var group in list
 .Where(l => !string.IsNullOrWhiteSpace(l.CostCenter))
 .GroupBy(l => l.CostCenter!.Trim(), StringComparer.OrdinalIgnoreCase))
 {
 var net = group.Sum(l => l.Debit - l.Credit);
 if (net != 0)
 hits.Add(new WarnHit("Warn.CostCenterImbalance", group.Key, net));
 }
 return hits;
 }

 public static bool EquivRateChanged(decimal oldRate, decimal newRate) =>
 oldRate != newRate;
}

/// <summary>
/// Operations fixing/lock date (Al-Ameen ):
/// posting is refused for entry dates before the lock date,
/// allowing <see cref="GraceDays"/> days of grace before it.
/// When <see cref="EnforceOnManager"/> is off, a manager/admin
/// actor bypasses the lock; when on, nobody bypasses.
/// </summary>
public sealed record OpsLock(DateOnly? LockDate, int GraceDays, bool EnforceOnManager)
{
 public static OpsLock None { get; } = new(null, 0, true);

 public bool IsLocked(DateOnly entryDate, bool actorIsManager)
 {
 if (LockDate is not { } lockDate) return false;
 if (actorIsManager && !EnforceOnManager) return false;
 return entryDate < lockDate.AddDays(-Math.Max(0, GraceDays));
 }
}

/// <summary>Default price basis (Al-Ameen ):
/// which material price seeds a purchase line with no typed
/// price. Middle = average cost (photo-observed selection).</summary>
public enum PriceBasis
{
 Max,
 Middle,
 LastPurchase
}

public static class PriceBasisEval
{
 public static decimal Resolve(
 PriceBasis basis, decimal cardPrice, decimal avgCost,
 decimal lastPurchaseCost, decimal maxPrice)
 {
 var chosen = basis switch
 {
 PriceBasis.LastPurchase => lastPurchaseCost,
 PriceBasis.Max => maxPrice,
 _ => avgCost
 };
 return chosen > 0 ? chosen : cardPrice;
 }
}

/// <summary>Lookup matching (Al-Ameen 
/// ): contains-match is ShouTech's rule and the default;
/// word-beginnings matching is the opt-in alternative.</summary>
public static class SearchMatch
{
 /// <summary>Live Options -> Display value, installed by the app
 /// layer from UsrPref at startup and on every Options save (the
 /// NumFmt.Current pattern). Service-layer lookup paths read this
 /// WPF-free value instead of loading UsrPref, whose window-state
 /// members cannot load in headless processes. Default false =
 /// contains matching, the program rule.</summary>
 public static bool CurrentWordBeginnings { get; set; }

 public static bool Matches(string? haystack, string? needle, bool wordBeginnings)
 {
 if (string.IsNullOrWhiteSpace(needle)) return true;
 if (string.IsNullOrWhiteSpace(haystack)) return false;
 var h = haystack.Trim();
 var n = needle.Trim();
 if (!wordBeginnings)
 return h.Contains(n, StringComparison.OrdinalIgnoreCase);
 if (h.StartsWith(n, StringComparison.OrdinalIgnoreCase)) return true;
 return h.Split(new[] { ' ', '-', '_', '/' }, StringSplitOptions.RemoveEmptyEntries)
 .Any(w => w.StartsWith(n, StringComparison.OrdinalIgnoreCase));
 }
}

/// <summary>Company-scope file options (Al-Ameen /
/// ), stored in company_options (migration 144).</summary>
public sealed record CompanyOptions(
 DateOnly? OpsLockDate,
 int OpsLockGraceDays,
 bool OpsLockEnforceManager,
 bool RequireWarehousePerLine,
 bool RequireExpiryPerLine,
 bool RequireCategoryPerLine,
 bool RequireCostCenterPerLine,
 bool AllowDuplicateMaterialName,
 bool ExpiryFifo,
 bool GroupInvoicesByType,
 bool RestorePriceOnUnitChange,
 bool ScalePriceByFactorOnUnitChange,
 string ScrapPolicyMode = "Absorb",
 decimal ScrapNormalAllowancePct = 0m,
 string? ScrapExpenseAccountCode = null,
 string? ScrapWarehouseCode = null,
 string? DefaultWarehouseName = null,
 string? DefaultCurrencyCode = null,
 string? DefaultPaymentKind = null,
 int DefaultDueDays = 0,
 string? DefaultSalesRepName = null,
 string? DefaultCostCenter = null,
 string? PosSyncUrl = null,
 int DocRetentionDays = 0,
 int DocArchiveAfterDays = 0)
{
 /// <summary>Photo-observed states: enforce lock on manager,
 /// duplicate material names allowed, restore price on unit
 /// change; the rest off; no lock date set.</summary>
 public static CompanyOptions Defaults { get; } = new(
 OpsLockDate: null,
 OpsLockGraceDays: 0,
 OpsLockEnforceManager: true,
 RequireWarehousePerLine: false,
 RequireExpiryPerLine: false,
 RequireCategoryPerLine: false,
 RequireCostCenterPerLine: false,
 AllowDuplicateMaterialName: true,
 ExpiryFifo: false,
 GroupInvoicesByType: false,
 RestorePriceOnUnitChange: true,
 ScalePriceByFactorOnUnitChange: false);

 public OpsLock ToOpsLock() => new(OpsLockDate, OpsLockGraceDays, OpsLockEnforceManager);
}

/// <summary>Per-line required-field validation driven by the
/// company file options. Returns the missing-field kinds.</summary>
public static class LineRequireEval
{
 public sealed record LineFacts(
 string MaterialCode,
 string? Warehouse,
 DateOnly? Expiry,
 string? Category,
 string? CostCenter,
 bool IsStocked,
 bool HasExpiry);

 public static IReadOnlyList<WarnHit> Evaluate(
 CompanyOptions options, IEnumerable<LineFacts> lines)
 {
 var hits = new List<WarnHit>();
 foreach (var line in lines)
 {
 if (options.RequireWarehousePerLine && line.IsStocked &&
 string.IsNullOrWhiteSpace(line.Warehouse))
 hits.Add(new WarnHit("Warn.RequireWarehouse", line.MaterialCode));
 if (options.RequireExpiryPerLine && line.HasExpiry && line.Expiry is null)
 hits.Add(new WarnHit("Warn.RequireExpiry", line.MaterialCode));
 if (options.RequireCategoryPerLine &&
 string.IsNullOrWhiteSpace(line.Category))
 hits.Add(new WarnHit("Warn.RequireCategory", line.MaterialCode));
 if (options.RequireCostCenterPerLine &&
 string.IsNullOrWhiteSpace(line.CostCenter))
 hits.Add(new WarnHit("Warn.RequireCostCenter", line.MaterialCode));
 }
 return hits;
 }
}
